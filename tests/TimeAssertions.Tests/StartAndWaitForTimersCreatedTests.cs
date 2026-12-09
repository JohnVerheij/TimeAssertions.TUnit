using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Time.Testing;
using TimeAssertions;

namespace TimeAssertions.Tests;

/// <summary>
/// Tests for <see cref="ObservableTimeProvider.StartAndWaitForTimersCreatedAsync"/>: it counts timers from the start of
/// the operation, returns the operation without waiting for it to complete, observes the operation while it waits, and
/// leaves no wait behind.
/// </summary>
[Category("Smoke")]
[Timeout(5_000)]
internal sealed class StartAndWaitForTimersCreatedTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan OneSecond = TimeSpan.FromSeconds(1);

    /// <summary>An operation held at a gate with a deadline, started after other timers exist: the count starts at the
    /// start, the call returns the operation still running, and an advance past the deadline ends it.</summary>
    [Test]
    public async Task StartAndWait_OperationWaitsOnATimer_ReturnsItRunning(CancellationToken cancellationToken)
    {
        var time = new ObservableFakeTimeProvider(Start);
        _ = time.CreateTimer(static _ => { }, state: null, OneSecond, Timeout.InfiniteTimeSpan);
        _ = time.CreateTimer(static _ => { }, state: null, OneSecond, Timeout.InfiniteTimeSpan);
        using var gate = new SemaphoreSlim(0);
        var timedOut = false;

        var operation = await time.StartAndWaitForTimersCreatedAsync(
            async () => timedOut = !await PublishAsync(gate, time, TimeSpan.FromSeconds(5), cancellationToken),
            1,
            cancellationToken);

        await Assert.That(operation.IsCompleted).IsFalse();
        await Assert.That(time.TimersCreatedCount).IsEqualTo(3);
        time.Advance(TimeSpan.FromSeconds(5));
        await operation;
        await Assert.That(timedOut).IsTrue();
        await Assert.That(time.PendingWaitCount).IsEqualTo(0);
    }

    /// <summary>Timers that the operation creates later, on another thread, are waited for, also several.</summary>
    [Test]
    public async Task StartAndWait_TimersCreatedLater_WaitsForAll(CancellationToken cancellationToken)
    {
        var time = new ObservableFakeTimeProvider(Start);
        using var gate = new SemaphoreSlim(0);

        var waiting = time.StartAndWaitForTimersCreatedAsync(
            async () =>
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10), time);
                await Task.Delay(OneSecond, time, timeout.Token).ConfigureAwait(false);
            },
            2,
            cancellationToken);

        await Assert.That(waiting.IsCompleted).IsFalse();
        gate.Release();
        var operation = await waiting;

        await Assert.That(operation.IsCompleted).IsFalse();
        time.Advance(OneSecond);
        await operation;
        await Assert.That(time.PendingWaitCount).IsEqualTo(0);
    }

    /// <summary>An operation that creates its timer and completes at once is returned completed.</summary>
    [Test]
    public async Task StartAndWait_TimerCreatedAndOperationCompleted_ReturnsTheCompletedOperation(CancellationToken cancellationToken)
    {
        var time = new ObservableFakeTimeProvider(Start);

        var operation = await time.StartAndWaitForTimersCreatedAsync(
            () =>
            {
                time.CreateTimer(static _ => { }, state: null, OneSecond, Timeout.InfiniteTimeSpan).Dispose();
                return Task.CompletedTask;
            },
            1,
            cancellationToken);

        await Assert.That(operation.IsCompletedSuccessfully).IsTrue();
    }

    /// <summary>An operation that completes without creating the timers fails the call at once, and says how many it
    /// created.</summary>
    [Test]
    public async Task StartAndWait_OperationCompletesFirst_ThrowsInvalidOperation(CancellationToken cancellationToken)
    {
        var time = new ObservableFakeTimeProvider(Start);

        var exception = await Assert.That(async () => await time.StartAndWaitForTimersCreatedAsync(
                async () =>
                {
                    await Task.Yield();
                    time.CreateTimer(static _ => { }, state: null, OneSecond, Timeout.InfiniteTimeSpan).Dispose();
                },
                2,
                cancellationToken))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(exception!.Message).IsEqualTo("The operation completed before 2 timer(s) were created after it started: 1 timer(s) were created.");
        await Assert.That(time.PendingWaitCount).IsEqualTo(0);
    }

    /// <summary>An operation that faults or is canceled before its timers exist fails the call with its own exception.</summary>
    [Test]
    public async Task StartAndWait_OperationFailsFirst_ThrowsItsException(CancellationToken cancellationToken)
    {
        var time = new ObservableFakeTimeProvider(Start);
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        var fault = await Assert.That(async () => await time.StartAndWaitForTimersCreatedAsync(
                static () => Task.FromException(new InvalidOperationException("connection refused")), 1, cancellationToken))
            .ThrowsExactly<InvalidOperationException>();
        await Assert.That(async () => await time.StartAndWaitForTimersCreatedAsync(
                () => Task.FromCanceled(canceled.Token), 1, cancellationToken))
            .Throws<OperationCanceledException>();

        await Assert.That(fault!.Message).IsEqualTo("connection refused");
        await Assert.That(time.PendingWaitCount).IsEqualTo(0);
    }

    /// <summary>When the token ends the wait while the operation runs, the cancellation says how many timers were
    /// created since the start, and the operation keeps running.</summary>
    [Test]
    public async Task StartAndWait_CanceledWhileTheOperationRuns_SaysHowManyWereCreated(CancellationToken cancellationToken)
    {
        var time = new ObservableFakeTimeProvider(Start);
        _ = time.CreateTimer(static _ => { }, state: null, OneSecond, Timeout.InfiniteTimeSpan);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task? running = null;

        // The operation cancels the wait's token as it starts, so the wait ends while the operation runs.
        var exception = await Assert.That(async () => await time.StartAndWaitForTimersCreatedAsync(
                () => running = CancelThenRunAsync(cts, stop.Token),
                1,
                cts.Token))
            .ThrowsExactly<OperationCanceledException>();

        await Assert.That(exception!.Message).IsEqualTo(
            "Waited for 1 timer(s) created after the operation started, but 0 timer(s) were created before the wait was canceled; the operation is still running.");
        await Assert.That(exception.CancellationToken).IsEqualTo(cts.Token);
        await Assert.That(running!.IsCompleted).IsFalse();
        await Assert.That(time.PendingWaitCount).IsEqualTo(0);
        await stop.CancelAsync();
    }

    /// <summary>A token canceled while the operation runs ends the call also when the operation creates the timers after
    /// the cancellation: the token is checked first, as in <c>WaitUntilAsync</c>, and the operation keeps running.</summary>
    [Test]
    public async Task StartAndWait_CanceledBeforeTheTimersWhileTheOperationRuns_ThrowsCanceled(CancellationToken cancellationToken)
    {
        var time = new ObservableFakeTimeProvider(Start);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task? running = null;

        var exception = await Assert.That(async () => await time.StartAndWaitForTimersCreatedAsync(
                () =>
                {
                    CancelThenCreateTimer(cts, time);
                    return running = Task.Delay(Timeout.InfiniteTimeSpan, stop.Token);
                },
                1,
                cts.Token))
            .ThrowsExactly<OperationCanceledException>();

        await Assert.That(exception!.Message).IsEqualTo(
            "Waited for 1 timer(s) created after the operation started; 1 timer(s) were created, but the token was canceled first; the operation is still running.");
        await Assert.That(exception.CancellationToken).IsEqualTo(cts.Token);
        await Assert.That(running!.IsCompleted).IsFalse();
        await Assert.That(time.PendingWaitCount).IsEqualTo(0);
        await stop.CancelAsync();
    }

    /// <summary>A token canceled after the operation completed, with its timers created, does not hide the completed
    /// operation: the count decides.</summary>
    [Test]
    public async Task StartAndWait_CanceledAfterTheOperationCompletedWithItsTimers_ReturnsIt(CancellationToken cancellationToken)
    {
        var time = new ObservableFakeTimeProvider(Start);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var operation = await time.StartAndWaitForTimersCreatedAsync(
            () =>
            {
                CancelThenCreateTimer(cts, time);
                return Task.CompletedTask;
            },
            1,
            cts.Token);

        await Assert.That(operation.IsCompletedSuccessfully).IsTrue();
    }

    /// <summary>A token that is already canceled stops the call before the operation starts.</summary>
    [Test]
    public async Task StartAndWait_PreCanceledToken_DoesNotStart(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableTimeProvider(new FakeTimeProvider());
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var started = false;

        var exception = await Assert.That(async () => await time.StartAndWaitForTimersCreatedAsync(
                () =>
                {
                    started = true;
                    return Task.CompletedTask;
                },
                1,
                cts.Token))
            .ThrowsExactly<OperationCanceledException>();

        await Assert.That(exception!.Message).IsEqualTo("The token was canceled before the operation started.");
        await Assert.That(exception.CancellationToken).IsEqualTo(cts.Token);
        await Assert.That(started).IsFalse();
    }

    /// <summary>A null start, a count below one, a start that returns null, and a start that throws are rejected.</summary>
    [Test]
    public async Task StartAndWait_InvalidStart_Throws(CancellationToken cancellationToken)
    {
        var time = new ObservableTimeProvider(new FakeTimeProvider());

        await Assert.That(async () => await time.StartAndWaitForTimersCreatedAsync(null!, 1, cancellationToken))
            .ThrowsExactly<ArgumentNullException>();
        var count = await Assert.That(async () => await time.StartAndWaitForTimersCreatedAsync(static () => Task.CompletedTask, 0, cancellationToken))
            .ThrowsExactly<ArgumentOutOfRangeException>();
        var returnsNull = await Assert.That(async () => await time.StartAndWaitForTimersCreatedAsync(static () => Array.Empty<Task>().FirstOrDefault()!, 1, cancellationToken))
            .ThrowsExactly<InvalidOperationException>();
        var throws = await Assert.That(async () => await time.StartAndWaitForTimersCreatedAsync(
                static () => throw new FormatException("bad request"), 1, cancellationToken))
            .ThrowsExactly<FormatException>();

        await Assert.That(count!.ParamName).IsEqualTo("count");
        await Assert.That(returnsNull!.Message).IsEqualTo("The start delegate returned null instead of the operation's task.");
        await Assert.That(throws!.Message).IsEqualTo("bad request");
        await Assert.That(time.PendingWaitCount).IsEqualTo(0);
    }

    /// <summary>Cancels <paramref name="wait"/>, then creates a timer on <paramref name="time"/>: a start that cancels the
    /// wait before it creates its timer.</summary>
    private static void CancelThenCreateTimer(CancellationTokenSource wait, ObservableTimeProvider time)
    {
        wait.Cancel();
        time.CreateTimer(static _ => { }, state: null, OneSecond, Timeout.InfiniteTimeSpan).Dispose();
    }

    /// <summary>Cancels <paramref name="wait"/>, then runs until <paramref name="stop"/> is canceled, creating no timer.</summary>
    private static async Task CancelThenRunAsync(CancellationTokenSource wait, CancellationToken stop)
    {
        await wait.CancelAsync().ConfigureAwait(false);
        await Task.Delay(Timeout.InfiniteTimeSpan, stop).ConfigureAwait(false);
    }

    /// <summary>A publish that waits at a gate for at most <paramref name="budget"/> of the provider's time.</summary>
    /// <returns>Whether the gate opened within the budget.</returns>
    private static async Task<bool> PublishAsync(SemaphoreSlim gate, TimeProvider time, TimeSpan budget, CancellationToken cancellationToken)
    {
        using var deadline = new CancellationTokenSource(budget, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken);
        try
        {
            await gate.WaitAsync(linked.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            return false;
        }
    }
}
