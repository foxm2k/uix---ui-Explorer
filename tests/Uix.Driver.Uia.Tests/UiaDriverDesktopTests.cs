using Uix.Tests.Shared;

namespace Uix.Driver.Uia.Tests;

[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class UiaDriverDesktopTests : IDisposable
{
    private readonly TestAppSession _app = TestAppSession.Launch();

    [Fact]
    public async Task ElementFromPoint_describes_the_button_under_the_point()
    {
        using var driver = new UiaDriver();
        var bounds = _app.BoundsOf("ClickTargetButton");

        var located = await driver.ElementFromPointAsync(bounds.Center.X, bounds.Center.Y, cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(located);
        var info = located.Info;
        Assert.Equal("button", info.Role);
        Assert.Equal("ClickTargetButton", info.AutomationId);
        Assert.Equal("Click me", info.Name);
        Assert.Equal("WPF", info.FrameworkId);
        Assert.Equal(_app.ProcessId, info.ProcessId);
        Assert.Equal("Uix.TestApp.Wpf.exe", info.ProcessName);
        Assert.Equal(bounds, info.Bounds);
        Assert.StartsWith("uia:", located.IdentityKey);
    }

    [Fact]
    public async Task Same_element_has_a_stable_identity()
    {
        using var driver = new UiaDriver();
        var bounds = _app.BoundsOf("ClickTargetButton");
        var ct = TestContext.Current.CancellationToken;

        var a = await driver.ElementFromPointAsync(bounds.Center.X, bounds.Center.Y, cancellationToken: ct);
        var b = await driver.ElementFromPointAsync(bounds.X + 3, bounds.Y + 3, cancellationToken: ct);
        var other = _app.BoundsOf("NameTextBox");
        var c = await driver.ElementFromPointAsync(other.Center.X, other.Center.Y, cancellationToken: ct);

        Assert.Equal(a!.IdentityKey, b!.IdentityKey);
        Assert.NotEqual(a.IdentityKey, c!.IdentityKey);
        Assert.Equal("edit", c.Info.Role);
    }

    [Fact]
    public async Task Text_content_of_a_list_item_is_promoted_to_the_list_item()
    {
        using var driver = new UiaDriver();
        var item = _app.BoundsOfName("Rechnung 1002");
        var located = await driver.ElementFromPointAsync(item.X + 10, item.Center.Y, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("listitem", located?.Info.Role);
        Assert.Equal("Rechnung 1002", located?.Info.Name);
    }

    [Fact]
    public async Task Text_with_its_own_AutomationId_is_not_promoted()
    {
        using var driver = new UiaDriver();
        var text = _app.BoundsOf("ClickCounterText");
        var located = await driver.ElementFromPointAsync(text.Center.X, text.Center.Y, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("text", located?.Info.Role);
        Assert.Equal("ClickCounterText", located?.Info.AutomationId);
    }

    [Fact]
    public async Task Excluded_processes_are_never_returned()
    {
        using var driver = new UiaDriver(UiaDriverOptions.Default with { ExcludedProcessIds = new HashSet<int> { _app.ProcessId } });
        var bounds = _app.BoundsOf("ClickTargetButton");
        Assert.Null(await driver.ElementFromPointAsync(bounds.Center.X, bounds.Center.Y, cancellationToken: TestContext.Current.CancellationToken));
    }

    public void Dispose() => _app.Dispose();
}
