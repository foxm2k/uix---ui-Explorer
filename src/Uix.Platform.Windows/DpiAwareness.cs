using Windows.Win32;
using Windows.Win32.UI.HiDpi;

namespace Uix.Platform.Windows;

public static class DpiAwareness
{
    /// <summary>
    /// Makes the process Per-Monitor-V2 DPI aware so all coordinates are physical pixels.
    /// Must run before the first window is created; a manifest setting is honoured as well.
    /// </summary>
    /// <returns><c>true</c> if the calling thread is per-monitor aware afterwards.</returns>
    public static bool EnsurePerMonitorV2()
    {
        // Fails harmlessly when the awareness was already set (manifest or earlier call).
        _ = PInvoke.SetProcessDpiAwarenessContext(NativeConstants.DpiAwarenessContextPerMonitorAwareV2);
        return IsPerMonitorAware;
    }

    public static bool IsPerMonitorAware =>
        PInvoke.GetAwarenessFromDpiAwarenessContext(PInvoke.GetThreadDpiAwarenessContext()) == DPI_AWARENESS.DPI_AWARENESS_PER_MONITOR_AWARE;
}
