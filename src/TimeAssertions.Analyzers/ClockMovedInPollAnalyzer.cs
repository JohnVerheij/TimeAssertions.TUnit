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
/// A lambda or method group counts where it is called or given to a call, also through <c>?:</c>, <c>??</c> and a local
/// delegate the poll calls, and a local function where it is called. A delegate that is only stored does not count; one
/// given to a call counts even when the callee only stores it; a lambda converted to an expression tree does not count.
/// A call to a method declared in the same file that moves a fake clock when it runs, directly or through other methods
/// of the file, is reported at that call, and a lambda or method group that a local declared outside the poll holds is
/// reported at the local in the poll.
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
    /// runs: a call in its body, or in a delegate its body calls or gives to a call, moves one, directly or through other
    /// methods declared in the same file. Only the same file is read, through its own semantic model, and the methods are followed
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

    /// <summary>Gets the calls that run when <paramref name="code"/> runs, with the method each one runs, and the
    /// method groups that run with it: see <see cref="RunSites"/>.</summary>
    /// <param name="code">The code, such as a method's body or a polled delegate.</param>
    /// <returns>Each call, or method group, or the local in the poll it is reported at, and its method.</returns>
    private static List<(IOperation At, IMethodSymbol Method)> Calls(IOperation code) => new RunSites(code).Walk();

    /// <summary>
    /// Walks the code that runs when a piece of code runs, without recursion. A delegate runs where it is called or given
    /// to a call: every operation of the code is visited, but the body of a lambda only through a run site (an argument of
    /// an invocation, the delegate a delegate invocation calls, or the code itself), and a local function only where it is
    /// called. Entering a run site resolves the delegates its value can hold: through delegate creations, conversions to a
    /// delegate type, both branches of <c>?:</c>, both operands of <c>??</c>, the value before a <c>?.</c>, and the values
    /// assigned to a local delegate anywhere in the code's tree, each local once.
    /// </summary>
    private sealed class RunSites
    {
        /// <summary>The code the walk starts from.</summary>
        private readonly IOperation _code;

        /// <summary>The root of the code's tree, which holds the assignments of its locals.</summary>
        private readonly IOperation _root;

        /// <summary>The operations still to visit, or to enter as a run site, each with the operation in the code that a
        /// call found under it is reported at, or <see langword="null"/> to report the call where it is.</summary>
        private readonly Stack<(IOperation Operation, IOperation? Anchor, bool Enter)> _pending = new();

        /// <summary>The local delegates already followed, so each is followed once, also through a cycle.</summary>
        private readonly HashSet<ILocalSymbol> _locals = new(SymbolEqualityComparer.Default);

        /// <summary>The calls and method groups found.</summary>
        private readonly List<(IOperation At, IMethodSymbol Method)> _calls = [];

        /// <summary>Prepares the walk of <paramref name="code"/>.</summary>
        /// <param name="code">The code, such as a method's body or a polled delegate.</param>
        public RunSites(IOperation code)
        {
            _code = code;
            _root = AncestorsAndSelf(code).Last();
        }

        /// <summary>Walks the code: visits its operations, and enters it as a run site, the polled delegate it is.</summary>
        /// <returns>Each call or method group that runs, or the local it is reported at, and its method.</returns>
        public List<(IOperation At, IMethodSymbol Method)> Walk()
        {
            _pending.Push((_code, null, false));
            _pending.Push((_code, null, true));
            while (_pending.Count > 0)
            {
                var (operation, anchor, enter) = _pending.Pop();
                if (enter)
                {
                    Enter(operation, anchor);
                }
                else
                {
                    Visit(operation, anchor);
                }
            }

            return _calls;
        }

        /// <summary>Gets an operation and the operations that contain it, up to the root of its tree.</summary>
        /// <param name="operation">The operation.</param>
        /// <returns>The operation, its parent, and so on.</returns>
        private static IEnumerable<IOperation> AncestorsAndSelf(IOperation operation)
        {
            for (IOperation? current = operation; current is not null; current = current.Parent)
            {
                yield return current;
            }
        }

        /// <summary>Gets the parts of a value that hold its delegates: the target of a delegate creation, the operand of a
        /// conversion to a delegate type (not to an expression tree), both branches of <c>?:</c>, both operands of
        /// <c>??</c>, and the value before the <c>?.</c> of a conditional access.</summary>
        /// <param name="value">The value.</param>
        /// <returns>Its parts, or none for a value of another kind.</returns>
        private static IOperation?[] Parts(IOperation value) => value switch
        {
            IDelegateCreationOperation creation => [creation.Target],
            IConversionOperation conversion when conversion.Type!.TypeKind is TypeKind.Delegate => [conversion.Operand],
            IConditionalOperation conditional => [conditional.WhenTrue, conditional.WhenFalse],
            ICoalesceOperation coalesce => [coalesce.Value, coalesce.WhenNull],
            IConditionalAccessInstanceOperation instance => [Accessed(instance)],
            _ => [],
        };

        /// <summary>Gets the value that the <c>?.</c> of <paramref name="instance"/> accesses: the operation of the nearest
        /// conditional access whose part after the <c>?.</c> holds it. In <c>a?.B()?.C()</c> the instance of <c>B</c> sits
        /// before the second <c>?.</c>, and stands for <c>a</c>.</summary>
        /// <param name="instance">The instance of a member accessed with <c>?.</c>.</param>
        /// <returns>The accessed value.</returns>
        private static IOperation Accessed(IConditionalAccessInstanceOperation instance)
            => AncestorsAndSelf(instance)
                .Zip(AncestorsAndSelf(instance).Skip(1), static (child, parent) => (Child: child, Parent: parent))
                .Select(static pair => pair.Parent is IConditionalAccessOperation access && ReferenceEquals(access.WhenNotNull, pair.Child) ? access : null)
                .OfType<IConditionalAccessOperation>()
                .First()
                .Operation;

        /// <summary>Visits an operation that runs: an invocation is a call, and its run sites are entered; its children
        /// are visited, except the bodies of lambdas and local functions.</summary>
        /// <param name="operation">The operation.</param>
        /// <param name="anchor">Where a call found under it is reported, or <see langword="null"/> for where it is.</param>
        private void Visit(IOperation operation, IOperation? anchor)
        {
            if (operation is IInvocationOperation call)
            {
                _calls.Add((anchor ?? call, call.TargetMethod));
                IEnumerable<IOperation?> sites = call.Arguments.Select(static argument => argument.Value);
                if (call.TargetMethod.MethodKind is MethodKind.DelegateInvoke)
                {
                    sites = sites.Append(call.Instance);
                }

                Push(sites, anchor, enter: true);
            }

            Push(operation.ChildOperations.Where(static child => child is not (IAnonymousFunctionOperation or ILocalFunctionOperation)), anchor, enter: false);
        }

        /// <summary>Enters a run site: the body of a lambda it holds is visited, a method group it holds is a call, and
        /// a local delegate it reads is followed to every value assigned to it.</summary>
        /// <param name="value">The value of the run site.</param>
        /// <param name="anchor">Where a call found under it is reported, or <see langword="null"/> for where it is.</param>
        private void Enter(IOperation value, IOperation? anchor)
        {
            switch (value)
            {
                case IAnonymousFunctionOperation function:
                    _pending.Push((function.Body, anchor, false));
                    break;
                case IMethodReferenceOperation reference:
                    _calls.Add((anchor ?? reference, reference.Method));
                    break;
                case ILocalReferenceOperation local when local.Local.Type.TypeKind is TypeKind.Delegate && _locals.Add(local.Local):
                    EnterAssignedValues(local, anchor);
                    break;
                default:
                    Push(Parts(value), anchor, enter: true);
                    break;
            }
        }

        /// <summary>Enters every value assigned to a local delegate in the code's tree: its initializer, and the values of
        /// <c>=</c>, <c>+=</c> and <c>??=</c>. A value outside the code, such as a lambda declared before the poll, is
        /// reported at the local in the code, unless an earlier anchor holds.</summary>
        /// <param name="local">The read of the local.</param>
        /// <param name="anchor">Where a call found under it is reported, or <see langword="null"/> for where it is.</param>
        private void EnterAssignedValues(ILocalReferenceOperation local, IOperation? anchor)
        {
            var span = _code.Syntax.Span;
            foreach (var value in AssignedValues(local.Local))
            {
                _pending.Push((value, anchor ?? (span.Contains(value.Syntax.Span) ? null : local), true));
            }
        }

        /// <summary>Gets the values assigned to <paramref name="local"/> in the code's tree.</summary>
        /// <param name="local">The local.</param>
        /// <returns>The initializer, and the value of each assignment to it.</returns>
        private IEnumerable<IOperation> AssignedValues(ILocalSymbol local)
            => _root.Descendants()
                .Select(operation => operation switch
                {
                    IVariableDeclaratorOperation declarator when TimeSymbols.Is(declarator.Symbol, local) => declarator.Initializer?.Value,
                    IAssignmentOperation assignment when assignment.Target is ILocalReferenceOperation target && TimeSymbols.Is(target.Local, local) => assignment.Value,
                    _ => null,
                })
                .OfType<IOperation>();

        /// <summary>Pushes the operations that are not <see langword="null"/>.</summary>
        /// <param name="operations">The operations.</param>
        /// <param name="anchor">Where a call found under them is reported.</param>
        /// <param name="enter">Whether they are entered as run sites, rather than visited.</param>
        private void Push(IEnumerable<IOperation?> operations, IOperation? anchor, bool enter)
        {
            foreach (var operation in operations.OfType<IOperation>())
            {
                _pending.Push((operation, anchor, enter));
            }
        }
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
        /// the delegates those call or give to a call. Moves reached through one local delegate are reported once, at
        /// the local.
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
                .GroupBy(static call => call.At)
                .Select(static group => (group.Key.Syntax.GetLocation(), group.First().Method));
    }
}
