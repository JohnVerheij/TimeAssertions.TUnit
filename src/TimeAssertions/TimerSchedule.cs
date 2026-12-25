using System;
using System.Threading;

namespace TimeAssertions;

/// <summary>
/// The schedule a timer was given when it was created or changed: its due time and period and, on the clock of an
/// <see cref="ObservableFakeTimeProvider"/>, the moment it is due. It follows what a <c>FakeTimeProvider</c> does with the
/// timer: a periodic timer is due one period after the time it was due, not after the time it fired, so an advance of two and
/// a half periods leaves half a period.
/// </summary>
/// <remarks>Not thread-safe: the owning timer uses it under the provider's lock. A clock time is <see langword="null"/> when
/// it is not known, and always on another clock.</remarks>
/// <param name="dueTime">The due time.</param>
/// <param name="period">The period.</param>
/// <param name="setAt">The clock's time just before the timer was given the schedule.</param>
internal sealed class TimerSchedule(TimeSpan dueTime, TimeSpan period, ClockTime? setAt)
{
    /// <summary>The clock's time just before the timer was given the schedule.</summary>
    private readonly long? _setAt = setAt?.Exact;

    /// <summary>The thread that gave the timer the schedule.</summary>
    private readonly int _setBy = Environment.CurrentManagedThreadId;

    /// <summary>The earliest time at which the timer can fire next, or <see langword="null"/> when that is unknown.</summary>
    private long? _earliest = setAt?.Earliest + dueTime.Ticks;

    /// <summary>When the timer is due next, or <see langword="null"/> when it is disabled or that is unknown.</summary>
    private long? _dueAt = AsTaken(dueTime) == Timeout.InfiniteTimeSpan ? null : setAt?.Exact + dueTime.Ticks;

    /// <summary>When the timer fired last, or <see langword="null"/> when it did not, or when nothing tells from which time the
    /// fake clock counts the next period.</summary>
    private long? _firedAt;

    /// <summary>Gets whether the schedule was given to a timer to make it fire, rather than to disable it.</summary>
    public bool Arms { get; } = AsTaken(dueTime) != Timeout.InfiniteTimeSpan;

    /// <summary>Gets the due time: the one that was set and, once the timer has fired, the period of a periodic timer or
    /// <see cref="Timeout.InfiniteTimeSpan"/> for a one-shot timer, which is then disabled.</summary>
    public TimeSpan DueTime { get; private set; } = AsTaken(dueTime);

    /// <summary>Gets whether the timer is due at some time: it has a due time and, when it is a one-shot timer, has not fired.</summary>
    public bool IsPending => DueTime != Timeout.InfiniteTimeSpan;

    /// <summary>Gets the period.</summary>
    public TimeSpan Period { get; } = AsTaken(period);

    /// <summary>Gets whether the schedule makes the timer keep firing. Per the
    /// <see cref="TimeProvider.CreateTimer(TimerCallback, object?, TimeSpan, TimeSpan)"/> contract, a period of either
    /// <see cref="Timeout.InfiniteTimeSpan"/> or <see cref="TimeSpan.Zero"/> means that it does not.</summary>
    public bool IsPeriodic => Arms && Period > TimeSpan.Zero;

    /// <summary>Forgets when the timer is due if the clock moved while the timer was being given the schedule: the timer
    /// counts from either time, and nothing tells which.</summary>
    /// <param name="now">The clock's time just after the timer was given the schedule.</param>
    public void Confirm(ClockTime? now)
    {
        if (now?.Exact != _setAt)
        {
            _dueAt = null;
        }
    }

    /// <summary>Tells whether the timer can have fired since it was given the schedule: not when the schedule disables it, and
    /// not before it is due.</summary>
    /// <param name="latest">The latest time the clock can have.</param>
    /// <returns><see langword="false"/> when the timer cannot have fired, otherwise <see langword="true"/>.</returns>
    public bool CanHaveFired(long? latest) => Arms && !(_earliest > latest);

    /// <summary>Tells whether the timer can be due while its fire has yet to be recorded.</summary>
    /// <param name="latest">The latest time the clock can have.</param>
    /// <returns><see langword="true"/> when the timer can be due, otherwise, and when nothing is known,
    /// <see langword="false"/>.</returns>
    public bool CanBeDue(long? latest) => IsPending && _earliest <= latest;

    /// <summary>
    /// Moves on to the next fire. That is due a known time from now when the timer fired on the thread that made it due: the
    /// one that moved the clock, or that set the timer to fire at once. On another thread the clock can move just before or
    /// after the callback, which changes when a <c>FakeTimeProvider</c> fires the timer next, and nothing tells.
    /// </summary>
    /// <param name="firedAt">The clock's time as the timer fired.</param>
    /// <param name="isMover">Whether the current thread moved the clock last.</param>
    public void Fire(long? firedAt, bool isMover)
    {
        // A fire before the timer is due is one of an older schedule.
        var isSetter = firedAt == _setAt && _setBy == Environment.CurrentManagedThreadId;
        _firedAt = (isMover || isSetter) && !(_dueAt > firedAt) ? firedAt : null;
        if (!IsPeriodic)
        {
            DueTime = Timeout.InfiniteTimeSpan;
            _dueAt = null;
            return;
        }

        DueTime = Period;
        if (_firedAt is null)
        {
            _dueAt = null;
            return;
        }

        _dueAt += Period.Ticks;
        _earliest += Period.Ticks;
    }

    /// <summary>Counts the period from the time the callback returned when the clock moved while it ran, as a
    /// <c>FakeTimeProvider</c> then does.</summary>
    /// <param name="now">The clock's time as the callback returned.</param>
    public void CallbackReturned(long? now)
    {
        if (_firedAt is not null && now != _firedAt)
        {
            _dueAt = now + Period.Ticks;
            _earliest = _dueAt ?? _earliest;
        }
    }

    /// <summary>Forgets when the timer is due, after a move of the clock that the provider did not see.</summary>
    public void ForgetTimes()
    {
        _dueAt = null;
        _earliest = null;
    }

    /// <summary>Gets the time left until the timer is due.</summary>
    /// <param name="now">The clock's time.</param>
    /// <returns>The time left: zero when the timer is due and has yet to fire. <see langword="null"/> when it is not known, or
    /// the timer is disabled.</returns>
    public TimeSpan? Remaining(long? now) => _dueAt - now is { } left ? TimeSpan.FromTicks(Math.Max(0, left)) : null;

    /// <summary>Gets a due time or a period as a timer takes it when it tells whether that is infinite: it drops the part below
    /// a millisecond, so -1.5 ms counts as <see cref="Timeout.InfiniteTimeSpan"/>.</summary>
    /// <param name="time">The due time or the period.</param>
    /// <returns><see cref="Timeout.InfiniteTimeSpan"/> when the timer takes it as that, otherwise the time itself.</returns>
    private static TimeSpan AsTaken(TimeSpan time)
        => time.Ticks / TimeSpan.TicksPerMillisecond == Timeout.Infinite ? Timeout.InfiniteTimeSpan : time;
}
