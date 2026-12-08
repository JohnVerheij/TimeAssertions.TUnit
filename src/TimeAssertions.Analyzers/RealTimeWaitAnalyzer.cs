using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace TimeAssertions.Analyzers;

/// <summary>
/// Reports a real-time wait in test code: <c>TIMEA002</c> (warning) when the same member, its lambdas and local functions
/// included, also moves a fake clock, otherwise <c>TIMEA001</c> (info).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RealTimeWaitAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [TimeDiagnostics.RealTimeWait, TimeDiagnostics.RealTimeWaitWithFakeClock];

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
            var symbols = TimeSymbols.Create(start.Compilation);
            start.RegisterOperationBlockStartAction(block =>
            {
                var member = new MemberWaits(symbols);
                block.RegisterOperationAction(operation => _ = operation.Operation.Accept(member, argument: null), OperationKind.Invocation);
                block.RegisterOperationBlockEndAction(member.Report);
            });
        });
    }

    /// <summary>The real-time waits of one member, and whether the member moves a fake clock.</summary>
    /// <param name="symbols">The symbols of the compilation.</param>
    private sealed class MemberWaits(TimeSymbols symbols) : OperationVisitor<object?, object?>
    {
        /// <summary>The waits found so far; operation actions of one member may run concurrently.</summary>
        private readonly ConcurrentQueue<IInvocationOperation> _waits = new();

        /// <summary>1 once a call that moves a fake clock was found.</summary>
        private int _movesFakeClock;

        /// <summary>Records an invocation that waits in real time or moves a fake clock.</summary>
        /// <param name="operation">The invocation.</param>
        /// <param name="argument">Not used.</param>
        /// <returns><see langword="null"/>.</returns>
        public override object? VisitInvocation(IInvocationOperation operation, object? argument)
        {
            if (symbols.IsRealTimeWait(operation, systemProviderCounts: true))
            {
                _waits.Enqueue(operation);
            }
            else if (symbols.MovesFakeClock(operation.TargetMethod))
            {
                _ = Interlocked.Exchange(ref _movesFakeClock, 1);
            }

            return null;
        }

        /// <summary>Reports each wait, as a warning when the member moves a fake clock.</summary>
        /// <param name="context">The context of the member's end.</param>
        public void Report(OperationBlockAnalysisContext context)
        {
            var movesFakeClock = Volatile.Read(ref _movesFakeClock) is 1;
            foreach (var wait in _waits)
            {
                if (movesFakeClock)
                {
                    Report(context, TimeDiagnostics.RealTimeWaitWithFakeClock, wait);
                }
                else if (symbols.IsRealTimeWait(wait, systemProviderCounts: false))
                {
                    Report(context, TimeDiagnostics.RealTimeWait, wait);
                }
            }
        }

        /// <summary>Reports <paramref name="descriptor"/> at <paramref name="wait"/>.</summary>
        /// <param name="context">The context of the member's end.</param>
        /// <param name="descriptor">The diagnostic.</param>
        /// <param name="wait">The waiting call.</param>
        private static void Report(OperationBlockAnalysisContext context, DiagnosticDescriptor descriptor, IInvocationOperation wait)
            => context.ReportDiagnostic(Diagnostic.Create(descriptor, wait.Syntax.GetLocation(), TimeSymbols.NameOf(wait.TargetMethod)));
    }
}
