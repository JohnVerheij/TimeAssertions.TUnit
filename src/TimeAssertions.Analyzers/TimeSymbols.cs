using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace TimeAssertions.Analyzers;

/// <summary>
/// The types and members the analyzers recognize, resolved once per compilation. A type the compilation does not
/// reference (TUnit, the fake clock) is <see langword="null"/>; every comparison with it is then false, so the rules that
/// need it stay silent.
/// </summary>
internal sealed class TimeSymbols
{
    /// <summary>Whether each <c>Task.WhenAny</c> call met so far is given a task known not to be a delay, so the tasks of
    /// a call are classified once. Weak keys let the operations of an analyzed member go; the table is safe for the
    /// concurrent operation actions.</summary>
    private readonly ConditionalWeakTable<IInvocationOperation, StrongBox<bool>> _boundedWaits = new();

    /// <summary>Resolves the symbols of <paramref name="compilation"/>.</summary>
    /// <param name="compilation">The compilation being analyzed.</param>
    private TimeSymbols(Compilation compilation)
    {
        Thread = compilation.GetTypeByMetadataName("System.Threading.Thread");
        Task = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task");
        TaskOfT = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1");
        TimeProvider = compilation.GetTypeByMetadataName("System.TimeProvider");
        CancellationTokenSource = compilation.GetTypeByMetadataName("System.Threading.CancellationTokenSource");
        Stopwatch = compilation.GetTypeByMetadataName("System.Diagnostics.Stopwatch");
        SpinWait = compilation.GetTypeByMetadataName("System.Threading.SpinWait");
        FakeTimeProvider = compilation.GetTypeByMetadataName("Microsoft.Extensions.Time.Testing.FakeTimeProvider");
        ObservableTimeProvider = compilation.GetTypeByMetadataName("TimeAssertions.ObservableTimeProvider");
        ObservableFakeTimeProvider = compilation.GetTypeByMetadataName("TimeAssertions.ObservableFakeTimeProvider");
        Assert = compilation.GetTypeByMetadataName("TUnit.Assertions.Assert");
        AssertionExtensions = compilation.GetTypeByMetadataName("TUnit.Assertions.Extensions.AssertionExtensions");
        TimeProviderSystem = Member(TimeProvider, "System");

        var timeSpan = compilation.GetTypeByMetadataName("System.TimeSpan");
        TimeSpan = timeSpan;
        var timeout = compilation.GetTypeByMetadataName("System.Threading.Timeout");
        TimeSpanZero = Member(timeSpan, "Zero");
        InfiniteTimeSpan = Member(timeout, "InfiniteTimeSpan");

        var dateTime = compilation.GetTypeByMetadataName("System.DateTime");
        var dateTimeOffset = compilation.GetTypeByMetadataName("System.DateTimeOffset");
        WallClockProperties = Members(
            Member(dateTime, "Now"),
            Member(dateTime, "UtcNow"),
            Member(dateTime, "Today"),
            Member(dateTimeOffset, "Now"),
            Member(dateTimeOffset, "UtcNow"));
        StopwatchElapsed = Members(
            Member(Stopwatch, "Elapsed"),
            Member(Stopwatch, "ElapsedMilliseconds"),
            Member(Stopwatch, "ElapsedTicks"));
    }

    /// <summary>Gets <c>System.Threading.Thread</c>.</summary>
    public INamedTypeSymbol? Thread { get; }

    /// <summary>Gets <c>System.Threading.Tasks.Task</c>.</summary>
    public INamedTypeSymbol? Task { get; }

    /// <summary>Gets <c>System.Threading.Tasks.Task&lt;TResult&gt;</c>.</summary>
    public INamedTypeSymbol? TaskOfT { get; }

    /// <summary>Gets <c>System.TimeSpan</c>.</summary>
    public INamedTypeSymbol? TimeSpan { get; }

    /// <summary>Gets <c>System.TimeProvider</c>.</summary>
    public INamedTypeSymbol? TimeProvider { get; }

    /// <summary>Gets <c>System.Threading.CancellationTokenSource</c>.</summary>
    public INamedTypeSymbol? CancellationTokenSource { get; }

    /// <summary>Gets <c>System.Diagnostics.Stopwatch</c>.</summary>
    public INamedTypeSymbol? Stopwatch { get; }

    /// <summary>Gets <c>System.Threading.SpinWait</c>.</summary>
    public INamedTypeSymbol? SpinWait { get; }

    /// <summary>Gets <c>Microsoft.Extensions.Time.Testing.FakeTimeProvider</c>.</summary>
    public INamedTypeSymbol? FakeTimeProvider { get; }

    /// <summary>Gets <c>TimeAssertions.ObservableTimeProvider</c>.</summary>
    public INamedTypeSymbol? ObservableTimeProvider { get; }

    /// <summary>Gets <c>TimeAssertions.ObservableFakeTimeProvider</c>.</summary>
    public INamedTypeSymbol? ObservableFakeTimeProvider { get; }

    /// <summary>Gets TUnit's <c>Assert</c>.</summary>
    public INamedTypeSymbol? Assert { get; }

    /// <summary>Gets TUnit's <c>AssertionExtensions</c>, which declares <c>Eventually</c> and <c>WaitsFor</c>.</summary>
    public INamedTypeSymbol? AssertionExtensions { get; }

    /// <summary>Gets the property <c>TimeProvider.System</c>.</summary>
    public ISymbol? TimeProviderSystem { get; }

    /// <summary>Gets the field <c>TimeSpan.Zero</c>.</summary>
    public ISymbol? TimeSpanZero { get; }

    /// <summary>Gets the field <c>Timeout.InfiniteTimeSpan</c>.</summary>
    public ISymbol? InfiniteTimeSpan { get; }

    /// <summary>Gets the properties that read the wall clock: <c>Now</c>, <c>UtcNow</c> and <c>Today</c> of
    /// <c>DateTime</c>, <c>Now</c> and <c>UtcNow</c> of <c>DateTimeOffset</c>.</summary>
    public ImmutableHashSet<ISymbol> WallClockProperties { get; }

    /// <summary>Gets the elapsed-time properties of <c>Stopwatch</c>.</summary>
    public ImmutableHashSet<ISymbol> StopwatchElapsed { get; }

    /// <summary>Resolves the symbols of <paramref name="compilation"/>.</summary>
    /// <param name="compilation">The compilation being analyzed.</param>
    /// <returns>The symbols.</returns>
    public static TimeSymbols Create(Compilation compilation) => new(compilation);

    /// <summary>Gets the first member of <paramref name="type"/> named <paramref name="name"/>.</summary>
    /// <param name="type">The type, or <see langword="null"/> when the compilation does not reference it.</param>
    /// <param name="name">The member name.</param>
    /// <returns>The member, or <see langword="null"/>.</returns>
    internal static ISymbol? Member(INamedTypeSymbol? type, string name)
        => type is null ? null : type.GetMembers(name).FirstOrDefault();

    /// <summary>Whether two symbols are the same symbol.</summary>
    /// <param name="symbol">The symbol to test.</param>
    /// <param name="expected">The expected symbol; <see langword="null"/> matches nothing.</param>
    /// <returns>Whether they are equal.</returns>
    public static bool Is(ISymbol? symbol, ISymbol? expected)
        => expected is not null && SymbolEqualityComparer.Default.Equals(symbol, expected);

    /// <summary>Skips the conversions around an operation.</summary>
    /// <param name="operation">The operation.</param>
    /// <returns>The first operation that is not a conversion.</returns>
    public static IOperation SkipConversions(IOperation operation)
    {
        while (operation is IConversionOperation conversion)
        {
            operation = conversion.Operand;
        }

        return operation;
    }

    /// <summary>Gets the innermost lambda or local function that <paramref name="operation"/> is in.</summary>
    /// <param name="operation">The operation.</param>
    /// <returns>The function, or <see langword="null"/> for an operation of the member's own body.</returns>
    public static IOperation? EnclosingFunction(IOperation operation)
    {
        var current = operation.Parent;
        while (current is not null and not (IAnonymousFunctionOperation or ILocalFunctionOperation))
        {
            current = current.Parent;
        }

        return current;
    }

    /// <summary>Whether an assignment made in <paramref name="function"/> is seen by <paramref name="read"/>: one in the
    /// member's own body is, and one in a lambda or a local function only when that function also holds the read. A
    /// function that only assigns, such as a lambda that is never called, does not change what the read sees.</summary>
    /// <param name="function">The innermost function of the assignment (<see cref="EnclosingFunction"/>), or
    /// <see langword="null"/>.</param>
    /// <param name="read">The read of the local.</param>
    /// <returns>Whether the read sees the assignment.</returns>
    public static bool IsSeenFrom(IOperation? function, IOperation read)
        => function is null || function.Syntax.Span.Contains(read.Syntax.Span);

    /// <summary>Whether an operation is inside a <see langword="nameof"/>, which names a member without using it. Only the
    /// member accesses around it are climbed, so the cost does not grow with the depth of the expression it is in.</summary>
    /// <param name="operation">The operation.</param>
    /// <returns>Whether the member access it belongs to is the argument of a <see langword="nameof"/>.</returns>
    public static bool IsInNameOf(IOperation operation)
    {
        var current = operation;
        while (current.Parent is IMemberReferenceOperation member)
        {
            current = member;
        }

        return current.Parent is INameOfOperation;
    }

    /// <summary>Whether <paramref name="operation"/> is a reference to <c>TimeProvider.System</c>, after conversions.</summary>
    /// <param name="operation">The operation.</param>
    /// <returns>Whether it reads <c>TimeProvider.System</c>.</returns>
    public bool IsTimeProviderSystem(IOperation operation)
        => SkipConversions(operation) is IPropertyReferenceOperation property && Is(property.Property, TimeProviderSystem);

    /// <summary>
    /// Whether <paramref name="method"/> moves a fake clock: <c>Advance</c>, <c>SetUtcNow</c> or <c>AdjustTime</c> of a
    /// <c>FakeTimeProvider</c>, or <c>SetUtcNow</c> or a method whose name starts with <c>Advance</c> of an
    /// <c>ObservableFakeTimeProvider</c>.
    /// </summary>
    /// <param name="method">The invoked method.</param>
    /// <returns>Whether the call moves a fake clock.</returns>
    public bool MovesFakeClock(IMethodSymbol method)
    {
        var name = method.Name;
        if (Is(method.ContainingType, FakeTimeProvider))
        {
            return string.Equals(name, "Advance", StringComparison.Ordinal)
                || string.Equals(name, "SetUtcNow", StringComparison.Ordinal)
                || string.Equals(name, "AdjustTime", StringComparison.Ordinal);
        }

        return Is(method.ContainingType, ObservableFakeTimeProvider)
            && (string.Equals(name, "SetUtcNow", StringComparison.Ordinal) || name.StartsWith("Advance", StringComparison.Ordinal));
    }

    /// <summary>
    /// Whether <paramref name="invocation"/> waits in real time: <c>Thread.Sleep</c>, or <c>Task.Delay</c> without a
    /// <c>TimeProvider</c> (or, when <paramref name="systemProviderCounts"/>, on <c>TimeProvider.System</c>). A delay of
    /// zero, an infinite one, and a delay that is a bound (see <see cref="IsBoundOfWhenAny"/>) are
    /// not real-time waits.
    /// </summary>
    /// <param name="invocation">The invocation.</param>
    /// <param name="systemProviderCounts">Whether a <c>Task.Delay</c> on <c>TimeProvider.System</c> counts.</param>
    /// <returns>Whether the call waits in real time.</returns>
    public bool IsRealTimeWait(IInvocationOperation invocation, bool systemProviderCounts)
    {
        var method = invocation.TargetMethod;
        if (string.Equals(method.Name, "Sleep", StringComparison.Ordinal) && Is(method.ContainingType, Thread))
        {
            return !WaitsForNothingOrForever(invocation);
        }

        if (!IsTaskDelay(method) || WaitsForNothingOrForever(invocation) || IsBoundOfWhenAny(invocation))
        {
            return false;
        }

        var provider = method.Parameters.FirstOrDefault(parameter => Is(parameter.Type, TimeProvider));
        return provider is null || (systemProviderCounts && IsTimeProviderSystem(Argument(invocation, provider).Value));
    }

    /// <summary>Whether <paramref name="method"/> is an overload of <c>Task.Delay</c>.</summary>
    /// <param name="method">The method.</param>
    /// <returns>Whether it is <c>Task.Delay</c>.</returns>
    public bool IsTaskDelay(IMethodSymbol method)
        => string.Equals(method.Name, "Delay", StringComparison.Ordinal) && Is(method.ContainingType, Task);

    /// <summary>
    /// Whether <paramref name="operation"/> is given to <c>Task.WhenAny</c> together with at least one other task that is
    /// known not to be a <c>Task.Delay</c>: as an argument, or as an element of an array or a collection expression given
    /// to it. It is then a bound on the wait for that task, not a wait of its own; given alone, only with other delays, or
    /// with a spread (<c>..tasks</c>), whose tasks are not known, it is a wait. The call is checked first, and the tasks of
    /// each <c>Task.WhenAny</c> are classified once, so a large array costs one pass.
    /// </summary>
    /// <param name="operation">The operation, such as a <c>Task.Delay</c> call.</param>
    /// <returns>Whether it is a bound of <c>Task.WhenAny</c>.</returns>
    public bool IsBoundOfWhenAny(IOperation operation)
    {
        var container = operation.Parent;
        while (container is IConversionOperation conversion)
        {
            container = conversion.Parent;
        }

        return SkipArgumentWrappers(container) is IArgumentOperation { Parent: IInvocationOperation call }
            && IsWhenAny(call.TargetMethod)
            && _boundedWaits.GetValue(call, _ => new StrongBox<bool>(TasksGivenTo(container, call).Any(IsKnownNonDelayTask))).Value;
    }

    /// <summary>Gets the tasks given to a <c>Task.WhenAny</c>: the elements of the array or collection expression a task
    /// is an element of, or the arguments of the call.</summary>
    /// <param name="container">What holds one of its tasks, after conversions.</param>
    /// <param name="call">The <c>Task.WhenAny</c> call.</param>
    /// <returns>The tasks.</returns>
    private static IEnumerable<IOperation> TasksGivenTo(IOperation? container, IInvocationOperation call) => container switch
    {
        IArrayInitializerOperation initializer => initializer.ElementValues,
        ICollectionExpressionOperation collection => collection.Elements,
        _ => call.Arguments.Select(static argument => argument.Value),
    };

    /// <summary>Whether <paramref name="task"/> is known not to be a <c>Task.Delay</c> call: not a delay after
    /// conversions, and not a spread, whose tasks are not known.</summary>
    /// <param name="task">The task operation.</param>
    /// <returns>Whether it is a task other than a delay.</returns>
    private bool IsKnownNonDelayTask(IOperation task)
        => task is not ISpreadOperation
            && !(SkipConversions(task) is IInvocationOperation call && IsTaskDelay(call.TargetMethod));

    /// <summary>Skips the operations that only carry a value to an argument: conversions, and the array or collection of a
    /// <see langword="params"/> argument.</summary>
    /// <param name="operation">The operation, or <see langword="null"/>.</param>
    /// <returns>The first operation that is none of those, or <see langword="null"/>.</returns>
    private static IOperation? SkipArgumentWrappers(IOperation? operation)
    {
        while (operation is IConversionOperation or IArrayInitializerOperation or IArrayCreationOperation or ICollectionExpressionOperation)
        {
            operation = operation.Parent;
        }

        return operation;
    }

    /// <summary>Whether <paramref name="method"/> is <c>Task.WhenAny</c>.</summary>
    /// <param name="method">The method.</param>
    /// <returns>Whether it is <c>Task.WhenAny</c>.</returns>
    private bool IsWhenAny(IMethodSymbol method)
        => string.Equals(method.Name, "WhenAny", StringComparison.Ordinal) && Is(method.ContainingType, Task);

    /// <summary>Gets the argument of <paramref name="invocation"/> for <paramref name="parameter"/>.</summary>
    /// <param name="invocation">The invocation.</param>
    /// <param name="parameter">A parameter of the invoked method.</param>
    /// <returns>The argument.</returns>
    public static IArgumentOperation Argument(IInvocationOperation invocation, IParameterSymbol parameter)
        => invocation.Arguments.First(argument => Is(argument.Parameter, parameter));

    /// <summary>Whether the delay of a <c>Thread.Sleep</c> or <c>Task.Delay</c> is zero or infinite.</summary>
    /// <param name="invocation">The invocation, whose first parameter is the delay.</param>
    /// <returns>Whether the delay is a constant 0 or -1, <c>TimeSpan.Zero</c> or <c>Timeout.InfiniteTimeSpan</c>.</returns>
    private bool WaitsForNothingOrForever(IInvocationOperation invocation)
    {
        var delay = Argument(invocation, invocation.TargetMethod.Parameters[0]).Value;
        var constant = delay.ConstantValue;
        if (constant.HasValue)
        {
            return constant.Value is 0 or -1;
        }

        return SkipConversions(delay) is IFieldReferenceOperation field
            && (Is(field.Field, TimeSpanZero) || Is(field.Field, InfiniteTimeSpan));
    }

    /// <summary>Collects the symbols that were found.</summary>
    /// <param name="symbols">The symbols, <see langword="null"/> for one the compilation does not have.</param>
    /// <returns>The set of the symbols that are not <see langword="null"/>.</returns>
    private static ImmutableHashSet<ISymbol> Members(params ISymbol?[] symbols)
        => ImmutableHashSet.CreateRange<ISymbol>(SymbolEqualityComparer.Default, symbols.OfType<ISymbol>());

    /// <summary>Whether a method is declared in a namespace of TUnit's assertions, so its argument is compared, not used.</summary>
    /// <param name="method">The method.</param>
    /// <returns>Whether its namespace is <c>TUnit.Assertions</c> or one inside it.</returns>
    public static bool IsTUnitAssertion(IMethodSymbol method)
    {
        var name = method.ContainingNamespace.ToDisplayString();
        return string.Equals(name, "TUnit.Assertions", StringComparison.Ordinal)
            || name.StartsWith("TUnit.Assertions.", StringComparison.Ordinal);
    }

    /// <summary>Gets the name of a member for a message, as <c>Type.Member</c>.</summary>
    /// <param name="member">The member.</param>
    /// <returns>The name.</returns>
    public static string NameOf(ISymbol member) => member.ContainingType.Name + "." + member.Name;
}
