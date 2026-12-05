using System.Globalization;
using Uix.Core.Snapshots;
using Uix.Daemon.Elements;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Capture;
using Uix.Platform.Windows.Imaging;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Screenshots;

/// <summary>
/// Processes owning the window at a point: the hit (deepest child) window and its top-level window; 0 = none. <paramref name="RootWindow"/>
/// is the handle of that top-level window (0 = unknown).
/// </summary>
public readonly record struct WindowOwners(int Window, int Root, long RootWindow = 0);

/// <summary>A PNG image produced by <see cref="IScreenCapturePlatform.CaptureAsync(ScreenRect, int?, CancellationToken)"/>.</summary>
public sealed record CapturedImage(byte[] Png, int Width, int Height);

/// <summary>Screen side of <c>element.screenshot</c> (real implementation: <see cref="Windows.WindowsScreenCapturePlatform"/>).</summary>
public interface IScreenCapturePlatform
{
    /// <summary>Bounding rectangle of all monitors, physical pixels.</summary>
    ScreenRect VirtualScreen { get; }

    /// <summary>Captures <paramref name="area"/> (inside <see cref="VirtualScreen"/>) as PNG, scaled to <paramref name="maxDimension"/>.</summary>
    /// <exception cref="NotCapturableException">The screen could not be read.</exception>
    Task<CapturedImage> CaptureAsync(ScreenRect area, int? maxDimension, CancellationToken cancellationToken);

    /// <summary>
    /// Like <see cref="CaptureAsync(ScreenRect, int?, CancellationToken)"/>, with Set-of-Mark <paramref name="marks"/> (image pixels of
    /// the scaled image, <see cref="ScreenCapture.ScaledSize"/>) drawn after scaling and before encoding (SPEC-PHASE5 §5.4). Default
    /// (fakes): the plain capture.
    /// </summary>
    Task<CapturedImage> CaptureAsync(ScreenRect area, int? maxDimension, IReadOnlyList<SetOfMark> marks, CancellationToken cancellationToken) =>
        CaptureAsync(area, maxDimension, cancellationToken);

    /// <summary>
    /// Owners of the window at the point (overlays skipped): the hit (deepest) window and its top-level window; 0 = none.
    /// </summary>
    WindowOwners OwnersAt(ScreenPoint point);

    /// <summary>Top-level window of a native window (<c>GA_ROOT</c>); 0 = unknown (fakes: then only process ids are compared).</summary>
    long RootWindowOf(long windowHandle) => 0;
}

/// <summary>Nothing visible to capture → protocol error <c>NotCapturable</c> (SPEC-PHASE2 §3.2).</summary>
public sealed class NotCapturableException(string message) : Exception(message);

/// <summary>Parameters that are well-formed but describe an impossible capture → <c>InvalidParams</c>.</summary>
public sealed class InvalidScreenshotRequestException(string message) : Exception(message);

/// <summary>Daemon without a screen (tests that do not care).</summary>
public sealed class NullScreenCapturePlatform : IScreenCapturePlatform
{
    public static NullScreenCapturePlatform Instance { get; } = new();

    public ScreenRect VirtualScreen => new(-32768, -32768, 65535, 65535);

    public Task<CapturedImage> CaptureAsync(ScreenRect area, int? maxDimension, CancellationToken cancellationToken) =>
        throw new NotCapturableException("Screen capture is not available in this daemon.");

    public WindowOwners OwnersAt(ScreenPoint point) => default;
}

/// <summary>
/// <c>element.screenshot</c> (SPEC-PHASE2 §3): resolves the area (fresh element rectangle via the element service, so the
/// UIA call runs on the element's lane, or the given rectangle), applies padding, clips to the virtual screen, checks the
/// size limit, probes occlusion and lets the platform capture and encode. Platform-neutral, tested with a fake platform.
/// </summary>
public sealed class ScreenshotService(IElementService elements, IScreenCapturePlatform platform)
{
    public const string MimeType = "image/png";

    /// <summary>Parameters must already be range-checked by the RPC layer (exactly one target, padding, maxDimension).</summary>
    public async Task<ElementScreenshotResult> CaptureAsync(ElementScreenshotParams request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (target, area, ownerPid) = request.ElementId is { } elementId
            ? await ElementAreaAsync(elementId, request.Padding ?? 0, cancellationToken).ConfigureAwait(false)
            : RectArea(ToScreenRect(request.Rect ?? throw new ArgumentException("elementId or rect is required.", nameof(request))), request.Padding ?? 0);
        bool? occluded = ownerPid == 0 ? null : IsOccluded(Clip(target, 0, platform.VirtualScreen), ownerPid);
        var image = await platform.CaptureAsync(area, request.MaxDimension, cancellationToken).ConfigureAwait(false);
        return new ElementScreenshotResult
        {
            MimeType = MimeType,
            Data = Convert.ToBase64String(image.Png),
            Width = image.Width,
            Height = image.Height,
            Rect = new Rect(area.X, area.Y, area.Width, area.Height),
            Scale = Math.Round((double)image.Width / area.Width, 4),
            Occluded = occluded,
        };
    }

    /// <summary>
    /// <c>page.annotatedScreenshot</c> (SPEC-PHASE5 §5.4): the area of <c>element.screenshot</c> for the snapshot's root, marks on the
    /// interactive elements of <paramref name="capture"/> that are visible in the area (not offscreen, centre of their visible part owned
    /// by their process per <see cref="IScreenCapturePlatform.OwnersAt"/>), larger and higher ones first, at most
    /// <paramref name="maxMarks"/>. Only marked elements are registered; a mark's label is the number of its <c>e:N</c>.
    /// </summary>
    public async Task<AnnotatedScreenshotResult> CaptureAnnotatedAsync(
        string rootElementId, SnapshotCapture capture, int padding, int? maxDimension, int maxMarks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(capture);
        var (target, area, ownerPid) = await ElementAreaAsync(rootElementId, padding, cancellationToken).ConfigureAwait(false);
        bool? occluded = ownerPid == 0 ? null : IsOccluded(Clip(target, 0, platform.VirtualScreen), ownerPid);
        var (width, height) = ScreenCapture.ScaledSize(area.Width, area.Height, maxDimension);

        var candidates = MarkCandidates(capture.Root, area, ownerPid);
        var chosen = candidates
            .OrderByDescending(c => (long)c.Visible.Width * c.Visible.Height)
            .ThenBy(c => c.Visible.Y)
            .ThenBy(c => c.Visible.X)
            .ToList();
        var marks = new List<(SetOfMark Mark, ScreenshotMark Legend)>(Math.Min(maxMarks, chosen.Count));
        var marked = new HashSet<string>(StringComparer.Ordinal);
        var truncated = false;
        foreach (var (element, visible) in chosen)
        {
            if (marks.Count >= maxMarks)
            {
                truncated = true;
                break;
            }

            // One mark per id: UIA's MSAA proxy gives simple list items the id of their list – a second "5" would name another element.
            if (capture.Register(element) is not { } id || !TryLabel(id, out var label) || !marked.Add(id))
            {
                continue;
            }

            var box = ToImage(visible, area, width, height);
            marks.Add((new SetOfMark(label, box), new ScreenshotMark
            {
                Label = label,
                ElementId = id,
                Tech = SnapshotRenderer.Token(element.Tech),
                Role = SnapshotRenderer.Token(element.Role),
                Name = element.Name is { Length: > 0 } name ? SnapshotRenderer.Shorten(name) : null,
                Rect = new Rect(visible.X, visible.Y, visible.Width, visible.Height),
                ImageRect = new Rect(box.X, box.Y, box.Width, box.Height),
            }));
        }

        var image = await platform.CaptureAsync(area, maxDimension, marks.Select(m => m.Mark).ToArray(), cancellationToken).ConfigureAwait(false);
        return new AnnotatedScreenshotResult
        {
            MimeType = MimeType,
            Data = Convert.ToBase64String(image.Png),
            Width = image.Width,
            Height = image.Height,
            Rect = new Rect(area.X, area.Y, area.Width, area.Height),
            Scale = Math.Round((double)image.Width / area.Width, 4),
            Occluded = occluded,
            Marks = marks.Select(m => m.Legend).ToArray(),
            Truncated = truncated,
        };
    }

    /// <summary>
    /// Interactive elements (not the root) whose rectangle meets <paramref name="area"/>, that are not offscreen and whose visible
    /// centre shows their own top-level window (the nearest native window of the element or an ancestor, <c>GA_ROOT</c>) – so a
    /// dialog of the same app covers them too; without a known window, their own process (or the root's).
    /// </summary>
    private List<(SnapshotElement Element, ScreenRect Visible)> MarkCandidates(SnapshotElement root, ScreenRect area, int rootPid)
    {
        var result = new List<(SnapshotElement, ScreenRect)>();
        var roots = new Dictionary<long, long>();
        var stack = new Stack<(SnapshotElement Element, int Pid, long Window)>();
        stack.Push((root, root.ProcessId != 0 ? root.ProcessId : rootPid, SnapshotTags.NativeWindowOf(root)));
        while (stack.Count > 0)
        {
            var (element, pid, window) = stack.Pop();
            foreach (var child in element.Children)
            {
                var own = SnapshotTags.NativeWindowOf(child);
                stack.Push((child, child.ProcessId != 0 ? child.ProcessId : pid, own != 0 ? own : window));
            }

            if (ReferenceEquals(element, root) || !element.IsInteractive || element.IsOffscreen || element.Bounds is not { } b)
            {
                continue;
            }

            var visible = Intersect(new ScreenRect(b.X, b.Y, b.Width, b.Height), area);
            if (visible.IsEmpty || !IsVisibleAt(new ScreenPoint(visible.X + (visible.Width / 2), visible.Y + (visible.Height / 2)), pid, RootOf(window)))
            {
                continue;
            }

            result.Add((element, visible));
        }

        return result;

        long RootOf(long window)
        {
            if (window == 0)
            {
                return 0;
            }

            if (!roots.TryGetValue(window, out var top))
            {
                roots[window] = top = platform.RootWindowOf(window);
            }

            return top;
        }
    }

    /// <summary>
    /// The window at the point is the element's: the same top-level window if both are known (a dialog or second window of the same
    /// process covers), otherwise the hit window or its top-level window belongs to the element's process. The daemon's own overlays
    /// do not count.
    /// </summary>
    private bool IsVisibleAt(ScreenPoint point, int pid, long rootWindow)
    {
        var owners = platform.OwnersAt(point);
        if (owners.Window == Environment.ProcessId)
        {
            return true;
        }

        if (owners.Window == 0)
        {
            return false;
        }

        if (rootWindow != 0 && owners.RootWindow != 0)
        {
            return owners.RootWindow == rootWindow;
        }

        return pid == 0 || owners.Window == pid || owners.Root == pid;
    }

    /// <summary>Screen rectangle → image box of the scaled capture (outer pixel bounds, at least 1 × 1).</summary>
    internal static ImageBox ToImage(ScreenRect r, ScreenRect area, int width, int height)
    {
        var sx = (double)width / area.Width;
        var sy = (double)height / area.Height;
        var x0 = (int)Math.Floor((r.X - area.X) * sx);
        var y0 = (int)Math.Floor((r.Y - area.Y) * sy);
        var x1 = (int)Math.Ceiling((r.X + r.Width - area.X) * sx);
        var y1 = (int)Math.Ceiling((r.Y + r.Height - area.Y) * sy);
        x0 = Math.Clamp(x0, 0, width - 1);
        y0 = Math.Clamp(y0, 0, height - 1);
        x1 = Math.Clamp(Math.Max(x1, x0 + 1), 1, width);
        y1 = Math.Clamp(Math.Max(y1, y0 + 1), 1, height);
        return new ImageBox(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary><c>e:42</c> → 42.</summary>
    internal static bool TryLabel(string elementId, out int label) =>
        int.TryParse(elementId.AsSpan(elementId.IndexOf(':', StringComparison.Ordinal) + 1), NumberStyles.None, CultureInfo.InvariantCulture, out label);

    private static ScreenRect Intersect(ScreenRect a, ScreenRect b)
    {
        var left = Math.Max(a.X, b.X);
        var top = Math.Max(a.Y, b.Y);
        var right = Math.Min((long)a.X + a.Width, (long)b.X + b.Width);
        var bottom = Math.Min((long)a.Y + a.Height, (long)b.Y + b.Height);
        return right <= left || bottom <= top ? default : new ScreenRect(left, top, (int)(right - left), (int)(bottom - top));
    }

    /// <summary>Fresh rectangle of an element, padded and clipped; <see cref="NotCapturableException"/> if there is nothing to capture.</summary>
    private async Task<(ScreenRect Target, ScreenRect Area, int OwnerPid)> ElementAreaAsync(string elementId, int padding, CancellationToken cancellationToken)
    {
        var node = await elements.DescribeAsync(elementId, cancellationToken).ConfigureAwait(false);
        if (node.Rect is not { Width: > 0, Height: > 0 } bounds)
        {
            throw new NotCapturableException($"Element {elementId} has no screen rectangle (it may be hidden or not rendered).");
        }

        if (node.IsOffscreen)
        {
            throw new NotCapturableException(
                $"Element {elementId} is offscreen (scrolled out of view, minimized or hidden); bring it into view first.");
        }

        var target = ToScreenRect(bounds);
        return (target, CheckedArea(target, padding, element: true), node.Pid);
    }

    private (ScreenRect Target, ScreenRect Area, int OwnerPid) RectArea(ScreenRect target, int padding) =>
        (target, CheckedArea(target, padding, element: false), 0);

    private ScreenRect CheckedArea(ScreenRect target, int padding, bool element)
    {
        var screen = platform.VirtualScreen;
        var area = Clip(target, padding, screen);
        if (area.IsEmpty)
        {
            throw new NotCapturableException(string.Create(CultureInfo.InvariantCulture,
                $"The area {Format(target)} lies outside the screens ({Format(screen)})."));
        }

        if (area.Width > ProtocolLimits.MaxCaptureEdge || area.Height > ProtocolLimits.MaxCaptureEdge)
        {
            var message = string.Create(CultureInfo.InvariantCulture,
                $"The capture area {Format(area)} is larger than {ProtocolLimits.MaxCaptureEdge} x {ProtocolLimits.MaxCaptureEdge} pixels.");
            throw element ? new NotCapturableException(message) : new InvalidScreenshotRequestException(message);
        }

        return area;
    }

    /// <summary>Centre and the four quarter points of the visible element rectangle (SPEC-PHASE2 §3.1).</summary>
    internal static IReadOnlyList<ScreenPoint> SamplePoints(ScreenRect visible) =>
    [
        new(visible.X + (visible.Width / 2), visible.Y + (visible.Height / 2)),
        new(visible.X + (visible.Width / 4), visible.Y + (visible.Height / 4)),
        new(visible.X + (visible.Width * 3 / 4), visible.Y + (visible.Height / 4)),
        new(visible.X + (visible.Width / 4), visible.Y + (visible.Height * 3 / 4)),
        new(visible.X + (visible.Width * 3 / 4), visible.Y + (visible.Height * 3 / 4)),
    ];

    private bool IsOccluded(ScreenRect visible, int ownerPid)
    {
        if (visible.IsEmpty)
        {
            return false;
        }

        // "Own" is the element's process for the hit window or its top-level window: a child window of another process
        // inside the element's window (WebView2, UWP CoreWindow under ApplicationFrameHost) is part of what the element shows.
        foreach (var point in SamplePoints(visible))
        {
            var owners = platform.OwnersAt(point);
            if (owners.Window == 0 || owners.Window == Environment.ProcessId)
            {
                continue;
            }

            if (owners.Window != ownerPid && owners.Root != ownerPid)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary><paramref name="r"/> grown by <paramref name="padding"/> on every side and clipped to <paramref name="screen"/> (no overflow).</summary>
    internal static ScreenRect Clip(ScreenRect r, int padding, ScreenRect screen)
    {
        var left = Math.Max((long)r.X - padding, screen.X);
        var top = Math.Max((long)r.Y - padding, screen.Y);
        var right = Math.Min((long)r.X + r.Width + padding, (long)screen.X + screen.Width);
        var bottom = Math.Min((long)r.Y + r.Height + padding, (long)screen.Y + screen.Height);
        return right <= left || bottom <= top
            ? default
            : new ScreenRect((int)left, (int)top, (int)(right - left), (int)(bottom - top));
    }

    private static ScreenRect ToScreenRect(Rect r) => new(r.X, r.Y, r.Width, r.Height);

    private static string Format(ScreenRect r) => string.Create(CultureInfo.InvariantCulture, $"{r.X},{r.Y},{r.Width},{r.Height}");
}
