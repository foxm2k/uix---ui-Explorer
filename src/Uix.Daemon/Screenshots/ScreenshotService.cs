using System.Globalization;
using Uix.Daemon.Elements;
using Uix.Platform.Windows;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Screenshots;

/// <summary>Processes owning the window at a point: the hit (deepest child) window and its top-level window; 0 = none.</summary>
public readonly record struct WindowOwners(int Window, int Root);

/// <summary>A PNG image produced by <see cref="IScreenCapturePlatform.CaptureAsync"/>.</summary>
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
    /// Owners of the window at the point (overlays skipped): the hit (deepest) window and its top-level window; 0 = none.
    /// </summary>
    WindowOwners OwnersAt(ScreenPoint point);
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
        ScreenRect target;
        var ownerPid = 0;
        if (request.ElementId is { } elementId)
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

            target = ToScreenRect(bounds);
            ownerPid = node.Pid;
        }
        else
        {
            target = ToScreenRect(request.Rect ?? throw new ArgumentException("elementId or rect is required.", nameof(request)));
        }

        var padding = request.Padding ?? 0;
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
            throw request.ElementId is null ? new InvalidScreenshotRequestException(message) : new NotCapturableException(message);
        }

        bool? occluded = ownerPid == 0 ? null : IsOccluded(Clip(target, 0, screen), ownerPid);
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
