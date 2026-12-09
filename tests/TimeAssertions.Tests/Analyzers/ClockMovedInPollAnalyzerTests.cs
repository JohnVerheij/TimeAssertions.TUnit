using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using TimeAssertions.Analyzers;

namespace TimeAssertions.Tests.Analyzers;

/// <summary>Tests for <see cref="ClockMovedInPollAnalyzer"/> (<c>TIMEA004</c>, warning).</summary>
[Category("Smoke")]
[Timeout(30_000)]
internal sealed class ClockMovedInPollAnalyzerTests
{
    /// <summary>A clock moved in the source or the assertion builder of TUnit's <c>Eventually</c> and <c>WaitsFor</c>,
    /// with a block, an expression or an async lambda, or through a method of the same file, is reported at the move.</summary>
    [Test]
    public Task MovesInTUnitPolls_AreWarnings(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ClockMovedInPollAnalyzer(), [AnalyzerHarness.Usings + """
            public class Polls
            {
                private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

                [Test]
                public async Task Test(CancellationToken ct)
                {
                    var clock = new FakeTimeProvider();
                    var time = new ObservableFakeTimeProvider();
                    var count = 0;
                    await Assert.That(() => { {|TIMEA004:clock.Advance(TimeSpan.FromSeconds(1))|}; return count; })
                        .Eventually(a => a.IsEqualTo(1), Limit, cancellationToken: ct);
                    await Assert.That(() => {|TIMEA004:AdvanceAndRead(clock)|}).WaitsFor(a => a.IsTrue(), Limit, cancellationToken: ct);
                    await Assert.That(async () => { await {|TIMEA004:time.AdvanceAndSettleAsync(TimeSpan.FromSeconds(1), ct)|}; return count; })
                        .Eventually(a => a.IsEqualTo(1), Limit, cancellationToken: ct);
                    await Assert.That(() => count)
                        .Eventually(a => { {|TIMEA004:clock.SetUtcNow(clock.GetUtcNow().AddSeconds(1))|}; return a.IsEqualTo(1); }, Limit, cancellationToken: ct);
                    await Assert.That({|TIMEA004:AdvanceAndRead|}).Eventually(a => a.IsTrue(), Limit, cancellationToken: ct);
                }

                private static bool AdvanceAndRead(FakeTimeProvider clock)
                {
                    clock.Advance(TimeSpan.FromSeconds(1));
                    return true;
                }

                private static bool AdvanceAndRead()
                {
                    new FakeTimeProvider().Advance(TimeSpan.FromSeconds(1));
                    return true;
                }
            }
            """], cancellationToken);

    /// <summary>A clock moved in the condition of <c>SpinWait.SpinUntil</c>, <c>WaitUntilAsync</c> or
    /// <c>AdvanceUntilAsync</c> is reported.</summary>
    [Test]
    public Task MovesInOtherPolls_AreWarnings(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ClockMovedInPollAnalyzer(), [AnalyzerHarness.Usings + """
            public class Polls
            {
                [Test]
                public async Task Test(CancellationToken ct)
                {
                    var time = new ObservableFakeTimeProvider();
                    var step = TimeSpan.FromSeconds(1);
                    _ = SpinWait.SpinUntil(() => { {|TIMEA004:time.Advance(step)|}; return true; }, step);
                    await time.WaitUntilAsync(p => { {|TIMEA004:time.Advance(step)|}; return true; }, ct);
                    await time.AdvanceUntilAsync(step, () => { {|TIMEA004:time.Fake.Advance(step)|}; return true; }, step, ct);
                }
            }
            """], cancellationToken);

    /// <summary>The polls that move no clock, and the code they call, for <see cref="NoMoveInAPoll_IsLeftAlone"/>.</summary>
    private const string NoMove =
        AnalyzerHarness.Usings + """
        public interface IClock
        {
            void Tick();
        }

        public static class Other
        {
            public static bool SpinUntil(Func<bool> condition) => condition();
            public static Task WaitUntilAsync(Func<bool> condition) => Task.FromResult(condition());
            public static Task AdvanceUntilAsync(Func<bool> condition) => Task.FromResult(condition());
            public static Task Eventually(Func<bool> condition) => Task.FromResult(condition());
        }

        public static class Sources
        {
            public static TUnit.Assertions.Core.IAssertionSource<int> Of(Func<int> value) => Assert.That(value);
        }

        public static class Assert2
        {
            public static TUnit.Assertions.Core.IAssertionSource<int> That(Func<int> value) => Assert.That(value);
        }

        public class Polls
        {
            private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

            [Test]
            public async Task Test(IClock tick, CancellationToken ct)
            {
                var time = new ObservableFakeTimeProvider();
                var count = 0;
                time.Advance(TimeSpan.FromSeconds(1));
                await Assert.That(() => time.TimerFireCount).Eventually(a => a.IsGreaterThanOrEqualTo(0L), Limit, cancellationToken: ct);
                await Assert.That(() => { tick.Tick(); return count; }).Eventually(a => a.IsEqualTo(0), Limit, cancellationToken: ct);
                await Assert.That(() => Helpers.Move(time)).Eventually(a => a.IsTrue(), Limit, cancellationToken: ct);
                await Sources.Of(() => { time.Advance(Limit); return count; }).Eventually(a => a.IsEqualTo(0), Limit, cancellationToken: ct);
                await Assert2.That(() => { time.Advance(Limit); return count; }).Eventually(a => a.IsEqualTo(0), Limit, cancellationToken: ct);
                var source = Assert.That(() => { time.Advance(Limit); return count; });
                await source.Eventually(a => a.IsEqualTo(0), Limit, cancellationToken: ct);
                _ = Other.SpinUntil(() => { time.Advance(Limit); return true; });
                await Other.WaitUntilAsync(() => { time.Advance(Limit); return true; });
                await Other.AdvanceUntilAsync(() => { time.Advance(Limit); return true; });
                await Other.Eventually(() => { time.Advance(Limit); return true; });
                time.Advance(TimeSpan.FromSeconds(1));
            }
        }
        """;

    /// <summary>A method of another file that moves a clock, for <see cref="NoMoveInAPoll_IsLeftAlone"/>.</summary>
    private const string OtherFile =
        """
        public static class Helpers
        {
            public static bool Move(TimeAssertions.ObservableFakeTimeProvider time)
            {
                time.Advance(System.TimeSpan.FromSeconds(1));
                return true;
            }
        }
        """;

    /// <summary>A clock read in a poll, a move before or after it, a source that is not given to <c>Assert.That</c> in the
    /// poll's own expression, a method of another file, a method without a body, and methods of other types named like
    /// the polls are left alone.</summary>
    [Test]
    public Task NoMoveInAPoll_IsLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ClockMovedInPollAnalyzer(), [NoMove, OtherFile], cancellationToken);

    /// <summary>A local function of top-level statements that moves a clock, called or passed as a method group in a poll,
    /// is reported at the call.</summary>
    [Test]
    public Task MovesThroughATopLevelLocalFunction_AreWarnings(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyProgramAsync(new ClockMovedInPollAnalyzer(), """
            using System;
            using System.Threading;
            using Microsoft.Extensions.Time.Testing;

            var fake = new FakeTimeProvider();
            SpinWait.SpinUntil(() => {|TIMEA004:MoveTop()|});
            SpinWait.SpinUntil({|TIMEA004:MoveTop|});

            bool MoveTop()
            {
                fake.Advance(TimeSpan.FromSeconds(1));
                return true;
            }
            """, cancellationToken);

    /// <summary>Code that a poll only declares or stores does not run: a local function of a helper or of the poll that is
    /// never called, a lambda held in a variable, and a method group assigned to a variable are left alone.</summary>
    [Test]
    public Task CodeThatDoesNotRun_IsLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ClockMovedInPollAnalyzer(), [AnalyzerHarness.Usings + """
            public class Polls
            {
                private static readonly TimeSpan Step = TimeSpan.FromSeconds(1);
                private readonly FakeTimeProvider _clock = new();

                [Test]
                public void Test()
                {
                    SpinWait.SpinUntil(Check);
                    SpinWait.SpinUntil(() => { Action<TimeSpan> unused = _clock.Advance; return unused is not null; });
                    SpinWait.SpinUntil(() => { Action later = () => _clock.Advance(Step); return later is not null; });
                    SpinWait.SpinUntil(() =>
                    {
                        return true;
                        void MoveLater() => _clock.Advance(Step);
                    });
                }

                private bool Check()
                {
                    return true;
                    void MoveLater() => _clock.Advance(Step);
                }
            }
            """], cancellationToken);

    /// <summary>Code that a poll runs is followed: a local function it calls, of the poll or of a helper, a lambda or a
    /// method group it gives to a call, and a method of the same file reached through another one.</summary>
    [Test]
    public Task CodeThatRuns_AreWarnings(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ClockMovedInPollAnalyzer(), [AnalyzerHarness.Usings + """
            public class Polls
            {
                private static readonly TimeSpan Step = TimeSpan.FromSeconds(1);
                private readonly FakeTimeProvider _clock = new();

                [Test]
                public void Test()
                {
                    var steps = new[] { Step };
                    SpinWait.SpinUntil({|TIMEA004:CheckAndMove|});
                    SpinWait.SpinUntil(() =>
                    {
                        {|TIMEA004:MoveNow()|};
                        return true;
                        void MoveNow() => _clock.Advance(Step);
                    });
                    SpinWait.SpinUntil(() => Array.TrueForAll(steps, step => { {|TIMEA004:_clock.Advance(step)|}; return true; }));
                    SpinWait.SpinUntil(() => Array.TrueForAll(steps, {|TIMEA004:MoveBy|}));
                    SpinWait.SpinUntil(() => {|TIMEA004:Outer()|});
                }

                private bool CheckAndMove()
                {
                    MoveLater();
                    return true;
                    void MoveLater() => _clock.Advance(Step);
                }

                private bool MoveBy(TimeSpan step)
                {
                    _clock.Advance(step);
                    return true;
                }

                private bool Outer() => Inner();

                private bool Inner() => MoveBy(Step);
            }
            """], cancellationToken);

    /// <summary>A delegate runs where it is called or given to a call: a lambda in either branch of <c>?:</c> or either
    /// operand of <c>??</c> given to the poll, a lambda invoked where it is written, and a lambda given to a call that
    /// only stores it are reported at the move.</summary>
    [Test]
    public Task DelegatesThePollRuns_AreWarnings(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ClockMovedInPollAnalyzer(), [AnalyzerHarness.Usings + """
            public class Polls
            {
                [Test]
                public void Test(bool flag, Func<bool>? maybe)
                {
                    var clock = new FakeTimeProvider();
                    var step = TimeSpan.FromSeconds(1);
                    SpinWait.SpinUntil(flag ? () => { {|TIMEA004:clock.Advance(step)|}; return true; } : () => true);
                    SpinWait.SpinUntil(maybe ?? (() => { {|TIMEA004:clock.Advance(step)|}; return true; }));
                    SpinWait.SpinUntil(() => ((Func<bool>)(() => { {|TIMEA004:clock.Advance(step)|}; return true; }))());
                    SpinWait.SpinUntil(() => Keep(() => {|TIMEA004:clock.Advance(step)|}));
                }

                private static bool Keep(Action action) => true;
            }
            """], cancellationToken);

    /// <summary>A local delegate the poll calls is followed to the values it holds there: an initializer, a later
    /// assignment, a <c>+=</c>, a method group, and another local delegate. A value declared before the poll is reported
    /// once, at the local in the poll (called, through <c>Invoke</c>, through <c>?.</c> also in a chain, or given as the
    /// condition); a local declared and called inside the poll is reported at the move.</summary>
    [Test]
    public Task LocalDelegatesThePollCalls_AreWarnings(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ClockMovedInPollAnalyzer(), [AnalyzerHarness.Usings + """
            public class Polls
            {
                private static readonly TimeSpan Step = TimeSpan.FromSeconds(1);
                private readonly FakeTimeProvider _clock = new();
                private int _polls;

                [Test]
                public void Test()
                {
                    Func<bool> move = () => { _clock.Advance(Step); return true; };
                    Func<bool> cond = () => { _clock.Advance(Step); return true; };
                    Func<string> text = () => { _clock.Advance(Step); return "moved"; };
                    Func<bool> twice = () => { _clock.Advance(Step); _clock.Advance(Step); return true; };
                    Func<bool> inner = () => { _clock.Advance(Step); return true; };
                    Func<bool> outer = () => inner();
                    Func<bool> later;
                    later = () => { _clock.Advance(Step); return true; };
                    Func<bool> m = Move;
                    Action a = () => { };
                    a += () => _clock.Advance(Step);
                    _polls = 0;
                    SpinWait.SpinUntil(() => {|TIMEA004:move|}());
                    SpinWait.SpinUntil(() => {|TIMEA004:move|}.Invoke());
                    SpinWait.SpinUntil(() => {|TIMEA004:move|}?.Invoke() ?? false);
                    SpinWait.SpinUntil(() => {|TIMEA004:text|}?.Invoke()?.Length > 0);
                    SpinWait.SpinUntil({|TIMEA004:cond|});
                    SpinWait.SpinUntil(() => {|TIMEA004:twice|}());
                    SpinWait.SpinUntil(() => {|TIMEA004:outer|}());
                    SpinWait.SpinUntil(() => {|TIMEA004:later|}());
                    SpinWait.SpinUntil(() => {|TIMEA004:m|}());
                    SpinWait.SpinUntil(() => { {|TIMEA004:a|}(); return true; });
                    SpinWait.SpinUntil(() =>
                    {
                        Func<bool> local = () => { {|TIMEA004:_clock.Advance(Step)|}; return true; };
                        return local();
                    });
                }

                private bool Move()
                {
                    _clock.Advance(Step);
                    return _polls >= 0;
                }
            }
            """], cancellationToken);

    /// <summary>A local delegate the poll only copies, a lambda converted to an expression tree, and a local delegate
    /// that calls itself are left alone, and the cycle ends.</summary>
    [Test]
    public Task DelegatesThePollDoesNotRun_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ClockMovedInPollAnalyzer(), [AnalyzerHarness.Usings + """
            public class Polls
            {
                private static readonly TimeSpan Step = TimeSpan.FromSeconds(1);
                private readonly FakeTimeProvider _clock = new();

                [Test]
                public void Test()
                {
                    Func<bool> move = () => { _clock.Advance(Step); return true; };
                    Func<bool> f = null!;
                    f = () => f();
                    SpinWait.SpinUntil(() => { var copy = move; return true; });
                    SpinWait.SpinUntil(() => Holds(() => _clock.Advance(Step)));
                    SpinWait.SpinUntil(() => f());
                }

                private static bool Holds(System.Linq.Expressions.Expression<Action> e) => true;
            }
            """], cancellationToken);

    /// <summary>A local delegate holds, where the poll reads it, the value of its last <c>=</c> before the read and each
    /// <c>+=</c> after it: a mover assigned after the poll, a mover replaced before it, and a mover added and removed
    /// again with <c>-=</c> (a local or a method group) are left alone.</summary>
    [Test]
    public Task LocalDelegateValuesAfterOrReplaced_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ClockMovedInPollAnalyzer(), [AnalyzerHarness.Usings + """
            public class Polls
            {
                private static readonly TimeSpan Step = TimeSpan.FromSeconds(1);
                private readonly FakeTimeProvider _clock = new();

                [Test]
                public async Task Test(CancellationToken ct)
                {
                    var time = new ObservableFakeTimeProvider();
                    Func<Task> act = () => Task.CompletedTask;
                    await time.WaitUntilAsync(p => { _ = act(); return true; }, ct);
                    act = () => time.AdvanceAndSettleAsync(Step, ct);
                    await act();

                    Func<bool> swapped = () => { _clock.Advance(Step); return true; };
                    swapped = () => true;
                    SpinWait.SpinUntil(() => swapped());

                    Action mover = () => _clock.Advance(Step);
                    Action handler = () => { };
                    handler += mover;
                    handler();
                    handler -= mover;
                    SpinWait.SpinUntil(() => { handler(); return true; });

                    Action grouped = () => { };
                    grouped += Move;
                    grouped();
                    grouped -= Move;
                    SpinWait.SpinUntil(() => { grouped(); return true; });
                }

                private void Move() => _clock.Advance(Step);
            }
            """], cancellationToken);

    /// <summary>A <c>-=</c> of a lambda removes nothing, nor does one of a local that was not added; a <c>??=</c> adds
    /// its value; a read later in the poll sees a value assigned in the poll before it; and a local read twice is
    /// reported once, at its first read.</summary>
    [Test]
    public Task LocalDelegateValuesThatStay_AreWarnings(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ClockMovedInPollAnalyzer(), [AnalyzerHarness.Usings + """
            public class Polls
            {
                private static readonly TimeSpan Step = TimeSpan.FromSeconds(1);
                private readonly FakeTimeProvider _clock = new();

                [Test]
                public void Test()
                {
                    Action mover = () => { };
                    Action lambdas = () => { };
                    lambdas += () => _clock.Advance(Step);
                    lambdas -= () => _clock.Advance(Step);
                    Action unmatched = () => _clock.Advance(Step);
                    unmatched -= mover;
                    Func<bool>? lazy = null;
                    lazy ??= () => { _clock.Advance(Step); return true; };
                    Func<bool> move = () => { _clock.Advance(Step); return true; };
                    SpinWait.SpinUntil(() => { {|TIMEA004:lambdas|}(); return true; });
                    SpinWait.SpinUntil(() => { {|TIMEA004:unmatched|}(); return true; });
                    SpinWait.SpinUntil(() => {|TIMEA004:lazy|}!());
                    SpinWait.SpinUntil(() => {|TIMEA004:move|}() && move());
                    SpinWait.SpinUntil(() =>
                    {
                        Func<bool> inside = () => true;
                        _ = inside();
                        inside = () => { {|TIMEA004:_clock.Advance(Step)|}; return true; };
                        return inside();
                    });
                }
            }
            """], cancellationToken);

    /// <summary>A poll inside a poll is reported once, by the inner poll: the outer one does not enter the delegates the
    /// inner one polls, also the source of a TUnit poll.</summary>
    [Test]
    public Task NestedPolls_AreReportedOnce(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ClockMovedInPollAnalyzer(), [AnalyzerHarness.Usings + """
            public class Polls
            {
                private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

                [Test]
                public async Task Test(CancellationToken ct)
                {
                    var clock = new FakeTimeProvider();
                    var time = new ObservableFakeTimeProvider();
                    var step = TimeSpan.FromSeconds(1);
                    SpinWait.SpinUntil(() => SpinWait.SpinUntil(() => { {|TIMEA004:clock.Advance(step)|}; return true; }, 10));
                    await time.WaitUntilAsync(p =>
                    {
                        _ = Assert.That(() => { {|TIMEA004:clock.Advance(step)|}; return 0; }).Eventually(a => a.IsEqualTo(0), Limit);
                        return true;
                    }, ct);
                }
            }
            """], cancellationToken);

    /// <summary>An argument of an object creation is a run site, a partial method of the same file is read from its
    /// implementation, and the source of a TUnit poll is found by its parameter, also with named arguments in another
    /// order.</summary>
    [Test]
    public Task ConstructorsPartialMethodsAndNamedArguments_AreWarnings(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ClockMovedInPollAnalyzer(), [AnalyzerHarness.Usings + """
            public partial class Polls
            {
                private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);
                private readonly FakeTimeProvider _clock = new();

                [Test]
                public async Task Test(CancellationToken ct)
                {
                    var step = TimeSpan.FromSeconds(1);
                    var count = 0;
                    SpinWait.SpinUntil(() => { new Thread(() => {|TIMEA004:_clock.Advance(step)|}).Start(); return true; });
                    SpinWait.SpinUntil(() => new Lazy<bool>(() => { {|TIMEA004:_clock.Advance(step)|}; return true; }).Value);
                    SpinWait.SpinUntil(() => { {|TIMEA004:Move()|}; return true; });
                    await AssertionExtensions.Eventually(
                        assertionBuilder: a => a.IsEqualTo(1),
                        source: Assert.That(() => { {|TIMEA004:_clock.Advance(step)|}; return count; }),
                        timeout: Limit,
                        cancellationToken: ct);
                }

                partial void Move();

                partial void Move() => _clock.Advance(Limit);
            }
            """], cancellationToken);

    /// <summary>A delegate combination runs both delegates and is reported at the one that moves the clock; an
    /// <see langword="out"/> argument is not a run site, and neither are the other values given to a call.</summary>
    [Test]
    public Task CombinationsAndOutArguments_AreFollowedPrecisely(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ClockMovedInPollAnalyzer(), [AnalyzerHarness.Usings + """
            public class Polls
            {
                private static readonly TimeSpan Step = TimeSpan.FromSeconds(1);
                private readonly FakeTimeProvider _clock = new();

                [Test]
                public void Test(int count)
                {
                    Func<bool> move = () => { _clock.Advance(Step); return true; };
                    Func<bool> ready = () => true;
                    Func<bool> check = () => { _clock.Advance(Step); return true; };
                    SpinWait.SpinUntil({|TIMEA004:move|} + ready);
                    SpinWait.SpinUntil(() => { Reset(out check); return check is not null; });
                    SpinWait.SpinUntil(() => Va(__arglist(count)));
                    SpinWait.SpinUntil(() => Math.Abs(count + 1) >= Math.Abs(count - 1));
                }

                private static void Reset(out Func<bool> check) => check = () => true;

                private static bool Va(__arglist) => true;
            }
            """], cancellationToken);

    /// <summary>A same-file helper that runs a poll of its own is not reported for a move inside that poll, which the inner
    /// poll reports once; a helper that also moves the clock outside its poll is reported at the helper.</summary>
    [Test]
    public Task NestedPollsInHelpers_AreReportedOnce(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ClockMovedInPollAnalyzer(), [AnalyzerHarness.Usings + """
            public class Polls
            {
                private static readonly TimeSpan Step = TimeSpan.FromSeconds(1);
                private readonly FakeTimeProvider _clock = new();

                [Test]
                public void Test()
                {
                    SpinWait.SpinUntil(Helper);
                    SpinWait.SpinUntil(() => Helper());
                    SpinWait.SpinUntil({|TIMEA004:MovesToo|});
                }

                private bool Helper()
                {
                    SpinWait.SpinUntil(() => { {|TIMEA004:_clock.Advance(Step)|}; return true; });
                    return true;
                }

                private bool MovesToo()
                {
                    SpinWait.SpinUntil(() => true);
                    _clock.Advance(Step);
                    return true;
                }
            }
            """], cancellationToken);

    /// <summary>An assignment made inside a lambda or a local function that does not also hold the read, such as one that
    /// is never called, is left out of what a local delegate holds; the same assignment in the method's body counts.</summary>
    [Test]
    public Task AssignmentsInOtherFunctions_AreLeftOut(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ClockMovedInPollAnalyzer(), [AnalyzerHarness.Usings + """
            public class Polls
            {
                private static readonly TimeSpan Step = TimeSpan.FromSeconds(1);
                private readonly FakeTimeProvider _clock = new();

                [Test]
                public void Test()
                {
                    Func<bool> check = () => true;
                    Action unused = () => check = () => { _clock.Advance(Step); return true; };
                    SpinWait.SpinUntil(check);

                    Func<bool> local = () => true;
                    void Reassign() => local = () => { _clock.Advance(Step); return true; };
                    SpinWait.SpinUntil(local);

                    Func<bool> later = () => true;
                    later = () => { _clock.Advance(Step); return true; };
                    SpinWait.SpinUntil({|TIMEA004:later|});
                }
            }
            """], cancellationToken);

    /// <summary>A local delegate that is never assigned, such as a <see langword="foreach"/> variable or a pattern
    /// variable, holds no value the rule knows, and is left alone.</summary>
    [Test]
    public Task LocalsWithoutAnAssignment_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ClockMovedInPollAnalyzer(), [AnalyzerHarness.Usings + """
            public class Polls
            {
                [Test]
                public void Test(Func<bool>[] conditions, object maybe)
                {
                    foreach (var condition in conditions)
                    {
                        SpinWait.SpinUntil(condition);
                    }

                    if (maybe is Func<bool> found)
                    {
                        SpinWait.SpinUntil(found);
                    }
                }
            }
            """], cancellationToken);

    /// <summary>A chain of 1,000 same-file helpers, each calling the next and the last moving the clock, is walked once
    /// per poll: every call of a helper is reported, and the verdicts found on the way answer the later calls.</summary>
    [Test]
    public Task LongHelperChain_IsWalkedOncePerPoll(CancellationToken cancellationToken)
    {
        const int Length = 1_000;
        var source = new StringBuilder(AnalyzerHarness.Usings)
            .AppendLine("public class Chain { private readonly FakeTimeProvider _clock = new();")
            .AppendLine("[Test] public void Test() { SpinWait.SpinUntil(() => {");
        for (var index = 0; index < Length; index++)
        {
            source.AppendLine(CultureInfo.InvariantCulture, $"{{|TIMEA004:H{index}()|}};");
        }

        source.AppendLine("return true; }); }");
        for (var index = 0; index < Length - 1; index++)
        {
            source.AppendLine(CultureInfo.InvariantCulture, $"private bool H{index}() => H{index + 1}();");
        }

        source.AppendLine(CultureInfo.InvariantCulture, $"private bool H{Length - 1}() {{ _clock.Advance(TimeSpan.FromSeconds(1)); return true; }} }}");
        return AnalyzerHarness.VerifyAsync(new ClockMovedInPollAnalyzer(), [source.ToString()], cancellationToken);
    }

    /// <summary>The verdicts of one poll's helpers are reused: a quiet helper reached again is skipped, a cycle without a
    /// move ends and is quiet, a helper that calls a known mover moves, and a cycle with a move marks both of its
    /// methods.</summary>
    [Test]
    public Task KnownHelpersAndCycles_AreDecidedOnce(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ClockMovedInPollAnalyzer(), [AnalyzerHarness.Usings + """
            public class Helpers
            {
                private readonly FakeTimeProvider _clock = new();

                [Test]
                public void Test()
                {
                    SpinWait.SpinUntil(() =>
                    {
                        Quiet();
                        CallsQuiet();
                        A();
                        {|TIMEA004:Move()|};
                        {|TIMEA004:CallsMove()|};
                        {|TIMEA004:C()|};
                        {|TIMEA004:D()|};
                        return true;
                    });
                }

                private void Quiet() { }

                private void CallsQuiet() => Quiet();

                private void A() => B();

                private void B() => A();

                private void Move() => _clock.Advance(TimeSpan.FromSeconds(1));

                private void CallsMove() => Move();

                private void C() => D();

                private void D()
                {
                    C();
                    _clock.Advance(TimeSpan.FromSeconds(1));
                }
            }
            """], cancellationToken);

    /// <summary>The walk of a method's body stops when the analysis is canceled.</summary>
    [Test]
    public async Task BodyMovesFakeClock_Canceled_Throws(CancellationToken cancellationToken)
    {
        var compilation = AnalyzerHarness.Compile(AnalyzerHarness.Usings + """
            public static class C
            {
                public static void Move(FakeTimeProvider clock) => clock.Advance(TimeSpan.FromSeconds(1));
            }
            """);
        var method = (Microsoft.CodeAnalysis.IMethodSymbol)compilation.GetTypeByMetadataName("C")!.GetMembers("Move")[0];
        var tree = compilation.SyntaxTrees[0];
        var root = await tree.GetRootAsync(cancellationToken);
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        await Assert.That(() => ClockMovedInPollAnalyzer.BodyMovesFakeClock(method, compilation.GetSemanticModel(tree), root, TimeSymbols.Create(compilation), polledBy: null, NewMoves(), canceled.Token))
            .ThrowsExactly<OperationCanceledException>();
    }

    /// <summary>The message names the move and the poll.</summary>
    [Test]
    public async Task Message_NamesTheMoveAndThePoll(CancellationToken cancellationToken)
    {
        var diagnostics = await AnalyzerHarness.DiagnosticsAsync(new ClockMovedInPollAnalyzer(), AnalyzerHarness.Usings + """
            public class C
            {
                public void Poll(FakeTimeProvider clock)
                    => SpinWait.SpinUntil(() => { clock.Advance(TimeSpan.FromSeconds(1)); return true; });
            }
            """, cancellationToken);

        await Assert.That(diagnostics).HasSingleItem();
        await Assert.That(diagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture)).IsEqualTo(
            "'FakeTimeProvider.Advance' moves the fake clock inside the poll of 'SpinWait.SpinUntil', once per retry: move it once before the poll, or use AdvanceOnEachTimerUntilAsync or AdvanceUntilAsync");
    }

    /// <summary>Without a semantic model, a method's body is not read.</summary>
    [Test]
    public async Task BodyMovesFakeClock_WithoutAModel_IsFalse(CancellationToken cancellationToken)
    {
        var compilation = AnalyzerHarness.Compile(AnalyzerHarness.Usings + """
            public static class C
            {
                public static void Move(FakeTimeProvider clock) => clock.Advance(TimeSpan.FromSeconds(1));
            }
            """);
        var method = (Microsoft.CodeAnalysis.IMethodSymbol)compilation.GetTypeByMetadataName("C")!.GetMembers("Move")[0];
        var tree = compilation.SyntaxTrees[0];
        var symbols = TimeSymbols.Create(compilation);

        await Assert.That(ClockMovedInPollAnalyzer.BodyMovesFakeClock(method, model: null, await tree.GetRootAsync(cancellationToken), symbols, polledBy: null, NewMoves(), cancellationToken)).IsFalse();
        await Assert.That(ClockMovedInPollAnalyzer.BodyMovesFakeClock(method, compilation.GetSemanticModel(tree), await tree.GetRootAsync(cancellationToken), symbols, polledBy: null, NewMoves(), cancellationToken)).IsTrue();
    }

    /// <summary>Creates the verdicts of one poll's walk, empty.</summary>
    /// <returns>The verdicts, by original definition.</returns>
    private static Dictionary<IMethodSymbol, bool> NewMoves() => new(SymbolEqualityComparer.Default);
}
