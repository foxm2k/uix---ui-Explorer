using System.Text.RegularExpressions;
using Uix.Core.Drivers;
using Uix.Driver.Cdp;

namespace Uix.Driver.Web;

/// <summary>
/// Opaque reference to a web element (SPEC-PHASE6 §5.3 identity <c>(session, tab, frame, documentId, index)</c>): pure data, nothing to
/// release. <see cref="FrameId"/> <c>null</c> = the tab's entry root (stable across navigations); empty <see cref="SessionKey"/> =
/// the driver's virtual root.
/// </summary>
public sealed record WebHandle(string SessionKey, int TabId, int? FrameId, string DocumentId, int Index)
{
    public static WebHandle DriverRoot { get; } = new("", 0, null, "", 0);

    public bool IsDriverRoot => SessionKey.Length == 0;

    public bool IsEntryRoot => !IsDriverRoot && FrameId is null;

    public static WebHandle EntryRoot(WebPage page) => new(page.SessionKey, page.TabId, null, "", 0);

    public string Identity => IsDriverRoot ? "#web" : IsEntryRoot ? $"{SessionKey}/{TabId}" : $"{SessionKey}/{TabId}/{FrameId}/{DocumentId}/{Index}";
}

/// <summary>A web element as the selector engine sees it (a snapshot; attribute reads never call the browser). Keys as <c>cdp::</c>.</summary>
public sealed partial class WebNode : INode
{
    private WebNode(WebHandle handle, string role, WebElement? dom, WebPage? page, NodeBounds? bounds, bool offscreen)
    {
        Handle = handle;
        Role = role;
        Dom = dom;
        Page = page;
        Bounds = bounds;
        IsOffscreen = offscreen;
    }

    public WebHandle Handle { get; }

    public WebElement? Dom { get; }

    public WebPage? Page { get; }

    public string Tech => WebDriver.TechName;

    public string Role { get; }

    public string Identity => Handle.Identity;

    public NodeBounds? Bounds { get; }

    public bool IsOffscreen { get; }

    public long NativeWindow => Handle.IsEntryRoot ? Page!.AttachWindow : 0;

    public bool IsEntryRoot => Handle.IsEntryRoot;

    public IReadOnlyList<string> NamespacedKeys =>
        Dom is null || IsEntryRoot
            ? []
            : Dom.Attributes.Select(a => a.Key).Where(k => k != "style" && IdentName().IsMatch(k)).Distinct().Select(k => CdpVocabulary.AttrPrefix + k).ToArray();

    /// <summary>Short label for trees and overlays (as CDP): name, own text, <c>title</c>, <c>alt</c>, <c>placeholder</c>; the tab title for entry roots.</summary>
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

    public override string ToString() => $"web {Role} {Identity}";

    internal static WebNode Root { get; } = new(WebHandle.DriverRoot, "#root", null, null, null, true);

    internal static WebNode EntryRoot(WebPage page, WebElement? document)
    {
        var visible = page.Widget is not null;
        return new WebNode(WebHandle.EntryRoot(page), "document", document, page, visible ? page.Widget!.Viewport : null, !visible);
    }

    internal static WebNode Of(WebPageSnapshot snapshot, WebElement dom) =>
        ReferenceEquals(dom, snapshot.Document)
            ? EntryRoot(snapshot.Page, dom)
            : new WebNode(new WebHandle(snapshot.Page.SessionKey, snapshot.Page.TabId, dom.FrameId, dom.DocumentId, dom.Index), dom.Role, dom, snapshot.Page, dom.Bounds, dom.IsOffscreen);

    private static string? NonEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex IdentName();
}
