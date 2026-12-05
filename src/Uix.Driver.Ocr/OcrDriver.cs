using Uix.Core.Drivers;
using Uix.Core.Selectors;

namespace Uix.Driver.Ocr;

/// <summary>
/// The local OCR driver <c>ocr::</c> (S25, SPEC-PHASE5 §4). Strictly opt-in (invariant 22): it only recognises for <c>ocr::</c> segments,
/// <c>tech: "ocr"</c> hit tests and actions on OCR elements; it claims no window and stitches nothing. An entry root (<c>region</c>)
/// attaches to any host element with a rectangle (UIA); below it the lines and words of the visible part of the host. Words whose
/// centre lies on another top-level window than the host's are dropped (occlusion, AK-O5). Elements are snapshots identified by top-level
/// window + quantised relative rectangle + text; <see cref="ResolveAsync"/> re-recognises and finds them again within ± 3 px.
/// </summary>
public sealed class OcrDriver : IDriver, IDisposable
{
    public const string TechName = "ocr";

    /// <summary>The stale check accepts an element again if each edge moved at most this far (relative to its window).</summary>
    public const int StaleTolerance = 3;

    private readonly OcrOptions _options;
    private readonly IOcrScreen _screen;
    private readonly IOcrHostAccess _hosts;
    private OcrEngineProbe? _probe;

    public OcrDriver(OcrOptions options, IOcrScreen screen, IOcrEngineFactory factory, IOcrHostAccess hosts, TimeProvider? time = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _screen = screen ?? throw new ArgumentNullException(nameof(screen));
        _hosts = hosts ?? throw new ArgumentNullException(nameof(hosts));
        Recognizer = new OcrRecognizer(options, screen, factory, time);
        Root = new OcrNode(OcrHandle.DriverRoot);
    }

    public string Tech => TechName;

    public OcrOptions Options => _options;

    public OcrRecognizer Recognizer { get; }

    public OcrDiagnostics Diagnostics => Recognizer.Diagnostics;

    public OcrNode Root { get; }

    public DriverVocabulary Vocabulary => OcrVocabulary.Vocabulary;

    public GeneratorProfile Generation => OcrVocabulary.Generation;

    /// <summary>The language probe has run (<see cref="ProbeAsync"/>).</summary>
    public OcrEngineProbe? LastProbe => Volatile.Read(ref _probe);

    /// <summary>
    /// Ready unless configured off or the probe found no OCR language (invariant 14: the daemon starts anyway). Before the probe has
    /// answered the driver counts as ready; a missing language then surfaces as an error of the first recognition.
    /// </summary>
    public DriverAvailability Availability =>
        !_options.Enabled ? DriverAvailability.Unavailable("disabled in the configuration (drivers.ocr.enabled = false)")
        : LastProbe is { Language: null } probe ? DriverAvailability.Unavailable(probe.Reason ?? "no OCR language")
        : DriverAvailability.Ready;

    /// <summary>One line for logs and <c>driverStatus</c>.</summary>
    public string StatusDetail =>
        !_options.Enabled ? "disabled in the configuration"
        : LastProbe is not { } probe ? "language not probed yet"
        : probe.Language is null ? probe.Reason ?? "no OCR language"
        : $"language {probe.Language} (installed: {string.Join(", ", probe.Installed)}), upscale {_options.Upscale.ToString().ToLowerInvariant()}, cache {_options.CacheMaxAge.TotalMilliseconds:0} ms";

    /// <summary>Asks the engine which language it would use (on the OCR worker; no capture, no recognition).</summary>
    public async Task<OcrEngineProbe> ProbeAsync(CancellationToken cancellationToken)
    {
        var probe = await Recognizer.ProbeAsync(cancellationToken).ConfigureAwait(false);
        Volatile.Write(ref _probe, probe);
        return probe;
    }

    public IEnumerable<SelectorDiagnostic> Check(Segment segment) => OcrVocabulary.Check(segment);

    public bool CanAttachTo(string hostTech) => CrossTech.SameTech(hostTech, _hosts.HostTech);

    public ValueTask<INode> GetRootAsync(CancellationToken cancellationToken) => ValueTask.FromResult<INode>(Root);

    /// <summary>
    /// The one region of the host (child and descendant alike: regions of nested hosts would lie inside it). None for hosts without a
    /// visible rectangle, the desktop, or hosts that are not on any top-level window.
    /// </summary>
    public async ValueTask<FindResult> AttachAsync(INode host, Combinator combinator, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!CrossTech.SameTech(host.Tech, _hosts.HostTech))
        {
            return FindResult.Empty;
        }

        var resolved = ResolveHost(host);
        await Task.CompletedTask.ConfigureAwait(false);
        return resolved is null ? FindResult.Empty : FindResult.Of([new OcrNode(new OcrHandle(resolved, OcrVocabulary.Region, null, null))]);
    }

    public async ValueTask<FindResult> FindAsync(INode context, Segment segment, Combinator combinator, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context is not OcrNode { Handle: var handle } || handle.IsDriverRoot)
        {
            return FindResult.Empty;
        }

        switch (handle.Role)
        {
            case OcrVocabulary.Region:
                var lines = await RecognizeAsync(handle.Host!, hitTest: false, cancellationToken).ConfigureAwait(false);
                if (combinator == Combinator.Child)
                {
                    return FindResult.Of(lines.Select(l => (INode)new OcrNode(new OcrHandle(handle.Host, OcrVocabulary.Line, l, null))).ToArray());
                }

                var candidates = new List<INode>();
                var containers = new List<int>();
                foreach (var line in lines)
                {
                    var lineIndex = candidates.Count;
                    candidates.Add(new OcrNode(new OcrHandle(handle.Host, OcrVocabulary.Line, line, null)));
                    containers.Add(-1);
                    foreach (var word in line.Words)
                    {
                        candidates.Add(new OcrNode(new OcrHandle(handle.Host, OcrVocabulary.Word, line, word)));
                        containers.Add(lineIndex);
                    }
                }

                return new FindResult(candidates, [], containers);
            case OcrVocabulary.Line:
                return FindResult.Of(handle.Line!.Words.Select(w => (INode)new OcrNode(handle with { Role = OcrVocabulary.Word, Word = w })).ToArray());
            default:
                return FindResult.Empty;
        }
    }

    public ValueTask<IReadOnlyList<INode>> GetPathAsync(INode node, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node is not OcrNode ocr)
        {
            throw new ArgumentException($"Not an OCR node: {node}", nameof(node));
        }

        return ValueTask.FromResult<IReadOnlyList<INode>>(PathOf(ocr.Handle));
    }

    /// <summary>Root, region, line (for a word), element.</summary>
    public IReadOnlyList<OcrNode> PathOf(OcrHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            return [Root];
        }

        var path = new List<OcrNode> { Root, new(new OcrHandle(handle.Host, OcrVocabulary.Region, null, null)) };
        if (handle.Role == OcrVocabulary.Word)
        {
            path.Add(new OcrNode(handle with { Role = OcrVocabulary.Line, Word = null }));
        }

        if (handle.Role != OcrVocabulary.Region)
        {
            path.Add(new OcrNode(handle));
        }

        return path;
    }

    /// <summary>Children for the tree: lines of a region, words of a line.</summary>
    public async Task<IReadOnlyList<OcrNode>> GetChildrenAsync(OcrHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            return [];
        }

        var fresh = await ResolveAsync(handle, cancellationToken).ConfigureAwait(false);
        return fresh.Role switch
        {
            OcrVocabulary.Region => (await RecognizeAsync(fresh.Host!, hitTest: false, cancellationToken).ConfigureAwait(false))
                .Select(l => new OcrNode(new OcrHandle(fresh.Host, OcrVocabulary.Line, l, null))).ToArray(),
            OcrVocabulary.Line => fresh.Line!.Words.Select(w => new OcrNode(fresh with { Role = OcrVocabulary.Word, Word = w })).ToArray(),
            _ => [],
        };
    }

    /// <summary>
    /// The OCR element at a physical point (SPEC-PHASE5 §4.6, only with <c>tech: "ocr"</c>): host = the top-level window under the point;
    /// the word containing the point, else the line, else the region. <c>null</c> on the desktop or outside any window.
    /// </summary>
    public async Task<OcrNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken)
    {
        var window = _screen.TopLevelWindowAt(x, y);
        if (window == 0 || _screen.IsDesktop(window))
        {
            return null;
        }

        var hostNode = await _hosts.FromWindowAsync(window, cancellationToken).ConfigureAwait(false);
        if (hostNode is null || ResolveHost(hostNode) is not { } host)
        {
            return null;
        }

        var lines = await RecognizeAsync(host, hitTest: true, cancellationToken).ConfigureAwait(false);
        foreach (var line in lines)
        {
            foreach (var word in line.Words)
            {
                if (ContainsPoint(word.Bounds, x, y))
                {
                    return new OcrNode(new OcrHandle(host, OcrVocabulary.Word, line, word));
                }
            }
        }

        var hitLine = lines.FirstOrDefault(l => ContainsPoint(l.Bounds, x, y));
        return new OcrNode(hitLine is null ? new OcrHandle(host, OcrVocabulary.Region, null, null) : new OcrHandle(host, OcrVocabulary.Line, hitLine, null));
    }

    /// <summary>
    /// The element as it is now (SPEC-PHASE5 §4.3): fresh host snapshot, fresh recognition, the same role and text within
    /// ± <see cref="StaleTolerance"/> px relative to the top-level window.
    /// </summary>
    /// <exception cref="ElementStaleException">The host is gone or the text is no longer there.</exception>
    public async Task<OcrHandle> ResolveAsync(OcrHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            return handle;
        }

        var hostNode = await _hosts.RefreshAsync(handle.Host!.Node, cancellationToken).ConfigureAwait(false);
        var host = ResolveHost(hostNode)
            ?? throw new ElementStaleException("The element that hosts this OCR text is no longer visible.");
        if (host.TopLevelWindow != handle.Host.TopLevelWindow)
        {
            throw new ElementStaleException("The element that hosts this OCR text moved to another window.");
        }

        if (handle.Role == OcrVocabulary.Region)
        {
            return handle with { Host = host };
        }

        var expected = handle.RelativeBounds!.Value;
        var lines = await RecognizeAsync(host, hitTest: false, cancellationToken).ConfigureAwait(false);
        foreach (var line in lines)
        {
            if (handle.Role == OcrVocabulary.Line)
            {
                if (line.Text == handle.Text && Near(Relative(line.Bounds, host), expected))
                {
                    return new OcrHandle(host, OcrVocabulary.Line, line, null);
                }

                continue;
            }

            foreach (var word in line.Words)
            {
                if (word.Text == handle.Text && Near(Relative(word.Bounds, host), expected))
                {
                    return new OcrHandle(host, OcrVocabulary.Word, line, word);
                }
            }
        }

        throw new ElementStaleException($"The OCR text \"{handle.Text}\" is no longer recognised at its place.");
    }

    /// <summary>
    /// A host as OCR uses it, <c>null</c> if it cannot carry OCR content: no or empty rectangle, offscreen, no top-level window (or the
    /// desktop), nothing of it on the screen.
    /// </summary>
    public OcrHost? ResolveHost(INode host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var info = _hosts.Describe(host);
        if (info.Bounds is not { IsEmpty: false } bounds || info.IsOffscreen)
        {
            return null;
        }

        var window = info.NativeWindow != 0 ? _screen.TopLevelOf(info.NativeWindow) : _screen.TopLevelWindowOf(info.ProcessId, bounds);
        if (window == 0 || _screen.IsDesktop(window) || _screen.WindowBounds(window) is not { } windowBounds)
        {
            return null;
        }

        var area = Intersect(Intersect(bounds, windowBounds), _screen.VirtualScreen);
        return area.IsEmpty ? null : new OcrHost(host, window, info.ProcessId, info.ProcessName, area, windowBounds);
    }

    /// <summary>The top-level window under a point (occlusion check of actions).</summary>
    public long TopLevelWindowAt(int x, int y) => _screen.TopLevelWindowAt(x, y);

    public void Dispose() => Recognizer.Dispose();

    /// <summary>
    /// The visible lines of a host: recognition of its area (cached), then only words whose centre lies inside the area and on the
    /// host's own top-level window (AK-O5); a line keeps its visible words (text rebuilt if some were dropped).
    /// </summary>
    private async Task<IReadOnlyList<OcrLineBox>> RecognizeAsync(OcrHost host, bool hitTest, CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            throw new OcrUnavailableException("The OCR driver is disabled in the configuration.");
        }

        var scan = await Recognizer.ScanAsync(host.Area, hitTest, cancellationToken).ConfigureAwait(false);
        var visible = new List<OcrLineBox>(scan.Lines.Count);
        foreach (var line in scan.Lines)
        {
            var words = line.Words.Where(w => IsVisible(w.Bounds, host)).ToArray();
            if (words.Length == line.Words.Count)
            {
                visible.Add(line);
            }
            else if (words.Length > 0)
            {
                visible.Add(new OcrLineBox(string.Join(' ', words.Select(w => w.Text)), OcrTiling.Union(words), words));
            }
        }

        return visible;
    }

    private bool IsVisible(NodeBounds word, OcrHost host)
    {
        var cx = word.X + (word.Width / 2);
        var cy = word.Y + (word.Height / 2);
        return ContainsPoint(host.Area, cx, cy) && _screen.TopLevelWindowAt(cx, cy) == host.TopLevelWindow;
    }

    private static bool ContainsPoint(NodeBounds bounds, int x, int y) => x >= bounds.Left && y >= bounds.Top && x < bounds.Right && y < bounds.Bottom;

    private static NodeBounds Relative(NodeBounds bounds, OcrHost host) => new(bounds.X - host.Window.X, bounds.Y - host.Window.Y, bounds.Width, bounds.Height);

    private static bool Near(NodeBounds a, NodeBounds b) =>
        Math.Abs(a.X - b.X) <= StaleTolerance && Math.Abs(a.Y - b.Y) <= StaleTolerance &&
        Math.Abs(a.Right - b.Right) <= StaleTolerance && Math.Abs(a.Bottom - b.Bottom) <= StaleTolerance;

    private static NodeBounds Intersect(NodeBounds a, NodeBounds b)
    {
        var left = Math.Max(a.Left, b.Left);
        var top = Math.Max(a.Top, b.Top);
        var right = Math.Min(a.Right, b.Right);
        var bottom = Math.Min(a.Bottom, b.Bottom);
        return right <= left || bottom <= top ? new NodeBounds((int)left, (int)top, 0, 0) : new NodeBounds((int)left, (int)top, (int)(right - left), (int)(bottom - top));
    }
}
