namespace Uix.Protocol.Bridge;

/// <summary>
/// First message of a native host on the bridge pipe (SPEC-PHASE6 §3): facts only the host can know (its command line and parent
/// chain); the extension cannot forge them.
/// </summary>
public sealed record HostHello
{
    public required string HostVersion { get; init; }

    /// <summary>The caller's origin as the browser passed it (<c>chrome-extension://&lt;id&gt;/</c>).</summary>
    public required string Origin { get; init; }

    /// <summary>The browser process (first Chromium browser in the host's parent chain, past <c>cmd.exe</c>); 0 = unknown.</summary>
    public required int BrowserPid { get; init; }

    /// <summary>Image name of <see cref="BrowserPid"/>, e.g. <c>msedge.exe</c>.</summary>
    public string? BrowserExe { get; init; }

    /// <summary><c>--parent-window</c> as passed by the browser (always 0 when a service worker connects).</summary>
    public long ParentWindow { get; init; }
}

/// <summary>Second message: the extension introduces itself (SPEC-PHASE6 §3).</summary>
public sealed record ExtHello
{
    public required int BridgeVersion { get; init; }

    public required string ExtensionVersion { get; init; }

    /// <summary>Random id of the browser profile (kept in <c>storage.local</c>, survives service-worker restarts).</summary>
    public required string ProfileId { get; init; }

    /// <summary><c>edge</c> or <c>chromium</c> (Chrome and other Chromium browsers; from the user agent data).</summary>
    public required string BrowserName { get; init; }

    public required string BrowserVersion { get; init; }
}

/// <summary>The daemon's answer to <see cref="ExtHello"/> (a notification).</summary>
public sealed record DaemonHello
{
    public required int BridgeVersion { get; init; }

    /// <summary>Whether the daemon runs with <c>--allow-actions</c>; with <c>false</c> the extension refuses every <c>act.*</c>.</summary>
    public required bool Actions { get; init; }
}

/// <summary>
/// Host → extension (S29b): the daemon connection of the native host ended (daemon stopped or restarted). The extension forgets the
/// last <see cref="DaemonHello"/> (popup: "no Uix daemon", <c>act.*</c> refused) until the next daemon says hello.
/// </summary>
public sealed record HostDaemonClosed
{
}

/// <summary>Tabs, windows or documents changed; the daemon drops its cached tab list.</summary>
public sealed record TabsChanged
{
    /// <summary>The tab that changed, absent = several or unknown.</summary>
    public int? TabId { get; init; }
}

public sealed record TabsListParams;

public sealed record TabsListResult
{
    public required IReadOnlyList<BridgeTab> Tabs { get; init; }

    public required IReadOnlyList<BridgeWindow> Windows { get; init; }
}

/// <summary>A tab (<c>chrome.tabs.Tab</c>); sizes are DIP (P-W4).</summary>
public sealed record BridgeTab
{
    public required int TabId { get; init; }

    public required int WindowId { get; init; }

    /// <summary>The selected tab of its window (the only one that can be visible, besides split screen).</summary>
    public required bool Active { get; init; }

    public required string Url { get; init; }

    public required string Title { get; init; }

    /// <summary>Width of the tab's content in DIP; absent while unknown.</summary>
    public int? Width { get; init; }

    public int? Height { get; init; }

    /// <summary>The tab was discarded to save memory (no document).</summary>
    public bool Discarded { get; init; }
}

/// <summary>A browser window (<c>chrome.windows.Window</c>) in Chromium's DIP screen coordinates.</summary>
public sealed record BridgeWindow
{
    public required int WindowId { get; init; }

    public int? Left { get; init; }

    public int? Top { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }

    /// <summary><c>normal</c>, <c>minimized</c>, <c>maximized</c>, <c>fullscreen</c>.</summary>
    public string? State { get; init; }

    public bool Focused { get; init; }
}

public sealed record DomSnapshotParams
{
    public required int TabId { get; init; }

    /// <summary>Upper bound of nodes per tab (all frames); the snapshot is cut off beyond it (<see cref="DomSnapshotResult.Truncated"/>).</summary>
    public int? MaxNodes { get; init; }
}

/// <summary>The DOM of every frame of a tab the extension may read (SPEC-PHASE6 §5.3).</summary>
public sealed record DomSnapshotResult
{
    public required int TabId { get; init; }

    public required IReadOnlyList<BridgeFrame> Frames { get; init; }

    /// <summary>Frames that did not answer or may not be read, as human-readable reasons.</summary>
    public IReadOnlyList<string>? Skipped { get; init; }

    public bool Truncated { get; init; }
}

/// <summary>One frame's document.</summary>
public sealed record BridgeFrame
{
    /// <summary>The extension's frame id (0 = main frame).</summary>
    public required int FrameId { get; init; }

    /// <summary>-1 for the main frame.</summary>
    public required int ParentFrameId { get; init; }

    /// <summary><c>documentId</c> (<c>webNavigation</c>): a new document is a new id, so its elements are new elements.</summary>
    public required string DocumentId { get; init; }

    /// <summary>The frame's URL as the browser reports it (never <c>location</c> from the page).</summary>
    public required string Url { get; init; }

    public required BridgeMetrics Metrics { get; init; }

    /// <summary>Nodes in pre-order; the first one is the document.</summary>
    public required IReadOnlyList<BridgeNode> Nodes { get; init; }
}

/// <summary>Viewport metrics of a frame, read with the snapshot (SPEC-PHASE6 §7).</summary>
public sealed record BridgeMetrics
{
    /// <summary>DPI scale × zoom.</summary>
    public required double DevicePixelRatio { get; init; }

    /// <summary><c>visualViewport.offsetLeft/Top</c> (pinch zoom).</summary>
    public double OffsetX { get; init; }

    public double OffsetY { get; init; }

    /// <summary><c>visualViewport.scale</c>.</summary>
    public double Scale { get; init; } = 1;

    /// <summary><c>document.visibilityState == "visible"</c>.</summary>
    public required bool Visible { get; init; }

    public required double InnerWidth { get; init; }

    public required double InnerHeight { get; init; }

    public double ScrollX { get; init; }

    public double ScrollY { get; init; }
}

/// <summary>Kind of a DOM node.</summary>
public enum BridgeNodeKind
{
    Document,
    Element,
    ShadowRoot,
    Text,
    Comment,
    Other,
}

/// <summary>
/// One DOM node of a frame (the vocabulary of <c>cdp::</c>, SPEC-PHASE6 §6.1). Never carries the value of a form field.
/// </summary>
public sealed record BridgeNode
{
    /// <summary>Stable index within the document (the extension keeps a table per document); part of the element's identity.</summary>
    public required int Index { get; init; }

    /// <summary>Index of the parent node in the same frame, -1 for the document.</summary>
    public required int Parent { get; init; }

    public required BridgeNodeKind Kind { get; init; }

    /// <summary>Lower-case tag, <c>document</c>, <c>shadow-root</c>, <c>#text</c>, <c>#comment</c>, …</summary>
    public required string Role { get; init; }

    /// <summary>Part of the control view (elements, documents, shadow roots outside <c>head</c>/<c>script</c>/<c>style</c>/<c>template</c>).</summary>
    public bool Control { get; init; }

    /// <summary>HTML attributes, lower-case names, in document order.</summary>
    public IReadOnlyList<BridgeAttribute>? Attributes { get; init; }

    /// <summary>Own text (direct text children, whitespace collapsed, at most 200 characters).</summary>
    public string? Text { get; init; }

    /// <summary>Text or comment content (raw view), at most 1000 characters.</summary>
    public string? NodeValue { get; init; }

    /// <summary>Accessible name (accname-1.2 approximation, SPEC-PHASE6 §6.1).</summary>
    public string? Name { get; init; }

    /// <summary>Explicit <c>role</c> or the implicit ARIA role.</summary>
    public string? AxRole { get; init; }

    /// <summary>Border box in CSS pixels relative to the frame's viewport; absent = no layout box.</summary>
    public BridgeRect? Rect { get; init; }

    /// <summary>For <c>iframe</c>/<c>frame</c>: the content box origin (CSS pixels relative to the frame's viewport).</summary>
    public BridgeRect? ContentBox { get; init; }

    /// <summary>For <c>iframe</c>/<c>frame</c>: the frame id of the child document (handshake, §5.3), absent = unknown.</summary>
    public int? ChildFrameId { get; init; }

    /// <summary><c>overflow</c> is not <c>visible</c>: the element clips its descendants (scroll container).</summary>
    public bool Clips { get; init; }

    /// <summary><c>open</c> or <c>closed</c> for a shadow root.</summary>
    public string? ShadowRootType { get; init; }

    /// <summary>A field for secrets (password, <c>autocomplete</c> current-/new-password, one-time-code).</summary>
    public bool Sensitive { get; init; }

    /// <summary>S29b: a checkbox or radio button that is checked (its live state, not the attribute; never a value).</summary>
    public bool Checked { get; init; }

    /// <summary>S29b: an <c>option</c> that is selected (live state).</summary>
    public bool Selected { get; init; }
}

public sealed record BridgeAttribute
{
    public required string Name { get; init; }

    public required string Value { get; init; }
}

/// <summary>A rectangle in CSS pixels.</summary>
public sealed record BridgeRect
{
    public required double X { get; init; }

    public required double Y { get; init; }

    public double Width { get; init; }

    public double Height { get; init; }
}

public sealed record DomHitTestParams
{
    public required int TabId { get; init; }

    /// <summary>Point in CSS pixels relative to the main frame's layout viewport.</summary>
    public required double X { get; init; }

    public required double Y { get; init; }
}

public sealed record DomHitTestResult
{
    /// <summary>The frame of the hit element, -1 = nothing there.</summary>
    public required int FrameId { get; init; }

    public string? DocumentId { get; init; }

    /// <summary>Index of the hit element in its document, -1 = nothing.</summary>
    public required int Index { get; init; }
}

/// <summary>
/// The element a state read or an action addresses (SPEC-PHASE6 §5.3 identity): tab, frame, the frame's document and the node index
/// in that document. For <c>act.*</c> the daemon adds what its guard approved (SPEC-PHASE6 §8.3): the extension checks right before
/// the dispatch, from the browser's own view (<c>webNavigation</c>), that the frame and the tab still show exactly these documents and
/// URLs; otherwise it answers <see cref="BridgeErrorCodes.DocumentChanged"/> and does nothing.
/// </summary>
public sealed record BridgeTarget
{
    public required int TabId { get; init; }

    public required int FrameId { get; init; }

    public required string DocumentId { get; init; }

    public required int Index { get; init; }

    /// <summary><c>act.*</c>: the main frame's document id the guard saw.</summary>
    public string? TopDocumentId { get; init; }

    /// <summary><c>act.*</c>: the frame's URL (browser side) the guard checked against <c>allowedOrigins</c>.</summary>
    public string? FrameUrl { get; init; }

    /// <summary><c>act.*</c>: the tab's URL (main frame, browser side) the guard checked against <c>allowedOrigins</c>.</summary>
    public string? TopUrl { get; init; }
}

/// <summary><c>dom.state</c>: what an action needs to know about an element, read fresh in its frame. Pure read (no focus, no scroll).</summary>
public sealed record DomStateParams
{
    public required BridgeTarget Target { get; init; }
}

/// <summary>The state of an element (never its value).</summary>
public sealed record DomStateResult
{
    /// <summary>The node still exists in its document and is connected.</summary>
    public required bool Found { get; init; }

    /// <summary>Not <c>:disabled</c> (also through <c>fieldset</c>/<c>optgroup</c>) and not <c>aria-disabled="true"</c>.</summary>
    public bool Enabled { get; init; }

    /// <summary>A text field without <c>readonly</c>, or <c>contenteditable</c>.</summary>
    public bool Editable { get; init; }

    public bool Focusable { get; init; }

    /// <summary>The element is the document's (deep, through shadow roots) active element.</summary>
    public bool Focused { get; init; }

    /// <summary>A field for secrets (password, <c>autocomplete</c> current-/new-password, one-time-code), read now.</summary>
    public bool Sensitive { get; init; }
}

/// <summary>Mouse button of <c>act.click</c>.</summary>
public enum ActButton
{
    Left,
    Right,
    Middle,
}

/// <summary>
/// <c>act.click</c> (also <c>invoke</c>, SPEC-PHASE6 §9): pointer and mouse events (<c>composed</c>) at the element's centre or at an
/// offset, after scrolling it into view if needed and checking that the point reaches it (<c>elementsFromPoint</c>, shadow roots).
/// </summary>
public sealed record ActClickParams
{
    public required BridgeTarget Target { get; init; }

    public ActButton Button { get; init; } = ActButton.Left;

    /// <summary>1 or 2.</summary>
    public int ClickCount { get; init; } = 1;

    public bool Ctrl { get; init; }

    public bool Shift { get; init; }

    public bool Alt { get; init; }

    /// <summary>Click point relative to the element's border box (CSS pixels); absent = the centre.</summary>
    public double? OffsetX { get; init; }

    public double? OffsetY { get; init; }
}

/// <summary>
/// <c>act.type</c>: focus, select (replace) or caret to the end (append), the <c>insertText</c> editing command; fallback: the native
/// value setter plus <c>input</c>/<c>change</c> (SPEC-PHASE6 §9, P-W5). The text never appears in a log or an answer.
/// </summary>
public sealed record ActTypeParams
{
    public required BridgeTarget Target { get; init; }

    public required string Text { get; init; }

    public bool Replace { get; init; } = true;

    /// <summary>
    /// The guard treated the target as sensitive and allowed it (<c>--allow-sensitive-input</c>). If the field is sensitive now but
    /// was not then, the extension types nothing (<see cref="ActOutcome.Sensitive"/>, invariant 19).
    /// </summary>
    public bool Sensitive { get; init; }

    /// <summary>Never prints the text (invariant 19), only its length.</summary>
    public override string ToString() =>
        $"ActTypeParams {{ Target = {Target}, Text = <redacted {Text?.Length ?? 0} chars>, Replace = {Replace}, Sensitive = {Sensitive} }}";
}

/// <summary>
/// <c>act.select</c>: selects the target <c>option</c> of its <c>select</c> (the daemon resolves <c>itemText</c>/<c>itemNth</c> from its
/// snapshot, like CDP) and fires <c>input</c>/<c>change</c>; without <see cref="Additive"/> the other options are deselected.
/// </summary>
public sealed record ActSelectParams
{
    public required BridgeTarget Target { get; init; }

    public bool Additive { get; init; }
}

/// <summary><c>act.focus</c>: <c>focus({ preventScroll: true })</c>; also the keyboard focus for hardware input.</summary>
public sealed record ActFocusParams
{
    public required BridgeTarget Target { get; init; }
}

/// <summary><c>act.scroll</c>: scrolls the element into view (hardware input on an element below the fold).</summary>
public sealed record ActScrollParams
{
    public required BridgeTarget Target { get; init; }
}

/// <summary>What an action did in the page.</summary>
public enum ActOutcome
{
    /// <summary>Carried out (events dispatched, text inserted, option selected, focus moved, scrolled).</summary>
    Done,

    /// <summary>The node is no longer in its document (removed): nothing was done.</summary>
    Gone,

    /// <summary>The element has no box in view, even after scrolling: nothing was done.</summary>
    NotVisible,

    /// <summary>Another element covers the click point (<c>elementsFromPoint</c>): nothing was done.</summary>
    Occluded,

    NotEnabled,

    NotEditable,

    /// <summary>The named option does not exist: nothing was done.</summary>
    NotFound,

    /// <summary>The action does not apply to this element (e.g. <c>select</c> on a <c>div</c>, focus on a non-focusable element).</summary>
    Unsupported,

    /// <summary><c>act.type</c>: the field is sensitive now but was not when the guard checked it: nothing was typed.</summary>
    Sensitive,
}

/// <summary>Result of <c>act.*</c>. Never carries a value of the page or the typed text.</summary>
public sealed record ActResult
{
    public required ActOutcome Outcome { get; init; }

    /// <summary>
    /// Checked in the page after the action: the field shows the expected text (compared in the page, never for sensitive fields), the
    /// option is selected, the element has the focus; absent = not checkable.
    /// </summary>
    public bool? Verified { get; init; }

    /// <summary><c>act.type</c>: the <c>insertText</c> command did not apply and the native value setter was used.</summary>
    public bool Fallback { get; init; }

    /// <summary><c>act.click</c>/<c>act.scroll</c>: the element was scrolled into view first.</summary>
    public bool Scrolled { get; init; }
}

/// <summary>
/// One piece of a large extension message (<see cref="BridgeMethods.Chunk"/>): the host concatenates <see cref="Data"/> of all
/// pieces with the same <see cref="Id"/> in <see cref="Seq"/> order and forwards the result as one message.
/// </summary>
public sealed record BridgeChunk
{
    public required long Id { get; init; }

    public required int Seq { get; init; }

    public required bool Last { get; init; }

    public required string Data { get; init; }
}

/// <summary>Registry of the bridge messages for the schema export (<c>bridge.schema.json</c>, <c>bridge.ts</c>).</summary>
public static class BridgeProtocol
{
    public static IReadOnlyList<ProtocolMethod> Requests { get; } =
    [
        new(BridgeMethods.TabsList, typeof(TabsListParams), typeof(TabsListResult)),
        new(BridgeMethods.DomSnapshot, typeof(DomSnapshotParams), typeof(DomSnapshotResult)),
        new(BridgeMethods.DomHitTest, typeof(DomHitTestParams), typeof(DomHitTestResult)),
        new(BridgeMethods.DomState, typeof(DomStateParams), typeof(DomStateResult)),
        new(BridgeMethods.ActClick, typeof(ActClickParams), typeof(ActResult)),
        new(BridgeMethods.ActType, typeof(ActTypeParams), typeof(ActResult)),
        new(BridgeMethods.ActSelect, typeof(ActSelectParams), typeof(ActResult)),
        new(BridgeMethods.ActFocus, typeof(ActFocusParams), typeof(ActResult)),
        new(BridgeMethods.ActScroll, typeof(ActScrollParams), typeof(ActResult)),
    ];

    public static IReadOnlyList<ProtocolNotification> Notifications { get; } =
    [
        new(BridgeMethods.HostHello, typeof(HostHello)),
        new(BridgeMethods.ExtHello, typeof(ExtHello)),
        new(BridgeMethods.DaemonHello, typeof(DaemonHello)),
        new(BridgeMethods.HostDaemonClosed, typeof(HostDaemonClosed)),
        new(BridgeMethods.TabsChanged, typeof(TabsChanged)),
        new(BridgeMethods.Chunk, typeof(BridgeChunk)),
    ];
}
