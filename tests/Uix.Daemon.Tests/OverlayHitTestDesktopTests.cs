using Uix.Driver.Uia;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Overlay;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary>Risk check: UIA ElementFromPoint must see through the overlay to the real element.</summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class OverlayHitTestDesktopTests : IDisposable
{
    private readonly TestAppSession _app = TestAppSession.Launch();

    [Fact]
    public async Task ElementFromPoint_sees_through_frame_and_label()
    {
        using var ui = await Win32UiThread.StartAsync();
        await using var overlay = await HighlightOverlay.CreateAsync(ui);

        // Do not exclude our own process: if UIA hit the overlay we would get our own pid back.
        using var driver = new UiaDriver(UiaDriverOptions.Default with { ExcludedProcessIds = new HashSet<int>() });
        var button = _app.BoundsOf("ClickTargetButton");
        var ct = TestContext.Current.CancellationToken;

        // 1) Frame around the button: the centre is colour-keyed, the border lies just outside.
        await overlay.ShowAsync(button, "button · Click me");
        var throughFrame = await driver.ElementFromPointAsync(button.Center.X, button.Center.Y, cancellationToken: ct);
        Assert.Equal(_app.ProcessId, throughFrame?.Info.ProcessId);
        Assert.Equal("ClickTargetButton", throughFrame?.Info.AutomationId);

        // 2) Highlight an area below the button so the (opaque) label sits on top of the button.
        var below = new ScreenRect(button.X, button.Y + button.Height + 4, button.Width, 30);
        await overlay.ShowAsync(below, "label over the button");
        var (_, label) = await overlay.GetStateAsync();
        var probe = new ScreenPoint(label.Bounds.X + Math.Min(10, label.Bounds.Width / 2), label.Bounds.Y + (label.Bounds.Height / 2));
        Assert.True(probe.Y >= button.Y && probe.Y < button.Y + button.Height, "test setup: label must overlap the button");

        var throughLabel = await driver.ElementFromPointAsync(probe.X, probe.Y, cancellationToken: ct);
        Assert.Equal(_app.ProcessId, throughLabel?.Info.ProcessId);
        Assert.Equal("ClickTargetButton", throughLabel?.Info.AutomationId);
    }

    public void Dispose() => _app.Dispose();
}
