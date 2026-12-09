using Uix.Core.Drivers;
using Uix.Platform.Windows;

namespace Uix.Driver.Sap;

/// <summary>Win32 facts the SAP driver needs besides COM (window list, class, process image, probe, rectangles); tests replace it.</summary>
public interface ISapWindowPlatform
{
    /// <summary>Visible, not cloaked top-level windows in z-order (top first).</summary>
    IReadOnlyList<TopLevelWindow> TopLevelWindows();

    /// <summary>Owning process and class of a live window; <c>null</c> if it is gone.</summary>
    (int ProcessId, string ClassName)? Describe(long window);

    /// <summary><c>WM_NULL</c> probe with a timeout.</summary>
    WindowResponse Ping(long window, TimeSpan timeout);

    /// <summary><c>GetWindowRect</c> in physical pixels; <c>null</c> if the window is gone.</summary>
    NodeBounds? WindowRect(long window);

    /// <summary>The top-level window at a physical point (0 = none).</summary>
    long RootWindowAt(int x, int y);

    /// <summary>Image file name of a process (<c>saplogon.exe</c>), <c>null</c> if unknown.</summary>
    string? ImageName(int processId);
}

/// <summary>The real platform (pure Win32, no COM).</summary>
public sealed class Win32SapWindowPlatform : ISapWindowPlatform
{
    public static Win32SapWindowPlatform Instance { get; } = new();

    public IReadOnlyList<TopLevelWindow> TopLevelWindows() => WindowProbe.TopLevelWindows();

    public (int ProcessId, string ClassName)? Describe(long window) => window == 0 ? null : WindowProbe.Describe((nint)window);

    public WindowResponse Ping(long window, TimeSpan timeout) => WindowProbe.Ping((nint)window, timeout);

    public NodeBounds? WindowRect(long window) =>
        window != 0 && WindowProbe.WindowRect((nint)window) is { } r ? new NodeBounds(r.X, r.Y, r.Width, r.Height) : null;

    public long RootWindowAt(int x, int y) => WindowProbe.RootOf(WindowProbe.WindowAt(x, y));

    public string? ImageName(int processId) => ProcessImage.TryGetImageName(processId);
}
