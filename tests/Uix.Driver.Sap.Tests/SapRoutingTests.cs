using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Core.Snapshots;
using Uix.Daemon;
using Uix.Daemon.Elements;
using Uix.Daemon.Routing;
using Uix.Daemon.Tests.Fakes;
using Uix.Daemon.Windows;
using Uix.Driver.Sap.Tests.Fakes;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared.Sap;

namespace Uix.Driver.Sap.Tests;

/// <summary>
/// The SAP driver behind the daemon's router (S30, SPEC-PHASE6 §11.2, AK-S3): claims by class and image only (<c>supplement</c> without
/// stitching, <c>sap</c> in <c>alternateTechs</c>), no COM for tech-less hit tests, trees or UIA selectors; with <c>tech: "sap"</c> the
/// element below its host window, its properties and a snapshot without the password.
/// </summary>
public sealed class SapRoutingTests : IDisposable
{
    private readonly SapHarness _h = new();
    private readonly FakeInspectionDriver _host;
    private readonly FakeWindowProbe _probe = new();
    private readonly RoutedElementService _service;

    public SapRoutingTests()
    {
        _host = new FakeInspectionDriver(_h.Host, _h.Desktop);
        _probe.Windows[SapHarness.MainHwnd] = (0, SapHarness.Pid, "SAP_FRONTEND_SESSION");
        _probe.At = (x, y) => x >= 100 && y >= 100 && x < 900 && y < 700 ? SapHarness.MainHwnd : 0;
        _service = new RoutedElementService(_host, [new SapInspectionDriver(_h.Driver)], new ElementRegistry(), _probe);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Nothing_touches_com_without_an_explicit_sap_request()
    {
        for (var i = 0; i < 20; i++)
        {
            var hover = await _service.FromPointAsync(225 + i, 205, Ct);
            Assert.Equal("uia", hover!.Node.Tech);
            Assert.Contains("sap", hover.Node.AlternateTechs ?? []);
        }

        foreach (var root in await _service.GetRootsAsync(TreeView.Control, Ct))
        {
            var children = await _service.GetChildrenAsync(root.ElementId, TreeView.Control, 0, 100, Ct);
            Assert.All(children.Nodes, n => Assert.Equal("uia", n.Tech));
            foreach (var child in children.Nodes)
            {
                Assert.All((await _service.GetChildrenAsync(child.ElementId, TreeView.Control, 0, 100, Ct)).Nodes, n => Assert.Equal("uia", n.Tech));
            }
        }

        var uiaOnly = SelectorEngine.Analyze("window[class=\"SAP_FRONTEND_SESSION\"]", _service.Drivers);
        Assert.Single((await SelectorMatcher.MatchAsync(uiaOnly.Ast!, _service.Drivers, MatchOptions.Default, Ct)).Matches);
        var window = (await _service.GetRootsAsync(TreeView.Control, Ct))[0];
        var uiaSnapshot = await _service.CaptureSnapshotAsync(window.ElementId, new SnapshotOptions(), Ct);
        Assert.DoesNotContain(uiaSnapshot.Root.SelfAndDescendants(), e => e.Tech == "sap");
        Assert.Equal(DriverState.Ready, _service.DriverStatuses.Single(s => s.Tech == "sap").State);

        Assert.Equal(0, _h.Factory.TotalCalls);
        Assert.False(_h.Driver.PoolCreated);

        // Explicit: the element with its host path in front.
        var hit = await _service.FromPointAsync(225, 205, "sap", strict: true, Ct);
        Assert.Equal(("sap", "text-field", "UIX-USER"), (hit!.Node.Tech, hit.Node.Role, hit.Node.AutomationId));
        Assert.Equal("GuiTextField", hit.Node.ClassName);
        Assert.Equal(SapInspectionDriver.FrameworkId, hit.Node.FrameworkId);
        Assert.Equal(SapHarness.Pid, hit.Node.Pid);
        var path = await _service.GetPathAsync(hit.Node.ElementId, TreeView.Control, Ct);
        Assert.Equal(["uia:pane", "uia:window", "sap:main-window", "sap:user-area", "sap:text-field"], path.Select(n => $"{n.Tech}:{n.Role}"));
        Assert.True(_h.Factory.TotalCalls > 0);
    }

    [Fact]
    public async Task Sap_elements_have_properties_snapshots_and_go_stale()
    {
        var hit = (await _service.FromPointAsync(225, 230, "sap", strict: true, Ct))!.Node;
        Assert.Equal("password-field", hit.Role);
        var properties = (await _service.GetPropertiesAsync(hit.ElementId, Ct)).Properties.ToDictionary(p => p.Name, p => p.Value);
        Assert.Equal("(hidden: password field)", properties["Text"]);
        Assert.Equal("true", properties["IsPassword"]);

        var path = await _service.GetPathAsync(hit.ElementId, TreeView.Control, Ct);
        var main = path.Single(n => n.Role == "main-window");
        var capture = await _service.CaptureSnapshotAsync(main.ElementId, new SnapshotOptions(), Ct);
        var elements = capture.Root.SelfAndDescendants().ToArray();
        Assert.All(elements, e => Assert.Equal("sap", e.Tech));
        var password = elements.Single(e => e.Role == "password-field");
        Assert.True(password.States.HasFlag(SnapshotStates.Password));
        Assert.Null(password.Value);
        Assert.Equal("alice", elements.Single(e => e.Role == "text-field" && e.Name == "UIX-USER").Value);
        Assert.Equal("Save", elements.Single(e => e.Role == "button" && e.Name == "Save").Name);
        Assert.True(elements.Single(e => e.Role == "check-box").States.HasFlag(SnapshotStates.Selected));
        Assert.True(elements.Single(e => e.Name == "UIX-DESC").States.HasFlag(SnapshotStates.ReadOnly));
        Assert.Equal(10, elements.Count(e => e.Role == "row" && ((SapNode)e.Tag!).Handle.Id.EndsWith("shell", StringComparison.Ordinal)));
        Assert.DoesNotContain(elements, e => (e.Value ?? e.Name ?? "").Contains(SapFakeWorld.Secret, StringComparison.Ordinal));
        Assert.NotNull(capture.Register(password));
        Assert.Empty(_h.World.Violations);

        _h.World.SwitchScreen(200);
        await Assert.ThrowsAsync<ElementStaleException>(() => _service.DescribeAsync(hit.ElementId, Ct));
    }

    [Fact]
    public async Task Status_follows_the_driver_without_com()
    {
        _h.Environment.Processes.Clear();
        var status = _service.DriverStatuses.Single(s => s.Tech == "sap");
        Assert.Equal(DriverState.Unavailable, status.State);
        Assert.Equal("SAP Logon is not running", status.Detail);
        await Assert.ThrowsAsync<UnsupportedTechException>(() => _service.FromPointAsync(225, 205, "sap", strict: true, Ct));

        using var off = new SapDriver(new SapOptions { Enabled = false }, _h.Factory, _h.Environment, _h.Platform);
        Assert.Equal(DriverState.Disabled, new SapInspectionDriver(off).Status.State);
        Assert.Equal(0, _h.Factory.TotalCalls);
    }

    public void Dispose() => _h.Dispose();
}
