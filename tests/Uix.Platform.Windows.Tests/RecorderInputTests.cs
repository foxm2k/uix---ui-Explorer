using Uix.Platform.Windows.Input;
using Uix.Platform.Windows.Overlay;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Uix.Platform.Windows.Tests;

/// <summary>Recorder hooks filter, translation and metrics (S27); no hooks are installed here.</summary>
public sealed class RecorderInputTests
{
    [Theory]
    [InlineData(false, 0u, false, true)]          // physical input
    [InlineData(false, 0x55495852u, false, true)] // physical, whatever dwExtraInfo says
    [InlineData(true, 0u, false, false)]          // injected (also Uix's own actions)
    [InlineData(true, 0x55495852u, false, false)] // the test marker without the test mode
    [InlineData(true, 0x55495852u, true, true)]   // only the in-process test daemon accepts it
    [InlineData(true, 0x1234u, true, false)]
    public void Injected_input_is_ignored_unless_it_carries_the_test_marker_in_test_mode(bool injected, uint extraInfo, bool testMode, bool accepted) =>
        Assert.Equal(accepted, RecorderInputHooks.Accept(injected, extraInfo, testMode));

    [Fact]
    public void Letters_translate_without_touching_the_keyboard_state()
    {
        var layout = KeyTranslator.CurrentLayout();
        var lower = KeyTranslator.Translate('A', 0x1E, TranslatorModifiers.None, layout);
        var upper = KeyTranslator.Translate('A', 0x1E, TranslatorModifiers.Shift, layout);
        Assert.Equal("a", lower.Text);
        Assert.Equal("A", upper.Text);
        Assert.False(lower.Dead);
        // Translating twice gives the same result (flag 0x4: the kernel's dead-key state stays untouched).
        Assert.Equal("a", KeyTranslator.Translate('A', 0x1E, TranslatorModifiers.None, layout).Text);
        Assert.Null(KeyTranslator.Translate(0x70, 0x3B, TranslatorModifiers.None, layout).Text); // F1 produces no text
    }

    [Fact]
    public void Metrics_are_positive()
    {
        Assert.True(InputMetrics.DoubleClick.TimeMs > 0);
        Assert.True(InputMetrics.DoubleClick.Width > 0);
        Assert.True(InputMetrics.DragThreshold.Width > 0);
    }

    /// <summary>
    /// S27 review: the focus query runs on the lane of the process owning the focus window (an embedded child, not its host). Here
    /// only the contract: a live process, or 0 exactly when there is no foreground window.
    /// </summary>
    [Fact]
    public void Focus_process_is_a_live_process_or_none()
    {
        var focus = ForegroundControl.FocusProcessId();
        var foreground = ForegroundControl.ForegroundProcessId();
        Assert.True(focus >= 0);
        Assert.Equal(foreground == 0, focus == 0);
        if (focus != 0)
        {
            using var process = System.Diagnostics.Process.GetProcessById(focus);
            Assert.False(process.HasExited);
        }
    }
}

[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class RecorderBadgeDesktopTests
{
    static RecorderBadgeDesktopTests() => DpiAwareness.EnsurePerMonitorV2();

    [Fact]
    public async Task The_REC_badge_is_click_through_excluded_from_capture_and_has_no_frame()
    {
        using var ui = await Win32UiThread.StartAsync();
        await using var overlay = await HighlightOverlay.CreateAsync(ui);
        await overlay.ShowBadgeAsync("● REC", 0xD32F2F);
        var (frame, label) = await overlay.GetStateAsync();
        Assert.False(frame.Visible);
        Assert.True(label.Visible);
        Assert.Equal(0x11u, label.DisplayAffinity); // WDA_EXCLUDEFROMCAPTURE
        Assert.True(label.ExStyle.HasFlag(WINDOW_EX_STYLE.WS_EX_TRANSPARENT));
        Assert.True(label.ExStyle.HasFlag(WINDOW_EX_STYLE.WS_EX_NOACTIVATE));
        Assert.True(label.ExStyle.HasFlag(WINDOW_EX_STYLE.WS_EX_TOPMOST));
        Assert.True(label.Bounds.Width > 0 && label.Bounds.Height > 0);
        await overlay.HideAsync();
        (_, label) = await overlay.GetStateAsync();
        Assert.False(label.Visible);
    }
}
