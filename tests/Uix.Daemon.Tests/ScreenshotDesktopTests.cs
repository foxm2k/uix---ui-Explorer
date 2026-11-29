using Uix.Daemon.Screenshots;
using Uix.Daemon.Tests.Fakes;
using Uix.Daemon.Windows;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Overlay;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary>
/// Real screen capture (S10, AK-S1) against the WPF TestApp's colour swatch: colours and orientation, scaling, overlays
/// excluded from the image (with a counter-check that they would otherwise be in it) and occlusion by another window.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class ScreenshotDesktopTests : IDisposable
{
    /// <summary>Software rendering: pixel checks must not depend on the GPU/session (see the TestApp's arguments).</summary>
    private readonly TestAppSession _app = TestAppSession.Launch(TestAppKind.Wpf, "--software-rendering");
    private readonly WindowsScreenCapturePlatform _screen = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Swatch_quadrants_have_their_colours_in_the_right_orientation()
    {
        var swatch = await RenderedSwatchAsync();
        var image = await CaptureAsync(swatch);

        Assert.Equal((swatch.Width, swatch.Height), (image.Width, image.Height));
        Swatch.AssertQuadrants(image);
    }

    [Fact]
    public async Task Scaled_capture_keeps_size_limit_aspect_ratio_and_colours()
    {
        var swatch = await RenderedSwatchAsync();
        var image = await CaptureAsync(swatch, maxDimension: 16);

        Assert.Equal(16, image.Width);
        Assert.Equal(8, image.Height); // the swatch is 2:1 at every DPI
        Swatch.AssertQuadrants(image);
    }

    [Fact]
    public async Task Highlight_and_picker_overlays_are_not_in_the_image()
    {
        var swatch = await RenderedSwatchAsync();
        using var ui = await Win32UiThread.StartAsync();
        await using var pool = await HighlightOverlayPool.CreateAsync(ui);
        await using var picker = await HighlightOverlay.CreateAsync(ui);
        const uint cyan = 0x00FFFF;

        await pool.ShowAsync([new HighlightBox(swatch, "text · ColorSwatch")], cyan);
        var (frame, label) = Assert.Single(await pool.GetStateAsync());
        Assert.True(frame.Visible && label.Visible, "test setup: frame and label must be on screen");
        Assert.All(new[] { frame, label }, w => Assert.Equal(0x11u, w.DisplayAffinity)); // WDA_EXCLUDEFROMCAPTURE

        // Frame and label (incl. its text) cover part of this area; the image must show only what lies beneath.
        var area = Union(Union(frame.Bounds, label.Bounds), swatch);
        await Task.Delay(100, Ct); // let DWM present the overlay
        var withOverlay = await CaptureAsync(area);
        Assert.Equal(0, Count(withOverlay, cyan));
        Swatch.AssertQuadrants(Crop(withOverlay, area, swatch));

        // Counter-check: without the exclusion the same capture does contain the frame.
        await pool.SetCaptureExclusionAsync(false);
        var visible = 0;
        await Wait.UntilAsync(() => (visible = Count(CaptureAsync(area).GetAwaiter().GetResult(), cyan)) > 0, TimeSpan.FromSeconds(3),
            "the frame should be in a capture once the exclusion is off");
        Assert.True(visible > swatch.Width, $"expected the frame's pixels in the image, found {visible}");
        await pool.SetCaptureExclusionAsync(true);
        await pool.HideAsync();

        // The picker overlay (own instance, own style) is excluded as well.
        await picker.ShowAsync(swatch, "text · ColorSwatch");
        var (pickerFrame, pickerLabel) = await picker.GetStateAsync();
        Assert.All(new[] { pickerFrame, pickerLabel }, w => Assert.Equal(0x11u, w.DisplayAffinity));
        await Task.Delay(100, Ct);
        var pickerArea = Union(Union(pickerFrame.Bounds, pickerLabel.Bounds), swatch);
        Assert.Equal(0, Count(await CaptureAsync(pickerArea), pickerFrame.ColorRgb));
        Assert.False(HighlightOverlay.CaptureExclusionFailed);
    }

    [Fact]
    public async Task Another_window_over_the_element_is_reported_as_occluded()
    {
        var swatch = await RenderedSwatchAsync();
        var elements = new FakeElementService
        {
            DescribeOverride = id => FakeElementService.NodeFor(0) with
            {
                ElementId = id,
                Pid = _app.ProcessId,
                Rect = new Rect(swatch.X, swatch.Y, swatch.Width, swatch.Height),
            },
        };
        var service = new ScreenshotService(elements, _screen);

        var free = await service.CaptureAsync(new ElementScreenshotParams { ElementId = "e:100" }, Ct);
        Assert.False(free.Occluded);

        // A second topmost window (started later, so above the WPF app) over the swatch.
        using var cover = TestAppSession.Launch(TestAppKind.WinForms, $"--position {swatch.X - 20},{swatch.Y - 20}");
        await Wait.UntilAsync(() => WindowProbe.ProcessIdAt(swatch.Center.X, swatch.Center.Y) == cover.ProcessId, TimeSpan.FromSeconds(5),
            "test setup: the WinForms TestApp must cover the swatch");
        var covered = await service.CaptureAsync(new ElementScreenshotParams { ElementId = "e:100" }, Ct);
        Assert.True(covered.Occluded);
    }

    public void Dispose() => _app.Dispose();

    private async Task<ScreenRect> RenderedSwatchAsync()
    {
        var swatch = _app.BoundsOf("ColorSwatch");
        await Swatch.WaitUntilPaintedAsync(swatch);
        return swatch;
    }

    private async Task<DecodedPng> CaptureAsync(ScreenRect area, int? maxDimension = null)
    {
        var image = await _screen.CaptureAsync(area, maxDimension, Ct);
        var decoded = PngTestDecoder.Decode(image.Png);
        Assert.Equal((image.Width, image.Height), (decoded.Width, decoded.Height));
        return decoded;
    }

    private static int Count(DecodedPng image, uint rgb) => image.Pixels().Count(p => Swatch.Near(p, rgb));

    private static ScreenRect Union(ScreenRect a, ScreenRect b)
    {
        if (a.IsEmpty)
        {
            return b;
        }

        var left = Math.Min(a.X, b.X);
        var top = Math.Min(a.Y, b.Y);
        return new ScreenRect(left, top, Math.Max(a.X + a.Width, b.X + b.Width) - left, Math.Max(a.Y + a.Height, b.Y + b.Height) - top);
    }

    private static DecodedPng Crop(DecodedPng image, ScreenRect imageArea, ScreenRect part)
    {
        var rgb = new byte[part.Width * part.Height * 3];
        for (var y = 0; y < part.Height; y++)
        {
            Array.Copy(image.Rgb, (((part.Y - imageArea.Y + y) * image.Width) + (part.X - imageArea.X)) * 3, rgb, y * part.Width * 3, part.Width * 3);
        }

        return new DecodedPng(part.Width, part.Height, rgb);
    }
}
