using System;
using System.Threading;
using System.Threading.Tasks;
using TimeAssertions.Analyzers;

namespace TimeAssertions.Tests.Analyzers;

/// <summary>
/// Tests for <see cref="RealTimeWaitAnalyzer"/>: <c>TIMEA001</c> (info) for a real-time wait in test code, <c>TIMEA002</c>
/// (warning) when the same member also moves a fake clock; each with the code it must report and the code it must leave
/// alone.
/// </summary>
[Category("Smoke")]
[Timeout(30_000)]
internal sealed class RealTimeWaitAnalyzerTests
{
    /// <summary>Every overload of <c>Thread.Sleep</c> and of <c>Task.Delay</c> without a <c>TimeProvider</c> is a real-time
    /// wait, also with named arguments in another order and with a delay held in a field.</summary>
    [Test]
    public Task RealTimeWaits_WithoutAFakeClock_AreInfo(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new RealTimeWaitAnalyzer(), [AnalyzerHarness.Usings + """
            public class Waits
            {
                private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(5);

                [Test]
                public async Task Test(CancellationToken ct)
                {
                    {|TIMEA001:Thread.Sleep(10)|};
                    {|TIMEA001:Thread.Sleep(TimeSpan.FromMilliseconds(5))|};
                    {|TIMEA001:Thread.Sleep(millisecondsTimeout: 5)|};
                    await {|TIMEA001:Task.Delay(10)|};
                    await {|TIMEA001:Task.Delay(10, ct)|};
                    await {|TIMEA001:Task.Delay(TimeSpan.FromSeconds(1))|};
                    await {|TIMEA001:Task.Delay(TimeSpan.FromSeconds(1), ct)|};
                    await {|TIMEA001:Task.Delay(cancellationToken: ct, delay: Pause)|};
                }
            }
            """], cancellationToken);

    /// <summary>A delay of zero, an infinite delay (with or without a token), a delay on any <c>TimeProvider</c> (the
    /// system clock included, outside a member that moves a fake clock), and methods of other types named <c>Sleep</c> or
    /// <c>Delay</c> are left alone.</summary>
    [Test]
    public Task NoRealTimeWait_IsLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new RealTimeWaitAnalyzer(), [AnalyzerHarness.Usings + """
            public static class Other
            {
                public static void Sleep(int milliseconds) { }
                public static Task Delay(int milliseconds) => Task.CompletedTask;
            }

            public class Waits
            {
                [Test]
                public async Task Test(CancellationToken ct)
                {
                    var fake = new FakeTimeProvider();
                    Thread.Sleep(0);
                    Thread.Sleep(Timeout.Infinite);
                    Thread.Sleep(TimeSpan.Zero);
                    await Task.Delay(0, ct);
                    await Task.Delay(-1, ct);
                    await Task.Delay(TimeSpan.Zero, ct);
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    _ = Task.Delay(TimeSpan.FromSeconds(1), fake, ct);
                    await Task.Delay(TimeSpan.FromMilliseconds(5), TimeProvider.System, ct);
                    Other.Sleep(5);
                    await Other.Delay(5);
                    _ = fake.GetUtcNow();
                }
            }
            """], cancellationToken);

    /// <summary>Every call that moves a fake clock makes the real-time waits of its member warnings, before or after the
    /// wait, in a lambda or a local function, and a <c>Task.Delay</c> on the system clock counts there too.</summary>
    [Test]
    public Task RealTimeWaits_InAMemberThatMovesAFakeClock_AreWarnings(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new RealTimeWaitAnalyzer(), [AnalyzerHarness.Usings + """
            public class Waits
            {
                public async Task FakeAdvance(CancellationToken ct)
                {
                    var time = new FakeTimeProvider();
                    time.Advance(TimeSpan.FromSeconds(1));
                    await {|TIMEA002:Task.Delay(50, ct)|};
                    await {|TIMEA002:Task.Delay(TimeSpan.FromMilliseconds(5), TimeProvider.System, ct)|};
                }

                public void FakeSetUtcNow()
                {
                    {|TIMEA002:Thread.Sleep(10)|};
                    var time = new FakeTimeProvider();
                    time.SetUtcNow(time.GetUtcNow().AddSeconds(1));
                }

                public void FakeAdjustTime()
                {
                    var time = new FakeTimeProvider();
                    time.AdjustTime(time.GetUtcNow().AddSeconds(1));
                    {|TIMEA002:Thread.Sleep(10)|};
                }

                public async Task ObservableAdvance()
                {
                    var time = new ObservableFakeTimeProvider();
                    Func<Task> loop = async () => await {|TIMEA002:Task.Delay(1_000)|};
                    _ = loop();
                    time.Advance(TimeSpan.FromSeconds(1));
                    await Inner();
                    async Task Inner() => await {|TIMEA002:Task.Delay(50)|};
                }

                public void ObservableSetUtcNow()
                {
                    var time = new ObservableFakeTimeProvider();
                    time.SetUtcNow(time.GetUtcNow().AddSeconds(1));
                    {|TIMEA002:Thread.Sleep(10)|};
                }

                public async Task ObservableHelpers(CancellationToken ct)
                {
                    var time = new ObservableFakeTimeProvider();
                    await time.AdvanceWhenTimersCreatedAsync(1, TimeSpan.FromSeconds(1), ct);
                    await {|TIMEA002:Task.Delay(50, ct)|};
                }

                public async Task ObservableReadsOnly(CancellationToken ct)
                {
                    var time = new ObservableFakeTimeProvider();
                    await time.WaitForTimersCreatedAsync(1, ct);
                    await {|TIMEA001:Task.Delay(50, ct)|};
                }
            }
            """], cancellationToken);

    /// <summary>A move in another member, such as a hook, does not make a test's wait a warning.</summary>
    [Test]
    public Task MoveInAnotherMember_LeavesTheWaitInfo(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new RealTimeWaitAnalyzer(), [AnalyzerHarness.Usings + """
            public class Waits
            {
                private readonly FakeTimeProvider _time = new();

                [Before(HookType.Test)]
                public void Setup() => _time.Advance(TimeSpan.FromSeconds(1));

                [Test]
                public async Task Test() => await {|TIMEA001:Task.Delay(50)|};
            }
            """], cancellationToken);

    /// <summary>A <c>Task.Delay</c> given to <c>Task.WhenAny</c> with another task that is not itself a <c>Task.Delay</c>,
    /// as an argument or in an array or a collection expression, is a bound on the other task, not a wait: it is left
    /// alone, with or without a provider, in a member that moves a fake clock and in one that does not. A delay given
    /// alone or only with other delays or a spread (whose tasks are not known), in a <c>List</c>, to <c>Task.WhenAll</c> or
    /// to a constructor, or held in a variable first, is still a wait.</summary>
    [Test]
    public Task DelayAsBoundOfWhenAny_IsLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new RealTimeWaitAnalyzer(), [AnalyzerHarness.Usings + """
            public class Bounds
            {
                public async Task WithFakeClock(Task work, CancellationToken ct)
                {
                    var time = new FakeTimeProvider();
                    time.Advance(TimeSpan.FromSeconds(1));
                    await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(10), TimeProvider.System, ct));
                    await Task.WhenAny(work, Task.Delay(10_000, ct));
                    await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(10)));
                    await Task.WhenAny(work, work, Task.Delay(TimeSpan.FromSeconds(10), ct));
                    await Task.WhenAny(new[] { work, Task.Delay(TimeSpan.FromSeconds(10), ct) });
                    await Task.WhenAny([work, Task.Delay(TimeSpan.FromSeconds(10), ct)]);
                    await Task.WhenAny(work, (Task)Task.Delay(TimeSpan.FromSeconds(10), ct));
                    await Task.WhenAny((Task[])[work, Task.Delay(50)]);
                    await Task.WhenAny((Task[])[.. Array.Empty<Task>(), {|TIMEA002:Task.Delay(50)|}]);
                    await Task.WhenAny({|TIMEA002:Task.Delay(50, ct)|}, {|TIMEA002:Task.Delay(100, ct)|});
                    await Task.WhenAny({|TIMEA002:Task.Delay(50, ct)|}, Task.Delay(TimeSpan.FromSeconds(10), time, ct));
                    await Task.WhenAll(work, {|TIMEA002:Task.Delay(TimeSpan.FromSeconds(10), ct)|});
                    var timeout = {|TIMEA002:Task.Delay(TimeSpan.FromSeconds(10), ct)|};
                    await Task.WhenAny(work, timeout);
                }

                public async Task WithoutFakeClock(Task work, CancellationToken ct)
                {
                    await Task.WhenAny(work, Task.Delay(10_000, ct));
                    await Task.WhenAny(Task.Run(() => { }, ct), Task.Delay(10_000, ct));
                    await Task.WhenAny([work.ContinueWith(static _ => { }, TaskScheduler.Default), Task.Delay(10_000, ct)]);
                    await Task.WhenAny((Task[])[work, Task.Delay(50)]);
                    await Task.WhenAny((Task[])[.. Array.Empty<Task>(), {|TIMEA001:Task.Delay(50)|}]);
                    await Task.WhenAny({|TIMEA001:Task.Delay(50, ct)|}, {|TIMEA001:Task.Delay(100, ct)|});
                    await Task.WhenAny({|TIMEA001:Task.Delay(50, ct)|}, (Task){|TIMEA001:Task.Delay(100, ct)|});
                    await Task.WhenAny(new[] { {|TIMEA001:Task.Delay(50, ct)|}, {|TIMEA001:Task.Delay(100, ct)|} });
                    await Task.WhenAny([{|TIMEA001:Task.Delay(50, ct)|}, {|TIMEA001:Task.Delay(100, ct)|}]);
                    await Task.WhenAll(work, {|TIMEA001:Task.Delay(10_000, ct)|});
                    await Task.WhenAny({|TIMEA001:Task.Delay(5_000, ct)|});
                    await Task.WhenAny(new[] { {|TIMEA001:Task.Delay(5_000, ct)|} });
                    await Task.WhenAny([{|TIMEA001:Task.Delay(5_000, ct)|}]);
                    await Task.WhenAny(new List<Task> { work, {|TIMEA001:Task.Delay(5_000, ct)|} });
                    _ = new Holder({|TIMEA001:Task.Delay(5_000, ct)|});
                }
            }

            public sealed class Holder(Task task)
            {
                public Task Task { get; } = task;
            }
            """], cancellationToken);

    /// <summary>Generated code is not analyzed.</summary>
    [Test]
    public Task GeneratedCode_IsLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new RealTimeWaitAnalyzer(), ["""
            // <auto-generated/>
            public class Generated
            {
                public void Wait() => System.Threading.Thread.Sleep(10);
            }
            """], cancellationToken);

    /// <summary>Without TUnit, <c>FakeTimeProvider</c> and TimeAssertions in the compilation, a real-time wait is still
    /// reported, and nothing throws.</summary>
    [Test]
    public Task WithoutTestLibraries_StillReportsTheWait(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(
            new RealTimeWaitAnalyzer(),
            ["""
            public class Plain
            {
                public void Wait() => {|TIMEA001:System.Threading.Thread.Sleep(10)|};
            }
            """],
            AnalyzerHarness.WithoutTestLibraries,
            cancellationToken);

    /// <summary>The message names the waiting call.</summary>
    [Test]
    public async Task Message_NamesTheCall(CancellationToken cancellationToken)
    {
        var diagnostics = await AnalyzerHarness.DiagnosticsAsync(new RealTimeWaitAnalyzer(), """
            public class C
            {
                public void Wait() => System.Threading.Thread.Sleep(10);
            }
            """, cancellationToken);

        await Assert.That(diagnostics).HasSingleItem();
        await Assert.That(diagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture)).IsEqualTo(
            "'Thread.Sleep' waits in real time: wait on the TimeProvider the code under test uses, or wait for the effect");
    }
}
