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
/// Only code that runs when the delegate runs counts: its calls, and the lambdas and method groups it gives to a call;
/// a local function counts where it is called, and one only declared, or a lambda or method group only stored, does
/// not. A call to a method declared in the same file that moves a fake clock when it runs, directly or through other
/// methods of the file, is reported at that call.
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
    /// Whether <paramref name="method"/> is declared in the file of <paramref name="root"/> and moves a fake clock when it
    /// runs: a call in its body, or in a lambda its body gives to a call, moves one, directly or through other methods
    /// declared in the same file. Only the same file is read, through its own semantic model, and the methods are followed
    /// with an explicit stack, each once.
    /// </summary>
    /// <param name="method">The called method.</param>
    /// <param name="model">The semantic model of the file, or <see langword="null"/> when there is none.</param>
    /// <param name="root">The root of the poll's syntax tree.</param>
    /// <param name="symbols">The symbols of the compilation.</param>
    /// <param name="cancellationToken">The analysis's token.</param>
    /// <returns>Whether it moves a fake clock.</returns>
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

        var seen = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default) { method.OriginalDefinition };
        var pending = new Stack<IMethodSymbol>();
        pending.Push(method.OriginalDefinition);
        while (pending.Count > 0)
        {
            foreach (var (_, called) in Bodies(pending.Pop(), model, root, cancellationToken).SelectMany(Calls))
            {
                if (symbols.MovesFakeClock(called))
                {
                    return true;
                }

                if (seen.Add(called.OriginalDefinition))
                {
                    pending.Push(called.OriginalDefinition);
                }
            }
        }

        return false;
    }

    /// <summary>Gets the operations of the declarations of <paramref name="method"/> in the file of
    /// <paramref name="root"/>: none for a method declared elsewhere or in metadata.</summary>
    /// <param name="method">The method.</param>
    /// <param name="model">The semantic model of the file.</param>
    /// <param name="root">The root of the file's syntax tree.</param>
    /// <param name="cancellationToken">The analysis's token.</param>
    /// <returns>The operations of its declarations.</returns>
    private static IEnumerable<IOperation> Bodies(IMethodSymbol method, SemanticModel model, SyntaxNode root, CancellationToken cancellationToken)
        => method.DeclaringSyntaxReferences
            .Where(reference => reference.SyntaxTree == root.SyntaxTree)

            // The innermost node of the span: a local function of top-level statements shares its span with the global
            // statement around it, which has no operation of its own.
            .Select(reference => model.GetOperation(root.FindNode(reference.Span, getInnermostNodeForTie: true), cancellationToken))
            .OfType<IOperation>();

    /// <summary>Gets the calls that run when <paramref name="code"/> runs, with the method each one runs: its invocations,
    /// and the method groups it gives to a call.</summary>
    /// <param name="code">The code, such as a method's body or a polled delegate.</param>
    /// <returns>Each call, or method group, and its method.</returns>
    private static IEnumerable<(IOperation At, IMethodSymbol Method)> Calls(IOperation code)
    {
        foreach (var operation in Runs(code))
        {
            switch (operation)
            {
                case IInvocationOperation call:
                    yield return (call, call.TargetMethod);
                    break;
                case IMethodReferenceOperation reference when IsGivenToACall(reference):
                    yield return (reference, reference.Method);
                    break;
            }
        }
    }

    /// <summary>Gets the operations that run when <paramref name="code"/> runs, without recursion: not the body of a local
    /// function, which runs where it is called, nor of a lambda, except one given to a call, which the callee runs.</summary>
    /// <param name="code">The code.</param>
    /// <returns>The operations.</returns>
    private static IEnumerable<IOperation> Runs(IOperation code)
    {
        var pending = new Stack<IOperation>();
        pending.Push(code);
        while (pending.Count > 0)
        {
            var operation = pending.Pop();
            yield return operation;
            foreach (var child in operation.ChildOperations.Where(static child => child switch
            {
                ILocalFunctionOperation => false,
                IAnonymousFunctionOperation function => IsGivenToACall(function),
                _ => true,
            }))
            {
                pending.Push(child);
            }
        }
    }

    /// <summary>Whether a lambda or a method group is given to a call, as an argument: the callee runs it.</summary>
    /// <param name="function">The lambda or method group.</param>
    /// <returns>Whether it is an argument of an invocation.</returns>
    private static bool IsGivenToACall(IOperation function)
    {
        var parent = function.Parent;
        while (parent is IDelegateCreationOperation or IConversionOperation)
        {
            parent = parent.Parent;
        }

        return parent is IArgumentOperation { Parent: IInvocationOperation };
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
        /// Finds the calls that run inside <paramref name="polled"/> and move a fake clock, directly or through a method
        /// declared in the file of <paramref name="root"/>: the delegate's own method group, the calls of its lambda, and
        /// the lambdas and method groups those give to a call.
        /// </summary>
        /// <param name="polled">The polled delegate, an argument of the poll.</param>
        /// <param name="model">The semantic model of the poll's file.</param>
        /// <param name="root">The root of the poll's syntax tree.</param>
        /// <param name="cancellationToken">The analysis's token.</param>
        /// <returns>Each call's location and the method it calls.</returns>
        private IEnumerable<(Location Location, IMethodSymbol Mover)> ClockMoves(
            IOperation polled,
            SemanticModel? model,
            SyntaxNode root,
            CancellationToken cancellationToken)
            => Calls(polled)
                .Where(call => symbols.MovesFakeClock(call.Method) || BodyMovesFakeClock(call.Method, model, root, symbols, cancellationToken))
                .Select(static call => (call.At.Syntax.GetLocation(), call.Method));
    }
}
