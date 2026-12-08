using Microsoft.CodeAnalysis;

namespace TimeAssertions.Analyzers;

/// <summary>The diagnostics the analyzers report. Their IDs are listed in AnalyzerReleases.Shipped.md.</summary>
internal static class TimeDiagnostics
{
    /// <summary>The category of every diagnostic.</summary>
    private const string Category = "TimeAssertions";

    /// <summary>The address of the README section of a rule, without the rule's anchor.</summary>
    private const string HelpLinkBase = "https://timeassertions.dev/#";

    /// <summary><c>Thread.Sleep</c>, or <c>Task.Delay</c> without a <c>TimeProvider</c>, in test code.</summary>
    internal static readonly DiagnosticDescriptor RealTimeWait = new(
        id: "TIMEA001",
        title: "Real-time wait in test code",
        messageFormat: "'{0}' waits in real time: wait on the TimeProvider the code under test uses, or wait for the effect",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "A real-time wait costs its full duration on every run and is still a guess on a loaded machine. Code that simulates the code under test waits on the TimeProvider the test controls; a test waits for the effect itself, with an event-driven wait or TUnit's Eventually.",
        helpLinkUri: HelpLinkBase + "timea001");

    /// <summary>A real-time wait in a method that also moves a fake clock.</summary>
    internal static readonly DiagnosticDescriptor RealTimeWaitWithFakeClock = new(
        id: "TIMEA002",
        title: "Real-time wait in a method that moves a fake clock",
        messageFormat: "'{0}' waits in real time in a method that moves a fake clock: wait for the effect instead (AdvanceAndSettleAsync, AdvanceWhenTimersCreatedAsync, an Eventually timer assertion)",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A method that moves a fake clock and also waits in real time hopes that the code woken by the advance, or the loop about to wait, gets there in time. Wait for the timer or the effect instead. Do not pass the fake clock to the wait: a test that waits on the clock it advances itself waits forever.",
        helpLinkUri: HelpLinkBase + "timea002");

    /// <summary>A read of the wall clock through <c>DateTime</c> or <c>DateTimeOffset</c> in test code.</summary>
    internal static readonly DiagnosticDescriptor WallClockRead = new(
        id: "TIMEA003",
        title: "Wall-clock read in test code",
        messageFormat: "'{0}' reads the wall clock: read the time from a TimeProvider (the fake clock in a unit test, TimeProvider.System where the test talks to a real system)",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "A value read from the wall clock differs on every run, and a fake clock in the same test does not move it. Read the time from the TimeProvider the test injects.",
        helpLinkUri: HelpLinkBase + "timea003");

    /// <summary>A fake clock moved inside a delegate that a poll evaluates again on every retry.</summary>
    internal static readonly DiagnosticDescriptor ClockMovedInPoll = new(
        id: "TIMEA004",
        title: "Fake clock moved inside a poll",
        messageFormat: "'{0}' moves the fake clock inside the poll of '{1}', once per retry: move it once before the poll, or use AdvanceOnEachTimerUntilAsync or AdvanceUntilAsync",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A poll evaluates its delegate again until it passes, so a clock moved inside it moves once per retry, and how far it moves depends on the speed of the machine.",
        helpLinkUri: HelpLinkBase + "timea004");

    /// <summary>A duration measured with a <c>Stopwatch</c> passed to an assertion.</summary>
    internal static readonly DiagnosticDescriptor StopwatchDurationAsserted = new(
        id: "TIMEA005",
        title: "Stopwatch duration asserted",
        messageFormat: "A duration measured with a Stopwatch is asserted: use WithinTimeBudget for an upper bound, or assert what the code scheduled on a fake clock",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "WithinTimeBudget bounds the duration of the asserted operation in one chain and says by how much it overran. A lower bound on a real duration is better asserted as the delay the code scheduled on a fake clock.",
        helpLinkUri: HelpLinkBase + "timea005");

    /// <summary>The advice of <see cref="SystemTimeProvider"/> for a use other than the clock of a <c>Task.Delay</c>.</summary>
    internal const string SystemTimeProviderUse =
        "inject the fake clock (the bound of the test's own WaitAsync or CancellationTokenSource may stay on TimeProvider.System)";

    /// <summary>The advice of <see cref="SystemTimeProvider"/> for the clock of a <c>Task.Delay</c>: passing the fake clock
    /// there would make a test that advances the clock itself wait forever.</summary>
    internal const string SystemTimeProviderDelay =
        "this Task.Delay waits on the system clock; wait for the effect instead, not on the fake clock the test advances itself";

    /// <summary><c>TimeProvider.System</c> in a project that enables the rule (a unit test project).</summary>
    internal static readonly DiagnosticDescriptor SystemTimeProvider = new(
        id: "TIMEA006",
        title: "TimeProvider.System in a unit test",
        messageFormat: "TimeProvider.System in a unit test: {0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: false,
        description: "A unit test drives the code under test on a fake clock. Enable this rule in the .editorconfig of the unit test projects; an integration test that talks to a real system needs TimeProvider.System.",
        helpLinkUri: HelpLinkBase + "timea006");
}
