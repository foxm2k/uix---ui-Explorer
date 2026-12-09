using Uix.Platform.Windows.Threading;

namespace Uix.Platform.Windows.Tests;

public class WorkerDispatcherTests
{
    private static readonly WorkerDispatcherOptions Fast = new(TimeSpan.FromSeconds(5), MaxAbandonedWorkers: 2);

    [Fact]
    public async Task Work_runs_on_a_dedicated_thread_with_the_requested_apartment()
    {
        using var dispatcher = new WorkerDispatcher<FakeContext>(() => new FakeContext(), "worker", ApartmentState.MTA, Fast);
        var (name, apartment, workerThread) = await dispatcher.InvokeAsync(_ =>
            (Thread.CurrentThread.Name, Thread.CurrentThread.GetApartmentState(), Environment.CurrentManagedThreadId));

        Assert.StartsWith("worker#", name);
        Assert.Equal(ApartmentState.MTA, apartment);
        Assert.NotEqual(Environment.CurrentManagedThreadId, workerThread);
    }

    [Fact]
    public async Task Sta_workers_pump_window_messages_while_they_wait_for_work()
    {
        // S16: COM objects of an STA are served through its message queue; an idle STA worker must keep dispatching.
        using var dispatcher = new WorkerDispatcher<FakeContext>(() => new FakeContext(), "sta", ApartmentState.STA, Fast);
        var (control, worker, apartment) = await dispatcher.InvokeAsync(context =>
        {
            var c = new Control();
            c.CreateControl();
            Assert.NotEqual(0, c.Handle);
            return (c, Environment.CurrentManagedThreadId, Thread.CurrentThread.GetApartmentState());
        });
        Assert.Equal(ApartmentState.STA, apartment);

        var ran = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        control.BeginInvoke(() => ran.TrySetResult(Environment.CurrentManagedThreadId)); // a posted window message, no work item
        Assert.Equal(worker, await ran.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        // Work items still run, and a WM_QUIT does not end the worker (its lifetime is its queue).
        await dispatcher.InvokeAsync(_ =>
        {
            Application.ExitThread();
            return 0;
        });
        Assert.Equal(worker, await dispatcher.InvokeAsync(_ => Environment.CurrentManagedThreadId));
        await dispatcher.InvokeAsync(_ =>
        {
            control.Dispose();
            return 0;
        });
    }

    [Fact]
    public async Task Context_is_created_once_per_worker_and_calls_are_serialised()
    {
        var created = 0;
        using var dispatcher = new WorkerDispatcher<FakeContext>(
            () =>
            {
                Interlocked.Increment(ref created);
                return new FakeContext();
            },
            "worker", ApartmentState.MTA, Fast);

        var concurrent = 0;
        var maxConcurrent = 0;
        var tasks = Enumerable.Range(0, 20).Select(i => dispatcher.InvokeAsync(_ =>
        {
            var now = Interlocked.Increment(ref concurrent);
            maxConcurrent = Math.Max(maxConcurrent, now);
            Thread.Sleep(2);
            Interlocked.Decrement(ref concurrent);
            return i;
        }));

        Assert.Equal(Enumerable.Range(0, 20), await Task.WhenAll(tasks));
        Assert.Equal(1, maxConcurrent);
        Assert.Equal(1, created);
    }

    [Fact]
    public async Task Exceptions_propagate()
    {
        using var dispatcher = new WorkerDispatcher<FakeContext>(() => new FakeContext(), "worker", ApartmentState.MTA, Fast);
        await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.InvokeAsync<int>(_ => throw new InvalidOperationException()));
        Assert.Equal(1, await dispatcher.InvokeAsync(_ => 1));
    }

    [Fact]
    public async Task A_timeout_thrown_by_the_work_itself_keeps_its_type_and_message_and_the_worker()
    {
        // Regression (S30): the dispatcher replaced it with its own "call timed out", hiding SAP's "session busy".
        using var dispatcher = new WorkerDispatcher<FakeContext>(() => new FakeContext(), "worker", ApartmentState.MTA, Fast);
        var thrown = await Assert.ThrowsAsync<BusyTimeoutException>(() => dispatcher.InvokeAsync<int>(_ => throw new BusyTimeoutException("busy")));
        Assert.Equal("busy", thrown.Message);
        Assert.Equal(0, dispatcher.AbandonedWorkers);
        Assert.Equal(1, await dispatcher.InvokeAsync(_ => 1));
    }

    private sealed class BusyTimeoutException(string message) : TimeoutException(message);

    [Fact]
    public async Task Hung_call_times_out_abandons_the_worker_and_the_next_call_succeeds()
    {
        using var release = new ManualResetEventSlim();
        using var dispatcher = new WorkerDispatcher<FakeContext>(() => new FakeContext(), "worker", ApartmentState.MTA, Fast);
        string? abandoned = null;
        dispatcher.WorkerAbandoned += n => abandoned = n;

        var hung = dispatcher.InvokeAsync(_ => release.Wait(TimeSpan.FromSeconds(30)), TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAsync<TimeoutException>(() => hung);
        Assert.Equal(1, dispatcher.AbandonedWorkers);
        Assert.Equal("worker#1", abandoned);

        var next = await dispatcher.InvokeAsync(_ => Thread.CurrentThread.Name);
        Assert.Equal("worker#2", next);

        release.Set();
        await WaitUntil(() => dispatcher.AbandonedWorkers == 0);
    }

    [Fact]
    public async Task Wait_for_exit_also_joins_abandoned_workers_once_their_call_returns()
    {
        // S31 hardening of the exit spin: a worker stuck in a call (UI Automation into a hung app) must not be left running until the
        // process exits; once its call returns (the test ended the app), disposing joins it and it releases its context itself.
        using var release = new ManualResetEventSlim();
        var disposedOn = new System.Collections.Concurrent.ConcurrentBag<string?>();
        var dispatcher = new WorkerDispatcher<RecordingContext>(() => new RecordingContext(disposedOn), "worker", ApartmentState.MTA, Fast);
        await Assert.ThrowsAsync<TimeoutException>(() => dispatcher.InvokeAsync(_ => release.Wait(TimeSpan.FromSeconds(30)), TimeSpan.FromMilliseconds(100)));
        Assert.Equal(1, dispatcher.AbandonedWorkers);

        dispatcher.Dispose(TimeSpan.Zero);
        Assert.False(dispatcher.WaitForExit(TimeSpan.FromMilliseconds(200)), "the stuck worker cannot have ended yet");

        release.Set();
        Assert.True(dispatcher.WaitForExit(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, dispatcher.AbandonedWorkers);
        Assert.Contains("worker#1", disposedOn); // the abandoned worker released its own context on its own thread
        Assert.Contains("worker#2", disposedOn);
    }

    private sealed class RecordingContext(System.Collections.Concurrent.ConcurrentBag<string?> disposedOn) : IDisposable
    {
        public void Dispose() => disposedOn.Add(Thread.CurrentThread.Name);
    }

    [Fact]
    public async Task Work_queued_behind_a_hung_call_moves_to_the_new_worker()
    {
        using var release = new ManualResetEventSlim();
        using var dispatcher = new WorkerDispatcher<FakeContext>(() => new FakeContext(), "worker", ApartmentState.MTA, Fast);

        var hung = dispatcher.InvokeAsync(_ => release.Wait(TimeSpan.FromSeconds(30)), TimeSpan.FromMilliseconds(150));
        var queued = dispatcher.InvokeAsync(_ => Thread.CurrentThread.Name, TimeSpan.FromSeconds(5));

        await Assert.ThrowsAsync<TimeoutException>(() => hung);
        Assert.Equal("worker#2", await queued);
        release.Set();
    }

    [Fact]
    public async Task Queued_call_that_times_out_never_runs_and_does_not_abandon_the_worker()
    {
        using var release = new ManualResetEventSlim();
        using var dispatcher = new WorkerDispatcher<FakeContext>(() => new FakeContext(), "worker", ApartmentState.MTA, Fast);

        var slow = dispatcher.InvokeAsync(_ => release.Wait(TimeSpan.FromSeconds(30)), TimeSpan.FromSeconds(10));
        var ran = false;
        var queued = dispatcher.InvokeAsync(_ => ran = true, TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAsync<TimeoutException>(() => queued);
        Assert.Equal(0, dispatcher.AbandonedWorkers);
        release.Set();
        Assert.True(await slow);
        await dispatcher.InvokeAsync(_ => { }); // drain
        Assert.False(ran);
    }

    [Fact]
    public async Task Fails_fast_when_too_many_workers_are_stuck()
    {
        using var release = new ManualResetEventSlim();
        using var dispatcher = new WorkerDispatcher<FakeContext>(() => new FakeContext(), "worker", ApartmentState.MTA, Fast);

        for (var i = 0; i < Fast.MaxAbandonedWorkers; i++)
        {
            await Assert.ThrowsAsync<TimeoutException>(() =>
                dispatcher.InvokeAsync(_ => release.Wait(TimeSpan.FromSeconds(30)), TimeSpan.FromMilliseconds(50)));
        }

        var ex = await Assert.ThrowsAsync<TimeoutException>(() => dispatcher.InvokeAsync(_ => 1));
        Assert.Contains("unresponsive", ex.Message);

        release.Set();
        await WaitUntil(() => dispatcher.AbandonedWorkers == 0);
        Assert.Equal(1, await dispatcher.InvokeAsync(_ => 1));
    }

    [Fact]
    public async Task Cancelled_before_start_never_runs()
    {
        using var release = new ManualResetEventSlim();
        using var dispatcher = new WorkerDispatcher<FakeContext>(() => new FakeContext(), "worker", ApartmentState.MTA, Fast);
        using var cts = new CancellationTokenSource();

        var blocker = dispatcher.InvokeAsync(_ => release.Wait(TimeSpan.FromSeconds(30)));
        var ran = false;
        var victim = dispatcher.InvokeAsync(_ => ran = true, cancellationToken: cts.Token);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => victim);
        release.Set();
        await blocker;
        await dispatcher.InvokeAsync(_ => { });
        Assert.False(ran);
    }

    [Fact]
    public async Task Context_factory_failure_is_reported_to_callers()
    {
        using var dispatcher = new WorkerDispatcher<FakeContext>(() => throw new NotSupportedException("no uia"), "worker", ApartmentState.MTA, Fast);
        var ex = await Assert.ThrowsAsync<NotSupportedException>(() => dispatcher.InvokeAsync(_ => 1));
        Assert.Equal("no uia", ex.Message);
    }

    [Fact]
    public async Task Disposed_dispatcher_rejects_work()
    {
        var dispatcher = new WorkerDispatcher<FakeContext>(() => new FakeContext(), "worker", ApartmentState.MTA, Fast);
        dispatcher.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => dispatcher.InvokeAsync(_ => 1));
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    private sealed class FakeContext : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
