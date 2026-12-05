using System.Collections.Concurrent;
using System.Threading.Channels;
using Uix.Core.Drivers;
using Uix.Daemon.Elements;
using Uix.Daemon.Highlight;
using Uix.Daemon.Picker;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Input;
using Uix.Platform.Windows.Overlay;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests.Fakes;

internal sealed class FakePickerPlatform : IPickerPlatform
{
    private readonly Lock _gate = new();

    public Exception? StartFailure { get; set; }

    public int StartCount { get; private set; }

    public FakeInput? Input { get; private set; }

    public ConcurrentQueue<(ScreenRect Bounds, string Label)> Shown { get; } = new();

    public bool OverlayVisible { get; private set; }

    public Task<IPickerInput> StartInputAsync()
    {
        lock (_gate)
        {
            if (StartFailure is not null)
            {
                throw StartFailure;
            }

            StartCount++;
            Input = new FakeInput();
            return Task.FromResult<IPickerInput>(Input);
        }
    }

    public Task ShowHighlightAsync(ScreenRect bounds, string label)
    {
        Shown.Enqueue((bounds, label));
        OverlayVisible = true;
        return Task.CompletedTask;
    }

    public Task HideHighlightAsync()
    {
        OverlayVisible = false;
        return Task.CompletedTask;
    }
}

internal sealed class FakeInput : IPickerInput
{
    private readonly Channel<PickerInputEvent> _moves = Channel.CreateBounded<PickerInputEvent>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Channel<PickerInputEvent> _events = Channel.CreateUnbounded<PickerInputEvent>();

    public ChannelReader<PickerInputEvent> Moves => _moves.Reader;

    public ChannelReader<PickerInputEvent> Events => _events.Reader;

    /// <summary>"Hooks removed".</summary>
    public bool Stopped { get; private set; }

    public void Move(int x, int y) => _moves.Writer.TryWrite(new PickerInputEvent(PickerInputKind.Move, x, y));

    public void Click(int x, int y) => _events.Writer.TryWrite(new PickerInputEvent(PickerInputKind.Click, x, y));

    public void Escape() => _events.Writer.TryWrite(new PickerInputEvent(PickerInputKind.Cancel, 0, 0));

    /// <summary>F2 (the real hooks also let clicks through during the pause; the fake does not filter).</summary>
    public void PressF2() => _events.Writer.TryWrite(new PickerInputEvent(PickerInputKind.Pause, 0, 0));

    public Task StopAsync()
    {
        Stopped = true;
        _moves.Writer.TryComplete();
        _events.Writer.TryComplete();
        return Task.CompletedTask;
    }
}

/// <summary>
/// Fake element tree: desktop <c>e:1</c> → window <c>e:2</c> → <see cref="ChildCount"/> buttons <c>e:100</c>, <c>e:101</c>, …
/// Screen = vertical strip of 100px-high buttons: y 0–99 → button 0, 100–199 → button 1, …; y &lt; 0 → nothing.
/// </summary>
internal sealed class FakeElementService : IElementService
{
    public const string DesktopId = "e:1";
    public const string WindowId = "e:2";

    public Func<int, int, Task<LocatedNode?>>? Override { get; set; }

    /// <summary>Like <see cref="Override"/>, with the lookup's cancellation token (e.g. a hung target).</summary>
    public Func<int, int, CancellationToken, Task<LocatedNode?>>? OverrideWithToken { get; set; }

    /// <summary>Thrown by tree/property calls for that elementId (e.g. a stale, elevated or hung element).</summary>
    public ConcurrentDictionary<string, Exception> Failures { get; } = new();

    public int ChildCount { get; set; } = 5;

    public ConcurrentQueue<(string Method, string ElementId, TreeView View)> Calls { get; } = new();

    public static NodeSummary Desktop { get; } = new()
    {
        ElementId = DesktopId, Tech = "uia", Role = "pane", Name = "Desktop 1", ClassName = "#32769", Pid = 4, IsOffscreen = false,
    };

    public static NodeSummary Window { get; } = new()
    {
        ElementId = WindowId, Tech = "uia", Role = "window", Name = "Fake App", AutomationId = "FakeWindow", Pid = 4242,
        Process = "fake.exe", Rect = new Rect(0, 0, 800, 600), IsOffscreen = false,
    };

    public static NodeSummary NodeFor(int index) => new()
    {
        ElementId = $"e:{100 + index}",
        Tech = "uia",
        Role = "button",
        Name = $"Element {index}",
        AutomationId = $"el{index}",
        Pid = 4242,
        Process = "fake.exe",
        Rect = new Rect(0, index * 100, 80, 100),
        IsOffscreen = false,
    };

    /// <summary>The element with the keyboard focus (recorder, S27); <c>null</c> = none.</summary>
    public Func<LocatedNode?>? Focused { get; set; }

    public Task<LocatedNode?> FocusedAsync(CancellationToken cancellationToken) => Task.FromResult(Focused?.Invoke());

    /// <summary>The located node of button <paramref name="index"/>, as a hit test returns it.</summary>
    public static LocatedNode Located(int index) => new(NodeFor(index), $"fake:{index}");

    public Task<LocatedNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken)
    {
        if (OverrideWithToken is not null)
        {
            return OverrideWithToken(x, y, cancellationToken);
        }

        if (Override is not null)
        {
            return Override(x, y);
        }

        if (y < 0)
        {
            return Task.FromResult<LocatedNode?>(null);
        }

        var index = y / 100;
        return Task.FromResult<LocatedNode?>(new LocatedNode(NodeFor(index), $"fake:{index}"));
    }

    public Task<IReadOnlyList<NodeSummary>> GetRootsAsync(TreeView view, CancellationToken cancellationToken)
    {
        Calls.Enqueue(("roots", "", view));
        return Task.FromResult<IReadOnlyList<NodeSummary>>([Desktop]);
    }

    public Task<ChildrenPage> GetChildrenAsync(string elementId, TreeView view, int offset, int limit, CancellationToken cancellationToken)
    {
        Calls.Enqueue(("children", elementId, view));
        Check(elementId);
        IReadOnlyList<NodeSummary> all = elementId switch
        {
            DesktopId => [Window],
            WindowId => Enumerable.Range(0, ChildCount).Select(NodeFor).ToArray(),
            _ => [],
        };
        return Task.FromResult(new ChildrenPage(all.Skip(offset).Take(limit).ToArray(), all.Count));
    }

    /// <summary>Runs before <see cref="GetPathAsync"/> (e.g. a hung target that only the cancellation token ends).</summary>
    public Func<string, CancellationToken, Task>? BeforePath { get; set; }

    public async Task<IReadOnlyList<NodeSummary>> GetPathAsync(string elementId, TreeView view, CancellationToken cancellationToken)
    {
        Calls.Enqueue(("path", elementId, view));
        if (BeforePath is not null)
        {
            await BeforePath(elementId, cancellationToken);
        }

        Check(elementId);
        IReadOnlyList<NodeSummary> path = elementId switch
        {
            DesktopId => [Desktop],
            WindowId => [Desktop, Window],
            _ => [Desktop, Window, NodeFor(int.Parse(elementId[2..], System.Globalization.CultureInfo.InvariantCulture) - 100)],
        };
        return path;
    }

    public Task<ElementPropertiesResult> GetPropertiesAsync(string elementId, CancellationToken cancellationToken)
    {
        Calls.Enqueue(("properties", elementId, TreeView.Control));
        Check(elementId);
        return Task.FromResult(new ElementPropertiesResult
        {
            Properties =
            [
                new Property { Name = "AutomationId", Value = "el0", ValueType = PropertyValueType.String },
                new Property { Name = "IsEnabled", Value = "true", ValueType = PropertyValueType.Bool },
            ],
            Patterns = ["Invoke"],
        });
    }

    /// <summary>Replaces the summary <see cref="DescribeAsync"/> returns for an id (null = default).</summary>
    public Func<string, NodeSummary?>? DescribeOverride { get; set; }

    public Task<NodeSummary> DescribeAsync(string elementId, CancellationToken cancellationToken)
    {
        Calls.Enqueue(("describe", elementId, TreeView.Control));
        Check(elementId);
        if (DescribeOverride?.Invoke(elementId) is { } replaced)
        {
            return Task.FromResult(replaced);
        }

        return Task.FromResult(elementId switch
        {
            DesktopId => Desktop,
            WindowId => Window,
            _ => Button(int.Parse(elementId[2..], System.Globalization.CultureInfo.InvariantCulture) - 100),
        });
    }

    private NodeSummary Button(int index) => NodeFor(index) with { IsOffscreen = Offscreen.Contains(index) };

    /// <summary>Buttons with these indexes report <c>isOffscreen: true</c> (selector matches and <see cref="DescribeAsync"/>).</summary>
    public HashSet<int> Offscreen { get; } = [];

    /// <summary>Appended to the button names the selector driver sees (e.g. to make a regex backtrack).</summary>
    public string NamePadding { get; set; } = "";

    /// <summary>Runs before every selector search of the fake driver (inject delays or failures).</summary>
    public Func<INode, CancellationToken, Task>? BeforeFind { get; set; }

    /// <summary>Contexts whose searches "do not respond" (skipped, reported as <c>PartialResult</c>).</summary>
    public Func<INode, bool>? Unresponsive { get; set; }

    private (string Key, DriverRegistry Drivers, FakeNode Desktop)? _tree;

    /// <summary>
    /// The same tree as a <see cref="FakeTree"/>-style driver; nodes carry their <see cref="NodeSummary"/> as tag. Built once
    /// per configuration (<see cref="ChildCount"/>, <see cref="NamePadding"/>, <see cref="Offscreen"/>), so identities stay
    /// stable across calls (the generator relies on that).
    /// </summary>
    public DriverRegistry Drivers => Tree().Drivers;

    public NodeSummary Register(INode node) => (NodeSummary)((FakeNode)node).Tag!;

    public Task<INode> ResolveNodeAsync(string elementId, CancellationToken cancellationToken)
    {
        Calls.Enqueue(("resolve", elementId, TreeView.Control));
        Check(elementId);
        var desktop = Tree().Desktop;
        INode node = elementId == DesktopId ? desktop : desktop.Descendants().Single(n => ((NodeSummary)n.Tag!).ElementId == elementId);
        return Task.FromResult(node);
    }

    private (string Key, DriverRegistry Drivers, FakeNode Desktop) Tree()
    {
        var key = $"{ChildCount}|{NamePadding}|{string.Join(",", Offscreen.Order())}";
        if (_tree is { } cached && cached.Key == key)
        {
            return cached;
        }

        // Same rectangles as the NodeSummary tags (S12a anchors): buttons stacked vertically, 100 px apart.
        var window = new FakeNode("window", ("aid", "FakeWindow"), ("name", "Fake App"), ("process", "fake.exe")) { Tag = Window }.At(0, 0, 800, 600);
        window.Add(Enumerable.Range(0, ChildCount)
            .Select(i => new FakeNode("button", ("aid", $"el{i}"), ("name", $"Element {i}{NamePadding}"), ("process", "fake.exe"))
            {
                Tag = Button(i),
                IsOffscreen = Offscreen.Contains(i),
            }.At(0, i * 100, 80, 100))
            .ToArray());
        var desktop = new FakeNode("pane", ("name", "Desktop 1"), ("class", "#32769")) { Tag = Desktop }.Add(window);
        var driver = new FakeDriver(desktop)
        {
            BeforeFind = (node, ct) => BeforeFind?.Invoke(node, ct) ?? Task.CompletedTask,
            Unresponsive = node => Unresponsive?.Invoke(node) == true,
        };
        _tree = (key, new DriverRegistry([driver], "uia"), desktop);
        return _tree.Value;
    }

    private void Check(string elementId)
    {
        if (Failures.TryGetValue(elementId, out var failure))
        {
            throw failure;
        }

        var known = elementId is DesktopId or WindowId ||
                    (int.TryParse(elementId.AsSpan(2), System.Globalization.CultureInfo.InvariantCulture, out var n) && n >= 100 && n < 100 + ChildCount);
        if (!known)
        {
            throw new ElementStaleException($"Unknown or expired elementId '{elementId}'.");
        }
    }
}

internal sealed class FakePickerClient(int id) : IPickerClient
{
    public int Id { get; } = id;

    public bool FailOnHover { get; set; }

    public Channel<object> Notifications { get; } = Channel.CreateUnbounded<object>();

    public bool HasPending => Notifications.Reader.TryPeek(out _);

    public Task NotifyHoverAsync(NodeSummary node)
    {
        if (FailOnHover)
        {
            throw new IOException("pipe broken");
        }

        Notifications.Writer.TryWrite(new PickerHoverNotification { Node = node });
        return Task.CompletedTask;
    }

    public Task NotifyPickedAsync(PickerPickedNotification notification)
    {
        Notifications.Writer.TryWrite(notification);
        return Task.CompletedTask;
    }

    public Task NotifyCancelledAsync(PickerCancelReason reason)
    {
        Notifications.Writer.TryWrite(new PickerCancelledNotification { Reason = reason });
        return Task.CompletedTask;
    }

    public Task NotifyPausedAsync(int durationMs)
    {
        Notifications.Writer.TryWrite(new PickerPausedNotification { DurationMs = durationMs });
        return Task.CompletedTask;
    }

    public async Task<T> NextAsync<T>(TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(5));
        var item = await Notifications.Reader.ReadAsync(cts.Token);
        return Assert.IsType<T>(item);
    }
}

internal sealed class FakeHighlightPlatform : IHighlightPlatform
{
    public ConcurrentQueue<(IReadOnlyList<HighlightBox> Boxes, uint Color)> Shown { get; } = new();

    public int HideCount { get; private set; }

    /// <summary>The next show draws the first box, then fails (e.g. out of window handles).</summary>
    public bool FailNextShow { get; set; }

    /// <summary>Boxes currently on screen (empty after a hide).</summary>
    public IReadOnlyList<HighlightBox> Visible { get; private set; } = [];

    public Task ShowAsync(IReadOnlyList<HighlightBox> boxes, uint colorRgb)
    {
        if (FailNextShow)
        {
            FailNextShow = false;
            Visible = boxes.Take(1).ToArray();
            throw new InvalidOperationException("CreateWindowEx failed");
        }

        Shown.Enqueue((boxes.ToArray(), colorRgb));
        Visible = boxes.ToArray();
        return Task.CompletedTask;
    }

    public Task HideAsync()
    {
        HideCount++;
        Visible = [];
        return Task.CompletedTask;
    }
}

/// <summary>Screen of a fixed size; captures are solid images of the requested (scaled) size in <see cref="FillRgb"/>.</summary>
internal sealed class FakeScreenCapturePlatform : Uix.Daemon.Screenshots.IScreenCapturePlatform
{
    public ScreenRect VirtualScreen { get; set; } = new(0, 0, 1920, 1080);

    public ConcurrentQueue<(ScreenRect Area, int? MaxDimension)> Captures { get; } = new();

    /// <summary>Process owning the (deepest) window at a point (occlusion probe); default: none.</summary>
    public Func<ScreenPoint, int> ProcessAt { get; set; } = _ => 0;

    /// <summary>Process owning that window's top-level window; default: the same as <see cref="ProcessAt"/>.</summary>
    public Func<ScreenPoint, int>? RootProcessAt { get; set; }

    /// <summary>Colour of every captured pixel as 0xRRGGBB.</summary>
    public uint FillRgb { get; set; } = 0x336699;

    /// <summary>Thrown by the next capture (e.g. a locked desktop).</summary>
    public Exception? Failure { get; set; }

    /// <summary>Awaited before a capture completes (e.g. to test cancellation).</summary>
    public Func<CancellationToken, Task>? BeforeCapture { get; set; }

    public async Task<Uix.Daemon.Screenshots.CapturedImage> CaptureAsync(ScreenRect area, int? maxDimension, CancellationToken cancellationToken)
    {
        Captures.Enqueue((area, maxDimension));
        if (BeforeCapture is { } before)
        {
            await before(cancellationToken);
        }

        if (Failure is { } failure)
        {
            throw failure;
        }

        var (width, height) = Uix.Platform.Windows.Capture.ScreenCapture.ScaledSize(area.Width, area.Height, maxDimension);
        var bgra = new byte[width * height * 4];
        for (var i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = (byte)FillRgb;
            bgra[i + 1] = (byte)(FillRgb >> 8);
            bgra[i + 2] = (byte)(FillRgb >> 16);
        }

        return new(Uix.Platform.Windows.Imaging.PngEncoder.EncodeBgra(bgra, width, height, width * 4), width, height);
    }

    /// <summary>Set-of-Mark marks per capture (S26); they are drawn into the fake image like the real platform does.</summary>
    public ConcurrentQueue<IReadOnlyList<Uix.Platform.Windows.Imaging.SetOfMark>> Marks { get; } = new();

    public async Task<Uix.Daemon.Screenshots.CapturedImage> CaptureAsync(
        ScreenRect area, int? maxDimension, IReadOnlyList<Uix.Platform.Windows.Imaging.SetOfMark> marks, CancellationToken cancellationToken)
    {
        Marks.Enqueue(marks);
        var plain = await CaptureAsync(area, maxDimension, cancellationToken);
        if (marks.Count == 0)
        {
            return plain;
        }

        var (width, height) = Uix.Platform.Windows.Capture.ScreenCapture.ScaledSize(area.Width, area.Height, maxDimension);
        var bgra = new byte[width * height * 4];
        for (var i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = (byte)FillRgb;
            bgra[i + 1] = (byte)(FillRgb >> 8);
            bgra[i + 2] = (byte)(FillRgb >> 16);
            bgra[i + 3] = 0xFF;
        }

        Uix.Platform.Windows.Imaging.SetOfMarkRenderer.Draw(bgra, width, height, marks);
        return new(Uix.Platform.Windows.Imaging.PngEncoder.EncodeBgra(bgra, width, height, width * 4), width, height);
    }

    /// <summary>Handle of the top-level window at a point; default: unknown (0, then only process ids are compared).</summary>
    public Func<ScreenPoint, long> RootWindowAt { get; set; } = _ => 0;

    /// <summary>Top-level window of a native window (<c>GA_ROOT</c>); missing = unknown.</summary>
    public ConcurrentDictionary<long, long> RootWindows { get; } = new();

    public Uix.Daemon.Screenshots.WindowOwners OwnersAt(ScreenPoint point)
    {
        var window = ProcessAt(point);
        return new(window, RootProcessAt is { } root ? root(point) : window, RootWindowAt(point));
    }

    public long RootWindowOf(long windowHandle) => RootWindows.GetValueOrDefault(windowHandle);
}
