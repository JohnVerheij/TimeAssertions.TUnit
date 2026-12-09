using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using TimeAssertions.Analyzers;

namespace TimeAssertions.Tests.Analyzers;

/// <summary>Tests for <see cref="SystemTimeProviderAnalyzer"/> (<c>TIMEA006</c>, info, disabled by default).</summary>
[Category("Smoke")]
[Timeout(30_000)]
internal sealed class SystemTimeProviderAnalyzerTests
{
    /// <summary>The code every test below uses, with the rule's marks.</summary>
    private const string Uses = AnalyzerHarness.Usings + """
        public sealed class Service(TimeProvider timeProvider)
        {
            public TimeProvider Clock { get; } = timeProvider;
        }

        public static class Other
        {
            public static Task WaitAsync(TimeProvider timeProvider) => Task.CompletedTask;
        }

        public class Uses
        {
            private readonly TimeProvider _clock = {|TIMEA006:TimeProvider.System|};

            [Test]
            public async Task Test(TimeProvider? injected, CancellationToken ct)
            {
                _ = new Service({|TIMEA006:TimeProvider.System|});
                _ = {|TIMEA006:TimeProvider.System|}.GetUtcNow();
                _ = {|TIMEA006:TimeProvider.System|}.LocalTimeZone;
                _ = injected ?? {|TIMEA006:TimeProvider.System|};
                _ = Task.FromResult({|TIMEA006:TimeProvider.System|});
                await Other.WaitAsync({|TIMEA006:TimeProvider.System|});

                await Task.CompletedTask.WaitAsync(TimeSpan.FromSeconds(10), TimeProvider.System, ct);
                _ = await Task.FromResult(1).WaitAsync(TimeSpan.FromSeconds(10), TimeProvider.System, ct);
                using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(10), TimeProvider.System);
                await Task.Delay(TimeSpan.FromMilliseconds(5), {|TIMEA006:TimeProvider.System|}, ct);
                await Task.Delay(Timeout.InfiniteTimeSpan, {|TIMEA006:TimeProvider.System|}, ct);
                await Task.WhenAny(Task.CompletedTask, Task.Delay(TimeSpan.FromSeconds(10), TimeProvider.System, ct));
                await Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(1), {|TIMEA006:TimeProvider.System|}, ct), Task.Delay(TimeSpan.FromSeconds(2), ct));
                await Task.WhenAny((Task[])[Task.CompletedTask, Task.Delay(TimeSpan.FromSeconds(1), TimeProvider.System, ct)]);
                await Task.WhenAny((Task[])[.. Array.Empty<Task>(), Task.Delay(TimeSpan.FromSeconds(1), {|TIMEA006:TimeProvider.System|}, ct)]);
                await Assert.That(_clock).IsSameReferenceAs(TimeProvider.System);
                await Assert.That(TimeProvider.System).IsNotNull();
                _ = nameof(TimeProvider.System);
                _ = nameof(TimeProvider.System.LocalTimeZone);
            }

            public async Task MovesAFakeClock(CancellationToken ct)
            {
                var time = new FakeTimeProvider();
                time.Advance(TimeSpan.FromSeconds(1));
                await Task.Delay(TimeSpan.FromMilliseconds(5), TimeProvider.System, ct);
                await Task.Delay(TimeSpan.Zero, {|TIMEA006:TimeProvider.System|}, ct);
                _ = {|TIMEA006:TimeProvider.System|}.GetUtcNow();
            }
        }
        """;

    /// <summary>The message advises injecting the fake clock, except for the clock of a <c>Task.Delay</c>, where the fake
    /// clock would make a test that advances it itself wait forever: there it advises waiting for the effect.</summary>
    [Test]
    public async Task Messages_GiveTheAdviceOfTheUse(CancellationToken cancellationToken)
    {
        var compilation = AnalyzerHarness.Compile(AnalyzerHarness.Usings + """
            public static class C
            {
                public static async Task M(CancellationToken ct)
                {
                    _ = TimeProvider.System.GetUtcNow();
                    await Task.Delay(TimeSpan.FromMilliseconds(5), TimeProvider.System, ct);
                }
            }
            """);
        var options = compilation.Options.WithSpecificDiagnosticOptions([new KeyValuePair<string, ReportDiagnostic>("TIMEA006", ReportDiagnostic.Warn)]);
        var diagnostics = await compilation.WithOptions(options)
            .WithAnalyzers([new SystemTimeProviderAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(cancellationToken);
        string[] messages = [.. diagnostics.OrderBy(static d => d.Location.SourceSpan.Start).Select(static d => d.GetMessage(CultureInfo.InvariantCulture))];

        await Assert.That(messages).IsEquivalentTo(
        [
            "TimeProvider.System in a unit test: inject the fake clock (the bound of the test's own WaitAsync or CancellationTokenSource may stay on TimeProvider.System)",
            "TimeProvider.System in a unit test: this Task.Delay waits on the system clock; wait for the effect instead, not on the fake clock the test advances itself",
        ]);
    }

    /// <summary>The rule is disabled by default: nothing is reported until a project enables it.</summary>
    [Test]
    public Task Disabled_ReportsNothing(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new SystemTimeProviderAnalyzer(), [Uses.Replace("{|TIMEA006:", string.Empty, System.StringComparison.Ordinal).Replace("|}", string.Empty, System.StringComparison.Ordinal)], cancellationToken);

    /// <summary>Enabled, as a unit test project's <c>.editorconfig</c> does, the rule reports every use of the system clock,
    /// a <c>Task.Delay</c> on it included, except the bounds of the test's own waits (<c>WaitAsync</c>, a
    /// <c>CancellationTokenSource</c>, a delay given to <c>Task.WhenAny</c> with a task that is not a delay, not only with a
    /// spread), the provider
    /// of a delay that TIMEA002 reports in a member that moves a fake clock, an assertion's value or expected value, and a
    /// <see langword="nameof"/>.</summary>
    [Test]
    public Task Enabled_ReportsTheUsesOfTheSystemClock(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new SystemTimeProviderAnalyzer(), [Uses], cancellationToken, "TIMEA006");
}
