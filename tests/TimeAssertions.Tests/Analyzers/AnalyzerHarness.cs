using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace TimeAssertions.Tests.Analyzers;

/// <summary>
/// Compiles C# snippets against the assemblies this test runs with (the BCL, TUnit, <c>FakeTimeProvider</c> and
/// TimeAssertions) and runs an analyzer on them. A snippet marks each expected diagnostic as <c>{|TIMEA001:code|}</c>;
/// markers may nest. A snippet must compile without errors, so a test cannot pass on code a consumer could not write.
/// </summary>
internal static class AnalyzerHarness
{
    /// <summary>The using directives every snippet starts with.</summary>
    internal const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Diagnostics;
        using System.Threading;
        using System.Threading.Tasks;
        using Microsoft.Extensions.Time.Testing;
        using TimeAssertions;
        using TUnit.Assertions;
        using TUnit.Assertions.Extensions;
        using TUnit.Core;

        """;

    /// <summary>The paths of the assemblies the test runs with, the test assembly itself left out.</summary>
    private static readonly string[] PlatformPaths =
        [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(static path => !string.Equals(Path.GetFileName(path), "TimeAssertions.Tests.dll", StringComparison.OrdinalIgnoreCase))];

    /// <summary>The metadata of <see cref="PlatformPaths"/>, created once.</summary>
    private static readonly Lazy<MetadataReference[]> Platform =
        new(static () => [.. PlatformPaths.Select(static path => MetadataReference.CreateFromFile(path))]);

    /// <summary>
    /// Runs <paramref name="analyzer"/> on the marked snippets and checks that it reports exactly the marked diagnostics,
    /// each with its descriptor's default severity, or as a warning for a rule in <paramref name="enabled"/>.
    /// </summary>
    /// <param name="analyzer">The analyzer.</param>
    /// <param name="sources">The marked sources, one file each.</param>
    /// <param name="cancellationToken">The test's token.</param>
    /// <param name="enabled">Rules raised to warning, as a project's <c>.editorconfig</c> does.</param>
    /// <returns>A task that completes when the check passed.</returns>
    internal static Task VerifyAsync(
        DiagnosticAnalyzer analyzer,
        IReadOnlyList<string> sources,
        CancellationToken cancellationToken,
        params string[] enabled)
        => VerifyAsync(analyzer, sources, static _ => true, cancellationToken, enabled);

    /// <summary>
    /// Runs <paramref name="analyzer"/> on the marked snippets compiled against the assemblies that
    /// <paramref name="reference"/> keeps, and checks that it reports exactly the marked diagnostics.
    /// </summary>
    /// <param name="analyzer">The analyzer.</param>
    /// <param name="sources">The marked sources, one file each.</param>
    /// <param name="reference">Selects the assemblies to reference, by file name.</param>
    /// <param name="cancellationToken">The test's token.</param>
    /// <param name="enabled">Rules raised to warning, as a project's <c>.editorconfig</c> does.</param>
    /// <returns>A task that completes when the check passed.</returns>
    internal static Task VerifyAsync(
        DiagnosticAnalyzer analyzer,
        IReadOnlyList<string> sources,
        Func<string, bool> reference,
        CancellationToken cancellationToken,
        params string[] enabled)
        => VerifyCoreAsync(analyzer, sources, reference, OutputKind.DynamicallyLinkedLibrary, enabled, cancellationToken);

    /// <summary>
    /// Runs <paramref name="analyzer"/> on one marked snippet compiled as a program, so it may use top-level statements,
    /// and checks that it reports exactly the marked diagnostics.
    /// </summary>
    /// <param name="analyzer">The analyzer.</param>
    /// <param name="source">The marked source.</param>
    /// <param name="cancellationToken">The test's token.</param>
    /// <returns>A task that completes when the check passed.</returns>
    internal static Task VerifyProgramAsync(DiagnosticAnalyzer analyzer, string source, CancellationToken cancellationToken)
        => VerifyCoreAsync(analyzer, [source], static _ => true, OutputKind.ConsoleApplication, [], cancellationToken);

    /// <summary>Compiles the marked snippets as <paramref name="outputKind"/> and checks the diagnostics of
    /// <paramref name="analyzer"/>.</summary>
    /// <param name="analyzer">The analyzer.</param>
    /// <param name="sources">The marked sources, one file each.</param>
    /// <param name="reference">Selects the assemblies to reference, by file name.</param>
    /// <param name="outputKind">A library, or a program with top-level statements.</param>
    /// <param name="enabled">Rules raised to warning, as a project's <c>.editorconfig</c> does.</param>
    /// <param name="cancellationToken">The test's token.</param>
    /// <returns>A task that completes when the check passed.</returns>
    private static async Task VerifyCoreAsync(
        DiagnosticAnalyzer analyzer,
        IReadOnlyList<string> sources,
        Func<string, bool> reference,
        OutputKind outputKind,
        string[] enabled,
        CancellationToken cancellationToken)
    {
        var expected = new List<string>();
        var trees = new List<SyntaxTree>();
        for (var i = 0; i < sources.Count; i++)
        {
            var path = string.Create(CultureInfo.InvariantCulture, $"/0/Test{i}.cs");
            var (text, marks) = ParseMarkup(sources[i]);
            trees.Add(CSharpSyntaxTree.ParseText(
                text,
                new CSharpParseOptions(LanguageVersion.Latest),
                path,
                cancellationToken: cancellationToken));
            expected.AddRange(marks.Select(mark => Describe(mark.Id, Severity(analyzer, mark.Id, enabled), path, mark.Span)));
        }

        var compilation = CSharpCompilation.Create(
            "Snippet",
            trees,
            References(reference),
            new CSharpCompilationOptions(outputKind, nullableContextOptions: NullableContextOptions.Enable)
                .WithSpecificDiagnosticOptions(enabled.Select(static id => new KeyValuePair<string, ReportDiagnostic>(id, ReportDiagnostic.Warn))));

        var errors = compilation.GetDiagnostics(cancellationToken).Where(static d => d.Severity is DiagnosticSeverity.Error).ToList();
        if (errors.Count > 0)
        {
            throw new InvalidOperationException("The snippet does not compile:\n" + string.Join('\n', errors));
        }

        var diagnostics = await compilation
            .WithAnalyzers([analyzer], new CompilationWithAnalyzersOptions(
                new AnalyzerOptions([]),
                onAnalyzerException: null,
                concurrentAnalysis: true,
                logAnalyzerExecutionTime: false,
                reportSuppressedDiagnostics: false))
            .GetAnalyzerDiagnosticsAsync(cancellationToken);

        var actual = diagnostics
            .Select(static d => Describe(d.Id, d.Severity, d.Location.SourceTree!.FilePath, d.Location.SourceSpan))
            .Order(StringComparer.Ordinal)
            .ToList();
        expected.Sort(StringComparer.Ordinal);

        if (!actual.SequenceEqual(expected, StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                "The diagnostics differ.\nExpected:\n" + string.Join('\n', expected) + "\nActual:\n" + string.Join('\n', actual)
                + "\nMessages:\n" + string.Join('\n', diagnostics.Select(static d => d.ToString())));
        }
    }

    /// <summary>Runs <paramref name="analyzer"/> on one snippet and returns its diagnostics, for checks of the message.</summary>
    /// <param name="analyzer">The analyzer.</param>
    /// <param name="source">The source, without markup.</param>
    /// <param name="cancellationToken">The test's token.</param>
    /// <returns>The diagnostics.</returns>
    internal static async Task<ImmutableArray<Diagnostic>> DiagnosticsAsync(DiagnosticAnalyzer analyzer, string source, CancellationToken cancellationToken)
    {
        var compilation = CSharpCompilation.Create(
            "Snippet",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest), "/0/Test0.cs", cancellationToken: cancellationToken)],
            References(static _ => true),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        return await compilation.WithAnalyzers([analyzer]).GetAnalyzerDiagnosticsAsync(cancellationToken);
    }

    /// <summary>
    /// Runs <paramref name="analyzer"/> on <paramref name="source"/>, which need not compile (a deeply nested expression can
    /// be too complex for the compiler), and returns the compiler's errors, the analyzer's diagnostics, and the exceptions
    /// the analyzer threw.
    /// </summary>
    /// <param name="analyzer">The analyzer.</param>
    /// <param name="source">The source, without markup.</param>
    /// <param name="enabled">Rules raised to warning, as a project's <c>.editorconfig</c> does.</param>
    /// <param name="cancellationToken">The test's token.</param>
    /// <returns>The compiler's error IDs, each of the analyzer's diagnostics as its ID and the source text it is reported
    /// at, and the analyzer's exceptions.</returns>
    internal static async Task<(IReadOnlyList<string> Errors, IReadOnlyList<(string Id, string Text)> Diagnostics, IReadOnlyList<Exception> Exceptions)> AnalyzeAsync(
        DiagnosticAnalyzer analyzer,
        string source,
        string[] enabled,
        CancellationToken cancellationToken)
    {
        var compilation = CSharpCompilation.Create(
            "Snippet",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest), "/0/Test0.cs", cancellationToken: cancellationToken)],
            References(static _ => true),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable)
                .WithSpecificDiagnosticOptions(enabled.Select(static id => new KeyValuePair<string, ReportDiagnostic>(id, ReportDiagnostic.Warn))));
        var exceptions = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        var diagnostics = await compilation
            .WithAnalyzers([analyzer], new CompilationWithAnalyzersOptions(
                new AnalyzerOptions([]),
                onAnalyzerException: (exception, _, _) => exceptions.Enqueue(exception),
                concurrentAnalysis: true,
                logAnalyzerExecutionTime: false,
                reportSuppressedDiagnostics: false))
            .GetAnalyzerDiagnosticsAsync(cancellationToken);
        string[] errors = [.. compilation.GetDiagnostics(cancellationToken).Where(static d => d.Severity is DiagnosticSeverity.Error).Select(static d => d.Id).Distinct(StringComparer.Ordinal)];
        var text = await compilation.SyntaxTrees[0].GetTextAsync(cancellationToken);
        return (errors, [.. diagnostics.Select(d => (d.Id, text.ToString(d.Location.SourceSpan)))], [.. exceptions]);
    }

    /// <summary>Compiles <paramref name="source"/> against the assemblies of the test, for tests of the analyzers'
    /// helpers.</summary>
    /// <param name="source">The source.</param>
    /// <returns>The compilation.</returns>
    internal static CSharpCompilation Compile(string source)
        => CSharpCompilation.Create(
            "Snippet",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest), "/0/Test0.cs")],
            References(static _ => true),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    /// <summary>Keeps every assembly except TUnit's, <c>FakeTimeProvider</c>'s and TimeAssertions'.</summary>
    /// <param name="fileName">The assembly's file name.</param>
    /// <returns>Whether to reference it.</returns>
    internal static bool WithoutTestLibraries(string fileName)
        => !fileName.StartsWith("TUnit", StringComparison.Ordinal)
            && !fileName.StartsWith("TimeAssertions", StringComparison.Ordinal)
            && !fileName.StartsWith("Microsoft.Extensions.TimeProvider.Testing", StringComparison.Ordinal);

    /// <summary>The metadata references that <paramref name="reference"/> keeps.</summary>
    /// <param name="reference">Selects the assemblies by file name.</param>
    /// <returns>The references.</returns>
    private static IEnumerable<MetadataReference> References(Func<string, bool> reference)
        => PlatformPaths
            .Zip(Platform.Value)
            .Where(pair => reference(Path.GetFileName(pair.First)))
            .Select(static pair => pair.Second);

    /// <summary>The severity a rule is reported with.</summary>
    /// <param name="analyzer">The analyzer that reports it.</param>
    /// <param name="id">The rule.</param>
    /// <param name="enabled">The rules raised to warning.</param>
    /// <returns>The severity.</returns>
    private static DiagnosticSeverity Severity(DiagnosticAnalyzer analyzer, string id, string[] enabled)
        => enabled.Contains(id, StringComparer.Ordinal)
            ? DiagnosticSeverity.Warning
            : analyzer.SupportedDiagnostics.Single(d => string.Equals(d.Id, id, StringComparison.Ordinal)).DefaultSeverity;

    /// <summary>Describes a diagnostic for the comparison.</summary>
    /// <param name="id">The rule.</param>
    /// <param name="severity">The severity.</param>
    /// <param name="path">The file.</param>
    /// <param name="span">The span.</param>
    /// <returns>The description.</returns>
    private static string Describe(string id, DiagnosticSeverity severity, string path, TextSpan span)
        => string.Create(CultureInfo.InvariantCulture, $"{path}[{span.Start}..{span.End}) {id} {severity}");

    /// <summary>Removes the markers from a marked source and returns the marked spans.</summary>
    /// <param name="markup">The marked source.</param>
    /// <returns>The source and the marks.</returns>
    private static (string Text, List<(string Id, TextSpan Span)> Marks) ParseMarkup(string markup)
    {
        var text = new StringBuilder();
        var open = new Stack<(string Id, int Start)>();
        var marks = new List<(string Id, TextSpan Span)>();
        var i = 0;
        while (i < markup.Length)
        {
            if (string.CompareOrdinal(markup, i, "{|", 0, 2) == 0)
            {
                var colon = i + markup.AsSpan(i).IndexOf(':');
                open.Push((markup[(i + 2)..colon], text.Length));
                i = colon + 1;
            }
            else if (string.CompareOrdinal(markup, i, "|}", 0, 2) == 0)
            {
                var (id, start) = open.Pop();
                marks.Add((id, TextSpan.FromBounds(start, text.Length)));
                i += 2;
            }
            else
            {
                text.Append(markup[i]);
                i++;
            }
        }

        return (text.ToString(), marks);
    }
}
