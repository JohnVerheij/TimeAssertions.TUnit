using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.Diagnostics;
using TimeAssertions.Analyzers;

namespace TimeAssertions.Tests.Analyzers;

/// <summary>
/// Every analyzer on very deep expressions, each with the code the rule reports at the deepest point. A binary chain and an
/// interpolated string of 20,000 and 40,000 terms are flat for the compiler, so an analyzer that walks them by recursion
/// is the only thing that overflows the stack; an overflow cannot be caught and takes the compiler down, so these tests
/// fail by crashing the test run. The compiler itself runs out of stack, or reports CS8078, on nested parentheses,
/// conditionals, lambdas and chained calls a few hundred to a few thousand levels deep, so those shapes run at a depth it
/// handles with room to spare.
/// </summary>
[Timeout(300_000)]
internal sealed class DeepExpressionTests
{
    /// <summary>The shapes of deep expressions.</summary>
    internal enum Shape
    {
        /// <summary><c>"" + P + c + c ...</c>: a left-deep chain of operators.</summary>
        BinaryChain,

        /// <summary><c>((((object)(P))))</c>.</summary>
        Parentheses,

        /// <summary><c>b ? (b ? ... (object)(P) ... : d) : d</c>.</summary>
        Conditionals,

        /// <summary><c>$"{P}{c}{c}..."</c>.</summary>
        InterpolatedString,

        /// <summary><c>Run(() => Run(() => ... (object)(P)))</c>.</summary>
        Lambdas,

        /// <summary><c>((object)(P)).Id().Id() ...</c>.</summary>
        FluentChain,
    }

    /// <summary>The rule contexts: the analyzer, the code at the deepest point, and the rules to enable.</summary>
    internal enum Rule
    {
        /// <summary>A real-time <c>Task.Delay</c>: TIMEA001.</summary>
        RealTimeWait,

        /// <summary>A <c>Task.Delay</c> in a member that moves a fake clock: TIMEA002.</summary>
        RealTimeWaitWithFakeClock,

        /// <summary><c>DateTime.Now</c>: TIMEA003.</summary>
        WallClockRead,

        /// <summary>A helper that moves a fake clock, called in a poll: TIMEA004.</summary>
        ClockMovedInPoll,

        /// <summary>A Stopwatch read held by a local and asserted: TIMEA005.</summary>
        StopwatchDurationAsserted,

        /// <summary><c>TimeProvider.System</c>: TIMEA006.</summary>
        SystemTimeProvider,
    }

    /// <summary>Gets every rule with every shape, at each of the shape's sizes.</summary>
    /// <returns>The cases.</returns>
    public static IEnumerable<Func<(Rule, Shape, int)>> Cases()
    {
        foreach (var rule in Enum.GetValues<Rule>())
        {
            foreach (var shape in Enum.GetValues<Shape>())
            {
                foreach (var size in Sizes(shape))
                {
                    yield return () => (rule, shape, size);
                }
            }
        }
    }

    /// <summary>Each analyzer finishes on each deep shape without throwing, and reports the code at the deepest point
    /// where the rule follows that shape: the payload itself, or for TIMEA005 the asserted local that holds it.</summary>
    [Test]
    [MethodDataSource(nameof(Cases))]
    public async Task DeepExpression_IsAnalyzedWithoutOverflow(Rule rule, Shape shape, int size, CancellationToken cancellationToken)
    {
        var (analyzer, payload, enabled, expected) = Context(rule);
        var source = Source(rule, Expression(shape, payload, size));

        var (errors, diagnostics, exceptions) = await AnalyzerHarness.AnalyzeAsync(analyzer, source, enabled, cancellationToken);

        await Assert.That(errors).IsEmpty();
        await Assert.That(exceptions).IsEmpty();
        await Assert.That(diagnostics).IsEquivalentTo(Expected(rule, shape, expected, payload));
    }

    /// <summary>A Stopwatch read passed through 20,000 and 40,000 locals, each declared from the previous one, is followed
    /// to the assertion without a walk as deep as the chain.</summary>
    [Test]
    [Arguments(20_000, DisplayName = "Locals_20000")]
    [Arguments(40_000, DisplayName = "Locals_40000")]
    public Task LongChainOfLocals_IsFollowedWithoutOverflow(int size, CancellationToken cancellationToken)
    {
        var source = new StringBuilder(AnalyzerHarness.Usings, size * 32)
            .AppendLine("public class Chain { [Test] public async Task Test() {")
            .AppendLine("var sw = Stopwatch.StartNew();")
            .AppendLine("var a0 = sw.Elapsed;");
        for (var line = 1; line <= size; line++)
        {
            source.AppendLine(CultureInfo.InvariantCulture, $"var a{line} = a{line - 1} + TimeSpan.Zero;");
        }

        source.AppendLine(CultureInfo.InvariantCulture, $"await Assert.That({{|TIMEA005:a{size}|}}).IsGreaterThan(TimeSpan.Zero);")
            .AppendLine("} }");
        return AnalyzerHarness.VerifyAsync(new StopwatchDurationAssertedAnalyzer(), [source.ToString()], cancellationToken);
    }

    /// <summary>The sizes a shape runs at: 20,000 and 40,000 terms where the compiler stays flat, and about a quarter of
    /// the depth where the compiler itself gave out, for the nested shapes.</summary>
    private static int[] Sizes(Shape shape) => shape switch
    {
        Shape.BinaryChain or Shape.InterpolatedString => [20_000, 40_000],
        Shape.Parentheses => [500],
        Shape.Conditionals => [200],
        Shape.Lambdas => [50],
        _ => [150],
    };

    /// <summary>The analyzer, the code at the deepest point, the enabled rules and the rule reported for a context.</summary>
    private static (DiagnosticAnalyzer Analyzer, string Payload, string[] Enabled, string Expected) Context(Rule rule) => rule switch
    {
        Rule.RealTimeWait => (new RealTimeWaitAnalyzer(), "Task.Delay(10)", [], "TIMEA001"),
        Rule.RealTimeWaitWithFakeClock => (new RealTimeWaitAnalyzer(), "Task.Delay(10)", [], "TIMEA002"),
        Rule.WallClockRead => (new WallClockReadAnalyzer(), "DateTime.Now", [], "TIMEA003"),
        Rule.ClockMovedInPoll => (new ClockMovedInPollAnalyzer(), "Move()", [], "TIMEA004"),
        Rule.StopwatchDurationAsserted => (new StopwatchDurationAssertedAnalyzer(), "sw.Elapsed", [], "TIMEA005"),
        _ => (new SystemTimeProviderAnalyzer(), "TimeProvider.System", ["TIMEA006"], "TIMEA006"),
    };

    /// <summary>The diagnostics a context reports, each as its rule and the text it is reported at: one, at the payload, or
    /// for TIMEA005 at the asserted local <c>v</c>; except that a Stopwatch read is followed only through operators,
    /// conversions and the results of a conditional, not into an interpolated string, a lambda or a call.</summary>
    private static (string Id, string Text)[] Expected(Rule rule, Shape shape, string expected, string payload) => rule switch
    {
        Rule.StopwatchDurationAsserted when shape is not (Shape.BinaryChain or Shape.Parentheses or Shape.Conditionals) => [],
        Rule.StopwatchDurationAsserted => [(expected, "v")],
        _ => [(expected, payload)],
    };

    /// <summary>Builds the member around the deep expression for a rule context.</summary>
    private static string Source(Rule rule, string expression)
    {
        var body = rule switch
        {
            Rule.RealTimeWaitWithFakeClock => $"new FakeTimeProvider().Advance(TimeSpan.FromSeconds(1));\nvar v = {expression};",
            Rule.ClockMovedInPoll => $"SpinWait.SpinUntil(() => ({expression}) != null);",
            Rule.StopwatchDurationAsserted => $"var sw = Stopwatch.StartNew();\nvar v = {expression};\nawait Assert.That(v).IsNotNull();",
            _ => $"var v = {expression};",
        };
        return AnalyzerHarness.Usings + $$"""
            public static class Helpers
            {
                public static T Id<T>(this T value) => value;

                public static object Run(Func<object> f) => f();
            }

            public class Deep
            {
                private readonly FakeTimeProvider _fake = new();

                private bool Move()
                {
                    _fake.Advance(TimeSpan.FromSeconds(1));
                    return true;
                }

                public async Task Test(bool b, string c, object d)
                {
                    await Task.CompletedTask;
            {{body}}
                }
            }
            """;
    }

    /// <summary>Builds a deep expression of <paramref name="size"/> terms with <paramref name="payload"/> at its deepest
    /// point.</summary>
    private static string Expression(Shape shape, string payload, int size)
    {
        var text = new StringBuilder(size * 12);
        switch (shape)
        {
            case Shape.BinaryChain:
                text.Append("\"\" + ").Append(payload);
                for (var i = 0; i < size; i++)
                {
                    text.Append(" + c");
                }

                break;
            case Shape.Parentheses:
                text.Append('(', size).Append("(object)(").Append(payload).Append(')').Append(')', size);
                break;
            case Shape.Conditionals:
                for (var i = 0; i < size; i++)
                {
                    text.Append("b ? (");
                }

                text.Append("(object)(").Append(payload).Append(')');
                for (var i = 0; i < size; i++)
                {
                    text.Append(") : d");
                }

                break;
            case Shape.InterpolatedString:
                text.Append("$\"{").Append(payload).Append('}');
                for (var i = 0; i < size; i++)
                {
                    text.Append("{c}");
                }

                text.Append('"');
                break;
            case Shape.Lambdas:
                for (var i = 0; i < size; i++)
                {
                    text.Append("Helpers.Run(() => ");
                }

                text.Append("(object)(").Append(payload).Append(')').Append(')', size);
                break;
            default:
                text.Append("((object)(").Append(payload).Append("))");
                for (var i = 0; i < size; i++)
                {
                    text.Append(".Id()");
                }

                break;
        }

        return text.ToString();
    }
}
