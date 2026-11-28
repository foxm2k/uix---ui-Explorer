namespace Uix.Inspector.Bridge;

/// <summary>The page side of the bridge (WebView2 in the app, a fake in tests).</summary>
internal interface IWebChannel
{
    /// <summary>Posts one JSON-RPC line as a string message (<c>PostWebMessageAsString</c>).</summary>
    /// <param name="stillCurrent">Checked on the UI thread right before posting; <c>false</c> drops the message.</param>
    Task PostLineAsync(string line, Func<bool> stillCurrent);

    /// <summary>Posts a control message as an object (<c>PostWebMessageAsJson</c>).</summary>
    /// <param name="stillCurrent">As for <see cref="PostLineAsync"/>; <c>null</c> = always post.</param>
    Task PostControlAsync(string json, Func<bool>? stillCurrent = null);

    /// <summary>Processes that render the page (shell, WebView2 browser process).</summary>
    IReadOnlyList<int> HostProcessIds { get; }

    /// <summary>Brings the window that shows the page to the front.</summary>
    Task ActivateAsync();
}

/// <summary>
/// Logic of the WebView2 bridge, independent of WebView2: one daemon pipe per page session, opened on the page's
/// <c>connect</c>, closed on <c>disconnect</c>, on a navigation/reload and when the window closes. JSON-RPC lines are
/// relayed unchanged in both directions. Closing the pipe is what makes the daemon end a picker the page started (4a).
/// </summary>
internal sealed class WebViewBridgeHost : IAsyncDisposable
{
    private readonly IWebChannel _channel;
    private readonly DaemonConnector _connector;
    private readonly IInspectorLog _log;
    private readonly object _gate = new();
    private Session? _current;
    private bool _disposed;

    public WebViewBridgeHost(IWebChannel channel, DaemonConnector connector, IInspectorLog? log = null)
    {
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        _connector = connector ?? throw new ArgumentNullException(nameof(connector));
        _log = log ?? NullInspectorLog.Instance;
    }

    /// <summary>True while a page session has an open daemon pipe.</summary>
    public bool IsConnected
    {
        get
        {
            lock (_gate)
            {
                return _current?.Bridge is not null;
            }
        }
    }

    /// <summary>A string message from the page: one JSON-RPC line for the daemon.</summary>
    public async Task OnLineAsync(string line)
    {
        LineBridge? bridge;
        lock (_gate)
        {
            bridge = _current?.Bridge;
        }

        if (bridge is null)
        {
            _log.Warn("bridge: dropped a message from the page (not connected)");
            return;
        }

        try
        {
            await bridge.SendAsync(line).ConfigureAwait(false);
        }
        catch (ArgumentException ex)
        {
            _log.Warn($"bridge: rejected a message from the page: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The read loop notices the broken pipe and reports "disconnected" to the page.
            _log.Warn($"bridge: writing to the daemon failed: {ex.Message}");
        }
    }

    /// <summary>An object message from the page (JSON text): <c>connect</c> or <c>disconnect</c>.</summary>
    public Task OnControlAsync(string json)
    {
        var control = BridgeControl.Parse(json);
        if (control is null)
        {
            _log.Warn("bridge: ignored an unknown control message from the page");
            return Task.CompletedTask;
        }

        return control.Type switch
        {
            BridgeControl.Connect => ConnectAsync(control.Session, control.AutoStart),
            BridgeControl.Disconnect => DisconnectAsync(control.Session),
            _ => ActivateAsync(control.Session),
        };
    }

    /// <summary>Only the connected page may bring the window forward (not a stale session).</summary>
    private Task ActivateAsync(int id)
    {
        lock (_gate)
        {
            if (_current?.Id != id || _current.Bridge is null)
            {
                return Task.CompletedTask;
            }
        }

        return _channel.ActivateAsync();
    }

    /// <summary>The page is going away (navigation, reload, renderer crash): close its pipe without telling it.</summary>
    public async Task ResetAsync(string reason)
    {
        Session? old;
        lock (_gate)
        {
            old = _current;
            _current = null;
        }

        if (old is not null)
        {
            _log.Info($"bridge: closing session {old.Id} ({reason})");
            await old.CloseAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            _disposed = true;
        }

        await ResetAsync("shutting down").ConfigureAwait(false);
    }

    private async Task ConnectAsync(int id, bool autoStart)
    {
        var session = new Session(id);
        Session? old;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            old = _current;
            _current = session;
        }

        if (old is not null)
        {
            await old.CloseAsync().ConfigureAwait(false);
        }

        DaemonLink link;
        try
        {
            link = await _connector(autoStart, session.Cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (session.Cancellation.IsCancellationRequested)
        {
            return; // superseded by a newer connect, a disconnect or a reset
        }
        catch (Exception ex)
        {
            if (TryRemove(session))
            {
                _log.Warn($"bridge: session {id} could not connect: {ex.Message}");
                await _channel.PostControlAsync(BridgeControl.ConnectFailed(id, ex.Message)).ConfigureAwait(false);
            }

            return;
        }

        // The check runs on the UI thread at posting time, so nothing of an old session lands after a newer "connected".
        var bridge = new LineBridge(link.Stream, line => _channel.PostLineAsync(line, () => IsCurrent(session)));
        lock (_gate)
        {
            if (_current == session)
            {
                session.Bridge = bridge;
            }
        }

        if (session.Bridge is null)
        {
            await bridge.DisposeAsync().ConfigureAwait(false);
            return;
        }

        _log.Info($"bridge: session {id} connected{(link.DaemonStarted ? " (daemon started)" : "")}");

        // "connected" goes out before the first relayed line, so the page never sees a line it does not expect.
        await _channel.PostControlAsync(BridgeControl.Connected(id, link.DaemonStarted, _channel.HostProcessIds), () => IsCurrent(session)).ConfigureAwait(false);
        bridge.Start();
        _ = WatchAsync(session, bridge);
    }

    private async Task WatchAsync(Session session, LineBridge bridge)
    {
        var reason = await bridge.Completion.ConfigureAwait(false);
        await bridge.DisposeAsync().ConfigureAwait(false);
        if (TryRemove(session))
        {
            _log.Info($"bridge: session {session.Id} ended: {reason}");
            await _channel.PostControlAsync(BridgeControl.Disconnected(session.Id, reason)).ConfigureAwait(false);
        }
    }

    private async Task DisconnectAsync(int id)
    {
        Session? session;
        lock (_gate)
        {
            session = _current?.Id == id ? _current : null;
            if (session is not null)
            {
                _current = null;
            }
        }

        if (session is not null)
        {
            _log.Info($"bridge: session {id} disconnected by the page");
            await session.CloseAsync().ConfigureAwait(false);
        }
    }

    private bool IsCurrent(Session session)
    {
        lock (_gate)
        {
            return _current == session;
        }
    }

    private bool TryRemove(Session session)
    {
        lock (_gate)
        {
            if (_current != session)
            {
                return false;
            }

            _current = null;
            return true;
        }
    }

    private sealed class Session(int id)
    {
        public int Id { get; } = id;

        public CancellationTokenSource Cancellation { get; } = new();

        public LineBridge? Bridge { get; set; }

        public async Task CloseAsync()
        {
            await Cancellation.CancelAsync().ConfigureAwait(false);
            if (Bridge is { } bridge)
            {
                await bridge.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
