using Uix.Core.Drivers;
using Uix.Tests.Shared;

namespace Uix.Driver.Ocr.Tests;

/// <summary>A word on the fake screen: text, line number (reading order) and rectangle in physical pixels.</summary>
internal sealed record FakeScreenWord(string Text, int Line, NodeBounds Bounds);

/// <summary>A top-level window of the fake screen; earlier entries in <see cref="FakeOcrScreen.Windows"/> lie on top.</summary>
internal sealed record FakeWindow(long Handle, int ProcessId, NodeBounds Bounds);

/// <summary>
/// Fake screen (SPEC-PHASE5 §10): captures paint every word as a solid rectangle in its own colour (index + 1 in the blue/green
/// channels) on white, so <see cref="FakeOcrEngine"/> can find the words again in any crop or enlargement – tiling, upscaling and the
/// mapping back to screen pixels are exercised for real. Windows decide <c>WindowFromPoint</c> (occlusion).
/// </summary>
internal sealed class FakeOcrScreen : IOcrScreen
{
    public const long DesktopHandle = 1;

    public List<FakeScreenWord> Words { get; } = [];

    /// <summary>Top first.</summary>
    public List<FakeWindow> Windows { get; } = [];

    /// <summary>Child window → top-level window.</summary>
    public Dictionary<long, long> Roots { get; } = [];

    public NodeBounds VirtualScreen { get; set; } = new(0, 0, 30000, 4000);

    public int Captures { get; private set; }

    public OcrImage Capture(NodeBounds area)
    {
        Captures++;
        var bytes = new byte[area.Width * area.Height * 4];
        Array.Fill(bytes, (byte)255);
        for (var i = 0; i < Words.Count; i++)
        {
            var b = Words[i].Bounds;
            var color = i + 1;
            for (var y = Math.Max(b.Y, area.Y); y < Math.Min(b.Bottom, area.Bottom); y++)
            {
                for (var x = Math.Max(b.X, area.X); x < Math.Min(b.Right, area.Right); x++)
                {
                    var offset = (((y - area.Y) * area.Width) + (x - area.X)) * 4;
                    bytes[offset] = (byte)(color & 0xFF);
                    bytes[offset + 1] = (byte)(color >> 8);
                    bytes[offset + 2] = 0;
                }
            }
        }

        return new OcrImage(area.Width, area.Height, bytes);
    }

    public long TopLevelWindowAt(int x, int y) =>
        Windows.FirstOrDefault(w => x >= w.Bounds.X && y >= w.Bounds.Y && x < w.Bounds.Right && y < w.Bounds.Bottom)?.Handle ?? DesktopHandle;

    public long TopLevelOf(long window) =>
        Roots.TryGetValue(window, out var root) ? root : Windows.Any(w => w.Handle == window) || window == DesktopHandle ? window : 0;

    public long TopLevelWindowOf(int processId, NodeBounds bounds)
    {
        var cx = bounds.X + (bounds.Width / 2);
        var cy = bounds.Y + (bounds.Height / 2);
        return Windows.FirstOrDefault(w => w.ProcessId == processId && cx >= w.Bounds.X && cy >= w.Bounds.Y && cx < w.Bounds.Right && cy < w.Bounds.Bottom)?.Handle ?? 0;
    }

    public NodeBounds? WindowBounds(long window) =>
        window == DesktopHandle ? VirtualScreen : Windows.FirstOrDefault(w => w.Handle == window)?.Bounds;

    public bool IsDesktop(long window) => window == DesktopHandle;

    /// <summary>Adds a line of words starting at (<paramref name="x"/>, <paramref name="y"/>), 20 px high, 8 px per character, 12 px apart.</summary>
    public FakeOcrScreen Line(int x, int y, params string[] words) => Line(x, y, 20, words);

    public FakeOcrScreen Line(int x, int y, int height, params string[] words)
    {
        var line = Words.Count == 0 ? 0 : Words.Max(w => w.Line) + 1;
        foreach (var word in words)
        {
            var width = word.Length * 8;
            Words.Add(new FakeScreenWord(word, line, new NodeBounds(x, y, width, height)));
            x += width + 12;
        }

        return this;
    }

    public FakeScreenWord Word(string text) => Words.Single(w => w.Text == text);
}

/// <summary>
/// Fake engine: finds the coloured word rectangles of <see cref="FakeOcrScreen"/> in the image (only pixels of exactly the word's
/// colour, so blended edges of an enlargement do not count), groups them by line and reports image coordinates.
/// </summary>
internal sealed class FakeOcrEngine(FakeOcrScreen screen, int maxImageDimension = 10000) : IOcrEngine
{
    private int _calls;

    public string Language { get; set; } = "de-DE";

    public int MaxImageDimension { get; } = maxImageDimension;

    public int Calls => Volatile.Read(ref _calls);

    /// <summary>Sizes of the recognised images, in call order.</summary>
    public List<(int Width, int Height)> Images { get; } = [];

    /// <summary>Blocks every call until set (timeouts).</summary>
    public ManualResetEventSlim? Gate { get; set; }

    public int? WorkerThread { get; private set; }

    public bool Disposed { get; private set; }

    public OcrEngineResult Recognize(OcrImage image, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        WorkerThread = Environment.CurrentManagedThreadId;
        lock (Images)
        {
            Images.Add((image.Width, image.Height));
        }

        Gate?.Wait(TimeSpan.FromSeconds(30), CancellationToken.None);
        if (image.Width > MaxImageDimension || image.Height > MaxImageDimension)
        {
            throw new ArgumentException("image too large for the engine");
        }

        var boxes = new Dictionary<int, (int Left, int Top, int Right, int Bottom)>();
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var offset = ((y * image.Width) + x) * 4;
                if (image.Bgra[offset + 2] != 0)
                {
                    continue; // white background or a blended edge
                }

                var color = image.Bgra[offset] | (image.Bgra[offset + 1] << 8);
                if (color == 0 || color > screen.Words.Count)
                {
                    continue;
                }

                boxes[color] = boxes.TryGetValue(color, out var box)
                    ? (Math.Min(box.Left, x), Math.Min(box.Top, y), Math.Max(box.Right, x + 1), Math.Max(box.Bottom, y + 1))
                    : (x, y, x + 1, y + 1);
            }
        }

        var words = boxes.Select(kv => (Word: screen.Words[kv.Key - 1], Box: kv.Value)).ToArray();
        var lines = words.GroupBy(w => w.Word.Line).OrderBy(g => g.Key)
            .Select(g =>
            {
                var ordered = g.OrderBy(w => w.Box.Left).ToArray();
                return new OcrEngineLine(
                    string.Join(' ', ordered.Select(w => w.Word.Text)),
                    ordered.Select(w => new OcrEngineWord(w.Word.Text, w.Box.Left, w.Box.Top, w.Box.Right - w.Box.Left, w.Box.Bottom - w.Box.Top)).ToArray());
            })
            .ToArray();
        return new OcrEngineResult(lines);
    }

    public void Dispose() => Disposed = true;
}

internal sealed class FakeOcrEngineFactory(FakeOcrEngine engine) : IOcrEngineFactory
{
    public int Creates { get; private set; }

    public int Probes { get; private set; }

    /// <summary><c>null</c> = no OCR language installed.</summary>
    public string? Language { get; set; } = "de-DE";

    public void InitializeThread()
    {
    }

    public void UninitializeThread()
    {
    }

    public OcrEngineProbe Probe(string? language)
    {
        Probes++;
        return Language is null
            ? new OcrEngineProbe(null, [], "No OCR language is installed.")
            : new OcrEngineProbe(language ?? Language, [Language], null);
    }

    public IOcrEngine Create(string? language)
    {
        Creates++;
        return Language is null ? throw new OcrUnavailableException("No OCR language is installed.") : engine;
    }
}

/// <summary>Host side over <see cref="FakeNode"/>s (tech <c>uia</c>): process ids per node, vanished hosts, windows.</summary>
internal sealed class FakeOcrHosts : IOcrHostAccess
{
    public string HostTech => "uia";

    public Dictionary<string, int> Pids { get; } = [];

    public HashSet<FakeNode> Gone { get; } = [];

    /// <summary>Host element per top-level window (hit tests).</summary>
    public Dictionary<long, FakeNode> WindowElements { get; } = [];

    public OcrHostInfo Describe(INode host)
    {
        var node = (FakeNode)host;
        return new OcrHostInfo(node.Bounds, node.IsOffscreen, Pids.GetValueOrDefault(node.Identity, 4242), node.GetAttribute("process"), node.NativeWindow);
    }

    public ValueTask<INode> RefreshAsync(INode host, CancellationToken cancellationToken) =>
        Gone.Contains((FakeNode)host) ? throw new ElementStaleException("gone") : ValueTask.FromResult(host);

    public ValueTask<INode?> FromWindowAsync(long window, CancellationToken cancellationToken) =>
        ValueTask.FromResult<INode?>(WindowElements.GetValueOrDefault(window));
}

/// <summary>A clock tests move by hand.</summary>
internal sealed class ManualClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(int milliseconds) => Now += TimeSpan.FromMilliseconds(milliseconds);
}

/// <summary>A complete OCR setup over fakes: one window 100 (pid 4242) with a canvas pane, both hosts.</summary>
internal sealed class OcrHarness : IDisposable
{
    public OcrHarness(OcrOptions? options = null, int maxImageDimension = 10000, NodeBounds? window = null)
    {
        var bounds = window ?? new NodeBounds(100, 100, 800, 600);
        Screen.Windows.Add(new FakeWindow(100, 4242, bounds));
        Engine = new FakeOcrEngine(Screen, maxImageDimension);
        Factory = new FakeOcrEngineFactory(Engine);
        Canvas = new FakeNode("pane", ("aid", "Canvas"), ("fw", "WinForm")).Hwnd(101).At(bounds.X + 8, bounds.Y + 40, bounds.Width - 16, bounds.Height - 48);
        Window = new FakeNode("window", ("aid", "OcrForm"), ("name", "Uix OCR Canvas"), ("process", "Uix.TestApp.WinForms.exe"), ("class", "Form"))
            .Hwnd(100).At(bounds.X, bounds.Y, bounds.Width, bounds.Height).Add(Canvas);
        Desktop = new FakeNode("pane", ("name", "Desktop 1"), ("class", "#32769")).Add(Window);
        Screen.Roots[101] = 100;
        Hosts.WindowElements[100] = Window;
        Driver = new OcrDriver(options ?? new OcrOptions(), Screen, Factory, Hosts, Clock);
        Host = new FakeDriver(Desktop);
        Drivers = new DriverRegistry([Host, Driver], "uia");
    }

    public FakeOcrScreen Screen { get; } = new();

    public FakeOcrEngine Engine { get; }

    public FakeOcrEngineFactory Factory { get; }

    public FakeOcrHosts Hosts { get; } = new();

    public ManualClock Clock { get; } = new();

    public FakeNode Desktop { get; }

    public FakeNode Window { get; }

    public FakeNode Canvas { get; }

    public OcrDriver Driver { get; }

    public FakeDriver Host { get; }

    public DriverRegistry Drivers { get; }

    public void Dispose() => Driver.Dispose();
}
