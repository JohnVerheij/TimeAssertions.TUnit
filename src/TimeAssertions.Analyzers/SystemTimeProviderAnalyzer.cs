using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace TimeAssertions.Analyzers;

/// <summary>
/// Reports <c>TIMEA006</c> (info, disabled until a project enables it, as a unit test project does) for
/// <c>TimeProvider.System</c>, except as the bound of the test's own waits (<c>WaitAsync</c>, a
/// <c>CancellationTokenSource</c>, a <c>Task.Delay</c> given to <c>Task.WhenAny</c> with a task that is not a delay), as
/// the provider of a <c>Task.Delay</c> that <c>TIMEA002</c> reports, and as a value compared by a TUnit assertion.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SystemTimeProviderAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [TimeDiagnostics.SystemTimeProvider];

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
                var member = new MemberReferences(symbols);
                block.RegisterOperationAction(
                    operation => _ = operation.Operation.Accept(member, argument: null),
                    OperationKind.PropertyReference,
                    OperationKind.Invocation);
                block.RegisterOperationBlockEndAction(member.Report);
            });
        });
    }

    /// <summary>The references to <c>TimeProvider.System</c> of one member, and whether the member moves a fake clock.</summary>
    /// <param name="symbols">The symbols of the compilation.</param>
    private sealed class MemberReferences(TimeSymbols symbols) : OperationVisitor<object?, object?>
    {
        /// <summary>The references to report; operation actions of one member may run concurrently.</summary>
        private readonly ConcurrentQueue<IOperation> _references = new();

        /// <summary>The references that are the provider of a <c>Task.Delay</c>, with that call.</summary>
        private readonly ConcurrentQueue<(IOperation Reference, IInvocationOperation Delay)> _delayProviders = new();

        /// <summary>1 once a call that moves a fake clock was found.</summary>
        private int _movesFakeClock;

        /// <summary>Records a call that moves a fake clock.</summary>
        /// <param name="operation">The invocation.</param>
        /// <param name="argument">Not used.</param>
        /// <returns><see langword="null"/>.</returns>
        public override object? VisitInvocation(IInvocationOperation operation, object? argument)
        {
            if (symbols.MovesFakeClock(operation.TargetMethod))
            {
                _ = Interlocked.Exchange(ref _movesFakeClock, 1);
            }

            return null;
        }

        /// <summary>Records a reference to <c>TimeProvider.System</c> that is not one of the allowed uses.</summary>
        /// <param name="operation">The property reference.</param>
        /// <param name="argument">Not used.</param>
        /// <returns><see langword="null"/>.</returns>
        public override object? VisitPropertyReference(IPropertyReferenceOperation operation, object? argument)
        {
            if (!TimeSymbols.Is(operation.Property, symbols.TimeProviderSystem) || TimeSymbols.IsInNameOf(operation))
            {
                return null;
            }

            var parent = ArgumentOf(operation)?.Parent;
            if (parent is IInvocationOperation call && symbols.IsTaskDelay(call.TargetMethod))
            {
                RecordDelayProvider(operation, call);
            }
            else if (!IsAllowedUse(parent))
            {
                _references.Enqueue(operation);
            }

            return null;
        }

        /// <summary>
        /// Reports the references, and the providers of the <c>Task.Delay</c> calls that <c>TIMEA002</c> does not report:
        /// it reports a real-time wait on the system clock in a member that moves a fake clock.
        /// </summary>
        /// <param name="context">The context of the member's end.</param>
        public void Report(OperationBlockAnalysisContext context)
        {
            var movesFakeClock = Volatile.Read(ref _movesFakeClock) is 1;
            foreach (var reference in _references)
            {
                Report(context, reference, TimeDiagnostics.SystemTimeProviderUse);
            }

            foreach (var (reference, delay) in _delayProviders)
            {
                if (!movesFakeClock || !symbols.IsRealTimeWait(delay, systemProviderCounts: true))
                {
                    Report(context, reference, TimeDiagnostics.SystemTimeProviderDelay);
                }
            }
        }

        /// <summary>Reports <c>TIMEA006</c> at <paramref name="reference"/>.</summary>
        /// <param name="context">The context of the member's end.</param>
        /// <param name="reference">The reference to <c>TimeProvider.System</c>.</param>
        /// <param name="advice">What to do instead.</param>
        private static void Report(OperationBlockAnalysisContext context, IOperation reference, string advice)
            => context.ReportDiagnostic(Diagnostic.Create(TimeDiagnostics.SystemTimeProvider, reference.Syntax.GetLocation(), advice));

        /// <summary>Gets the argument that <paramref name="reference"/> is the value of, through conversions: an assertion
        /// that takes an object receives the provider through one.</summary>
        /// <param name="reference">The reference to <c>TimeProvider.System</c>.</param>
        /// <returns>The argument, or <see langword="null"/> when the reference is not an argument.</returns>
        private static IArgumentOperation? ArgumentOf(IOperation reference)
        {
            var parent = reference.Parent;
            while (parent is IConversionOperation conversion)
            {
                parent = conversion.Parent;
            }

            return parent as IArgumentOperation;
        }

        /// <summary>Records the provider of a <c>Task.Delay</c>, unless the delay is a bound given to <c>Task.WhenAny</c>.</summary>
        /// <param name="reference">The reference to <c>TimeProvider.System</c>.</param>
        /// <param name="delay">The <c>Task.Delay</c> call it is the provider of.</param>
        private void RecordDelayProvider(IOperation reference, IInvocationOperation delay)
        {
            if (!symbols.IsBoundOfWhenAny(delay))
            {
                _delayProviders.Enqueue((reference, delay));
            }
        }

        /// <summary>Whether the reference is the argument of a call or creation that may take the system clock in a unit
        /// test: a <c>CancellationTokenSource</c>, <c>WaitAsync</c> of a task, or a TUnit assertion.</summary>
        /// <param name="parent">The call or creation the reference is an argument of, or <see langword="null"/>.</param>
        /// <returns>Whether the use is allowed.</returns>
        private bool IsAllowedUse(IOperation? parent) => parent switch
        {
            IObjectCreationOperation creation => TimeSymbols.Is(creation.Type, symbols.CancellationTokenSource),
            IInvocationOperation call => IsAllowedCall(call.TargetMethod),
            _ => false,
        };

        /// <summary>Whether a call may take the system clock in a unit test.</summary>
        /// <param name="method">The invoked method.</param>
        /// <returns>Whether it is <c>WaitAsync</c> of a task, or a TUnit assertion.</returns>
        private bool IsAllowedCall(IMethodSymbol method)
        {
            var type = method.ContainingType.OriginalDefinition;
            var isTask = TimeSymbols.Is(type, symbols.Task) || TimeSymbols.Is(type, symbols.TaskOfT);
            return (isTask && string.Equals(method.Name, "WaitAsync", StringComparison.Ordinal)) || TimeSymbols.IsTUnitAssertion(method);
        }
    }
}
