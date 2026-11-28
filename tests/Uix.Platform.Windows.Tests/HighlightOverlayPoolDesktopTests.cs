using System.Diagnostics;
using Uix.Platform.Windows.Overlay;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Uix.Platform.Windows.Tests;

[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public class HighlightOverlayPoolDesktopTests
{
    private const uint Green = 0x00C853;
    private const uint Blue = 0x2962FF;

    private static readonly HighlightBox[] ThreeBoxes =
    [
        new(new ScreenRect(300, 300, 200, 80), "button · One"),
        new(new ScreenRect(600, 300, 120, 40), null),
        new(new ScreenRect(300, 500, 150, 60), "edit · Three"),
    ];

    static HighlightOverlayPoolDesktopTests() => DpiAwareness.EnsurePerMonitorV2();

    [Fact]
    public async Task Shows_one_click_through_frame_per_box_and_labels_only_where_given()
    {
        using var ui = await Win32UiThread.StartAsync();
        await using var pool = await HighlightOverlayPool.CreateAsync(ui);

        await pool.ShowAsync(ThreeBoxes, Green);
        var states = await pool.GetStateAsync();

        Assert.Equal(3, states.Count);
        for (var i = 0; i < states.Count; i++)
        {
            var (frame, label) = states[i];
            var target = ThreeBoxes[i].Bounds;
            Assert.True(frame.Visible);
            AssertOverlayStyle(frame.ExStyle);
            AssertOverlayStyle(label.ExStyle);

            var f = frame.Bounds;
            Assert.True(f.X < target.X && f.Y < target.Y);
            Assert.True(f.X + f.Width > target.X + target.Width && f.Y + f.Height > target.Y + target.Height);

            if (ThreeBoxes[i].Label is null)
            {
                Assert.False(label.Visible);
            }
            else
            {
                Assert.True(label.Visible);
                Assert.True(label.Bounds.Y + label.Bounds.Height <= f.Y);
                Assert.True(label.Bounds.Width > 0 && label.Bounds.Height > 0);
            }
        }
    }

    [Fact]
    public async Task Showing_fewer_boxes_hides_the_rest_and_reuses_overlays()
    {
        using var ui = await Win32UiThread.StartAsync();
        await using var pool = await HighlightOverlayPool.CreateAsync(ui);

        await pool.ShowAsync(ThreeBoxes, Green);
        var before = await pool.GetStateAsync();
        await pool.ShowAsync([ThreeBoxes[2]], Green);
        var states = await pool.GetStateAsync();

        Assert.Equal(3, states.Count);
        Assert.True(states[0].Frame.Visible);
        Assert.True(states[0].Label.Visible);
        Assert.True(states[0].Frame.Bounds.X < ThreeBoxes[2].Bounds.X && states[0].Frame.Bounds.Y < ThreeBoxes[2].Bounds.Y);
        Assert.True(states[0].Frame.Bounds.Y > ThreeBoxes[0].Bounds.Y); // moved to the new target
        for (var i = 1; i < 3; i++)
        {
            Assert.False(states[i].Frame.Visible);
            Assert.False(states[i].Label.Visible);
        }

        // Showing three again reuses the same overlays (pool does not grow).
        await pool.ShowAsync(ThreeBoxes, Green);
        states = await pool.GetStateAsync();
        Assert.Equal(3, states.Count);
        Assert.All(states, s => Assert.True(s.Frame.Visible));
        Assert.Equal(before.Select(s => s.Frame.Bounds), states.Select(s => s.Frame.Bounds));
    }

    [Fact]
    public async Task Empty_bounds_are_skipped()
    {
        using var ui = await Win32UiThread.StartAsync();
        await using var pool = await HighlightOverlayPool.CreateAsync(ui);

        await pool.ShowAsync([new(new ScreenRect(0, 0, 0, 0), "x"), ThreeBoxes[0]], Green);
        var states = await pool.GetStateAsync();

        var only = Assert.Single(states);
        Assert.True(only.Frame.Visible);
        Assert.True(only.Frame.Bounds.X < ThreeBoxes[0].Bounds.X);
    }

    [Fact]
    public async Task HideAsync_hides_everything()
    {
        using var ui = await Win32UiThread.StartAsync();
        await using var pool = await HighlightOverlayPool.CreateAsync(ui);

        await pool.ShowAsync(ThreeBoxes, Green);
        await pool.HideAsync();
        var states = await pool.GetStateAsync();

        Assert.Equal(3, states.Count);
        Assert.All(states, s =>
        {
            Assert.False(s.Frame.Visible);
            Assert.False(s.Label.Visible);
        });
    }

    [Fact]
    public async Task More_than_MaxBoxes_throws_and_shows_nothing()
    {
        using var ui = await Win32UiThread.StartAsync();
        await using var pool = await HighlightOverlayPool.CreateAsync(ui);

        var boxes = Grid(HighlightOverlayPool.MaxBoxes + 1);
        await Assert.ThrowsAsync<ArgumentException>(() => pool.ShowAsync(boxes, Green));

        Assert.Empty(await pool.GetStateAsync());
    }

    [Fact]
    public async Task Too_many_boxes_leave_the_previous_highlight_untouched()
    {
        using var ui = await Win32UiThread.StartAsync();
        await using var pool = await HighlightOverlayPool.CreateAsync(ui);

        await pool.ShowAsync(ThreeBoxes, Green);
        await Assert.ThrowsAsync<ArgumentException>(() => pool.ShowAsync(Grid(HighlightOverlayPool.MaxBoxes + 1), Blue));
        var states = await pool.GetStateAsync();

        Assert.Equal(3, states.Count);
        Assert.All(states, s =>
        {
            Assert.True(s.Frame.Visible);
            Assert.Equal(Green, s.Frame.ColorRgb);
        });
    }

    [Fact]
    public async Task Colour_can_change_between_shows()
    {
        using var ui = await Win32UiThread.StartAsync();
        await using var pool = await HighlightOverlayPool.CreateAsync(ui);

        await pool.ShowAsync(ThreeBoxes, Green);
        Assert.All(await pool.GetStateAsync(), s =>
        {
            Assert.Equal(Green, s.Frame.ColorRgb);
            Assert.Equal(Green, s.Label.ColorRgb);
        });

        await pool.ShowAsync(ThreeBoxes, Blue);
        Assert.All(await pool.GetStateAsync(), s =>
        {
            Assert.True(s.Frame.Visible);
            Assert.Equal(Blue, s.Frame.ColorRgb);
            Assert.Equal(Blue, s.Label.ColorRgb);
        });
    }

    [Fact]
    public async Task Shows_MaxBoxes_frames_quickly()
    {
        using var ui = await Win32UiThread.StartAsync();
        await using var pool = await HighlightOverlayPool.CreateAsync(ui);
        var boxes = Grid(HighlightOverlayPool.MaxBoxes);

        var sw = Stopwatch.StartNew();
        await pool.ShowAsync(boxes, Green); // includes creating 100 windows
        var firstShow = sw.Elapsed;
        sw.Restart();
        await pool.ShowAsync(boxes, Blue); // reuse
        var secondShow = sw.Elapsed;

        var states = await pool.GetStateAsync();
        Assert.Equal(HighlightOverlayPool.MaxBoxes, states.Count);
        Assert.All(states, s =>
        {
            Assert.True(s.Frame.Visible);
            Assert.True(s.Label.Visible);
        });
        Assert.True(firstShow < TimeSpan.FromSeconds(2), $"first show took {firstShow.TotalMilliseconds:F0} ms");
        Assert.True(secondShow < TimeSpan.FromSeconds(2), $"second show took {secondShow.TotalMilliseconds:F0} ms");
    }

    [Fact]
    public async Task Show_after_dispose_throws_ObjectDisposedException()
    {
        using var ui = await Win32UiThread.StartAsync();
        var pool = await HighlightOverlayPool.CreateAsync(ui);
        await pool.ShowAsync(ThreeBoxes, Green);

        await pool.DisposeAsync();
        await pool.DisposeAsync(); // idempotent

        Assert.Empty(await pool.GetStateAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => pool.ShowAsync(ThreeBoxes, Green));
        await Assert.ThrowsAsync<ObjectDisposedException>(pool.HideAsync);
    }

    [Fact]
    public async Task Dispose_after_ui_thread_is_gone_does_not_throw()
    {
        var ui = await Win32UiThread.StartAsync();
        var pool = await HighlightOverlayPool.CreateAsync(ui);
        await pool.ShowAsync(ThreeBoxes, Green);

        ui.Dispose();
        await pool.DisposeAsync();
    }

    private static HighlightBox[] Grid(int count) =>
        Enumerable.Range(0, count)
            .Select(i => new HighlightBox(new ScreenRect(100 + (i % 10 * 90), 100 + (i / 10 * 70), 60, 25), $"#{i}"))
            .ToArray();

    private static void AssertOverlayStyle(WINDOW_EX_STYLE style)
    {
        Assert.True(style.HasFlag(WINDOW_EX_STYLE.WS_EX_LAYERED));
        Assert.True(style.HasFlag(WINDOW_EX_STYLE.WS_EX_TRANSPARENT));
        Assert.True(style.HasFlag(WINDOW_EX_STYLE.WS_EX_NOACTIVATE));
        Assert.True(style.HasFlag(WINDOW_EX_STYLE.WS_EX_TOPMOST));
        Assert.True(style.HasFlag(WINDOW_EX_STYLE.WS_EX_TOOLWINDOW));
    }
}
