using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Uix.Core.Drivers;
using Uix.Core.Selectors;

namespace Uix.Driver.Cdp;

/// <summary>A property of a CDP element for <c>element.properties</c>.</summary>
public sealed record CdpProperty(string Name, string? Value, CdpPropertyKind Kind);

public enum CdpPropertyKind
{
    String,
    Int,
    Double,
    Bool,
    Rect,
}

/// <summary>
/// Chromium/CDP driver (SPEC-PHASE3 §6, S15). A foreign driver: its entry roots are the pages (<c>#document</c>) of browsers with a
/// loopback DevTools endpoint, attached to the outermost browser window that contains the page's render widget. Read-only by
/// construction (<see cref="CdpMethods"/>); never starts, stops or configures a browser. Browsers are connected on first use.
/// Failures: page or browser gone → <see cref="ElementStaleException"/>; a command over 2 s → <see cref="TimeoutException"/> for
/// that page only; in searches, unreachable content becomes a <c>PartialResult</c> (<see cref="FindResult.Skipped"/>).
/// </summary>
public sealed partial class CdpDriver : IDriver, IAsyncDisposable
{
    public const string TechName = "cdp";

    private readonly ICdpHost _host;
    private readonly bool _ownsHost;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, Task<CdpBrowser>> _browsers = new(StringComparer.Ordinal);
    private int _disposed;

    public CdpDriver(CdpOptions? options = null, ICdpHost? host = null, TimeProvider? time = null)
    {
        Options = options ?? new CdpOptions();
        _ownsHost = host is null;
        _host = host ?? new WindowsCdpHost();
        _time = time ?? TimeProvider.System;
        Discovery = new CdpDiscovery(Options, _host, _time);
    }

    public CdpOptions Options { get; }

    public CdpDiscovery Discovery { get; }

    public string Tech => TechName;

    public DriverVocabulary Vocabulary => CdpVocabulary.Vocabulary;

    public GeneratorProfile Generation => CdpVocabulary.Generation;

    /// <summary>The virtual driver root (never shown in the tree).</summary>
    public CdpNode Root => CdpNode.Root;

    public DriverAvailability Availability => Options.Enabled ? Discovery.Availability : DriverAvailability.Unavailable("The cdp driver is disabled (drivers.cdp.enabled: false).");

    /// <summary>For <c>driverStatus.detail</c>: the known endpoints, or the hint how to get one.</summary>
    public string StatusDetail
    {
        get
        {
            if (!Options.Enabled)
            {
                return "disabled in config.json (drivers.cdp.enabled: false)";
            }

            var availability = Availability;
            var known = Discovery.Known;
            return !availability.IsReady || known.Count == 0
                ? availability.Reason ?? CdpDiscovery.MissingEndpointHint
                : string.Join("; ", known.Select(e => $"{e.Endpoint} ({_host.ProcessName(e.ProcessId) ?? "?"} {e.ProcessId}{(e.Browser.Length > 0 ? ", " + e.Browser : "")})"));
        }
    }

    public IEnumerable<SelectorDiagnostic> Check(Segment segment) => CdpVocabulary.Check(segment);

    public bool CanAttachTo(string hostTech) => string.Equals(hostTech, "uia", StringComparison.OrdinalIgnoreCase);

    public ValueTask<INode> GetRootAsync(CancellationToken cancellationToken) => ValueTask.FromResult<INode>(Root);

    public ValueTask<FindResult> FindAsync(INode context, Segment segment, Combinator combinator, CancellationToken cancellationToken) =>
        FindAsync(context, segment, combinator, [], cancellationToken);

    public async ValueTask<FindResult> FindAsync(INode context, Segment segment, Combinator combinator, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(segment);
        if (context is not CdpNode node)
        {
            return FindResult.Empty;
        }

        var needAx = segment.Filters.Any(f => CdpVocabulary.OnDemandKeys.Contains(f.Key)) || keys.Any(CdpVocabulary.OnDemandKeys.Contains);
        if (node.Handle.IsDriverRoot)
        {
            var (pages, skipped) = await AllPagesAsync(cancellationToken).ConfigureAwait(false);
            if (combinator == Combinator.Child)
            {
                return new FindResult(pages.Select(p => (INode)CdpNode.EntryRoot(p, null)).ToArray(), skipped, null);
            }

            var all = new List<INode>();
            var containers = new List<int>();
            var allSkipped = new List<string>(skipped);
            foreach (var page in pages)
            {
                var found = await FindInPageAsync(CdpNode.EntryRoot(page, null), segment, combinator, needAx, cancellationToken).ConfigureAwait(false);
                allSkipped.AddRange(found.Skipped);
                var offset = all.Count;
                all.AddRange(found.Candidates);
                containers.AddRange((found.Containers ?? found.Candidates.Select(_ => -1).ToArray()).Select(i => i < 0 ? -1 : i + offset));
            }

            return new FindResult(all, allSkipped, containers);
        }

        return await FindInPageAsync(node, segment, combinator, needAx, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Entry roots below a UIA host (SPEC-PHASE3 §4.2): <c>&gt;</c> = pages attached to the host's own window, <c>&gt;&gt;</c> = pages
    /// attached to it or a window below it. A host without a window has none (nested hosts are searched by the engine).
    /// </summary>
    public async ValueTask<FindResult> AttachAsync(INode host, Combinator combinator, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host.NativeWindow == 0)
        {
            return FindResult.Empty;
        }

        var (pages, skipped) = await PagesBelowAsync(host.NativeWindow, exact: combinator == Combinator.Child, cancellationToken).ConfigureAwait(false);
        var roots = pages.Select(p => (INode)CdpNode.EntryRoot(p, null)).ToArray();
        return new FindResult(roots, skipped, roots.Select(_ => -1).ToArray());
    }

    public async ValueTask<IReadOnlyList<INode>> GetPathAsync(INode node, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(node);
        var cdp = node as CdpNode ?? throw new ArgumentException($"Not a cdp node: {node.GetType().Name}.", nameof(node));
        return await GetPathAsync(cdp.Handle, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Path from the driver root: root, entry root, …, element (accessible names loaded for models).</summary>
    public async Task<IReadOnlyList<CdpNode>> GetPathAsync(CdpHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            return [Root];
        }

        return await GuardAsync(async () =>
        {
            var (browser, snapshot, dom) = await ResolveAsync(handle, fresh: false, cancellationToken).ConfigureAwait(false);
            var chain = new List<DomNode>();
            for (var current = dom; current is not null; current = current.Parent)
            {
                chain.Add(current);
            }

            chain.Reverse();
            await browser.LoadAccessibilityAsync(chain.Where(n => n.IsControl), cancellationToken).ConfigureAwait(false);

            // Raw-only ancestors (never in the control view) are skipped, the path stays in the view the selectors use.
            return (IReadOnlyList<CdpNode>)chain.Where(n => n.IsControl || ReferenceEquals(n, dom)).Select(n => CdpNode.Of(snapshot, n)).Prepend(Root).ToArray();
        }).ConfigureAwait(false);
    }

    // ---- Inspection (tree, properties, hit test, claims) ----

    /// <summary>Entry roots attached to exactly this window (stitched below its UIA element).</summary>
    public async Task<IReadOnlyList<CdpNode>> GetEntryRootsAsync(long window, CancellationToken cancellationToken)
    {
        var (pages, _) = await PagesBelowAsync(window, exact: true, cancellationToken).ConfigureAwait(false);
        return pages.Select(p => CdpNode.EntryRoot(p, null)).ToArray();
    }

    /// <summary>
    /// Whether pages with a reachable endpoint are attached to this window (SPEC-PHASE3 §3.2 claim <c>supplement</c>, only with an
    /// endpoint). Cheap: a window check, and the discovery result per process is cached.
    /// </summary>
    public async Task<bool> ClaimsAsync(long window, int processId, string className, CancellationToken cancellationToken)
    {
        if (!Options.Enabled || window == 0 ||
            !(className.StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal) || className == "Chrome_RenderWidgetHostHWND"))
        {
            return false;
        }

        var widgets = _host.RenderWidgetsBelow(window).Where(w => w.AttachWindow == window).ToArray();
        if (widgets.Length == 0)
        {
            return false;
        }

        foreach (var pid in widgets.Select(w => w.ProcessId).Append(processId).Distinct())
        {
            if ((await Discovery.ForProcessAsync(pid, cancellationToken).ConfigureAwait(false)).Count > 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Children in the given view (<paramref name="raw"/>: all DOM nodes, else the control view).</summary>
    public async Task<IReadOnlyList<CdpNode>> GetChildrenAsync(CdpHandle handle, bool raw, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            var (pages, _) = await AllPagesAsync(cancellationToken).ConfigureAwait(false);
            return pages.Select(p => CdpNode.EntryRoot(p, null)).ToArray();
        }

        return await GuardAsync(async () =>
        {
            var (_, snapshot, dom) = await ResolveAsync(handle, fresh: false, cancellationToken).ConfigureAwait(false);
            var children = raw ? dom.Children : dom.ControlChildren;
            return (IReadOnlyList<CdpNode>)children.Select(c => CdpNode.Of(snapshot, c)).ToArray();
        }).ConfigureAwait(false);
    }

    /// <summary>Snapshot of one element at most <see cref="CdpBrowser.FreshLifetime"/> old, accessible name included.</summary>
    public async Task<CdpNode> DescribeAsync(CdpHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            return Root;
        }

        return await GuardAsync(async () =>
        {
            var (browser, snapshot, dom) = await ResolveAsync(handle, fresh: true, cancellationToken).ConfigureAwait(false);
            await browser.LoadAccessibilityAsync([dom], cancellationToken).ConfigureAwait(false);
            return CdpNode.Of(snapshot, dom);
        }).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CdpProperty>> GetPropertiesAsync(CdpHandle handle, CancellationToken cancellationToken)
    {
        var node = await DescribeAsync(handle, cancellationToken).ConfigureAwait(false);
        var list = new List<CdpProperty>
        {
            new("Tech", TechName, CdpPropertyKind.String),
            new("Role", node.Role, CdpPropertyKind.String),
        };
        if (node.Dom is { } dom && node.Page is { } page)
        {
            list.Add(new("Name (accessible)", node.GetAttribute(CdpVocabulary.Name), CdpPropertyKind.String));
            list.Add(new("AxRole", dom.AxRole, CdpPropertyKind.String));
            list.Add(new("Text", dom.Text, CdpPropertyKind.String));
            list.Add(new("Frame", node.GetAttribute(CdpVocabulary.Frame), CdpPropertyKind.String));
            list.Add(new("BoundingRectangle", node.Bounds is { } b ? b.ToString() : null, CdpPropertyKind.Rect));
            list.Add(new("IsOffscreen", node.IsOffscreen ? "true" : "false", CdpPropertyKind.Bool));
            if (dom.ShadowRootType is { } shadow)
            {
                list.Add(new("ShadowRootType", shadow, CdpPropertyKind.String));
            }

            list.Add(new("BackendNodeId", dom.BackendNodeId.ToString(CultureInfo.InvariantCulture), CdpPropertyKind.Int));
            list.Add(new("TargetId", dom.TargetId, CdpPropertyKind.String));
            list.Add(new("Page", page.Url, CdpPropertyKind.String));
            list.Add(new("PageTitle", page.Title, CdpPropertyKind.String));
            list.Add(new("Endpoint", "http://" + page.EndpointKey, CdpPropertyKind.String));
            list.Add(new("ProcessId", page.ProcessId.ToString(CultureInfo.InvariantCulture), CdpPropertyKind.Int));
            if (page.Metrics is { } metrics)
            {
                list.Add(new("DevicePixelRatio", metrics.DevicePixelRatio.ToString(CultureInfo.InvariantCulture), CdpPropertyKind.Double));
            }

            if (!node.IsEntryRoot)
            {
                list.AddRange(dom.Attributes.Select(a => new CdpProperty(CdpVocabulary.AttrPrefix + a.Key, a.Value, CdpPropertyKind.String)));
            }
        }

        return list;
    }

    /// <summary>The element at a physical point of a visible page, or <c>null</c> (no Chromium content with an endpoint there).</summary>
    public async Task<CdpNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken)
    {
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

        try
        {
            return await HitAsync(widget, x, y, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsBrowserFailure(ex) || ex is ElementStaleException)
        {
            return null; // the browser went away or the page navigated meanwhile: nothing of this driver there
        }
    }

    private async Task<CdpNode?> HitAsync(RenderWidgetInfo widget, int x, int y, CancellationToken cancellationToken)
    {
        foreach (var endpoint in await Discovery.ForProcessAsync(widget.ProcessId, cancellationToken).ConfigureAwait(false))
        {
            var browser = await BrowserAsync(endpoint, cancellationToken).ConfigureAwait(false);
            if ((await browser.GetPagesAsync().ConfigureAwait(false)).FirstOrDefault(p => p.Widget?.Handle == widget.Handle) is not { } page)
            {
                continue;
            }

            for (var attempt = 0; attempt < 2; attempt++)
            {
                var snapshot = await browser.SnapshotAsync(page, attempt > 0 ? TimeSpan.Zero : CdpBrowser.SnapshotLifetime, cancellationToken, refreshAhead: true).ConfigureAwait(false);
                if (await browser.HitTestAsync(snapshot, x, y, cancellationToken).ConfigureAwait(false) is { } dom)
                {
                    await browser.LoadAccessibilityAsync([dom], cancellationToken).ConfigureAwait(false);
                    return CdpNode.Of(snapshot, dom);
                }
            }
        }

        return null;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (var task in _browsers.Values)
        {
            try
            {
                await (await task.ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // connection never came up
            }
        }

        _browsers.Clear();
        if (_ownsHost && _host is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    // ---- internals ----

    private async Task<FindResult> FindInPageAsync(CdpNode context, Segment segment, Combinator combinator, bool needAx, CancellationToken cancellationToken)
    {
        CdpBrowser browser;
        PageSnapshot snapshot;
        DomNode dom;
        try
        {
            (browser, snapshot, dom) = await ResolveAsync(context.Handle, fresh: false, cancellationToken).ConfigureAwait(false);
        }
        catch (ElementStaleException)
        {
            return FindResult.Empty; // the context vanished
        }
        catch (TimeoutException)
        {
            return new FindResult([], [Describe(context.Page) + " (not responding)"]);
        }
        catch (Exception ex) when (IsBrowserFailure(ex))
        {
            return new FindResult([], [Describe(context.Page) + " (not reachable)"]);
        }

        var anyRole = segment.Role == Segment.AnyRole;
        bool RoleMatches(DomNode n) => anyRole || string.Equals(n.Role, segment.Role, StringComparison.OrdinalIgnoreCase);

        List<DomNode> candidates;
        List<int>? containers = null;
        if (combinator == Combinator.Child)
        {
            candidates = dom.ControlChildren.Where(RoleMatches).ToList();
        }
        else
        {
            candidates = [];
            containers = [];
            var index = new Dictionary<DomNode, int>();
            foreach (var node in dom.Descendants())
            {
                if (!node.IsControl || !RoleMatches(node))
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

        if (needAx && candidates.Count > 0)
        {
            try
            {
                await browser.LoadAccessibilityAsync(candidates, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException || IsBrowserFailure(ex))
            {
                return new FindResult([], [Describe(context.Page) + (ex is TimeoutException ? " (not responding)" : " (not reachable)")]);
            }
        }

        return new FindResult(candidates.Select(c => (INode)CdpNode.Of(snapshot, c)).ToArray(), snapshot.Skipped, containers);
    }

    /// <summary>The machine (windows, processes) as the driver sees it.</summary>
    internal ICdpHost Host => _host;

    /// <summary>Browser, page snapshot and DOM node of a handle; <see cref="ElementStaleException"/> if any of them is gone.</summary>
    private Task<(CdpBrowser Browser, PageSnapshot Snapshot, DomNode Node)> ResolveAsync(CdpHandle handle, bool fresh, CancellationToken cancellationToken) =>
        ResolveAsync(handle, fresh ? CdpBrowser.FreshLifetime : CdpBrowser.SnapshotLifetime, cancellationToken);

    /// <summary>
    /// Browser, page snapshot (at most <paramref name="maxAge"/> old; <see cref="TimeSpan.Zero"/> = a new capture) and DOM node of a
    /// handle, for actions (S21a). <see cref="ElementStaleException"/> if the browser, the page or the node is gone or the page
    /// navigated (other <c>loaderId</c>); a hung page stays a <see cref="TimeoutException"/>.
    /// </summary>
    internal async Task<(CdpBrowser Browser, PageSnapshot Snapshot, DomNode Node)> ResolveAsync(CdpHandle handle, TimeSpan maxAge, CancellationToken cancellationToken)
    {
        if (!_browsers.TryGetValue(handle.EndpointKey, out var task) || !task.IsCompletedSuccessfully || task.Result.IsClosed)
        {
            throw new ElementStaleException("The browser of this element is no longer connected (closed?). Query the tree again.");
        }

        var browser = task.Result;
        try
        {
            var page = (await browser.GetPagesAsync().ConfigureAwait(false)).FirstOrDefault(p => p.TargetId == handle.PageTargetId)
                ?? throw new ElementStaleException("The page of this element was closed.");
            // First the cached snapshot (fresh: at most 100 ms old), then once a new capture.
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var snapshot = await browser.SnapshotAsync(page, attempt > 0 ? TimeSpan.Zero : maxAge, cancellationToken).ConfigureAwait(false);
                var dom = handle.IsEntryRoot ? snapshot.Document : snapshot.Find(handle.TargetId!, handle.BackendNodeId);

                // The same backend id in another document of the target (navigated) is another element.
                if (dom is not null && (handle.IsEntryRoot || dom.Loader == handle.Loader))
                {
                    return (browser, snapshot, dom);
                }
            }

            throw new ElementStaleException("The element is no longer in the page (removed, or the page navigated). Query the tree again.");
        }
        catch (CdpConnectionClosedException ex)
        {
            throw new ElementStaleException("The browser of this element was closed.", ex);
        }
        catch (Exception ex) when (IsBrowserFailure(ex))
        {
            throw new ElementStaleException($"The page of this element is gone ({ex.Message}).", ex);
        }
    }

    /// <summary>Failures that mean "the browser, page or answer is not usable" (not a bug of Uix, not a timeout, not a cancellation).</summary>
    internal static bool IsBrowserFailure(Exception ex) =>
        ex is CdpConnectionClosedException or CdpErrorException or JsonException or KeyNotFoundException or IndexOutOfRangeException or FormatException ||
        (ex is InvalidOperationException && ex is not CdpForbiddenException && ex is not ObjectDisposedException);

    /// <summary>Maps browser failures of an element operation to <see cref="ElementStaleException"/> (timeouts and cancellation pass).</summary>
    private static async Task<T> GuardAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (Exception ex) when (IsBrowserFailure(ex))
        {
            throw new ElementStaleException($"The browser or page of this element is gone ({ex.Message}). Query the tree again.", ex);
        }
    }

    private async Task<CdpBrowser> BrowserAsync(DiscoveredEndpoint endpoint, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var task = _browsers.GetOrAdd(endpoint.Endpoint.Key, _ => ConnectAsync(endpoint));
            try
            {
                var browser = await task.WaitAsync(cancellationToken).ConfigureAwait(false);
                if (!browser.IsClosed)
                {
                    return browser;
                }

                if (_browsers.TryRemove(new KeyValuePair<string, Task<CdpBrowser>>(endpoint.Endpoint.Key, task)))
                {
                    await browser.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Includes timeouts of the connection attempt (a dead loopback port can take ~2 s to refuse on Windows).
                _browsers.TryRemove(new KeyValuePair<string, Task<CdpBrowser>>(endpoint.Endpoint.Key, task));
                Discovery.Forget(endpoint.Endpoint);
                throw new CdpConnectionClosedException($"DevTools endpoint {endpoint.Endpoint} is not reachable: {ex.Message}", ex);
            }
        }

        throw new CdpConnectionClosedException($"DevTools endpoint {endpoint.Endpoint} closed the connection.");
    }

    /// <summary>Connects and forgets the browser again as soon as its connection closes (no cached pages of a closed browser).</summary>
    private async Task<CdpBrowser> ConnectAsync(DiscoveredEndpoint endpoint)
    {
        var browser = await CdpBrowser.ConnectAsync(endpoint, _host, Options, _time, CancellationToken.None).ConfigureAwait(false);
        browser.Closed += closed =>
        {
            foreach (var (key, task) in _browsers)
            {
                if (task.IsCompletedSuccessfully && ReferenceEquals(task.Result, closed))
                {
                    _browsers.TryRemove(new KeyValuePair<string, Task<CdpBrowser>>(key, task));
                }
            }

            Discovery.Forget(closed.Endpoint.Endpoint);
            _ = Task.Run(async () => await closed.DisposeAsync().ConfigureAwait(false));
        };
        return browser;
    }

    /// <summary>Pages of every known endpoint; unreachable endpoints are named as skipped.</summary>
    private async Task<(IReadOnlyList<PageInfo> Pages, IReadOnlyList<string> Skipped)> AllPagesAsync(CancellationToken cancellationToken)
    {
        if (!Options.Enabled)
        {
            return ([], []);
        }

        var endpoints = await Discovery.AllAsync(cancellationToken).ConfigureAwait(false);
        var (pages, skipped) = await PagesOfAsync(endpoints, _ => true, cancellationToken).ConfigureAwait(false);
        return (pages, Discovery.Unreachable.Select(e => $"cdp endpoint {e} (configured) not reachable").Concat(skipped).ToArray());
    }

    private async Task<(IReadOnlyList<PageInfo> Pages, IReadOnlyList<string> Skipped)> PagesBelowAsync(long window, bool exact, CancellationToken cancellationToken)
    {
        if (!Options.Enabled || window == 0)
        {
            return ([], []);
        }

        var widgets = _host.RenderWidgetsBelow(window);
        if (widgets.Count == 0)
        {
            return ([], []);
        }

        var endpoints = new List<DiscoveredEndpoint>();
        foreach (var pid in widgets.Select(w => w.ProcessId).Distinct())
        {
            endpoints.AddRange(await Discovery.ForProcessAsync(pid, cancellationToken).ConfigureAwait(false));
        }

        return await PagesOfAsync(endpoints, p => p.AttachWindow != 0 && (exact ? p.AttachWindow == window : _host.IsSelfOrDescendant(p.AttachWindow, window)), cancellationToken).ConfigureAwait(false);
    }

    private async Task<(IReadOnlyList<PageInfo> Pages, IReadOnlyList<string> Skipped)> PagesOfAsync(
        IEnumerable<DiscoveredEndpoint> endpoints, Func<PageInfo, bool> filter, CancellationToken cancellationToken)
    {
        var results = await Task.WhenAll(endpoints.DistinctBy(e => e.Endpoint.Key).Select(async endpoint =>
        {
            try
            {
                var browser = await BrowserAsync(endpoint, cancellationToken).ConfigureAwait(false);
                return (Pages: (await browser.GetPagesAsync().ConfigureAwait(false)).Where(filter).ToArray(), Skipped: (string?)null);
            }
            catch (Exception ex) when (ex is TimeoutException or ElementStaleException || IsBrowserFailure(ex))
            {
                return (Pages: Array.Empty<PageInfo>(), Skipped: $"cdp endpoint {endpoint.Endpoint} ({_host.ProcessName(endpoint.ProcessId) ?? "?"} {endpoint.ProcessId}) not reachable");
            }
        })).ConfigureAwait(false);
        return (results.SelectMany(r => r.Pages).ToArray(), results.Select(r => r.Skipped).OfType<string>().ToArray());
    }

    private static string Describe(PageInfo? page) => page is null ? "cdp page" : $"cdp page '{(page.Title.Length > 0 ? page.Title : page.Url)}'";

    private static bool Contains(NodeBounds r, int x, int y) => x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;
}
