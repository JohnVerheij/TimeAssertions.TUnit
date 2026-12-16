using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using TimeAssertions.Analyzers;

namespace TimeAssertions.Tests.Analyzers;

/// <summary>Tests of the descriptors, their help links into the README, and the analyzers' shared parts.</summary>
[Category("Smoke")]
[Timeout(30_000)]
internal sealed class TimeDiagnosticsTests
{
    /// <summary>Every analyzer of the package.</summary>
    private static readonly DiagnosticAnalyzer[] Analyzers =
    [
        new RealTimeWaitAnalyzer(),
        new WallClockReadAnalyzer(),
        new ClockMovedInPollAnalyzer(),
        new StopwatchDurationAssertedAnalyzer(),
        new SystemTimeProviderAnalyzer(),
    ];

    /// <summary>The rules: ID, severity, enabled by default, and a help link to the rule's README section.</summary>
    [Test]
    public async Task Descriptors_HaveTheDesignedSeverityAndHelpLink(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var descriptors = Analyzers.SelectMany(static a => a.SupportedDiagnostics).OrderBy(static d => d.Id, StringComparer.Ordinal).ToList();

        await Assert.That(descriptors.Select(static d => $"{d.Id} {d.DefaultSeverity} {d.IsEnabledByDefault} {d.Category} {d.HelpLinkUri}")).IsEquivalentTo(
        [
            "TIMEA001 Info True TimeAssertions https://timeassertions.dev/#timea001",
            "TIMEA002 Warning True TimeAssertions https://timeassertions.dev/#timea002",
            "TIMEA003 Info True TimeAssertions https://timeassertions.dev/#timea003",
            "TIMEA004 Warning True TimeAssertions https://timeassertions.dev/#timea004",
            "TIMEA005 Info True TimeAssertions https://timeassertions.dev/#timea005",
            "TIMEA006 Info False TimeAssertions https://timeassertions.dev/#timea006",
        ]);
    }

    /// <summary>The README has a section heading for every rule, the anchor its help link points to.</summary>
    [Test]
    public async Task Readme_HasASectionForEveryRule(CancellationToken cancellationToken)
    {
        var readme = await File.ReadAllLinesAsync(Path.Combine(RepositoryRoot(), "README.md"), cancellationToken);
        var headings = readme.Where(static line => line.StartsWith("### TIMEA", StringComparison.Ordinal)).Select(static line => line[4..]).ToList();

        await Assert.That(headings).IsEquivalentTo(Analyzers.SelectMany(static a => a.SupportedDiagnostics).Select(static d => d.Id));
    }

    /// <summary>Each analyzer rejects a null context.</summary>
    [Test]
    public async Task Initialize_NullContext_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var analyzer in Analyzers)
        {
            await Assert.That(() => analyzer.Initialize(null!)).ThrowsExactly<ArgumentNullException>();
        }
    }

    /// <summary>A compilation without the BCL types resolves no symbol and no member, and nothing throws.</summary>
    [Test]
    public async Task TimeSymbols_EmptyCompilation_ResolvesNothing(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var symbols = TimeSymbols.Create(CSharpCompilation.Create("Empty"));

        using (Assert.Multiple())
        {
            await Assert.That(symbols.TimeProvider).IsNull();
            await Assert.That(symbols.TimeProviderSystem).IsNull();
            await Assert.That(symbols.TimeSpanZero).IsNull();
            await Assert.That(symbols.WallClockProperties).IsEmpty();
            await Assert.That(symbols.StopwatchElapsed).IsEmpty();
            await Assert.That(TimeSymbols.Member(null, "System")).IsNull();
        }
    }

    /// <summary>Every analyzer runs on a compilation without the BCL types it looks for, and reports nothing.</summary>
    [Test]
    public async Task Analyzers_OnACompilationWithoutReferences_ReportNothing(CancellationToken cancellationToken)
    {
        var compilation = CSharpCompilation.Create(
            "Empty",
            [CSharpSyntaxTree.ParseText("class C { void M() { } }", cancellationToken: cancellationToken)],
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                .WithSpecificDiagnosticOptions([new KeyValuePair<string, ReportDiagnostic>("TIMEA006", ReportDiagnostic.Warn)]));

        var diagnostics = await compilation.WithAnalyzers([.. Analyzers]).GetAnalyzerDiagnosticsAsync(cancellationToken);

        await Assert.That(diagnostics).IsEmpty();
    }

    /// <summary>Finds the repository root: the folder of the solution file, above the test's output folder.</summary>
    /// <returns>The repository root.</returns>
    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory.GetFiles("TimeAssertions.TUnit.slnx").Length is 0)
        {
            directory = directory.Parent ?? throw new InvalidOperationException("No TimeAssertions.TUnit.slnx above " + AppContext.BaseDirectory);
        }

        return directory.FullName;
    }

    /// <summary>A type the compilation does not reference matches nothing, also not another missing symbol.</summary>
    [Test]
    public async Task TimeSymbols_Is_NullMatchesNothing(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var compilation = CSharpCompilation.Create(
            "Types",
            [CSharpSyntaxTree.ParseText("public class A { } public class B { }", cancellationToken: cancellationToken)]);
        var a = compilation.GetTypeByMetadataName("A");
        var b = compilation.GetTypeByMetadataName("B");

        using (Assert.Multiple())
        {
            await Assert.That(TimeSymbols.Is(a, a)).IsTrue();
            await Assert.That(TimeSymbols.Is(a, b)).IsFalse();
            await Assert.That(TimeSymbols.Is(a, expected: null)).IsFalse();
            await Assert.That(TimeSymbols.Is(symbol: null, a)).IsFalse();
            await Assert.That(TimeSymbols.Is(symbol: null, expected: null)).IsFalse();
        }
    }
}
