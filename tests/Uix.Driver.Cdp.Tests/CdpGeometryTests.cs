using System.Text.Json;
using Uix.Core.Drivers;

namespace Uix.Driver.Cdp.Tests;

/// <summary>CSS → physical pixels (SPEC-PHASE3 §6, probe §14.3) and the assignment of pages to windows.</summary>
public sealed class CdpGeometryTests
{
    private static PageMetrics Metrics(double dpr, double ox = 0, double oy = 0, double scale = 1) => new(dpr, ox, oy, scale, true, 800, 600);

    [Fact]
    public void Rectangles_are_rounded_outwards()
    {
        Assert.Equal(new NodeBounds(110, 220, 42, 21), CdpGeometry.ToPhysical(10, 20, 41.921875, 21, Metrics(1), 100, 200));
        Assert.Equal(new NodeBounds(115, 231, 64, 32), CdpGeometry.ToPhysical(10.3, 20.7, 41.921875, 21, Metrics(1.5), 100, 200)); // 115.45→115, 178.33→179, 231.05→231, 262.55→263
        Assert.Equal(new NodeBounds(281, 181, 10, 10), CdpGeometry.ToPhysical(181.0000076, 181.0000076, 9.9999924, 9.9999924, Metrics(1), 100, 0)); // noise is no pixel
    }

    [Fact]
    public void Probe_values_at_150_percent_scale_and_125_percent_zoom_match()
    {
        // Probe §14.3: dpr 1.875, page scrolled by 120 CSS px (225 device px); the same-origin frame's content box at 11.8/55.53 CSS.
        var (x, y, w, h) = CdpGeometry.SnapshotToCss(5.625, 5.625, 145.203125, 38.75, 0, 0, 11.8, 55.5333366394043, 1.875);
        Assert.Equal((14.8, 58.533), (Math.Round(x, 3), Math.Round(y, 3)));
        var (mx, my, _, _) = CdpGeometry.SnapshotToCss(0, 38.75, 1294, 38.75, 0, 225, 0, 0, 1.875);
        Assert.Equal((0, -99.333), (mx, Math.Round(my, 3))); // the quad of "host" in the probe
        Assert.Equal(77.442, w, 3);
        Assert.Equal(20.667, h, 3);
    }

    [Fact]
    public void Visual_viewport_and_hit_test_coordinates_are_inverse()
    {
        var metrics = Metrics(2, 5, 10, 1.5);
        var bounds = CdpGeometry.ToPhysical(50, 40, 10, 10, metrics, 100, 200);
        Assert.Equal(new NodeBounds(235, 290, 30, 30), bounds);
        var (cx, cy) = CdpGeometry.ToCss(bounds.X, bounds.Y, metrics, 100, 200);
        Assert.Equal((50, 40), (cx, cy));
    }

    [Fact]
    public void Intersection_and_quads()
    {
        Assert.Equal(new NodeBounds(5, 5, 5, 5), CdpGeometry.Intersection(new NodeBounds(0, 0, 10, 10), new NodeBounds(5, 5, 10, 10)));
        Assert.True(CdpGeometry.Intersection(new NodeBounds(0, 0, 10, 10), new NodeBounds(20, 0, 10, 10)).IsEmpty);
        Assert.False(CdpGeometry.Intersects(new NodeBounds(0, 0, 10, 10), new NodeBounds(10, 0, 10, 10))); // half-open
        using var quad = JsonDocument.Parse("[331.4,187,631.4,187,631.4,307,331.4,307]");
        Assert.Equal((331.4, 187), CdpGeometry.QuadOrigin(quad.RootElement));
    }

    [Fact]
    public void Metrics_parse_the_fixed_expression_result()
    {
        using var ok = JsonDocument.Parse("""{"result":{"type":"object","value":[1.875,0,0,1,"hidden",702,486]}}""");
        Assert.Equal(new PageMetrics(1.875, 0, 0, 1, false, 702, 486), PageMetrics.FromEvaluateResult(ok.RootElement));
        Assert.Equal((1316, 911), PageMetrics.FromEvaluateResult(ok.RootElement)!.PhysicalViewport);
        using var error = JsonDocument.Parse("""{"result":{"type":"object","subtype":"error"},"exceptionDetails":{}}""");
        Assert.Null(PageMetrics.FromEvaluateResult(error.RootElement));
    }
}

public sealed class PageWindowMapperTests
{
    private static RenderWidgetInfo Widget(long handle, long attach, bool visible, int width = 876, int height = 607) =>
        new(handle, 7, attach, visible, new NodeBounds(112, 181, width, height));

    private static PageFacts Page(string id, bool? visible, int windowId = 1, double width = 876, double height = 607, NodeBounds? bounds = null) =>
        new(id, visible is null ? null : new PageMetrics(1, 0, 0, 1, visible.Value, width, height), windowId, bounds ?? new NodeBounds(100, 100, 900, 700));

    private static NodeBounds? Bounds(long window) => window switch
    {
        0x10 => new NodeBounds(100, 100, 900, 700),
        0x20 => new NodeBounds(1200, 100, 900, 700),
        _ => null,
    };

    [Fact]
    public void Two_tabs_attach_to_the_window_and_only_the_visible_one_gets_the_widget()
    {
        var map = PageWindowMapper.Map([Page("A", false), Page("B", true)], [Widget(0x101, 0x10, false), Widget(0x102, 0x10, true)], Bounds);
        Assert.Equal((0x102L, 0x10L), (map["B"].Widget!.Handle, map["B"].AttachWindow));
        Assert.Equal((null, 0x10L), (map["A"].Widget, map["A"].AttachWindow));
    }

    [Fact]
    public void Windows_of_the_same_size_are_told_apart_by_their_bounds()
    {
        var widgets = new[] { Widget(0x101, 0x10, true), Widget(0x201, 0x20, true) };
        var map = PageWindowMapper.Map(
            [Page("Right", true, 2, bounds: new NodeBounds(1200, 100, 900, 700)), Page("Left", true, 1, bounds: new NodeBounds(100, 100, 900, 700))], widgets, Bounds);
        Assert.Equal(0x20L, map["Right"].AttachWindow);
        Assert.Equal(0x10L, map["Left"].AttachWindow);
    }

    [Fact]
    public void A_hung_page_takes_the_free_visible_widget_of_its_window()
    {
        var map = PageWindowMapper.Map([Page("Ok", true, 1), Page("Hung", null, 2, bounds: new NodeBounds(1200, 100, 900, 700))],
            [Widget(0x101, 0x10, true), Widget(0x201, 0x20, true)], Bounds);
        Assert.Equal((0x201L, 0x20L), (map["Hung"].Widget!.Handle, map["Hung"].AttachWindow));
    }

    [Fact]
    public void Viewport_size_selects_among_widgets_and_mismatches_stay_unplaced()
    {
        var map = PageWindowMapper.Map([Page("Small", true, 1, 300, 200)], [Widget(0x101, 0x10, true), Widget(0x102, 0x10, true, 300, 200)], Bounds);
        Assert.Equal(0x102L, map["Small"].Widget!.Handle);

        var none = PageWindowMapper.Map([Page("Odd", true, 1, 500, 500)], [Widget(0x101, 0x10, true)], Bounds);
        Assert.Null(none["Odd"].Widget);
        Assert.Equal(0x10L, none["Odd"].AttachWindow); // still attached to the browser's only window
    }

    [Fact]
    public void Bounds_score_scales_chromium_dips_to_physical_pixels() =>
        Assert.Equal(0, PageWindowMapper.BoundsScore(new NodeBounds(150, 150, 1350, 1050), new NodeBounds(100, 100, 900, 700)), 3);
}
