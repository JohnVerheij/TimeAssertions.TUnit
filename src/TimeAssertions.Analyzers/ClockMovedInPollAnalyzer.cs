using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace TimeAssertions.Analyzers;

/// <summary>
/// Reports <c>TIMEA004</c> (warning) for a fake clock moved inside a delegate that a poll evaluates again on every
/// retry: the source of TUnit's <c>Eventually</c> or <c>WaitsFor</c> (the delegate given to <c>Assert.That</c>) and its
/// assertion builder, the condition of <c>SpinWait.SpinUntil</c>, of <c>WaitUntilAsync</c>, and of <c>AdvanceUntilAsync</c>.
/// A call to a method declared in the same file whose body moves a fake clock is reported at that call.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ClockMovedInPollAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [TimeDiagnostics.ClockMovedInPoll];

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
            var visitor = new Polls(TimeSymbols.Create(start.Compilation));
            start.RegisterOperationAction(context => _ = context.Operation.Accept(visitor, context), OperationKind.Invocation);
        });
    }

    /// <summary>
    /// Whether <paramref name="method"/> is declared in the file of <paramref name="root"/> with a body that calls a method
    /// that moves a fake clock. Only the same file is read, through its own semantic model.
    /// </summary>
    /// <param name="method">The called method.</param>
    /// <param name="model">The semantic model of the file, or <see langword="null"/> when there is none.</param>
    /// <param name="root">The root of the poll's syntax tree.</param>
    /// <param name="symbols">The symbols of the compilation.</param>
    /// <param name="cancellationToken">The analysis's token.</param>
    /// <returns>Whether its body moves a fake clock.</returns>
    internal static bool BodyMovesFakeClock(
        IMethodSymbol method,
        SemanticModel? model,
        SyntaxNode root,
        TimeSymbols symbols,
        CancellationToken cancellationToken)
    {
        if (model is null)
        {
            return false;
        }

        foreach (var declaration in method.DeclaringSyntaxReferences.Where(reference => reference.SyntaxTree == root.SyntaxTree))
        {
            // The innermost node of the span: a local function of top-level statements shares its span with the global
            // statement around it, which has no operation of its own.
            var body = model.GetOperation(root.FindNode(declaration.Span, getInnermostNodeForTie: true), cancellationToken);
            if (body is not null
                && body.DescendantsAndSelf().OfType<IInvocationOperation>().Any(call => symbols.MovesFakeClock(call.TargetMethod)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Reports every call that moves a fake clock inside the polled delegates of a poll.</summary>
    /// <param name="symbols">The symbols of the compilation.</param>
    private sealed class Polls(TimeSymbols symbols) : OperationVisitor<OperationAnalysisContext, object?>
    {
        /// <summary>Reports the calls that move a fake clock inside the delegates of a poll.</summary>
        /// <param name="operation">The invocation.</param>
        /// <param name="argument">The analysis context.</param>
        /// <returns><see langword="null"/>.</returns>
        public override object? VisitInvocation(IInvocationOperation operation, OperationAnalysisContext argument)
        {
            if (!IsPoll(operation.TargetMethod))
            {
                return null;
            }

            var root = operation.Syntax.AncestorsAndSelf().Last();
            foreach (var polled in PolledDelegates(operation))
            {
                foreach (var (location, mover) in ClockMoves(polled, operation.SemanticModel, root, argument.CancellationToken))
                {
                    argument.ReportDiagnostic(Diagnostic.Create(
                        TimeDiagnostics.ClockMovedInPoll,
                        location,
                        TimeSymbols.NameOf(mover),
                        TimeSymbols.NameOf(operation.TargetMethod)));
                }
            }

            return null;
        }

        /// <summary>Gets the arguments of <paramref name="invocation"/> whose parameter is a delegate.</summary>
        /// <param name="invocation">The invocation.</param>
        /// <returns>The values of those arguments.</returns>
        private static IEnumerable<IOperation> DelegateArguments(IInvocationOperation invocation)
            => invocation.TargetMethod.Parameters
                .Where(static parameter => parameter.Type.TypeKind is TypeKind.Delegate)
                .Select(parameter => TimeSymbols.Argument(invocation, parameter).Value);

        /// <summary>Whether <paramref name="method"/> evaluates a delegate again until a condition holds.</summary>
        /// <param name="method">The invoked method.</param>
        /// <returns>Whether it is <c>Eventually</c>, <c>WaitsFor</c>, <c>SpinUntil</c>, <c>WaitUntilAsync</c> or
        /// <c>AdvanceUntilAsync</c>.</returns>
        private bool IsPoll(IMethodSymbol method)
        {
            var type = method.ContainingType;
            return method.Name switch
            {
                "Eventually" or "WaitsFor" => TimeSymbols.Is(type, symbols.AssertionExtensions),
                "SpinUntil" => TimeSymbols.Is(type, symbols.SpinWait),
                "WaitUntilAsync" => TimeSymbols.Is(type, symbols.ObservableTimeProvider),
                "AdvanceUntilAsync" => TimeSymbols.Is(type, symbols.ObservableFakeTimeProvider),
                _ => false,
            };
        }

        /// <summary>
        /// Gets the delegates a poll evaluates on every retry: its delegate arguments and, for TUnit's polls, the delegate
        /// given to the <c>Assert.That</c> the poll is called on.
        /// </summary>
        /// <param name="poll">The poll's invocation.</param>
        /// <returns>The delegate arguments.</returns>
        private IEnumerable<IOperation> PolledDelegates(IInvocationOperation poll)
        {
            var delegates = DelegateArguments(poll);
            if (TimeSymbols.SkipConversions(poll.Arguments[0].Value) is IInvocationOperation that
                && string.Equals(that.TargetMethod.Name, "That", StringComparison.Ordinal)
                && TimeSymbols.Is(that.TargetMethod.ContainingType, symbols.Assert))
            {
                delegates = delegates.Concat(DelegateArguments(that));
            }

            return delegates;
        }

        /// <summary>
        /// Finds the calls inside <paramref name="polled"/> that move a fake clock, directly or through a method declared
        /// in the file of <paramref name="root"/> whose body moves one.
        /// </summary>
        /// <param name="polled">The polled delegate.</param>
        /// <param name="model">The semantic model of the poll's file.</param>
        /// <param name="root">The root of the poll's syntax tree.</param>
        /// <param name="cancellationToken">The analysis's token.</param>
        /// <returns>Each call's location and the method it calls.</returns>
        private IEnumerable<(Location Location, IMethodSymbol Mover)> ClockMoves(
            IOperation polled,
            SemanticModel? model,
            SyntaxNode root,
            CancellationToken cancellationToken)
        {
            foreach (var operation in polled.DescendantsAndSelf())
            {
                var method = operation switch
                {
                    IInvocationOperation invocation => invocation.TargetMethod,
                    IMethodReferenceOperation reference => reference.Method,
                    _ => null,
                };

                if (method is not null
                    && (symbols.MovesFakeClock(method) || BodyMovesFakeClock(method, model, root, symbols, cancellationToken)))
                {
                    yield return (operation.Syntax.GetLocation(), method);
                }
            }
        }
    }
}
