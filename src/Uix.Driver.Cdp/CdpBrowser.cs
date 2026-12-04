using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Uix.Core.Drivers;

namespace Uix.Driver.Cdp;

/// <summary>
/// One browser behind one DevTools endpoint (ARCHITECTURE §6.4): one WebSocket, page sessions in flat mode, out-of-process
/// iframes as auto-attached child sessions (never paused), the assignment of pages to windows and short-lived page snapshots.
/// </summary>
public sealed class CdpBrowser : ICdpSender, IAsyncDisposable
{
    /// <summary>Page list and window assignment are reused for this long.</summary>
    public static readonly TimeSpan PagesLifetime = TimeSpan.FromMilliseconds(500);

    /// <summary>Snapshots are reused for this long (one selector evaluation sees one consistent DOM).</summary>
    public static readonly TimeSpan SnapshotLifetime = TimeSpan.FromMilliseconds(300);

    /// <summary>A "fresh" snapshot (describe, properties) may be this old, so describing many elements at once shares one capture.</summary>
    public static readonly TimeSpan FreshLifetime = TimeSpan.FromMilliseconds(100);

    private const int MaxParallelAxReads = 16;

    private readonly CdpConnection _connection;
    private readonly ICdpHost _host;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _pageSessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, string>> _children = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, Task<PageSnapshot> Task)> _snapshots = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _prefetching = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TimeSpan> _captureCosts = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _axGate = new(MaxParallelAxReads);
    private readonly Lock _pagesLock = new();
    private (DateTimeOffset At, Task<IReadOnlyList<PageInfo>> Task)? _pages;
    private readonly string? _processName;

    private CdpBrowser(DiscoveredEndpoint endpoint, CdpConnection connection, ICdpHost host, TimeProvider time)
    {
        Endpoint = endpoint;
        _connection = connection;
        _host = host;
        _time = time;
        _processName = endpoint.ProcessId > 0 ? host.ProcessName(endpoint.ProcessId) : null;
        _connection.EventReceived += OnEvent;
        _connection.Closed += () =>
        {
            _snapshots.Clear();
            _pageSessions.Clear();
            _children.Clear();
            Closed?.Invoke(this);
        };
    }

    public DiscoveredEndpoint Endpoint { get; }

    public string Key => Endpoint.Endpoint.Key;

    public bool IsClosed => _connection.IsClosed;

    /// <summary>Raised once when the connection to the browser closes (browser gone).</summary>
    public event Action<CdpBrowser>? Closed;

    public string? ProcessName => _processName;

    public static async Task<CdpBrowser> ConnectAsync(DiscoveredEndpoint endpoint, ICdpHost host, CdpOptions options, TimeProvider time, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(options);
        var transport = await host.ConnectAsync(endpoint.WebSocketUrl, options.CommandTimeout, cancellationToken).ConfigureAwait(false);
        return new CdpBrowser(endpoint, new CdpConnection(transport, options.CommandTimeout), host, time);
    }

    public Task<JsonElement> SendAsync(string method, JsonObject? parameters, string? sessionId, CancellationToken cancellationToken) =>
        _connection.SendAsync(method, parameters, sessionId, cancellationToken);

    /// <summary>An action-tier command under a grant for this browser (SPEC-PHASE4 §6.2).</summary>
    /// <param name="timeout">The command's own limit (dispatching events: 1 s, then the action counts as dispatched).</param>
    public Task<JsonElement> SendActionAsync(CdpActionGrant grant, string method, JsonObject? parameters, string sessionId, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        EnsureOwn(grant);
        return _connection.SendAsync(method, parameters, sessionId, cancellationToken, grant, timeout);
    }

    /// <summary>An action-tier command that is not waited for, even to a hung session (releasing a pressed button or key).</summary>
    public Task PostActionAsync(CdpActionGrant grant, string method, JsonObject? parameters, string sessionId)
    {
        EnsureOwn(grant);
        return _connection.PostAsync(method, parameters, sessionId, grant);
    }

    /// <summary>A grant for the sessions of one page (its own and those of its out-of-process iframes, nested ones included).</summary>
    internal CdpActionGrant Grant(string pageSession)
    {
        var sessions = new HashSet<string>(StringComparer.Ordinal) { pageSession };
        var todo = new Stack<string>([pageSession]);
        while (todo.Count > 0)
        {
            foreach (var child in ChildSessions(todo.Pop()).Values)
            {
                if (sessions.Add(child))
                {
                    todo.Push(child);
                }
            }
        }

        return new CdpActionGrant(Key, sessions);
    }

    /// <summary>
    /// The accessibility states of one node (<c>Accessibility.getPartialAXTree</c>, read tier): <c>disabled</c>, <c>readonly</c>,
    /// <c>editable</c>, <c>focusable</c>, <c>focused</c>, … as found; empty if the node has no accessibility object.
    /// </summary>
    public async Task<AxStates> ReadAxStatesAsync(DomNode node, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(node);
        JsonElement result;
        try
        {
            result = await SendAsync(CdpMethods.AccessibilityGetPartialAXTree,
                new JsonObject { ["backendNodeId"] = node.BackendNodeId, ["fetchRelatives"] = false }, node.SessionId, cancellationToken).ConfigureAwait(false);
        }
        catch (CdpErrorException)
        {
            return AxStates.None; // no accessibility object (or the node just went away; the next resolve tells)
        }

        if (!result.TryGetProperty("nodes", out var axNodes) || axNodes.ValueKind != JsonValueKind.Array || axNodes.GetArrayLength() == 0)
        {
            return AxStates.None;
        }

        var ax = axNodes.EnumerateArray().FirstOrDefault(a => a.TryGetProperty("backendDOMNodeId", out var id) && id.GetInt32() == node.BackendNodeId);
        if (ax.ValueKind != JsonValueKind.Object)
        {
            ax = axNodes[0];
        }

        var states = new Dictionary<string, string>(StringComparer.Ordinal);
        if (ax.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Array)
        {
            foreach (var property in properties.EnumerateArray())
            {
                if (property.TryGetProperty("name", out var name) && name.GetString() is { } key &&
                    property.TryGetProperty("value", out var value) && value.TryGetProperty("value", out var raw))
                {
                    states[key] = raw.ValueKind switch
                    {
                        JsonValueKind.True => "true",
                        JsonValueKind.False => "false",
                        JsonValueKind.String => raw.GetString() ?? "",
                        _ => raw.GetRawText(),
                    };
                }
            }
        }

        var ignored = ax.TryGetProperty("ignored", out var i) && i.ValueKind == JsonValueKind.True;
        return new AxStates(states, ignored, AxValue(ax, "role"));
    }

    private void EnsureOwn(CdpActionGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        if (!string.Equals(grant.EndpointKey, Key, StringComparison.Ordinal))
        {
            throw new CdpForbiddenException("The action grant belongs to another browser.");
        }
    }

    public IReadOnlyDictionary<string, string> ChildSessions(string sessionId) =>
        _children.TryGetValue(sessionId, out var children) ? new Dictionary<string, string>(children) : new Dictionary<string, string>();

    /// <summary>The pages of this browser with their windows (cached for <see cref="PagesLifetime"/>).</summary>
    public Task<IReadOnlyList<PageInfo>> GetPagesAsync(bool fresh = false)
    {
        lock (_pagesLock)
        {
            var now = _time.GetUtcNow();
            if (fresh || _pages is not { } cached || (cached.Task.IsCompleted && now - cached.At > PagesLifetime) || cached.Task.IsFaulted)
            {
                _pages = (now, LoadPagesAsync());
            }

            return _pages.Value.Task;
        }
    }

    /// <summary>
    /// A snapshot of a page that is at most <paramref name="maxAge"/> old (concurrent callers share one capture);
    /// <see cref="TimeSpan.Zero"/> forces a new capture. With <paramref name="refreshAhead"/> (hit tests of the picker, which
    /// come in a steady stream) a cached snapshot past half its age starts the next capture in the background, so the next
    /// caller finds a young snapshot instead of waiting for a capture; the age limit itself does not change. Only while the
    /// last capture of the page took less than half the age limit: otherwise a prefetch would land already half aged (or
    /// expired) and only double the renderer's work.
    /// </summary>
    public Task<PageSnapshot> SnapshotAsync(PageInfo page, TimeSpan maxAge, CancellationToken cancellationToken, bool refreshAhead = false)
    {
        ArgumentNullException.ThrowIfNull(page);
        var now = _time.GetUtcNow();
        if (maxAge > TimeSpan.Zero && _snapshots.TryGetValue(page.TargetId, out var cached) && !cached.Task.IsFaulted && !cached.Task.IsCanceled &&
            now - cached.At <= maxAge && SamePlacement(cached.Task, page))
        {
            if (refreshAhead && cached.Task.IsCompletedSuccessfully && now - cached.At > maxAge / 2 &&
                (!_captureCosts.TryGetValue(page.TargetId, out var cost) || cost < maxAge / 2))
            {
                Prefetch(page);
            }

            return cached.Task.WaitAsync(cancellationToken);
        }

        // The capture is shared: it runs without the caller's token (the per-command timeouts bound it); each caller only stops waiting.
        var task = CaptureAsync(page, CancellationToken.None);
        _snapshots[page.TargetId] = (now, task);
        return task.WaitAsync(cancellationToken);
    }

    /// <summary>Reads the accessible name and role of nodes that do not have them yet (one call per node, bounded in parallel).</summary>
    public async Task LoadAccessibilityAsync(IEnumerable<DomNode> nodes, CancellationToken cancellationToken)
    {
        var todo = nodes.Where(n => !n.AxLoaded && n.Kind is DomKind.Element or DomKind.Document).Distinct().ToArray();
        await Task.WhenAll(todo.Select(async node =>
        {
            await _axGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var result = await SendAsync(CdpMethods.AccessibilityGetPartialAXTree,
                    new JsonObject { ["backendNodeId"] = node.BackendNodeId, ["fetchRelatives"] = false }, node.SessionId, cancellationToken).ConfigureAwait(false);
                if (result.TryGetProperty("nodes", out var axNodes) && axNodes.ValueKind == JsonValueKind.Array && axNodes.GetArrayLength() > 0)
                {
                    var ax = axNodes.EnumerateArray().FirstOrDefault(a => a.TryGetProperty("backendDOMNodeId", out var id) && id.GetInt32() == node.BackendNodeId);
                    if (ax.ValueKind != JsonValueKind.Object)
                    {
                        ax = axNodes[0];
                    }

                    node.AxName = AxValue(ax, "name") is { Length: > 0 } name ? name : null;
                    node.AxRole = AxValue(ax, "role");
                }
            }
            catch (CdpErrorException)
            {
                // node gone or no accessibility object: no name
            }
            finally
            {
                _axGate.Release();
            }

            // Only after an answer (also "no such node"): a timeout or a closed connection leaves it unread, not empty.
            node.AxLoaded = true;
        })).ConfigureAwait(false);
    }

    /// <summary>
    /// The DOM node at a physical point of a visible page (<c>DOM.getNodeForLocation</c>, through out-of-process iframes);
    /// text nodes are lifted to their element. <c>null</c> if the snapshot does not know the node (refresh and retry).
    /// </summary>
    /// <param name="respectPointerEvents">
    /// Skip elements with <c>pointer-events: none</c> like a real click does (actions: <c>receivesEvents</c>); the picker hit-tests them.
    /// </param>
    public async Task<DomNode?> HitTestAsync(PageSnapshot snapshot, int x, int y, CancellationToken cancellationToken, bool respectPointerEvents = false)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Metrics is not { Visible: true } metrics || snapshot.Page.Widget is not { } widget)
        {
            return null;
        }

        var (cssX, cssY) = CdpGeometry.ToCss(x, y, metrics, widget.Viewport.X, widget.Viewport.Y);
        var session = await SessionAsync(snapshot.Page.TargetId, cancellationToken).ConfigureAwait(false);
        var target = snapshot.Page.TargetId;
        var document = snapshot.Document;
        for (var depth = 0; depth < 8; depth++)
        {
            // DOM.getNodeForLocation takes document coordinates: the viewport point plus the document's scroll offset (probe
            // 2026-12-04, Edge 139: viewport coordinates of a scrolled page hit nothing or the wrong node).
            JsonElement hit;
            try
            {
                hit = await SendAsync(CdpMethods.DomGetNodeForLocation, new JsonObject
                {
                    ["x"] = (int)Math.Floor(cssX + document.DocumentScroll.X),
                    ["y"] = (int)Math.Floor(cssY + document.DocumentScroll.Y),
                    ["includeUserAgentShadowDOM"] = false,
                    ["ignorePointerEventsNone"] = !respectPointerEvents,
                }, session, cancellationToken).ConfigureAwait(false);
            }
            catch (CdpErrorException)
            {
                return null; // nothing there
            }

            if (!hit.TryGetProperty("backendNodeId", out var id) || snapshot.Find(target, id.GetInt32()) is not { } node)
            {
                return null;
            }

            // An out-of-process iframe: continue in its session with frame-local coordinates.
            if (node.FrameId is { } frameId && ChildSessions(session).TryGetValue(frameId, out var child) &&
                await OwnerContentAsync(session, node, cancellationToken).ConfigureAwait(false) is { } origin)
            {
                (cssX, cssY, session, target) = (cssX - origin.X, cssY - origin.Y, child, frameId);
                document = node.Children.FirstOrDefault(c => c.Kind == DomKind.Document && c.TargetId == frameId) ?? document;
                continue;
            }

            while (node is not null && !node.IsControl)
            {
                node = node.Parent;
            }

            return node;
        }

        return null;
    }

    public async ValueTask DisposeAsync()
    {
        _connection.EventReceived -= OnEvent;
        await _connection.DisposeAsync().ConfigureAwait(false);

        // _axGate is not disposed: a read that is still running may release it (SemaphoreSlim without wait handle holds nothing).
    }

    /// <summary>The flat-mode session of a page; attaches on first use and asks for its out-of-process iframes.</summary>
    internal async Task<string> SessionAsync(string targetId, CancellationToken cancellationToken)
    {
        // Lazy: concurrent callers share one attach (GetOrAdd may run its factory twice, a second session would leak).
        var lazy = _pageSessions.GetOrAdd(targetId, id => new Lazy<Task<string>>(() => AttachAsync(id)));
        try
        {
            return await lazy.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _pageSessions.TryRemove(new KeyValuePair<string, Lazy<Task<string>>>(targetId, lazy));
            throw;
        }
    }

    private async Task<string> AttachAsync(string targetId)
    {
        JsonElement attached;
        try
        {
            attached = await SendAsync(CdpMethods.TargetAttachToTarget, new JsonObject { ["targetId"] = targetId, ["flatten"] = true }, null, CancellationToken.None).ConfigureAwait(false);
        }
        catch (CdpErrorException ex)
        {
            throw new ElementStaleException($"The page is gone ({ex.Message}).", ex);
        }

        var session = attached.TryGetProperty("sessionId", out var s) && s.GetString() is { Length: > 0 } id
            ? id
            : throw new CdpErrorException(0, "Target.attachToTarget returned no session.");
        try
        {
            await AutoAttachAsync(session).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or CdpErrorException)
        {
            // Keep the session: the page itself may answer later; its out-of-process iframes are missing until then.
        }

        return session;
    }

    /// <summary>Out-of-process iframes of a session as own sessions, flat, never paused (only iframes, no workers).</summary>
    private async Task AutoAttachAsync(string session)
    {
        var parameters = new JsonObject
        {
            ["autoAttach"] = true,
            ["waitForDebuggerOnStart"] = false,
            ["flatten"] = true,
            ["filter"] = new JsonArray(new JsonObject { ["type"] = "iframe", ["exclude"] = false }, new JsonObject { ["exclude"] = true }),
        };
        try
        {
            await SendAsync(CdpMethods.TargetSetAutoAttach, parameters, session, CancellationToken.None).ConfigureAwait(false);
        }
        catch (CdpErrorException)
        {
            parameters.Remove("filter"); // older browsers without target filters
            await SendAsync(CdpMethods.TargetSetAutoAttach, parameters, session, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private void OnEvent(CdpEvent e)
    {
        switch (e.Method)
        {
            case "Target.attachedToTarget" when e.SessionId is { } parent &&
                                                e.Params.TryGetProperty("sessionId", out var s) && s.GetString() is { } child &&
                                                e.Params.TryGetProperty("targetInfo", out var info) &&
                                                info.TryGetProperty("type", out var type) && type.GetString() == "iframe" &&
                                                info.TryGetProperty("targetId", out var t) && t.GetString() is { } frameTarget:
                _children.GetOrAdd(parent, _ => new ConcurrentDictionary<string, string>(StringComparer.Ordinal))[frameTarget] = child;
                _ = AutoAttachAsync(child).ContinueWith(static task => _ = task.Exception, TaskScheduler.Default); // nested iframes
                break;
            case "Target.detachedFromTarget" when e.Params.TryGetProperty("sessionId", out var d) && d.GetString() is { } detached:
                _children.TryRemove(detached, out _);
                foreach (var children in _children.Values)
                {
                    foreach (var (frame, session) in children)
                    {
                        if (session == detached)
                        {
                            children.TryRemove(frame, out _);
                        }
                    }
                }

                foreach (var (target, lazy) in _pageSessions)
                {
                    if (lazy.IsValueCreated && lazy.Value.IsCompletedSuccessfully && lazy.Value.Result == detached)
                    {
                        _pageSessions.TryRemove(target, out _);
                        _snapshots.TryRemove(target, out _);
                    }
                }

                break;
        }
    }

    /// <summary>One background capture per page; it replaces the cached snapshot only if that is older (a forced capture may win).</summary>
    private void Prefetch(PageInfo page)
    {
        if (IsClosed || !_prefetching.TryAdd(page.TargetId, 0))
        {
            return;
        }

        var at = _time.GetUtcNow();
        var task = CaptureAsync(page, CancellationToken.None);
        _ = task.ContinueWith(t =>
        {
            _ = t.Exception; // observed: a failed prefetch just leaves the cache as it is
            // Replace only an existing, older entry: a forced capture may have won, and a detached session removed its entry.
            if (t.IsCompletedSuccessfully && !IsClosed && _snapshots.TryGetValue(page.TargetId, out var current) && current.At < at)
            {
                _snapshots.TryUpdate(page.TargetId, (at, t), current);
            }

            _prefetching.TryRemove(page.TargetId, out _);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task<PageSnapshot> CaptureAsync(PageInfo page, CancellationToken cancellationToken)
    {
        var started = _time.GetTimestamp();
        var session = await SessionAsync(page.TargetId, cancellationToken).ConfigureAwait(false);
        var snapshot = await DomSnapshotBuilder.CaptureAsync(this, page, session, cancellationToken).ConfigureAwait(false);
        _captureCosts[page.TargetId] = _time.GetElapsedTime(started);
        return snapshot;
    }

    private static bool SamePlacement(Task<PageSnapshot> task, PageInfo page) =>
        task.IsCompletedSuccessfully ? task.Result.Page.Widget?.Handle == page.Widget?.Handle && task.Result.Page.AttachWindow == page.AttachWindow : true;

    private async Task<IReadOnlyList<PageInfo>> LoadPagesAsync()
    {
        var targets = await SendAsync(CdpMethods.TargetGetTargets, null, null, CancellationToken.None).ConfigureAwait(false);
        JsonElement[] infos = targets.ValueKind == JsonValueKind.Object && targets.TryGetProperty("targetInfos", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().ToArray()
            : [];
        var pages = infos
            .Where(t => String(t, "type") == "page" && String(t, "targetId") is { Length: > 0 })
            .Select(t => (Id: String(t, "targetId")!, Url: String(t, "url") ?? "", Title: String(t, "title") ?? ""))
            .Where(t => !t.Url.StartsWith("devtools://", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var facts = await Task.WhenAll(pages.Select(async p =>
        {
            PageMetrics? metrics = null;
            int? windowId = null;
            NodeBounds? bounds = null;
            try
            {
                var session = await SessionAsync(p.Id, CancellationToken.None).ConfigureAwait(false);
                metrics = PageMetrics.FromEvaluateResult(await SendAsync(CdpMethods.RuntimeEvaluate, DomSnapshotBuilder.MetricsRequest(), session, CancellationToken.None).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is TimeoutException or CdpErrorException or ElementStaleException)
            {
                // a hung or vanishing page: visibility unknown
            }

            try
            {
                var window = await SendAsync(CdpMethods.BrowserGetWindowForTarget, new JsonObject { ["targetId"] = p.Id }, null, CancellationToken.None).ConfigureAwait(false);
                windowId = window.TryGetProperty("windowId", out var w) && w.TryGetInt32(out var wid) ? wid : null;
                if (window.TryGetProperty("bounds", out var b) && Int(b, "width") is { } width && Int(b, "height") is { } height)
                {
                    bounds = new NodeBounds(Int(b, "left") ?? 0, Int(b, "top") ?? 0, width, height);
                }
            }
            catch (Exception ex) when (ex is TimeoutException or CdpErrorException)
            {
                // e.g. WebView2: no browser window
            }

            return new PageFacts(p.Id, metrics, windowId, bounds);
        })).ConfigureAwait(false);

        var widgets = Endpoint.ProcessId > 0 ? _host.RenderWidgets().Where(w => w.ProcessId == Endpoint.ProcessId).ToArray() : [];
        var placements = PageWindowMapper.Map(facts, widgets, _host.WindowBounds);
        return pages.Select((p, i) =>
        {
            var placement = placements.GetValueOrDefault(p.Id) ?? new PagePlacement(null, 0);
            return new PageInfo(Key, p.Id, p.Url, p.Title, placement.AttachWindow, placement.Widget, Endpoint.ProcessId, _processName, facts[i].Metrics);
        }).ToArray();
    }

    private async Task<(double X, double Y)?> OwnerContentAsync(string session, DomNode owner, CancellationToken cancellationToken)
    {
        try
        {
            var box = await SendAsync(CdpMethods.DomGetBoxModel, new JsonObject { ["backendNodeId"] = owner.BackendNodeId }, session, cancellationToken).ConfigureAwait(false);
            return box.TryGetProperty("model", out var model) && model.TryGetProperty("content", out var content) ? CdpGeometry.QuadOrigin(content) : null;
        }
        catch (CdpErrorException)
        {
            return null;
        }
    }

    private static string? String(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Int(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;

    private static string? AxValue(JsonElement ax, string property) =>
        ax.TryGetProperty(property, out var p) && p.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>Accessibility states of a node (<c>Accessibility.getPartialAXTree</c> properties), as the action state needs them.</summary>
/// <param name="Ignored">Chromium ignores the node for accessibility (e.g. <c>aria-hidden</c>); its states are then unknown.</param>
public sealed record AxStates(IReadOnlyDictionary<string, string> Properties, bool Ignored = false, string? Role = null)
{
    public static AxStates None { get; } = new(new Dictionary<string, string>(), true);

    /// <summary><c>true</c>/<c>false</c> for a boolean state; <c>null</c> if not reported.</summary>
    public bool? Flag(string name) => Properties.TryGetValue(name, out var value) ? value == "true" : null;

    public string? Value(string name) => Properties.GetValueOrDefault(name);
}
