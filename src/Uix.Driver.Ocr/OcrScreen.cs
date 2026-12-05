using Uix.Core.Drivers;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Capture;

namespace Uix.Driver.Ocr;

/// <summary>
/// Screen and window facts for OCR (real: <see cref="WindowsOcrScreen"/>, tests: a fake). Never calls into a target application:
/// pixels come from the screen, windows from <c>WindowFromPoint</c>/<c>GetAncestor</c> (ARCHITECTURE §6.4). Physical pixels.
/// </summary>
public interface IOcrScreen
{
    /// <summary>All monitors.</summary>
    NodeBounds VirtualScreen { get; }

    /// <summary>What the user sees in <paramref name="area"/> (the daemon's overlays excluded).</summary>
    OcrImage Capture(NodeBounds area);

    /// <summary>The top-level window under a point (overlays skipped like the picker's hit test), 0 = none.</summary>
    long TopLevelWindowAt(int x, int y);

    /// <summary>The top-level window of a window (<c>GA_ROOT</c>), 0 if it is gone.</summary>
    long TopLevelOf(long window);

    /// <summary>
    /// The visible top-level window of <paramref name="processId"/> that contains the centre of <paramref name="bounds"/>, topmost
    /// first; 0 = none (e.g. UWP content, whose frame belongs to another process).
    /// </summary>
    long TopLevelWindowOf(int processId, NodeBounds bounds);

    /// <summary>The visible frame of the window (without the invisible resize border), <c>null</c> if it is gone.</summary>
    NodeBounds? WindowBounds(long window);

    /// <summary>The desktop window (never a host: OCR of the whole screen is not offered).</summary>
    bool IsDesktop(long window);
}

/// <summary>The real screen: <see cref="ScreenCapture"/> and <see cref="WindowProbe"/>.</summary>
public sealed class WindowsOcrScreen : IOcrScreen
{
    public static WindowsOcrScreen Instance { get; } = new();

    public NodeBounds VirtualScreen
    {
        get
        {
            var screen = ScreenCapture.VirtualScreen;
            return new NodeBounds(screen.X, screen.Y, screen.Width, screen.Height);
        }
    }

    public OcrImage Capture(NodeBounds area)
    {
        var pixels = ScreenCapture.Capture(new ScreenRect(area.X, area.Y, area.Width, area.Height));
        return new OcrImage(pixels.Width, pixels.Height, pixels.Bgra);
    }

    public long TopLevelWindowAt(int x, int y)
    {
        var hit = WindowProbe.WindowAt(x, y);
        return hit == 0 ? 0 : WindowProbe.RootOf(hit);
    }

    public long TopLevelOf(long window) => WindowProbe.RootOf((nint)window);

    public long TopLevelWindowOf(int processId, NodeBounds bounds)
    {
        if (processId <= 0)
        {
            return 0;
        }

        var cx = bounds.X + (bounds.Width / 2);
        var cy = bounds.Y + (bounds.Height / 2);
        foreach (var window in WindowProbe.TopLevelWindows())
        {
            if (window.ProcessId == processId && WindowProbe.WindowRect(window.Handle) is { } r &&
                cx >= r.X && cy >= r.Y && cx < r.X + r.Width && cy < r.Y + r.Height)
            {
                return window.Handle;
            }
        }

        return 0;
    }

    public NodeBounds? WindowBounds(long window) =>
        WindowProbe.VisibleWindowRect((nint)window) is { } r ? new NodeBounds(r.X, r.Y, r.Width, r.Height) : null;

    public bool IsDesktop(long window) => WindowProbe.Describe((nint)window) is { ClassName: "#32769" };
}
