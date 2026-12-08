using System.Text.RegularExpressions;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Core.Selectors.Generation;

namespace Uix.Driver.Cdp;

/// <summary>
/// Opaque reference to a CDP element (SPEC-PHASE3 §3.3 identity <c>endpoint/targetId/backendNodeId</c>): pure data, nothing to
/// release. <see cref="TargetId"/> <c>null</c> = the page's entry root (its <c>#document</c>, stable across navigations);
/// <see cref="EndpointKey"/> empty = the driver's virtual root.
/// </summary>
/// <param name="TargetId">The target that owns the node: the page or an out-of-process iframe.</param>
/// <param name="Loader">
/// <c>loaderId</c> of the target's document: after a cross-site navigation the target keeps its id and backend node ids start
/// again at 1, so an old handle must not resolve to a node of the new document (→ <c>ElementStale</c>).
/// </param>
public sealed record CdpHandle(string EndpointKey, string PageTargetId, string? TargetId, int BackendNodeId, string Loader = "")
{
    public static CdpHandle DriverRoot { get; } = new("", "", null, 0);

    public bool IsDriverRoot => EndpointKey.Length == 0;

    public bool IsEntryRoot => !IsDriverRoot && TargetId is null;

    public static CdpHandle EntryRoot(PageInfo page) => new(page.EndpointKey, page.TargetId, null, 0);

    public string Identity => IsDriverRoot ? "#cdp" : IsEntryRoot ? $"{EndpointKey}/{PageTargetId}" : $"{EndpointKey}/{TargetId}/{Loader}/{BackendNodeId}";
}

/// <summary>A CDP element as the selector engine sees it: a snapshot (attribute reads never call the browser).</summary>
public sealed partial class CdpNode : INode
{
    private readonly NodeBounds? _bounds;

    private CdpNode(CdpHandle handle, string role, DomNode? dom, PageInfo? page, NodeBounds? bounds, bool offscreen)
    {
        Handle = handle;
        Role = role;
        Dom = dom;
        Page = page;
        _bounds = bounds;
        IsOffscreen = offscreen;
    }

    public CdpHandle Handle { get; }

    /// <summary>The DOM node (for an entry root: the page's main document); <c>null</c> for the driver root.</summary>
    public DomNode? Dom { get; }

    /// <summary>The page; <c>null</c> for the driver root.</summary>
    public PageInfo? Page { get; }

    public string Tech => CdpDriver.TechName;

    public string Role { get; }

    public string Identity => Handle.Identity;

    public NodeBounds? Bounds => _bounds;

    public bool IsOffscreen { get; }

    /// <summary>Entry roots carry the window they are attached to (SPEC-PHASE3 §3.4).</summary>
    public long NativeWindow => Handle.IsEntryRoot ? Page!.AttachWindow : 0;

    public bool IsEntryRoot => Handle.IsEntryRoot;

    /// <summary>Addressable <c>attr.*</c> keys (identifier names only; <c>style</c> is left out of models).</summary>
    public IReadOnlyList<string> NamespacedKeys =>
        Dom is null || IsEntryRoot
            ? []
            : Dom.Attributes.Select(a => a.Key).Where(k => k != "style" && IdentName().IsMatch(k)).Distinct().Select(k => CdpVocabulary.AttrPrefix + k).ToArray();

    /// <summary>
    /// Short label for trees and overlays (not the selector key <c>name</c>, which is the accessible name and read on demand):
    /// <c>aria-label</c>, own text, <c>title</c>, <c>alt</c>, <c>placeholder</c>; the page title for entry roots.
    /// </summary>
    public string? DisplayName => IsEntryRoot
        ? Page!.Title
        : Dom is null ? null
        : Dom.AxName ?? NonEmpty(Dom.GetAttribute("aria-label")) ?? NonEmpty(Dom.Text) ?? NonEmpty(Dom.GetAttribute("title")) ??
          NonEmpty(Dom.GetAttribute("alt")) ?? NonEmpty(Dom.GetAttribute("placeholder"));

    public string? GetAttribute(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (IsEntryRoot)
        {
            // The page itself (with or without its DOM loaded): title and URL, no attributes.
            return key.ToLowerInvariant() switch
            {
                CdpVocabulary.Name => NonEmpty(Page!.Title),
                CdpVocabulary.Frame => Page!.Url,
                CdpVocabulary.AxRole => NonEmpty(Dom?.AxRole),
                _ => null,
            };
        }

        if (Dom is null)
        {
            return null;
        }

        if (key.StartsWith(CdpVocabulary.AttrPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return Dom.GetAttribute(key[CdpVocabulary.AttrPrefix.Length..]);
        }

        return key.ToLowerInvariant() switch
        {
            CdpVocabulary.Name => Dom.AxName,
            CdpVocabulary.Text => NonEmpty(Dom.Text),
            CdpVocabulary.AxRole => NonEmpty(Dom.AxRole),
            CdpVocabulary.Frame => Dom.FrameUrl,
            _ => null,
        };
    }

    public override string ToString() => $"cdp {Role} {Identity}";

    internal static CdpNode Root { get; } = new(CdpHandle.DriverRoot, "#root", null, null, null, true);

    internal static CdpNode EntryRoot(PageInfo page, DomNode? document)
    {
        var visible = page.Metrics is { Visible: true } && page.Widget is not null;
        return new CdpNode(CdpHandle.EntryRoot(page), "document", document, page, visible ? page.Widget!.Viewport : null, !visible);
    }

    internal static CdpNode Of(PageSnapshot snapshot, DomNode dom) =>
        ReferenceEquals(dom, snapshot.Document)
            ? EntryRoot(snapshot.Page with { Metrics = snapshot.Metrics ?? snapshot.Page.Metrics }, dom)
            : new CdpNode(new CdpHandle(snapshot.Page.EndpointKey, snapshot.Page.TargetId, dom.TargetId, dom.BackendNodeId, dom.Loader), dom.Role, dom, snapshot.Page, dom.Bounds, dom.IsOffscreen);

    private static string? NonEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex IdentName();
}

/// <summary>
/// CDP vocabulary (SPEC-PHASE3 §6): role = lower-case tag name (any tag, custom elements included), <c>document</c>,
/// <c>shadow-root</c>; keys <c>name</c> (accessible name, read on demand), <c>text</c> (own text), <c>axrole</c> (computed ARIA
/// role, on demand), <c>frame</c> (document URL) and the namespace <c>attr</c> (HTML attributes, case-insensitive, canonical lower case).
/// </summary>
public static partial class CdpVocabulary
{
    public const string Name = "name";
    public const string Text = "text";
    public const string AxRole = "axrole";
    public const string Frame = "frame";
    public const string AttrNamespace = "attr";
    public const string AttrPrefix = "attr.";

    /// <summary>Keys read on demand (one accessibility call per element).</summary>
    public static IReadOnlySet<string> OnDemandKeys { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Name, AxRole };

    private static readonly string[] s_roles =
    [
        "document", "shadow-root",
        "a", "abbr", "address", "area", "article", "aside", "audio", "b", "bdi", "bdo", "blockquote", "body", "br", "button", "canvas",
        "caption", "cite", "code", "col", "colgroup", "data", "datalist", "dd", "del", "details", "dfn", "dialog", "div", "dl", "dt", "em",
        "embed", "fieldset", "figcaption", "figure", "footer", "form", "frame", "frameset", "h1", "h2", "h3", "h4", "h5", "h6", "header",
        "hgroup", "hr", "html", "i", "iframe", "img", "input", "ins", "kbd", "label", "legend", "li", "main", "map", "mark", "menu",
        "meter", "nav", "object", "ol", "optgroup", "option", "output", "p", "picture", "pre", "progress", "q", "rp", "rt", "ruby", "s",
        "samp", "search", "section", "select", "slot", "small", "source", "span", "strong", "sub", "summary", "sup", "svg", "table",
        "tbody", "td", "textarea", "tfoot", "th", "thead", "time", "tr", "track", "u", "ul", "var", "video", "wbr",
        "path", "g", "circle", "rect", "line", "polyline", "polygon", "ellipse", "use", "symbol", "defs", "text", "tspan", "foreignobject", "image",
        "math",
    ];

    /// <summary>Tags a user acts on (snapshots, SPEC-PHASE5 §5.1); the page (<c>document</c>) too, so a snapshot can continue there.</summary>
    private static readonly string[] s_interactiveRoles = ["document", "a", "button", "input", "select", "textarea", "option", "summary"];

    /// <summary>ARIA roles that make any element interactive in snapshots.</summary>
    public static IReadOnlySet<string> InteractiveAriaRoles { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "button", "link", "checkbox", "radio", "switch", "tab", "menuitem", "menuitemcheckbox", "menuitemradio", "option", "textbox",
        "searchbox", "combobox", "listbox", "slider", "spinbutton", "treeitem", "gridcell",
    };

    /// <summary>
    /// Interactive in a snapshot (S26; the same rule for <c>cdp</c> and <c>web</c>, S29b): an interactive tag of the vocabulary (no
    /// hidden input), an interactive ARIA role, or a <c>tabindex</c> ≥ 0.
    /// </summary>
    public static bool IsInteractiveElement(string role, Func<string, string?> attribute)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        if (Vocabulary.IsInteractiveRole(role) && !(role == "input" && string.Equals(attribute("type"), "hidden", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (attribute("role") is { } aria && InteractiveAriaRoles.Contains(aria.Trim()))
        {
            return true;
        }

        return attribute("tabindex") is { } tabindex && int.TryParse(tabindex, out var index) && index >= 0;
    }

    public static DriverVocabulary Vocabulary { get; } = new(
        s_roles, [Name, Text, AxRole, Frame], caseInsensitive: true, namespaces: [AttrNamespace], interactiveRoles: s_interactiveRoles);

    /// <summary>Generator profile (SPEC-PHASE3 §6): test ids, id, accessible name, …; volatile framework ids are avoided.</summary>
    public static GeneratorProfile Generation { get; } = new()
    {
        TargetKeys = ["attr.data-testid", "attr.data-test", "attr.data-qa", "attr.id", Name, "attr.name", "attr.aria-label", Text, "attr.href"],
        AnchorBaseKeys = [],
        AnchorKeys = ["attr.data-testid", "attr.id", Name],
        LabelRoles = ["label"],
        LabelKeys = ["attr.id", Text],
        IsVolatile = IsVolatile,
    };

    /// <summary>
    /// Generic volatility (GUIDs, numbers, hashes) plus web framework ids: React <c>:r1:</c>/<c>«r1»</c>, Ember <c>ember123</c>,
    /// CSS-module and CSS-in-JS class hashes (<c>css-1x2y3z</c>, <c>sc-AbCdE</c>, <c>Button_root__3fA9c</c>).
    /// </summary>
    public static bool IsVolatile(string key, string value) =>
        ValueStability.LooksVolatile(value) || FrameworkId().IsMatch(value.Trim());

    /// <summary>Semantic check: unknown keys are errors; unknown roles only warn if they are no custom element (<c>my-widget</c>).</summary>
    public static IEnumerable<SelectorDiagnostic> Check(Segment segment) =>
        Vocabulary.Check(segment, CdpDriver.TechName).Where(d => d.Code != DiagnosticCodes.UnknownRole || !segment.Role.Contains('-', StringComparison.Ordinal));

    [GeneratedRegex(@"^(?::[rR][0-9a-zA-Z]*:|«[rR][0-9a-zA-Z]*»|ember\d+|css-[0-9a-z]{5,}|sc-[a-zA-Z]{5,}|.*__[0-9a-zA-Z]{5}|_[0-9a-zA-Z]{5}_.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex FrameworkId();
}
