using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace TimeAssertions.Analyzers;

/// <summary>
/// Reports <c>TIMEA004</c> (warning) for a fake clock moved inside a delegate that a poll evaluates again on every
/// retry: the source of TUnit's <c>Eventually</c> or <c>WaitsFor</c> (the delegate given to <c>Assert.That</c>) and its
/// assertion builder, the condition of <c>SpinWait.SpinUntil</c>, of <c>WaitUntilAsync</c>, and of <c>AdvanceUntilAsync</c>.
/// A lambda or method group counts where it is called or given to a call or a constructor (not as an
/// <see langword="out"/> argument), also through <c>?:</c>, <c>??</c>, a delegate <c>+</c> and a local delegate the poll
/// calls, and a local function where it is called. A local delegate holds, where it is read, the value of its last
/// <c>=</c> before the read and of each <c>+=</c> and <c>??=</c> after it, less what a <c>-=</c> of a local or a method
/// group removes; the order is the order of the text, and an assignment in a lambda or local function that does not also
/// hold the read is left out. A delegate that is only stored does not count; one given to a call
/// counts even when the callee only stores it; a lambda converted to an expression tree does not count. A call to a
/// method declared in the same file that moves a fake clock when it runs, directly or through other methods of the file,
/// is reported at that call, and a lambda or method group that a local declared outside the poll holds is reported at
/// the local in the poll. A poll inside a poll is reported once, by the inner poll, also one inside a same-file method:
/// that method is reported only for a move outside its own poll. Each method is walked once per poll.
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
    /// methods declared in the same file. A move inside a poll of such a body is left to that poll. Only the same file is
    /// read, through its own semantic model, and the methods are followed with an explicit stack, each once (see
    /// <see cref="HelperSearch"/>). The verdicts go into <paramref name="moves"/>, so a later call of one of the methods
    /// walked is answered from there.
    /// </summary>
    /// <param name="method">The called method.</param>
    /// <param name="model">The semantic model of the file, or <see langword="null"/> when there is none.</param>
    /// <param name="root">The root of the poll's syntax tree.</param>
    /// <param name="symbols">The symbols of the compilation.</param>
    /// <param name="polledBy">Gets the delegates that an invocation polls when it is a poll itself, or
    /// <see langword="null"/> to enter the delegates of every call.</param>
    /// <param name="moves">The verdicts of the methods walked so far for the poll, by original definition.</param>
    /// <param name="cancellationToken">The analysis's token.</param>
    /// <returns>Whether it moves a fake clock.</returns>
    internal static bool BodyMovesFakeClock(
        IMethodSymbol method,
        SemanticModel? model,
        SyntaxNode root,
        TimeSymbols symbols,
        Func<IInvocationOperation, IEnumerable<IOperation>>? polledBy,
        Dictionary<IMethodSymbol, bool> moves,
        CancellationToken cancellationToken)
    {
        if (model is null)
        {
            return false;
        }

        var start = method.OriginalDefinition;
        return moves.TryGetValue(start, out var known)
            ? known
            : new HelperSearch(model, root, symbols, polledBy, moves, cancellationToken).Moves(start);
    }

    /// <summary>Gets the calls that run when <paramref name="code"/> runs, with the method each one runs, and the
    /// method groups that run with it: see <see cref="RunSites"/>.</summary>
    /// <param name="code">The code, such as a method's body or a polled delegate.</param>
    /// <param name="polledBy">Gets the delegates that an invocation polls when it is a poll itself, or
    /// <see langword="null"/> to enter the delegates of every call, as in a method's body.</param>
    /// <param name="cancellationToken">The analysis's token.</param>
    /// <returns>Each call, or method group, or the local in the poll it is reported at, and its method.</returns>
    private static List<(IOperation At, IMethodSymbol Method)> Calls(
        IOperation code,
        Func<IInvocationOperation, IEnumerable<IOperation>>? polledBy,
        CancellationToken cancellationToken)
        => new RunSites(code, polledBy, cancellationToken).Walk();

    /// <summary>
    /// Searches the same-file methods a method calls, with an explicit stack, for one that moves a fake clock, and keeps the
    /// verdicts: every method on the way from the start to a move moves, and when no move is found, none of the methods
    /// walked moves. A method known either way is not walked again.
    /// </summary>
    /// <param name="model">The semantic model of the file.</param>
    /// <param name="root">The root of the poll's syntax tree.</param>
    /// <param name="symbols">The symbols of the compilation.</param>
    /// <param name="polledBy">Gets the delegates that an invocation polls when it is a poll itself, or
    /// <see langword="null"/>.</param>
    /// <param name="moves">The verdicts of the methods walked so far for the poll, by original definition.</param>
    /// <param name="cancellationToken">The analysis's token.</param>
    private sealed class HelperSearch(
        SemanticModel model,
        SyntaxNode root,
        TimeSymbols symbols,
        Func<IInvocationOperation, IEnumerable<IOperation>>? polledBy,
        Dictionary<IMethodSymbol, bool> moves,
        CancellationToken cancellationToken)
    {
        /// <summary>The method each walked method was reached from, <see langword="null"/> for the start.</summary>
        private readonly Dictionary<IMethodSymbol, IMethodSymbol?> _callers = new(SymbolEqualityComparer.Default);

        /// <summary>The methods still to walk.</summary>
        private readonly Stack<IMethodSymbol> _pending = new();

        /// <summary>Whether <paramref name="start"/>, a method not known yet, moves a fake clock.</summary>
        /// <param name="start">The original definition of the method.</param>
        /// <returns>Whether it moves a fake clock.</returns>
        public bool Moves(IMethodSymbol start)
        {
            _callers.Add(start, value: null);
            _pending.Push(start);
            while (_pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var current = _pending.Pop();
                if (CallsAMove(current))
                {
                    for (IMethodSymbol? moving = current; moving is not null; moving = _callers[moving])
                    {
                        moves[moving] = true;
                    }

                    return true;
                }
            }

            foreach (var walked in _callers.Keys)
            {
                moves[walked] = false;
            }

            return false;
        }

        /// <summary>Reads the body of <paramref name="current"/>: whether a call there moves a fake clock, or calls a
        /// method known to move one. The methods it calls that are neither known nor walked yet are pushed.</summary>
        /// <param name="current">The method.</param>
        /// <returns>Whether its body calls a move.</returns>
        private bool CallsAMove(IMethodSymbol current)
        {
            foreach (var (_, called) in Bodies(current).SelectMany(body => Calls(body, polledBy, cancellationToken)))
            {
                var next = called.OriginalDefinition;
                if (symbols.MovesFakeClock(called) || (moves.TryGetValue(next, out var nextMoves) && nextMoves))
                {
                    return true;
                }

                if (!moves.ContainsKey(next) && !_callers.ContainsKey(next))
                {
                    _callers.Add(next, current);
                    _pending.Push(next);
                }
            }

            return false;
        }

        /// <summary>Gets the operations of the declarations of <paramref name="method"/> in the file of the poll: none for
        /// a method declared elsewhere or in metadata. A call of a partial method binds to its declaration, so the
        /// implementation's body is read.</summary>
        /// <param name="method">The method.</param>
        /// <returns>The operations of its declarations.</returns>
        private IEnumerable<IOperation> Bodies(IMethodSymbol method)
            => (method.PartialImplementationPart ?? method).DeclaringSyntaxReferences
                .Where(reference => reference.SyntaxTree == root.SyntaxTree)

                // The innermost node of the span: a local function of top-level statements shares its span with the
                // global statement around it, which has no operation of its own.
                .Select(reference => model.GetOperation(root.FindNode(reference.Span, getInnermostNodeForTie: true), cancellationToken))
                .OfType<IOperation>();
    }

    /// <summary>How an assignment changes the delegates a local holds.</summary>
    private enum Change
    {
        /// <summary><c>=</c>, or the declaration's initializer: the local holds only the value.</summary>
        Set,

        /// <summary><c>+=</c> or <c>??=</c>: the local may hold the value too.</summary>
        Add,

        /// <summary><c>-=</c>: removes the last <c>+=</c> of the same local or method group.</summary>
        Remove,
    }

    /// <summary>An assignment to a local delegate.</summary>
    /// <param name="local">The local.</param>
    /// <param name="end">The end of the assignment in the source: a read after it sees the change.</param>
    /// <param name="change">How it changes what the local holds.</param>
    /// <param name="value">The assigned value.</param>
    /// <param name="named">The local or method group that a <c>+=</c> adds or a <c>-=</c> removes, or
    /// <see langword="null"/> for a lambda, which cannot be removed by value, and for the other assignments.</param>
    /// <param name="function">The innermost lambda or local function the assignment is made in, or
    /// <see langword="null"/> for one in the member's own body.</param>
    private sealed class LocalAssignment(ILocalSymbol local, int end, Change change, IOperation value, ISymbol? named, IOperation? function)
    {
        /// <summary>Gets the local.</summary>
        public ILocalSymbol Local { get; } = local;

        /// <summary>Gets the innermost lambda or local function the assignment is made in, or <see langword="null"/>.</summary>
        public IOperation? Function { get; } = function;

        /// <summary>Gets the end of the assignment in the source.</summary>
        public int End { get; } = end;

        /// <summary>Gets how it changes what the local holds.</summary>
        public Change Change { get; } = change;

        /// <summary>Gets the assigned value.</summary>
        public IOperation Value { get; } = value;

        /// <summary>Gets the local or method group a <c>+=</c> adds or a <c>-=</c> removes.</summary>
        public ISymbol? Named { get; } = named;
    }

    /// <summary>
    /// Walks the code that runs when a piece of code runs, without recursion, in source order. A delegate runs where it is
    /// called or given to a call: every operation of the code is visited, but the body of a lambda only through a run site
    /// (an argument of an invocation or an object creation, except an <see langword="out"/> argument, the delegate a
    /// delegate invocation calls, or the code itself), and a local function only where it is called. The delegates that
    /// a poll met inside the code polls itself are left to that poll. Entering a run site resolves the delegates its value
    /// can hold: through delegate creations, conversions to a delegate type, both branches of <c>?:</c>, both operands of
    /// <c>??</c> and of a delegate <c>+</c>, the value before a <c>?.</c>, and the values a local delegate holds where it
    /// is read, each value once.
    /// </summary>
    private sealed class RunSites
    {
        /// <summary>The code the walk starts from.</summary>
        private readonly IOperation _code;

        /// <summary>The root of the code's tree, which holds the assignments of its locals.</summary>
        private readonly IOperation _root;

        /// <summary>Gets the delegates that an invocation polls when it is a poll itself, or <see langword="null"/>.</summary>
        private readonly Func<IInvocationOperation, IEnumerable<IOperation>>? _polledBy;

        /// <summary>The analysis's token.</summary>
        private readonly CancellationToken _cancellationToken;

        /// <summary>The operations still to visit, or to enter as a run site, each with the operation in the code that a
        /// call found under it is reported at, or <see langword="null"/> to report the call where it is.</summary>
        private readonly Stack<(IOperation Operation, IOperation? Anchor, bool Enter)> _pending = new();

        /// <summary>The delegates that a poll met inside the code polls, which that poll reports.</summary>
        private readonly HashSet<IOperation> _innerPolled = [];

        /// <summary>The values of local delegates already entered, so each is entered once.</summary>
        private readonly HashSet<IOperation> _followed = [];

        /// <summary>The assignments to the local delegates of each operation tree, by local and in the order they end,
        /// built once per tree on its first read of a local delegate and shared by every walk of the tree, the polls and
        /// the method bodies of one member. Weak keys let the trees go; the table is safe for the concurrent operation
        /// actions, and an index is only read once built.</summary>
        private static readonly ConditionalWeakTable<IOperation, Dictionary<ILocalSymbol, List<LocalAssignment>>> AssignmentIndexes = new();

        /// <summary>The calls and method groups found.</summary>
        private readonly List<(IOperation At, IMethodSymbol Method)> _calls = [];

        /// <summary>Prepares the walk of <paramref name="code"/>.</summary>
        /// <param name="code">The code, such as a method's body or a polled delegate.</param>
        /// <param name="polledBy">Gets the delegates that an invocation polls when it is a poll itself, or
        /// <see langword="null"/> to enter the delegates of every call.</param>
        /// <param name="cancellationToken">The analysis's token.</param>
        public RunSites(IOperation code, Func<IInvocationOperation, IEnumerable<IOperation>>? polledBy, CancellationToken cancellationToken)
        {
            _code = code;
            _root = AncestorsAndSelf(code).Last();
            _polledBy = polledBy;
            _cancellationToken = cancellationToken;
        }

        /// <summary>Walks the code: visits its operations, and enters it as a run site, the polled delegate it is.</summary>
        /// <returns>Each call or method group that runs, or the local it is reported at, and its method.</returns>
        public List<(IOperation At, IMethodSymbol Method)> Walk()
        {
            _pending.Push((_code, null, false));
            _pending.Push((_code, null, true));
            while (_pending.Count > 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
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
        /// <c>??</c> and of a delegate combination (<c>a + b</c> runs both), and the value before the <c>?.</c> of a
        /// conditional access.</summary>
        /// <param name="value">The value.</param>
        /// <returns>Its parts, or none for a value of another kind.</returns>
        private static IOperation?[] Parts(IOperation value) => value switch
        {
            IDelegateCreationOperation creation => [creation.Target],
            IConditionalOperation conditional => [conditional.WhenTrue, conditional.WhenFalse],
            ICoalesceOperation coalesce => [coalesce.Value, coalesce.WhenNull],
            IConditionalAccessInstanceOperation instance => [Accessed(instance)],
            _ => DelegateParts(value),
        };

        /// <summary>Gets the parts of a value of a delegate type: the operand of a conversion to it, and both operands of
        /// a delegate combination.</summary>
        /// <param name="value">The value.</param>
        /// <returns>Its parts, or none for another value, such as a conversion to an expression tree.</returns>
        private static IOperation?[] DelegateParts(IOperation value) => value switch
        {
            IConversionOperation conversion when IsDelegate(conversion) => [conversion.Operand],
            IBinaryOperation binary when IsCombination(binary) => [binary.LeftOperand, binary.RightOperand],
            _ => [],
        };

        /// <summary>Whether the value of an operation is a delegate; an expression tree is not.</summary>
        /// <param name="operation">The operation, which has a type.</param>
        /// <returns>Whether its type is a delegate type.</returns>
        private static bool IsDelegate(IOperation operation) => operation.Type!.TypeKind is TypeKind.Delegate;

        /// <summary>Whether a binary operation combines two delegates, <c>a + b</c>, which runs both.</summary>
        /// <param name="binary">The binary operation.</param>
        /// <returns>Whether it is a delegate <c>+</c>.</returns>
        private static bool IsCombination(IBinaryOperation binary)
            => binary.OperatorKind is BinaryOperatorKind.Add && IsDelegate(binary);

        /// <summary>Gets the local or method group a value names, through a delegate creation: what a <c>-=</c> can
        /// remove.</summary>
        /// <param name="value">The value of a <c>+=</c> or <c>-=</c>.</param>
        /// <returns>The local or method, or <see langword="null"/> for a lambda or another value.</returns>
        private static ISymbol? Named(IOperation value)
            => (value is IDelegateCreationOperation creation ? creation.Target : value) switch
            {
                ILocalReferenceOperation local => local.Local,
                IMethodReferenceOperation method => method.Method,
                _ => null,
            };

        /// <summary>Gets the assignment that <paramref name="operation"/> makes to a local delegate: an initializer or
        /// <c>=</c> sets it, <c>+=</c> and <c>??=</c> add to it, and <c>-=</c> removes from it. A deconstruction, whose
        /// target is a tuple, is not followed.</summary>
        /// <param name="operation">An operation of the code's tree.</param>
        /// <returns>The assignment, or <see langword="null"/> when the operation does not assign a local delegate.</returns>
        private static LocalAssignment? AssignmentOf(IOperation operation) => operation switch
        {
            IVariableDeclaratorOperation { Initializer: { } initializer } declarator when HoldsDelegates(declarator.Symbol)
                => new(declarator.Symbol, declarator.Syntax.Span.End, Change.Set, initializer.Value, named: null, TimeSymbols.EnclosingFunction(declarator)),
            IAssignmentOperation { Target: ILocalReferenceOperation target } assignment when HoldsDelegates(target.Local)
                => new(target.Local, assignment.Syntax.Span.End, ChangeOf(assignment), assignment.Value, NamedBy(assignment), TimeSymbols.EnclosingFunction(assignment)),
            _ => null,
        };

        /// <summary>Whether a local is of a delegate type.</summary>
        /// <param name="local">The local.</param>
        /// <returns>Whether it holds delegates.</returns>
        private static bool HoldsDelegates(ILocalSymbol local) => local.Type.TypeKind is TypeKind.Delegate;

        /// <summary>Whether an assignment counts at a read: it ends before the read, and is in the member's own body or in
        /// a lambda or local function that also holds the read (<see cref="TimeSymbols.IsSeenFrom"/>).</summary>
        /// <param name="assignment">The assignment.</param>
        /// <param name="read">The read of the local.</param>
        /// <returns>Whether the assignment counts.</returns>
        private static bool Reaches(LocalAssignment assignment, IOperation read)
            => assignment.End <= read.Syntax.SpanStart && TimeSymbols.IsSeenFrom(assignment.Function, read);

        /// <summary>Indexes the assignments to the local delegates of an operation tree, by local and in the order they
        /// end, in one pass over the tree.</summary>
        /// <param name="root">The root of the tree.</param>
        /// <returns>The assignments of each local delegate.</returns>
        private static Dictionary<ILocalSymbol, List<LocalAssignment>> IndexAssignments(IOperation root)
            => root.Descendants()
                .Select(AssignmentOf)
                .OfType<LocalAssignment>()
                .GroupBy<LocalAssignment, ILocalSymbol>(static assignment => assignment.Local, SymbolEqualityComparer.Default)
                .ToDictionary<IGrouping<ILocalSymbol, LocalAssignment>, ILocalSymbol, List<LocalAssignment>>(
                    static group => group.Key,
                    static group => [.. group.OrderBy(static assignment => assignment.End)],
                    SymbolEqualityComparer.Default);

        /// <summary>Gets how an assignment of a local delegate changes what it holds.</summary>
        /// <param name="assignment">A simple, compound or <c>??=</c> assignment.</param>
        /// <returns><c>=</c> sets, <c>-=</c> removes, <c>+=</c> and <c>??=</c> add.</returns>
        private static Change ChangeOf(IAssignmentOperation assignment) => assignment switch
        {
            ICompoundAssignmentOperation compound => compound.OperatorKind is BinaryOperatorKind.Subtract ? Change.Remove : Change.Add,
            ICoalesceAssignmentOperation => Change.Add,
            _ => Change.Set,
        };

        /// <summary>Gets the local or method group that a <c>+=</c> adds or a <c>-=</c> removes.</summary>
        /// <param name="assignment">A simple, compound or <c>??=</c> assignment.</param>
        /// <returns>The local or method, or <see langword="null"/> for a lambda and for <c>=</c> and <c>??=</c>.</returns>
        private static ISymbol? NamedBy(IAssignmentOperation assignment)
            => assignment is ICompoundAssignmentOperation ? Named(assignment.Value) : null;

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

        /// <summary>Visits an operation that runs: an invocation is a call, and the run sites of an invocation or an
        /// object creation are entered, except the delegates that a poll among them polls itself; its children are visited,
        /// except the bodies of lambdas and local functions.</summary>
        /// <param name="operation">The operation.</param>
        /// <param name="anchor">Where a call found under it is reported, or <see langword="null"/> for where it is.</param>
        private void Visit(IOperation operation, IOperation? anchor)
        {
            switch (operation)
            {
                case IInvocationOperation call:
                    _calls.Add((anchor ?? call, call.TargetMethod));
                    _innerPolled.UnionWith(_polledBy?.Invoke(call) ?? []);
                    var sites = RunSitesOf(call.Arguments);
                    if (call.TargetMethod.MethodKind is MethodKind.DelegateInvoke)
                    {
                        sites = sites.Append(call.Instance);
                    }

                    Push(sites, anchor, enter: true);
                    break;
                case IObjectCreationOperation creation:
                    Push(RunSitesOf(creation.Arguments), anchor, enter: true);
                    break;
            }

            Push(operation.ChildOperations.Where(static child => child is not (IAnonymousFunctionOperation or ILocalFunctionOperation)), anchor, enter: false);
        }

        /// <summary>Gets the values of the arguments that are run sites: not an <see langword="out"/> argument, whose old
        /// value the callee never reads, nor a delegate that a poll met inside the code polls itself.</summary>
        /// <param name="arguments">The arguments of an invocation or an object creation.</param>
        /// <returns>Their values.</returns>
        private IEnumerable<IOperation?> RunSitesOf(ImmutableArray<IArgumentOperation> arguments)
            => arguments
                .Where(static argument => argument.Parameter?.RefKind is not RefKind.Out)
                .Select(static argument => argument.Value)
                .Where(value => !_innerPolled.Contains(value));

        /// <summary>Enters a run site: the body of a lambda it holds is visited, a method group it holds is a call, and
        /// a local delegate it reads is followed to the values it holds there.</summary>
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
                case ILocalReferenceOperation local when local.Local.Type.TypeKind is TypeKind.Delegate:
                    EnterHeldValues(local, anchor);
                    break;
                default:
                    Push(Parts(value), anchor, enter: true);
                    break;
            }
        }

        /// <summary>Enters the values a local delegate holds where it is read, each value once. A value outside the code,
        /// such as a lambda declared before the poll, is reported at the local in the code, unless an earlier anchor
        /// holds.</summary>
        /// <param name="local">The read of the local.</param>
        /// <param name="anchor">Where a call found under it is reported, or <see langword="null"/> for where it is.</param>
        private void EnterHeldValues(ILocalReferenceOperation local, IOperation? anchor)
        {
            var span = _code.Syntax.Span;
            foreach (var value in HeldValues(local).Where(_followed.Add))
            {
                _pending.Push((value, anchor ?? (span.Contains(value.Syntax.Span) ? null : local), true));
            }
        }

        /// <summary>
        /// Gets the values a local delegate holds where it is read, in source order: the value of the last <c>=</c> (or the
        /// initializer) that ends before the read, and of each <c>+=</c> and <c>??=</c> after it. A <c>-=</c> of a local or
        /// a method group removes the last <c>+=</c> of the same one; a lambda cannot be removed by value. In a branch or a
        /// loop, the assignment that comes last in the text counts, whichever runs. An assignment inside another lambda or
        /// local function than the ones that hold the read is left out (see <see cref="Reaches"/>).
        /// </summary>
        /// <param name="read">The read of the local.</param>
        /// <returns>The values it holds there.</returns>
        private List<IOperation> HeldValues(ILocalReferenceOperation read)
        {
            var before = AssignmentsOf(read.Local).Where(assignment => Reaches(assignment, read)).ToList();
            var held = new List<LocalAssignment>();
            foreach (var assignment in before.Skip(before.FindLastIndex(static assignment => assignment.Change is Change.Set)))
            {
                if (assignment.Change is not Change.Remove)
                {
                    held.Add(assignment);
                }
                else if (assignment.Named is { } removed)
                {
                    var index = held.FindLastIndex(added => TimeSymbols.Is(added.Named, removed));
                    if (index >= 0)
                    {
                        held.RemoveAt(index);
                    }
                }
            }

            return held.ConvertAll(static assignment => assignment.Value);
        }

        /// <summary>Gets the assignments of <paramref name="local"/> in the code's tree, in the order they end, from the
        /// tree's index, built on the first read of a local delegate in the tree.</summary>
        /// <param name="local">The local.</param>
        /// <returns>Its assignments, or none for a local that is never assigned, such as a <see langword="foreach"/>
        /// variable.</returns>
        private List<LocalAssignment> AssignmentsOf(ILocalSymbol local)
            => AssignmentIndexes.GetValue(_root, IndexAssignments).TryGetValue(local, out var assignments) ? assignments : [];

        /// <summary>Pushes the operations that are not <see langword="null"/>, so that they are taken in their order.</summary>
        /// <param name="operations">The operations.</param>
        /// <param name="anchor">Where a call found under them is reported.</param>
        /// <param name="enter">Whether they are entered as run sites, rather than visited.</param>
        private void Push(IEnumerable<IOperation?> operations, IOperation? anchor, bool enter)
        {
            foreach (var operation in operations.OfType<IOperation>().Reverse())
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
            var moves = new Dictionary<IMethodSymbol, bool>(SymbolEqualityComparer.Default);
            foreach (var polled in PolledDelegates(operation))
            {
                foreach (var (location, mover) in ClockMoves(polled, operation.SemanticModel, root, moves, argument.CancellationToken))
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
            var source = TimeSymbols.Argument(poll, poll.TargetMethod.Parameters[0]).Value;
            if (TimeSymbols.SkipConversions(source) is IInvocationOperation that
                && string.Equals(that.TargetMethod.Name, "That", StringComparison.Ordinal)
                && TimeSymbols.Is(that.TargetMethod.ContainingType, symbols.Assert))
            {
                delegates = delegates.Concat(DelegateArguments(that));
            }

            return delegates;
        }

        /// <summary>Gets the delegates that an invocation met inside a polled delegate polls itself: its own analysis
        /// reports them, so the enclosing poll does not report the same move again.</summary>
        /// <param name="call">The invocation.</param>
        /// <returns>The delegates it polls, or none for a call that is not a poll.</returns>
        private IEnumerable<IOperation> InnerPolled(IInvocationOperation call)
            => IsPoll(call.TargetMethod) ? PolledDelegates(call) : [];

        /// <summary>
        /// Finds the calls that run inside <paramref name="polled"/> and move a fake clock, directly or through a method
        /// declared in the file of <paramref name="root"/>: the delegate's own method group, the calls of its lambda, and
        /// the delegates those call or give to a call. Moves reached through one local delegate are reported once, at
        /// the local.
        /// </summary>
        /// <param name="polled">The polled delegate, an argument of the poll.</param>
        /// <param name="model">The semantic model of the poll's file.</param>
        /// <param name="root">The root of the poll's syntax tree.</param>
        /// <param name="moves">The verdicts of the same-file methods walked for the poll, so each is walked once.</param>
        /// <param name="cancellationToken">The analysis's token.</param>
        /// <returns>Each call's location and the method it calls.</returns>
        private IEnumerable<(Location Location, IMethodSymbol Mover)> ClockMoves(
            IOperation polled,
            SemanticModel? model,
            SyntaxNode root,
            Dictionary<IMethodSymbol, bool> moves,
            CancellationToken cancellationToken)
            => Calls(polled, InnerPolled, cancellationToken)
                .Where(call => symbols.MovesFakeClock(call.Method)
                    || BodyMovesFakeClock(call.Method, model, root, symbols, InnerPolled, moves, cancellationToken))
                .GroupBy(static call => call.At)
                .Select(static group => (group.Key.Syntax.GetLocation(), group.First().Method));
    }
}
