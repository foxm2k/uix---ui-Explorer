using Uix.Core.Drivers;
using Uix.Daemon.Windows;
using Uix.Driver.Uia;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary>The real element service: UIA driver + registry, as wired in the daemon.</summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class UiaElementServiceDesktopTests : IDisposable
{
    private readonly TestAppSession _app = TestAppSession.Launch();
    private readonly UiaDriver _driver = new();
    private readonly ElementRegistry _registry = new(capacity: 1000);
    private readonly UiaElementService _service;

    public UiaElementServiceDesktopTests() => _service = new UiaElementService(_driver, _registry);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Tree_walk_from_the_root_yields_stable_ids()
    {
        var root = Assert.Single(await _service.GetRootsAsync(TreeView.Control, Ct));
        var windows = await _service.GetChildrenAsync(root.ElementId, TreeView.Control, 0, 5000, Ct);
        var window = windows.Nodes.Single(w => w.Pid == _app.ProcessId);
        Assert.Equal("MainWindow", window.AutomationId);
        Assert.Equal("uia", window.Tech);

        // Same element, same id – whether reached via the tree or via a hit test.
        var bounds = _app.BoundsOf("ClickTargetButton");
        var hit = await _service.FromPointAsync(bounds.Center.X, bounds.Center.Y, Ct);
        var path = await _service.GetPathAsync(hit!.Node.ElementId, TreeView.Control, Ct);
        Assert.Equal(root.ElementId, path[0].ElementId);
        Assert.Equal(window.ElementId, path[1].ElementId);
        Assert.Equal(hit.Node.ElementId, path[^1].ElementId);

        var props = await _service.GetPropertiesAsync(hit.Node.ElementId, Ct);
        Assert.Contains(props.Properties, p => p is { Name: "AutomationId", Value: "ClickTargetButton", ValueType: PropertyValueType.String });
    }

    [Fact]
    public async Task Only_the_requested_page_is_registered()
    {
        var hit = await HitAsync("BigList");
        var list = (await _service.GetPathAsync(hit.ElementId, TreeView.Control, Ct)).Last(n => n.AutomationId == "BigList");
        var before = _registry.Count;

        var page = await _service.GetChildrenAsync(list.ElementId, TreeView.Control, 10, 5, Ct);

        Assert.True(page.Total >= 500);
        Assert.Equal(["Zeile 011", "Zeile 012", "Zeile 013", "Zeile 014", "Zeile 015"], page.Nodes.Select(n => n.Name));
        Assert.Equal(before + 5, _registry.Count);
    }

    [Fact]
    public async Task Stale_ids_are_reported_and_dropped_from_the_registry()
    {
        using var second = TestAppSession.Launch();
        var root = Assert.Single(await _service.GetRootsAsync(TreeView.Control, Ct));
        var window = (await _service.GetChildrenAsync(root.ElementId, TreeView.Control, 0, 5000, Ct)).Nodes.Single(w => w.Pid == second.ProcessId);
        Assert.True(_registry.TryGet(window.ElementId, out _));

        second.Close();

        await Assert.ThrowsAsync<ElementStaleException>(() => _service.GetChildrenAsync(window.ElementId, TreeView.Control, 0, 100, Ct));
        Assert.False(_registry.TryGet(window.ElementId, out _));
        var again = await Assert.ThrowsAsync<ElementStaleException>(() => _service.GetPropertiesAsync(window.ElementId, Ct));
        Assert.Contains("Unknown or expired elementId", again.Message);
    }

    public void Dispose()
    {
        _driver.Dispose();
        _app.Dispose();
    }

    private async Task<NodeSummary> HitAsync(string automationId)
    {
        var bounds = _app.BoundsOf(automationId);
        var hit = await _service.FromPointAsync(bounds.X + 5, bounds.Y + 5, Ct);
        Assert.NotNull(hit);
        return hit.Node;
    }
}
