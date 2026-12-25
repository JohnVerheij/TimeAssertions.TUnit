using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace TimeAssertions;

/// <summary>
/// A <see cref="TimeProvider"/> decorator that tracks the <see cref="ITimer"/> instances created
/// against it so tests can assert on timer-disposal behavior ("did this hosted service dispose
/// every timer it started?"). Every non-timer member delegates verbatim to the wrapped inner
/// provider, so it composes with any provider, most usefully a <c>FakeTimeProvider</c>: advance
/// fake time on the inner provider and assert on the active-timer set exposed here.
/// </summary>
/// <remarks>
/// <para>
/// This fills the gap that <c>FakeTimeProvider</c> leaves open. The BCL fake does not surface the
/// timers created against it (<see href="https://github.com/dotnet/extensions/issues/7515"/>), so
/// timer leaks in <c>BackgroundService</c> / <c>IHostedService</c> code cannot otherwise be
/// asserted without reflection. This wrapper observes
/// <see cref="CreateTimer(TimerCallback, object?, TimeSpan, TimeSpan)"/>, callback fires (via
/// <see cref="TimerFireCount"/>), and timer disposal directly, staying allocation-light and
/// reflection-free. If the upstream proposal lands, the implementation can switch to the BCL API
/// behind the same assertion surface with no consumer change.
/// </para>
/// <para>
/// Every observed change (a timer created, changed, fired, or disposed) wakes the waits:
/// <see cref="WaitUntilAsync"/>, <see cref="WaitForTimersCreatedAsync"/>,
/// <see cref="WaitForTimersDisposedAsync"/>, and <see cref="StartAndWaitForTimersCreatedAsync"/> re-check their condition
/// at the moment the state changes,
/// with no polling and no real-time delay; the <see cref="CancellationToken"/> is the only bound.
/// </para>
/// <para>
/// All members are thread-safe: production code under test typically creates and disposes timers
/// from background threads while the assertion reads the active set from the test thread. No caller
/// code runs under the internal lock, and wait continuations never run on the thread that changed the
/// state.
/// </para>
/// <para>
/// <c>Change</c> calls on one timer are applied one at a time, so the published schedule is the one the
/// inner timer carries, also when several threads change the timer at once. A callback that the inner
/// provider fires during a <c>Change</c> (a <c>FakeTimeProvider</c> fires a timer that is due at once) runs
/// once that change is applied, before <c>Change</c> returns. If such a callback throws, the others still run,
/// and <c>Change</c> then throws its exception (an <see cref="AggregateException"/> when several threw); an
/// exception from the inner timer's own <c>Change</c> takes precedence.
/// </para>
/// </remarks>
public class ObservableTimeProvider : TimeProvider
{
    private readonly TimeProvider _inner;
    private readonly Lock _lock = new();
    private readonly HashSet<TrackedTimer> _activeTimers = [];
    private long _timerFireCount;
    private long _oneShotFireCount;
    private long _timersCreatedCount;
    private long _timersArmedByCreateCount;
    private long _timersDisposedCount;
    private long _timersArmedByChangeCount;

    /// <summary>Gets or sets the code run when a <c>Change</c> finds another <c>Change</c> of the same timer being
    /// applied and waits for it. A seam for the tests of that ordering; a no-op otherwise.</summary>
    internal Action ChangeLockContended { get; set; } = static () => { };

    /// <summary>The pending change signal; taken and completed on every observed change. Guarded by the lock.</summary>
    private TaskCompletionSource? _changed;

    /// <summary>
    /// Initializes a new <see cref="ObservableTimeProvider"/> that delegates every non-timer
    /// operation to <paramref name="inner"/> and intercepts timer creation for leak tracking.
    /// </summary>
    /// <param name="inner">The provider to wrap. Typically a <c>FakeTimeProvider</c> in tests.</param>
    /// <exception cref="ArgumentNullException"><paramref name="inner"/> is <see langword="null"/>.</exception>
    public ObservableTimeProvider(TimeProvider inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
    }

    /// <summary>
    /// Gets the cumulative number of times a timer callback has fired across every timer created
    /// through this provider, counted from construction. The count is never decremented, so it
    /// survives a timer's disposal: a heartbeat loop that fired three times and then disposed its
    /// timer still reports <c>3</c>. With a <c>FakeTimeProvider</c> as the inner provider a fire
    /// happens only when test code advances fake time past a timer's due (or period) boundary, so
    /// this is a deterministic count of the callbacks the advances triggered, not a wall-clock race.
    /// </summary>
    public long TimerFireCount
    {
        get
        {
            lock (_lock)
            {
                return _timerFireCount;
            }
        }
    }

    /// <summary>
    /// Gets the cumulative number of timers created through this provider, counted from construction.
    /// Unlike <see cref="ActiveTimerCount"/> it never decreases, so it answers "has the loop armed its
    /// next timer yet" even when the previous one-shot timer already fired and was disposed. A timer is
    /// counted once the inner provider has scheduled it, so an advance from then on can fire it.
    /// </summary>
    public long TimersCreatedCount
    {
        get
        {
            lock (_lock)
            {
                return _timersCreatedCount;
            }
        }
    }

    /// <summary>
    /// Gets the cumulative number of timers created through this provider that have been disposed,
    /// counted from construction. A timer is counted on its first disposal only, at the moment it
    /// leaves the active set (before its inner timer is disposed).
    /// </summary>
    public long TimersDisposedCount
    {
        get
        {
            lock (_lock)
            {
                return _timersDisposedCount;
            }
        }
    }

    /// <summary>Gets the number of timers created through this provider that have not yet been disposed.</summary>
    public int ActiveTimerCount
    {
        get
        {
            lock (_lock)
            {
                return _activeTimers.Count;
            }
        }
    }

    /// <summary>
    /// Gets a point-in-time snapshot of the still-active timers, each described by the schedule it
    /// currently carries. The returned list is a copy taken under the internal lock; later creations
    /// or disposals do not mutate it. Order is unspecified; the failure-message renderer sorts
    /// deterministically. It does not read the clock, so it does not tell how much time is left on each timer:
    /// <see cref="MeasureActiveTimers"/> does.
    /// </summary>
    public IReadOnlyList<ActiveTimerInfo> ActiveTimers
    {
        get
        {
            lock (_lock)
            {
                var snapshot = new List<ActiveTimerInfo>(_activeTimers.Count);
                foreach (var timer in _activeTimers)
                {
                    snapshot.Add(timer.ToInfo(now: null));
                }

                return snapshot;
            }
        }
    }

    /// <summary>
    /// Gets the due time of the next pending timer: the smallest <see cref="ActiveTimerInfo.DueTime"/>
    /// among the still-active timers that are currently enabled, or <see langword="null"/> when no
    /// enabled timer is pending. A timer whose due time is <see cref="Timeout.InfiniteTimeSpan"/> is
    /// disabled (its callback will not fire until a <see cref="ITimer.Change(TimeSpan, TimeSpan)"/>
    /// re-arms it) and is excluded from the calculation.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This reads the schedule the timer carries without advancing the clock, so a test can assert
    /// which delay a loop just scheduled (for example the next step of an exponential backoff)
    /// rather than advancing fake time and inferring the delay from when the callback fires. The due
    /// time is the value supplied at <see cref="TimeProvider.CreateTimer(TimerCallback, object?, TimeSpan, TimeSpan)"/>,
    /// the most recent <see cref="ITimer.Change(TimeSpan, TimeSpan)"/>, or the timer's period once it
    /// has fired (a periodic timer re-arms at its period; a one-shot becomes disabled); it is
    /// relative to the moment that schedule was set, not a remaining countdown. For the time left, which an
    /// advance shortens, call <see cref="MeasureActiveTimers"/>.
    /// </para>
    /// <para>
    /// The value is computed under the internal lock, so it is a consistent snapshot even while
    /// background code creates, changes, or disposes timers concurrently.
    /// </para>
    /// </remarks>
    public TimeSpan? NextTimerDueTime
    {
        get
        {
            lock (_lock)
            {
                TimeSpan? earliest = null;
                foreach (var due in _activeTimers
                    .Select(static timer => timer.DueTime)
                    .Where(static due => due != Timeout.InfiniteTimeSpan))
                {
                    if (earliest is null || due < earliest.Value)
                    {
                        earliest = due;
                    }
                }

                return earliest;
            }
        }
    }

    /// <summary>
    /// Gets the cumulative number of fires of non-periodic (one-shot) timers. A fired one-shot timer is
    /// done, so a loop that keeps running arms its next wait by creating a new timer or by re-arming a fired or
    /// disabled timer with <see cref="ITimer.Change"/>; the settle barrier relies on that.
    /// </summary>
    internal long OneShotFireCount
    {
        get
        {
            lock (_lock)
            {
                return _oneShotFireCount;
            }
        }
    }

    /// <summary>
    /// Gets the cumulative number of times a timer was armed: every creation with a finite due time, plus every
    /// <see cref="ITimer.Change"/> that gives a timer that was not pending a finite due time (the pattern of a
    /// callback that re-arms its own fired one-shot timer). A timer created disabled counts once a change arms it.
    /// Moving a timer that is still pending, such as extending a watchdog deadline with <c>CancelAfter</c>, is not an
    /// arm. Read under one lock, so the two parts are consistent.
    /// </summary>
    internal long TimersArmedCount
    {
        get
        {
            lock (_lock)
            {
                return _timersArmedByCreateCount + _timersArmedByChangeCount;
            }
        }
    }

    /// <summary>
    /// Waits until <paramref name="condition"/> holds. The token is checked first: a canceled token throws before
    /// the condition is evaluated, even when the condition already holds. Otherwise the condition is checked at
    /// once and then again after every observed change (a timer created, changed, fired, or disposed), never
    /// on a polling loop. It runs on the waiting side, never under the internal lock, so it may read any member of
    /// the provider.
    /// </summary>
    /// <param name="condition">The condition to wait for, given this provider.</param>
    /// <param name="cancellationToken">The only bound of the wait, typically the test's token.</param>
    /// <returns>A task that completes once <paramref name="condition"/> holds.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="condition"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled before the
    /// call (the condition is then not evaluated) or before the condition held. The exception cannot describe an
    /// arbitrary condition; <see cref="WaitForTimersCreatedAsync"/> and <see cref="WaitForTimersDisposedAsync"/>
    /// say how many timers they saw.</exception>
    public async Task WaitUntilAsync(Func<ObservableTimeProvider, bool> condition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(condition);
        Interlocked.Increment(ref _pendingWaitCount);
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Take the change signal before checking, so a change between the check and the await is
                // not lost: it completes the signal taken here, and the loop checks again.
                TaskCompletionSource changed;
                lock (_lock)
                {
                    changed = _changed ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }

                if (condition(this))
                {
                    return;
                }

                await changed.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            Interlocked.Decrement(ref _pendingWaitCount);
        }
    }

    // Declared after WaitUntilAsync: a member declared before it renames its compiler-generated state machine,
    // which package validation reports as a change of its AsyncStateMachineAttribute against the baseline.
    private int _pendingWaitCount;

    /// <summary>Gets the number of <see cref="WaitUntilAsync"/> calls that have not completed yet. A seam for the
    /// tests that check that no wait outlives the helper that started it.</summary>
    internal int PendingWaitCount => Volatile.Read(ref _pendingWaitCount);

    /// <summary>
    /// Waits until at least <paramref name="count"/> timers have been created through this provider (see
    /// <see cref="TimersCreatedCount"/>). A creation is signaled only once the inner provider has scheduled the
    /// timer, so an advance after the wait can never come too early for it: wait for the timer first, then
    /// advance. The wait confirms creation, not that the timer is still pending: a one-shot timer that fired
    /// during its creation (a zero due time), or one created disabled, does not fire on the advance; a periodic
    /// timer that fired during its creation fires again after its period. The count covers every timer created
    /// through the provider, so it identifies a loop's timer only when the loop is the only code creating timers
    /// on it.
    /// </summary>
    /// <param name="count">The cumulative number of created timers to wait for.</param>
    /// <param name="cancellationToken">The only bound of the wait, typically the test's token. To fail this wait
    /// sooner than the test's timeout, pass a linked token with
    /// <see cref="CancellationTokenSource.CancelAfter(TimeSpan)"/>.</param>
    /// <returns>A task that completes once <see cref="TimersCreatedCount"/> reaches <paramref name="count"/>.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled first. The
    /// message says how many timers were awaited and how many were created.</exception>
    public Task WaitForTimersCreatedAsync(long count, CancellationToken cancellationToken)
        => WaitForCountAsync(static provider => provider.TimersCreatedCount, count, "created", cancellationToken);

    /// <summary>
    /// Waits until at least <paramref name="count"/> timers created through this provider have been disposed
    /// (see <see cref="TimersDisposedCount"/>).
    /// </summary>
    /// <param name="count">The cumulative number of disposed timers to wait for.</param>
    /// <param name="cancellationToken">The only bound of the wait, typically the test's token. To fail this wait
    /// sooner than the test's timeout, pass a linked token with
    /// <see cref="CancellationTokenSource.CancelAfter(TimeSpan)"/>.</param>
    /// <returns>A task that completes once <see cref="TimersDisposedCount"/> reaches <paramref name="count"/>.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled first. The
    /// message says how many timers were awaited and how many were disposed.</exception>
    public Task WaitForTimersDisposedAsync(long count, CancellationToken cancellationToken)
        => WaitForCountAsync(static provider => provider.TimersDisposedCount, count, "disposed", cancellationToken);

    /// <summary>
    /// Starts an operation and waits until at least <paramref name="count"/> timers have been created through this
    /// provider since it started; returns the operation's task without waiting for it to complete. For an operation that
    /// waits on a timer, such as a call held at a gate with a deadline: counting starts just before
    /// <paramref name="start"/> runs, so the timers created earlier need no counting.
    /// </summary>
    /// <param name="start">Starts the operation and returns its task, for example <c>() => client.PublishAsync(message, ct)</c>.
    /// It runs on the calling thread.</param>
    /// <param name="count">The number of timers to wait for, counted from the start. Must be positive.</param>
    /// <param name="cancellationToken">The only bound of the wait, typically the test's token. To fail sooner than the
    /// test's timeout, pass a linked token with <see cref="CancellationTokenSource.CancelAfter(TimeSpan)"/>.</param>
    /// <returns>The operation's task, once <paramref name="count"/> timers have been created since it started; await it
    /// or assert on it later.</returns>
    /// <remarks>
    /// <para>
    /// The wait confirms creations, not that the timers are still pending, as <see cref="WaitForTimersCreatedAsync"/>
    /// does. The count is the whole provider's: a timer that other code creates after the start counts too, so rely on it
    /// when the operation is the only code creating timers meanwhile.
    /// </para>
    /// <para>
    /// The operation is observed while the call waits. When it completes before <paramref name="count"/> timers were
    /// created, the call completes as the operation did: a fault rethrows the operation's (first) exception and a
    /// cancellation its <see cref="OperationCanceledException"/>; a successful completion throws an
    /// <see cref="InvalidOperationException"/> that says how many timers were created. A test whose operation completes
    /// without its timer so fails at once, not when its own timeout ends the wait.
    /// </para>
    /// <para>
    /// An operation with a result comes back as a <see cref="Task"/>: keep its <see cref="Task{TResult}"/> in a variable of
    /// your own (assigned in <paramref name="start"/>), or cast the returned task, to read the result.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="start"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is not positive.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="start"/> returned <see langword="null"/>, or the
    /// operation completed successfully before <paramref name="count"/> timers were created.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled before the operation
    /// started (it is then not started), or it ended the wait and the operation was still running when the call checked,
    /// after the wait; the message says how many timers were created, also when all were created by then. Also the
    /// operation's own cancellation, when the operation was canceled before <paramref name="count"/> timers were
    /// created.</exception>
    [SuppressMessage(
        "Usage",
        "VSTHRD003:Avoid awaiting foreign Tasks",
        Justification = "Observing the operation that this method starts is its documented contract: a failure before its timers exist is rethrown. Test code runs without a SynchronizationContext or JoinableTaskFactory, so there is no thread to deadlock.")]
    public async Task<Task> StartAndWaitForTimersCreatedAsync(Func<Task> start, long count, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        if (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("The token was canceled before the operation started.", cancellationToken);
        }

        var mark = TimersCreatedCount;
        var operation = start()
            ?? throw new InvalidOperationException("The start delegate returned null instead of the operation's task.");

        // The wait for the timers ends with the call: it is canceled and awaited here, so none outlives it.
        bool waitCanceled;
        using (var timerWait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            var created = WaitUntilAsync(provider => provider.TimersCreatedCount - mark >= count, timerWait.Token);
            _ = await Task.WhenAny(created, operation).ConfigureAwait(false);

            // Only the caller's token can have canceled the wait yet: the call cancels it just below.
            waitCanceled = created.IsCanceled;
            await timerWait.CancelAsync().ConfigureAwait(false);
            await created.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        // A token canceled while the operation runs ends the call, as the token is checked first in WaitUntilAsync, even
        // when the count is reached by then. Otherwise the count decides, whichever task ended the wait: a timer created
        // just before the operation completed counts. The operation's state is read once, before the count, so an
        // operation that completes during these checks gets one outcome.
        var completed = operation.IsCompleted;
        var since = TimersCreatedCount - mark;
        if (since >= count && (!waitCanceled || completed))
        {
            return operation;
        }

        if (completed)
        {
            await operation.ConfigureAwait(false);
            throw new InvalidOperationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The operation completed before {count} timer(s) were created after it started: {since} timer(s) were created."));
        }

        throw new OperationCanceledException(StartCanceledMessage(count, since), cancellationToken);
    }

    /// <summary>Describes the cancellation of <see cref="StartAndWaitForTimersCreatedAsync"/> while the operation runs.</summary>
    /// <param name="count">The number of timers waited for.</param>
    /// <param name="since">The number of timers created since the operation started.</param>
    /// <returns>The message: how many timers were awaited and created, and that the operation is still running.</returns>
    private static string StartCanceledMessage(long count, long since)
        => since < count
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"Waited for {count} timer(s) created after the operation started, but {since} timer(s) were created before the wait was canceled; the operation is still running.")
            : string.Create(
                CultureInfo.InvariantCulture,
                $"Waited for {count} timer(s) created after the operation started; {since} timer(s) were created, but the token was canceled first; the operation is still running.");

    /// <summary>
    /// Waits until <paramref name="read"/> reaches <paramref name="count"/>, and on cancellation throws an
    /// <see cref="OperationCanceledException"/> that names the count awaited and the count reached.
    /// </summary>
    /// <param name="read">Reads the cumulative count to wait for.</param>
    /// <param name="count">The count to wait for.</param>
    /// <param name="counted">What the count counts, as in "timer(s) created".</param>
    /// <param name="cancellationToken">The only bound of the wait.</param>
    /// <returns>A task that completes once the count reaches <paramref name="count"/>.</returns>
    private async Task WaitForCountAsync(
        Func<ObservableTimeProvider, long> read,
        long count,
        string counted,
        CancellationToken cancellationToken)
    {
        try
        {
            await WaitUntilAsync(provider => read(provider) >= count, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception)
        {
            throw new OperationCanceledException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Waited for {count} timer(s) {counted}, but {read(this)} timer(s) were {counted} before the wait was canceled."),
                exception,
                cancellationToken);
        }
    }

    // The members from here on are declared after the asynchronous methods, for the same reason as _pendingWaitCount.

    /// <summary>Gets the position of the fake clock that this provider moves itself, or <see langword="null"/> when it wraps
    /// a clock that others move. Guarded by the lock.</summary>
    private protected FakeClockPosition? Clock { get; init; }

    /// <summary>
    /// Gets the active timers as <see cref="ActiveTimers"/> does, with the time left on each in
    /// <see cref="ActiveTimerInfo.RemainingTime"/>: after an advance of 3 seconds, 7 seconds on a timer set to 10. The time
    /// left is known on an <see cref="ObservableFakeTimeProvider"/>, and <see langword="null"/> on another provider.
    /// </summary>
    /// <returns>The active timers, in no particular order.</returns>
    /// <remarks>
    /// This reads the fake clock, and a <c>FakeTimeProvider</c> that is read fires the timers that are due, on the thread
    /// that reads it. So call this where the test moves the clock, between two advances. Do not call it while another
    /// thread may be advancing the clock, nor in the condition of <see cref="WaitUntilAsync"/>: that advance can then
    /// return before its timers have fired. <see cref="ActiveTimers"/> has no such effect.
    /// </remarks>
    public IReadOnlyList<ActiveTimerInfo> MeasureActiveTimers()
    {
        var isKnown = ReadClock() is not null;
        lock (_lock)
        {
            var now = Clock?.Time.Exact;
            return [.. _activeTimers.Select(timer => timer.ToInfo(isKnown ? now : null))];
        }
    }

    /// <summary>
    /// Reads the fake clock that this provider moves. When it does not stand where the moves made through this provider left
    /// it, it was moved in another way (through <see cref="ObservableFakeTimeProvider.Fake"/>), and the time left on the
    /// timers set before that is forgotten. Moves that together leave the clock where it was cannot be noticed: the fake's
    /// timestamp goes back with it. Callers must not hold a lock, see <see cref="FakeClockPosition.Read"/>.
    /// </summary>
    /// <returns>The clock's time, or <see langword="null"/> when it cannot be read or this provider wraps a clock that others
    /// move.</returns>
    private protected DateTimeOffset? ReadClock()
    {
        if (Clock is not { } clock)
        {
            return null;
        }

        ClockTime before;
        lock (_lock)
        {
            before = clock.Time;
        }

        var read = clock.Read();
        lock (_lock)
        {
            // The position can be checked when no move was on its way before the read and none has started since.
            if (read is { Ticks: var now } && before.Exact is { } expected && clock.Time.Latest == expected && now != expected)
            {
                clock.Reset(now);
                foreach (var timer in _activeTimers)
                {
                    timer.ForgetTimes();
                }
            }
        }

        return read;
    }

    /// <summary>Counts a move of the fake clock that the current thread is about to make.</summary>
    /// <param name="clock">The clock's position, <see cref="Clock"/>.</param>
    /// <param name="distance">The time by which the clock moves.</param>
    private protected void OnClockMoving(FakeClockPosition clock, TimeSpan distance)
    {
        lock (_lock)
        {
            clock.StartMove(distance.Ticks);
        }
    }

    /// <summary>Counts the current thread's move of the fake clock as made.</summary>
    /// <param name="clock">The clock's position, <see cref="Clock"/>.</param>
    private protected void OnClockMoved(FakeClockPosition clock)
    {
        lock (_lock)
        {
            clock.EndMove();
        }
    }

    /// <inheritdoc/>
    public sealed override DateTimeOffset GetUtcNow() => _inner.GetUtcNow();

    /// <inheritdoc/>
    public sealed override long GetTimestamp() => _inner.GetTimestamp();

    /// <inheritdoc/>
    public sealed override long TimestampFrequency => _inner.TimestampFrequency;

    /// <inheritdoc/>
    public sealed override TimeZoneInfo LocalTimeZone => _inner.LocalTimeZone;

    /// <inheritdoc/>
    public sealed override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);

        // TrackedTimer wraps the callback so every fire is observed before the consumer's callback
        // runs; it creates its inner timer in its own constructor, keeping the inner reference
        // readonly (no two-phase init). The creation is counted and signaled only after that, so a
        // waiter woken by it can advance the inner clock and the timer fires.
        TimerSchedule schedule;
        lock (_lock)
        {
            schedule = new TimerSchedule(dueTime, period, Clock?.Time);
        }

        var tracked = new TrackedTimer(this, callback, state, dueTime, period, schedule);
        TaskCompletionSource? changed;
        lock (_lock)
        {
            schedule.Confirm(Clock?.Time);
            _activeTimers.Add(tracked);
            _timersCreatedCount++;
            if (schedule.Arms)
            {
                _timersArmedByCreateCount++;
            }

            changed = TakeChangeSignal();
        }

        changed?.TrySetResult();
        return tracked;
    }

    /// <summary>
    /// Takes the pending change signal so the caller can complete it after releasing the lock. Callers must
    /// hold the lock. The signal runs its continuations asynchronously, so completing it never runs a waiter
    /// on the thread that changed the state.
    /// </summary>
    private TaskCompletionSource? TakeChangeSignal()
    {
        var changed = _changed;
        _changed = null;
        return changed;
    }

    /// <summary>Marks a schedule change of <paramref name="timer"/> as started, before the inner timer applies it.</summary>
    /// <param name="timer">The timer that is changed.</param>
    /// <param name="dueTime">The due time the change applies.</param>
    /// <param name="period">The period the change applies.</param>
    /// <returns>The change's sequence number on <paramref name="timer"/>, and the schedule the change gives it.</returns>
    private (long Change, TimerSchedule Schedule) OnTimerChangeStarting(TrackedTimer timer, TimeSpan dueTime, TimeSpan period)
    {
        lock (_lock)
        {
            var schedule = new TimerSchedule(dueTime, period, Clock?.Time);
            return (timer.BeginChange(schedule), schedule);
        }
    }

    /// <summary>
    /// Publishes the schedule of <paramref name="timer"/> once the inner timer carries it (or abandons the change
    /// when the inner timer rejected it) and signals the change.
    /// </summary>
    /// <param name="timer">The changed timer.</param>
    /// <param name="change">The change's number.</param>
    /// <param name="schedule">The schedule the change gives the timer.</param>
    /// <param name="applied">Whether the inner timer accepted the change.</param>
    private void OnTimerChangeEnded(TrackedTimer timer, long change, TimerSchedule schedule, bool applied)
    {
        TaskCompletionSource? changed;
        lock (_lock)
        {
            var now = Clock?.Time;
            schedule.Confirm(now);
            if (timer.EndChange(change, schedule, applied, now?.Latest))
            {
                _timersArmedByChangeCount++;
            }

            changed = TakeChangeSignal();
        }

        changed?.TrySetResult();
    }

    /// <summary>
    /// Records one fire of <paramref name="timer"/> and signals it. The clock is read only when its time decides which of two
    /// schedules fired: an advance on another thread can return before this has recorded the fire, so it must be quick.
    /// </summary>
    /// <param name="timer">The timer that fired.</param>
    /// <returns>The schedule that made the timer fire.</returns>
    private TimerSchedule OnTimerFired(TrackedTimer timer)
    {
        var isKnown = !timer.NeedsClockToFire || ReadClock() is not null;
        TaskCompletionSource? changed;
        TimerSchedule schedule;
        lock (_lock)
        {
            _timerFireCount++;
            var (now, isMover) = TimeOfFire(isKnown);
            schedule = timer.RecordFire(now, isMover);
            if (!schedule.IsPeriodic)
            {
                _oneShotFireCount++;
            }

            changed = TakeChangeSignal();
        }

        changed?.TrySetResult();
        return schedule;
    }

    /// <summary>Gets when a timer fires on the current thread. Callers must hold the lock.</summary>
    /// <param name="isKnown">Whether the clock's time is known.</param>
    /// <returns>The clock's time, or <see langword="null"/> when it is not known, and whether the current thread moved the
    /// clock last.</returns>
    private (ClockTime? Now, bool IsMover) TimeOfFire(bool isKnown)
    {
        if (Clock is not { } clock)
        {
            return (null, false);
        }

        // The clock fires timers once it has moved, so a move of this thread has been made.
        clock.EndMove();
        return (isKnown ? clock.Time : null, clock.IsMovedByCurrentThread);
    }

    /// <summary>
    /// Corrects when a periodic timer is due if its callback moved the fake clock, from which the inner provider then
    /// counts the next period. The due time stays the same, so nothing is signaled.
    /// </summary>
    /// <param name="schedule">The schedule that made the timer fire.</param>
    private void OnTimerCallbackReturned(TimerSchedule schedule)
    {
        lock (_lock)
        {
            schedule.CallbackReturned(Clock?.Time.Exact);
        }
    }

    /// <summary>
    /// Untracks <paramref name="timer"/> and signals it. Runs before the inner timer is disposed, so the
    /// active set and <see cref="TimersDisposedCount"/> reflect the disposal as soon as it starts.
    /// </summary>
    private void OnTimerDisposed(TrackedTimer timer)
    {
        TaskCompletionSource? changed;
        lock (_lock)
        {
            _activeTimers.Remove(timer);
            _timersDisposedCount++;
            changed = TakeChangeSignal();
        }

        changed?.TrySetResult();
    }

    /// <summary>
    /// Decorates an inner <see cref="ITimer"/> so disposal removes it from the owning provider's
    /// active set and schedule changes are reflected in the owner's snapshot.
    /// </summary>
    private sealed class TrackedTimer : ITimer
    {
        private readonly ObservableTimeProvider _owner;
        private readonly TimerCallback _callback;
        private readonly ITimer _inner;

        /// <summary>The schedule the timer carries. Guarded by the owner's lock.</summary>
        private TimerSchedule _schedule;
        private long _timesFired;
        private int _disposed;

        /// <summary>Changes started but not yet applied by the inner timer. Guarded by the owner's lock.</summary>
        private int _changesPending;

        /// <summary>The schedule of the most recently started change. Guarded by the owner's lock.</summary>
        private TimerSchedule? _pendingSchedule;

        /// <summary>The schedule that a change replaced while its fire may be on its way: another thread that moved the clock may
        /// have picked this timer to fire just before. <see langword="null"/> otherwise. Guarded by the owner's lock.</summary>
        private TimerSchedule? _replacedSchedule;

        /// <summary>The latest time the clock can have had when <see cref="_replacedSchedule"/> was replaced. Guarded by the
        /// owner's lock.</summary>
        private long? _replacedAt;

        /// <summary>The number of changes started, which numbers each change. Guarded by the owner's lock.</summary>
        private long _changesStarted;

        /// <summary>The number of the change whose schedule is published, or 0. Guarded by the owner's lock.</summary>
        private long _publishedChange;

        /// <summary>Applies the changes of this timer one at a time, in the order they are numbered. No consumer code
        /// runs under it: a callback fired during a change is deferred until the change is applied.</summary>
        private readonly Lock _changeLock = new();

        /// <summary>The number of changes being applied on this thread, on any timer.</summary>
        [ThreadStatic]
        private static int t_changeDepth;

        /// <summary>The callbacks an inner provider fired on this thread while a change was being applied.</summary>
        [ThreadStatic]
        private static List<(TrackedTimer Timer, object? State)>? t_deferredCallbacks;

        /// <summary>Records the schedule, then creates the inner timer through the owner's inner provider.</summary>
        /// <param name="owner">The provider that tracks the timer.</param>
        /// <param name="callback">The consumer's callback.</param>
        /// <param name="state">The callback's state.</param>
        /// <param name="dueTime">The due time as the caller gave it, which the inner provider accepts or rejects.</param>
        /// <param name="period">The period as the caller gave it.</param>
        /// <param name="schedule">The schedule to list the timer with.</param>
        public TrackedTimer(ObservableTimeProvider owner, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period, TimerSchedule schedule)
        {
            _owner = owner;
            _callback = callback;
            _schedule = schedule;

            // Create the inner timer last, once every field the fire path reads is set: an inner provider may
            // fire during creation (a FakeTimeProvider fires a timer that is due at once), so OnInnerFired can
            // run before the constructor completes.
            _inner = owner._inner.CreateTimer(OnInnerFired, state, dueTime, period);
        }

        /// <summary>
        /// The wrapper handed to the inner provider: observes the fire, then invokes the consumer's
        /// original callback with its original state.
        /// </summary>
        private void OnInnerFired(object? state)
        {
            var schedule = _owner.OnTimerFired(this);
            if (t_changeDepth > 0)
            {
                // Fired inside a Change on this thread: run the callback once the change is applied, outside the
                // change lock, so consumer code never runs under it.
                Defer(this, state);
                return;
            }

            _callback(state);
            if (schedule.IsPeriodic)
            {
                _owner.OnTimerCallbackReturned(schedule);
            }
        }

        /// <inheritdoc/>
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            // Publish the new schedule only once the inner timer carries it: a waiter that sees it may advance
            // the inner clock right away, and the timer must then fire. A fire during the change (an inner
            // provider may fire a timer that is due at once) is applied to the new schedule when it is published.
            bool applied;
            try
            {
                applied = ApplyChange(dueTime, period);
            }
            catch
            {
                // The inner timer threw, and its exception is the one that propagates. The callbacks it fired
                // before throwing still run; their failures give way to it.
                _ = RunDeferredCallbacks();
                throw;
            }

            ThrowCallbackFailures(RunDeferredCallbacks());
            return applied;
        }

        /// <summary>
        /// Applies one change under the change lock, which applies concurrent changes of this timer in the order
        /// they are numbered, so the change numbered last is also the one the inner timer applied last.
        /// </summary>
        /// <param name="dueTime">The due time to apply.</param>
        /// <param name="period">The period to apply.</param>
        /// <returns>Whether the inner timer applied the change.</returns>
        private bool ApplyChange(TimeSpan dueTime, TimeSpan period)
        {
            if (!_changeLock.TryEnter())
            {
                _owner.ChangeLockContended();
                _changeLock.Enter();
            }

            try
            {
                EnterChange();
                var (change, schedule) = _owner.OnTimerChangeStarting(this, dueTime, period);
                var applied = false;
                try
                {
                    applied = _inner.Change(dueTime, period);
                }
                finally
                {
                    _owner.OnTimerChangeEnded(this, change, schedule, applied);
                    ExitChange();
                }

                return applied;
            }
            finally
            {
                _changeLock.Exit();
            }
        }

        /// <summary>Counts a change starting on this thread.</summary>
        private static void EnterChange() => t_changeDepth++;

        /// <summary>Counts a change ending on this thread.</summary>
        private static void ExitChange() => t_changeDepth--;

        /// <summary>Defers <paramref name="timer"/>'s callback until no change is being applied on this thread.</summary>
        /// <param name="timer">The timer that fired.</param>
        /// <param name="state">The callback's state.</param>
        private static void Defer(TrackedTimer timer, object? state) => (t_deferredCallbacks ??= []).Add((timer, state));

        /// <summary>
        /// Runs the callbacks deferred on this thread once no change is being applied on it. Every one runs, also
        /// when an earlier one throws.
        /// </summary>
        /// <returns>The exceptions the callbacks threw, in the order they ran, or <see langword="null"/> when none
        /// threw.</returns>
        [SuppressMessage(
            "Design",
            "CA1031:Do not catch general exception types",
            Justification = "Every deferred callback must run even when an earlier one throws; the exceptions are collected and rethrown by the caller, as CancellationTokenSource.Cancel does for its callbacks.")]
        private static List<Exception>? RunDeferredCallbacks()
        {
            if (t_changeDepth is not 0 || t_deferredCallbacks is not { Count: > 0 } deferred)
            {
                return null;
            }

            t_deferredCallbacks = null;
            List<Exception>? failures = null;
            foreach (var (timer, state) in deferred)
            {
                try
                {
                    timer._callback(state);
                }
                catch (Exception exception)
                {
                    (failures ??= []).Add(exception);
                }
            }

            return failures;
        }

        /// <summary>Throws the exceptions of deferred callbacks: one as it was thrown, several as an
        /// <see cref="AggregateException"/>.</summary>
        /// <param name="failures">The exceptions, or <see langword="null"/> when no callback threw.</param>
        private static void ThrowCallbackFailures(List<Exception>? failures)
        {
            if (failures is null)
            {
                return;
            }

            if (failures.Count is 1)
            {
                ExceptionDispatchInfo.Throw(failures[0]);
            }

            throw new AggregateException(failures);
        }

        /// <summary>Marks a change as started. Callers must hold the owner's lock.</summary>
        /// <param name="schedule">The schedule the change gives the timer.</param>
        /// <returns>The change's number: one more than the number of changes started before it.</returns>
        public long BeginChange(TimerSchedule schedule)
        {
            _changesPending++;
            _pendingSchedule = schedule;
            return ++_changesStarted;
        }

        /// <summary>
        /// Ends a change: publishes the schedule when the inner timer applied it, as already fired when it made the timer
        /// fire during the change. Changes can nest: a callback that a change fires may
        /// change its own timer again, and the inner timer then carries the inner change, which starts later but
        /// ends first. So a change publishes only when no change started after it has published; an outer change
        /// that ends afterwards leaves the published schedule alone. Callers must hold the owner's lock.
        /// </summary>
        /// <param name="change">The change's number, from <see cref="BeginChange"/>.</param>
        /// <param name="schedule">The schedule the change gives the timer.</param>
        /// <param name="applied">Whether the inner timer accepted the change.</param>
        /// <param name="latest">The latest time the clock can have.</param>
        /// <returns>Whether the change armed the timer: it published a due time on a timer that was not pending (a
        /// fired one-shot, or one created or set disabled). Moving a pending timer, such as extending a deadline, is
        /// not an arm.</returns>
        public bool EndChange(long change, TimerSchedule schedule, bool applied, long? latest)
        {
            _changesPending--;
            if (!applied || change <= _publishedChange)
            {
                return false;
            }

            var arms = !_schedule.IsPending && schedule.Arms;
            _publishedChange = change;
            _replacedSchedule = ReplacedBy(latest) is { } replaced && IsFireOnItsWay(replaced, schedule, latest) ? replaced : null;
            _replacedAt = latest;
            _schedule = schedule;
            return arms;
        }

        /// <summary>Tells whether the timer can have been picked to fire with the schedule that a change replaces, without that
        /// fire being recorded yet.</summary>
        /// <param name="replaced">The schedule that the change replaces.</param>
        /// <param name="schedule">The schedule that the change gives the timer. When it disables the timer, a fire that still
        /// arrives is one of the replaced schedule, also when nothing tells whether that was due.</param>
        /// <param name="latest">The latest time the clock can have.</param>
        /// <returns>Whether such a fire can still arrive.</returns>
        private static bool IsFireOnItsWay(TimerSchedule replaced, TimerSchedule schedule, long? latest)
            => schedule.Arms ? replaced.CanBeDue(latest) : replaced.CanHaveFired(latest);

        /// <summary>
        /// Records one callback fire: bumps this timer's fire count and moves the schedule that made it fire on to the next
        /// fire, so <see cref="ObservableTimeProvider.NextTimerDueTime"/> is correct after a timer fires rather than
        /// reporting the stale creation-time due. A fire during a change belongs to the change started last. It belongs to
        /// the schedule before it when the new one cannot have made the timer fire: the new one disables the timer, or is not
        /// due yet. Another thread that moved the clock had then picked the timer to fire just before the inner timer applied
        /// the change. That fire can also arrive just after the change has ended. Callers must hold the owner's lock.
        /// </summary>
        /// <param name="now">The clock's time as the timer fired.</param>
        /// <param name="isMover">Whether the current thread moved the clock last.</param>
        /// <returns>The schedule that made the timer fire.</returns>
        public TimerSchedule RecordFire(ClockTime? now, bool isMover)
        {
            _timesFired++;
            var isChanging = _changesPending > 0;
            var current = isChanging ? _pendingSchedule! : _schedule;
            var replaced = isChanging ? ReplacedBy(now?.Latest) : _replacedSchedule;
            if (replaced is not null)
            {
                return RecordFireOfEither(current, replaced, now, isMover);
            }

            current.Fire(now?.Exact, isMover);
            return current;
        }

        /// <summary>Records a fire that arrives while the fire of a replaced schedule may be on its way. Callers must hold the
        /// owner's lock.</summary>
        /// <param name="current">The schedule of the timer.</param>
        /// <param name="replaced">The schedule before it.</param>
        /// <param name="now">The clock's time as the timer fired.</param>
        /// <param name="isMover">Whether the current thread moved the clock last.</param>
        /// <returns>The schedule that made the timer fire.</returns>
        private TimerSchedule RecordFireOfEither(TimerSchedule current, TimerSchedule replaced, ClockTime? now, bool isMover)
        {
            var latest = now?.Latest;
            if (!current.CanHaveFired(latest))
            {
                OnReplacedFired(replaced);
                replaced.Fire(now?.Exact, isMover);
                return replaced;
            }

            // When either schedule can have made the timer fire, nothing tells when the current one is due next.
            var isEither = replaced.CanBeDue(latest) && (_changesPending > 0 || _replacedAt == latest);
            _replacedSchedule = null;
            current.Fire(isEither ? null : now?.Exact, isMover);
            return current;
        }

        /// <summary>Notes that the fire of a replaced schedule has arrived. Callers must hold the owner's lock.</summary>
        /// <param name="replaced">The schedule that made the timer fire.</param>
        private void OnReplacedFired(TimerSchedule replaced)
        {
            if (replaced == _replacedSchedule && !replaced.IsPeriodic && _schedule.Arms)
            {
                // The one-shot timer fired before the change after all, so the change armed a timer that was not pending.
                _owner._timersArmedByChangeCount++;
            }

            _replacedSchedule = null;
        }

        /// <summary>Gets the schedule whose fire may be on its way when a change replaces the published one: the published one,
        /// or the one before it when its fire has yet to arrive or the published one disabled the timer. Callers must hold the
        /// owner's lock.</summary>
        /// <param name="latest">The latest time the clock can have.</param>
        /// <returns>The schedule, or <see langword="null"/> when there is none.</returns>
        private TimerSchedule? ReplacedBy(long? latest)
        {
            var isPreviousDue = _replacedAt == latest && _replacedSchedule?.CanBeDue(latest) is true;
            return isPreviousDue || !_schedule.Arms ? _replacedSchedule : _schedule;
        }

        /// <summary>Forgets the clock times of the timer's schedules. Callers must hold the owner's lock.</summary>
        public void ForgetTimes()
        {
            _schedule.ForgetTimes();
            _pendingSchedule?.ForgetTimes();
        }

        /// <summary>Gets whether it takes the clock's time to tell which schedule makes the timer fire: the one it carries, or
        /// the one before it. Read without the owner's lock: a change that starts meanwhile is as good as one that starts just
        /// after the fire.</summary>
        public bool NeedsClockToFire => Volatile.Read(ref _replacedSchedule) is not null || Volatile.Read(ref _changesPending) > 0;

        /// <summary>Gets the current due time. Callers must hold the owner's lock.</summary>
        public TimeSpan DueTime => _schedule.DueTime;

        /// <summary>Projects the current schedule and the time left. Callers must hold the owner's lock.</summary>
        /// <param name="now">The clock's time, or <see langword="null"/> to leave the time left out.</param>
        /// <returns>The timer's description.</returns>
        public ActiveTimerInfo ToInfo(long? now) =>
            new(_schedule.DueTime, _schedule.Period) { TimesFired = _timesFired, RemainingTime = _schedule.Remaining(now) };

        /// <inheritdoc/>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) is not 0)
            {
                return;
            }

            // Untrack first, then dispose the inner timer: the disposal is visible (and signaled) as soon as
            // it starts, and a signaling inner provider composed under this one cannot observe the timer as
            // still tracked after its own disposal signal.
            _owner.OnTimerDisposed(this);
            _inner.Dispose();
        }

        /// <inheritdoc/>
        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) is not 0)
            {
                return ValueTask.CompletedTask;
            }

            _owner.OnTimerDisposed(this);
            return _inner.DisposeAsync();
        }
    }
}
