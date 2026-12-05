using Uix.Core.Drivers;
using Uix.Daemon;
using Uix.Daemon.Elements;
using Uix.Daemon.Routing;
using Uix.Daemon.Tests.Fakes;
using Uix.Daemon.Windows;
using Uix.Protocol.Dtos;

namespace Uix.Driver.Ocr.Tests;

/// <summary>
/// The OCR driver behind the daemon's router (S25): strictly opt-in (AK-O3, invariant 22) – no claim, no stitching, no recognition in
/// tech-less hit tests or tree calls; with <c>tech: "ocr"</c> the element, its path below the host and its properties.
/// </summary>
public sealed class OcrRoutingTests : IDisposable
{
    private readonly OcrHarness _h = new();
    private readonly FakeInspectionDriver _host;
    private readonly FakeWindowProbe _probe = new();
    private readonly RoutedElementService _service;

    public OcrRoutingTests()
    {
        _h.Screen.Line(140, 160, "Rechnung", "Kunde").Line(140, 200, "Summe");
        _host = new FakeInspectionDriver(_h.Host, _h.Desktop);
        _probe.Windows[100] = (0, 4242, "WindowsForms10.Window");
        _probe.Windows[101] = (100, 4242, "WindowsForms10.Window");
        _probe.At = (x, y) => x >= 100 && y >= 100 && x < 900 && y < 700 ? 101 : 0;
        _service = new RoutedElementService(_host, [new OcrInspectionDriver(_h.Driver)], new ElementRegistry(), _probe);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Nothing_is_recognised_without_an_explicit_ocr_request()
    {
        var word = _h.Screen.Word("Kunde").Bounds;
        for (var i = 0; i < 20; i++)
        {
            var hover = await _service.FromPointAsync(word.X + i, word.Y + 2, Ct);
            Assert.Equal("uia", hover!.Node.Tech);
            Assert.DoesNotContain("ocr", hover.Node.AlternateTechs ?? []);
        }

        Assert.NotNull(await _service.FromPointAsync(word.X, word.Y, tech: null, strict: false, Ct));
        var roots = await _service.GetRootsAsync(TreeView.Control, Ct);
        foreach (var root in roots)
        {
            var children = await _service.GetChildrenAsync(root.ElementId, TreeView.Control, 0, 100, Ct);
            Assert.All(children.Nodes, n => Assert.Equal("uia", n.Tech));
            foreach (var child in children.Nodes)
            {
                Assert.All((await _service.GetChildrenAsync(child.ElementId, TreeView.Control, 0, 100, Ct)).Nodes, n => Assert.Equal("uia", n.Tech));
            }
        }

        Assert.Equal((0, 0, 0, 0), (_h.Driver.Diagnostics.Captures, _h.Driver.Diagnostics.Recognitions, _h.Engine.Calls, _h.Screen.Captures));
        Assert.False(_h.Driver.Recognizer.IsLoaded);

        // Explicit: a word, with the host path in front.
        var hit = await _service.FromPointAsync(word.X + 3, word.Y + 3, "ocr", strict: true, Ct);
        Assert.Equal(("ocr", "word", "Kunde"), (hit!.Node.Tech, hit.Node.Role, hit.Node.Name));
        Assert.Equal(4242, hit.Node.Pid);
        Assert.Equal(new Rect(word.X, word.Y, word.Width, word.Height), hit.Node.Rect);
        Assert.True(_h.Engine.Calls > 0);
        var path = await _service.GetPathAsync(hit.Node.ElementId, TreeView.Control, Ct);
        Assert.Equal(["uia:pane", "uia:window", "ocr:region", "ocr:line", "ocr:word"], path.Select(n => $"{n.Tech}:{n.Role}"));
        Assert.Equal(hit.Node.ElementId, path[^1].ElementId);
    }

    [Fact]
    public async Task Ocr_elements_have_properties_children_and_go_stale()
    {
        var word = _h.Screen.Word("Kunde").Bounds;
        var hit = (await _service.FromPointAsync(word.X + 3, word.Y + 3, "ocr", strict: true, Ct))!.Node;
        var properties = (await _service.GetPropertiesAsync(hit.ElementId, Ct)).Properties.ToDictionary(p => p.Name, p => p.Value);
        Assert.Equal("Kunde", properties["Text"]);
        Assert.Equal("Rechnung Kunde", properties["Line"]);
        Assert.Equal($"{word.X},{word.Y},{word.Width},{word.Height}", properties["BoundingRectangle"]);

        var path = await _service.GetPathAsync(hit.ElementId, TreeView.Control, Ct);
        var region = path.Single(n => n.Role == "region");
        Assert.True(region.HasChildren);
        var lines = await _service.GetChildrenAsync(region.ElementId, TreeView.Control, 0, 100, Ct);
        Assert.Equal(["Rechnung Kunde", "Summe"], lines.Nodes.Select(n => n.Name));
        var words = await _service.GetChildrenAsync(lines.Nodes[0].ElementId, TreeView.Control, 0, 100, Ct);
        Assert.Equal(["Rechnung", "Kunde"], words.Nodes.Select(n => n.Name));
        Assert.Equal(hit.ElementId, words.Nodes[1].ElementId); // same identity = same elementId

        _h.Screen.Words.RemoveAt(1);
        _h.Clock.Advance(1000);
        await Assert.ThrowsAsync<ElementStaleException>(() => _service.DescribeAsync(hit.ElementId, Ct));
    }

    [Fact]
    public async Task Status_reports_ready_unavailable_and_disabled()
    {
        Assert.Equal(DriverState.Ready, _service.DriverStatuses.Single(s => s.Tech == "ocr").State);

        _h.Factory.Language = null;
        await _h.Driver.ProbeAsync(Ct);
        var status = _service.DriverStatuses.Single(s => s.Tech == "ocr");
        Assert.Equal(DriverState.Unavailable, status.State);
        Assert.Contains("No OCR language", status.Detail, StringComparison.Ordinal);
        await Assert.ThrowsAsync<UnsupportedTechException>(() => _service.FromPointAsync(150, 165, "ocr", strict: true, Ct));

        using var off = new OcrHarness(new OcrOptions { Enabled = false });
        Assert.Equal(DriverState.Disabled, new OcrInspectionDriver(off.Driver).Status.State);
    }

    public void Dispose() => _h.Dispose();
}
