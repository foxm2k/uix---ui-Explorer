using Uix.Core.Drivers;

namespace Uix.Driver.Cdp;

/// <summary>What the driver knows about a page for the window assignment.</summary>
/// <param name="Metrics"><c>null</c> = the page did not answer (hung renderer): its visibility is unknown.</param>
/// <param name="WindowId">Chromium's window id (<c>Browser.getWindowForTarget</c>), <c>null</c> if unknown (e.g. WebView2).</param>
/// <param name="WindowBounds">That window's bounds in Chromium's own (DIP) screen coordinates.</param>
public sealed record PageFacts(string TargetId, PageMetrics? Metrics, int? WindowId, NodeBounds? WindowBounds);

/// <param name="Widget">The render widget that shows the page (its viewport), <c>null</c> for background tabs.</param>
/// <param name="AttachWindow">The window the page's entry root is attached to (0 = none found).</param>
public sealed record PagePlacement(RenderWidgetInfo? Widget, long AttachWindow);

/// <summary>
/// Assigns the pages of one browser to its windows (SPEC-PHASE3 §6, several signals). Visible pages go to the visible render
/// widget whose client size matches their viewport (<c>innerWidth · devicePixelRatio</c>); ties are broken by Chromium's window
/// bounds. Hidden pages (background tabs) and pages that do not answer go to the attach window of their Chromium window; a page
/// whose visibility is unknown takes a visible widget of that window that no page claimed. Pure function, unit-tested.
/// </summary>
public static class PageWindowMapper
{
    /// <summary>A visible page and a widget must agree on the viewport size within this many pixels per axis.</summary>
    private const int SizeTolerance = 4;

    public static IReadOnlyDictionary<string, PagePlacement> Map(
        IReadOnlyList<PageFacts> pages, IReadOnlyList<RenderWidgetInfo> widgets, Func<long, NodeBounds?> windowBounds)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(widgets);
        ArgumentNullException.ThrowIfNull(windowBounds);
        var result = new Dictionary<string, PagePlacement>(StringComparer.Ordinal);
        var taken = new HashSet<long>();
        var windows = new Dictionary<int, long>();
        var attachWindows = widgets.Select(w => w.AttachWindow).Where(h => h != 0).Distinct().ToArray();

        // 1. Visible pages → visible widgets by viewport size (window bounds break ties).
        foreach (var page in pages.Where(p => p.Metrics is { Visible: true }))
        {
            var (width, height) = page.Metrics!.PhysicalViewport;
            var best = widgets
                .Where(w => w.Visible && !taken.Contains(w.Handle))
                .Select(w => (Widget: w, Size: Math.Abs(w.Viewport.Width - width) + Math.Abs(w.Viewport.Height - height), Bounds: BoundsScore(windowBounds(w.AttachWindow), page.WindowBounds)))
                .Where(c => c.Size <= 2 * SizeTolerance)
                .OrderBy(c => page.WindowId is { } id && windows.TryGetValue(id, out var known) && known != c.Widget.AttachWindow ? 1 : 0)
                .ThenBy(c => c.Size)
                .ThenBy(c => c.Bounds)
                .Select(c => c.Widget)
                .FirstOrDefault();
            if (best is null)
            {
                continue;
            }

            taken.Add(best.Handle);
            result[page.TargetId] = new PagePlacement(best, best.AttachWindow);
            if (page.WindowId is { } windowId)
            {
                windows.TryAdd(windowId, best.AttachWindow);
            }
        }

        // 2. Chromium windows without a visible page: the attach window whose bounds match best.
        foreach (var page in pages.Where(p => !result.ContainsKey(p.TargetId) && p.WindowId is { } id && !windows.ContainsKey(id)))
        {
            var attach = attachWindows.Length == 1
                ? attachWindows[0]
                : attachWindows.OrderBy(h => BoundsScore(windowBounds(h), page.WindowBounds)).FirstOrDefault(h => BoundsScore(windowBounds(h), page.WindowBounds) < double.MaxValue);
            if (attach != 0)
            {
                windows[page.WindowId!.Value] = attach;
            }
        }

        // 3. The rest: by Chromium window; unknown visibility may take an unclaimed visible widget of that window.
        foreach (var page in pages.Where(p => !result.ContainsKey(p.TargetId)))
        {
            var attach = page.WindowId is { } id && windows.TryGetValue(id, out var w) ? w : attachWindows.Length == 1 ? attachWindows[0] : 0;
            RenderWidgetInfo? widget = null;
            if (page.Metrics is null && attach != 0)
            {
                widget = widgets.FirstOrDefault(x => x.Visible && x.AttachWindow == attach && !taken.Contains(x.Handle));
                if (widget is not null)
                {
                    taken.Add(widget.Handle);
                }
            }

            result[page.TargetId] = new PagePlacement(widget, attach);
        }

        return result;
    }

    /// <summary>
    /// How well a window rectangle (physical) matches Chromium's window bounds (DIP): scale from the width, then the distance of
    /// height and position. <see cref="double.MaxValue"/> if either is unknown.
    /// </summary>
    internal static double BoundsScore(NodeBounds? physical, NodeBounds? dip)
    {
        if (physical is not { } p || dip is not { } d || d.Width <= 0 || d.Height <= 0 || p.Width <= 0)
        {
            return double.MaxValue;
        }

        var scale = (double)p.Width / d.Width;
        return Math.Abs(p.Height - (d.Height * scale)) + Math.Abs(p.X - (d.X * scale)) + Math.Abs(p.Y - (d.Y * scale));
    }
}
