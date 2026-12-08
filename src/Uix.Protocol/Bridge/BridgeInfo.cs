namespace Uix.Protocol.Bridge;

/// <summary>
/// Constants of the internal bridge between the daemon and the browser extension (SPEC-PHASE6 §3/§4): its own version, the
/// Native Messaging host name, the pipe suffix and the framing limits. Not part of the client protocol (<c>protocolVersion</c>).
/// </summary>
public static class BridgeInfo
{
    /// <summary>Version of the bridge (<c>ext.hello.bridgeVersion</c>, <c>daemon.hello.bridgeVersion</c>).</summary>
    public const int Version = 1;

    /// <summary>The only Native Messaging host name Uix registers (invariant 25).</summary>
    public const string HostName = "uix.bridge";

    /// <summary>Prefix of host names used by tests (<c>uix.test.&lt;guid&gt;</c>, only under <c>HKCU\Software\Chromium</c>).</summary>
    public const string TestHostPrefix = "uix.test.";

    /// <summary>Suffix of the bridge pipe: <c>uix.v1.&lt;sessionId&gt;.web</c> or <c>NAME.web</c> for <c>--pipe NAME</c>.</summary>
    public const string PipeSuffix = ".web";

    /// <summary>Chromium's limit for one message from the host to the browser (P-W2: one byte more drops the port).</summary>
    public const int MaxHostToBrowserBytes = 1024 * 1024;

    /// <summary>Chromium's limit for one message from the browser to the host.</summary>
    public const int MaxBrowserToHostBytes = 64 * 1024 * 1024;

    /// <summary>Largest piece of a chunked extension result (<see cref="BridgeChunk"/>).</summary>
    public const int MaxChunkBytes = 8 * 1024 * 1024;

    /// <summary>Largest reassembled result; beyond it the host answers the daemon with <see cref="BridgeErrorCodes.TooLarge"/>.</summary>
    public const int MaxReassembledBytes = 32 * 1024 * 1024;

    /// <summary>JSON nesting limit when the host parses a message (System.Text.Json <c>MaxDepth</c>).</summary>
    public const int MaxDepth = 256;

    /// <summary>The bridge pipe name of a client pipe name.</summary>
    public static string PipeName(string clientPipeName)
    {
        ArgumentException.ThrowIfNullOrEmpty(clientPipeName);
        return clientPipeName + PipeSuffix;
    }

    /// <summary>
    /// Fixed public key of the production extension (<c>manifest.json</c> <c>key</c>), which pins its id
    /// <see cref="ProductionExtensionId"/>. Only the public half exists; Uix never publishes the extension (SPEC-PHASE6 §4.3).
    /// </summary>
    public const string ProductionExtensionId = "ojlnpanoofjepfhkkehjgkmfeggbnkbn";

    /// <summary>Id of the test build of the extension (another key, so test and production ids are never confused).</summary>
    public const string TestExtensionId = "oghhnhgoaaclmmgmafifmfmkagplabhl";

    /// <summary>The origin a browser passes to the host for an extension id.</summary>
    public static string OriginOf(string extensionId) => $"chrome-extension://{extensionId}/";

    /// <summary>Chromium browsers whose native hosts and bridge connections are accepted (ancestor check, SPEC-PHASE6 §4.1).</summary>
    public static IReadOnlySet<string> BrowserImages { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "msedge.exe", "chrome.exe", "chromium.exe", "brave.exe", "vivaldi.exe", "opera.exe",
    };
}

/// <summary>Method and notification names of the bridge (SPEC-PHASE6 §3). The client pipe knows none of them.</summary>
public static class BridgeMethods
{
    /// <summary>Host → daemon, first message on the pipe: facts only the host knows (<see cref="HostHello"/>).</summary>
    public const string HostHello = "host.hello";

    /// <summary>Extension → daemon after <see cref="HostHello"/> (<see cref="ExtHello"/>).</summary>
    public const string ExtHello = "ext.hello";

    /// <summary>Daemon → extension: version and whether actions are enabled (<see cref="DaemonHello"/>).</summary>
    public const string DaemonHello = "daemon.hello";

    /// <summary>
    /// Host → extension (S29b): the daemon connection ended (<see cref="HostDaemonClosed"/>). Only the native host sends it, never
    /// the daemon; the extension then treats the session as without daemon until the next <see cref="DaemonHello"/>.
    /// </summary>
    public const string HostDaemonClosed = "host.daemonClosed";

    /// <summary>Extension → daemon: tabs, windows or documents changed (<see cref="TabsChanged"/>).</summary>
    public const string TabsChanged = "tabs.changed";

    /// <summary>Daemon → extension request: tabs and windows (<see cref="TabsListParams"/> → <see cref="TabsListResult"/>).</summary>
    public const string TabsList = "tabs.list";

    /// <summary>Daemon → extension request: the DOM of one tab (<see cref="DomSnapshotParams"/> → <see cref="DomSnapshotResult"/>).</summary>
    public const string DomSnapshot = "dom.snapshot";

    /// <summary>Daemon → extension request: the element at a point (<see cref="DomHitTestParams"/> → <see cref="DomHitTestResult"/>).</summary>
    public const string DomHitTest = "dom.hitTest";

    /// <summary>Daemon → extension request: the state of one element (<see cref="DomStateParams"/> → <see cref="DomStateResult"/>); read-only.</summary>
    public const string DomState = "dom.state";

    /// <summary>Daemon → extension, actions only (S29a): pointer and mouse events (<see cref="ActClickParams"/>).</summary>
    public const string ActClick = "act.click";

    /// <summary>Daemon → extension, actions only: text input (<see cref="ActTypeParams"/>).</summary>
    public const string ActType = "act.type";

    /// <summary>Daemon → extension, actions only: select an option (<see cref="ActSelectParams"/>).</summary>
    public const string ActSelect = "act.select";

    /// <summary>Daemon → extension, actions only: move the focus (<see cref="ActFocusParams"/>).</summary>
    public const string ActFocus = "act.focus";

    /// <summary>Daemon → extension, actions only: scroll into view (<see cref="ActScrollParams"/>).</summary>
    public const string ActScroll = "act.scroll";

    /// <summary>Prefix of every command that changes a page (invariant 24: never sent by a read-only daemon).</summary>
    public const string ActionPrefix = "act.";

    /// <summary>Extension → host only: one piece of a large result (<see cref="BridgeChunk"/>); the host reassembles it.</summary>
    public const string Chunk = "chunk";

    /// <summary>Read-only commands: every daemon may send them.</summary>
    public static IReadOnlyList<string> DaemonRequests { get; } = [TabsList, DomSnapshot, DomHitTest, DomState];

    /// <summary>
    /// Commands that change a page (S29a). Only a daemon with <c>--allow-actions</c> (and <c>web</c> in its policy) sends them, only
    /// after its guard; the extension refuses them unless <c>daemon.hello</c> said <c>actions: true</c> (SPEC-PHASE6 §8.2).
    /// </summary>
    public static IReadOnlyList<string> ActionRequests { get; } = [ActClick, ActType, ActSelect, ActFocus, ActScroll];

    /// <summary>Notifications the daemon accepts on the bridge pipe.</summary>
    public static IReadOnlyList<string> DaemonAccepts { get; } = [HostHello, ExtHello, TabsChanged];
}

/// <summary>JSON-RPC error codes of the bridge (only between extension, host and daemon; never on the client pipe).</summary>
public static class BridgeErrorCodes
{
    /// <summary>The extension does not know the method (its command list is fixed, invariant 24).</summary>
    public const int UnknownMethod = -32601;

    public const int InvalidParams = -32602;

    /// <summary>The tab does not exist (closed).</summary>
    public const int TabGone = -32100;

    /// <summary>The user has not granted the extension access to this site (<c>optional_host_permissions</c>).</summary>
    public const int NoSiteAccess = -32101;

    /// <summary>The page cannot be scripted (<c>edge://</c>, store pages, PDF viewer, other extensions).</summary>
    public const int NotScriptable = -32102;

    /// <summary>A message is beyond the framing limits (<see cref="BridgeInfo"/>).</summary>
    public const int TooLarge = -32103;

    /// <summary>A frame or content script did not answer in time.</summary>
    public const int Timeout = -32104;

    /// <summary>
    /// The extension refuses the method in this session (e.g. <c>act.*</c> while the daemon is read-only – nothing ran), or the page
    /// answered an <c>act.*</c> with something unreadable (it may have run in part; the daemon reports it as partial).
    /// </summary>
    public const int Refused = -32105;

    /// <summary>
    /// <c>act.*</c>: the command did not reach the page (its frame still did not answer an earlier message, or the content script
    /// could not be injected). Nothing was done.
    /// </summary>
    public const int NotDelivered = -32106;

    /// <summary>
    /// <c>act.*</c>: the frame or the tab no longer shows the document or URL the guard approved (navigation, also within the
    /// document). Nothing was done.
    /// </summary>
    public const int DocumentChanged = -32107;
}
