using Uix.Platform.Windows.Overlay;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Uix.Platform.Windows.Tests;

[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public class HighlightOverlayDesktopTests
{
    static HighlightOverlayDesktopTests() => DpiAwareness.EnsurePerMonitorV2();

    [Fact]
    public async Task Overlay_is_click_through_never_activates_and_frames_the_target()
    {
        using var ui = await Win32UiThread.StartAsync();
        await using var overlay = await HighlightOverlay.CreateAsync(ui);

        var target = new ScreenRect(300, 300, 200, 80);
        await overlay.ShowAsync(target, "button · Test");
        var (frame, label) = await overlay.GetStateAsync();

        Assert.True(frame.Visible);
        Assert.True(label.Visible);
        foreach (var style in new[] { frame.ExStyle, label.ExStyle })
        {
            Assert.True(style.HasFlag(WINDOW_EX_STYLE.WS_EX_LAYERED));
            Assert.True(style.HasFlag(WINDOW_EX_STYLE.WS_EX_TRANSPARENT));
            Assert.True(style.HasFlag(WINDOW_EX_STYLE.WS_EX_NOACTIVATE));
            Assert.True(style.HasFlag(WINDOW_EX_STYLE.WS_EX_TOPMOST));
            Assert.True(style.HasFlag(WINDOW_EX_STYLE.WS_EX_TOOLWINDOW));
        }

        // Frame surrounds the target (border outside the element); label sits above it.
        var f = frame.Bounds;
        Assert.True(f.X < target.X && f.Y < target.Y);
        Assert.True(f.X + f.Width > target.X + target.Width && f.Y + f.Height > target.Y + target.Height);
        Assert.True(label.Bounds.Y + label.Bounds.Height <= f.Y);
        Assert.True(label.Bounds.Width > 0 && label.Bounds.Height > 0);

        await overlay.HideAsync();
        (frame, label) = await overlay.GetStateAsync();
        Assert.False(frame.Visible);
        Assert.False(label.Visible);
    }

    [Fact]
    public async Task Empty_target_hides_the_overlay()
    {
        using var ui = await Win32UiThread.StartAsync();
        await using var overlay = await HighlightOverlay.CreateAsync(ui);
        await overlay.ShowAsync(new ScreenRect(100, 100, 50, 50), "x");
        await overlay.ShowAsync(new ScreenRect(0, 0, 0, 0), "x");
        var (frame, label) = await overlay.GetStateAsync();
        Assert.False(frame.Visible);
        Assert.False(label.Visible);
    }
}
