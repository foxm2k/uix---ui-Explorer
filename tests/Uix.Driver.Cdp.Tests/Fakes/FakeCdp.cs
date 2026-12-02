using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Uix.Core.Drivers;

namespace Uix.Driver.Cdp.Tests.Fakes;

/// <summary>
/// A DOM node of the fake browser. Layout boxes are device pixels relative to the node's own document, exactly like
/// <c>DOMSnapshot.captureSnapshot</c> reports them (probe §14.3).
/// </summary>
internal sealed class FakeDom
{
    private static int s_next = 100;

    public int BackendNodeId { get; init; } = Interlocked.Increment(ref s_next);

    public required int NodeType { get; init; }

    public required string Name { get; init; }

    public string? Value { get; init; }

    public string? Url { get; init; }

    public (string Name, string Value)[] Attributes { get; init; } = [];

    public List<FakeDom> Children { get; } = [];

    public List<FakeDom> Shadows { get; } = [];

    public string? ShadowType { get; init; }

    public FakeDom? ContentDocument { get; set; }

    /// <summary>Frame id of an iframe (equals the target id of an out-of-process iframe).</summary>
    public string? FrameId { get; init; }

    /// <summary>Layout box in device pixels within the own document; <c>null</c> = no box (<c>display: none</c>).</summary>
    public double[]? Box { get; init; }

    /// <summary>Overflow clips descendants (scroll container).</summary>
    public bool Clips { get; init; }

    /// <summary>Content box of an iframe in CSS pixels of its session's viewport (<c>DOM.getBoxModel</c>).</summary>
    public double[]? ContentBox { get; init; }

    public double ScrollX { get; init; }

    public double ScrollY { get; init; }

    public static FakeDom Document(string url, double width, double height, params FakeDom[] children) =>
        new FakeDom { NodeType = 9, Name = "#document", Url = url, Box = [0, 0, width, height] }.Add(children);

    public static FakeDom Element(string tag, double[]? box, params (string, string)[] attributes) =>
        new() { NodeType = 1, Name = tag, Box = box, Attributes = attributes };

    public static FakeDom Text(string value) => new() { NodeType = 3, Name = "#text", Value = value };

    public static FakeDom Comment(string value) => new() { NodeType = 8, Name = "#comment", Value = value };

    public static FakeDom Doctype() => new() { NodeType = 10, Name = "html" };

    public static FakeDom Shadow(string type, params FakeDom[] children) =>
        new FakeDom { NodeType = 11, Name = "#document-fragment", ShadowType = type }.Add(children);

    public FakeDom Add(params FakeDom[] children)
    {
        Children.AddRange(children);
        return this;
    }

    public FakeDom WithShadow(FakeDom shadow)
    {
        Shadows.Add(shadow);
        return this;
    }

    public IEnumerable<FakeDom> SelfAndDescendants()
    {
        yield return this;
        foreach (var child in Shadows.Concat(Children).Concat(ContentDocument is null ? [] : [ContentDocument]))
        {
            foreach (var node in child.SelfAndDescendants())
            {
                yield return node;
            }
        }
    }

    public FakeDom ById(string id) => SelfAndDescendants().First(n => n.Attributes.Any(a => a.Name == "id" && a.Value == id));

    public JsonObject ToProtocol()
    {
        var json = new JsonObject
        {
            ["nodeId"] = BackendNodeId,
            ["backendNodeId"] = BackendNodeId,
            ["nodeType"] = NodeType,
            ["nodeName"] = NodeType == 1 ? Name.ToUpperInvariant() : Name,
            ["localName"] = NodeType == 1 ? Name : "",
            ["nodeValue"] = Value ?? "",
            ["childNodeCount"] = Children.Count,
        };
        if (Attributes.Length > 0)
        {
            json["attributes"] = new JsonArray(Attributes.SelectMany(a => new JsonNode?[] { a.Name, a.Value }).ToArray());
        }

        if (Url is not null)
        {
            json["documentURL"] = Url;
        }

        if (ShadowType is not null)
        {
            json["shadowRootType"] = ShadowType;
        }

        if (FrameId is not null)
        {
            json["frameId"] = FrameId;
        }

        if (Children.Count > 0)
        {
            json["children"] = new JsonArray(Children.Select(c => (JsonNode)c.ToProtocol()).ToArray());
        }

        if (Shadows.Count > 0)
        {
            json["shadowRoots"] = new JsonArray(Shadows.Select(c => (JsonNode)c.ToProtocol()).ToArray());
        }

        if (ContentDocument is not null)
        {
            json["contentDocument"] = ContentDocument.ToProtocol();
        }

        return json;
    }

    /// <summary><c>DOMSnapshot.captureSnapshot</c> of a session: one entry per document (the root and same-origin frames).</summary>
    public JsonObject ToSnapshot()
    {
        var strings = new JsonArray("visible", "auto");
        var documents = new JsonArray();
        foreach (var document in SelfAndDescendants().Where(n => n.NodeType == 9))
        {
            var nodes = document.NodesOfDocument().ToArray();
            var layout = nodes.Select((n, i) => (n, i)).Where(x => x.n.Box is not null).ToArray();
            documents.Add(new JsonObject
            {
                ["scrollOffsetX"] = document.ScrollX,
                ["scrollOffsetY"] = document.ScrollY,
                ["nodes"] = new JsonObject { ["backendNodeId"] = new JsonArray(nodes.Select(n => (JsonNode)n.BackendNodeId).ToArray()) },
                ["layout"] = new JsonObject
                {
                    ["nodeIndex"] = new JsonArray(layout.Select(x => (JsonNode)x.i).ToArray()),
                    ["bounds"] = new JsonArray(layout.Select(x => (JsonNode)new JsonArray(x.n.Box!.Select(v => (JsonNode)v).ToArray())).ToArray()),
                    ["styles"] = new JsonArray(layout.Select(x => (JsonNode)new JsonArray(x.n.Clips ? 1 : 0, x.n.Clips ? 1 : 0)).ToArray()),
                },
            });
        }

        return new JsonObject { ["documents"] = documents, ["strings"] = strings };
    }

    /// <summary>Nodes of this document without the content of nested frame documents (like the snapshot's per-document lists).</summary>
    public IEnumerable<FakeDom> NodesOfDocument()
    {
        yield return this;
        foreach (var child in Shadows.Where(s => s.ShadowType != "user-agent").Concat(Children))
        {
            foreach (var node in child.NodesOfDocument())
            {
                yield return node;
            }
        }
    }
}

/// <summary>A page (or out-of-process iframe) target of the fake browser.</summary>
internal sealed class FakeTarget
{
    public required string TargetId { get; init; }

    public string Type { get; init; } = "page";

    public string Title { get; init; } = "";

    public required FakeDom Document { get; set; }

    public string Url => Document.Url ?? "";

    public bool Visible { get; set; } = true;

    public double DevicePixelRatio { get; set; } = 1;

    public double ViewportOffsetX { get; set; }

    public double ViewportOffsetY { get; set; }

    public double ViewportScale { get; set; } = 1;

    public double InnerWidth { get; set; } = 800;

    public double InnerHeight { get; set; } = 600;

    public int WindowId { get; set; } = 1;

    /// <summary>Commands to this target's session are never answered (hung renderer).</summary>
    public bool Hung { get; set; }

    /// <summary>Out-of-process iframes, attached when the page's session asks for them.</summary>
    public List<FakeTarget> Frames { get; } = [];

    /// <summary><c>loaderId</c> of the current document (<c>Page.getFrameTree</c>); a navigation changes it.</summary>
    public string LoaderId { get; set; } = "L1";

    /// <summary>Answers to this target's session come this late (shared captures, cancellation).</summary>
    public TimeSpan ResponseDelay { get; set; }

    /// <summary>Accessible names by backend node id.</summary>
    public Dictionary<int, (string? Name, string Role)> Accessibility { get; } = [];
}

/// <summary>
/// A scripted DevTools endpoint (one browser): answers the allowlisted commands the driver uses from <see cref="FakeTarget"/>s
/// and records every request. Out-of-process iframes are reported as <c>Target.attachedToTarget</c> events before the
/// <c>Target.setAutoAttach</c> answer (like Chromium).
/// </summary>
internal sealed class FakeCdpBrowser : ICdpTransport
{
    private readonly Channel<string> _outgoing = Channel.CreateUnbounded<string>();
    private readonly ConcurrentDictionary<string, FakeTarget> _sessions = new();
    private int _nextSession;

    public List<FakeTarget> Pages { get; } = [];

    public ConcurrentQueue<JsonObject> Requests { get; } = new();

    public IEnumerable<string> Methods => Requests.Select(r => r["method"]!.GetValue<string>());

    public bool IsClosed { get; private set; }

    public Task SendAsync(string message, CancellationToken cancellationToken)
    {
        if (IsClosed)
        {
            throw new IOException("closed");
        }

        var request = JsonNode.Parse(message)!.AsObject();
        Requests.Enqueue(request);
        var id = request["id"]!.GetValue<long>();
        var method = request["method"]!.GetValue<string>();
        var parameters = request["params"]?.AsObject() ?? [];
        var session = request["sessionId"]?.GetValue<string>();
        var target = session is null ? null : _sessions.GetValueOrDefault(session);
        if (target?.Hung == true)
        {
            return Task.CompletedTask;
        }

        JsonObject answer;
        try
        {
            answer = new JsonObject { ["id"] = id, ["result"] = Handle(method, parameters, session, target), ["sessionId"] = session };
        }
        catch (FakeCdpError error)
        {
            answer = new JsonObject { ["id"] = id, ["error"] = new JsonObject { ["code"] = -32000, ["message"] = error.Message }, ["sessionId"] = session };
        }

        if (target?.ResponseDelay is { } delay && delay > TimeSpan.Zero)
        {
            _ = Task.Delay(delay, CancellationToken.None).ContinueWith(_ => Reply(answer), TaskScheduler.Default);
        }
        else
        {
            Reply(answer);
        }

        return Task.CompletedTask;
    }

    public async Task<string?> ReceiveAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _outgoing.Reader.ReadAsync(cancellationToken);
        }
        catch (ChannelClosedException)
        {
            return null;
        }
    }

    /// <summary>The browser goes away (closed).</summary>
    public void Close()
    {
        IsClosed = true;
        _outgoing.Writer.TryComplete();
    }

    public ValueTask DisposeAsync()
    {
        Close();
        return ValueTask.CompletedTask;
    }

    private void Reply(JsonObject message)
    {
        if (message["sessionId"] is null)
        {
            message.Remove("sessionId");
        }

        _outgoing.Writer.TryWrite(message.ToJsonString(s_deep));
    }

    /// <summary>Deep pages nest two JSON levels per DOM level (the default limit is 64).</summary>
    private static readonly JsonSerializerOptions s_deep = new() { MaxDepth = 8192 };

    private JsonObject Handle(string method, JsonObject parameters, string? session, FakeTarget? target)
    {
        switch (method)
        {
            case CdpMethods.TargetGetTargets:
                return new JsonObject
                {
                    ["targetInfos"] = new JsonArray(Pages.Concat(Pages.SelectMany(p => p.Frames))
                        .Select(t => (JsonNode)new JsonObject { ["targetId"] = t.TargetId, ["type"] = t.Type, ["title"] = t.Title, ["url"] = t.Url, ["attached"] = false })
                        .Append(new JsonObject { ["targetId"] = "SW", ["type"] = "service_worker", ["title"] = "", ["url"] = "http://localhost/sw.js" })
                        .ToArray()),
                };
            case CdpMethods.TargetAttachToTarget:
                var page = Pages.FirstOrDefault(p => p.TargetId == parameters["targetId"]!.GetValue<string>()) ?? throw new FakeCdpError("No target with given id found");
                return new JsonObject { ["sessionId"] = NewSession(page) };
            case CdpMethods.TargetSetAutoAttach:
                foreach (var frame in target?.Frames ?? [])
                {
                    var child = NewSession(frame);
                    Reply(new JsonObject
                    {
                        ["method"] = "Target.attachedToTarget",
                        ["sessionId"] = session,
                        ["params"] = new JsonObject
                        {
                            ["sessionId"] = child,
                            ["targetInfo"] = new JsonObject { ["targetId"] = frame.TargetId, ["type"] = "iframe", ["url"] = frame.Url, ["title"] = frame.Title },
                            ["waitingForDebugger"] = false,
                        },
                    });
                }

                return [];
            case CdpMethods.BrowserGetWindowForTarget:
                var owner = Pages.First(p => p.TargetId == parameters["targetId"]!.GetValue<string>());
                return new JsonObject { ["windowId"] = owner.WindowId, ["bounds"] = new JsonObject { ["left"] = 0, ["top"] = 0, ["width"] = 1000, ["height"] = 800 } };
            case CdpMethods.RuntimeEvaluate:
                var t = target!;
                return new JsonObject
                {
                    ["result"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["value"] = new JsonArray(t.DevicePixelRatio, t.ViewportOffsetX, t.ViewportOffsetY, t.ViewportScale, t.Visible ? "visible" : "hidden", t.InnerWidth, t.InnerHeight),
                    },
                };
            case CdpMethods.PageGetFrameTree:
                return new JsonObject { ["frameTree"] = new JsonObject { ["frame"] = new JsonObject { ["id"] = target!.TargetId, ["loaderId"] = target.LoaderId, ["url"] = target.Url } } };
            case CdpMethods.DomDisable:
                return [];
            case CdpMethods.DomGetDocument:
                return new JsonObject { ["root"] = target!.Document.ToProtocol() };
            case CdpMethods.DomSnapshotCaptureSnapshot:
                return target!.Document.ToSnapshot();
            case CdpMethods.DomGetBoxModel:
                var node = Find(target!, parameters["backendNodeId"]!.GetValue<int>());
                var c = node.ContentBox ?? throw new FakeCdpError("Could not compute box model.");
                return new JsonObject { ["model"] = new JsonObject { ["content"] = new JsonArray(c[0], c[1], c[0] + c[2], c[1], c[0] + c[2], c[1] + c[3], c[0], c[1] + c[3]) } };
            case CdpMethods.AccessibilityGetPartialAXTree:
                var backend = parameters["backendNodeId"]!.GetValue<int>();
                Find(target!, backend);
                var ax = target!.Accessibility.TryGetValue(backend, out var entry) ? entry : (null, "generic");
                return new JsonObject
                {
                    ["nodes"] = new JsonArray(new JsonObject
                    {
                        ["backendDOMNodeId"] = backend,
                        ["role"] = new JsonObject { ["type"] = "role", ["value"] = ax.Role },
                        ["name"] = new JsonObject { ["type"] = "computedString", ["value"] = ax.Name ?? "" },
                    }),
                };
            case CdpMethods.DomGetNodeForLocation:
                // Viewport coordinates → document coordinates of the target's own document (its scroll offset).
                var (x, y) = (parameters["x"]!.GetValue<int>() + (target!.Document.ScrollX / target.DevicePixelRatio), parameters["y"]!.GetValue<int>() + (target.Document.ScrollY / target.DevicePixelRatio));
                var hit = target.Document.NodesOfDocument()
                    .Where(n => n.NodeType == 1 && n.Box is { } b && x >= b[0] / target.DevicePixelRatio && y >= b[1] / target.DevicePixelRatio &&
                                x < (b[0] + b[2]) / target.DevicePixelRatio && y < (b[1] + b[3]) / target.DevicePixelRatio)
                    .LastOrDefault() ?? throw new FakeCdpError("No node found at given location");
                return new JsonObject { ["backendNodeId"] = hit.BackendNodeId };
            default:
                throw new FakeCdpError($"'{method}' wasn't found");
        }
    }

    private static FakeDom Find(FakeTarget target, int backend) =>
        target.Document.SelfAndDescendants().FirstOrDefault(n => n.BackendNodeId == backend) ?? throw new FakeCdpError("No node with given id found");

    private string NewSession(FakeTarget target)
    {
        var session = $"S{Interlocked.Increment(ref _nextSession)}-{target.TargetId}";
        _sessions[session] = target;
        return session;
    }

    private sealed class FakeCdpError(string message) : Exception(message);
}

/// <summary>The machine as the CDP driver sees it: render widgets, windows, loopback listeners and endpoints (all scripted).</summary>
internal sealed class FakeCdpHost : ICdpHost
{
    public List<RenderWidgetInfo> Widgets { get; } = [];

    /// <summary>Window → parent window (0 = top level).</summary>
    public Dictionary<long, long> Parents { get; } = [];

    public Dictionary<long, NodeBounds> Windows { get; } = [];

    public List<LoopbackListener> Listeners { get; } = [];

    /// <summary>Port → <c>/json/version</c> body (missing = no answer).</summary>
    public Dictionary<int, string> Versions { get; } = [];

    /// <summary>Port → browser; a new connection gets the same browser unless it is closed.</summary>
    public Dictionary<int, FakeCdpBrowser> Browsers { get; } = [];

    public Dictionary<string, string> Files { get; } = [];

    public ConcurrentQueue<Uri> HttpRequests { get; } = new();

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

    public IReadOnlyList<LoopbackListener> LoopbackListeners() => Listeners.ToArray();

    public string? ProcessName(int processId) => "msedge.exe";

    public Task<string?> HttpGetAsync(Uri uri, TimeSpan timeout, CancellationToken cancellationToken)
    {
        HttpRequests.Enqueue(uri);
        return Task.FromResult(Versions.GetValueOrDefault(uri.Port));
    }

    public Task<ICdpTransport> ConnectAsync(Uri webSocketUrl, TimeSpan timeout, CancellationToken cancellationToken) =>
        Browsers.TryGetValue(webSocketUrl.Port, out var browser) && !browser.IsClosed
            ? Task.FromResult<ICdpTransport>(browser)
            : Task.FromException<ICdpTransport>(new IOException("connection refused"));

    public string? ReadFile(string path) => Files.GetValueOrDefault(path);

    /// <summary>A browser process with a debugging port: listener, <c>/json/version</c> and the browser.</summary>
    public FakeCdpBrowser AddBrowser(int port, int processId)
    {
        var browser = new FakeCdpBrowser();
        Listeners.Add(new LoopbackListener(port, processId));
        Versions[port] = Version(port);
        Browsers[port] = browser;
        return browser;
    }

    public static string Version(int port, string host = "127.0.0.1", string path = "/devtools/browser/abc") =>
        JsonSerializer.Serialize(new Dictionary<string, string> { ["Browser"] = "Edg/139.0", ["webSocketDebuggerUrl"] = $"ws://{host}:{port}{path}" });
}
