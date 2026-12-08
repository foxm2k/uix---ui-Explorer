using Uix.Core.Drivers;
using Uix.Driver.Cdp;
using Uix.Protocol.Bridge;

namespace Uix.Driver.Web;

/// <summary>
/// A tab of a web session and where it is shown (SPEC-PHASE6 §7): the render widget whose client area is its viewport, and the window
/// its entry root is attached to (same rules as CDP pages, <see cref="PageWindowMapper"/>).
/// </summary>
/// <param name="SessionKey">The session (<c>browserPid-profileId</c>).</param>
/// <param name="Widget"><c>null</c> for background tabs, minimised windows and tabs without a known size.</param>
public sealed record WebPage(
    string SessionKey, int TabId, int WindowId, string Url, string Title, bool Active, long AttachWindow, RenderWidgetInfo? Widget, int ProcessId,
    string? ProcessName)
{
    /// <summary>Registry identity of the tab's entry root: stable across navigations of the tab.</summary>
    public string Identity => $"{SessionKey}/{TabId}";
}

/// <summary>One DOM node of a tab snapshot (CDP vocabulary): built from the extension's frames, immutable afterwards.</summary>
public sealed class WebElement
{
    private readonly List<WebElement> _children = [];

    internal WebElement(int frameId, string documentId, int index, BridgeNodeKind kind, string role, IReadOnlyList<KeyValuePair<string, string>> attributes, string frameUrl)
    {
        FrameId = frameId;
        DocumentId = documentId;
        Index = index;
        Kind = kind;
        Role = role;
        Attributes = attributes;
        FrameUrl = frameUrl;
    }

    /// <summary>Chromium frame id of the document the node belongs to (0 = main frame).</summary>
    public int FrameId { get; }

    /// <summary>Chromium document id (<c>webNavigation</c>): a navigation of the frame gives a new one, old elements go stale.</summary>
    public string DocumentId { get; }

    /// <summary>Stable index of the node within its document (the content script's node table).</summary>
    public int Index { get; }

    public BridgeNodeKind Kind { get; }

    public string Role { get; }

    /// <summary>HTML attributes, names in lower case, in document order (the <c>value</c> attribute of a secret field is never sent).</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Attributes { get; }

    /// <summary>URL of the document (browser side, <c>webNavigation</c>; key <c>frame</c>).</summary>
    public string FrameUrl { get; }

    public WebElement? Parent { get; private set; }

    /// <summary>Raw children: shadow root first, then the children, then a frame's document.</summary>
    public IReadOnlyList<WebElement> Children => _children;

    public bool IsControl { get; internal set; }

    public string Text { get; internal set; } = "";

    public string? NodeValue { get; internal set; }

    /// <summary>Accessible name approximation of the extension (SPEC-PHASE6 §6.1).</summary>
    public string? AxName { get; internal set; }

    public string? AxRole { get; internal set; }

    public string? ShadowRootType { get; internal set; }

    /// <summary>A secret field (password, one-time code): its value is never read.</summary>
    public bool IsSensitive { get; internal set; }

    /// <summary>A checked checkbox or radio button (live state from the extension, S29b).</summary>
    public bool IsChecked { get; internal set; }

    /// <summary>A selected <c>option</c> (live state, S29b).</summary>
    public bool IsSelected { get; internal set; }

    public NodeBounds? Bounds { get; internal set; }

    public bool IsOffscreen { get; internal set; } = true;

    /// <summary>Pre-order position in the tab (document order across frames and shadow roots).</summary>
    public int Order { get; internal set; }

    internal BridgeRect? CssRect { get; init; }

    internal BridgeRect? ContentBox { get; init; }

    internal int? ChildFrameId { get; init; }

    internal bool Clips { get; init; }

    internal NodeBounds? ChildClip { get; set; }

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

    public IEnumerable<WebElement> ControlChildren => _children.Where(c => c.IsControl);

    /// <summary>Descendants in pre-order.</summary>
    public IEnumerable<WebElement> Descendants()
    {
        var stack = new Stack<WebElement>();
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

    internal void AddChild(WebElement child)
    {
        child.Parent = this;
        _children.Add(child);
    }

    public override string ToString() => $"{Role} #{Index} (frame {FrameId})";
}

/// <summary>A captured tab: the main document with all linked frames and shadow roots, physical rectangles.</summary>
public sealed class WebPageSnapshot
{
    private readonly Dictionary<(int Frame, int Index), WebElement> _nodes;

    internal WebPageSnapshot(WebPage page, WebElement? document, PageMetrics? metrics, Dictionary<(int, int), WebElement> nodes, IReadOnlyList<string> skipped, IReadOnlyDictionary<int, string> documents)
    {
        Page = page;
        Document = document;
        Metrics = metrics;
        _nodes = nodes;
        Skipped = skipped;
        Documents = documents;
    }

    public WebPage Page { get; }

    /// <summary>The main document; <c>null</c> if the tab could not be read (no site access, not scriptable).</summary>
    public WebElement? Document { get; }

    public PageMetrics? Metrics { get; }

    /// <summary>Unreadable frames or the reason the page could not be read (reported as <c>PartialResult</c>).</summary>
    public IReadOnlyList<string> Skipped { get; }

    /// <summary>Frame id → document id at capture time.</summary>
    public IReadOnlyDictionary<int, string> Documents { get; }

    public WebElement? Find(int frameId, int index) => _nodes.GetValueOrDefault((frameId, index));
}

/// <summary>
/// Builds a <see cref="WebPageSnapshot"/> from <c>dom.snapshot</c> (SPEC-PHASE6 §5.3, §7). Frames are grafted below the frame element
/// that the handshake linked to them; rectangles are CSS pixels of each frame's viewport, moved by the content boxes of the enclosing
/// frame elements into the main viewport and converted with the main frame's metrics and the render widget's origin
/// (<see cref="CdpGeometry.ToPhysical"/>). Visibility follows CDP: viewport ∩ frames ∩ clipping elements.
/// </summary>
public static class WebSnapshotBuilder
{
    public const int MaxTextLength = 200;

    private static readonly HashSet<string> s_excluded = new(StringComparer.Ordinal) { "head", "script", "style", "template" };

    public static WebPageSnapshot Build(WebPage page, DomSnapshotResult result)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(result);
        var skipped = new List<string>(result.Skipped ?? []);
        if (result.Truncated)
        {
            skipped.Add($"web page '{Describe(page)}' (snapshot cut at the node limit)");
        }

        var nodes = new Dictionary<(int, int), WebElement>();
        var documents = new Dictionary<int, WebElement>();
        var frames = result.Frames.GroupBy(f => f.FrameId).Select(g => g.First()).ToDictionary(f => f.FrameId);
        foreach (var frame in frames.Values)
        {
            if (BuildFrame(frame, nodes) is { } document)
            {
                documents[frame.FrameId] = document;
            }
        }

        if (!documents.TryGetValue(0, out var main))
        {
            return new WebPageSnapshot(page, null, null, nodes, skipped, frames.ToDictionary(f => f.Key, f => f.Value.DocumentId));
        }

        // Graft linked frames below their owners (an owner's frame must be the frame's parent; nothing is grafted twice).
        var grafted = new HashSet<int> { 0 };
        foreach (var owner in nodes.Values.Where(n => n.ChildFrameId is not null).OrderBy(n => n.FrameId).ThenBy(n => n.Index).ToArray())
        {
            var child = owner.ChildFrameId!.Value;
            if (frames.TryGetValue(child, out var childFrame) && childFrame.ParentFrameId == owner.FrameId && documents.TryGetValue(child, out var childDocument) && grafted.Add(child))
            {
                owner.AddChild(childDocument);
            }
        }

        foreach (var frame in frames.Values.Where(f => !grafted.Contains(f.FrameId)).OrderBy(f => f.FrameId))
        {
            skipped.Add($"web frame {frame.Url} (not linked to its frame element)");
        }

        var main0 = frames[0].Metrics;
        var metrics = new PageMetrics(main0.DevicePixelRatio, main0.OffsetX, main0.OffsetY, main0.Scale, main0.Visible, main0.InnerWidth, main0.InnerHeight);
        var visible = metrics is { Visible: true, DevicePixelRatio: > 0, Scale: > 0 } && page.Widget is not null;
        var offsets = new Dictionary<int, (double X, double Y)> { [0] = (0, 0) };
        var order = 0;
        foreach (var node in new[] { main }.Concat(main.Descendants()))
        {
            node.Order = order++;
            if (node.Kind == BridgeNodeKind.Document && node.FrameId != 0 && node.Parent is { ContentBox: { } box } owner && offsets.TryGetValue(owner.FrameId, out var parentOffset))
            {
                offsets[node.FrameId] = (parentOffset.X + box.X, parentOffset.Y + box.Y);
            }

            ApplyBounds(node, page, metrics, visible, offsets);
        }

        // Nodes of frames that were not grafted are not part of the tab's tree.
        foreach (var key in nodes.Keys.Where(k => !grafted.Contains(k.Item1)).ToArray())
        {
            nodes.Remove(key);
        }

        return new WebPageSnapshot(page, main, metrics, nodes, skipped, frames.ToDictionary(f => f.Key, f => f.Value.DocumentId));
    }

    private static WebElement? BuildFrame(BridgeFrame frame, Dictionary<(int, int), WebElement> nodes)
    {
        WebElement? document = null;
        var local = new Dictionary<int, (WebElement Element, bool Excluded)>();
        foreach (var n in frame.Nodes)
        {
            if (local.ContainsKey(n.Index))
            {
                continue; // malformed: duplicate index
            }

            var attributes = (n.Attributes ?? []).Select(a => new KeyValuePair<string, string>(a.Name.ToLowerInvariant(), a.Value)).ToArray();
            var element = new WebElement(frame.FrameId, frame.DocumentId, n.Index, n.Kind, Role(n), attributes, frame.Url)
            {
                CssRect = n.Rect,
                ContentBox = n.ContentBox,
                ChildFrameId = n.ChildFrameId,
                Clips = n.Clips,
            };
            element.NodeValue = n.Kind is BridgeNodeKind.Text or BridgeNodeKind.Comment ? n.NodeValue : null;
            element.AxName = string.IsNullOrEmpty(n.Name) ? null : n.Name;
            element.AxRole = string.IsNullOrEmpty(n.AxRole) ? null : n.AxRole;
            element.ShadowRootType = n.Kind == BridgeNodeKind.ShadowRoot ? n.ShadowRootType : null;
            element.IsSensitive = n.Sensitive;
            element.IsChecked = n.Checked;
            element.IsSelected = n.Selected;
            element.Text = n.Text is { } text ? (text.Length > MaxTextLength ? text[..MaxTextLength] : text) : "";

            var parentExcluded = false;
            if (n.Parent < 0 || document is null)
            {
                if (document is not null || n.Kind != BridgeNodeKind.Document)
                {
                    continue; // a second root or a root that is no document
                }

                document = element;
            }
            else if (local.TryGetValue(n.Parent, out var parent))
            {
                parent.Element.AddChild(element);
                parentExcluded = parent.Excluded;
            }
            else
            {
                continue; // parent not (yet) known: nodes come in pre-order, so this is malformed
            }

            var excluded = parentExcluded || (n.Kind == BridgeNodeKind.Element && s_excluded.Contains(element.Role));
            element.IsControl = !excluded && n.Kind is BridgeNodeKind.Document or BridgeNodeKind.Element or BridgeNodeKind.ShadowRoot;
            local[n.Index] = (element, excluded);
            nodes[(frame.FrameId, n.Index)] = element;
        }

        return document;
    }

    /// <summary>Canonical role: lower-case tag, <c>document</c>, <c>shadow-root</c>, <c>#text</c>/… (as the extension sends, checked).</summary>
    private static string Role(BridgeNode node) => node.Kind switch
    {
        BridgeNodeKind.Document => "document",
        BridgeNodeKind.ShadowRoot => "shadow-root",
        BridgeNodeKind.Text => "#text",
        BridgeNodeKind.Comment => "#comment",
        _ => node.Role.ToLowerInvariant(),
    };

    private static void ApplyBounds(WebElement node, WebPage page, PageMetrics metrics, bool visible, Dictionary<int, (double X, double Y)> offsets)
    {
        node.Bounds = null;
        node.IsOffscreen = true;
        node.ChildClip = node.Parent?.ChildClip ?? page.Widget?.Viewport;
        if (!visible || node.CssRect is not { } r || !offsets.TryGetValue(node.FrameId, out var offset))
        {
            return;
        }

        var widget = page.Widget!;
        var bounds = node.Kind == BridgeNodeKind.Document && node.FrameId == 0
            ? widget.Viewport
            : CdpGeometry.ToPhysical(offset.X + r.X, offset.Y + r.Y, r.Width, r.Height, metrics, widget.Viewport.X, widget.Viewport.Y);
        node.Bounds = bounds;
        var clip = node.ChildClip ?? widget.Viewport;
        node.IsOffscreen = !CdpGeometry.Intersects(bounds, clip);
        if (node.Kind == BridgeNodeKind.Document || node.Clips)
        {
            node.ChildClip = CdpGeometry.Intersection(clip, bounds);
        }
    }

    internal static string Describe(WebPage page) => page.Title.Length > 0 ? page.Title : page.Url;
}
