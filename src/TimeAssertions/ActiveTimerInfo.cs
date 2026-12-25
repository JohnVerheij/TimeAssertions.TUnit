using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace TimeAssertions;

/// <summary>
/// An immutable description of a timer tracked by <see cref="ObservableTimeProvider"/>: the
/// schedule it was created with, or last changed to. Used to render a deterministic
/// "named survivor" diagnostic when a leak assertion fails, so a failure names <em>which</em>
/// timer remained active by its schedule rather than reporting a bare count.
/// </summary>
/// <param name="DueTime">The delay before the timer's first (or next) callback, as supplied to
/// <see cref="TimeProvider.CreateTimer(TimerCallback, object?, TimeSpan, TimeSpan)"/>, the most
/// recent <see cref="ITimer.Change(TimeSpan, TimeSpan)"/>, or the timer's period once it has fired
/// (a periodic timer re-arms at its period; a non-periodic one, with a period of zero or
/// <see cref="Timeout.InfiniteTimeSpan"/>, is disabled after its fire). A value of
/// <see cref="Timeout.InfiniteTimeSpan"/> indicates a timer whose callback is currently disabled. An advance of the
/// clock does not shorten it; <see cref="RemainingTime"/> tells what is left.</param>
/// <param name="Period">The interval between successive callbacks. A value of
/// <see cref="Timeout.InfiniteTimeSpan"/> indicates a one-shot timer that does not repeat.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct ActiveTimerInfo(TimeSpan DueTime, TimeSpan Period)
{
    /// <summary>
    /// Gets the number of times this timer's callback has fired since it was created, as observed by
    /// <see cref="ObservableTimeProvider"/>. Zero for a timer that has not yet fired (the default
    /// when the value is constructed by name). With a <c>FakeTimeProvider</c> a fire is counted each
    /// time test code advances fake time past the timer's due (or period) boundary.
    /// </summary>
    public long TimesFired { get; init; }

    /// <summary>
    /// Gets the time left until the timer fires, as <see cref="ObservableTimeProvider.MeasureActiveTimers"/> measured it on
    /// an <see cref="ObservableFakeTimeProvider"/>: after an advance of 3 seconds, 7 seconds of a timer set to 10. Right after
    /// the timer was set it equals <see cref="DueTime"/>, and it is zero when the timer is due and has yet to fire. A periodic
    /// timer is due one period after the time it was due before, so after an advance of two and a half periods half a period
    /// is left.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see langword="null"/> when it was not measured: on a value from <see cref="ObservableTimeProvider.ActiveTimers"/>,
    /// which does not read the clock, and on one constructed by name. Also <see langword="null"/> when a measurement cannot
    /// tell: the timer is disabled, or the provider is not an <see cref="ObservableFakeTimeProvider"/>, which knows where its
    /// clock stands because it moves the clock itself.
    /// </para>
    /// <para>
    /// On an <see cref="ObservableFakeTimeProvider"/> it is <see langword="null"/> while <c>AutoAdvanceAmount</c> is set, since
    /// a read would then move the clock. A single timer can have none until it is set again: when the clock moved while the
    /// timer was being set, when another thread than the one that advanced the clock fired a periodic timer, and when the
    /// clock was moved through <see cref="ObservableFakeTimeProvider.Fake"/>. The provider cannot notice moves through it
    /// that together leave the clock where it was, and the value is then wrong.
    /// </para>
    /// <para>
    /// A callback that moves the clock makes a <c>FakeTimeProvider</c> count its timer's next period from the time the callback
    /// returns. The value follows that once the callback has returned.
    /// </para>
    /// </remarks>
    public TimeSpan? RemainingTime { get; init; }
}
