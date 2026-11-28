using System.Collections.Concurrent;
using System.IO.Pipes;
using Uix.Daemon.Elements;
using Uix.Daemon.Highlight;
using Uix.Daemon.Picker;
using Uix.Daemon.Rpc;
using Uix.Daemon.Selectors;

namespace Uix.Daemon;

/// <param name="PipeName">Pipe name without the <c>\\.\pipe\</c> prefix.</param>
public sealed record DaemonServerOptions(
    string PipeName,
    string ServerVersion,
    IReadOnlyList<string> Drivers,
    IReadOnlyList<string> Capabilities);

/// <summary>
/// Accepts named-pipe connections (current user only) and serves JSON-RPC (NDJSON) on each.
/// Platform-independent composition root for tests; <see cref="DaemonHost"/> wires the real Windows services.
/// </summary>
public sealed class DaemonServer : IAsyncDisposable
{
    private readonly ConcurrentDictionary<int, ClientSession> _sessions = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly TaskCompletionSource _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _nextSessionId;
    private int _disposed;

    /// <param name="highlight">Overlay for <c>highlight.*</c>; <c>null</c> = invisible (tests that do not care).</param>
    public DaemonServer(
        DaemonServerOptions options, IPickerPlatform platform, IElementService elements, IDaemonLog? log = null, IHighlightPlatform? highlight = null)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        Elements = elements ?? throw new ArgumentNullException(nameof(elements));
        Log = log ?? NullLog.Instance;
        Highlights = new HighlightService(highlight ?? NullHighlightPlatform.Instance, Log);
        Selectors = new SelectorService(elements, Highlights);
        Picker = new PickerService(platform, elements, Log, Selectors);
    }

    public DaemonServerOptions Options { get; }

    public IDaemonLog Log { get; }

    public PickerService Picker { get; }

    public IElementService Elements { get; }

    public HighlightService Highlights { get; }

    public SelectorService Selectors { get; }

    /// <summary>Completes once the first pipe instance accepts connections.</summary>
    public Task Listening => _listening.Task;

    public int ConnectedClients => _sessions.Count;

    /// <summary>Stops the accept loop. With <paramref name="afterResponse"/> the stop is delayed briefly so a pending RPC response is flushed.</summary>
    public void RequestShutdown(bool afterResponse = false)
    {
        if (afterResponse)
        {
            _ = Task.Delay(150).ContinueWith(_ => _shutdown.Cancel(), TaskScheduler.Default);
        }
        else
        {
            _shutdown.Cancel();
        }
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        var ct = linked.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                NamedPipeServerStream pipe;
                try
                {
                    pipe = new NamedPipeServerStream(
                        Options.PipeName,
                        PipeDirection.InOut,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                }
                catch (Exception ex)
                {
                    _listening.TrySetException(ex);
                    throw;
                }

                _listening.TrySetResult();
                try
                {
                    await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    break;
                }

                var session = new ClientSession(Interlocked.Increment(ref _nextSessionId), pipe, this);
                _sessions[session.Id] = session;
                Log.Info($"client #{session.Id} connected");
                _ = session.Completion.ContinueWith(_ => OnSessionEndedAsync(session), CancellationToken.None,
                    TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
                session.Start();
            }
        }
        finally
        {
            await DisposeAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _listening.TrySetCanceled();
        await _shutdown.CancelAsync().ConfigureAwait(false);

        // Picker first: removes hooks/overlay and tells the owner it was cancelled (shutdown).
        Log.Info("shutdown: stopping picker");
        await Picker.DisposeAsync().ConfigureAwait(false);
        await Highlights.DisposeAsync().ConfigureAwait(false);

        foreach (var session in _sessions.Values)
        {
            Log.Info($"shutdown: closing client #{session.Id}");
            await session.DisposeAsync().ConfigureAwait(false);
        }

        Log.Info("shutdown: all clients closed");

        _sessions.Clear();
    }

    private async Task OnSessionEndedAsync(ClientSession session)
    {
        _sessions.TryRemove(session.Id, out _);
        Log.Info($"client #{session.Id} ('{session.ClientName}') disconnected");
        try
        {
            await Picker.OnClientDisconnectedAsync(session).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error($"cleaning up after client #{session.Id} failed: {ex}");
        }
    }
}
