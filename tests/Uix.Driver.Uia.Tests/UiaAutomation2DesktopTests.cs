using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Core.Selectors.Generation;
using Uix.Tests.Shared;

namespace Uix.Driver.Uia.Tests;

/// <summary>
/// S8 (SPEC §3 Should): the same driver over UIA2 (managed System.Windows.Automation via FlaUI.UIA2), selected with
/// <c>uix daemon --automation uia2</c>. Hit test, tree, properties, selector search and generator against the WPF TestApp.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class UiaAutomation2DesktopTests : IDisposable
{
    private readonly TestAppSession _app = TestAppSession.Launch();
    private readonly UiaDriver _driver = new(UiaDriverOptions.Default with { Automation = UiaAutomationKind.Uia2 });

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Hit_test_path_children_and_properties_work_over_uia2()
    {
        Assert.Equal(UiaAutomationKind.Uia2, _driver.Automation);
        var bounds = _app.BoundsOf("ClickTargetButton");
        var button = await _driver.ElementFromPointAsync(bounds.Center.X, bounds.Center.Y, cancellationToken: Ct);
        Assert.NotNull(button);
        Assert.Equal(("button", "ClickTargetButton", "Click me", "Uix.TestApp.Wpf.exe"),
            (button.Info.Role, button.Info.AutomationId, button.Info.Name, button.Info.ProcessName));
        Assert.Equal(bounds, button.Info.Bounds);

        var path = await _driver.GetPathAsync(button.NativeElement, UiaTreeView.Control, cancellationToken: Ct);
        Assert.Equal(["pane", "window", "button"], path.Select(p => p.Info.Role));
        Assert.Equal("MainWindow", path[1].Info.AutomationId);

        var children = await _driver.GetChildrenAsync(path[1].NativeElement, UiaTreeView.Control, cancellationToken: Ct);
        Assert.Contains(children, c => c.IdentityKey == button.IdentityKey);

        var props = await _driver.GetPropertiesAsync(button.NativeElement, cancellationToken: Ct);
        Assert.Contains(props.Properties, p => p is { Name: "AutomationId", Value: "ClickTargetButton" });
        Assert.Contains("Invoke", props.Patterns);
    }

    [Fact]
    public async Task Selector_search_and_generator_work_over_uia2()
    {
        var drivers = new DriverRegistry([new UiaSelectorDriver(_driver)], UiaDriver.TechName);
        var invoices = await MatchAsync(drivers, "window[process=\"Uix.TestApp.Wpf.exe\"] >> listitem[name=~\"^Rechnung \\d+$\"]");
        Assert.Equal(["Rechnung 1001", "Rechnung 1002", "Rechnung 1003"], invoices.Select(n => n.GetAttribute("name")));
        var desktopWide = await MatchAsync(drivers, ">> button[aid=\"ClickTargetButton\"]");
        Assert.Single(desktopWide);

        var result = await SelectorGenerator.GenerateAsync(desktopWide[0], drivers, Ct);
        Assert.True(result.Unique, result.Text);
        Assert.Equal("window[aid=\"MainWindow\", process=\"Uix.TestApp.Wpf.exe\"] > button[aid=\"ClickTargetButton\"]", result.Text);
    }

    [Fact]
    public async Task A_closed_window_is_reported_as_stale_over_uia2()
    {
        var bounds = _app.BoundsOf("ClickTargetButton");
        var button = await _driver.ElementFromPointAsync(bounds.Center.X, bounds.Center.Y, cancellationToken: Ct);
        _app.Close();
        await Assert.ThrowsAsync<ElementStaleException>(() => _driver.DescribeAsync(button!.NativeElement, cancellationToken: Ct));
    }

    public void Dispose()
    {
        _driver.Dispose();
        _app.Dispose();
    }

    private static async Task<IReadOnlyList<INode>> MatchAsync(DriverRegistry drivers, string text)
    {
        var analysis = SelectorEngine.Analyze(text, drivers);
        Assert.True(analysis.Ok);
        var result = await SelectorMatcher.MatchAsync(analysis.Ast!, drivers, cancellationToken: Ct);
        Assert.DoesNotContain(result.Diagnostics, d => d.IsError);
        return result.Matches;
    }
}
