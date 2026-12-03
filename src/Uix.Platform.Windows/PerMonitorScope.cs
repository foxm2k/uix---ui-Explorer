using Windows.Win32;
using Windows.Win32.UI.HiDpi;

namespace Uix.Platform.Windows;

/// <summary>Switches the calling thread to the per-monitor-v2 DPI context and back (physical pixels in every API call).</summary>
internal readonly struct PerMonitorScope : IDisposable
{
    private readonly DPI_AWARENESS_CONTEXT _previous;

    private PerMonitorScope(DPI_AWARENESS_CONTEXT previous) => _previous = previous;

    public static PerMonitorScope Enter() =>
        new(PInvoke.SetThreadDpiAwarenessContext(NativeConstants.DpiAwarenessContextPerMonitorAwareV2));

    public void Dispose()
    {
        if (_previous != default)
        {
            PInvoke.SetThreadDpiAwarenessContext(_previous);
        }
    }
}
