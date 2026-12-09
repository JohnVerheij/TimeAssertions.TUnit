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

    /// <summary>The methods and constructors that overwrite a local, for
    /// <see cref="OverwrittenLocals_HoldTheNewValue"/>.</summary>
    private const string Overwriters = """
        public static class Refs
        {
            public static void Reset(ref long value) => value = 0;

            public static void Replace(out long value, object assertion) => value = 42;

            public static void Show(in long value) => Console.WriteLine(value);

            public static void Peek(ref readonly long value) => Console.WriteLine(value);

            public static void Clear(this ref long value) => value = 0;

            public static bool Va(__arglist) => true;

            public static int Twice(this int value) => value * 2;
        }

        public sealed class Holder
        {
            public Holder(out long value) => value = 42;

            public Holder(out long value, object assertion) => value = 42;

            public object? Assertion { get; set; }
        }

        """;

    /// <summary>A local overwritten by an <see langword="out"/> or <see langword="ref"/> argument holds the callee's value,
    /// and one overwritten by a deconstruction holds the matching element of a tuple literal, or a value not followed: a
    /// read before the overwrite is still reported, a read after it is not, a later measured value is reported again, and
    /// an <see langword="in"/> argument leaves the value as it is. The overwrite takes effect at the end of the argument
    /// list: a later argument reads the earlier value, an object initializer the new one.</summary>
    [Test]
    public Task OverwrittenLocals_HoldTheNewValue(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new StopwatchDurationAssertedAnalyzer(), [AnalyzerHarness.Usings + Overwriters + """
            public class Overwrites
            {
                private static (TimeSpan, int) Pair() => (TimeSpan.Zero, 1);

                [Test]
                public async Task Test(int count)
                {
                    var sw = Stopwatch.StartNew();
                    var elapsed = sw.ElapsedMilliseconds;
                    await Assert.That({|TIMEA005:elapsed|}).IsGreaterThan(0L);
                    _ = long.TryParse("42", out elapsed);
                    await Assert.That(elapsed).IsEqualTo(42L);
                    elapsed = sw.ElapsedMilliseconds;
                    await Assert.That({|TIMEA005:elapsed|}).IsGreaterThan(0L);
                    Refs.Reset(ref elapsed);
                    await Assert.That(elapsed).IsEqualTo(0L);
                    elapsed = sw.ElapsedMilliseconds;
                    Refs.Replace(out elapsed, Assert.That({|TIMEA005:elapsed|}).IsGreaterThan(0L));
                    await Assert.That(elapsed).IsEqualTo(42L);
                    elapsed = sw.ElapsedMilliseconds;
                    _ = new Holder(out elapsed) { Assertion = Assert.That(elapsed).IsGreaterThan(0L) };
                    elapsed = sw.ElapsedMilliseconds;
                    _ = new Holder(out elapsed, Assert.That({|TIMEA005:elapsed|}).IsGreaterThan(0L));
                    elapsed = sw.ElapsedMilliseconds;
                    Refs.Show(in elapsed);
                    await Assert.That({|TIMEA005:elapsed|}).IsGreaterThan(0L);
                    var factor = 2;
                    _ = factor.Twice();
                    var took = sw.Elapsed;
                    (took, count) = (TimeSpan.Zero, count.Twice());
                    await Assert.That(took).IsEqualTo(TimeSpan.Zero);
                    (took, _) = (sw.Elapsed, 0);
                    await Assert.That({|TIMEA005:took|}).IsGreaterThan(TimeSpan.Zero);
                    (took, count) = Pair();
                    await Assert.That(took).IsEqualTo(TimeSpan.Zero);
                    var (first, (second, third)) = (sw.Elapsed, (1, sw.Elapsed));
                    await Assert.That({|TIMEA005:first|}).IsGreaterThan(TimeSpan.Zero);
                    await Assert.That(second).IsEqualTo(1);
                    await Assert.That({|TIMEA005:third|}).IsGreaterThan(TimeSpan.Zero);
                    (var fourth, var fifth) = (sw.Elapsed, 2);
                    await Assert.That({|TIMEA005:fourth|}).IsGreaterThan(TimeSpan.Zero);
                    await Assert.That(fifth).IsEqualTo(2);
                    (took, first) = (first, took);
                    await Assert.That({|TIMEA005:took|}).IsGreaterThan(TimeSpan.Zero);
                    await Assert.That(first).IsEqualTo(TimeSpan.Zero);
                }
            }
            """], cancellationToken);

    /// <summary>The parameter decides an overwrite, not the keyword at the call: the receiver of a <c>ref this</c>
    /// extension method holds the callee's value after the call, while a <c>ref readonly</c> or <see langword="in"/>
    /// parameter given <c>ref elapsed</c>, and an <c>__arglist</c>, leave the value as it is. A chained assignment passes the
    /// measured value on to each local.</summary>
    [Test]
    public Task ParameterDecidesTheOverwrite_AndChainsPassTheValueOn(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new StopwatchDurationAssertedAnalyzer(), [AnalyzerHarness.Usings + Overwriters + """
            public class Overwrites
            {
                [Test]
                public async Task Test()
                {
                    var sw = Stopwatch.StartNew();
                    var elapsed = sw.ElapsedMilliseconds;
                    elapsed.Clear();
                    await Assert.That(elapsed).IsEqualTo(0L);
                    elapsed = sw.ElapsedMilliseconds;
                    Refs.Peek(ref elapsed);
                    await Assert.That({|TIMEA005:elapsed|}).IsGreaterThan(0L);
                    Refs.Show(ref elapsed);
                    await Assert.That({|TIMEA005:elapsed|}).IsGreaterThan(0L);
                    _ = Refs.Va(__arglist(elapsed));
                    await Assert.That({|TIMEA005:elapsed|}).IsGreaterThan(0L);
                    long first, second;
                    first = second = sw.ElapsedMilliseconds;
                    await Assert.That({|TIMEA005:first|}).IsGreaterThan(0L);
                    await Assert.That({|TIMEA005:second|}).IsGreaterThan(0L);
                }
            }
            """], cancellationToken);

    /// <summary>A deconstruction writes left to right, so a local written twice holds the later value; either result of
    /// <c>?:</c> is followed, its condition is not; and a compound assignment keeps a measured value measured.</summary>
    [Test]
    public Task DeconstructionOrderConditionalsAndCompounds_AreFollowed(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new StopwatchDurationAssertedAnalyzer(), [AnalyzerHarness.Usings + """
            public class Durations
            {
                [Test]
                public async Task Test(bool flag, TimeSpan budget)
                {
                    var sw = Stopwatch.StartNew();
                    var sw1 = Stopwatch.StartNew();
                    var sw2 = Stopwatch.StartNew();
                    var twice = sw.ElapsedMilliseconds;
                    (twice, twice) = (sw.ElapsedMilliseconds, 0L);
                    await Assert.That(twice).IsEqualTo(0L);
                    (twice, twice) = (0L, sw.ElapsedMilliseconds);
                    await Assert.That({|TIMEA005:twice|}).IsGreaterThan(0L);
                    await Assert.That({|TIMEA005:flag ? sw1.Elapsed : sw2.Elapsed|}).IsGreaterThan(TimeSpan.Zero);
                    await Assert.That(sw.Elapsed > budget ? 1 : 0).IsEqualTo(0);
                    var elapsed = sw.ElapsedMilliseconds;
                    elapsed += 2;
                    await Assert.That({|TIMEA005:elapsed|}).IsGreaterThan(0L);
                }
            }
            """], cancellationToken);

    /// <summary>An assignment inside a lambda that does not hold the read is left out, one inside the asserted lambda
    /// counts for a later read in it; the asserted value is the argument of the first parameter, also with named arguments
    /// in another order; and either operand of <c>??</c> is followed, while a <c>??</c> without a measured operand is
    /// left alone.</summary>
    [Test]
    public Task FunctionsNamedArgumentsAndCoalesces_AreFollowed(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new StopwatchDurationAssertedAnalyzer(), [AnalyzerHarness.Usings + """
            public class Durations
            {
                [Test]
                public async Task Test(TimeSpan? budget)
                {
                    var sw = Stopwatch.StartNew();
                    var elapsed = sw.Elapsed;
                    Action unused = () => elapsed = TimeSpan.Zero;
                    await Assert.That({|TIMEA005:elapsed|}).IsGreaterThan(TimeSpan.Zero);
                    var later = TimeSpan.Zero;
                    await Assert.That({|TIMEA005:() => { later = sw.Elapsed; return later; }|}).IsGreaterThan(TimeSpan.Zero);
                    await Assert.That<TimeSpan>(expression: "elapsed", value: {|TIMEA005:sw.Elapsed|}).IsGreaterThan(TimeSpan.Zero);
                    await Assert.That({|TIMEA005:(TimeSpan?)sw.Elapsed ?? TimeSpan.Zero|}).IsGreaterThan(TimeSpan.Zero);
                    await Assert.That(budget ?? TimeSpan.Zero).IsGreaterThanOrEqualTo(TimeSpan.Zero);
                }
            }
            """], cancellationToken);

    /// <summary>A deconstruction with more targets than tuple values, as while typing, does not crash the analyzer.</summary>
    [Test]
    public async Task DeconstructionWithMoreTargetsThanValues_DoesNotThrow(CancellationToken cancellationToken)
    {
        var (errors, _, exceptions) = await AnalyzerHarness.AnalyzeAsync(new StopwatchDurationAssertedAnalyzer(), AnalyzerHarness.Usings + """
            public class Typing
            {
                [Test]
                public async Task Test()
                {
                    var sw = Stopwatch.StartNew();
                    int a, b, d;
                    (a, b, d) = (1, 2);
                    (var x, var y, var z) = (sw.Elapsed, 2);
                    await Assert.That(sw.Elapsed).IsGreaterThan(TimeSpan.Zero);
                }
            }
            """, [], cancellationToken);
        await Assert.That(errors).IsNotEmpty();
        await Assert.That(exceptions).IsEmpty();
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
