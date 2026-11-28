using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.HiDpi;

namespace Uix.Platform.Windows;

/// <summary>Win32 macro constants that CsWin32 does not project.</summary>
internal static unsafe class NativeConstants
{
    /// <summary>HWND_TOPMOST = (HWND)-1.</summary>
    public static HWND HwndTopmost => new((void*)-1);

    /// <summary>DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = (DPI_AWARENESS_CONTEXT)-4.</summary>
    public static DPI_AWARENESS_CONTEXT DpiAwarenessContextPerMonitorAwareV2 => new((void*)-4);

    /// <summary>Module handle of the process executable, usable as HINSTANCE.</summary>
    public static HINSTANCE CurrentModuleInstance => new(PInvoke.GetModuleHandle(default(PCWSTR)).Value);
}
