using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Time.Testing;
using TimeAssertions;
using TUnit.Assertions.Enums;

namespace TimeAssertions.Tests;

/// <summary>
/// Tests for <see cref="ObservableTimeProvider.MeasureActiveTimers"/>: the time left on a timer follows what the fake clock
/// itself does with the timer, and it is <see langword="null"/> where it cannot be known. Setting a timer, and listing the
/// timers with <see cref="ObservableTimeProvider.ActiveTimers"/>, leave the clock alone.
/// </summary>
[Category("Smoke")]
[Timeout(10_000)]
internal sealed class TimerRemainingTimeTests
{
    private static readonly TimeSpan TwoSeconds = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ThreeSeconds = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SevenSeconds = TimeSpan.FromSeconds(7);
    private static readonly TimeSpan TenSeconds = TimeSpan.FromSeconds(10);

    private static TimeSpan? RemainingOnly(ObservableTimeProvider time) => time.MeasureActiveTimers().Single().RemainingTime;

    /// <summary>Gets how many more timers were armed than one-shot timers fired: the timers that are pending when none is
    /// periodic. A settle waits until it is back at its value before the advance.</summary>
    private static long ArmedNotFired(ObservableTimeProvider time) => time.TimersArmedCount - time.OneShotFireCount;

    /// <summary>An advance shortens the time left and leaves the due time as it was set.</summary>
    [Test]
    public async Task Advance_ShortensTheTimeLeft_NotTheDueTime(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        using var timer = time.CreateTimer(static _ => { }, state: null, TenSeconds, Timeout.InfiniteTimeSpan);
        await Assert.That(RemainingOnly(time)).IsEqualTo(TenSeconds);

        time.Advance(ThreeSeconds);

        await Assert.That(RemainingOnly(time)).IsEqualTo(SevenSeconds);
        await Assert.That(time.ActiveTimers[0].DueTime).IsEqualTo(TenSeconds);
        await Assert.That(time.NextTimerDueTime).IsEqualTo(TenSeconds);
    }

    /// <summary>The time left predicts the next fire: for every combination of due time, period and advance, the timer does
    /// not fire one tick before it and fires at it.</summary>
    [Test]
    public async Task RemainingTime_PredictsTheNextFire(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TimeSpan[] dueTimes = [TimeSpan.Zero, TimeSpan.FromTicks(1), TimeSpan.FromMilliseconds(700), ThreeSeconds];
        TimeSpan[] periods = [TimeSpan.FromTicks(15_001), TimeSpan.FromMilliseconds(300), TwoSeconds];
        TimeSpan[] advances = [TimeSpan.Zero, TimeSpan.FromTicks(1), TimeSpan.FromMilliseconds(699.5), ThreeSeconds, TimeSpan.FromSeconds(5)];
        var wrong = new List<string>();

        foreach (var (dueTime, period, advance) in
            from dueTime in dueTimes
            from period in periods
            from advance in advances
            select (dueTime, period, advance))
        {
            var time = new ObservableFakeTimeProvider();
            using var timer = time.CreateTimer(static _ => { }, state: null, dueTime, period);
            time.Advance(advance);

            var remaining = RemainingOnly(time)!.Value;
            var fired = time.TimerFireCount;
            time.Advance(remaining - TimeSpan.FromTicks(1));
            var early = time.TimerFireCount - fired;
            time.Advance(TimeSpan.FromTicks(1));
            var after = time.TimerFireCount - fired;
            if (early is not 0 || after is not 1)
            {
                wrong.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"due {dueTime}, period {period}, advance {advance}: {remaining} left, {early} early, {after} in all"));
            }
        }

        await Assert.That(wrong).IsEmpty();
    }

    /// <summary>One advance over two and a half periods leaves half a period: the timer is due one period after the time it
    /// was due, not after the end of the advance.</summary>
    [Test]
    public async Task Periodic_AdvanceOverSeveralPeriods_LeavesTheRestOfThePeriod(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        using var timer = time.CreateTimer(static _ => { }, state: null, TwoSeconds, TwoSeconds);

        time.Advance(TimeSpan.FromSeconds(5));

        await Assert.That(time.TimerFireCount).IsEqualTo(2);
        await Assert.That(RemainingOnly(time)).IsEqualTo(TimeSpan.FromSeconds(1));
        await Assert.That(time.ActiveTimers[0].DueTime).IsEqualTo(TwoSeconds);
    }

    /// <summary>Nothing is left on a timer that will not fire: a fired one-shot timer, and one created or changed to
    /// disabled.</summary>
    [Test]
    public async Task DisabledTimer_HasNoTimeLeft(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        using var fired = time.CreateTimer(static _ => { }, state: null, TwoSeconds, Timeout.InfiniteTimeSpan);
        using var created = time.CreateTimer(static _ => { }, state: null, Timeout.InfiniteTimeSpan, TwoSeconds);
        using var changed = time.CreateTimer(static _ => { }, state: null, TenSeconds, TwoSeconds);
        time.Advance(TwoSeconds);
        changed.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        await Assert.That(time.MeasureActiveTimers().Select(static timer => timer.RemainingTime)).IsEquivalentTo(new TimeSpan?[] { null, null, null });
    }

    /// <summary>A timer drops the part of a due time or a period below a millisecond, so -1.5 ms counts as
    /// <see cref="Timeout.InfiniteTimeSpan"/>: it disables the timer, and none is pending.</summary>
    [Test]
    [Arguments(-10_000)]
    [Arguments(-10_001)]
    [Arguments(-19_999)]
    public async Task TimeThatCountsAsInfinite_DisablesTheTimer(int ticks, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var infinite = TimeSpan.FromTicks(ticks);
        var time = new ObservableFakeTimeProvider();
        using var created = time.CreateTimer(static _ => { }, state: null, infinite, infinite);
        using var changed = time.CreateTimer(static _ => { }, state: null, TwoSeconds, TwoSeconds);
        changed.Change(infinite, infinite);

        var disabled = new ActiveTimerInfo(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        await Assert.That(time.MeasureActiveTimers()).IsEquivalentTo([disabled, disabled]);
        await Assert.That(time.NextTimerDueTime).IsNull();
        await Assert.That(time.TimersArmedCount).IsEqualTo(1);

        time.Advance(TenSeconds);
        await Assert.That(time.TimerFireCount).IsEqualTo(0);
    }

    /// <summary>The wrapped provider gets the times as they were given, so it is the one that accepts or rejects them, when a
    /// timer is created as well as when it is changed.</summary>
    [Test]
    public async Task WrappedProvider_GetsTheTimesAsGiven(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var countsAsInfinite = TimeSpan.FromTicks(-15_000);
        var withATick = TwoSeconds + TimeSpan.FromTicks(1);
        var wrapped = new ManualTimeProvider();
        var time = new ObservableTimeProvider(wrapped);

        using var timer = time.CreateTimer(static _ => { }, state: null, countsAsInfinite, countsAsInfinite);
        timer.Change(countsAsInfinite, withATick);
        timer.Change(withATick, countsAsInfinite);

        await Assert.That(wrapped.Schedules).IsEquivalentTo(
            [(countsAsInfinite, countsAsInfinite), (countsAsInfinite, withATick), (withATick, countsAsInfinite)],
            CollectionOrdering.Matching);
    }

    /// <summary>The times next to the ones that count as infinite: a due time above -1 ms fires at once, and one of -2 ms is
    /// rejected, after which no timer is listed.</summary>
    [Test]
    public async Task TimeNextToInfinite_FiresAtOnceOrIsRejected(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();

        await Assert.That(() => time.CreateTimer(static _ => { }, state: null, TimeSpan.FromTicks(-20_000), TwoSeconds))
            .ThrowsExactly<ArgumentOutOfRangeException>();
        await Assert.That(time.ActiveTimers).IsEmpty();

        using var timer = time.CreateTimer(static _ => { }, state: null, TimeSpan.FromTicks(-9_999), Timeout.InfiniteTimeSpan);
        await Assert.That(time.TimerFireCount).IsEqualTo(1);
    }

    /// <summary>A change counts from the moment it was made, also for a timer that is disabled or partly run down.</summary>
    [Test]
    public async Task Change_CountsFromTheChange(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        using var timer = time.CreateTimer(static _ => { }, state: null, TenSeconds, Timeout.InfiniteTimeSpan);
        time.Advance(ThreeSeconds);

        timer.Change(TenSeconds, Timeout.InfiniteTimeSpan);
        await Assert.That(RemainingOnly(time)).IsEqualTo(TenSeconds);

        time.Advance(ThreeSeconds);
        await Assert.That(RemainingOnly(time)).IsEqualTo(SevenSeconds);
    }

    /// <summary>A periodic timer changed to be due at once fires during the change, and a whole period is left.</summary>
    [Test]
    public async Task Change_DueAtOnce_LeavesAWholePeriod(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        using var timer = time.CreateTimer(static _ => { }, state: null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        timer.Change(TimeSpan.Zero, TenSeconds);
        time.Advance(ThreeSeconds);

        await Assert.That(time.TimerFireCount).IsEqualTo(1);
        await Assert.That(RemainingOnly(time)).IsEqualTo(SevenSeconds);
    }

    /// <summary>A callback that moves the clock: the fake counts the next period from the time the callback returned, and so
    /// does the time left. A callback that also sets its own timer keeps the schedule it set.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task CallbackMovesTheClock_CountsAsTheFakeDoes(bool changesItself, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        ITimer? timer = null;
        var runs = 0;
        timer = time.CreateTimer(
            _ =>
            {
                if (runs++ is not 0)
                {
                    return;
                }

                if (changesItself)
                {
                    timer!.Change(SevenSeconds, Timeout.InfiniteTimeSpan);
                }

                time.Advance(ThreeSeconds);
            },
            state: null,
            TenSeconds,
            TenSeconds);

        time.Advance(TenSeconds);

        var remaining = RemainingOnly(time)!.Value;
        await Assert.That(remaining).IsEqualTo(changesItself ? TimeSpan.FromSeconds(4) : TenSeconds);
        time.Advance(remaining - TimeSpan.FromTicks(1));
        await Assert.That(time.TimerFireCount).IsEqualTo(1);
        time.Advance(TimeSpan.FromTicks(1));
        await Assert.That(time.TimerFireCount).IsEqualTo(2);
        await timer.DisposeAsync();
    }

    /// <summary>Two providers over one fake clock: a periodic timer that a change fires at once and whose callback moves the
    /// clock. The fake counted the period from the change, before the callback ran, and so does the provider that moves the
    /// clock. The provider around it does not know the time left.</summary>
    [Test]
    public async Task StackedProviders_ChangeFiresACallbackThatMovesTheClock_AgreesWithTheFake(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inner = new ObservableFakeTimeProvider();
        var outer = new ObservableTimeProvider(inner);
        var runs = 0;
        using var timer = outer.CreateTimer(
            _ =>
            {
                if (runs++ is 0)
                {
                    inner.Advance(ThreeSeconds);
                }
            },
            state: null,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan);

        timer.Change(TimeSpan.Zero, TenSeconds);

        await Assert.That(runs).IsEqualTo(1);
        await Assert.That(RemainingOnly(inner)).IsEqualTo(SevenSeconds);
        await Assert.That(RemainingOnly(outer)).IsNull();
        inner.Advance(SevenSeconds);
        await Assert.That(runs).IsEqualTo(2);
    }

    /// <summary>A timer that is due but has yet to fire, seen from the callback of a timer that was due before it in the same
    /// advance, has no time left: zero, not a negative duration.</summary>
    [Test]
    public async Task DueButNotFiredYet_IsZero(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        TimeSpan? seen = null;
        using var first = time.CreateTimer(
            _ => seen = time.MeasureActiveTimers().Single(static timer => timer.DueTime == ThreeSeconds).RemainingTime,
            state: null,
            TwoSeconds,
            Timeout.InfiniteTimeSpan);
        using var second = time.CreateTimer(static _ => { }, state: null, ThreeSeconds, Timeout.InfiniteTimeSpan);

        time.Advance(TenSeconds);

        await Assert.That(seen).IsEqualTo(TimeSpan.Zero);
    }

    /// <summary>With <see cref="FakeTimeProvider.AutoAdvanceAmount"/> set, a read would move the clock: the time left is
    /// unknown, and neither creating a timer nor measuring the timers moves the clock. Once the setting is off the time left
    /// is known again if nothing read the clock, and unknown until the timer is set again if a read moved it.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AutoAdvance_TimeLeftIsUnknown_AndTheClockIsNotMoved(bool readsTheClock, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        var start = time.GetUtcNow();
        using var before = time.CreateTimer(static _ => { }, state: null, TenSeconds, Timeout.InfiniteTimeSpan);
        time.Fake.AutoAdvanceAmount = ThreeSeconds;

        using var meanwhile = time.CreateTimer(static _ => { }, state: null, SevenSeconds, Timeout.InfiniteTimeSpan);
        var listed = time.MeasureActiveTimers();
        if (readsTheClock)
        {
            _ = time.GetUtcNow();
        }

        time.Fake.AutoAdvanceAmount = TimeSpan.Zero;

        await Assert.That(listed.Select(static timer => timer.RemainingTime)).IsEquivalentTo(new TimeSpan?[] { null, null });
        await Assert.That(time.GetUtcNow() - start).IsEqualTo(readsTheClock ? ThreeSeconds : TimeSpan.Zero);
        await Assert.That(time.MeasureActiveTimers().Select(static timer => timer.RemainingTime))
            .IsEquivalentTo(readsTheClock ? new TimeSpan?[] { null, null } : [TenSeconds, SevenSeconds]);

        meanwhile.Change(SevenSeconds, Timeout.InfiniteTimeSpan);
        await Assert.That(time.MeasureActiveTimers().Single(static timer => timer.DueTime == SevenSeconds).RemainingTime).IsEqualTo(SevenSeconds);
    }

    /// <summary>A periodic timer that fires while <see cref="FakeTimeProvider.AutoAdvanceAmount"/> is set: its callback may
    /// read the clock and so move it, which changes when the fake fires the timer again, so the time left stays
    /// unknown.</summary>
    [Test]
    public async Task AutoAdvance_PeriodicFire_StaysUnknown(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        using var timer = time.CreateTimer(_ => time.GetUtcNow(), state: null, TwoSeconds, TwoSeconds);
        time.Fake.AutoAdvanceAmount = TimeSpan.FromMilliseconds(500);

        time.Advance(TwoSeconds);
        time.Fake.AutoAdvanceAmount = TimeSpan.Zero;

        await Assert.That(time.TimerFireCount).IsEqualTo(1);
        await Assert.That(RemainingOnly(time)).IsNull();
    }

    /// <summary>Another thread that advances the clock while a timer is being created or changed: the timer may count from
    /// either time, so the time left is unknown, not a guess.</summary>
    [Test]
    public async Task ClockMovedWhileTheTimerIsSet_TimeLeftIsUnknown(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fake = new MovingFakeTimeProvider { MoveBy = ThreeSeconds };
        var time = fake.Observe();

        using var timer = time.CreateTimer(static _ => { }, state: null, TenSeconds, Timeout.InfiniteTimeSpan);
        await Assert.That(RemainingOnly(time)).IsNull();

        fake.MoveBy = TimeSpan.Zero;
        timer.Change(TenSeconds, Timeout.InfiniteTimeSpan);
        await Assert.That(RemainingOnly(time)).IsEqualTo(TenSeconds);

        fake.MoveBy = ThreeSeconds;
        timer.Change(TenSeconds, Timeout.InfiniteTimeSpan);
        await Assert.That(RemainingOnly(time)).IsNull();
    }

    /// <summary>A timer that another thread sets while an advance is firing timers: the clock has moved by then, so the timer
    /// counts from the end of the advance.</summary>
    [Test]
    public async Task TimerSetWhileAnAdvanceFiresTimers_CountsFromTheAdvance(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        ITimer? set = null;
        using var first = time.CreateTimer(
            _ => OnAnotherThread(() => set = time.CreateTimer(static _ => { }, state: null, TenSeconds, Timeout.InfiniteTimeSpan)),
            state: null,
            TwoSeconds,
            Timeout.InfiniteTimeSpan);

        time.Advance(ThreeSeconds);

        await Assert.That(time.MeasureActiveTimers().Single(static timer => timer.DueTime == TenSeconds).RemainingTime).IsEqualTo(TenSeconds);
        time.Advance(TenSeconds - TimeSpan.FromTicks(1));
        await Assert.That(time.TimerFireCount).IsEqualTo(1);
        time.Advance(TimeSpan.FromTicks(1));
        await Assert.That(time.TimerFireCount).IsEqualTo(2);
        await set!.DisposeAsync();
    }

    /// <summary>A move of the clock that does not go through the provider makes the time left unknown, for the timers that
    /// were set before the provider noticed it. From then on a timer that is set again counts as always.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ClockMovedThroughTheFake_TimeLeftIsUnknownUntilSetAgain(bool adjusts, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        using var timer = time.CreateTimer(static _ => { }, state: null, TenSeconds, TenSeconds);
        if (adjusts)
        {
            time.Fake.AdjustTime(time.GetUtcNow() + ThreeSeconds);
        }
        else
        {
            time.Fake.Advance(ThreeSeconds);
        }

        await Assert.That(RemainingOnly(time)).IsNull();
        time.Advance(TenSeconds);
        await Assert.That(time.TimerFireCount).IsEqualTo(1);
        await Assert.That(RemainingOnly(time)).IsNull();

        timer.Change(TenSeconds, TenSeconds);
        time.Advance(ThreeSeconds);
        await Assert.That(RemainingOnly(time)).IsEqualTo(SevenSeconds);
    }

    /// <summary>Setting the clock moves it as an advance does. Back in time is rejected by the fake clock, and nothing
    /// changes.</summary>
    [Test]
    public async Task SetUtcNow_ShortensTheTimeLeft(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        using var timer = time.CreateTimer(static _ => { }, state: null, TenSeconds, Timeout.InfiniteTimeSpan);

        time.SetUtcNow(time.GetUtcNow() + ThreeSeconds);
        await Assert.That(RemainingOnly(time)).IsEqualTo(SevenSeconds);

        await Assert.That(() => time.SetUtcNow(time.GetUtcNow() - TwoSeconds)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(RemainingOnly(time)).IsEqualTo(SevenSeconds);
    }

    /// <summary>With <see cref="FakeTimeProvider.AutoAdvanceAmount"/> set the clock can still be set, and fires the timers that
    /// are due. The provider does not know where the clock was, so the time left on the others is unknown.</summary>
    [Test]
    public async Task SetUtcNow_WithAutoAdvance_FiresTheDueTimers_AndTimeLeftIsUnknown(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        var start = time.GetUtcNow();
        using var due = time.CreateTimer(static _ => { }, state: null, TwoSeconds, Timeout.InfiniteTimeSpan);
        using var later = time.CreateTimer(static _ => { }, state: null, TenSeconds, Timeout.InfiniteTimeSpan);
        time.Fake.AutoAdvanceAmount = ThreeSeconds;

        time.SetUtcNow(start + ThreeSeconds);
        time.Fake.AutoAdvanceAmount = TimeSpan.Zero;

        await Assert.That(time.GetUtcNow() - start).IsEqualTo(ThreeSeconds);
        await Assert.That(time.TimerFireCount).IsEqualTo(1);
        await Assert.That(time.MeasureActiveTimers().Select(static timer => timer.RemainingTime)).IsEquivalentTo(new TimeSpan?[] { null, null });
    }

    /// <summary>The clock can be set to a time with an offset from UTC, as a test does that starts at a local time.</summary>
    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(-5)]
    public async Task SetUtcNow_WithAnOffset_TimeLeftIsKnown(int offsetHours, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        time.SetUtcNow(new DateTimeOffset(2026, 3, 1, 8, 0, 0, TimeSpan.FromHours(offsetHours)));
        using var timer = time.CreateTimer(static _ => { }, state: null, TenSeconds, Timeout.InfiniteTimeSpan);

        time.Advance(ThreeSeconds);

        await Assert.That(RemainingOnly(time)).IsEqualTo(SevenSeconds);
        time.Advance(SevenSeconds);
        await Assert.That(time.TimerFireCount).IsEqualTo(1);
    }

    /// <summary>A timer that another thread sets after the clock was set counts from the new time.</summary>
    [Test]
    public async Task SetUtcNow_ThenATimerOfAnotherThread_TimeLeftIsKnown(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        ITimer? timer = null;

        time.SetUtcNow(time.GetUtcNow() + ThreeSeconds);
        OnAnotherThread(() => timer = time.CreateTimer(static _ => { }, state: null, TenSeconds, Timeout.InfiniteTimeSpan));

        await Assert.That(RemainingOnly(time)).IsEqualTo(TenSeconds);
        await timer!.DisposeAsync();
    }

    /// <summary>A measurement while another thread advances the clock: the advance may not have arrived, so the time left is
    /// unknown for the moment.</summary>
    [Test]
    public async Task MeasuredDuringAnAdvanceOfAnotherThread_IsUnknownForTheMoment(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        TimeSpan? during = ThreeSeconds;
        using var timer = time.CreateTimer(static _ => { }, state: null, TenSeconds, Timeout.InfiniteTimeSpan);
        using var unobserved = time.Fake.CreateTimer(
            _ => OnAnotherThread(() => during = RemainingOnly(time)),
            state: null,
            TwoSeconds,
            Timeout.InfiniteTimeSpan);

        time.Advance(ThreeSeconds);

        await Assert.That(during).IsNull();
        await Assert.That(RemainingOnly(time)).IsEqualTo(SevenSeconds);
    }

    /// <summary>Another thread advances the clock just as it is read for a measurement: that is no unseen move.</summary>
    [Test]
    public async Task ClockAdvancedWhileItIsRead_TimeLeftStaysKnown(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fake = new CountingFakeTimeProvider();
        var time = new ObservableFakeTimeProvider(fake);
        using var timer = time.CreateTimer(static _ => { }, state: null, TenSeconds, Timeout.InfiniteTimeSpan);
        fake.BeforeNextRead = () => OnAnotherThread(() => time.Advance(ThreeSeconds));

        await Assert.That(RemainingOnly(time)).IsEqualTo(SevenSeconds);
        await Assert.That(RemainingOnly(time)).IsEqualTo(SevenSeconds);
    }

    /// <summary>A clock that is adjusted (<see cref="FakeTimeProvider.AdjustTime"/> moves the clock and leaves the timers as
    /// they are) does not make a fired timer look like a pending one: the schedule is what it is without the
    /// adjustments.</summary>
    [Test]
    [Arguments(3600, -3600, 0)]
    [Arguments(3600, -3600, 2)]
    [Arguments(3600, -2, 0)]
    [Arguments(0, -3600, 0)]
    public async Task ClockAdjusted_TheFireStillCounts(int before, int after, int periodSeconds, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        var period = TimeSpan.FromSeconds(periodSeconds);
        using var timer = time.CreateTimer(static _ => { }, state: null, TenSeconds, period);

        time.Fake.AdjustTime(time.GetUtcNow() + TimeSpan.FromSeconds(before));
        timer.Change(TenSeconds, period);
        time.Fake.AdjustTime(time.GetUtcNow() + TimeSpan.FromSeconds(after));
        time.Advance(TenSeconds);

        await Assert.That(time.TimerFireCount).IsEqualTo(1);
        await Assert.That(time.NextTimerDueTime).IsEqualTo(periodSeconds is 0 ? null : period);
        await Assert.That(ArmedNotFired(time)).IsEqualTo(periodSeconds is 0 ? 0 : 1);
    }

    /// <summary>The same when the timer was changed at the moment it was due, by the callback of another timer.</summary>
    [Test]
    public async Task ClockAdjustedAfterAChangeOfADueTimer_TheFireStillCounts(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        ITimer? watchdog = null;
        using var beat = time.CreateTimer(_ => watchdog!.Change(TenSeconds, Timeout.InfiniteTimeSpan), state: null, TenSeconds, Timeout.InfiniteTimeSpan);
        watchdog = time.CreateTimer(static _ => { }, state: null, TenSeconds, Timeout.InfiniteTimeSpan);
        time.Advance(TenSeconds);

        time.Fake.AdjustTime(time.GetUtcNow() - TimeSpan.FromHours(1));
        time.Advance(TenSeconds);

        await Assert.That(time.TimerFireCount).IsEqualTo(2);
        await Assert.That(time.NextTimerDueTime).IsNull();
        await Assert.That(ArmedNotFired(time)).IsEqualTo(0);
        await watchdog.DisposeAsync();
    }

    /// <summary>A timer that is changed at the moment it is due, by the callback of another timer, and fires after a move of the
    /// clock that the provider does not see: the fire is one of the changed schedule.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task DueTimerChanged_ThenAnUnseenMove_TheFireStillCounts(bool autoAdvance, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        ITimer? watchdog = null;
        using var beat = time.CreateTimer(_ => watchdog!.Change(TenSeconds, Timeout.InfiniteTimeSpan), state: null, TenSeconds, Timeout.InfiniteTimeSpan);
        watchdog = time.CreateTimer(static _ => { }, state: null, TenSeconds, Timeout.InfiniteTimeSpan);
        time.Advance(TenSeconds);

        if (autoAdvance)
        {
            time.Fake.AutoAdvanceAmount = TwoSeconds;
            time.Advance(TenSeconds);
        }
        else
        {
            time.Fake.Advance(TenSeconds);
        }

        await Assert.That(time.TimerFireCount).IsEqualTo(2);
        await Assert.That(time.NextTimerDueTime).IsNull();
        await Assert.That(ArmedNotFired(time)).IsEqualTo(0);
        await watchdog.DisposeAsync();
    }

    /// <summary>A periodic timer that is paused and later set to fire at once has a whole period left after that fire, also
    /// when it was paused or fired at the same moment.</summary>
    [Test]
    [Arguments(1, 1)]
    [Arguments(1, 6)]
    [Arguments(2, 2)]
    [Arguments(2, 6)]
    public async Task PausedAndResumedAtOnce_LeavesAWholePeriod(int pausedAt, int resumedAt, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        using var timer = time.CreateTimer(static _ => { }, state: null, TwoSeconds, TwoSeconds);
        time.Advance(TimeSpan.FromSeconds(pausedAt));
        timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        time.Advance(TimeSpan.FromSeconds(resumedAt - pausedAt));

        timer.Change(TimeSpan.Zero, TenSeconds);
        time.Advance(ThreeSeconds);

        await Assert.That(RemainingOnly(time)).IsEqualTo(SevenSeconds);
    }

    /// <summary>A timer, one-shot or periodic, that is set to fire at once just after it fired and, in one case, its callback
    /// moved the clock: it was not due, so the fire is one of the new schedule and a whole period is left.</summary>
    [Test]
    [Arguments(0, 0)]
    [Arguments(3, 0)]
    [Arguments(3, 5)]
    public async Task FiredTimerSetToFireAtOnce_LeavesAWholePeriod(int periodSeconds, int callbackMovesBy, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        var runs = 0;
        using var timer = time.CreateTimer(
            _ =>
            {
                if (runs++ is 0)
                {
                    time.Advance(TimeSpan.FromSeconds(callbackMovesBy));
                }
            },
            state: null,
            TwoSeconds,
            TimeSpan.FromSeconds(periodSeconds));
        time.Advance(TwoSeconds);

        timer.Change(TimeSpan.Zero, TenSeconds);
        time.Advance(ThreeSeconds);

        await Assert.That(runs).IsEqualTo(2);
        await Assert.That(RemainingOnly(time)).IsEqualTo(SevenSeconds);
    }

    /// <summary>A change that the inner timer rejects leaves the countdown of the previous schedule running.</summary>
    [Test]
    public async Task RejectedChange_KeepsTheCountdown(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        using var timer = time.CreateTimer(static _ => { }, state: null, TenSeconds, Timeout.InfiniteTimeSpan);
        time.Advance(ThreeSeconds);

        await Assert.That(() => timer.Change(TimeSpan.FromDays(100), Timeout.InfiniteTimeSpan)).Throws<ArgumentOutOfRangeException>();

        await Assert.That(RemainingOnly(time)).IsEqualTo(SevenSeconds);
    }

    /// <summary>A fake clock far from its start, where a <see langword="double"/> can no longer count ticks: the time left
    /// is still exact.</summary>
    [Test]
    public async Task ClockMovedByAges_IsExactToTheTick(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        using var timer = time.CreateTimer(static _ => { }, state: null, TimeSpan.FromDays(49), TimeSpan.FromDays(49));
        var ages = TimeSpan.FromDays(49 * 300) + TimeSpan.FromTicks(1);

        time.Advance(ages);

        await Assert.That(RemainingOnly(time)).IsEqualTo(TimeSpan.FromDays(49) - TimeSpan.FromTicks(1));
    }

    /// <summary>A value constructed by name has no known time left, as it has no fires.</summary>
    [Test]
    public async Task ConstructedByName_HasNoTimeLeft(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var info = new ActiveTimerInfo(TenSeconds, Timeout.InfiniteTimeSpan);

        await Assert.That(info.RemainingTime).IsNull();
        await Assert.That((info with { RemainingTime = SevenSeconds }).RemainingTime).IsEqualTo(SevenSeconds);
    }

    /// <summary>Setting a timer and listing the timers do not read the fake clock. A read fires the timers that are due on
    /// the reading thread, so a loop that sets a timer, or a wait that lists them, could take the fires of an advance on
    /// another thread, and that advance would return before its timers have fired.</summary>
    [Test]
    public async Task SettingAndListingTimers_DoNotReadTheClock(CancellationToken cancellationToken)
    {
        var fake = new CountingFakeTimeProvider();
        var time = new ObservableFakeTimeProvider(fake);

        using var timer = time.CreateTimer(static _ => { }, state: null, ThreeSeconds, Timeout.InfiniteTimeSpan);
        timer.Change(TenSeconds, Timeout.InfiniteTimeSpan);
        _ = time.ActiveTimers;
        _ = time.NextTimerDueTime;
        await time.WaitUntilAsync(static provider => provider.ActiveTimers.Any(static timer => timer.DueTime == TenSeconds), cancellationToken);
        await Assert.That(fake.Reads).IsEqualTo(0);

        await Assert.That(RemainingOnly(time)).IsEqualTo(TenSeconds);
        await Assert.That(fake.Reads).IsEqualTo(1);
    }

    /// <summary>The value of a listed timer does not hold the time left, so two lists of a timer are equal before and after an
    /// advance, and equal to the schedule constructed by name.</summary>
    [Test]
    public async Task ListedTimers_StayEqualWhenTheClockMoves(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        using var timer = time.CreateTimer(static _ => { }, state: null, TenSeconds, Timeout.InfiniteTimeSpan);
        var before = time.ActiveTimers[0];

        time.Advance(ThreeSeconds);

        await Assert.That(time.ActiveTimers[0]).IsEqualTo(before);
        await Assert.That(before).IsEqualTo(new ActiveTimerInfo(TenSeconds, Timeout.InfiniteTimeSpan));
    }

    /// <summary>On a clock that the provider does not move itself the time left is unknown, and the provider does not read
    /// that clock.</summary>
    [Test]
    public async Task OtherClock_TimeLeftIsUnknown_AndTheClockIsNotRead(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inner = new ManualTimeProvider();
        var time = new ObservableTimeProvider(inner);
        using var timer = time.CreateTimer(static _ => { }, state: null, TwoSeconds, TwoSeconds);
        timer.Change(TenSeconds, TwoSeconds);
        await Assert.That(RemainingOnly(time)).IsNull();

        inner.Fire();

        await Assert.That(RemainingOnly(time)).IsNull();
        await Assert.That(time.ActiveTimers[0].DueTime).IsEqualTo(TwoSeconds);
        await Assert.That(inner.Reads).IsEqualTo(0);
    }

    /// <summary>An advance on another thread fires a timer just before the inner timer applies a change: that fire is one of
    /// the old schedule, so the timer carries the changed schedule and is not taken for a fired one.</summary>
    [Test]
    [Arguments(0)]
    [Arguments(1)]
    public async Task OldScheduleFiresDuringAChange_TheChangedScheduleStands(int periodSeconds, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fake = new MovingFakeTimeProvider();
        var time = fake.Observe();
        var period = TimeSpan.FromSeconds(periodSeconds);
        using var timer = time.CreateTimer(static _ => { }, state: null, TwoSeconds, period);

        fake.MoveBeforeBy = TwoSeconds;
        timer.Change(TenSeconds, period);
        fake.MoveBeforeBy = TimeSpan.Zero;

        await Assert.That(time.TimerFireCount).IsEqualTo(1);
        await Assert.That(time.NextTimerDueTime).IsEqualTo(TenSeconds);
        await Assert.That(RemainingOnly(time)).IsNull();
        time.Advance(TenSeconds);
        await Assert.That(time.TimerFireCount).IsEqualTo(2);
    }

    /// <summary>The same for a change that disables the timer: the fire cannot be one of the new schedule, and the timer is
    /// disabled, also when the change gives it a period.</summary>
    [Test]
    public async Task OldScheduleFiresDuringAChange_TheTimerIsDisabled(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fake = new MovingFakeTimeProvider();
        var time = fake.Observe();
        using var timer = time.CreateTimer(static _ => { }, state: null, TwoSeconds, TwoSeconds);

        fake.MoveBeforeBy = TwoSeconds;
        timer.Change(Timeout.InfiniteTimeSpan, TwoSeconds);

        await Assert.That(time.TimerFireCount).IsEqualTo(1);
        await Assert.That(time.NextTimerDueTime).IsNull();
        await Assert.That(RemainingOnly(time)).IsNull();
    }

    /// <summary>An advance on another thread that fires the new schedule before the change has ended: the timer carries what
    /// follows that fire.</summary>
    [Test]
    public async Task NewScheduleFiresDuringAChange_TheFireCounts(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fake = new MovingFakeTimeProvider();
        var time = fake.Observe();
        using var timer = time.CreateTimer(static _ => { }, state: null, TenSeconds, Timeout.InfiniteTimeSpan);

        fake.MoveBy = ThreeSeconds;
        timer.Change(ThreeSeconds, TwoSeconds);

        await Assert.That(time.TimerFireCount).IsEqualTo(1);
        await Assert.That(time.NextTimerDueTime).IsEqualTo(TwoSeconds);
        await Assert.That(RemainingOnly(time)).IsNull();
    }

    /// <summary>The same when the clock moved through the fake itself, which the provider does not see at once, also when it was
    /// set back an hour before.</summary>
    [Test]
    [Arguments(0)]
    [Arguments(-1)]
    public async Task NewScheduleFiresDuringAChange_AfterAnUnseenMove_TheFireCounts(int adjustHours, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fake = new MovingFakeTimeProvider();
        var time = fake.Observe();
        using var timer = time.CreateTimer(static _ => { }, state: null, TenSeconds, Timeout.InfiniteTimeSpan);
        fake.AdjustTime(fake.Start + TimeSpan.FromHours(adjustHours));

        fake.MoveItselfBy = ThreeSeconds;
        timer.Change(ThreeSeconds, TwoSeconds);

        await Assert.That(time.TimerFireCount).IsEqualTo(1);
        await Assert.That(time.NextTimerDueTime).IsEqualTo(TwoSeconds);
        await Assert.That(RemainingOnly(time)).IsNull();
    }

    /// <summary>The fire of the old schedule can also arrive just after the change has ended: the advance picked the timer
    /// before the change, and its thread runs the callback after it. The changed schedule still stands, and the one-shot
    /// timer counts as re-armed. The next fire is one of the changed schedule.</summary>
    [Test]
    [Arguments(0)]
    [Arguments(1)]
    public async Task OldScheduleFiresJustAfterAChange_TheChangedScheduleStands(int periodSeconds, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fake = new LateFakeTimeProvider();
        var time = new ObservableFakeTimeProvider(fake);
        var period = TimeSpan.FromSeconds(periodSeconds);
        using var timer = time.CreateTimer(static _ => { }, state: null, TwoSeconds, period);
        time.Advance(TwoSeconds);
        var armed = time.TimersArmedCount;

        timer.Change(TenSeconds, period);
        fake.Fire();

        await Assert.That(time.TimerFireCount).IsEqualTo(1);
        await Assert.That(time.NextTimerDueTime).IsEqualTo(TenSeconds);
        await Assert.That(RemainingOnly(time)).IsEqualTo(TenSeconds);
        await Assert.That(time.TimersArmedCount - armed).IsEqualTo(periodSeconds is 0 ? 1 : 0);

        time.Advance(TenSeconds);
        fake.Fire();
        await Assert.That(time.NextTimerDueTime).IsEqualTo(periodSeconds is 0 ? null : period);
    }

    /// <summary>The late fire can also arrive after two changes in a row, as a debounce makes them.</summary>
    [Test]
    public async Task OldScheduleFiresJustAfterTwoChanges_TheLastScheduleStands(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fake = new LateFakeTimeProvider();
        var time = new ObservableFakeTimeProvider(fake);
        using var timer = time.CreateTimer(static _ => { }, state: null, TwoSeconds, Timeout.InfiniteTimeSpan);
        time.Advance(TwoSeconds);

        timer.Change(TwoSeconds, Timeout.InfiniteTimeSpan);
        timer.Change(TenSeconds, Timeout.InfiniteTimeSpan);
        fake.Fire();

        await Assert.That(time.NextTimerDueTime).IsEqualTo(TenSeconds);
        await Assert.That(RemainingOnly(time)).IsEqualTo(TenSeconds);
    }

    /// <summary>A callback that makes the clock move at every read, without reading it: the clock stands still, so the time
    /// left on its periodic timer is known.</summary>
    [Test]
    public async Task CallbackTurnsAutoAdvanceOn_CountsFromTheFire(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider();
        using var timer = time.CreateTimer(_ => time.Fake.AutoAdvanceAmount = TwoSeconds, state: null, TwoSeconds, TenSeconds);

        time.Advance(TwoSeconds);
        time.Fake.AutoAdvanceAmount = TimeSpan.Zero;

        await Assert.That(time.NextTimerDueTime).IsEqualTo(TenSeconds);
        await Assert.That(RemainingOnly(time)).IsEqualTo(TenSeconds);
    }

    /// <summary>The late fire after a change that disabled the timer leaves it disabled, also when the change gave it a
    /// period.</summary>
    [Test]
    public async Task OldScheduleFiresJustAfterAChange_TheTimerStaysDisabled(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fake = new LateFakeTimeProvider();
        var time = new ObservableFakeTimeProvider(fake);
        using var timer = time.CreateTimer(static _ => { }, state: null, TwoSeconds, Timeout.InfiniteTimeSpan);
        time.Advance(TwoSeconds);

        timer.Change(Timeout.InfiniteTimeSpan, TwoSeconds);
        fake.Fire();

        await Assert.That(time.TimerFireCount).IsEqualTo(1);
        await Assert.That(time.NextTimerDueTime).IsNull();
    }

    /// <summary>A replaced schedule that was due but never fired, because the change came first: the next fire is one of the
    /// changed schedule.</summary>
    [Test]
    public async Task OldScheduleWasDueButNeverFired_TheNextFireIsTheChangedOne(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fake = new LateFakeTimeProvider();
        var time = new ObservableFakeTimeProvider(fake);
        using var timer = time.CreateTimer(static _ => { }, state: null, TwoSeconds, Timeout.InfiniteTimeSpan);
        time.Advance(TwoSeconds);
        timer.Change(TenSeconds, TwoSeconds);

        time.Advance(TenSeconds);
        fake.Fire();

        await Assert.That(time.NextTimerDueTime).IsEqualTo(TwoSeconds);
        await Assert.That(RemainingOnly(time)).IsEqualTo(TwoSeconds);
    }

    /// <summary>The late fire of a periodic schedule is one of a periodic timer, also when the timer has been disabled since,
    /// once or twice. A settle would otherwise wait for a loop to arm its next timer, and no loop does.</summary>
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    public async Task PeriodicScheduleFiresJustAfterItWasDisabled_IsNoOneShotFire(int times, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fake = new LateFakeTimeProvider();
        var time = new ObservableFakeTimeProvider(fake);
        using var timer = time.CreateTimer(static _ => { }, state: null, TwoSeconds, TwoSeconds);
        time.Advance(TwoSeconds);

        for (var i = 0; i < times; i++)
        {
            timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        fake.Fire();

        await Assert.That(time.TimerFireCount).IsEqualTo(1);
        await Assert.That(time.OneShotFireCount).IsEqualTo(0);
        await Assert.That(time.NextTimerDueTime).IsNull();
    }

    /// <summary>The same on a clock whose time the provider does not know. A second late fire does not make the disabled timer
    /// look like a pending one either.</summary>
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    public async Task OtherClock_PeriodicScheduleFiresJustAfterItWasDisabled_IsNoOneShotFire(int times, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inner = new ManualTimeProvider();
        var time = new ObservableTimeProvider(inner);
        using var timer = time.CreateTimer(static _ => { }, state: null, TwoSeconds, TwoSeconds);

        for (var i = 0; i < times; i++)
        {
            timer.Change(Timeout.InfiniteTimeSpan, TwoSeconds);
        }

        inner.Fire();

        await Assert.That(time.TimerFireCount).IsEqualTo(1);
        await Assert.That(time.OneShotFireCount).IsEqualTo(0);
        await Assert.That(time.NextTimerDueTime).IsNull();

        inner.Fire();
        await Assert.That(time.NextTimerDueTime).IsNull();
    }

    /// <summary>A periodic timer that fires on the thread that made it due has a whole period left: the thread that advanced the
    /// clock, or that set the timer due at once. On another thread, also the one that set the timer earlier, the clock can
    /// move unseen around the callback, and the time left is unknown.</summary>
    [Test]
    [Arguments(2, false, false)]
    [Arguments(2, false, true)]
    [Arguments(2, true, false)]
    [Arguments(0, false, false)]
    [Arguments(0, false, true)]
    public async Task PeriodicFire_IsExactOnTheThreadThatMadeItDue(int dueSeconds, bool advancesElsewhere, bool firesElsewhere, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fake = new LateFakeTimeProvider();
        var time = new ObservableFakeTimeProvider(fake);

        // One block without an await, since the threads matter.
        using var timer = time.CreateTimer(static _ => { }, state: null, TimeSpan.FromSeconds(dueSeconds), TenSeconds);
        if (dueSeconds > 0)
        {
            RunOn(advancesElsewhere, () => time.Advance(TimeSpan.FromSeconds(dueSeconds)));
        }

        RunOn(firesElsewhere, fake.Fire);
        var left = RemainingOnly(time);

        await Assert.That(left).IsEqualTo(advancesElsewhere || firesElsewhere ? null : TenSeconds);
        await Assert.That(time.NextTimerDueTime).IsEqualTo(TenSeconds);
    }

    /// <summary>A one-shot schedule that was replaced while it was due, and never fired, is out of the picture once the clock has
    /// moved on: the late fire of the periodic schedule after it is no one-shot fire.</summary>
    [Test]
    public async Task ReplacedScheduleThatNeverFired_DoesNotTakeALaterFire(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fake = new LateFakeTimeProvider();
        var time = new ObservableFakeTimeProvider(fake);
        using var timer = time.CreateTimer(static _ => { }, state: null, TwoSeconds, Timeout.InfiniteTimeSpan);
        time.Advance(TwoSeconds);
        timer.Change(TenSeconds, TenSeconds);
        time.Advance(TenSeconds);

        timer.Change(SevenSeconds, Timeout.InfiniteTimeSpan);
        fake.Fire();

        await Assert.That(time.OneShotFireCount).IsEqualTo(0);
        await Assert.That(RemainingOnly(time)).IsEqualTo(SevenSeconds);
    }

    /// <summary>Another thread that is about to move the clock when the callback of a periodic timer returns: the fake clock
    /// counts the next period from the old or the new time, so the time left is unknown.</summary>
    [Test]
    public async Task AnotherThreadStartsAMove_AsTheCallbackReturns_TimeLeftIsUnknown(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new StepwiseProvider(new FakeTimeProvider());
        using var moving = new ManualResetEventSlim();
        using var returned = new ManualResetEventSlim();
        var move = Task.CompletedTask;
        using var timer = time.CreateTimer(
            _ =>
            {
                move = Task.Run(
                    () => time.Move(ThreeSeconds, () =>
                    {
                        moving.Set();
                        returned.Wait(cancellationToken);
                    }),
                    cancellationToken);
                moving.Wait(cancellationToken);
            },
            state: null,
            TwoSeconds,
            TenSeconds);

        time.Move(TwoSeconds, static () => { });
        returned.Set();
        await move;

        await Assert.That(time.TimerFireCount).IsEqualTo(1);
        await Assert.That(RemainingOnly(time)).IsNull();
    }

    /// <summary>A measurement between the start of another thread's advance and the move of the clock: the time left is unknown
    /// for the moment, and the difference is not taken for an unseen move.</summary>
    [Test]
    public async Task MeasuredJustBeforeAMoveArrives_IsUnknownForTheMoment(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fake = new FakeTimeProvider();
        var time = new StepwiseProvider(fake);
        using var timer = time.CreateTimer(static _ => { }, state: null, TenSeconds, Timeout.InfiniteTimeSpan);
        TimeSpan? during = ThreeSeconds;

        OnAnotherThread(() => time.Move(ThreeSeconds, () => OnAnotherThread(() => during = RemainingOnly(time))));

        await Assert.That(during).IsNull();
        await Assert.That(RemainingOnly(time)).IsEqualTo(SevenSeconds);
    }

    /// <summary>Two late fires after one change: the second comes before the changed schedule is due, so it is not one of that
    /// schedule either, and nothing tells when the timer is due next.</summary>
    [Test]
    public async Task TwoLateFires_TimeLeftIsUnknown(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fake = new LateFakeTimeProvider();
        var time = new ObservableFakeTimeProvider(fake);
        using var timer = time.CreateTimer(static _ => { }, state: null, TwoSeconds, TwoSeconds);
        time.Advance(TwoSeconds);
        timer.Change(TenSeconds, TenSeconds);

        fake.Fire();
        await Assert.That(RemainingOnly(time)).IsEqualTo(TenSeconds);
        fake.Fire();

        await Assert.That(RemainingOnly(time)).IsNull();
    }

    /// <summary>A timer that was set while another thread moved the clock can have been set before the move, so it can have
    /// fired once its due time has passed since then.</summary>
    [Test]
    [Arguments(5, true)]
    [Arguments(6, false)]
    public async Task ScheduleSetDuringAMove_CanHaveFiredFromBeforeTheMove(long dueTicks, bool expected, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var schedule = new TimerSchedule(TimeSpan.FromTicks(dueTicks), Timeout.InfiniteTimeSpan, new ClockTime(Earliest: 100, Latest: 105));

        await Assert.That(schedule.CanHaveFired(latest: 105)).IsEqualTo(expected);
        await Assert.That(schedule.CanBeDue(latest: 105)).IsEqualTo(expected);
    }

    /// <summary>A one-shot timer that was due, was re-armed and then disabled, all before its fire arrived: it is disabled,
    /// and nothing is left to wait for.</summary>
    [Test]
    public async Task OldScheduleFiresAfterReArmingAndDisabling_TheTimerStaysDisabled(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fake = new LateFakeTimeProvider();
        var time = new ObservableFakeTimeProvider(fake);
        using var timer = time.CreateTimer(static _ => { }, state: null, TwoSeconds, Timeout.InfiniteTimeSpan);
        time.Advance(TwoSeconds);

        timer.Change(TenSeconds, Timeout.InfiniteTimeSpan);
        timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        fake.Fire();

        await Assert.That(time.NextTimerDueTime).IsNull();
        await Assert.That(ArmedNotFired(time)).IsEqualTo(0);
    }

    /// <summary>A periodic timer that was due and is changed to run at once: a fire during or just after the change can be one
    /// of either schedule, so nothing tells when the timer is due next.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task EitherScheduleCanHaveFired_TimeLeftIsUnknown(bool duringTheChange, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fake = new LateFakeTimeProvider();
        var time = new ObservableFakeTimeProvider(fake);
        using var timer = time.CreateTimer(static _ => { }, state: null, TwoSeconds, TenSeconds);
        time.Advance(TwoSeconds);

        if (duringTheChange)
        {
            fake.OnChange = fake.Fire;
            timer.Change(TimeSpan.Zero, TenSeconds);
        }
        else
        {
            timer.Change(TimeSpan.Zero, TenSeconds);
            fake.Fire();
        }

        await Assert.That(time.NextTimerDueTime).IsEqualTo(TenSeconds);
        await Assert.That(RemainingOnly(time)).IsNull();
    }

    /// <summary>The late fire of the first schedule arrives during a second change, which the inner timer accepts or rejects:
    /// the timer carries the schedule that was accepted last.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task OldScheduleFiresDuringASecondChange_TheAcceptedScheduleStands(bool rejected, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fake = new LateFakeTimeProvider();
        var time = new ObservableFakeTimeProvider(fake);
        using var timer = time.CreateTimer(static _ => { }, state: null, TwoSeconds, Timeout.InfiniteTimeSpan);
        time.Advance(TwoSeconds);
        timer.Change(TenSeconds, Timeout.InfiniteTimeSpan);

        fake.OnChange = () =>
        {
            fake.Fire();
            if (rejected)
            {
                throw new InvalidOperationException("rejected");
            }
        };
        if (rejected)
        {
            await Assert.That(() => timer.Change(SevenSeconds, Timeout.InfiniteTimeSpan)).Throws<InvalidOperationException>();
        }
        else
        {
            timer.Change(SevenSeconds, Timeout.InfiniteTimeSpan);
        }

        await Assert.That(time.NextTimerDueTime).IsEqualTo(rejected ? TenSeconds : SevenSeconds);
        await Assert.That(RemainingOnly(time)).IsEqualTo(rejected ? TenSeconds : SevenSeconds);
        await Assert.That(ArmedNotFired(time)).IsEqualTo(1);
    }

    /// <summary>The position of the clock while two threads move it: each knows its own move as made, and the other's as one
    /// that may not have arrived.</summary>
    [Test]
    public async Task ClockPosition_MovedByTwoThreads_IsBetweenTheMoves(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fake = new FakeTimeProvider();
        var start = fake.Start.Ticks;
        var position = new FakeClockPosition(fake);

        // One block without an await: the position tells threads apart, and an await can continue on another one.
        ClockTime during = default;
        position.StartMove(ticks: 5);
        OnAnotherThread(() =>
        {
            position.StartMove(ticks: 7);
            during = position.Time;
            position.EndMove();
        });
        var own = position.Time;
        position.EndMove();
        var after = position.Time;

        await Assert.That(during).IsEqualTo(new ClockTime(start + 7, start + 12));
        await Assert.That(during.Exact).IsNull();
        await Assert.That(own.Exact).IsEqualTo(start + 12);
        await Assert.That(after.Exact).IsEqualTo(start + 12);
    }

    /// <summary>Runs <paramref name="action"/> on this thread or on one of its own, and waits until it has run.</summary>
    /// <param name="elsewhere">Whether it runs on a thread of its own.</param>
    /// <param name="action">The action.</param>
    private static void RunOn(bool elsewhere, Action action)
    {
        if (elsewhere)
        {
            OnAnotherThread(action);
        }
        else
        {
            action();
        }
    }

    /// <summary>Runs <paramref name="action"/> on a thread of its own, and waits until it has run.</summary>
    /// <param name="action">The action.</param>
    private static void OnAnotherThread(Action action)
    {
        var thread = new Thread(() => action());
        thread.Start();
        thread.Join();
    }

    /// <summary>A fake clock that another thread advances in the middle of setting a timer.</summary>
    private sealed class MovingFakeTimeProvider : FakeTimeProvider
    {
        private ObservableFakeTimeProvider? _time;

        /// <summary>Gets or sets how far the clock moves just after a timer was set.</summary>
        public TimeSpan MoveBy { get; set; }

        /// <summary>Gets or sets how far the clock moves just before a timer is changed.</summary>
        public TimeSpan MoveBeforeBy { get; set; }

        /// <summary>Gets or sets how far the clock moves just after a timer was set, without the provider.</summary>
        public TimeSpan MoveItselfBy { get; set; }

        /// <summary>Creates the provider over this clock, through which the clock moves.</summary>
        /// <returns>The provider.</returns>
        public ObservableFakeTimeProvider Observe() => _time = new ObservableFakeTimeProvider(this);

        /// <inheritdoc/>
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            MoveOnAnotherThread(MoveBy, MoveItselfBy);
            return new MovingTimer(this, timer);
        }

        /// <summary>Moves the clock on a thread of its own, and waits until it has moved.</summary>
        /// <param name="delta">How far to move the clock through the provider.</param>
        /// <param name="unseen">How far to move the clock without the provider.</param>
        private void MoveOnAnotherThread(TimeSpan delta, TimeSpan unseen) => OnAnotherThread(() =>
        {
            if (delta > TimeSpan.Zero)
            {
                _time!.Advance(delta);
            }

            Advance(unseen);
        });

        /// <summary>A timer whose change also moves the clock.</summary>
        private sealed class MovingTimer(MovingFakeTimeProvider owner, ITimer timer) : ITimer
        {
            /// <inheritdoc/>
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                owner.MoveOnAnotherThread(owner.MoveBeforeBy, TimeSpan.Zero);
                var changed = timer.Change(dueTime, period);
                owner.MoveOnAnotherThread(owner.MoveBy, owner.MoveItselfBy);
                return changed;
            }

            /// <inheritdoc/>
            public void Dispose() => timer.Dispose();

            /// <inheritdoc/>
            public ValueTask DisposeAsync() => timer.DisposeAsync();
        }
    }

    /// <summary>A provider that moves its clock as <see cref="ObservableFakeTimeProvider"/> does, with a step in between.</summary>
    private sealed class StepwiseProvider : ObservableTimeProvider
    {
        private readonly FakeTimeProvider _fake;
        private readonly FakeClockPosition _position;

        /// <summary>Initializes the provider.</summary>
        /// <param name="fake">The clock.</param>
        public StepwiseProvider(FakeTimeProvider fake)
            : base(fake)
        {
            _fake = fake;
            _position = new FakeClockPosition(fake);
            Clock = _position;
        }

        /// <summary>Moves the clock.</summary>
        /// <param name="delta">How far to move it.</param>
        /// <param name="between">Runs once the move has started, before the clock has moved.</param>
        public void Move(TimeSpan delta, Action between)
        {
            OnClockMoving(_position, delta);
            between();
            _fake.Advance(delta);
            OnClockMoved(_position);
        }
    }

    /// <summary>A fake clock whose timer fires when the test says so, as a fire that another thread is late to run.</summary>
    private sealed class LateFakeTimeProvider : FakeTimeProvider
    {
        private Action? _fire;

        /// <summary>Gets or sets what happens while the timer is changed.</summary>
        public Action? OnChange { get; set; }

        /// <summary>Fires the timer.</summary>
        public void Fire() => _fire!();

        /// <inheritdoc/>
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _fire = () => callback(state);
            return new InertTimer((_, _) => OnChange?.Invoke());
        }
    }

    /// <summary>A fake clock that counts how often it is read.</summary>
    private sealed class CountingFakeTimeProvider : FakeTimeProvider
    {
        private int _reads;

        /// <summary>Gets how often the clock was read.</summary>
        public int Reads => Volatile.Read(ref _reads);

        /// <summary>Gets or sets what happens just before the clock is read, once.</summary>
        public Action? BeforeNextRead { get; set; }

        /// <inheritdoc/>
        public override DateTimeOffset GetUtcNow()
        {
            Interlocked.Increment(ref _reads);
            var before = BeforeNextRead;
            BeforeNextRead = null;
            before?.Invoke();
            return base.GetUtcNow();
        }
    }

    /// <summary>A clock that is not a <see cref="FakeTimeProvider"/>, whose timer fires when the test says so.</summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        private Action? _fire;

        /// <summary>Gets how often the clock was read.</summary>
        public int Reads { get; private set; }

        /// <summary>Gets the due time and period of every timer that was created and of every change, as they arrived.</summary>
        public List<(TimeSpan DueTime, TimeSpan Period)> Schedules { get; } = [];

        /// <inheritdoc/>
        public override long GetTimestamp()
        {
            Reads++;
            return 0;
        }

        /// <inheritdoc/>
        public override DateTimeOffset GetUtcNow()
        {
            Reads++;
            return DateTimeOffset.UnixEpoch;
        }

        /// <summary>Fires the timer.</summary>
        public void Fire() => _fire!();

        /// <inheritdoc/>
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _fire = () => callback(state);
            Schedules.Add((dueTime, period));
            return new InertTimer((newDueTime, newPeriod) => Schedules.Add((newDueTime, newPeriod)));
        }
    }

    /// <summary>A timer that does nothing by itself.</summary>
    /// <param name="onChange">Runs during a change, with the new due time and period.</param>
    private sealed class InertTimer(Action<TimeSpan, TimeSpan> onChange) : ITimer
    {
        /// <inheritdoc/>
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            onChange(dueTime, period);
            return true;
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            // Nothing to release.
        }

        /// <inheritdoc/>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
