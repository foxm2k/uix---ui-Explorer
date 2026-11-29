using Uix.Client;

namespace Uix.Mcp;

/// <summary>
/// The one daemon connection of <c>uix mcp</c> (SPEC §7.1, AK-M2), opened on the first tool call (with auto-start) rather
/// than at startup, so <c>initialize</c>/<c>tools/list</c> never wait for a daemon.
/// <list type="bullet">
/// <item>A lost connection (daemon stopped or crashed) is reported as <see cref="DaemonLostException"/> to the calls that were
/// running when it broke, or – if none was – to the next call. A new daemon numbers its elements from <c>e:1</c> again, so
/// an id from before could silently name another element – the agent has to know.</item>
/// <item>After that report the next call connects again (and starts a daemon if none runs).</item>
/// <item><see cref="Abort"/> closes the pipe at once, without waiting for a connect or call in progress (stdin EOF): pending
/// calls then fail with a lost connection instead of waiting for a daemon that may never answer.</item>
/// </list>
/// </summary>
internal sealed class DaemonGateway : IAsyncDisposable
{
    private readonly UixClientOptions _options;
    private readonly McpLog _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Lock _state = new();
    private DaemonSession? _current;
    private int _sessions;
    private bool _aborted;

    public DaemonGateway(UixClientOptions options, McpLog log)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>Returns the live session, connecting (and auto-starting the daemon) if there is none.</summary>
    /// <exception cref="DaemonLostException">The previous connection broke and nobody was told yet.</exception>
    /// <exception cref="DaemonNotRunningException">No daemon could be reached or started.</exception>
    public async Task<DaemonSession> AcquireAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var ct = linked.Token;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            DaemonSession? broken;
            lock (_state)
            {
                ObjectDisposedException.ThrowIf(_aborted, this);
                if (_current is { } live && !live.Client.Completion.IsCompleted)
                {
                    return live;
                }

                broken = _current;
                _current = null;
            }

            if (broken is not null)
            {
                await broken.Client.DisposeAsync().ConfigureAwait(false);
                if (broken.TryReportLoss())
                {
                    throw new DaemonLostException();
                }
            }

            var client = await ConnectAsync(ct).ConfigureAwait(false);
            var session = new DaemonSession(client, Interlocked.Increment(ref _sessions));
            var accepted = false;
            lock (_state)
            {
                if (!_aborted)
                {
                    _current = session;
                    accepted = true;
                }
            }

            if (!accepted)
            {
                await client.DisposeAsync().ConfigureAwait(false);
                throw new OperationCanceledException(ct);
            }

            _log.Info($"connected to daemon {client.Server.ServerVersion} (protocol {client.Server.ProtocolVersion}" +
                      (client.DaemonWasStarted ? ", started by uix mcp)" : ")"));
            _ = client.Completion.ContinueWith(
                _ =>
                {
                    if (!Volatile.Read(ref _aborted))
                    {
                        _log.Warn("connection to the daemon was lost");
                    }
                },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return session;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Closes the pipe now (the daemon then cancels this client's picker and requests, invariant 4a) and cancels a connect in
    /// progress. Never waits for the gate, so it works while a call or connect hangs. Idempotent.
    /// </summary>
    public void Abort()
    {
        DaemonSession? current;
        lock (_state)
        {
            if (_aborted)
            {
                return;
            }

            _aborted = true;
            current = _current;
            _current = null;
        }

        _lifetime.Cancel();
        if (current is not null)
        {
            _ = current.Client.DisposeAsync().AsTask();
        }
    }

    public ValueTask DisposeAsync()
    {
        Abort();
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// <see cref="UixClient.ConnectAsync"/> bounded by <paramref name="ct"/> also while <c>system.hello</c> waits for a daemon
    /// that never answers (StreamJsonRpc keeps waiting for a response after a cancellation); a client that connects late is
    /// disposed.
    /// </summary>
    private async Task<UixClient> ConnectAsync(CancellationToken ct)
    {
        var connect = UixClient.ConnectAsync(_options, ct);
        try
        {
            return await connect.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _ = connect.ContinueWith(
                static t => t.Result.DisposeAsync().AsTask(),
                CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            throw;
        }
    }
}

/// <summary>One connection to the daemon; <see cref="Number"/> counts connections of this <c>uix mcp</c> process.</summary>
internal sealed class DaemonSession(UixClient client, int number)
{
    private int _lossReported;

    public UixClient Client { get; } = client;

    public int Number { get; } = number;

    /// <summary>Marks the loss as reported; true for the first caller only.</summary>
    public bool TryReportLoss() => Interlocked.Exchange(ref _lossReported, 1) == 0;
}

/// <summary>The daemon connection broke (daemon stopped or crashed).</summary>
internal sealed class DaemonLostException() : Exception(
    "The Uix daemon has stopped (connection lost). elementIds and highlightIds from earlier calls are no longer valid – " +
    "a new daemon numbers its elements from e:1 again, so look elements up again. The next call starts a new daemon.");
