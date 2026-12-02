using System.Collections.Concurrent;
using Uix.Core.Drivers;
using Uix.Platform.Windows;

namespace Uix.Driver.Java;

/// <summary>Facts of a window (pure Win32, no call into the target).</summary>
/// <param name="IsTopLevel">The window is its own root (<c>GA_ROOT</c>).</param>
/// <param name="Rect"><c>GetWindowRect</c> in physical pixels.</param>
public sealed record JavaWindowFacts(long Handle, int ProcessId, string ClassName, bool IsTopLevel, NodeBounds? Rect)
{
    /// <summary>AWT/Swing windows (<c>SunAwtFrame</c>, <c>SunAwtDialog</c>, <c>SunAwtWindow</c>, …).</summary>
    public bool IsAwt => ClassName.StartsWith("SunAwt", StringComparison.Ordinal);
}

/// <summary>The Win32 side of the Java driver (real: <see cref="WindowsJavaHost"/>; tests: a scripted fake).</summary>
public interface IJavaHost
{
    /// <summary>Facts of a live window, <c>null</c> if it is gone.</summary>
    JavaWindowFacts? Describe(long window);

    /// <summary>Visible, not cloaked top-level windows in z-order.</summary>
    IReadOnlyList<long> TopLevelWindows();

    /// <summary>The deepest window under a physical point, 0 = none.</summary>
    long WindowAt(int x, int y);

    /// <summary>The top-level window of a window, 0 if it is gone.</summary>
    long RootOf(long window);

    /// <summary>Whether a process is 32-bit (WOW64); <c>null</c> = unknown.</summary>
    bool? Is32Bit(int processId);

    string? ProcessName(int processId);
}

/// <summary>Real window facts through <see cref="WindowProbe"/>, <see cref="ProcessArchitecture"/> and <see cref="ProcessImage"/>.</summary>
public sealed class WindowsJavaHost : IJavaHost
{
    private readonly ConcurrentDictionary<int, string?> _names = new();

    public JavaWindowFacts? Describe(long window)
    {
        if (window == 0 || WindowProbe.Describe((nint)window) is not { } facts)
        {
            return null;
        }

        var rect = WindowProbe.WindowRect((nint)window) is { } r ? new NodeBounds(r.X, r.Y, r.Width, r.Height) : (NodeBounds?)null;
        return new JavaWindowFacts(window, facts.ProcessId, facts.ClassName, WindowProbe.RootOf((nint)window) == (nint)window, rect);
    }

    public IReadOnlyList<long> TopLevelWindows() => WindowProbe.TopLevelWindows().Select(w => (long)w.Handle).ToArray();

    public long WindowAt(int x, int y) => WindowProbe.WindowAt(x, y);

    public long RootOf(long window) => WindowProbe.RootOf((nint)window);

    public bool? Is32Bit(int processId) => ProcessArchitecture.IsWow64(processId);

    public string? ProcessName(int processId)
    {
        if (_names.Count > 1024)
        {
            _names.Clear(); // process ids are reused; keep the cache small and fresh
        }

        return _names.GetOrAdd(processId, ProcessImage.TryGetImageName);
    }
}

/// <summary>
/// Maps a JVM's screen coordinates to physical pixels for one window (SPEC-PHASE3 §8): the root context's bounds against
/// <c>GetWindowRect</c> give scale and offset. JDK 23 reports physical pixels (identity, probe §14.3); older or system-aware JVMs report
/// logical pixels, which are scaled around the window. Identity stays valid while the window lives; a scaled calibration is redone
/// when the window rectangle changes.
/// </summary>
public sealed record JavaCalibration(double Scale, double OffsetX, double OffsetY, NodeBounds? WindowRect)
{
    /// <summary>Root bounds within this many pixels of the window rectangle count as physical.</summary>
    public const int Tolerance = 2;

    public static JavaCalibration Identity { get; } = new(1, 0, 0, null);

    public bool IsIdentity => Scale == 1 && OffsetX == 0 && OffsetY == 0;

    /// <summary>Calibration from the root context's reported bounds and the window rectangle.</summary>
    public static JavaCalibration From(NodeBounds root, NodeBounds? window)
    {
        if (window is not { IsEmpty: false } rect || root.IsEmpty ||
            (Math.Abs(root.X - rect.X) <= Tolerance && Math.Abs(root.Y - rect.Y) <= Tolerance &&
             Math.Abs(root.Width - rect.Width) <= Tolerance && Math.Abs(root.Height - rect.Height) <= Tolerance))
        {
            return Identity;
        }

        var scale = (double)rect.Width / root.Width;
        return new JavaCalibration(scale, rect.X - (root.X * scale), rect.Y - (root.Y * scale), rect);
    }

    /// <summary>Reported → physical, rounded outwards.</summary>
    public NodeBounds ToPhysical(int x, int y, int width, int height)
    {
        if (IsIdentity)
        {
            return new NodeBounds(x, y, width, height);
        }

        var left = (int)Math.Floor(OffsetX + (x * Scale));
        var top = (int)Math.Floor(OffsetY + (y * Scale));
        var right = (int)Math.Ceiling(OffsetX + ((x + width) * Scale));
        var bottom = (int)Math.Ceiling(OffsetY + ((y + height) * Scale));
        return new NodeBounds(left, top, right - left, bottom - top);
    }

    /// <summary>Physical → reported (hit tests).</summary>
    public (int X, int Y) FromPhysical(int x, int y) =>
        IsIdentity ? (x, y) : ((int)Math.Floor((x - OffsetX) / Scale), (int)Math.Floor((y - OffsetY) / Scale));
}
