using Uix.Daemon.Elements;
using Uix.Platform.Windows;

namespace Uix.Daemon.Windows;

/// <summary>Window facts for the router from Win32 (never UI Automation, safe on any thread).</summary>
public sealed class WindowsWindowProbe : IWindowProbe
{
    public static WindowsWindowProbe Instance { get; } = new();

    public long WindowAt(int x, int y) => WindowProbe.WindowAt(x, y);

    public IReadOnlyList<long> WindowAndAncestors(long handle) => WindowProbe.WindowAndAncestors((nint)handle).Select(h => (long)h).ToArray();

    public WindowInfo? Describe(long handle) =>
        WindowProbe.Describe((nint)handle) is { } facts ? new WindowInfo(handle, facts.ProcessId, facts.ClassName) : null;
}
