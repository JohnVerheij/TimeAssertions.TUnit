using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace TimeAssertions.Analyzers;

/// <summary>
/// Reports <c>TIMEA005</c> (info) when the value given to TUnit's <c>Assert.That</c> is a duration measured with a
/// <c>Stopwatch</c> (<c>Elapsed</c>, <c>ElapsedMilliseconds</c>, <c>ElapsedTicks</c>, <c>Stopwatch.GetElapsedTime</c>) or
/// with <c>TimeProvider.System.GetElapsedTime</c>: the read itself, through conversions, members of the
/// <c>TimeSpan</c> and operators, either result of <c>?:</c>, either operand of <c>??</c>, returned by a lambda, passed on
/// by an assignment, or held by a local whose last assignment before the read is such a value; an assignment in a lambda
/// or local function that does not also hold the read does not count. A read that is only an argument of another call or constructor, or part of
/// an interpolated string, does not make the value a measured duration. A local given to an <see langword="out"/> or
/// <see langword="ref"/> parameter, also as the receiver of a <c>ref this</c> extension method, holds the callee's value
/// afterwards (an <see langword="in"/> or <c>ref readonly</c> parameter leaves it as it is), and one assigned by a
/// deconstruction the matching element of a tuple literal, or a value that is not followed, written left to right.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class StopwatchDurationAssertedAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [TimeDiagnostics.StopwatchDurationAsserted];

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
                var member = new MemberDurations(symbols);
                block.RegisterOperationAction(
                    operation => _ = operation.Operation.Accept(member, argument: null),
                    OperationKind.VariableDeclarator,
                    OperationKind.SimpleAssignment,
                    OperationKind.CompoundAssignment,
                    OperationKind.DeconstructionAssignment,
                    OperationKind.Argument,
                    OperationKind.Invocation);
                block.RegisterOperationBlockEndAction(member.Report);
            });
        });
    }

    /// <summary>A value assigned to a local, and where the assignment ends. Compared by reference.</summary>
    /// <param name="local">The local.</param>
    /// <param name="end">The end of the assignment in the source: a read after it sees the value.</param>
    /// <param name="value">The value, the compound assignment that computes it, or the operation that overwrites the local
    /// with a value that is not followed (an <see langword="out"/> or <see langword="ref"/> argument, or a
    /// deconstruction).</param>
    /// <param name="assignedBy">The operation that makes the assignment: a declarator, an assignment, an argument or a
    /// deconstruction.</param>
    private sealed class Assignment(ILocalSymbol local, int end, IOperation value, IOperation assignedBy)
    {
        /// <summary>Gets the local.</summary>
        public ILocalSymbol Local { get; } = local;

        /// <summary>Gets the innermost lambda or local function the assignment is made in, or <see langword="null"/> for
        /// one in the member's own body.</summary>
        public IOperation? Function { get; } = TimeSymbols.EnclosingFunction(assignedBy);

        /// <summary>Gets the end of the assignment in the source.</summary>
        public int End { get; } = end;

        /// <summary>Gets the assigned value.</summary>
        public IOperation Value { get; } = value;

        /// <summary>Gets or sets whether the value is a measured duration; set once, in source order.</summary>
        public bool Measured { get; set; }
    }

    /// <summary>The assignments to the locals of one member, and its <c>Assert.That</c> calls.</summary>
    /// <param name="symbols">The symbols of the compilation.</param>
    private sealed class MemberDurations(TimeSymbols symbols) : OperationVisitor<object?, object?>
    {
        /// <summary>The assignments to locals; operation actions of one member may run concurrently.</summary>
        private readonly ConcurrentQueue<Assignment> _assignments = new();

        /// <summary>The <c>Assert.That</c> calls of the member.</summary>
        private readonly ConcurrentQueue<IInvocationOperation> _assertions = new();

        /// <summary>Records a local declared with a value.</summary>
        /// <param name="operation">The declarator.</param>
        /// <param name="argument">Not used.</param>
        /// <returns><see langword="null"/>.</returns>
        public override object? VisitVariableDeclarator(IVariableDeclaratorOperation operation, object? argument)
        {
            if (operation.Initializer is { } initializer)
            {
                _assignments.Enqueue(new Assignment(operation.Symbol, operation.Syntax.Span.End, initializer.Value, operation));
            }

            return null;
        }

        /// <summary>Records a value assigned to a local.</summary>
        /// <param name="operation">The assignment.</param>
        /// <param name="argument">Not used.</param>
        /// <returns><see langword="null"/>.</returns>
        public override object? VisitSimpleAssignment(ISimpleAssignmentOperation operation, object? argument)
        {
            if (operation.Target is ILocalReferenceOperation local)
            {
                _assignments.Enqueue(new Assignment(local.Local, operation.Syntax.Span.End, operation.Value, operation));
            }

            return null;
        }

        /// <summary>Records a compound assignment to a local, such as <c>total += stopwatch.Elapsed</c>: its value derives
        /// from the local's earlier value and the added one.</summary>
        /// <param name="operation">The compound assignment.</param>
        /// <param name="argument">Not used.</param>
        /// <returns><see langword="null"/>.</returns>
        public override object? VisitCompoundAssignment(ICompoundAssignmentOperation operation, object? argument)
        {
            if (operation.Target is ILocalReferenceOperation local)
            {
                _assignments.Enqueue(new Assignment(local.Local, operation.Syntax.Span.End, operation, operation));
            }

            return null;
        }

        /// <summary>Records a local overwritten by the call it is given to for an <see langword="out"/> or
        /// <see langword="ref"/> parameter, also as the receiver of a <c>ref this</c> extension method: after the call it
        /// holds the callee's value, which is not followed. The parameter decides, not the keyword at the call: an
        /// <see langword="in"/> or <c>ref readonly</c> parameter cannot overwrite the local, even when the call writes
        /// <see langword="ref"/>. An <c>__arglist</c> argument has no parameter.</summary>
        /// <param name="operation">The argument.</param>
        /// <param name="argument">Not used.</param>
        /// <returns><see langword="null"/>.</returns>
        public override object? VisitArgument(IArgumentOperation operation, object? argument)
        {
            if (operation.Parameter?.RefKind is RefKind.Ref or RefKind.Out && operation.Value is ILocalReferenceOperation local)
            {
                _assignments.Enqueue(new Assignment(local.Local, OverwriteEnd(operation), operation, operation));
            }

            return null;
        }

        /// <summary>Records the locals a deconstruction assigns, such as <c>(took, count) = (sw.Elapsed, 1)</c>, each with
        /// the matching element of a tuple literal, or with a value that is not followed, left to right: a local written
        /// twice holds the later value.</summary>
        /// <param name="operation">The deconstruction.</param>
        /// <param name="argument">Not used.</param>
        /// <returns><see langword="null"/>.</returns>
        public override object? VisitDeconstructionAssignment(IDeconstructionAssignmentOperation operation, object? argument)
        {
            var end = operation.Syntax.Span.End;
            var pending = new Stack<(IOperation Target, IOperation Value)>();
            pending.Push((operation.Target, operation.Value));
            while (pending.Count > 0)
            {
                var (target, value) = pending.Pop();
                switch (target)
                {
                    case IDeclarationExpressionOperation declaration:
                        pending.Push((declaration.Expression, value));
                        break;
                    case ITupleOperation targets:
                        PushElements(targets, value, operation, pending);
                        break;
                    case ILocalReferenceOperation local:
                        _assignments.Enqueue(new Assignment(local.Local, end, value, operation));
                        break;
                }
            }

            return null;
        }

        /// <summary>Pushes each element of a tuple of targets with the matching element of a tuple literal, or with the
        /// deconstruction itself, a value that is not followed, when there is no such element.</summary>
        /// <param name="targets">The tuple of targets.</param>
        /// <param name="value">The value deconstructed into it.</param>
        /// <param name="deconstruction">The deconstruction.</param>
        /// <param name="pending">The targets still to record, with their values.</param>
        private static void PushElements(
            ITupleOperation targets,
            IOperation value,
            IDeconstructionAssignmentOperation deconstruction,
            Stack<(IOperation Target, IOperation Value)> pending)
        {
            var values = TimeSymbols.SkipConversions(value) is ITupleOperation tuple ? tuple.Elements : default;

            // Pushed last to first, so the writes are recorded left to right: in (x, x) = (a, b) the local holds b. All
            // share the end of the deconstruction, so (a, b) = (b, a) still reads both old values.
            for (var index = targets.Elements.Length - 1; index >= 0; index--)
            {
                pending.Push((targets.Elements[index], values.IsDefault || index >= values.Length ? deconstruction : values[index]));
            }
        }

        /// <summary>Records a call of TUnit's <c>Assert.That</c>.</summary>
        /// <param name="operation">The invocation.</param>
        /// <param name="argument">Not used.</param>
        /// <returns><see langword="null"/>.</returns>
        public override object? VisitInvocation(IInvocationOperation operation, object? argument)
        {
            if (string.Equals(operation.TargetMethod.Name, "That", StringComparison.Ordinal)
                && TimeSymbols.Is(operation.TargetMethod.ContainingType, symbols.Assert))
            {
                _assertions.Enqueue(operation);
            }

            return null;
        }

        /// <summary>Reports each <c>Assert.That</c> whose value is a measured duration.</summary>
        /// <param name="context">The context of the member's end.</param>
        public void Report(OperationBlockAnalysisContext context)
        {
            if (_assertions.IsEmpty)
            {
                return;
            }

            var flow = new DurationFlow(symbols, _assignments);
            foreach (var value in _assertions.Select(static assertion => TimeSymbols.Argument(assertion, assertion.TargetMethod.Parameters[0]).Value).Where(flow.IsMeasured))
            {
                context.ReportDiagnostic(Diagnostic.Create(TimeDiagnostics.StopwatchDurationAsserted, value.Syntax.GetLocation()));
            }
        }

        /// <summary>Gets where the overwrite of an <see langword="out"/> or <see langword="ref"/> argument takes effect: at
        /// the end of the argument list it is written in, so a later argument of the same call still reads the earlier
        /// value and the initializer of an object creation, which runs after the constructor, reads the new one; for the
        /// receiver of a <c>ref this</c> extension method, which has no argument list of its own, at the end of the
        /// call.</summary>
        /// <param name="argument">The argument.</param>
        /// <returns>The position from which a read sees the callee's value.</returns>
        private static int OverwriteEnd(IArgumentOperation argument)
            => argument.Syntax is ArgumentSyntax
                ? argument.Syntax.Parent!.Span.End
                : argument.Parent!.Syntax.Span.End;
    }

    /// <summary>
    /// Decides whether values are measured durations, without recursion: a value is walked with an explicit stack, so a
    /// deeply nested expression cannot exhaust the compiler's stack. The verdict of each assignment is computed once, in the
    /// order the assignments end in the source, so a read finds the verdict of the assignment it sees already computed and
    /// a chain of assignments costs one walk per assignment.
    /// </summary>
    private sealed class DurationFlow
    {
        /// <summary>The symbols of the compilation.</summary>
        private readonly TimeSymbols _symbols;

        /// <summary>The assignments of each local, in the order they end.</summary>
        private readonly Dictionary<ILocalSymbol, List<Assignment>> _byLocal;

        /// <summary>Indexes <paramref name="assignments"/> and computes their verdicts in source order.</summary>
        /// <param name="symbols">The symbols of the compilation.</param>
        /// <param name="assignments">The assignments to the locals of the member.</param>
        public DurationFlow(TimeSymbols symbols, IEnumerable<Assignment> assignments)
        {
            _symbols = symbols;
            var ordered = assignments.OrderBy(static assignment => assignment.End).ToList();
            _byLocal = ordered
                .GroupBy<Assignment, ILocalSymbol>(static assignment => assignment.Local, SymbolEqualityComparer.Default)
                .ToDictionary<IGrouping<ILocalSymbol, Assignment>, ILocalSymbol, List<Assignment>>(
                    static group => group.Key,
                    static group => group.ToList(),
                    SymbolEqualityComparer.Default);
            foreach (var assignment in ordered)
            {
                assignment.Measured = IsMeasured(assignment.Value);
            }
        }

        /// <summary>Whether the value of <paramref name="operation"/> is a duration measured on the real clock.</summary>
        /// <param name="operation">The operation.</param>
        /// <returns>Whether the value is the measured duration, or derived from it by conversions, operators or
        /// <c>TimeSpan</c> members.</returns>
        public bool IsMeasured(IOperation operation)
        {
            var pending = new Stack<IOperation>();
            pending.Push(operation);
            while (pending.Count > 0)
            {
                if (IsMeasuredSource(pending.Pop(), pending))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Whether an operation derives its value from its operands: a conversion, an operator, or a compound
        /// assignment.</summary>
        /// <param name="operation">The operation.</param>
        /// <returns>Whether its value is a measured duration when an operand is one.</returns>
        private static bool IsDerivedValue(IOperation operation)
            => operation is IConversionOperation or IUnaryOperation or IBinaryOperation or ICompoundAssignmentOperation;

        /// <summary>Gets the returns of a lambda's own body, not those of the lambdas and local functions inside it.</summary>
        /// <param name="body">The lambda's body.</param>
        /// <returns>Its returns.</returns>
        private static IEnumerable<IReturnOperation> OwnReturns(IOperation body)
        {
            var pending = new Stack<IOperation>();
            pending.Push(body);
            while (pending.Count > 0)
            {
                var operation = pending.Pop();
                if (operation is IReturnOperation returned)
                {
                    yield return returned;
                }

                foreach (var child in operation.ChildOperations.Where(static child => child is not (IAnonymousFunctionOperation or ILocalFunctionOperation)))
                {
                    pending.Push(child);
                }
            }
        }

        /// <summary>Gets the last assignment of a local that a read sees: the last that ends at or before the read, made in
        /// the member's own body or in a lambda or local function that also holds the read
        /// (<see cref="TimeSymbols.IsSeenFrom"/>).</summary>
        /// <param name="assignments">The local's assignments, in the order they end.</param>
        /// <param name="read">The read of the local.</param>
        /// <returns>The assignment, or <see langword="null"/> when the read sees none.</returns>
        private static Assignment? LastSeenBy(List<Assignment> assignments, IOperation read)
        {
            for (var index = CountEndingBefore(assignments, read.Syntax.SpanStart) - 1; index >= 0; index--)
            {
                if (TimeSymbols.IsSeenFrom(assignments[index].Function, read))
                {
                    return assignments[index];
                }
            }

            return null;
        }

        /// <summary>Counts the assignments of a local that end at or before <paramref name="position"/>.</summary>
        /// <param name="assignments">The local's assignments, in the order they end.</param>
        /// <param name="position">Where the local is read.</param>
        /// <returns>The number of assignments that end there or before.</returns>
        private static int CountEndingBefore(List<Assignment> assignments, int position)
        {
            var low = 0;
            var high = assignments.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (assignments[middle].End <= position)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return low;
        }

        /// <summary>
        /// Decides one step of the walk: whether <paramref name="operation"/> is itself a measured duration, and otherwise
        /// pushes the operations its value derives from: the operands of a conversion or an operator, the instance of a
        /// <c>TimeSpan</c> member, the value an assignment passes on (<c>a = b = stopwatch.Elapsed</c>), both results of
        /// <c>?:</c> (not its condition) and both operands of <c>??</c>, the values a lambda returns.
        /// </summary>
        /// <param name="operation">The operation.</param>
        /// <param name="pending">The operations still to walk.</param>
        /// <returns>Whether it is an elapsed-time read, or a local holding a measured duration.</returns>
        private bool IsMeasuredSource(IOperation operation, Stack<IOperation> pending)
        {
            if (IsDerivedValue(operation))
            {
                PushAll(operation.ChildOperations, pending);
                return false;
            }

            switch (operation)
            {
                case IPropertyReferenceOperation property:
                    PushTimeSpanInstance(property.Property, property.Instance, pending);
                    return _symbols.StopwatchElapsed.Contains(property.Property);
                case IInvocationOperation call:
                    PushTimeSpanInstance(call.TargetMethod, call.Instance, pending);
                    return IsElapsedTimeCall(call);
                case ILocalReferenceOperation local:
                    return ReadsMeasured(local);
                case ISimpleAssignmentOperation assignment:
                    pending.Push(assignment.Value);
                    return false;
                case IConditionalOperation conditional:
                    PushAll([conditional.WhenTrue, conditional.WhenFalse], pending);
                    return false;
                case ICoalesceOperation coalesce:
                    PushAll([coalesce.Value, coalesce.WhenNull], pending);
                    return false;
                case IDelegateCreationOperation { Target: IAnonymousFunctionOperation function }:
                    PushAll(OwnReturns(function.Body).Select(static returned => returned.ReturnedValue), pending);
                    return false;
                default:
                    return false;
            }
        }

        /// <summary>Pushes the operations that are not <see langword="null"/>.</summary>
        /// <param name="operations">The operations.</param>
        /// <param name="pending">The operations still to walk.</param>
        private static void PushAll(IEnumerable<IOperation?> operations, Stack<IOperation> pending)
        {
            foreach (var operation in operations.OfType<IOperation>())
            {
                pending.Push(operation);
            }
        }

        /// <summary>Pushes the instance of a <c>TimeSpan</c> member, whose value derives from it.</summary>
        /// <param name="member">The property or method.</param>
        /// <param name="instance">The instance it is used on, or <see langword="null"/> for a static member.</param>
        /// <param name="pending">The operations still to walk.</param>
        private void PushTimeSpanInstance(ISymbol member, IOperation? instance, Stack<IOperation> pending)
        {
            if (TimeSymbols.Is(member.ContainingType, _symbols.TimeSpan))
            {
                PushAll([instance], pending);
            }
        }

        /// <summary>Whether a call is <c>Stopwatch.GetElapsedTime</c> or <c>TimeProvider.System.GetElapsedTime</c>.</summary>
        /// <param name="call">The call.</param>
        /// <returns>Whether it measures on the real clock.</returns>
        private bool IsElapsedTimeCall(IInvocationOperation call)
            => string.Equals(call.TargetMethod.Name, "GetElapsedTime", StringComparison.Ordinal)
                && (TimeSymbols.Is(call.TargetMethod.ContainingType, _symbols.Stopwatch)
                    || (call.Instance is { } instance && _symbols.IsTimeProviderSystem(instance)));

        /// <summary>Whether a read of a local sees a measured duration: the verdict of the last assignment the read sees,
        /// computed earlier in source order; a later assignment of another value replaces it.</summary>
        /// <param name="local">The read.</param>
        /// <returns>Whether the local holds a measured duration there.</returns>
        private bool ReadsMeasured(ILocalReferenceOperation local)
            => _byLocal.TryGetValue(local.Local, out var assignments)
                && LastSeenBy(assignments, local) is { Measured: true };
    }
}
