using Uix.Daemon.Highlight;
using Uix.Platform.Windows.Overlay;

namespace Uix.Daemon.Windows;

/// <summary>Real highlight platform: the overlay pool on the Win32 UI thread.</summary>
public sealed class WindowsHighlightPlatform(HighlightOverlayPool pool) : IHighlightPlatform
{
    public Task ShowAsync(IReadOnlyList<HighlightBox> boxes, uint colorRgb) => pool.ShowAsync(boxes, colorRgb);

    public Task HideAsync() => pool.HideAsync();
}
