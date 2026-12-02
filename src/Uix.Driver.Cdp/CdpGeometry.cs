using System.Globalization;
using System.Text.Json;
using Uix.Core.Drivers;

namespace Uix.Driver.Cdp;

/// <summary>
/// Viewport metrics of a page, read fresh per evaluation (<see cref="CdpExpressions.ViewportMetrics"/>).
/// </summary>
/// <param name="DevicePixelRatio">DPI scale × browser zoom (e.g. 1.875 at 150 % and 125 %).</param>
/// <param name="OffsetX">Visual viewport offset within the layout viewport (CSS pixels, pinch zoom).</param>
/// <param name="Scale">Pinch-zoom scale of the visual viewport.</param>
/// <param name="Visible"><c>document.visibilityState == "visible"</c> (background tabs are hidden).</param>
/// <param name="InnerWidth">Layout viewport in CSS pixels (<c>innerWidth</c>).</param>
public sealed record PageMetrics(double DevicePixelRatio, double OffsetX, double OffsetY, double Scale, bool Visible, double InnerWidth, double InnerHeight)
{
    /// <summary>Viewport size in physical pixels.</summary>
    public (int Width, int Height) PhysicalViewport => ((int)Math.Round(InnerWidth * DevicePixelRatio), (int)Math.Round(InnerHeight * DevicePixelRatio));

    /// <summary>Parses the <c>Runtime.evaluate</c> result of <see cref="CdpExpressions.ViewportMetrics"/>; <c>null</c> if malformed.</summary>
    public static PageMetrics? FromEvaluateResult(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("result", out var remote) ||
            !remote.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() < 7)
        {
            return null;
        }

        double D(int i) => value[i].ValueKind == JsonValueKind.Number ? value[i].GetDouble() : double.NaN;
        var metrics = new PageMetrics(D(0), D(1), D(2), D(3), value[4].ValueKind == JsonValueKind.String && value[4].GetString() == "visible", D(5), D(6));
        return metrics.DevicePixelRatio > 0 && metrics.Scale > 0 && !double.IsNaN(metrics.OffsetX) && !double.IsNaN(metrics.OffsetY) ? metrics : null;
    }

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"dpr {DevicePixelRatio}, offset {OffsetX},{OffsetY}, scale {Scale}, {(Visible ? "visible" : "hidden")}");
}

/// <summary>
/// CSS pixels → physical screen pixels (SPEC-PHASE3 §6, confirmed by probe §14.3):
/// <c>physical = viewport origin + (css − visual viewport offset) · devicePixelRatio · scale</c>, rounded outwards (left/top down,
/// right/bottom up) like UIA. Layout rectangles of <c>DOMSnapshot</c> are device pixels (CSS · devicePixelRatio), relative to
/// their own document and including inner scroll containers; frames add the content box of their owner <c>iframe</c>.
/// </summary>
public static class CdpGeometry
{
    /// <summary>Tolerance against floating-point noise before rounding outwards (e.g. 181.0000076).</summary>
    private const double Epsilon = 0.01;

    /// <summary>
    /// A rectangle in CSS pixels relative to the main frame's layout viewport → physical pixels. The origin (<paramref name="originX"/>, <paramref name="originY"/>) is the
    /// viewport's top-left corner on screen (the render widget's client area).
    /// </summary>
    public static NodeBounds ToPhysical(double cssX, double cssY, double cssWidth, double cssHeight, PageMetrics metrics, int originX, int originY)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        var factor = metrics.DevicePixelRatio * metrics.Scale;
        var left = originX + ((cssX - metrics.OffsetX) * factor);
        var top = originY + ((cssY - metrics.OffsetY) * factor);
        var right = originX + ((cssX + cssWidth - metrics.OffsetX) * factor);
        var bottom = originY + ((cssY + cssHeight - metrics.OffsetY) * factor);
        var l = (int)Math.Floor(left + Epsilon);
        var t = (int)Math.Floor(top + Epsilon);
        var r = (int)Math.Ceiling(right - Epsilon);
        var b = (int)Math.Ceiling(bottom - Epsilon);
        return new NodeBounds(l, t, Math.Max(0, r - l), Math.Max(0, b - t));
    }

    /// <summary>
    /// A <c>DOMSnapshot</c> layout rectangle (device pixels within its document) → CSS pixels relative to the main viewport:
    /// <c>frameOffset + (bounds − documentScroll) / devicePixelRatio</c>.
    /// </summary>
    public static (double X, double Y, double Width, double Height) SnapshotToCss(
        double x, double y, double width, double height, double scrollX, double scrollY, double frameOffsetX, double frameOffsetY, double devicePixelRatio) =>
        (frameOffsetX + ((x - scrollX) / devicePixelRatio), frameOffsetY + ((y - scrollY) / devicePixelRatio), width / devicePixelRatio, height / devicePixelRatio);

    /// <summary>A physical screen point → CSS pixels relative to the main frame's layout viewport (hit tests).</summary>
    public static (double X, double Y) ToCss(int x, int y, PageMetrics metrics, int originX, int originY)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        var factor = metrics.DevicePixelRatio * metrics.Scale;
        return (((x - originX) / factor) + metrics.OffsetX, ((y - originY) / factor) + metrics.OffsetY);
    }

    /// <summary>The rectangles overlap (half-open, positive area).</summary>
    public static bool Intersects(NodeBounds a, NodeBounds b) =>
        !a.IsEmpty && !b.IsEmpty && a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    /// <summary>The overlap of two rectangles (empty if they do not overlap).</summary>
    public static NodeBounds Intersection(NodeBounds a, NodeBounds b)
    {
        var left = Math.Max(a.Left, b.Left);
        var top = Math.Max(a.Top, b.Top);
        var right = Math.Min(a.Right, b.Right);
        var bottom = Math.Min(a.Bottom, b.Bottom);
        return right <= left || bottom <= top ? new NodeBounds(left, top, 0, 0) : new NodeBounds(left, top, (int)(right - left), (int)(bottom - top));
    }

    /// <summary>Top-left corner of a CDP quad (<c>[x1,y1,x2,y2,x3,y3,x4,y4]</c>), <c>null</c> if malformed.</summary>
    public static (double X, double Y)? QuadOrigin(JsonElement quad)
    {
        if (quad.ValueKind != JsonValueKind.Array || quad.GetArrayLength() < 8)
        {
            return null;
        }

        var xs = new[] { quad[0].GetDouble(), quad[2].GetDouble(), quad[4].GetDouble(), quad[6].GetDouble() };
        var ys = new[] { quad[1].GetDouble(), quad[3].GetDouble(), quad[5].GetDouble(), quad[7].GetDouble() };
        return (xs.Min(), ys.Min());
    }
}
