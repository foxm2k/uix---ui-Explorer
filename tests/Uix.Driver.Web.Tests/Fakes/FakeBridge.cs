using System.Collections.Concurrent;
using Uix.Core.Drivers;
using Uix.Driver.Cdp;
using Uix.Protocol.Bridge;
using Uix.Tests.Shared;

namespace Uix.Driver.Web.Tests.Fakes;

/// <summary>A scripted extension: tab list, snapshots and hit tests per tab, request log, <c>tabs.changed</c> and disconnects.</summary>
internal sealed class FakeBridge : IBridgeChannel
{
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TabsListResult Tabs { get; set; } = new() { Tabs = [], Windows = [] };

    public Dictionary<int, Func<DomSnapshotResult>> Snapshots { get; } = [];

    public Func<DomHitTestParams, DomHitTestResult> HitTest { get; set; } = _ => new DomHitTestResult { FrameId = -1, Index = -1 };

    public ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>Tab of every <c>dom.snapshot</c> request.</summary>
    public ConcurrentQueue<int> SnapshotTabs { get; } = new();

    public List<(string Method, object Params)> Notifications { get; } = [];

    /// <summary>Tabs whose snapshot never answers.</summary>
    public HashSet<int> Hung { get; } = [];

    /// <summary>Hit tests never answer (snapshots do).</summary>
    public bool HitTestHung { get; set; }

    /// <summary>Every request with its parameters (S29a: full-text checks of what went to the extension).</summary>
    public ConcurrentQueue<(string Method, object Params)> Calls { get; } = new();

    /// <summary><c>dom.state</c> of the emulated content script.</summary>
    public Func<DomStateParams, DomStateResult> State { get; set; } = _ => new DomStateResult { Found = true, Enabled = true, Focusable = true };

    /// <summary><c>act.*</c> of the emulated content script (method, params).</summary>
    public Func<string, object, ActResult> Act { get; set; } = (_, _) => new ActResult { Outcome = ActOutcome.Done, Verified = true };

    /// <summary><c>act.*</c> never answer (a page busy in its handler).</summary>
    public bool ActHangs { get; set; }

    /// <summary>The <c>act.*</c> requests that reached the extension.</summary>
    public IReadOnlyList<(string Method, object Params)> Actions => Calls.Where(c => c.Method.StartsWith(BridgeMethods.ActionPrefix, StringComparison.Ordinal)).ToArray();

    public event Action<int?>? TabsChanged;

    public Task Completion => _completion.Task;

    public async Task<TResult> RequestAsync<TResult>(string method, object parameters, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (_completion.Task.IsCompleted)
        {
            throw new BridgeClosedException("closed");
        }

        Requests.Enqueue(method);
        Calls.Enqueue((method, parameters));
        if (ActHangs && method.StartsWith(BridgeMethods.ActionPrefix, StringComparison.Ordinal))
        {
            await Task.Delay(timeout, cancellationToken);
            throw new TimeoutException();
        }

        if (parameters is DomSnapshotParams asked)
        {
            SnapshotTabs.Enqueue(asked.TabId);
        }

        if ((parameters is DomSnapshotParams hung && Hung.Contains(hung.TabId))
            || (parameters is DomHitTestParams hungHit && (HitTestHung || Hung.Contains(hungHit.TabId))))
        {
            await Task.Delay(timeout, cancellationToken);
            throw new TimeoutException();
        }

        object result = method switch
        {
            BridgeMethods.TabsList => Tabs,
            BridgeMethods.DomSnapshot when parameters is DomSnapshotParams p => Snapshots.TryGetValue(p.TabId, out var s) ? s() : throw new BridgeException(BridgeErrorCodes.TabGone, $"Tab {p.TabId} is closed."),
            BridgeMethods.DomHitTest => HitTest((DomHitTestParams)parameters),
            BridgeMethods.DomState => State((DomStateParams)parameters),
            _ when BridgeMethods.ActionRequests.Contains(method) => Act(method, parameters),
            _ => throw new BridgeException(BridgeErrorCodes.UnknownMethod, method),
        };
        return (TResult)result;
    }

    public Task NotifyAsync(string method, object parameters)
    {
        lock (Notifications)
        {
            Notifications.Add((method, parameters));
        }

        return Task.CompletedTask;
    }

    public void RaiseTabsChanged(int? tabId) => TabsChanged?.Invoke(tabId);

    public void Disconnect() => _completion.TrySetResult();

    public ValueTask DisposeAsync()
    {
        Disconnect();
        return ValueTask.CompletedTask;
    }

    public int Count(string method) => Requests.Count(r => r == method);
}

/// <summary>Windows and render widgets of the machine (only what the web driver uses).</summary>
internal sealed class FakeWebHost : ICdpHost
{
    public List<RenderWidgetInfo> Widgets { get; } = [];

    public Dictionary<long, long> Parents { get; } = [];

    public Dictionary<long, NodeBounds> Windows { get; } = [];

    public long WindowAtPoint { get; set; }

    public IReadOnlyList<RenderWidgetInfo> RenderWidgets() => Widgets.ToArray();

    public IReadOnlyList<RenderWidgetInfo> RenderWidgetsBelow(long window) => Widgets.Where(w => IsSelfOrDescendant(w.Handle, window)).ToArray();

    public bool IsSelfOrDescendant(long window, long ancestor)
    {
        for (var current = window; current != 0; current = Parents.GetValueOrDefault(current))
        {
            if (current == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    public NodeBounds? WindowBounds(long window) => Windows.TryGetValue(window, out var b) ? b : null;

    public long WindowAt(int x, int y) => WindowAtPoint;

    public long RootWindow(long window) => window;

    public int RootProcessAt(int x, int y) => 0;

    public int ProcessOfWindow(long window) => 0;

    public IReadOnlyList<LoopbackListener> LoopbackListeners() => [];

    public string? ProcessName(int processId) => processId == FakeBrowser.ProcessId ? "msedge.exe" : null;

    public Task<string?> HttpGetAsync(Uri uri, TimeSpan timeout, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    public Task<ICdpTransport> ConnectAsync(Uri webSocketUrl, TimeSpan timeout, CancellationToken cancellationToken) => throw new NotSupportedException();

    public string? ReadFile(string path) => null;
}

/// <summary>
/// A browser with the extension: process 77, window <c>0x100</c> at 90,120 (1620×1290 physical = 1080×860 DIP, scale 1.5) with
/// render widget <c>0x200</c> (viewport 100,200, 1500×1050 = tab 1000×700 DIP). Tab 1 is the active test page: a button, an open
/// shadow root, an iframe (frame 4) linked to its element, a scroll container with a clipped button, a password field, head/script;
/// frame 9 is not linked (skipped). Tab 2 is a background tab; tab 3 has no site access.
/// </summary>
internal sealed class FakeBrowser : IAsyncDisposable
{
    public const int ProcessId = 77;
    public const long Window = 0x100;
    public const long Widget = 0x200;
    public const string Profile = "profile-a";

    public FakeBrowser(WebOptions? options = null)
    {
        Host.Windows[Window] = new NodeBounds(90, 120, 1620, 1290);
        Host.Parents[Widget] = Window;
        Host.Widgets.Add(new RenderWidgetInfo(Widget, ProcessId, Window, true, new NodeBounds(100, 200, 1500, 1050)));
        Bridge.Tabs = new TabsListResult
        {
            Tabs =
            [
                new BridgeTab { TabId = 1, WindowId = 5, Active = true, Url = "http://localhost/index.html", Title = "Uix Web TestApp", Width = 1000, Height = 700 },
                new BridgeTab { TabId = 2, WindowId = 5, Active = false, Url = "http://localhost/other.html", Title = "Other", Width = 1000, Height = 700 },
                new BridgeTab { TabId = 3, WindowId = 5, Active = false, Url = "https://example.com/", Title = "Example" },
            ],
            Windows = [new BridgeWindow { WindowId = 5, Left = 60, Top = 80, Width = 1080, Height = 860, State = "normal", Focused = true }],
        };
        Bridge.Snapshots[1] = () => MainSnapshot(MainDocumentId);
        Bridge.Snapshots[2] = () => new DomSnapshotResult { TabId = 2, Frames = [Frame(0, -1, "D-other", "http://localhost/other.html", Doc(), Node(1, 0, "html"))] };
        Bridge.Snapshots[3] = () => new DomSnapshotResult { TabId = 3, Frames = [], Skipped = ["web page https://example.com/ (no site access: grant it in the extension)"] };

        Driver = new WebDriver(options ?? new WebOptions { CommandTimeout = TimeSpan.FromMilliseconds(300), HitTestTimeout = TimeSpan.FromMilliseconds(300) }, Host);
        BrowserWindow = new FakeNode("window", ("name", "Uix Web TestApp - Edge"), ("process", "msedge.exe"), ("class", "Chrome_WidgetWin_1")).Hwnd(Window).At(90, 120, 1620, 1290);
        Desktop = new FakeNode("pane", ("name", "Desktop 1")).Add(new FakeNode("window", ("name", "Other"), ("process", "other.exe")).Hwnd(0x900), BrowserWindow);
        Drivers = new DriverRegistry([new FakeDriver(Desktop), Driver], "uia");
    }

    public string MainDocumentId { get; set; } = "D-main";

    public FakeWebHost Host { get; } = new();

    public FakeBridge Bridge { get; } = new();

    public WebDriver Driver { get; }

    public FakeNode BrowserWindow { get; }

    public FakeNode Desktop { get; }

    public DriverRegistry Drivers { get; }

    public static HostHello HostHello => new() { HostVersion = "0.1.0", Origin = BridgeInfo.OriginOf(BridgeInfo.TestExtensionId), BrowserPid = ProcessId, BrowserExe = "msedge.exe" };

    public static ExtHello ExtHello => new() { BridgeVersion = 1, ExtensionVersion = "0.1.0", ProfileId = Profile, BrowserName = "edge", BrowserVersion = "139" };

    public ValueTask DisposeAsync() => Driver.DisposeAsync();

    public Task<WebSession> ConnectAsync() => Driver.AddSessionAsync(Bridge, HostHello, ExtHello);

    public DomSnapshotResult MainSnapshot(string documentId) => new()
    {
        TabId = 1,
        Frames =
        [
            Frame(0, -1, documentId, "http://localhost/index.html",
                Doc(),
                Node(1, 0, "html", rect: Rect(0, 0, 1000, 1400)),
                Node(2, 1, "head"),
                Node(3, 2, "title", text: "Uix Web TestApp"),
                Node(4, 1, "body", rect: Rect(8, 8, 984, 1384)),
                Node(5, 4, "button", rect: Rect(20, 100, 120, 40), name: "Speichern", axRole: "button", text: "Speichern", attributes: [("data-testid", "save"), ("type", "button")]),
                new BridgeNode { Index = 6, Parent = 5, Kind = BridgeNodeKind.Text, Role = "#text", NodeValue = "Speichern", Rect = Rect(30, 110, 80, 20) },
                Node(7, 4, "div", rect: Rect(20, 160, 400, 40), attributes: [("id", "host")]),
                new BridgeNode { Index = 8, Parent = 7, Kind = BridgeNodeKind.ShadowRoot, Role = "#shadow-root", ShadowRootType = "open", Control = true },
                Node(9, 8, "button", rect: Rect(20, 160, 100, 40), name: "Offen", attributes: [("id", "open-inner")]),
                Node(10, 4, "iframe", rect: Rect(96, 236, 412, 212), attributes: [("id", "same")]) with { ContentBox = Rect(100, 240, 400, 200), ChildFrameId = 4 },
                Node(11, 4, "div", rect: Rect(20, 460, 300, 100), attributes: [("id", "scroller")]) with { Clips = true },
                Node(12, 11, "button", rect: Rect(20, 700, 100, 40), name: "Unten", attributes: [("id", "scroll-btn")]),
                Node(13, 4, "input", rect: Rect(20, 600, 200, 30), attributes: [("id", "pw"), ("type", "password")]) with { Sensitive = true },
                Node(14, 4, "script")),
            Frame(4, 0, "D-frame", "http://127.0.0.1/frame.html",
                Doc(),
                Node(1, 0, "html", rect: Rect(0, 0, 400, 200)),
                Node(2, 1, "body", rect: Rect(0, 0, 400, 200)),
                Node(3, 2, "button", rect: Rect(10, 10, 80, 40), name: "Im Frame", attributes: [("id", "frame-btn")])),
            Frame(9, 0, "D-lost", "http://localhost/lost.html", Doc()),
        ],
    };

    public static BridgeFrame Frame(int frameId, int parent, string documentId, string url, params BridgeNode[] nodes) => new()
    {
        FrameId = frameId,
        ParentFrameId = parent,
        DocumentId = documentId,
        Url = url,
        Metrics = new BridgeMetrics { DevicePixelRatio = 1.5, Visible = true, InnerWidth = 1000, InnerHeight = 700 },
        Nodes = nodes,
    };

    public static BridgeNode Doc() => new() { Index = 0, Parent = -1, Kind = BridgeNodeKind.Document, Role = "#document", Control = true, Rect = Rect(0, 0, 1000, 700) };

    public static BridgeNode Node(int index, int parent, string tag, BridgeRect? rect = null, string? name = null, string? axRole = null, string? text = null, (string, string)[]? attributes = null) => new()
    {
        Index = index,
        Parent = parent,
        Kind = BridgeNodeKind.Element,
        Role = tag,
        Control = true,
        Rect = rect,
        Name = name,
        AxRole = axRole,
        Text = text,
        Attributes = attributes?.Select(a => new BridgeAttribute { Name = a.Item1, Value = a.Item2 }).ToArray(),
    };

    public static BridgeRect Rect(double x, double y, double w, double h) => new() { X = x, Y = y, Width = w, Height = h };
}
