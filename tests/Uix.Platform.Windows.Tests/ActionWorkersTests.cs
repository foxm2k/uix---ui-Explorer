using Uix.Platform.Windows.Threading;

namespace Uix.Platform.Windows.Tests;

/// <summary>
/// The action threads (SPEC-PHASE4 §5.8, D2): waiting ends before the dispatch (nothing dispatched), a dispatch is never cancelled,
/// a call that does not return in time means <c>dispatched</c>, and blocked threads are bounded.
/// </summary>
public sealed class ActionWorkersTests
{
    private static readonly TimeSpan Prepare = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task A_returning_dispatch_completes_with_its_result()
    {
        var workers = new ActionWorkers();
        var apartment = ApartmentState.Unknown;
        var outcome = await workers.RunAsync(ApartmentState.MTA, "test", gate =>
        {
            apartment = Thread.CurrentThread.GetApartmentState();
            gate.Dispatch(() => { });
            return 42;
        }, Prepare, TestContext.Current.CancellationToken);

        Assert.Equal(new ActionWorkerOutcome<int>(false, true, 42), outcome);
        Assert.Equal(ApartmentState.MTA, apartment);
        await Wait.UntilAsync(() => workers.Outstanding == 0);
    }

    [Fact]
    public async Task Sta_threads_are_single_threaded_apartments()
    {
        var outcome = await new ActionWorkers().RunAsync(ApartmentState.STA, "sta", _ => Thread.CurrentThread.GetApartmentState(), Prepare,
            TestContext.Current.CancellationToken);
        Assert.Equal(ApartmentState.STA, outcome.Result);
    }

    [Fact]
    public async Task A_blocking_dispatch_is_reported_as_dispatched_after_the_return_deadline()
    {
        using var release = new ManualResetEventSlim();
        var workers = new ActionWorkers(returnDeadline: TimeSpan.FromMilliseconds(200));
        var started = DateTime.UtcNow;
        var outcome = await workers.RunAsync(ApartmentState.MTA, "block", gate =>
        {
            gate.Dispatch(() => release.Wait(TimeSpan.FromSeconds(10)));
            return 1;
        }, Prepare, TestContext.Current.CancellationToken);

        Assert.True(outcome.Dispatched);
        Assert.False(outcome.Completed);
        Assert.InRange(DateTime.UtcNow - started, TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(5));
        Assert.Equal(1, workers.Outstanding); // still blocked in the target
        release.Set();
        await Wait.UntilAsync(() => workers.Outstanding == 0);
    }

    [Fact]
    public async Task Cancelling_after_the_dispatch_began_does_not_cancel_it()
    {
        using var cts = new CancellationTokenSource();
        using var inside = new ManualResetEventSlim();
        var task = new ActionWorkers().RunAsync(ApartmentState.MTA, "late-cancel", gate =>
        {
            gate.Dispatch(() =>
            {
                inside.Set();
                Thread.Sleep(150);
            });
            return "done";
        }, Prepare, cts.Token);

        inside.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await cts.CancelAsync();
        var outcome = await task;
        Assert.Equal(new ActionWorkerOutcome<string>(false, true, "done"), outcome);
    }

    [Fact]
    public async Task A_preparation_that_never_reaches_the_dispatch_times_out_and_dispatches_nothing()
    {
        using var release = new ManualResetEventSlim();
        var dispatched = false;
        var workers = new ActionWorkers();
        await Assert.ThrowsAsync<TimeoutException>(() => workers.RunAsync(ApartmentState.MTA, "hung-prepare", gate =>
        {
            release.Wait(TimeSpan.FromSeconds(10)); // e.g. reading a pattern of a hung application
            gate.Dispatch(() => dispatched = true);
            return 0;
        }, TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken));

        release.Set();
        await Wait.UntilAsync(() => workers.Outstanding == 0);
        Assert.False(dispatched); // Begin() refused: the caller had given up
    }

    [Fact]
    public async Task Cancelling_before_the_dispatch_throws_cancellation_and_dispatches_nothing()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        using var release = new ManualResetEventSlim();
        var dispatched = false;
        var workers = new ActionWorkers();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => workers.RunAsync(ApartmentState.MTA, "cancel", gate =>
        {
            release.Wait(TimeSpan.FromSeconds(10));
            gate.Dispatch(() => dispatched = true);
            return 0;
        }, Prepare, cts.Token));

        release.Set();
        await Wait.UntilAsync(() => workers.Outstanding == 0);
        Assert.False(dispatched);
    }

    [Fact]
    public async Task Failures_before_and_after_the_dispatch_surface()
    {
        var workers = new ActionWorkers();
        await Assert.ThrowsAsync<InvalidOperationException>(() => workers.RunAsync<int>(ApartmentState.MTA, "fail", _ =>
            throw new InvalidOperationException("not supported"), Prepare, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => workers.RunAsync<int>(ApartmentState.MTA, "fail-after", gate =>
        {
            gate.Dispatch(() => { });
            throw new ArgumentException("verify failed");
        }, Prepare, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Blocked_threads_are_bounded()
    {
        using var release = new ManualResetEventSlim();
        var workers = new ActionWorkers(maxOutstanding: 2, returnDeadline: TimeSpan.FromMilliseconds(50));
        for (var i = 0; i < 2; i++)
        {
            var outcome = await workers.RunAsync(ApartmentState.MTA, "block", gate =>
            {
                gate.Dispatch(() => release.Wait(TimeSpan.FromSeconds(10)));
                return 0;
            }, Prepare, TestContext.Current.CancellationToken);
            Assert.True(outcome.Dispatched);
        }

        var busy = await Assert.ThrowsAsync<ActionWorkersBusyException>(() =>
            workers.RunAsync(ApartmentState.MTA, "third", _ => 0, Prepare, TestContext.Current.CancellationToken));
        Assert.Equal(2, busy.Outstanding);
        release.Set();
        await Wait.UntilAsync(() => workers.Outstanding == 0);
        Assert.Equal(0, (await workers.RunAsync(ApartmentState.MTA, "again", _ => 0, Prepare, TestContext.Current.CancellationToken)).Result);
    }

    private static class Wait
    {
        public static async Task UntilAsync(Func<bool> condition)
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (!condition())
            {
                Assert.True(DateTime.UtcNow < deadline, "condition not reached in 10 s");
                await Task.Delay(10);
            }
        }
    }
}
