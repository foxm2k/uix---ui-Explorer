using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Uix.Core.Drivers;

namespace Uix.Driver.Cdp;

public enum DomKind
{
    Document,
    Element,
    ShadowRoot,
    Text,
    Comment,
    Other,
}

/// <summary>A page of a browser and where it is shown (SPEC-PHASE3 §6 "Ziele ↔ Fenster").</summary>
/// <param name="EndpointKey">The browser's endpoint (<see cref="CdpEndpoint.Key"/>).</param>
/// <param name="AttachWindow">Window the page's entry root is attached to (0 = none).</param>
/// <param name="Widget">Render widget that shows the page; <c>null</c> for background tabs.</param>
/// <param name="Metrics">From the window assignment; <c>null</c> if the page did not answer.</param>
public sealed record PageInfo(
    string EndpointKey, string TargetId, string Url, string Title, long AttachWindow, RenderWidgetInfo? Widget, int ProcessId, string? ProcessName,
    PageMetrics? Metrics)
{
    /// <summary>Registry identity of the page's entry root: stable across navigations of the page.</summary>
    public string Identity => $"{EndpointKey}/{TargetId}";
}

/// <summary>
/// One DOM node of a page snapshot (SPEC-PHASE3 §6 vocabulary). Immutable after the snapshot is built, except for the
/// accessibility values that are read on demand (<c>name</c>, <c>axrole</c>).
/// </summary>
public sealed class DomNode
{
    private readonly List<DomNode> _children = [];

    internal DomNode(string targetId, string sessionId, int backendNodeId, DomKind kind, string role, IReadOnlyList<KeyValuePair<string, string>> attributes, string? nodeValue, string frameUrl, string loader = "")
    {
        TargetId = targetId;
        Loader = loader;
        SessionId = sessionId;
        BackendNodeId = backendNodeId;
        Kind = kind;
        Role = role;
        Attributes = attributes;
        NodeValue = nodeValue;
        FrameUrl = frameUrl;
    }

    /// <summary>The target that owns the node: the page, or an out-of-process iframe.</summary>
    public string TargetId { get; }

    /// <summary>
    /// <c>loaderId</c> of the target's document at capture time. Backend node ids are only unique within one renderer process; after
    /// a cross-site navigation the target keeps its id and the ids start again at 1. The loader tells documents apart.
    /// </summary>
    public string Loader { get; }

    /// <summary>DevTools session of <see cref="TargetId"/> (accessibility and hit tests go there).</summary>
    public string SessionId { get; }

    public int BackendNodeId { get; }

    public DomKind Kind { get; }

    /// <summary>Lower-case tag name, <c>document</c>, <c>shadow-root</c>, or <c>#text</c>/<c>#comment</c>/… in the raw view.</summary>
    public string Role { get; }

    /// <summary>HTML attributes, names in lower case, in document order.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Attributes { get; }

    public string? NodeValue { get; }

    /// <summary>URL of the document the node belongs to (key <c>frame</c>).</summary>
    public string FrameUrl { get; }

    public DomNode? Parent { get; private set; }

    /// <summary>Raw children: shadow roots first, then the children, then a frame's document.</summary>
    public IReadOnlyList<DomNode> Children => _children;

    /// <summary>Part of the control view: elements, documents and shadow roots outside <c>head</c>/<c>script</c>/<c>style</c>/<c>template</c>.</summary>
    public bool IsControl { get; internal set; }

    /// <summary>Normalised own text (direct text children), at most <see cref="DomSnapshotBuilder.MaxTextLength"/> characters.</summary>
    public string Text { get; internal set; } = "";

    /// <summary>For <c>iframe</c>/<c>frame</c>: the frame id (equals the target id of an out-of-process iframe).</summary>
    public string? FrameId { get; internal set; }

    public string? ShadowRootType { get; internal set; }

    public NodeBounds? Bounds { get; internal set; }

    public bool IsOffscreen { get; internal set; } = true;

    /// <summary>Visible area for the node's descendants (viewport ∩ frames ∩ scroll containers); only while building.</summary>
    internal NodeBounds? ChildClip { get; set; }

    /// <summary>Pre-order position in the page (document order across frames and shadow roots).</summary>
    public int Order { get; internal set; }

    /// <summary>Accessible name and role, valid once <see cref="AxLoaded"/>.</summary>
    public string? AxName { get; internal set; }

    public string? AxRole { get; internal set; }

    public bool AxLoaded { get; internal set; }

    /// <summary>
    /// Current value of a form field (<c>DOMSnapshot</c> <c>inputValue</c>), for checks and verification of actions; never kept for a
    /// secret field (<see cref="IsSecretField"/>) and never shown in properties or logs.
    /// </summary>
    internal string? InputValue { get; set; }

    /// <summary>A document: its scroll offset in CSS pixels at capture time (hit tests take document coordinates).</summary>
    public (double X, double Y) DocumentScroll { get; internal set; }

    /// <summary><c>option</c>: selected at capture time (<c>optionSelected</c>).</summary>
    public bool IsSelected { get; internal set; }

    /// <summary>Checkbox or radio button: checked at capture time (<c>inputChecked</c>).</summary>
    public bool IsChecked { get; internal set; }

    /// <summary>
    /// A field for secrets (SPEC-PHASE4 §3.6): <c>input[type=password]</c>, or <c>autocomplete</c> with <c>current-password</c>,
    /// <c>new-password</c> or <c>one-time-code</c>.
    /// </summary>
    public bool IsSecretField =>
        Kind == DomKind.Element &&
        ((Role == "input" && string.Equals(GetAttribute("type")?.Trim(), "password", StringComparison.OrdinalIgnoreCase)) ||
         (GetAttribute("autocomplete") is { } autocomplete &&
          autocomplete.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Any(t => t.ToLowerInvariant() is "current-password" or "new-password" or "one-time-code")));

    public string? GetAttribute(string name)
    {
        foreach (var (key, value) in Attributes)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>Control-view children (no hoisting: excluded subtrees are left out entirely).</summary>
    public IEnumerable<DomNode> ControlChildren => _children.Where(c => c.IsControl);

    /// <summary>Descendants in pre-order (document order).</summary>
    public IEnumerable<DomNode> Descendants()
    {
        var stack = new Stack<DomNode>();
        for (var i = _children.Count - 1; i >= 0; i--)
        {
            stack.Push(_children[i]);
        }

        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            for (var i = node._children.Count - 1; i >= 0; i--)
            {
                stack.Push(node._children[i]);
            }
        }
    }

    internal void AddChild(DomNode child)
    {
        child.Parent = this;
        _children.Add(child);
    }

    public override string ToString() => $"{Role} #{BackendNodeId} ({TargetId})";
}

/// <summary>A captured page: DOM tree (frames and shadow roots included) with physical rectangles.</summary>
public sealed class PageSnapshot
{
    private readonly Dictionary<(string Target, int Backend), DomNode> _nodes;

    internal PageSnapshot(PageInfo page, DomNode document, PageMetrics? metrics, Dictionary<(string, int), DomNode> nodes, IReadOnlyList<string> skipped)
    {
        Page = page;
        Document = document;
        Metrics = metrics;
        _nodes = nodes;
        Skipped = skipped;
    }

    public PageInfo Page { get; }

    /// <summary>The main document (the page's entry root).</summary>
    public DomNode Document { get; }

    public PageMetrics? Metrics { get; }

    /// <summary>Frames that did not answer (reported as <c>PartialResult</c>).</summary>
    public IReadOnlyList<string> Skipped { get; }

    public DomNode? Find(string targetId, int backendNodeId) => _nodes.GetValueOrDefault((targetId, backendNodeId));
}

/// <summary>Sends commands of one browser (seam between snapshot building and the connection).</summary>
public interface ICdpSender
{
    Task<JsonElement> SendAsync(string method, JsonObject? parameters, string? sessionId, CancellationToken cancellationToken);

    /// <summary>Attached out-of-process iframes of a session: frame target id → session id.</summary>
    IReadOnlyDictionary<string, string> ChildSessions(string sessionId);
}

/// <summary>
/// Builds a <see cref="PageSnapshot"/> (SPEC-PHASE3 §6): the tree from <c>DOM.getDocument { depth: -1, pierce: true }</c> (open
/// and closed shadow roots, same-origin frames; user-agent shadow roots are left out), the rectangles in one
/// <c>DOMSnapshot.captureSnapshot</c> per session, the frame offsets from <c>DOM.getBoxModel</c> of the owner <c>iframe</c>s,
/// and out-of-process iframes from their own sessions, grafted below their owner.
/// </summary>
public static class DomSnapshotBuilder
{
    public const int MaxTextLength = 200;

    /// <summary>Nesting limit for out-of-process iframes.</summary>
    private const int MaxFrameDepth = 8;

    private static readonly HashSet<string> s_excluded = new(StringComparer.Ordinal) { "head", "script", "style", "template" };

    public static async Task<PageSnapshot> CaptureAsync(ICdpSender sender, PageInfo page, string sessionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(page);
        var metricsTask = sender.SendAsync(CdpMethods.RuntimeEvaluate, MetricsRequest(), sessionId, cancellationToken);
        var context = new CaptureContext(sender, page, cancellationToken);
        var frame = CaptureFrameAsync(context, page.TargetId, sessionId, (0, 0), depth: 0);
        await Task.WhenAll(metricsTask, frame).ConfigureAwait(false);
        var metrics = PageMetrics.FromEvaluateResult(metricsTask.Result);
        var root = frame.Result ?? throw new ElementStaleException($"The page '{page.Title}' has no document.");
        context.Metrics = metrics;

        // Order and geometry in one pass over the whole (grafted) tree.
        var order = 0;
        foreach (var node in new[] { root }.Concat(root.Descendants()))
        {
            node.Order = order++;
            context.ApplyBounds(node);
            context.ApplyFormState(node);
        }

        // DOM.getDocument switched the DOM agent on (it would stream every mutation of the page to Uix); the rest works without it.
        await Task.WhenAll(context.Frames.Select(f => DisableDomAsync(sender, f.SessionId))).ConfigureAwait(false);
        return new PageSnapshot(page, root, metrics, new Dictionary<(string, int), DomNode>(context.Nodes), context.Skipped);
    }

    private static async Task DisableDomAsync(ICdpSender sender, string sessionId)
    {
        try
        {
            await sender.SendAsync(CdpMethods.DomDisable, null, sessionId, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or CdpErrorException or CdpConnectionClosedException)
        {
            // best effort
        }
    }

    /// <summary>The fixed <c>Runtime.evaluate</c> request for <see cref="CdpExpressions.ViewportMetrics"/>.</summary>
    public static JsonObject MetricsRequest() => new()
    {
        ["expression"] = CdpExpressions.ViewportMetrics,
        ["returnByValue"] = true,
        ["throwOnSideEffect"] = true,
    };

    private static async Task<DomNode?> CaptureFrameAsync(CaptureContext context, string targetId, string sessionId, (double X, double Y)? offset, int depth)
    {
        var documentTask = context.Sender.SendAsync(CdpMethods.DomGetDocument, new JsonObject { ["depth"] = -1, ["pierce"] = true }, sessionId, context.CancellationToken);
        var snapshotTask = context.Sender.SendAsync(CdpMethods.DomSnapshotCaptureSnapshot, new JsonObject { ["computedStyles"] = new JsonArray("overflow-x", "overflow-y") }, sessionId, context.CancellationToken);
        var frameTreeTask = context.Sender.SendAsync(CdpMethods.PageGetFrameTree, null, sessionId, context.CancellationToken);
        await Task.WhenAll(documentTask, snapshotTask, frameTreeTask).ConfigureAwait(false);
        var loader = frameTreeTask.Result.TryGetProperty("frameTree", out var tree) && tree.TryGetProperty("frame", out var mainFrame) &&
                     mainFrame.TryGetProperty("loaderId", out var loaderId) ? loaderId.GetString() ?? "" : "";
        var document = documentTask.Result;
        var snapshot = snapshotTask.Result;
        if (!document.TryGetProperty("root", out var rootJson))
        {
            return null;
        }

        var frame = new FrameScope(targetId, sessionId, loader);
        var root = Parse(context, frame, rootJson, frameUrl: "", currentDocument: 0, excluded: false);
        if (root is null)
        {
            return null;
        }

        frame.ReadLayout(snapshot);
        context.Frames.Add(frame);

        // Offsets: the session's root document gets the given offset; same-origin frame documents add their owner's content box.
        frame.Offsets[root.BackendNodeId] = offset;
        var sameOrigin = frame.Owners.Where(o => o.Document is not null).Select(async o =>
            (o.Document!.BackendNodeId, Box: offset is { } off && await ContentBoxAsync(context, sessionId, o.Owner).ConfigureAwait(false) is { } box ? (off.X + box.X, off.Y + box.Y) : ((double, double)?)null));
        foreach (var (document2, box) in await Task.WhenAll(sameOrigin).ConfigureAwait(false))
        {
            frame.Offsets[document2] = box;
        }

        // Out-of-process iframes: own session, grafted below the owner.
        if (depth < MaxFrameDepth)
        {
            var children = context.Sender.ChildSessions(sessionId);
            var oopifs = frame.Owners
                .Where(o => o.Document is null && o.Owner.FrameId is { } id && children.ContainsKey(id))
                .Select(async o =>
                {
                    var childSession = children[o.Owner.FrameId!];
                    try
                    {
                        var box = offset is { } off && await ContentBoxAsync(context, sessionId, o.Owner).ConfigureAwait(false) is { } b ? (off.X + b.X, off.Y + b.Y) : ((double, double)?)null;
                        return (o.Owner, Document: await CaptureFrameAsync(context, o.Owner.FrameId!, childSession, box, depth + 1).ConfigureAwait(false));
                    }
                    catch (Exception ex) when (ex is TimeoutException or CdpErrorException)
                    {
                        context.AddSkipped($"cdp frame {o.Owner.GetAttribute("src") ?? o.Owner.FrameId} ({(ex is TimeoutException ? "not responding" : ex.Message)})");
                        return (o.Owner, Document: (DomNode?)null);
                    }
                });
            foreach (var (owner, child) in await Task.WhenAll(oopifs).ConfigureAwait(false))
            {
                if (child is not null)
                {
                    owner.AddChild(child);
                }
            }
        }

        return root;
    }

    private static async Task<(double X, double Y)?> ContentBoxAsync(CaptureContext context, string sessionId, DomNode owner)
    {
        try
        {
            var box = await context.Sender.SendAsync(CdpMethods.DomGetBoxModel, new JsonObject { ["backendNodeId"] = owner.BackendNodeId }, sessionId, context.CancellationToken).ConfigureAwait(false);
            return box.TryGetProperty("model", out var model) && model.TryGetProperty("content", out var content) ? CdpGeometry.QuadOrigin(content) : null;
        }
        catch (CdpErrorException)
        {
            return null; // no box (display: none)
        }
    }

    private static DomNode? Parse(CaptureContext context, FrameScope frame, JsonElement json, string frameUrl, int currentDocument, bool excluded)
    {
        var nodeType = json.TryGetProperty("nodeType", out var t) ? t.GetInt32() : 0;
        var backend = json.TryGetProperty("backendNodeId", out var b) ? b.GetInt32() : 0;
        var nodeName = json.TryGetProperty("nodeName", out var n) ? n.GetString() ?? "" : "";
        var localName = json.TryGetProperty("localName", out var l) ? l.GetString() ?? "" : "";
        string? shadowType = json.TryGetProperty("shadowRootType", out var s) ? s.GetString() : null;
        if (shadowType == "user-agent")
        {
            return null; // user-agent shadow DOM (inside <input>, <video>, …) is not shown
        }

        var (kind, role) = nodeType switch
        {
            9 => (DomKind.Document, "document"),
            11 => shadowType is not null ? (DomKind.ShadowRoot, "shadow-root") : (DomKind.Other, "#document-fragment"),
            1 => (DomKind.Element, (localName.Length > 0 ? localName : nodeName).ToLowerInvariant()),
            3 => (DomKind.Text, "#text"),
            8 => (DomKind.Comment, "#comment"),
            10 => (DomKind.Other, "#doctype"),
            4 => (DomKind.Other, "#cdata"),
            _ => (DomKind.Other, "#" + nodeName.TrimStart('#').ToLowerInvariant()),
        };
        if (kind == DomKind.Document && json.TryGetProperty("documentURL", out var url))
        {
            frameUrl = url.GetString() ?? frameUrl;
            currentDocument = backend;
        }

        var node = new DomNode(frame.TargetId, frame.SessionId, backend, kind, role, Attributes(json), json.TryGetProperty("nodeValue", out var v) ? v.GetString() : null, frameUrl, frame.Loader)
        {
            ShadowRootType = shadowType,
        };
        var excludedHere = excluded || (kind == DomKind.Element && s_excluded.Contains(role));
        node.IsControl = !excludedHere && kind is DomKind.Document or DomKind.Element or DomKind.ShadowRoot;
        context.Nodes[(frame.TargetId, backend)] = node;
        frame.DocumentOf[backend] = currentDocument;

        if (json.TryGetProperty("shadowRoots", out var shadows))
        {
            foreach (var shadow in shadows.EnumerateArray())
            {
                if (Parse(context, frame, shadow, frameUrl, currentDocument, excludedHere) is { } child)
                {
                    node.AddChild(child);
                }
            }
        }

        if (json.TryGetProperty("children", out var children))
        {
            foreach (var childJson in children.EnumerateArray())
            {
                if (Parse(context, frame, childJson, frameUrl, currentDocument, excludedHere) is { } child)
                {
                    node.AddChild(child);
                }
            }
        }

        if (kind == DomKind.Element && json.TryGetProperty("frameId", out var frameId))
        {
            node.FrameId = frameId.GetString();
        }

        DomNode? contentDocument = null;
        if (json.TryGetProperty("contentDocument", out var content) && Parse(context, frame, content, frameUrl, currentDocument, excludedHere) is { } doc)
        {
            node.AddChild(doc);
            contentDocument = doc;
        }

        if (node.FrameId is not null)
        {
            frame.Owners.Add((node, contentDocument));
        }

        node.Text = OwnText(node);
        return node;
    }

    private static List<KeyValuePair<string, string>> Attributes(JsonElement json)
    {
        var result = new List<KeyValuePair<string, string>>();
        if (json.TryGetProperty("attributes", out var attributes) && attributes.ValueKind == JsonValueKind.Array)
        {
            for (var i = 0; i + 1 < attributes.GetArrayLength(); i += 2)
            {
                result.Add(new(attributes[i].GetString()!.ToLowerInvariant(), attributes[i + 1].GetString() ?? ""));
            }
        }

        return result;
    }

    /// <summary>The direct text children, whitespace collapsed, cut to <see cref="MaxTextLength"/>.</summary>
    internal static string OwnText(DomNode node)
    {
        if (node.Kind != DomKind.Element)
        {
            return "";
        }

        var builder = new StringBuilder();
        foreach (var child in node.Children)
        {
            if (child.Kind == DomKind.Text && child.NodeValue is { } text)
            {
                builder.Append(text).Append(' ');
            }
        }

        var normalized = string.Join(' ', builder.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return normalized.Length > MaxTextLength ? normalized[..MaxTextLength] : normalized;
    }

    /// <summary>One session's documents: their layout rectangles, scroll offsets and frame offsets.</summary>
    private sealed class FrameScope(string targetId, string sessionId, string loader)
    {
        public string TargetId { get; } = targetId;

        public string Loader { get; } = loader;

        public string SessionId { get; } = sessionId;

        /// <summary>Node → its document (backend ids).</summary>
        public Dictionary<int, int> DocumentOf { get; } = [];

        /// <summary>Document → CSS offset of its viewport in the main viewport (<c>null</c> = unknown, no rectangles).</summary>
        public Dictionary<int, (double X, double Y)?> Offsets { get; } = [];

        public Dictionary<int, (double X, double Y)> Scroll { get; } = [];

        public Dictionary<int, (double X, double Y, double W, double H)> Layout { get; } = [];

        public List<(DomNode Owner, DomNode? Document)> Owners { get; } = [];

        /// <summary>Elements whose <c>overflow</c> is not <c>visible</c>: they clip their descendants (scroll containers).</summary>
        public HashSet<int> Clips { get; } = [];

        /// <summary>Form state: current values (<c>inputValue</c>), checked inputs and selected options.</summary>
        public Dictionary<int, string> Values { get; } = [];

        public HashSet<int> Checked { get; } = [];

        public HashSet<int> Selected { get; } = [];

        public void ReadLayout(JsonElement snapshot)
        {
            if (!snapshot.TryGetProperty("documents", out var documents))
            {
                return;
            }

            var strings = snapshot.TryGetProperty("strings", out var table) ? table : default;

            foreach (var document in documents.EnumerateArray())
            {
                if (!document.TryGetProperty("nodes", out var nodes) || !nodes.TryGetProperty("backendNodeId", out var ids) || ids.GetArrayLength() == 0)
                {
                    continue;
                }

                ReadFormState(this, nodes, ids, strings);
                var sx = document.TryGetProperty("scrollOffsetX", out var x) ? x.GetDouble() : 0;
                var sy = document.TryGetProperty("scrollOffsetY", out var y) ? y.GetDouble() : 0;
                Scroll[ids[0].GetInt32()] = (sx, sy);
                if (!document.TryGetProperty("layout", out var layout) || !layout.TryGetProperty("nodeIndex", out var index) || !layout.TryGetProperty("bounds", out var bounds))
                {
                    continue;
                }

                var styles = layout.TryGetProperty("styles", out var st) ? st : default;
                for (var i = 0; i < index.GetArrayLength() && i < bounds.GetArrayLength(); i++)
                {
                    var r = bounds[i];
                    if (r.GetArrayLength() < 4)
                    {
                        continue;
                    }

                    var id = ids[index[i].GetInt32()].GetInt32();
                    Layout[id] = (r[0].GetDouble(), r[1].GetDouble(), r[2].GetDouble(), r[3].GetDouble());
                    if (styles.ValueKind == JsonValueKind.Array && i < styles.GetArrayLength() && strings.ValueKind == JsonValueKind.Array &&
                        styles[i].EnumerateArray().Any(v => v.GetInt32() is var k && k >= 0 && k < strings.GetArrayLength() && strings[k].GetString() is { } o && o != "visible"))
                    {
                        Clips.Add(id);
                    }
                }
            }
        }
    }

    /// <summary>Rare data of one document's node tree (<c>inputValue</c>, <c>inputChecked</c>, <c>optionSelected</c>).</summary>
    private static void ReadFormState(FrameScope frame, JsonElement nodes, JsonElement ids, JsonElement strings)
    {
        int Id(JsonElement index) => index.GetInt32() is var i && i >= 0 && i < ids.GetArrayLength() ? ids[i].GetInt32() : -1;
        if (nodes.TryGetProperty("inputValue", out var values) && values.TryGetProperty("index", out var valueIndex) &&
            values.TryGetProperty("value", out var valueStrings) && strings.ValueKind == JsonValueKind.Array)
        {
            for (var i = 0; i < valueIndex.GetArrayLength() && i < valueStrings.GetArrayLength(); i++)
            {
                var s = valueStrings[i].GetInt32();
                if (Id(valueIndex[i]) is var id and >= 0 && s >= 0 && s < strings.GetArrayLength())
                {
                    frame.Values[id] = strings[s].GetString() ?? "";
                }
            }
        }

        foreach (var (property, set) in new[] { ("inputChecked", frame.Checked), ("optionSelected", frame.Selected) })
        {
            if (nodes.TryGetProperty(property, out var flags) && flags.TryGetProperty("index", out var index))
            {
                foreach (var entry in index.EnumerateArray())
                {
                    if (Id(entry) is var id and >= 0)
                    {
                        set.Add(id);
                    }
                }
            }
        }
    }

    private sealed class CaptureContext(ICdpSender sender, PageInfo page, CancellationToken cancellationToken)
    {
        private readonly List<string> _skipped = [];

        public ICdpSender Sender { get; } = sender;

        public PageInfo Page { get; } = page;

        public CancellationToken CancellationToken { get; } = cancellationToken;

        public ConcurrentDictionary<(string, int), DomNode> Nodes { get; } = new();

        public ConcurrentBag<FrameScope> Frames { get; } = [];

        public PageMetrics? Metrics { get; set; }

        public IReadOnlyList<string> Skipped => _skipped;

        public void AddSkipped(string what)
        {
            lock (_skipped)
            {
                _skipped.Add(what);
            }
        }

        /// <summary>Form state from the snapshot; the value of a secret field is never kept (SPEC-PHASE4 §3.6).</summary>
        public void ApplyFormState(DomNode node)
        {
            if (node.Kind != DomKind.Element || Frames.FirstOrDefault(f => f.TargetId == node.TargetId) is not { } frame)
            {
                return;
            }

            node.InputValue = !node.IsSecretField && frame.Values.TryGetValue(node.BackendNodeId, out var value) ? value : null;
            node.IsChecked = frame.Checked.Contains(node.BackendNodeId);
            node.IsSelected = frame.Selected.Contains(node.BackendNodeId);
        }

        /// <summary>
        /// Physical rectangle and <c>isOffscreen</c>: a hidden page, no layout box (<c>display: none</c>) or nothing visible inside
        /// the clip of the viewport, the enclosing frames and scroll containers (<c>overflow</c> not <c>visible</c>) → offscreen.
        /// Called in pre-order, so the parent's clip is known.
        /// </summary>
        public void ApplyBounds(DomNode node)
        {
            node.Bounds = null;
            node.IsOffscreen = true;
            node.ChildClip = node.Parent?.ChildClip ?? Page.Widget?.Viewport;
            if (Metrics is not { Visible: true } metrics || Page.Widget is not { } widget)
            {
                return;
            }

            var frame = Frames.FirstOrDefault(f => f.TargetId == node.TargetId && f.Layout.ContainsKey(node.BackendNodeId));
            if (frame is null || !frame.Layout.TryGetValue(node.BackendNodeId, out var r) ||
                !frame.DocumentOf.TryGetValue(node.BackendNodeId, out var document) ||
                !frame.Offsets.TryGetValue(document, out var offset) || offset is not { } off)
            {
                return;
            }

            var scroll = frame.Scroll.GetValueOrDefault(document);
            if (node.Kind == DomKind.Document)
            {
                var own = frame.Scroll.GetValueOrDefault(node.BackendNodeId);
                node.DocumentScroll = (own.X / metrics.DevicePixelRatio, own.Y / metrics.DevicePixelRatio);
                scroll = (0, 0); // a document's own box is its viewport
            }

            var css = CdpGeometry.SnapshotToCss(r.X, r.Y, r.W, r.H, scroll.X, scroll.Y, off.X, off.Y, metrics.DevicePixelRatio);
            var bounds = CdpGeometry.ToPhysical(css.X, css.Y, css.Width, css.Height, metrics, widget.Viewport.X, widget.Viewport.Y);
            node.Bounds = bounds;
            var clip = node.ChildClip ?? widget.Viewport;
            node.IsOffscreen = !CdpGeometry.Intersects(bounds, clip);
            if (node.Kind == DomKind.Document || frame.Clips.Contains(node.BackendNodeId))
            {
                node.ChildClip = CdpGeometry.Intersection(clip, bounds);
            }
        }
    }
}
