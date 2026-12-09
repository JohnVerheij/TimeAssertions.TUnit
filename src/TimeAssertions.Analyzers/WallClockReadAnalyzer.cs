using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace TimeAssertions.Analyzers;

/// <summary>
/// Reports <c>TIMEA003</c> (info) for a read of the wall clock in test code: <c>DateTime.Now</c>, <c>DateTime.UtcNow</c>,
/// <c>DateTime.Today</c>, <c>DateTimeOffset.Now</c> or <c>DateTimeOffset.UtcNow</c>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class WallClockReadAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [TimeDiagnostics.WallClockRead];

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var visitor = new WallClockReads(TimeSymbols.Create(start.Compilation));
            start.RegisterOperationAction(context => _ = context.Operation.Accept(visitor, context), OperationKind.PropertyReference);
        });
    }

    /// <summary>Reports the property references that read the wall clock.</summary>
    /// <param name="symbols">The symbols of the compilation.</param>
    private sealed class WallClockReads(TimeSymbols symbols) : OperationVisitor<OperationAnalysisContext, object?>
    {
        /// <summary>Reports a reference that reads the wall clock, unless a <see langword="nameof"/> only names it.</summary>
        /// <param name="operation">The property reference.</param>
        /// <param name="argument">The analysis context.</param>
        /// <returns><see langword="null"/>.</returns>
        public override object? VisitPropertyReference(IPropertyReferenceOperation operation, OperationAnalysisContext argument)
        {
            if (symbols.WallClockProperties.Contains(operation.Property) && !TimeSymbols.IsInNameOf(operation))
            {
                argument.ReportDiagnostic(Diagnostic.Create(
                    TimeDiagnostics.WallClockRead,
                    operation.Syntax.GetLocation(),
                    TimeSymbols.NameOf(operation.Property)));
            }

            return null;
        }
    }
}
