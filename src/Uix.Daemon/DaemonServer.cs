using System.Collections.Concurrent;
using System.IO.Pipes;
using Uix.Daemon.Actions;
using Uix.Daemon.Elements;
using Uix.Daemon.Events;
using Uix.Daemon.Highlight;
using Uix.Daemon.Picker;
using Uix.Daemon.Recorder;
using Uix.Daemon.Rpc;
using Uix.Daemon.Screenshots;
using Uix.Daemon.Selectors;
using Uix.Daemon.Snapshots;

namespace Uix.Daemon;

/// <param name="PipeName">Pipe name without the <c>\\.\pipe\</c> prefix.</param>
/// <param name="Watch">Timing and limits of <c>tree.watch</c>; <c>null</c> = the defaults of SPEC-PHASE5 §3.</param>
/// <remarks>The drivers of <c>system.hello</c> come from the element service (S14: <c>drivers</c> + <c>driverStatus</c>).</remarks>
public sealed record DaemonServerOptions(
    string PipeName,
    string ServerVersion,
    IReadOnlyList<string> Capabilities,
    TreeWatchOptions? Watch = null);

/// <summary>
/// Accepts named-pipe connections (current user only) and serves JSON-RPC (NDJSON) on each.
/// Platform-independent composition root for tests; <see cref="DaemonHost"/> wires the real Windows services.
/// </summary>
public sealed class DaemonServer : IAsyncDisposable
{
    private readonly ConcurrentDictionary<int, ClientSession> _sessions = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly TaskCompletionSource _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _acceptStopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _disposeGate = new();
    private Task? _disposal;
    private int _nextSessionId;
    private int _running;

    /// <param name="highlight">Overlay for <c>highlight.*</c>; <c>null</c> = invisible (tests that do not care).</param>
    /// <param name="capture">Screen for <c>element.screenshot</c>; <c>null</c> = none (every capture is <c>NotCapturable</c>).</param>
    /// <param name="actions">Action policy and its parts (SPEC-PHASE4); <c>null</c> = read-only, the default.</param>
    public DaemonServer(
        DaemonServerOptions options, IPickerPlatform platform, IElementService elements, IDaemonLog? log = null, IHighlightPlatform? highlight = null,
        IScreenCapturePlatform? capture = null, ActionComposition? actions = null, IRecorderPlatform? recorder = null)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        Elements = elements ?? throw new ArgumentNullException(nameof(elements));
        Log = log ?? NullLog.Instance;
        Highlights = new HighlightService(highlight ?? NullHighlightPlatform.Instance, Log);
        Selectors = new SelectorService(elements, Highlights);
        Exclusion = new InputExclusion();
        Picker = new PickerService(platform, elements, Log, Selectors) { Exclusion = Exclusion };
        Screenshots = new ScreenshotService(elements, capture ?? NullScreenCapturePlatform.Instance);
        Snapshots = new SnapshotService(elements, Selectors, Screenshots);
        var composition = actions ?? ActionComposition.ReadOnly;
        ActionPlatform = composition.Platform;
        Actions = new ActionService(composition, elements, Log, pickerActive: () => Picker.IsActive) { Exclusion = Exclusion };
        Recorder = new RecorderService(
            recorder ?? NullRecorderPlatform.Instance, elements, new RecorderTargets(elements, composition.Platform, composition.Drivers), Exclusion, Log, Selectors);
        Watches = new TreeWatchService(elements, Log, pickerActive: () => Picker.IsActive, options.Watch);
        if (Actions.Policy.Enabled)
        {
            Log.Warn($"actions ENABLED {Actions.Policy.DescribeScope()}; audit {Actions.Audit.Path}");
            foreach (var warning in Actions.Policy.StartWarnings)
            {
                Log.Warn(warning);
            }
        }
    }

    /// <summary><c>page.snapshot</c>, <c>page.annotatedScreenshot</c> (SPEC-PHASE5 §5).</summary>
    public SnapshotService Snapshots { get; }

    /// <summary><c>tree.watch</c> (SPEC-PHASE5 §3).</summary>
    public TreeWatchService Watches { get; }

    /// <summary><c>recorder.*</c> (SPEC-PHASE5 §6).</summary>
    public RecorderService Recorder { get; }

    /// <summary>Picker, recorder and executed actions exclude each other (SPEC-PHASE5 §6.1).</summary>
    public InputExclusion Exclusion { get; }

    /// <summary><c>action.*</c> (SPEC-PHASE4).</summary>
    public ActionService Actions { get; }

    /// <summary>Platform facts for the action guard (client process); <c>null</c> = none (tests of a read-only daemon).</summary>
    internal IActionPlatform? ActionPlatform { get; }

    public DaemonServerOptions Options { get; }

    public IDaemonLog Log { get; }

    public PickerService Picker { get; }

    public IElementService Elements { get; }

    public HighlightService Highlights { get; }

    public SelectorService Selectors { get; }

    public ScreenshotService Screenshots { get; }

    /// <summary>Completes once the first pipe instance accepts connections.</summary>
    public Task Listening => _listening.Task;

    public int ConnectedClients => _sessions.Count;

    /// <summary>
    /// Test hook: runs after a pipe connection was accepted and before its session is registered (to provoke the
    /// "client connects during shutdown" race deterministically).
    /// </summary>
    internal Func<Task>? OnConnectionAccepted { get; set; }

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
        if (Interlocked.Exchange(ref _running, 1) != 0)
        {
            throw new InvalidOperationException("The server is already running.");
        }

        try
        {
            await AcceptLoopAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Sessions are swept only after the accept loop has stopped, so a client that connected while the
            // shutdown began is registered before the sweep and closed with all others (S8: shutdown race).
            _acceptStopped.TrySetResult();
            await DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        var ct = linked.Token;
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

            if (OnConnectionAccepted is { } hook)
            {
                await hook().ConfigureAwait(false);
            }

            var session = new ClientSession(Interlocked.Increment(ref _nextSessionId), pipe, this);
            _sessions[session.Id] = session;
            Log.Info($"client #{session.Id} connected");
            _ = session.Completion.ContinueWith(_ => OnSessionEndedAsync(session), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
            session.Start();
        }
    }

    /// <summary>
    /// Stops accepting, cancels the picker (owner gets <c>cancelled: shutdown</c>), clears highlights and closes every
    /// session. Safe to call concurrently and more than once; all callers await the same shutdown.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        lock (_disposeGate)
        {
            _disposal ??= DisposeCoreAsync();
            return new ValueTask(_disposal);
        }
    }

    private async Task DisposeCoreAsync()
    {
        await Task.Yield(); // never run the shutdown inline under the lock
        _listening.TrySetCanceled();
        await _shutdown.CancelAsync().ConfigureAwait(false);

        // Picker first: removes hooks/overlay and tells the owner it was cancelled (shutdown).
        Log.Info("shutdown: stopping picker");
        await Picker.DisposeAsync().ConfigureAwait(false);
        Log.Info("shutdown: stopping recorder");
        await Recorder.DisposeAsync().ConfigureAwait(false);
        await Highlights.DisposeAsync().ConfigureAwait(false);
        Log.Info("shutdown: removing tree watches");
        await Watches.DisposeAsync().ConfigureAwait(false);

        // Wait for the accept loop (it stops promptly once cancelled) so no session can be added after the sweep.
        if (Volatile.Read(ref _running) != 0)
        {
            await _acceptStopped.Task.ConfigureAwait(false);
        }

        foreach (var session in _sessions.Values)
        {
            Log.Info($"shutdown: closing client #{session.Id}");
            await session.DisposeAsync().ConfigureAwait(false);
        }

        Log.Info("shutdown: all clients closed");
        _sessions.Clear();
        Actions.Dispose();
    }

    private async Task OnSessionEndedAsync(ClientSession session)
    {
        _sessions.TryRemove(session.Id, out _);
        Log.Info($"client #{session.Id} ('{session.ClientName}') disconnected");
        try
        {
            await Picker.OnClientDisconnectedAsync(session).ConfigureAwait(false);
            await Recorder.OnClientDisconnectedAsync(session).ConfigureAwait(false);
            await Watches.OnClientDisconnectedAsync(session).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error($"cleaning up after client #{session.Id} failed: {ex}");
        }
    }
}
