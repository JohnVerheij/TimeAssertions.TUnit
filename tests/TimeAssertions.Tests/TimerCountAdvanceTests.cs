using System;
using System.Threading;
using System.Threading.Tasks;
using TimeAssertions;

namespace TimeAssertions.Tests;

/// <summary>
/// Tests for the advances that wait for a number of created timers first
/// (<see cref="ObservableFakeTimeProvider.AdvanceWhenTimersCreatedAsync"/>,
/// <see cref="ObservableFakeTimeProvider.AdvanceAndSettleWhenTimersCreatedAsync"/>) and for the repeated settle
/// (<see cref="ObservableFakeTimeProvider.AdvanceAndSettleAsync(TimeSpan, int, CancellationToken)"/>), driven against a
/// <c>Task.Delay</c> loop started on another thread, with no real time.
/// </summary>
[Category("Smoke")]
[Timeout(5_000)]
internal sealed class TimerCountAdvanceTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan OneSecond = TimeSpan.FromSeconds(1);

    // --- AdvanceWhenTimersCreatedAsync ---

    /// <summary>A loop that reaches its first wait only later, on another thread: the call waits for the timer, then
    /// advances, so the advance is not lost and the delay completes.</summary>
    [Test]
    public async Task AdvanceWhenTimersCreatedAsync_TimerCreatedLater_AdvancesOnceItExists(CancellationToken cancellationToken)
    {
        var time = new ObservableFakeTimeProvider(Start);
        using var gate = new SemaphoreSlim(0);
        var delay = Task.Run(
            async () =>
            {
                await gate.WaitAsync(cancellationToken);
                await Task.Delay(OneSecond, time, cancellationToken);
            },
            cancellationToken);

        var advancing = time.AdvanceWhenTimersCreatedAsync(1, OneSecond, cancellationToken);
        await Assert.That(advancing.IsCompleted).IsFalse();
        await Assert.That(time.GetUtcNow()).IsEqualTo(Start);
        gate.Release();
        await advancing;

        await delay;
        await Assert.That(time.GetUtcNow()).IsEqualTo(Start + OneSecond);
        await Assert.That(time.PendingWaitCount).IsEqualTo(0);
    }

    /// <summary>When the timers already exist, also ones disposed since, the clock moves before the call returns; a count
    /// of zero advances at once.</summary>
    [Test]
    public async Task AdvanceWhenTimersCreatedAsync_CountReached_AdvancesOnTheCallingThread(CancellationToken cancellationToken)
    {
        var time = new ObservableFakeTimeProvider(Start);
        time.CreateTimer(static _ => { }, state: null, OneSecond, Timeout.InfiniteTimeSpan).Dispose();

        var advancing = time.AdvanceWhenTimersCreatedAsync(1, OneSecond, cancellationToken);
        await Assert.That(advancing.IsCompletedSuccessfully).IsTrue();
        await Assert.That(time.GetUtcNow()).IsEqualTo(Start + OneSecond);

        await time.AdvanceWhenTimersCreatedAsync(0, OneSecond, cancellationToken);
        await Assert.That(time.GetUtcNow()).IsEqualTo(Start + OneSecond + OneSecond);
    }

    /// <summary>When the token ends the wait, the clock has not moved, and the cancellation says how many timers were
    /// awaited and created, with the wait's own cancellation inside.</summary>
    [Test]
    public async Task AdvanceWhenTimersCreatedAsync_CanceledWhileWaiting_SaysTheClockDidNotMove(CancellationToken cancellationToken)
    {
        var time = new ObservableFakeTimeProvider(Start);
        _ = time.CreateTimer(static _ => { }, state: null, OneSecond, Timeout.InfiniteTimeSpan);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // The message is the same whether the cancellation comes before or during the wait.
        _ = Task.Run(
            async () =>
            {
                await Task.Yield();
                await cts.CancelAsync();
            },
            cancellationToken);
        var exception = await Assert.That(async () => await time.AdvanceWhenTimersCreatedAsync(3, TimeSpan.FromMilliseconds(101), cts.Token))
            .ThrowsExactly<OperationCanceledException>();

        await Assert.That(exception!.Message).IsEqualTo(
            "Waited for 3 timer(s) created before advancing by 00:00:00.1010000, but 1 timer(s) were created before the wait was canceled; the clock did not move.");
        await Assert.That(exception.CancellationToken).IsEqualTo(cts.Token);
        await Assert.That(exception.InnerException).IsAssignableTo<OperationCanceledException>();
        await Assert.That(time.GetUtcNow()).IsEqualTo(Start);
        await Assert.That(time.PendingWaitCount).IsEqualTo(0);
    }

    /// <summary>A token that is already canceled stops the call before the clock moves, also when the timers exist.</summary>
    [Test]
    public async Task AdvanceWhenTimersCreatedAsync_PreCanceledToken_DoesNotAdvance(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider(Start);
        _ = time.CreateTimer(static _ => { }, state: null, OneSecond, Timeout.InfiniteTimeSpan);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var exception = await Assert.That(async () => await time.AdvanceWhenTimersCreatedAsync(1, OneSecond, cts.Token))
            .ThrowsExactly<OperationCanceledException>();

        await Assert.That(exception!.Message).IsEqualTo(
            "Waited for 1 timer(s) created before advancing by 00:00:01: 1 timer(s) were created, but the token was canceled before the advance; the clock did not move.");
        await Assert.That(time.GetUtcNow()).IsEqualTo(Start);
    }

    /// <summary>A negative count or advance is rejected by name before the wait, and an advance past the latest time
    /// before the clock moves.</summary>
    [Test]
    public async Task AdvanceWhenTimersCreatedAsync_InvalidArguments_Throw(CancellationToken cancellationToken)
    {
        var time = new ObservableFakeTimeProvider(DateTimeOffset.MaxValue - OneSecond);

        var count = await Assert.That(async () => await time.AdvanceWhenTimersCreatedAsync(-1, OneSecond, cancellationToken))
            .ThrowsExactly<ArgumentOutOfRangeException>();
        var negative = await Assert.That(async () => await time.AdvanceWhenTimersCreatedAsync(0, -OneSecond, cancellationToken))
            .ThrowsExactly<ArgumentOutOfRangeException>();
        var overflow = await Assert.That(async () => await time.AdvanceWhenTimersCreatedAsync(0, OneSecond + OneSecond, cancellationToken))
            .ThrowsExactly<ArgumentOutOfRangeException>();

        await Assert.That(count!.ParamName).IsEqualTo("count");
        await Assert.That(negative!.ParamName).IsEqualTo("delta");
        await Assert.That(overflow!.ParamName).IsEqualTo("delta");
        await Assert.That(time.GetUtcNow()).IsEqualTo(DateTimeOffset.MaxValue - OneSecond);
        await Assert.That(time.PendingWaitCount).IsEqualTo(0);
    }

    // --- AdvanceAndSettleWhenTimersCreatedAsync ---

    /// <summary>A loop that starts later: the call waits for its first timer, advances, and returns once the woken loop
    /// has armed its next one.</summary>
    [Test]
    public async Task AdvanceAndSettleWhenTimersCreatedAsync_DelayLoop_RunsOneIterationAndSettles(CancellationToken cancellationToken)
    {
        var time = new ObservableFakeTimeProvider(Start);
        var iterations = new Counter();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var gate = new SemaphoreSlim(0);
        var loop = Task.Run(
            async () =>
            {
                await gate.WaitAsync(cancellationToken);
                await DelayLoopAsync(time, OneSecond, iterations, stop.Token);
            },
            cancellationToken);

        var advancing = time.AdvanceAndSettleWhenTimersCreatedAsync(1, OneSecond, cancellationToken);
        gate.Release();
        await advancing;

        await Assert.That(iterations.Value).IsEqualTo(1);
        await Assert.That(time.TimersCreatedCount).IsEqualTo(2);
        await stop.CancelAsync();
        await loop;
    }

    /// <summary>The wait for the timers and the settle end on their token with their own messages: the first says the
    /// clock did not move, the second how far it moved.</summary>
    [Test]
    public async Task AdvanceAndSettleWhenTimersCreatedAsync_Canceled_SaysWhichWaitEnded(CancellationToken cancellationToken)
    {
        var time = new ObservableFakeTimeProvider(Start);
        using var beforeTimers = new CancellationTokenSource();
        await beforeTimers.CancelAsync();
        var first = await Assert.That(async () => await time.AdvanceAndSettleWhenTimersCreatedAsync(1, OneSecond, beforeTimers.Token))
            .ThrowsExactly<OperationCanceledException>();

        var finalRun = Task.Delay(OneSecond, time, cancellationToken);
        using var settle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _ = Task.Run(
            async () =>
            {
                await time.WaitUntilAsync(static provider => provider.TimerFireCount >= 1, cancellationToken);
                await settle.CancelAsync();
            },
            cancellationToken);
        var second = await Assert.That(async () => await time.AdvanceAndSettleWhenTimersCreatedAsync(1, OneSecond, settle.Token))
            .ThrowsExactly<OperationCanceledException>();
        await finalRun;

        await Assert.That(first!.Message).IsEqualTo(
            "Waited for 1 timer(s) created before advancing by 00:00:01, but 0 timer(s) were created before the wait was canceled; the clock did not move.");
        await Assert.That(second!.Message).IsEqualTo(
            "Advanced 1 time(s) by 00:00:01, 00:00:01 in total (clock now 2026-01-01T00:00:01.0000000+00:00): the last advance fired 1 one-shot timer(s), but only 0 timer(s) were armed (created with a due time, or re-armed with Change; moving a pending timer is not an arm) before the wait was canceled. A loop that ends after its timer fires arms no new one; for a periodic timer use AdvanceUntilAsync.");
    }

    /// <summary>A negative count or advance is rejected by name before the wait.</summary>
    [Test]
    public async Task AdvanceAndSettleWhenTimersCreatedAsync_InvalidArguments_Throw(CancellationToken cancellationToken)
    {
        var time = new ObservableFakeTimeProvider(Start);

        var count = await Assert.That(async () => await time.AdvanceAndSettleWhenTimersCreatedAsync(-1, OneSecond, cancellationToken))
            .ThrowsExactly<ArgumentOutOfRangeException>();
        var delta = await Assert.That(async () => await time.AdvanceAndSettleWhenTimersCreatedAsync(1, -OneSecond, cancellationToken))
            .ThrowsExactly<ArgumentOutOfRangeException>();

        await Assert.That(count!.ParamName).IsEqualTo("count");
        await Assert.That(delta!.ParamName).IsEqualTo("delta");
        await Assert.That(time.PendingWaitCount).IsEqualTo(0);
    }

    // --- AdvanceAndSettleAsync(delta, times) ---

    /// <summary>Three settled steps run three iterations of a delay loop and move the clock three steps.</summary>
    [Test]
    public async Task AdvanceAndSettleAsync_Times_RunsOneIterationPerStep(CancellationToken cancellationToken)
    {
        var time = new ObservableFakeTimeProvider(Start);
        var iterations = new Counter();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var loop = DelayLoopAsync(time, OneSecond, iterations, stop.Token);

        await time.AdvanceAndSettleAsync(OneSecond, times: 3, cancellationToken);
        await Assert.That(iterations.Value).IsEqualTo(3);
        await Assert.That(time.GetUtcNow()).IsEqualTo(Start + TimeSpan.FromSeconds(3));

        await time.AdvanceAndSettleAsync(OneSecond, times: 1, cancellationToken);
        await Assert.That(iterations.Value).IsEqualTo(4);
        await stop.CancelAsync();
        await loop;
    }

    /// <summary>A loop that ends after its second iteration: the second settle runs until its token is canceled, and the
    /// cancellation says that two advances were made.</summary>
    [Test]
    public async Task AdvanceAndSettleAsync_Times_LoopEndsOnTheSecondStep_SaysHowFarItAdvanced(CancellationToken cancellationToken)
    {
        var time = new ObservableFakeTimeProvider(Start);
        var loop = TwoIterationsAsync(time, cancellationToken);
        using var settle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _ = Task.Run(
            async () =>
            {
                await time.WaitUntilAsync(static provider => provider.TimerFireCount >= 2, cancellationToken);
                await settle.CancelAsync();
            },
            cancellationToken);

        var exception = await Assert.That(async () => await time.AdvanceAndSettleAsync(OneSecond, times: 3, settle.Token))
            .ThrowsExactly<OperationCanceledException>();

        await loop;
        await Assert.That(exception!.Message).IsEqualTo(
            "Advanced 2 time(s) by 00:00:01, 00:00:02 in total (clock now 2026-01-01T00:00:02.0000000+00:00): the last advance fired 1 one-shot timer(s), but only 0 timer(s) were armed (created with a due time, or re-armed with Change; moving a pending timer is not an arm) before the wait was canceled. A loop that ends after its timer fires arms no new one; for a periodic timer use AdvanceUntilAsync.");
        await Assert.That(exception.CancellationToken).IsEqualTo(settle.Token);
    }

    /// <summary>A token that is already canceled stops the call before the first advance.</summary>
    [Test]
    public async Task AdvanceAndSettleAsync_Times_PreCanceledToken_DoesNotAdvance(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = new ObservableFakeTimeProvider(Start);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var exception = await Assert.That(async () => await time.AdvanceAndSettleAsync(OneSecond, times: 2, cts.Token))
            .ThrowsExactly<OperationCanceledException>();

        await Assert.That(exception!.Message).IsEqualTo(
            "Advanced 0 time(s) by 00:00:01, 00:00:00 in total (clock now 2026-01-01T00:00:00.0000000+00:00), but the token was canceled before the first advance.");
        await Assert.That(time.GetUtcNow()).IsEqualTo(Start);
    }

    /// <summary>A repeat count below one and a negative advance are rejected by name before the clock moves; a step past
    /// the latest time is rejected before that step, and the steps before it stay made.</summary>
    [Test]
    public async Task AdvanceAndSettleAsync_Times_InvalidArguments_Throw(CancellationToken cancellationToken)
    {
        var time = new ObservableFakeTimeProvider(DateTimeOffset.MaxValue - TimeSpan.FromSeconds(1.5));

        var zero = await Assert.That(async () => await time.AdvanceAndSettleAsync(OneSecond, times: 0, cancellationToken))
            .ThrowsExactly<ArgumentOutOfRangeException>();
        var negative = await Assert.That(async () => await time.AdvanceAndSettleAsync(-OneSecond, times: 2, cancellationToken))
            .ThrowsExactly<ArgumentOutOfRangeException>();
        await Assert.That(time.GetUtcNow()).IsEqualTo(DateTimeOffset.MaxValue - TimeSpan.FromSeconds(1.5));

        var overflow = await Assert.That(async () => await time.AdvanceAndSettleAsync(OneSecond, times: 2, cancellationToken))
            .ThrowsExactly<ArgumentOutOfRangeException>();

        await Assert.That(zero!.ParamName).IsEqualTo("times");
        await Assert.That(negative!.ParamName).IsEqualTo("delta");
        await Assert.That(overflow!.ParamName).IsEqualTo("delta");
        await Assert.That(time.GetUtcNow()).IsEqualTo(DateTimeOffset.MaxValue - TimeSpan.FromSeconds(0.5));
    }

    // --- loop shapes under test ---

    /// <summary>A heartbeat loop: one <c>Task.Delay</c> per iteration until <paramref name="stop"/> is canceled.</summary>
    private static async Task DelayLoopAsync(TimeProvider time, TimeSpan delay, Counter iterations, CancellationToken stop)
    {
        try
        {
            while (true)
            {
                await Task.Delay(delay, time, stop).ConfigureAwait(false);
                iterations.Increment();
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Stopped by the test.
        }
    }

    /// <summary>A loop that waits two seconds, one at a time, and then ends.</summary>
    private static async Task TwoIterationsAsync(TimeProvider time, CancellationToken cancellationToken)
    {
        await Task.Delay(OneSecond, time, cancellationToken).ConfigureAwait(false);
        await Task.Delay(OneSecond, time, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A thread-safe counter shared between a loop and the test.</summary>
    private sealed class Counter
    {
        private int _value;

        /// <summary>Gets the current value.</summary>
        public int Value => Volatile.Read(ref _value);

        /// <summary>Adds one.</summary>
        public void Increment() => Interlocked.Increment(ref _value);
    }
}
