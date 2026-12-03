namespace Uix.Platform.Windows.Threading;

/// <summary>Too many earlier actions still block their worker threads (e.g. behind modal dialogs).</summary>
public sealed class ActionWorkersBusyException(int outstanding)
    : Exception($"{outstanding} earlier actions have not returned yet (modal dialogs?); close them before the next action.")
{
    public int Outstanding { get; } = outstanding;
}

/// <summary>
/// Handed to an action's work: marks where the target changes. Before <see cref="Begin"/> the work only prepares (finds patterns,
/// items); if the caller gave up meanwhile (timeout, cancellation), <see cref="Begin"/> throws and nothing is dispatched.
/// </summary>
public sealed class DispatchGate
{
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _begun = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _returned = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _abandoned;

    internal Task Begun => _begun.Task;

    internal Task Returned => _returned.Task;

    public bool HasBegun => _begun.Task.IsCompleted;

    /// <summary>From now on the action changes the target (no abandoning any more).</summary>
    /// <exception cref="OperationCanceledException">The caller gave up before the dispatch.</exception>
    public void Begin()
    {
        lock (_gate)
        {
            if (_abandoned)
            {
                throw new OperationCanceledException("The action was abandoned before its dispatch.");
            }

            _begun.TrySetResult();
        }
    }

    /// <summary>The dispatching call(s) returned; what follows is verification.</summary>
    public void End() => _returned.TrySetResult();

    /// <summary>Runs <paramref name="call"/> as the whole dispatch (<see cref="Begin"/>, call, <see cref="End"/>).</summary>
    public void Dispatch(Action call)
    {
        ArgumentNullException.ThrowIfNull(call);
        Begin();
        try
        {
            call();
        }
        finally
        {
            End();
        }
    }

    /// <returns><c>false</c> if the dispatch already began (then it runs to its end).</returns>
    internal bool TryAbandon()
    {
        lock (_gate)
        {
            if (_begun.Task.IsCompleted)
            {
                return false;
            }

            _abandoned = true;
            return true;
        }
    }
}

/// <param name="Dispatched">The dispatching call did not return within the return deadline; the worker still runs.</param>
/// <param name="Completed">The work (including its verification) finished in time; <see cref="Result"/> is set.</param>
public sealed record ActionWorkerOutcome<T>(bool Dispatched, bool Completed, T? Result);

/// <summary>
/// One thread per action (SPEC-PHASE4 §6.1): semantic UIA actions run on an own MTA thread, the MSAA default action of WinForms
/// controls on an own STA thread – never on a UIA lane, so an <c>Invoke</c> that opens a modal dialog blocks only its own thread
/// (probe P2). If the dispatching call does not return within <see cref="ReturnDeadline"/>, the caller gets
/// <c>Dispatched = true</c> and the thread runs on until the call returns; at most <see cref="MaxOutstanding"/> such threads exist.
/// </summary>
public sealed class ActionWorkers(int maxOutstanding = 4, TimeSpan? returnDeadline = null, TimeSpan? verifyDeadline = null)
{
    private int _outstanding;

    public int MaxOutstanding { get; } = maxOutstanding;

    /// <summary>How long a dispatching call may take before the action counts as dispatched (1 s).</summary>
    public TimeSpan ReturnDeadline { get; } = returnDeadline ?? TimeSpan.FromSeconds(1);

    /// <summary>How long verification after a returned dispatch may take before the result is reported without it.</summary>
    public TimeSpan VerifyDeadline { get; } = verifyDeadline ?? TimeSpan.FromSeconds(2);

    /// <summary>Worker threads that have not finished yet (running or blocked).</summary>
    public int Outstanding => Volatile.Read(ref _outstanding);

    /// <param name="prepareTimeout">Longest time until the work begins its dispatch; then it is abandoned (→ <see cref="TimeoutException"/>).</param>
    /// <exception cref="ActionWorkersBusyException">Too many earlier actions are still blocked.</exception>
    /// <exception cref="TimeoutException">The preparation did not reach the dispatch in time (nothing was dispatched).</exception>
    /// <exception cref="OperationCanceledException">Cancelled before the dispatch (nothing was dispatched).</exception>
    public async Task<ActionWorkerOutcome<T>> RunAsync<T>(
        ApartmentState apartment, string name, Func<DispatchGate, T> work, TimeSpan prepareTimeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (Interlocked.Increment(ref _outstanding) > MaxOutstanding)
        {
            var count = Interlocked.Decrement(ref _outstanding);
            throw new ActionWorkersBusyException(count);
        }

        var gate = new DispatchGate();
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                done.TrySetResult(work(gate));
            }
            catch (Exception ex)
            {
                done.TrySetException(ex);
            }
            finally
            {
                gate.End();
                Interlocked.Decrement(ref _outstanding);
            }
        })
        {
            IsBackground = true,
            Name = name,
        };
        thread.SetApartmentState(apartment);
        try
        {
            thread.Start();
        }
        catch
        {
            Interlocked.Decrement(ref _outstanding);
            throw;
        }

        // 1) Until the dispatch begins (or the work ends before it): bounded, cancellable – giving up here dispatches nothing.
        using (var prepare = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            prepare.CancelAfter(prepareTimeout);
            try
            {
                await Task.WhenAny(gate.Begun, done.Task).WaitAsync(prepare.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (gate.TryAbandon())
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException("The target did not get ready for the action in time (the application may be hung).");
            }
            catch (OperationCanceledException)
            {
                // The dispatch began in the same moment: it runs to its end like any other.
            }
        }

        if (done.Task.IsCompleted && !gate.HasBegun)
        {
            return new ActionWorkerOutcome<T>(false, true, await done.Task.ConfigureAwait(false)); // failed or finished before a dispatch
        }

        // 2) The dispatch began: it is not cancelled any more (invariant 17). Late return = dispatched (TargetBusy).
        var returned = await Task.WhenAny(gate.Returned, Task.Delay(ReturnDeadline, CancellationToken.None)).ConfigureAwait(false);
        if (returned != gate.Returned)
        {
            ObserveLater(done.Task);
            return new ActionWorkerOutcome<T>(true, false, default);
        }

        // 3) Verification after the dispatch.
        var finished = await Task.WhenAny(done.Task, Task.Delay(VerifyDeadline, CancellationToken.None)).ConfigureAwait(false);
        if (finished != done.Task)
        {
            ObserveLater(done.Task);
            return new ActionWorkerOutcome<T>(false, false, default);
        }

        return new ActionWorkerOutcome<T>(false, true, await done.Task.ConfigureAwait(false));
    }

    private static void ObserveLater(Task task) => task.ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
}
