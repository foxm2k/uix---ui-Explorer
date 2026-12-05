using Windows.Win32;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Uix.Platform.Windows.Input;

/// <summary>The user's double-click and drag settings (recorder, S27), in physical pixels for the PerMonitorV2-aware daemon.</summary>
public static class InputMetrics
{
    public static (int TimeMs, int Width, int Height) DoubleClick =>
        ((int)PInvoke.GetDoubleClickTime(), PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXDOUBLECLK), PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYDOUBLECLK));

    public static (int Width, int Height) DragThreshold =>
        (PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXDRAG), PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYDRAG));
}
