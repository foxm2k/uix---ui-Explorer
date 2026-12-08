using System.Collections.Concurrent;
using System.Globalization;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Driver.Cdp;
using Uix.Protocol.Bridge;

namespace Uix.Driver.Web;

/// <summary>A property of a web element for <c>element.properties</c>.</summary>
public sealed record WebProperty(string Name, string? Value, CdpPropertyKind Kind);

/// <summary>
/// Driver <c>web::</c> (SPEC-PHASE6 §6): web pages through the Uix browser extension. Vocabulary, generator profile, geometry and
/// window mapping as <c>cdp::</c>; data from DOM snapshots of the extension (names approximated in the page). Read-only in S28.
/// Never starts, stops, navigates or configures a browser; never reads values of secret fields (the extension never sends them).
/// </summary>
public sealed partial class WebDriver : IDriver, IAsyncDisposable
{
    public const string TechName = "web";

    private readonly ICdpHost _host;
    private readonly bool _ownsHost;
    private readonly TimeProvider _time;
    private readonly Action<string>? _log;
    private readonly ConcurrentDictionary<string, WebSession> _sessions = new(StringComparer.Ordinal);
    private WebBridgeServer? _server;

    public WebDriver(WebOptions? options = null, ICdpHost? host = null, TimeProvider? time = null, Action<string>? log = null)
    {
        Options = options ?? new WebOptions();
        _ownsHost = host is null;
        _host = host ?? new WindowsCdpHost();
        _time = time ?? TimeProvider.System;
        _log = log;
    }

    public WebOptions Options { get; }

    public string Tech => TechName;

    public DriverVocabulary Vocabulary => CdpVocabulary.Vocabulary;

    public GeneratorProfile Generation => CdpVocabulary.Generation;

    public IEnumerable<SelectorDiagnostic> Check(Segment segment) => CdpVocabulary.Check(segment);

    public bool CanAttachTo(string hostTech) => string.Equals(hostTech, "uia", StringComparison.OrdinalIgnoreCase);

    public WebNode Root => WebNode.Root;

    public IReadOnlyCollection<WebSession> Sessions => _sessions.Values.Where(s => !s.IsClosed).ToArray();

    public DriverAvailability Availability =>
        !Options.Enabled ? DriverAvailability.Unavailable("The web driver is disabled (drivers.web.enabled: false).")
        : Sessions.Count > 0 ? DriverAvailability.Ready
        : DriverAvailability.Unavailable("No browser with the Uix extension is connected (install it, then run `uix ext install`).");

    /// <summary>One line for <c>uix status</c>/<c>driverStatus</c>: the connected browsers, or why there are none.</summary>
    public string StatusDetail
    {
        get
        {
            var sessions = Sessions;
            if (!Options.Enabled || sessions.Count == 0)
            {
                return Availability.Reason ?? "";
            }

            return string.Join("; ", sessions.OrderBy(s => s.BrowserPid).Select(s =>
                $"{s.Extension.BrowserName} {s.Extension.BrowserVersion} (pid {s.BrowserPid}, extension {s.Extension.ExtensionVersion})"));
        }
    }

    /// <summary>Opens the bridge pipe <c>&lt;pipe&gt;.web</c> (no-op if the driver is disabled).</summary>
    public void StartBridge(string pipeName)
    {
        if (!Options.Enabled || _server is not null)
        {
            return;
        }

        _server = new WebBridgeServer(pipeName, Options, (channel, host, extension) => AddSessionAsync(channel, host, extension), _log);
        _server.Start();
    }

    /// <summary>Registers a connected profile (replaces an older connection of the same browser and profile).</summary>
    internal async Task<WebSession> AddSessionAsync(IBridgeChannel channel, HostHello host, ExtHello extension)
    {
        var session = new WebSession(host, extension, channel, Options, (s, tabs) => Place(s, tabs), _time);
        session.Closed += closed =>
        {
            _sessions.TryRemove(new KeyValuePair<string, WebSession>(closed.Key, closed));
            _log?.Invoke($"web bridge: {closed} disconnected");
        };
        WebSession? old = null;
        _sessions.AddOrUpdate(session.Key, session, (_, existing) =>
        {
            old = existing;
            return session;
        });
        if (session.IsClosed)
        {
            // The host disconnected before the handler above was attached: do not keep a closed session.
            _sessions.TryRemove(new KeyValuePair<string, WebSession>(session.Key, session));
        }

        if (old is not null)
        {
            await old.DisposeAsync().ConfigureAwait(false);
        }

        _log?.Invoke($"web bridge: {session} connected");
        try
        {
            await session.SayHelloAsync().ConfigureAwait(false);
        }
        catch (BridgeClosedException)
        {
            // closed already; Closed removed it
        }

        return session;
    }

    private IReadOnlyList<WebPage> Place(WebSession session, TabsListResult tabs) =>
        WebPlacement.Map(session.Key, session.BrowserPid, _host.ProcessName(session.BrowserPid), tabs, _host.RenderWidgets(), _host.WindowBounds);

    // ---- selectors ----

    public ValueTask<INode> GetRootAsync(CancellationToken cancellationToken) => ValueTask.FromResult<INode>(Root);

    public ValueTask<FindResult> FindAsync(INode context, Segment segment, Combinator combinator, CancellationToken cancellationToken) =>
        FindAsync(context, segment, combinator, [], cancellationToken);

    public async ValueTask<FindResult> FindAsync(INode context, Segment segment, Combinator combinator, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(segment);
        if (context is not WebNode node)
        {
            return FindResult.Empty;
        }

        if (node.Handle.IsDriverRoot)
        {
            var (pages, skipped) = await AllPagesAsync(cancellationToken).ConfigureAwait(false);
            if (combinator == Combinator.Child)
            {
                return new FindResult(pages.Select(p => (INode)WebNode.EntryRoot(p, null)).Where(n => RoleMatches(segment, n.Role)).ToArray(), skipped, null);
            }

            var all = new List<INode>();
            var containers = new List<int>();
            var allSkipped = new List<string>(skipped);
            // Pages are searched concurrently: a hung tab costs one deadline, not one per tab (SPEC-PHASE6 §6.3).
            var results = await Task.WhenAll(pages.Select(page => FindInPageAsync(WebNode.EntryRoot(page, null), segment, combinator, cancellationToken))).ConfigureAwait(false);
            foreach (var found in results)
            {
                allSkipped.AddRange(found.Skipped);
                var offset = all.Count;
                all.AddRange(found.Candidates);
                containers.AddRange((found.Containers ?? found.Candidates.Select(_ => -1).ToArray()).Select(i => i < 0 ? -1 : i + offset));
            }

            return new FindResult(all, allSkipped, containers);
        }

        return await FindInPageAsync(node, segment, combinator, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Entry roots below a UIA host: <c>&gt;</c> = tabs attached to its own window, <c>&gt;&gt;</c> = to it or a window below.</summary>
    public async ValueTask<FindResult> AttachAsync(INode host, Combinator combinator, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host.NativeWindow == 0)
        {
            return FindResult.Empty;
        }

        var (pages, skipped) = await PagesBelowAsync(host.NativeWindow, exact: combinator == Combinator.Child, cancellationToken).ConfigureAwait(false);
        var roots = pages.Select(p => (INode)WebNode.EntryRoot(p, null)).ToArray();
        return new FindResult(roots, skipped, roots.Select(_ => -1).ToArray());
    }

    public async ValueTask<IReadOnlyList<INode>> GetPathAsync(INode node, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(node);
        var web = node as WebNode ?? throw new ArgumentException($"Not a web node: {node.GetType().Name}.", nameof(node));
        return await GetPathAsync(web.Handle, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Path from the driver root: root, entry root, …, element (control view, as CDP).</summary>
    public async Task<IReadOnlyList<WebNode>> GetPathAsync(WebHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            return [Root];
        }

        var (snapshot, dom) = await ResolveAsync(handle, Options.SnapshotLifetime, cancellationToken).ConfigureAwait(false);
        if (dom is null)
        {
            return [Root, WebNode.EntryRoot(snapshot.Page, null)];
        }

        var chain = new List<WebElement>();
        for (var current = dom; current is not null; current = current.Parent)
        {
            chain.Add(current);
        }

        chain.Reverse();
        return chain.Where(n => n.IsControl || ReferenceEquals(n, dom)).Select(n => WebNode.Of(snapshot, n)).Prepend(Root).ToArray();
    }

    // ---- inspection ----

    /// <summary>Entry roots attached to exactly this window (stitched below its UIA element).</summary>
    public async Task<IReadOnlyList<WebNode>> GetEntryRootsAsync(long window, CancellationToken cancellationToken)
    {
        var (pages, _) = await PagesBelowAsync(window, exact: true, cancellationToken).ConfigureAwait(false);
        return pages.Select(p => WebNode.EntryRoot(p, null)).ToArray();
    }

    /// <summary>
    /// Whether a connected browser shows tabs in this window (claim <c>supplement</c>, SPEC-PHASE6 §6.2). Cheap: a class check, the
    /// render widgets below the window and the session list – no bridge call.
    /// </summary>
    public bool Claims(long window, int processId, string className)
    {
        if (!Options.Enabled || window == 0 || _sessions.IsEmpty ||
            !(className.StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal) || className == "Chrome_RenderWidgetHostHWND"))
        {
            return false;
        }

        var sessions = Sessions.Select(s => s.BrowserPid).ToHashSet();
        return _host.RenderWidgetsBelow(window).Any(w => w.AttachWindow == window && (sessions.Contains(w.ProcessId) || sessions.Contains(processId)));
    }

    /// <summary>Whether a connected session belongs to this browser process.</summary>
    public bool HasSessionFor(int browserPid) => Sessions.Any(s => s.BrowserPid == browserPid);

    public async Task<IReadOnlyList<WebNode>> GetChildrenAsync(WebHandle handle, bool raw, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            var (pages, _) = await AllPagesAsync(cancellationToken).ConfigureAwait(false);
            return pages.Select(p => WebNode.EntryRoot(p, null)).ToArray();
        }

        var (snapshot, dom) = await ResolveAsync(handle, Options.SnapshotLifetime, cancellationToken).ConfigureAwait(false);
        if (dom is null)
        {
            return [];
        }

        return (raw ? dom.Children : dom.ControlChildren).Select(c => WebNode.Of(snapshot, c)).ToArray();
    }

    public async Task<WebNode> DescribeAsync(WebHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            return Root;
        }

        var (snapshot, dom) = await ResolveAsync(handle, Options.FreshLifetime, cancellationToken).ConfigureAwait(false);
        return dom is null ? WebNode.EntryRoot(snapshot.Page, null) : WebNode.Of(snapshot, dom);
    }

    public async Task<IReadOnlyList<WebProperty>> GetPropertiesAsync(WebHandle handle, CancellationToken cancellationToken)
    {
        var node = await DescribeAsync(handle, cancellationToken).ConfigureAwait(false);
        var list = new List<WebProperty>
        {
            new("Tech", TechName, CdpPropertyKind.String),
            new("Role", node.Role, CdpPropertyKind.String),
        };
        if (node.Page is not { } page)
        {
            return list;
        }

        list.Add(new("Name (accessible, approximated)", node.GetAttribute(CdpVocabulary.Name), CdpPropertyKind.String));
        if (node.Dom is { } dom)
        {
            list.Add(new("AxRole", dom.AxRole, CdpPropertyKind.String));
            list.Add(new("Text", dom.Text, CdpPropertyKind.String));
        }

        list.Add(new("Frame", node.GetAttribute(CdpVocabulary.Frame), CdpPropertyKind.String));
        list.Add(new("BoundingRectangle", node.Bounds is { } b ? b.ToString() : null, CdpPropertyKind.Rect));
        list.Add(new("IsOffscreen", node.IsOffscreen ? "true" : "false", CdpPropertyKind.Bool));
        if (node.Dom is { } d)
        {
            if (d.ShadowRootType is { } shadow)
            {
                list.Add(new("ShadowRootType", shadow, CdpPropertyKind.String));
            }

            if (d.IsSensitive)
            {
                list.Add(new("IsSensitive", "true", CdpPropertyKind.Bool));
            }

            list.Add(new("FrameId", d.FrameId.ToString(CultureInfo.InvariantCulture), CdpPropertyKind.Int));
            list.Add(new("DocumentId", d.DocumentId, CdpPropertyKind.String));
            list.Add(new("NodeIndex", d.Index.ToString(CultureInfo.InvariantCulture), CdpPropertyKind.Int));
        }

        list.Add(new("TabId", page.TabId.ToString(CultureInfo.InvariantCulture), CdpPropertyKind.Int));
        list.Add(new("Page", page.Url, CdpPropertyKind.String));
        list.Add(new("PageTitle", page.Title, CdpPropertyKind.String));
        list.Add(new("ProcessId", page.ProcessId.ToString(CultureInfo.InvariantCulture), CdpPropertyKind.Int));
        if (_sessions.GetValueOrDefault(page.SessionKey) is { } session)
        {
            list.Add(new("Browser", $"{session.Extension.BrowserName} {session.Extension.BrowserVersion}", CdpPropertyKind.String));
            list.Add(new("ExtensionVersion", session.Extension.ExtensionVersion, CdpPropertyKind.String));
        }

        if (node.Dom is { } withAttributes && !node.IsEntryRoot)
        {
            list.AddRange(withAttributes.Attributes.Select(a => new WebProperty(CdpVocabulary.AttrPrefix + a.Key, a.Value, CdpPropertyKind.String)));
        }

        return list;
    }

    /// <summary>The element at a physical point of a visible tab of a connected browser, or <c>null</c>.</summary>
    public async Task<WebNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken)
    {
        if (!Options.Enabled || _sessions.IsEmpty)
        {
            return null;
        }

        var hit = _host.WindowAt(x, y);
        if (hit == 0)
        {
            return null;
        }

        var widget = _host.RenderWidgets().FirstOrDefault(w => w.Visible && Contains(w.Viewport, x, y) &&
            (w.Handle == hit || _host.IsSelfOrDescendant(w.Handle, hit) || _host.IsSelfOrDescendant(hit, w.AttachWindow)));
        if (widget is null)
        {
            return null;
        }

        foreach (var session in Sessions.Where(s => s.BrowserPid == widget.ProcessId))
        {
            try
            {
                var page = (await session.PagesAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(p => p.Widget?.Handle == widget.Handle);
                if (page is null)
                {
                    continue;
                }

                for (var attempt = 0; attempt < 2; attempt++)
                {
                    var snapshotTask = session.SnapshotAsync(page, attempt > 0 ? TimeSpan.Zero : Options.SnapshotLifetime, cancellationToken, refreshAhead: true);
                    var snapshot = await snapshotTask.ConfigureAwait(false);
                    if (snapshot.Metrics is not { } metrics || page.Widget is not { } w)
                    {
                        return snapshot.Document is null ? WebNode.EntryRoot(page, null) : null;
                    }

                    var (cssX, cssY) = CdpGeometry.ToCss(x, y, metrics, w.Viewport.X, w.Viewport.Y);
                    var result = await session.HitTestAsync(page.TabId, cssX, cssY, cancellationToken).ConfigureAwait(false);
                    if (result.FrameId < 0)
                    {
                        return snapshot.Document is null ? WebNode.EntryRoot(page, null) : WebNode.Of(snapshot, snapshot.Document);
                    }

                    if (snapshot.Find(result.FrameId, result.Index) is { } dom && (result.DocumentId is null || dom.DocumentId == result.DocumentId))
                    {
                        // The control element that contains the hit (text and excluded nodes are not part of the control view).
                        var control = dom;
                        while (control is { IsControl: false, Parent: not null })
                        {
                            control = control.Parent;
                        }

                        return WebNode.Of(snapshot, control);
                    }
                }
            }
            catch (Exception ex) when (ex is BridgeClosedException or BridgeException { Code: not BridgeErrorCodes.Timeout })
            {
                return null; // the browser went away or the tab closed: nothing of this driver there
            }

            // A tab that does not answer (TimeoutException, WebPageHungException) passes, as in the CDP driver: "unknown" is not
            // "nothing there" – the recorder's secret check fails closed on it (S29b review), the router reports it for hover.
        }

        return null;
    }

    public async ValueTask DisposeAsync()
    {
        if (_server is { } server)
        {
            await server.DisposeAsync().ConfigureAwait(false);
        }

        foreach (var session in _sessions.Values)
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }

        _sessions.Clear();
        if (_ownsHost && _host is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    // ---- internals ----

    private static bool RoleMatches(Segment segment, string role) =>
        segment.Role == Segment.AnyRole || string.Equals(role, segment.Role, StringComparison.OrdinalIgnoreCase);

    private async Task<FindResult> FindInPageAsync(WebNode context, Segment segment, Combinator combinator, CancellationToken cancellationToken)
    {
        WebPageSnapshot snapshot;
        WebElement? dom;
        try
        {
            (snapshot, dom) = await ResolveAsync(context.Handle, Options.SnapshotLifetime, cancellationToken).ConfigureAwait(false);
        }
        catch (ElementStaleException)
        {
            return FindResult.Empty;
        }
        catch (ElementAccessDeniedException ex)
        {
            return new FindResult([], [$"{Describe(context.Page)} ({ex.Message})"]);
        }
        catch (TimeoutException)
        {
            return new FindResult([], [Describe(context.Page) + " (not responding)"]);
        }

        if (dom is null)
        {
            return new FindResult([], snapshot.Skipped);
        }

        List<WebElement> candidates;
        List<int>? containers = null;
        if (combinator == Combinator.Child)
        {
            candidates = dom.ControlChildren.Where(n => RoleMatches(segment, n.Role)).ToList();
        }
        else
        {
            candidates = [];
            containers = [];
            var index = new Dictionary<WebElement, int>();
            foreach (var node in dom.Descendants())
            {
                if (!node.IsControl || !RoleMatches(segment, node.Role))
                {
                    continue;
                }

                var container = -1;
                for (var parent = node.Parent; parent is not null && !ReferenceEquals(parent, dom); parent = parent.Parent)
                {
                    if (index.TryGetValue(parent, out var i))
                    {
                        container = i;
                        break;
                    }
                }

                index[node] = candidates.Count;
                candidates.Add(node);
                containers.Add(container);
            }
        }

        return new FindResult(candidates.Select(c => (INode)WebNode.Of(snapshot, c)).ToArray(), snapshot.Skipped, containers);
    }

    /// <summary>
    /// Snapshot and DOM node of a handle (<c>null</c> node: an entry root of a tab that cannot be read). <see cref="ElementStaleException"/>
    /// if the session, the tab or the node is gone or the frame navigated (other document id); a hung tab stays a <see cref="TimeoutException"/>.
    /// </summary>
    internal async Task<(WebPageSnapshot Snapshot, WebElement? Node)> ResolveAsync(WebHandle handle, TimeSpan maxAge, CancellationToken cancellationToken)
    {
        var (_, snapshot, node) = await ResolveWithSessionAsync(handle, maxAge, cancellationToken).ConfigureAwait(false);
        return (snapshot, node);
    }

    /// <summary>Windows and processes of the machine (action checks: the window under a point, the browser's top-level window).</summary>
    internal ICdpHost Host => _host;

    /// <summary><see cref="ResolveAsync"/> with the session of the element (state reads and actions, S29a).</summary>
    internal async Task<(WebSession Session, WebPageSnapshot Snapshot, WebElement? Node)> ResolveWithSessionAsync(WebHandle handle, TimeSpan maxAge, CancellationToken cancellationToken)
    {
        if (!_sessions.TryGetValue(handle.SessionKey, out var session) || session.IsClosed)
        {
            throw new ElementStaleException("The browser of this element is no longer connected (closed, or the extension stopped). Query the tree again.");
        }

        try
        {
            var page = (await session.PagesAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(p => p.TabId == handle.TabId)
                ?? throw new ElementStaleException("The tab of this element was closed.");
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var snapshot = await session.SnapshotAsync(page, attempt > 0 ? TimeSpan.Zero : maxAge, cancellationToken).ConfigureAwait(false);
                if (handle.IsEntryRoot)
                {
                    return (session, snapshot, snapshot.Document);
                }

                if (snapshot.Find(handle.FrameId!.Value, handle.Index) is { } dom && dom.DocumentId == handle.DocumentId)
                {
                    return (session, snapshot, dom);
                }
            }

            throw new ElementStaleException("The element is no longer in the page (removed, or the page navigated). Query the tree again.");
        }
        catch (BridgeClosedException ex)
        {
            throw new ElementStaleException("The browser of this element disconnected.", ex);
        }
        catch (BridgeException ex) when (ex.Code == BridgeErrorCodes.Timeout)
        {
            throw new TimeoutException($"The tab of this element did not answer in time ({ex.Message}).", ex);
        }
        catch (BridgeException ex) when (ex.Code == BridgeErrorCodes.TabGone)
        {
            throw new ElementStaleException($"The tab of this element was closed ({ex.Message}).", ex);
        }
        catch (BridgeException ex)
        {
            // No site access, not scriptable, too large, refused: the element may well exist, the extension cannot read it.
            throw new ElementAccessDeniedException($"The tab is not readable through the Uix extension: {ex.Message}", ex);
        }
    }

    private async Task<(IReadOnlyList<WebPage> Pages, IReadOnlyList<string> Skipped)> AllPagesAsync(CancellationToken cancellationToken)
    {
        if (!Options.Enabled)
        {
            return ([], []);
        }

        return await PagesOfAsync(Sessions, _ => true, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(IReadOnlyList<WebPage> Pages, IReadOnlyList<string> Skipped)> PagesBelowAsync(long window, bool exact, CancellationToken cancellationToken)
    {
        if (!Options.Enabled || window == 0 || _sessions.IsEmpty)
        {
            return ([], []);
        }

        var pids = _host.RenderWidgetsBelow(window).Select(w => w.ProcessId).ToHashSet();
        if (pids.Count == 0)
        {
            return ([], []);
        }

        return await PagesOfAsync(Sessions.Where(s => pids.Contains(s.BrowserPid)),
            p => p.AttachWindow != 0 && (exact ? p.AttachWindow == window : _host.IsSelfOrDescendant(p.AttachWindow, window)), cancellationToken).ConfigureAwait(false);
    }

    private static async Task<(IReadOnlyList<WebPage> Pages, IReadOnlyList<string> Skipped)> PagesOfAsync(
        IEnumerable<WebSession> sessions, Func<WebPage, bool> filter, CancellationToken cancellationToken)
    {
        var results = await Task.WhenAll(sessions.Select(async session =>
        {
            try
            {
                return (Pages: (await session.PagesAsync(cancellationToken).ConfigureAwait(false)).Where(filter).ToArray(), Skipped: (string?)null);
            }
            catch (Exception ex) when (ex is TimeoutException or BridgeException or BridgeClosedException)
            {
                return (Pages: Array.Empty<WebPage>(), Skipped: $"web browser {session} not responding");
            }
        })).ConfigureAwait(false);
        return (results.SelectMany(r => r.Pages).ToArray(), results.Select(r => r.Skipped).OfType<string>().ToArray());
    }

    private static string Describe(WebPage? page) => page is null ? "web page" : $"web page '{WebSnapshotBuilder.Describe(page)}'";

    private static bool Contains(NodeBounds r, int x, int y) => x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;
}
