using System.Diagnostics;
using Uix.Platform.Windows.Threading;

namespace Uix.Platform.Windows.Tests;

/// <summary>Isolated worker lanes per target process (S8, ARCHITECTURE §6) with a fake context.</summary>
public sealed class WorkerPoolTests
{
    private static readonly WorkerDispatcherOptions Dispatcher = new(TimeSpan.FromSeconds(5), MaxAbandonedWorkers: 2);

    private static WorkerPool<FakeContext> Pool(int maxLanes = 16, TimeSpan? idle = null, TimeSpan? busy = null) =>
        new(() => new FakeContext(), "pool", new WorkerPoolOptions(Dispatcher, maxLanes, idle, BusyThreshold: busy));

    [Fact]
    public async Task Each_process_and_the_desktop_get_their_own_mta_thread()
    {
        using var pool = Pool();
        var desktop = await pool.InvokeAsync(WorkerLane.Desktop, _ => (Thread.CurrentThread.Name, Thread.CurrentThread.GetApartmentState()));
        var p1 = await pool.InvokeAsync(WorkerLane.ForProcess(100), _ => Thread.CurrentThread.Name);
        var p2 = await pool.InvokeAsync(WorkerLane.ForProcess(200), _ => Thread.CurrentThread.Name);
        var p1Again = await pool.InvokeAsync(WorkerLane.ForProcess(100), _ => Thread.CurrentThread.Name);

        Assert.Equal(("pool.desktop#1", ApartmentState.MTA), desktop);
        Assert.Equal("pool.p100#1", p1);
        Assert.Equal("pool.p200#1", p2);
        Assert.Equal(p1, p1Again);
        Assert.Equal(2, pool.ProcessLaneCount);
        Assert.Equal(WorkerLane.Desktop, WorkerLane.ForProcess(0));
    }

    /// <summary>The point of S8: a hung target blocks only its own lane.</summary>
    [Fact]
    public async Task A_hung_process_does_not_block_other_processes_or_the_desktop()
    {
        using var release = new ManualResetEventSlim();
        using var pool = Pool();
        var hung = pool.InvokeAsync(WorkerLane.ForProcess(100), _ => release.Wait(TimeSpan.FromSeconds(30)), TimeSpan.FromSeconds(10));
        await Task.Delay(50, TestContext.Current.CancellationToken);

        var sw = Stopwatch.StartNew();
        Assert.Equal(2, await pool.InvokeAsync(WorkerLane.ForProcess(200), _ => 2));
        Assert.Equal(0, await pool.InvokeAsync(WorkerLane.Desktop, _ => 0));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"took {sw.Elapsed.TotalMilliseconds:0} ms");
        Assert.False(hung.IsCompleted);

        release.Set();
        Assert.True(await hung);
    }

    [Fact]
    public async Task Optional_work_fails_fast_on_a_busy_or_stuck_lane()
    {
        using var release = new ManualResetEventSlim();
        using var pool = Pool(busy: TimeSpan.FromMilliseconds(100));
        var lane = WorkerLane.ForProcess(100);
        var slow = pool.InvokeAsync(lane, _ => release.Wait(TimeSpan.FromSeconds(30)), TimeSpan.FromSeconds(10));
        await Wait.UntilAsync(() => pool.IsUnresponsive(lane), TimeSpan.FromSeconds(2), "the running call should count as busy");

        var sw = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<TimeoutException>(() => pool.InvokeAsync(lane, _ => 1, failFastIfBusy: true));
        Assert.Contains("not responding", ex.Message);
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(500));

        // Required work still queues behind it.
        var queued = pool.InvokeAsync(lane, _ => 2, TimeSpan.FromSeconds(10));
        release.Set();
        Assert.True(await slow);
        Assert.Equal(2, await queued);
        Assert.False(pool.IsUnresponsive(lane));
    }

    [Fact]
    public async Task Stuck_worker_keeps_the_lane_unresponsive_until_it_returns()
    {
        using var release = new ManualResetEventSlim();
        using var pool = Pool();
        var lane = WorkerLane.ForProcess(100);
        // Warm-up: the worker thread exists, so the stuck job starts long before its deadline even under parallel test load
        // (with a cold lane and 50 ms the deadline sometimes passed before the job ran – then nothing was abandoned).
        await pool.InvokeAsync(lane, _ => 0);
        await Assert.ThrowsAsync<TimeoutException>(() =>
            pool.InvokeAsync(lane, _ => release.Wait(TimeSpan.FromSeconds(30)), TimeSpan.FromMilliseconds(300)));
        Assert.Equal(1, pool.AbandonedWorkers);
        Assert.True(pool.IsUnresponsive(lane));

        // A fresh worker of the same lane serves required work; other lanes never noticed.
        Assert.Equal("pool.p100#2", await pool.InvokeAsync(lane, _ => Thread.CurrentThread.Name));
        Assert.False(pool.IsUnresponsive(WorkerLane.ForProcess(200)));

        release.Set();
        await Wait.UntilAsync(() => pool.AbandonedWorkers == 0, TimeSpan.FromSeconds(5));
        Assert.False(pool.IsUnresponsive(lane));
    }

    [Fact]
    public async Task Idle_lanes_are_closed_and_recreated_on_demand()
    {
        using var pool = Pool(idle: TimeSpan.Zero);
        var closed = new List<string>();
        pool.LaneClosed += closed.Add;
        await pool.InvokeAsync(WorkerLane.ForProcess(100), _ => 0);
        await pool.InvokeAsync(WorkerLane.ForProcess(200), _ => 0);
        await pool.InvokeAsync(WorkerLane.Desktop, _ => 0);

        Assert.Equal(2, pool.CleanupIdle());
        Assert.Equal(0, pool.ProcessLaneCount);
        Assert.Equal(["p100", "p200"], closed.Order());

        // The desktop lane stays; a closed process lane comes back with a fresh worker.
        Assert.Equal("pool.desktop#1", await pool.InvokeAsync(WorkerLane.Desktop, _ => Thread.CurrentThread.Name));
        Assert.Equal("pool.p100#1", await pool.InvokeAsync(WorkerLane.ForProcess(100), _ => Thread.CurrentThread.Name));
        Assert.Equal(1, pool.ProcessLaneCount);
    }

    [Fact]
    public async Task Lanes_whose_context_must_be_kept_alive_are_never_closed()
    {
        // S16: an MSAA apartment that still holds references of registered elements keeps its lane (SPEC-PHASE3 §7).
        var keep = true;
        using var pool = new WorkerPool<FakeContext>(
            () => new FakeContext(), "pool", new WorkerPoolOptions(Dispatcher, IdleTimeout: TimeSpan.Zero), keepAlive: _ => Volatile.Read(ref keep));
        await pool.InvokeAsync(WorkerLane.ForProcess(100), _ => 0);

        Assert.Equal(0, pool.CleanupIdle());
        Assert.True(pool.HasLane(WorkerLane.ForProcess(100)));
        Volatile.Write(ref keep, false);
        Assert.Equal(1, pool.CleanupIdle());
        Assert.False(pool.HasLane(WorkerLane.ForProcess(100)));
    }

    [Fact]
    public async Task Sta_pools_run_every_lane_on_an_sta_thread_and_create_the_desktop_lane_on_demand()
    {
        using var pool = new WorkerPool<FakeContext>(
            () => new FakeContext(), "sta", new WorkerPoolOptions(Dispatcher, Apartment: ApartmentState.STA, LazyDesktopLane: true));
        Assert.False(pool.HasLane(WorkerLane.Desktop)); // nothing starts before the first call
        Assert.Equal(ApartmentState.STA, await pool.InvokeAsync(WorkerLane.ForProcess(100), _ => Thread.CurrentThread.GetApartmentState()));
        Assert.False(pool.HasLane(WorkerLane.Desktop));
        Assert.Equal(ApartmentState.STA, await pool.InvokeAsync(WorkerLane.Desktop, _ => Thread.CurrentThread.GetApartmentState()));
        Assert.True(pool.HasLane(WorkerLane.Desktop));
    }

    /// <summary>By default (UIA) the desktop lane starts with the pool, as before S16; only MSAA creates it on demand.</summary>
    [Fact]
    public async Task The_desktop_lane_starts_with_the_pool_unless_it_is_lazy()
    {
        using var pool = Pool();
        Assert.True(pool.HasLane(WorkerLane.Desktop));
        Assert.Equal(ApartmentState.MTA, await pool.InvokeAsync(WorkerLane.Desktop, _ => Thread.CurrentThread.GetApartmentState()));
    }

    [Fact]
    public async Task Busy_and_stuck_lanes_are_never_closed()
    {
        using var release = new ManualResetEventSlim();
        using var stuck = new ManualResetEventSlim();
        using var pool = Pool(idle: TimeSpan.Zero);
        var running = pool.InvokeAsync(WorkerLane.ForProcess(100), _ => release.Wait(TimeSpan.FromSeconds(30)), TimeSpan.FromSeconds(10));
        await Assert.ThrowsAsync<TimeoutException>(() =>
            pool.InvokeAsync(WorkerLane.ForProcess(200), _ => stuck.Wait(TimeSpan.FromSeconds(30)), TimeSpan.FromMilliseconds(50)));

        Assert.Equal(0, pool.CleanupIdle());
        Assert.Equal(2, pool.ProcessLaneCount);

        release.Set();
        stuck.Set();
        await running;
        await Wait.UntilAsync(() => pool.AbandonedWorkers == 0, TimeSpan.FromSeconds(5));
        Assert.Equal(2, pool.CleanupIdle());
    }

    [Fact]
    public async Task At_the_cap_the_least_recently_used_idle_lane_is_replaced()
    {
        using var pool = Pool(maxLanes: 2);
        await pool.InvokeAsync(WorkerLane.ForProcess(1), _ => 0);
        await Task.Delay(20, TestContext.Current.CancellationToken);
        await pool.InvokeAsync(WorkerLane.ForProcess(2), _ => 0);

        Assert.Equal("pool.p3#1", await pool.InvokeAsync(WorkerLane.ForProcess(3), _ => Thread.CurrentThread.Name));
        Assert.Equal(2, pool.ProcessLaneCount);
        Assert.False(pool.OverflowInUse);
        Assert.Equal("pool.p2#1", await pool.InvokeAsync(WorkerLane.ForProcess(2), _ => Thread.CurrentThread.Name)); // p1 was evicted
    }

    [Fact]
    public async Task When_all_lanes_are_busy_at_the_cap_work_shares_the_overflow_lane()
    {
        using var release = new ManualResetEventSlim();
        using var pool = Pool(maxLanes: 1);
        var busy = pool.InvokeAsync(WorkerLane.ForProcess(1), _ => release.Wait(TimeSpan.FromSeconds(30)), TimeSpan.FromSeconds(10));

        Assert.Equal("pool.overflow#1", await pool.InvokeAsync(WorkerLane.ForProcess(2), _ => Thread.CurrentThread.Name));
        Assert.Equal("pool.overflow#1", await pool.InvokeAsync(WorkerLane.ForProcess(3), _ => Thread.CurrentThread.Name));
        Assert.Equal(1, pool.ProcessLaneCount);
        Assert.True(pool.OverflowInUse);

        release.Set();
        await busy;
    }

    /// <summary>
    /// Review S8: a hung call whose caller cancelled (no timeout, so no abandon) must not keep the lane stuck for good:
    /// the next call that times out while queued behind it abandons the worker, and the lane is never closed meanwhile.
    /// </summary>
    [Fact]
    public async Task A_cancelled_hung_call_is_abandoned_by_the_next_timed_out_call()
    {
        using var release = new ManualResetEventSlim();
        using var pool = new WorkerPool<FakeContext>(() => new FakeContext(), "pool",
            new WorkerPoolOptions(new WorkerDispatcherOptions(TimeSpan.FromMilliseconds(200), MaxAbandonedWorkers: 2), IdleTimeout: TimeSpan.Zero));
        var lane = WorkerLane.ForProcess(100);
        using var cts = new CancellationTokenSource();
        var hung = pool.InvokeAsync(lane, _ => release.Wait(TimeSpan.FromSeconds(30)), TimeSpan.FromSeconds(30), cts.Token);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hung);

        Assert.Equal(0, pool.CleanupIdle()); // the call is still running: not idle
        await Task.Delay(250, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<TimeoutException>(() => pool.InvokeAsync(lane, _ => 1, TimeSpan.FromMilliseconds(100)));
        Assert.Equal(1, pool.AbandonedWorkers);
        Assert.Equal("pool.p100#2", await pool.InvokeAsync(lane, _ => Thread.CurrentThread.Name));

        release.Set();
        await Wait.UntilAsync(() => pool.AbandonedWorkers == 0, TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// S21b (MSAA actions on their STA lane): a dispatched call that does not return in time is <c>dispatched</c>; its worker is
    /// abandoned and a fresh worker serves the lane, so the same process stays reachable while a modal dialog blocks the old one.
    /// </summary>
    [Fact]
    public async Task A_late_action_return_is_dispatched_and_the_lane_goes_on_with_a_fresh_worker()
    {
        using var release = new ManualResetEventSlim();
        using var pool = Pool();
        var lane = WorkerLane.ForProcess(100);
        Assert.Equal("pool.p100#1", await pool.InvokeAsync(lane, _ => Thread.CurrentThread.Name));

        var sw = Stopwatch.StartNew();
        var late = await pool.InvokeActionAsync(
            lane, (_, gate) =>
            {
                gate.Begin();
                release.Wait(TimeSpan.FromSeconds(30));
                return 1;
            },
            TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        Assert.Equal((true, false), (late.Dispatched, late.Completed));
        Assert.InRange(sw.Elapsed, TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(2));
        Assert.Equal(1, pool.AbandonedWorkers);
        Assert.Equal("pool.p100#2", await pool.InvokeAsync(lane, _ => Thread.CurrentThread.Name, TimeSpan.FromSeconds(1)));

        // In time: completed with the result, no worker abandoned.
        var quick = await pool.InvokeActionAsync(
            lane, (_, gate) =>
            {
                gate.Dispatch(() => { });
                return 2;
            },
            TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        Assert.Equal((false, true, 2), (quick.Dispatched, quick.Completed, quick.Result));
        Assert.Equal(1, pool.AbandonedWorkers);

        release.Set();
        await Wait.UntilAsync(() => pool.AbandonedWorkers == 0, TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// Review S21b (3): once the dispatch returned, a timeout in the verification (e.g. the Java bridge abandoned the job) means
    /// "executed, unverified" – never a Timeout, which would invite a second execution (invariant 17).
    /// </summary>
    [Fact]
    public async Task A_timeout_after_the_dispatch_returned_is_executed_and_unverified()
    {
        using var pool = Pool();
        var dispatched = 0;
        var outcome = await pool.InvokeActionAsync<int>(
            WorkerLane.ForProcess(100), (_, gate) =>
            {
                gate.Dispatch(() => Interlocked.Increment(ref dispatched));
                throw new TimeoutException("verification ran out of time");
            },
            TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        Assert.Equal((false, false), (outcome.Dispatched, outcome.Completed));
        Assert.Equal(1, dispatched);

        // Before the dispatch, a timeout stays an error (nothing happened).
        await Assert.ThrowsAsync<TimeoutException>(() => pool.InvokeActionAsync<int>(
            WorkerLane.ForProcess(100), (_, _) => throw new TimeoutException("not ready"),
            TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Disposed_pool_rejects_work()
    {
        var pool = Pool();
        await pool.InvokeAsync(WorkerLane.ForProcess(5), _ => 0);
        pool.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => pool.InvokeAsync(WorkerLane.Desktop, _ => 1));
    }

    private sealed class FakeContext : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
