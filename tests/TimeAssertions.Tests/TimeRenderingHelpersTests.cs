using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using TimeAssertions;

namespace TimeAssertions.Tests;

/// <summary>Pins the format selected by <see cref="TimeRenderingHelpers.FormatDuration"/> across
/// the magnitude bands (microseconds, milliseconds, seconds, minutes:seconds) and the negative
/// case. Each band is exercised with a representative value and at least one boundary case.</summary>
[Category("Smoke")]
[Timeout(5_000)]
internal sealed class TimeRenderingHelpersTests
{
    /// <summary>Joins message lines with the platform's line ending, as the renderers write them.</summary>
    private static string Lines(params string[] lines) => string.Join(Environment.NewLine, lines);

    [Test]
    public async Task FormatDuration_Microseconds(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatted = TimeRenderingHelpers.FormatDuration(TimeSpan.FromMicroseconds(123));
        await Assert.That(formatted).IsEqualTo("123μs");
    }

    [Test]
    public async Task FormatDuration_BoundarySubMillisecond_StillMicroseconds(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatted = TimeRenderingHelpers.FormatDuration(TimeSpan.FromMicroseconds(999));
        await Assert.That(formatted).IsEqualTo("999μs");
    }

    [Test]
    public async Task FormatDuration_Milliseconds(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatted = TimeRenderingHelpers.FormatDuration(TimeSpan.FromMilliseconds(247));
        await Assert.That(formatted).IsEqualTo("247ms");
    }

    [Test]
    public async Task FormatDuration_Seconds(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatted = TimeRenderingHelpers.FormatDuration(TimeSpan.FromMilliseconds(1247));
        await Assert.That(formatted).IsEqualTo("1.2s");
    }

    [Test]
    public async Task FormatDuration_MinutesSeconds(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatted = TimeRenderingHelpers.FormatDuration(TimeSpan.FromSeconds(90));
        await Assert.That(formatted).IsEqualTo("1:30");
    }

    [Test]
    public async Task FormatDuration_Negative(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatted = TimeRenderingHelpers.FormatDuration(TimeSpan.FromMilliseconds(-247));
        await Assert.That(formatted).IsEqualTo("-247ms");
    }

    [Test]
    public async Task FormatDuration_Zero(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatted = TimeRenderingHelpers.FormatDuration(TimeSpan.Zero);
        await Assert.That(formatted).IsEqualTo("0μs");
    }

    [Test]
    public async Task FormatBudgetOverrun_IncludesActualBudgetAndExcess(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatted = TimeRenderingHelpers.FormatBudgetOverrun(
            TimeSpan.FromMilliseconds(750),
            TimeSpan.FromMilliseconds(500));

        await Assert.That(formatted).Contains("750ms");
        await Assert.That(formatted).Contains("500ms");
        await Assert.That(formatted).Contains("250ms");
    }

    /// <summary>Pins the grep-friendly uniform-millisecond suffix appended in v0.3.0. The
    /// suffix carries three named components in a fixed order so CI log scrapers and triage
    /// tooling can extract the numbers without parsing the human-readable prose.</summary>
    [Test]
    public async Task FormatBudgetOverrun_EmitsUniformMillisecondSuffixWithThreeNamedComponents(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatted = TimeRenderingHelpers.FormatBudgetOverrun(
            TimeSpan.FromMilliseconds(750),
            TimeSpan.FromMilliseconds(500));

        // The suffix is the substring after the human-readable prose. Pin the exact shape.
        await Assert.That(formatted).Contains("(elapsed=750ms, budget=500ms, overrun=250ms)");
    }

    /// <summary>Pins invariant-culture rendering of the F0 numeric format inside the suffix.
    /// Under cultures whose digit / separator conventions diverge from invariant, a naive
    /// <c>$"{x:F0}"</c> would render differently. The implementation uses
    /// <see cref="string.Create(IFormatProvider, ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler)"/>
    /// with <see cref="CultureInfo.InvariantCulture"/> to guarantee a fixed text shape across
    /// consumer locales. The test forces an ambient <c>nl-NL</c> culture (comma as decimal
    /// separator, dot as group separator) for its scope so a regression to
    /// <c>CurrentCulture</c>-based formatting would be observable; under invariant culture
    /// alone the assertion would pass vacuously.</summary>
    [Test]
    public async Task FormatBudgetOverrun_RendersSubsecondBudgetWithInvariantCultureF0(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("nl-NL");
            var formatted = TimeRenderingHelpers.FormatBudgetOverrun(
                TimeSpan.FromMilliseconds(1200),
                TimeSpan.FromMilliseconds(500));

            await Assert.That(formatted).Contains("(elapsed=1200ms, budget=500ms, overrun=700ms)");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    /// <summary>Pins the arithmetic invariant: the rendered <c>overrun</c> equals
    /// <c>elapsed - budget</c>, rounded to whole milliseconds by the F0 format. Exercised
    /// across five representative (elapsed, budget) pairs spanning ms / s / min scales.</summary>
    [Test]
    [Arguments(10, 5, 5)]
    [Arguments(100, 50, 50)]
    [Arguments(1_000, 500, 500)]
    [Arguments(30_000, 10_000, 20_000)]
    [Arguments(3_600_000, 1_800_000, 1_800_000)]
    public async Task FormatBudgetOverrun_OverrunValueEqualsElapsedMinusBudget(
        int elapsedMs,
        int budgetMs,
        int expectedOverrunMs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatted = TimeRenderingHelpers.FormatBudgetOverrun(
            TimeSpan.FromMilliseconds(elapsedMs),
            TimeSpan.FromMilliseconds(budgetMs));

        await Assert.That(formatted).Contains(
            string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"(elapsed={elapsedMs}ms, budget={budgetMs}ms, overrun={expectedOverrunMs}ms)"));
    }

    // ---- FormatRateLimitViolation (v0.5.0) ----

    /// <summary>The text names the violating index, the observed gap, and the minimum interval, then the two
    /// timestamps (aligned, in round-trip form) and the grep-friendly trailer.</summary>
    [Test]
    public async Task FormatRateLimitViolation_RendersHeadlineAlignedTimestampsAndTrailer(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var epoch = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var timestamps = new[] { epoch, epoch + TimeSpan.FromSeconds(5) };

        var formatted = TimeRenderingHelpers.FormatRateLimitViolation(
            timestamps,
            violatingIndex: 1,
            gap: TimeSpan.FromSeconds(5),
            interval: TimeSpan.FromSeconds(30));

        await Assert.That(formatted).IsEqualTo(Lines(
            "the gap at index 1 was 5.0s (minimum 30.0s)",
            "  timestamps[0]: 2026-01-01T00:00:00.0000000+00:00",
            "  timestamps[1]: 2026-01-01T00:00:05.0000000+00:00",
            "  (gap=5000ms, minimum=30000ms)"));
    }

    /// <summary>The grep-friendly parenthetical carries `(gap=Xms, minimum=Yms)` in
    /// fixed milliseconds for CI log scrapers, analogous to <c>FormatBudgetOverrun</c>'s
    /// `(elapsed=, budget=, overrun=)` trailer.</summary>
    [Test]
    public async Task FormatRateLimitViolation_RendersGrepFriendlyParenthetical(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var epoch = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var timestamps = new[] { epoch, epoch + TimeSpan.FromMilliseconds(5_000) };

        var formatted = TimeRenderingHelpers.FormatRateLimitViolation(
            timestamps,
            violatingIndex: 1,
            gap: TimeSpan.FromMilliseconds(5_000),
            interval: TimeSpan.FromMilliseconds(30_000));

        await Assert.That(formatted).Contains("(gap=5000ms, minimum=30000ms)");
    }

    /// <summary>Argument validation: <see langword="null"/> timestamps list rejected
    /// with <see cref="ArgumentNullException"/> rather than producing a confusing
    /// downstream NRE.</summary>
    [Test]
    public async Task FormatRateLimitViolation_NullTimestamps_ThrowsArgumentNull(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Assert.That(() => TimeRenderingHelpers.FormatRateLimitViolation(
                timestamps: null!,
                violatingIndex: 1,
                gap: TimeSpan.FromSeconds(5),
                interval: TimeSpan.FromSeconds(30)))
            .Throws<ArgumentNullException>();
    }

    /// <summary>Argument validation: a <c>violatingIndex</c> of <c>0</c> would name
    /// a pair whose prior element is at index <c>-1</c>. Rejected with
    /// <see cref="ArgumentOutOfRangeException"/> rather than producing a confusing
    /// downstream <see cref="IndexOutOfRangeException"/>.</summary>
    [Test]
    public async Task FormatRateLimitViolation_ViolatingIndexZero_ThrowsArgumentOutOfRange(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var epoch = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var timestamps = new[] { epoch, epoch + TimeSpan.FromSeconds(5) };

        await Assert.That(() => TimeRenderingHelpers.FormatRateLimitViolation(
                timestamps,
                violatingIndex: 0,
                gap: TimeSpan.FromSeconds(5),
                interval: TimeSpan.FromSeconds(30)))
            .Throws<ArgumentOutOfRangeException>();
    }

    /// <summary>Argument validation: a <c>violatingIndex</c> equal to or beyond
    /// <c>timestamps.Count</c> would index out of range. Rejected with
    /// <see cref="ArgumentOutOfRangeException"/> rather than producing a confusing
    /// downstream <see cref="IndexOutOfRangeException"/>.</summary>
    [Test]
    public async Task FormatRateLimitViolation_ViolatingIndexAtCount_ThrowsArgumentOutOfRange(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var epoch = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var timestamps = new[] { epoch, epoch + TimeSpan.FromSeconds(5) };

        await Assert.That(() => TimeRenderingHelpers.FormatRateLimitViolation(
                timestamps,
                violatingIndex: 2,
                gap: TimeSpan.FromSeconds(5),
                interval: TimeSpan.FromSeconds(30)))
            .Throws<ArgumentOutOfRangeException>();
    }

    // ---- FormatActiveTimerLeak / FormatActiveTimerCountMismatch (v0.6.0) ----

    /// <summary>A single leaked timer is named by its schedule, with the grep-friendly count
    /// trailer on the headline.</summary>
    [Test]
    public async Task FormatActiveTimerLeak_NamesSurvivorScheduleAndCount(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var survivors = new[] { new ActiveTimerInfo(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)) };

        var formatted = TimeRenderingHelpers.FormatActiveTimerLeak(survivors);

        await Assert.That(formatted).IsEqualTo(Lines("1 remained (count=1):", "  [dueTime=1.0s, period=5.0s]"));
    }

    /// <summary>A zero period is one-shot by the <see cref="TimeProvider.CreateTimer"/> contract, so it renders
    /// as <c>one-shot</c> like an infinite period, not as <c>0μs</c>.</summary>
    [Test]
    public async Task FormatActiveTimerLeak_ZeroPeriod_RendersOneShot(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var survivors = new[] { new ActiveTimerInfo(TimeSpan.FromSeconds(1), TimeSpan.Zero) };

        var formatted = TimeRenderingHelpers.FormatActiveTimerLeak(survivors);

        await Assert.That(formatted).IsEqualTo(Lines("1 remained (count=1):", "  [dueTime=1.0s, period=one-shot]"));
    }

    /// <summary>Survivors render in a deterministic order (by due time, then period) regardless of
    /// input order, so the message is snapshot-stable. Exercises both the due-time ordering and the
    /// period tie-break.</summary>
    [Test]
    public async Task FormatActiveTimerLeak_SortsSurvivorsDeterministically(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var survivors = new[]
        {
            new ActiveTimerInfo(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)),
            new ActiveTimerInfo(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)),
            new ActiveTimerInfo(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)),
        };

        var formatted = TimeRenderingHelpers.FormatActiveTimerLeak(survivors);

        var first = formatted.IndexOf("dueTime=1.0s, period=1.0s", StringComparison.Ordinal);
        var second = formatted.IndexOf("dueTime=1.0s, period=5.0s", StringComparison.Ordinal);
        var third = formatted.IndexOf("dueTime=2.0s, period=10.0s", StringComparison.Ordinal);

        await Assert.That(first).IsGreaterThanOrEqualTo(0);
        await Assert.That(first).IsLessThan(second);
        await Assert.That(second).IsLessThan(third);
    }

    /// <summary>A one-shot timer (infinite period) renders as <c>one-shot</c>, and an infinite due
    /// time as <c>infinite</c>, rather than as negative durations.</summary>
    [Test]
    public async Task FormatActiveTimerLeak_RendersInfiniteScheduleWords(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var survivors = new[] { new ActiveTimerInfo(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan) };

        var formatted = TimeRenderingHelpers.FormatActiveTimerLeak(survivors);

        await Assert.That(formatted).Contains("[dueTime=infinite, period=one-shot]");
    }

    /// <summary>Argument validation: a <see langword="null"/> survivor list is rejected.</summary>
    [Test]
    public async Task FormatActiveTimerLeak_NullSurvivors_ThrowsArgumentNull(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Assert.That(() => TimeRenderingHelpers.FormatActiveTimerLeak(null!))
            .Throws<ArgumentNullException>();
    }

    /// <summary>A count mismatch renders the expected and actual counts plus the active timers'
    /// schedules, with the grep-friendly trailer.</summary>
    [Test]
    public async Task FormatActiveTimerCountMismatch_RendersExpectedActualAndSchedules(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var active = new[] { new ActiveTimerInfo(TimeSpan.Zero, TimeSpan.FromSeconds(5)) };

        var formatted = TimeRenderingHelpers.FormatActiveTimerCountMismatch(active, expected: 2);

        await Assert.That(formatted).IsEqualTo(Lines("found 1 (expected=2, actual=1):", "  [dueTime=0μs, period=5.0s]"));
    }

    /// <summary>When no timers are active, the schedule list is omitted (nothing to render): only
    /// the headline with the expected and actual counts appears.</summary>
    [Test]
    public async Task FormatActiveTimerCountMismatch_EmptyActive_OmitsScheduleList(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var active = Array.Empty<ActiveTimerInfo>();

        var formatted = TimeRenderingHelpers.FormatActiveTimerCountMismatch(active, expected: 1);

        await Assert.That(formatted).IsEqualTo("found 0 (expected=1, actual=0)");
    }

    /// <summary>Argument validation: a <see langword="null"/> active list is rejected.</summary>
    [Test]
    public async Task FormatActiveTimerCountMismatch_NullActive_ThrowsArgumentNull(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Assert.That(() => TimeRenderingHelpers.FormatActiveTimerCountMismatch(null!, expected: 1))
            .Throws<ArgumentNullException>();
    }

    /// <summary>Argument validation: a negative expected count is rejected.</summary>
    [Test]
    public async Task FormatActiveTimerCountMismatch_NegativeExpected_ThrowsArgumentOutOfRange(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var active = Array.Empty<ActiveTimerInfo>();

        await Assert.That(() => TimeRenderingHelpers.FormatActiveTimerCountMismatch(active, expected: -1))
            .Throws<ArgumentOutOfRangeException>();
    }

    // ---- FormatActiveTimerSurvivors / FormatActiveTimerAtLeastShortfall (v0.7.0) ----

    /// <summary>The survivor list renders a colon and each survivor's schedule, sorted deterministically, for a
    /// headline the caller supplies.</summary>
    [Test]
    public async Task FormatActiveTimerSurvivors_RendersColonAndSortedSchedules(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var survivors = new[]
        {
            new ActiveTimerInfo(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)),
            new ActiveTimerInfo(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)),
        };

        var formatted = TimeRenderingHelpers.FormatActiveTimerSurvivors(survivors);

        await Assert.That(formatted).IsEqualTo(Lines(
            ":",
            "  [dueTime=1.0s, period=5.0s]",
            "  [dueTime=2.0s, period=10.0s]"));
    }

    /// <summary>An empty survivor list renders nothing, so the caller's headline stands alone without a colon.</summary>
    [Test]
    public async Task FormatActiveTimerSurvivors_Empty_RendersNothing(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatted = TimeRenderingHelpers.FormatActiveTimerSurvivors(Array.Empty<ActiveTimerInfo>());

        await Assert.That(formatted).IsEmpty();
    }

    /// <summary>Argument validation: a <see langword="null"/> survivor list is rejected.</summary>
    [Test]
    public async Task FormatActiveTimerSurvivors_Null_ThrowsArgumentNull(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Assert.That(() => TimeRenderingHelpers.FormatActiveTimerSurvivors(null!))
            .Throws<ArgumentNullException>();
    }

    /// <summary>An at-least shortfall renders the required minimum and the actual count plus the
    /// active timers' schedules, with the grep-friendly trailer.</summary>
    [Test]
    public async Task FormatActiveTimerAtLeastShortfall_RendersMinimumActualAndSchedules(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var active = new[] { new ActiveTimerInfo(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)) };

        var formatted = TimeRenderingHelpers.FormatActiveTimerAtLeastShortfall(active, minimum: 3);

        await Assert.That(formatted).IsEqualTo(Lines("found 1 (minimum=3, actual=1):", "  [dueTime=1.0s, period=5.0s]"));
    }

    /// <summary>When no timers are active, the schedule list and its colon are omitted: only the headline appears.</summary>
    [Test]
    public async Task FormatActiveTimerAtLeastShortfall_EmptyActive_OmitsScheduleList(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatted = TimeRenderingHelpers.FormatActiveTimerAtLeastShortfall(Array.Empty<ActiveTimerInfo>(), minimum: 1);

        await Assert.That(formatted).IsEqualTo("found 0 (minimum=1, actual=0)");
    }

    /// <summary>Argument validation: a <see langword="null"/> active list is rejected.</summary>
    [Test]
    public async Task FormatActiveTimerAtLeastShortfall_NullActive_ThrowsArgumentNull(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Assert.That(() => TimeRenderingHelpers.FormatActiveTimerAtLeastShortfall(null!, minimum: 1))
            .Throws<ArgumentNullException>();
    }

    /// <summary>Argument validation: a negative minimum is rejected.</summary>
    [Test]
    public async Task FormatActiveTimerAtLeastShortfall_NegativeMinimum_ThrowsArgumentOutOfRange(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Assert.That(() => TimeRenderingHelpers.FormatActiveTimerAtLeastShortfall(Array.Empty<ActiveTimerInfo>(), minimum: -1))
            .Throws<ArgumentOutOfRangeException>();
    }

    // ---- FormatNextTimerDueMismatch / FormatNextTimerDueOutOfRange (v0.6.0) ----

    /// <summary>An out-of-tolerance next-timer due time names the expected and observed due times,
    /// the delta, and the grep-friendly trailer.</summary>
    [Test]
    public async Task FormatNextTimerDueMismatch_NamesExpectedActualAndDelta(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatted = TimeRenderingHelpers.FormatNextTimerDueMismatch(
            actual: TimeSpan.FromMilliseconds(2400),
            expected: TimeSpan.FromMilliseconds(2000),
            tolerance: TimeSpan.FromMilliseconds(100));

        await Assert.That(formatted).IsEqualTo(
            "its due time was 2.4s, off by 400ms (expected=2000ms, tolerance=100ms, actual=2400ms, delta=400ms)");
    }

    /// <summary>When no enabled timer is pending the message reads <c>actual=none</c> rather than
    /// reporting a misleading numeric due time.</summary>
    [Test]
    public async Task FormatNextTimerDueMismatch_NoPendingTimer_RendersNone(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatted = TimeRenderingHelpers.FormatNextTimerDueMismatch(
            actual: null,
            expected: TimeSpan.FromSeconds(2),
            tolerance: TimeSpan.FromMilliseconds(1));

        await Assert.That(formatted).IsEqualTo("no enabled timer was pending (expected=2000ms, tolerance=1ms, actual=none)");
    }

    /// <summary>Argument validation: a negative tolerance is rejected.</summary>
    [Test]
    public async Task FormatNextTimerDueMismatch_NegativeTolerance_ThrowsArgumentOutOfRange(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Assert.That(() => TimeRenderingHelpers.FormatNextTimerDueMismatch(
                actual: TimeSpan.FromSeconds(2),
                expected: TimeSpan.FromSeconds(2),
                tolerance: TimeSpan.FromMilliseconds(-1)))
            .Throws<ArgumentOutOfRangeException>();
    }

    /// <summary>An out-of-range next-timer due time names the inclusive range, the observed due
    /// time, and the grep-friendly trailer.</summary>
    [Test]
    public async Task FormatNextTimerDueOutOfRange_NamesRangeAndActual(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatted = TimeRenderingHelpers.FormatNextTimerDueOutOfRange(
            actual: TimeSpan.FromMilliseconds(5000),
            min: TimeSpan.FromMilliseconds(1000),
            max: TimeSpan.FromMilliseconds(4000));

        await Assert.That(formatted).IsEqualTo("its due time was 5.0s (min=1000ms, max=4000ms, actual=5000ms)");
    }

    /// <summary>When no enabled timer is pending the range message reads <c>actual=none</c>.</summary>
    [Test]
    public async Task FormatNextTimerDueOutOfRange_NoPendingTimer_RendersNone(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatted = TimeRenderingHelpers.FormatNextTimerDueOutOfRange(
            actual: null,
            min: TimeSpan.FromMilliseconds(1000),
            max: TimeSpan.FromMilliseconds(4000));

        await Assert.That(formatted).IsEqualTo("no enabled timer was pending (min=1000ms, max=4000ms, actual=none)");
    }

    // ---- FormatTimerFireCount* (v0.9.0) ----

    /// <summary>A fire-count mismatch names the expected and actual cumulative counts and lists each
    /// still-active timer with its per-timer fire count.</summary>
    [Test]
    public async Task FormatTimerFireCountMismatch_NamesCountsAndPerTimerFires(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var active = new[]
        {
            new ActiveTimerInfo(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)) { TimesFired = 1 },
        };
        var formatted = TimeRenderingHelpers.FormatTimerFireCountMismatch(actual: 1, expected: 3, active);

        await Assert.That(formatted).IsEqualTo(Lines(
            "they fired 1 time(s) (expected=3, actual=1):",
            "  [dueTime=1.0s, period=1.0s, fired=1]"));
    }

    /// <summary>With no still-active timers the cumulative-count headline stands alone (the count
    /// survives disposal, so a mismatch is still reported).</summary>
    [Test]
    public async Task FormatTimerFireCountMismatch_EmptyActive_OmitsBreakdown(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatted = TimeRenderingHelpers.FormatTimerFireCountMismatch(
            actual: 2, expected: 5, Array.Empty<ActiveTimerInfo>());

        await Assert.That(formatted).IsEqualTo("they fired 2 time(s) (expected=5, actual=2)");
    }

    /// <summary>A still-active timer whose due time is infinite (a one-shot that has fired and is now
    /// disabled but not yet disposed) renders <c>dueTime=infinite</c> in the per-timer breakdown.</summary>
    [Test]
    public async Task FormatTimerFireCountMismatch_DisabledTimer_RendersInfiniteDue(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var active = new[]
        {
            new ActiveTimerInfo(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan) { TimesFired = 1 },
        };
        var formatted = TimeRenderingHelpers.FormatTimerFireCountMismatch(actual: 1, expected: 2, active);

        await Assert.That(formatted).Contains("[dueTime=infinite, period=one-shot, fired=1]");
    }

    [Test]
    public async Task FormatTimerFireCountMismatch_NullActive_ThrowsArgumentNull(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Assert.That(() => TimeRenderingHelpers.FormatTimerFireCountMismatch(actual: 1, expected: 1, null!))
            .Throws<ArgumentNullException>();
    }

    [Test]
    public async Task FormatTimerFireCountMismatch_NegativeExpected_ThrowsArgumentOutOfRange(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Assert.That(() => TimeRenderingHelpers.FormatTimerFireCountMismatch(
                actual: 1, expected: -1, Array.Empty<ActiveTimerInfo>()))
            .Throws<ArgumentOutOfRangeException>();
    }

    /// <summary>The no-fire message renders the cumulative count with an <c>(expected=0, ...)</c>
    /// trailer and the per-timer breakdown.</summary>
    [Test]
    public async Task FormatNoTimerFired_NamesCountAndBreakdown(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var active = new[]
        {
            new ActiveTimerInfo(TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan) { TimesFired = 2 },
        };
        var formatted = TimeRenderingHelpers.FormatNoTimerFired(actual: 2, active);

        await Assert.That(formatted).IsEqualTo(Lines(
            "2 fired (expected=0, actual=2):",
            "  [dueTime=2.0s, period=one-shot, fired=2]"));
    }

    [Test]
    public async Task FormatNoTimerFired_NullActive_ThrowsArgumentNull(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Assert.That(() => TimeRenderingHelpers.FormatNoTimerFired(actual: 1, null!))
            .Throws<ArgumentNullException>();
    }

    /// <summary>A fire shortfall names the required minimum and the actual cumulative count with a
    /// <c>(minimum=N, actual=M)</c> trailer.</summary>
    [Test]
    public async Task FormatTimerFireShortfall_NamesMinimumAndActual(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatted = TimeRenderingHelpers.FormatTimerFireShortfall(
            actual: 1, minimum: 3, Array.Empty<ActiveTimerInfo>());

        await Assert.That(formatted).IsEqualTo("they fired 1 time(s) (minimum=3, actual=1)");
    }

    [Test]
    public async Task FormatTimerFireShortfall_NullActive_ThrowsArgumentNull(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Assert.That(() => TimeRenderingHelpers.FormatTimerFireShortfall(actual: 1, minimum: 1, null!))
            .Throws<ArgumentNullException>();
    }

    [Test]
    public async Task FormatTimerFireShortfall_NegativeMinimum_ThrowsArgumentOutOfRange(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Assert.That(() => TimeRenderingHelpers.FormatTimerFireShortfall(
                actual: 1, minimum: -1, Array.Empty<ActiveTimerInfo>()))
            .Throws<ArgumentOutOfRangeException>();
    }

    // ---- FormatScheduledTimerShortfall / FormatUnexpectedScheduledTimers (v0.10.0) ----

    /// <summary>A scheduled-timer shortfall counts only the timers carrying the due time and lists every active
    /// timer's schedule, with the grep-friendly trailer.</summary>
    [Test]
    public async Task FormatScheduledTimerShortfall_CountsMatchingTimersAndListsAll(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var active = new[]
        {
            new ActiveTimerInfo(TimeSpan.FromSeconds(30), Timeout.InfiniteTimeSpan),
            new ActiveTimerInfo(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)),
        };

        var formatted = TimeRenderingHelpers.FormatScheduledTimerShortfall(active, TimeSpan.FromSeconds(30), minimum: 2);

        await Assert.That(formatted).IsEqualTo(Lines(
            "found 1 (minimum=2, actual=1) among 2 active timer(s):",
            "  [dueTime=1.0s, period=1.0s]",
            "  [dueTime=30.0s, period=one-shot]"));
    }

    /// <summary>Argument validation: a <see langword="null"/> list and a negative minimum are rejected.</summary>
    [Test]
    public async Task FormatScheduledTimerShortfall_InvalidArguments_Throw(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Assert.That(() => TimeRenderingHelpers.FormatScheduledTimerShortfall(null!, TimeSpan.FromSeconds(1), minimum: 1))
            .Throws<ArgumentNullException>();
        await Assert.That(() => TimeRenderingHelpers.FormatScheduledTimerShortfall(
                Array.Empty<ActiveTimerInfo>(), TimeSpan.FromSeconds(1), minimum: -1))
            .Throws<ArgumentOutOfRangeException>();
    }

    /// <summary>The unexpected-schedule message lists only timers with a pending due time, not disabled ones.</summary>
    [Test]
    public async Task FormatUnexpectedScheduledTimers_ListsOnlyScheduledTimers(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var active = new[]
        {
            new ActiveTimerInfo(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan),
            new ActiveTimerInfo(TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan),
        };

        var formatted = TimeRenderingHelpers.FormatUnexpectedScheduledTimers(active);

        await Assert.That(formatted).IsEqualTo(Lines(
            "1 active timer(s) had a pending due time (count=1):",
            "  [dueTime=5.0s, period=one-shot]"));
    }

    /// <summary>Argument validation: a <see langword="null"/> list is rejected.</summary>
    [Test]
    public async Task FormatUnexpectedScheduledTimers_NullActive_ThrowsArgumentNull(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Assert.That(() => TimeRenderingHelpers.FormatUnexpectedScheduledTimers(null!))
            .Throws<ArgumentNullException>();
    }

    /// <summary><see cref="TimeSpan.MinValue"/> has no positive counterpart, so negating it overflows; the text
    /// renders it as the negative of the largest duration instead of throwing.</summary>
    [Test]
    public async Task FormatDuration_MinValue_RendersWithoutOverflow(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var formatted = TimeRenderingHelpers.FormatDuration(TimeSpan.MinValue);

        await Assert.That(formatted).IsEqualTo("-" + TimeRenderingHelpers.FormatDuration(TimeSpan.MaxValue));
    }

    /// <summary>An expected due time at <see cref="TimeSpan.MinValue"/> makes the difference larger than any
    /// <see cref="TimeSpan"/>: the text reports the largest duration for it instead of throwing.</summary>
    [Test]
    public async Task FormatNextTimerDueMismatch_ExpectedAtMinValue_DeltaSaturates(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var formatted = TimeRenderingHelpers.FormatNextTimerDueMismatch(
            actual: TimeSpan.FromSeconds(1),
            expected: TimeSpan.MinValue,
            tolerance: TimeSpan.Zero);

        var maxMs = TimeSpan.MaxValue.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture);
        await Assert.That(formatted).Contains($"delta={maxMs}ms)");
    }

    /// <summary>Timers with the same schedule but different fire counts render in the same order whatever order
    /// they are listed in, by fire count.</summary>
    [Test]
    public async Task FormatTimerFireCountMismatch_SameScheduleDifferentFires_OrderDoesNotDependOnInput(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var few = new ActiveTimerInfo(TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan) { TimesFired = 1 };
        var many = new ActiveTimerInfo(TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan) { TimesFired = 5 };

        var fewFirst = TimeRenderingHelpers.FormatTimerFireCountMismatch(actual: 6, expected: 0, [few, many]);
        var manyFirst = TimeRenderingHelpers.FormatTimerFireCountMismatch(actual: 6, expected: 0, [many, few]);

        await Assert.That(manyFirst).IsEqualTo(fewFirst);
        await Assert.That(fewFirst).IsEqualTo(Lines(
            "they fired 6 time(s) (expected=0, actual=6):",
            "  [dueTime=1.0s, period=one-shot, fired=1]",
            "  [dueTime=1.0s, period=one-shot, fired=5]"));
    }

    /// <summary>The exact form keeps every digit and reads as <see cref="TimeRenderingHelpers.FormatDuration"/> where that
    /// does not round.</summary>
    [Test]
    [Arguments(0L, "0μs", true)]
    [Arguments(1L, "0.1μs", false)]
    [Arguments(1_230L, "123μs", true)]
    [Arguments(9_999L, "999.9μs", false)]
    [Arguments(10_000L, "1ms", true)]
    [Arguments(2_475_000L, "247.5ms", false)]
    [Arguments(9_999_999L, "999.9999ms", false)]
    [Arguments(10_000_000L, "1.0s", true)]
    [Arguments(43_210_000L, "4.321s", false)]
    [Arguments(599_999_999L, "59.9999999s", false)]
    [Arguments(600_000_000L, "1:00", true)]
    [Arguments(902_500_000L, "1:30.25", false)]
    [Arguments(36_000_000_000L, "60:00", true)]
    [Arguments(36_000_000_001L, "60:00.0000001", false)]
    [Arguments(-43_210_000L, "-4.321s", false)]
    [Arguments(long.MaxValue, "15372286728:05.4775807", false)]
    [Arguments(long.MinValue, "-15372286728:05.4775808", false)]
    public async Task FormatDurationExact_KeepsEveryDigit(long ticks, string expected, bool sameAsRounded, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var duration = TimeSpan.FromTicks(ticks);

        await Assert.That(TimeRenderingHelpers.FormatDurationExact(duration)).IsEqualTo(expected);
        await Assert.That(string.Equals(TimeRenderingHelpers.FormatDuration(duration), expected, StringComparison.Ordinal))
            .IsEqualTo(sameAsRounded);
    }

    /// <summary>A schedule shows the time left only when it is known and differs from the due time, and shows its times in
    /// full, so due times that differ by a millisecond do not read the same.</summary>
    [Test]
    public async Task Schedules_ShowTheTimeLeftWhereItDiffers(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var due = TimeSpan.FromMilliseconds(4_321);
        var active = new[]
        {
            new ActiveTimerInfo(due, Timeout.InfiniteTimeSpan) { RemainingTime = TimeSpan.FromSeconds(1.5) },
            new ActiveTimerInfo(due, Timeout.InfiniteTimeSpan) { RemainingTime = due },
            new ActiveTimerInfo(due, Timeout.InfiniteTimeSpan) { RemainingTime = TimeSpan.Zero },
            new ActiveTimerInfo(due, Timeout.InfiniteTimeSpan),
            new ActiveTimerInfo(TimeSpan.FromMilliseconds(4_320), TimeSpan.FromMilliseconds(1_250)) { TimesFired = 2 },
        };

        await Assert.That(TimeRenderingHelpers.FormatActiveTimerSurvivors(active)).IsEqualTo(Lines(
            ":",
            "  [dueTime=4.32s, period=1.25s]",
            "  [dueTime=4.321s, period=one-shot]",
            "  [dueTime=4.321s, remaining=0μs, period=one-shot]",
            "  [dueTime=4.321s, remaining=1.5s, period=one-shot]",
            "  [dueTime=4.321s, period=one-shot]"));
        await Assert.That(TimeRenderingHelpers.FormatNoTimerFired(actual: 1, [active[0] with { TimesFired = 1 }])).IsEqualTo(Lines(
            "1 fired (expected=0, actual=1):",
            "  [dueTime=4.321s, remaining=1.5s, period=one-shot, fired=1]"));
    }
}
