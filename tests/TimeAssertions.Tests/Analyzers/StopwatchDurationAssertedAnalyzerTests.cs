using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TimeAssertions.Analyzers;

namespace TimeAssertions.Tests.Analyzers;

/// <summary>Tests for <see cref="StopwatchDurationAssertedAnalyzer"/> (<c>TIMEA005</c>, info).</summary>
[Category("Smoke")]
[Timeout(30_000)]
internal sealed class StopwatchDurationAssertedAnalyzerTests
{
    /// <summary>A value of <c>Assert.That</c> that is a measured duration is reported: each elapsed property, both
    /// <c>GetElapsedTime</c> forms, a conversion, a member of the <c>TimeSpan</c>, an operator on either side, a lambda that
    /// returns it, and a local whose last value is one.</summary>
    [Test]
    public Task MeasuredDurations_AreInfo(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new StopwatchDurationAssertedAnalyzer(), [AnalyzerHarness.Usings + """
            public class Durations
            {
                [Test]
                public async Task Test()
                {
                    var sw = Stopwatch.StartNew();
                    var start = Stopwatch.GetTimestamp();
                    var elapsed = sw.Elapsed;
                    var millis = elapsed.TotalMilliseconds;
                    TimeSpan later;
                    later = TimeProvider.System.GetElapsedTime(start);
                    await Assert.That({|TIMEA005:sw.ElapsedMilliseconds|}).IsLessThan(500L);
                    await Assert.That({|TIMEA005:sw.ElapsedTicks|}).IsGreaterThan(0L);
                    await Assert.That({|TIMEA005:(double)sw.ElapsedMilliseconds|}).IsLessThan(500d);
                    await Assert.That({|TIMEA005:sw.Elapsed < TimeSpan.FromSeconds(1)|}).IsTrue();
                    await Assert.That({|TIMEA005:TimeSpan.FromSeconds(1) > sw.Elapsed|}).IsTrue();
                    await Assert.That({|TIMEA005:-sw.Elapsed|}).IsLessThan(TimeSpan.Zero);
                    await Assert.That({|TIMEA005:sw.Elapsed.TotalSeconds|}).IsLessThan(1d);
                    await Assert.That({|TIMEA005:sw.Elapsed.Add(TimeSpan.Zero)|}).IsLessThan(TimeSpan.FromSeconds(1));
                    await Assert.That({|TIMEA005:elapsed|}).IsLessThan(TimeSpan.FromSeconds(1));
                    await Assert.That({|TIMEA005:millis|}).IsLessThan(1_000d);
                    await Assert.That({|TIMEA005:later|}).IsLessThan(TimeSpan.FromSeconds(1));
                    await Assert.That({|TIMEA005:Stopwatch.GetElapsedTime(start)|}).IsLessThan(TimeSpan.FromSeconds(1));
                    await Assert.That({|TIMEA005:() => sw.Elapsed|}).IsLessThan(TimeSpan.FromSeconds(1));
                    var total = TimeSpan.Zero;
                    total += sw.Elapsed;
                    await Assert.That({|TIMEA005:total|}).IsLessThan(TimeSpan.FromSeconds(1));
                    await Assert.That({|TIMEA005:() => { var e = sw.Elapsed; return e; }|}).IsLessThan(TimeSpan.FromSeconds(1));
                }
            }
            """], cancellationToken);

    /// <summary>A compound assignment of another value keeps a local's verdict from its earlier value, a lambda's own
    /// returns count but those of a lambda inside it do not, and a compound assignment to a field is not followed.</summary>
    [Test]
    public Task CompoundAssignmentsAndNestedLambdas_AreFollowedPrecisely(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new StopwatchDurationAssertedAnalyzer(), [AnalyzerHarness.Usings + """
            public class Durations
            {
                private TimeSpan _sum;

                [Test]
                public async Task Test()
                {
                    var sw = Stopwatch.StartNew();
                    var count = 0L;
                    count += 2;
                    _sum += sw.Elapsed;
                    await Assert.That(count).IsEqualTo(2L);
                    await Assert.That(() => { Func<TimeSpan> later = () => sw.Elapsed; return 1; }).IsEqualTo(1);
                    await Assert.That(() => { var copy = later(); return 2; TimeSpan later() => sw.Elapsed; }).IsEqualTo(2);
                }
            }
            """], cancellationToken);

    /// <summary>A chain of 200 assignments that each read the previous value twice, on one local and across locals, is
    /// analyzed once per assignment: without the memoized verdicts the analysis doubles with each line and does not finish.
    /// The class timeout is only a guard against a hang.</summary>
    [Test]
    [Arguments(true, DisplayName = "Chain_SameLocal_FromAStopwatch")]
    [Arguments(false, DisplayName = "Chain_SameLocal_FromAConstant")]
    public Task LongChainOnOneLocal_IsAnalyzedOnce(bool measured, CancellationToken cancellationToken)
    {
        var source = new StringBuilder(AnalyzerHarness.Usings)
            .AppendLine("public class Chain { [Test] public async Task Test() {")
            .AppendLine("var sw = Stopwatch.StartNew();")
            .AppendLine(measured ? "var x = sw.ElapsedMilliseconds;" : "var x = 1L;");
        for (var line = 0; line < 200; line++)
        {
            source.AppendLine("x = x + x;");
        }

        source.AppendLine(measured ? "await Assert.That({|TIMEA005:x|}).IsGreaterThan(0L);" : "await Assert.That(x).IsGreaterThan(0L);")
            .AppendLine("} }");
        return AnalyzerHarness.VerifyAsync(new StopwatchDurationAssertedAnalyzer(), [source.ToString()], cancellationToken);
    }

    /// <summary>The same chain across 200 locals, each declared from the previous one read twice.</summary>
    [Test]
    [Arguments(true, DisplayName = "Chain_Locals_FromAStopwatch")]
    [Arguments(false, DisplayName = "Chain_Locals_FromAConstant")]
    public Task LongChainAcrossLocals_IsAnalyzedOnce(bool measured, CancellationToken cancellationToken)
    {
        var source = new StringBuilder(AnalyzerHarness.Usings)
            .AppendLine("public class Chain { [Test] public async Task Test() {")
            .AppendLine("var sw = Stopwatch.StartNew();")
            .AppendLine(measured ? "var a0 = sw.ElapsedMilliseconds;" : "var a0 = 1L;");
        for (var line = 1; line <= 200; line++)
        {
            source.AppendLine(CultureInfo.InvariantCulture, $"var a{line} = a{line - 1} + a{line - 1};");
        }

        source.AppendLine(measured ? "await Assert.That({|TIMEA005:a200|}).IsGreaterThan(0L);" : "await Assert.That(a200).IsGreaterThan(0L);")
            .AppendLine("} }");
        return AnalyzerHarness.VerifyAsync(new StopwatchDurationAssertedAnalyzer(), [source.ToString()], cancellationToken);
    }

    /// <summary>A read that is only an argument of a constructor or a call, part of an interpolated string, a local whose
    /// later value is another one, a local set only as an <see langword="out"/> argument, a field, a property of another
    /// type named like elapsed time, the elapsed time of a fake clock, a static member of the <c>TimeSpan</c>, a method of
    /// another type named <c>GetElapsedTime</c>, a lambda that returns nothing or another value, a method group, and a
    /// <c>That</c> of another type are left alone.</summary>
    [Test]
    public Task OtherValues_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new StopwatchDurationAssertedAnalyzer(), [AnalyzerHarness.Usings + """
            public sealed record Response(long ElapsedMs);

            public sealed record Outcome(int[] Items, TimeSpan Took);

            public static class Timing
            {
                public static TimeSpan GetElapsedTime(long start) => TimeSpan.FromTicks(start);
            }

            public static class Other
            {
                public static TimeSpan That(TimeSpan value) => value;
            }

            public class Durations
            {
                private TimeSpan _elapsed;

                private static int Count() => 3;

                [Test]
                public async Task Test(Response response, int[] items)
                {
                    var sw = Stopwatch.StartNew();
                    var fake = new FakeTimeProvider();
                    var start = fake.GetTimestamp();
                    Console.WriteLine(sw.Elapsed);
                    _elapsed = sw.Elapsed;
                    var outcome = new Outcome(items, sw.Elapsed);
                    var line = $"took {sw.ElapsedMilliseconds} ms";
                    var rounded = Math.Round(sw.Elapsed.TotalMilliseconds);
                    var t = sw.ElapsedMilliseconds;
                    t = 5;
                    _ = int.TryParse("1", out var parsed);
                    _ = long.TryParse("2", out var given);
                    await Assert.That(outcome.Items.Length).IsEqualTo(3);
                    await Assert.That(line).IsNotEmpty();
                    await Assert.That(rounded).IsGreaterThanOrEqualTo(0d);
                    await Assert.That(t).IsEqualTo(5L);
                    await Assert.That(parsed).IsEqualTo(1);
                    parsed = sw.Elapsed.Milliseconds;
                    await Assert.That(given).IsEqualTo(2L);
                    await Assert.That(_elapsed).IsLessThan(TimeSpan.FromSeconds(1));
                    await Assert.That(response.ElapsedMs).IsEqualTo(0L);
                    await Assert.That(fake.GetElapsedTime(start)).IsEqualTo(TimeSpan.Zero);
                    await Assert.That(TimeSpan.FromSeconds(1)).IsEqualTo(TimeSpan.FromSeconds(1));
                    await Assert.That(TimeSpan.FromSeconds(1).TotalSeconds).IsEqualTo(1d);
                    await Assert.That(Timing.GetElapsedTime(0)).IsEqualTo(TimeSpan.Zero);
                    await Assert.That(() => { _ = sw.Elapsed; }).ThrowsNothing();
                    await Assert.That(() => outcome.Items.Length).IsEqualTo(3);
                    await Assert.That(Count).IsEqualTo(3);
                    _ = Other.That(sw.Elapsed);
                }
            }
            """], cancellationToken);
}
