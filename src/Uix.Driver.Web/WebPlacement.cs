using Uix.Core.Drivers;
using Uix.Driver.Cdp;
using Uix.Protocol.Bridge;

namespace Uix.Driver.Web;

/// <summary>
/// Tabs → render widgets (SPEC-PHASE6 §7, P-W4). <c>chrome.tabs</c>/<c>chrome.windows</c> report DIP; the scale of a Chromium window is
/// its physical width over its DIP width, taken from the browser's attach window whose bounds fit best. A visible tab's viewport is
/// then <c>Tab.width/height · scale</c>, which <see cref="PageWindowMapper"/> matches against the browser's render widgets exactly as
/// for CDP pages. Pure function (unit-tested); never calls UI Automation.
/// </summary>
public static class WebPlacement
{
    public static IReadOnlyList<WebPage> Map(string sessionKey, int processId, string? processName, TabsListResult tabs, IReadOnlyList<RenderWidgetInfo> widgets, Func<long, NodeBounds?> windowBounds)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        ArgumentNullException.ThrowIfNull(widgets);
        ArgumentNullException.ThrowIfNull(windowBounds);
        var own = widgets.Where(w => w.ProcessId == processId).ToArray();
        var attachWindows = own.Select(w => w.AttachWindow).Where(h => h != 0).Distinct().ToArray();
        var windows = tabs.Windows.ToDictionary(w => w.WindowId);
        var scales = new Dictionary<int, double>();
        foreach (var window in tabs.Windows)
        {
            if (Dip(window) is not { } dip)
            {
                continue;
            }

            var best = attachWindows
                .Select(h => (Handle: h, Score: PageWindowMapper.BoundsScore(windowBounds(h), dip), Bounds: windowBounds(h)))
                .Where(c => c.Score < double.MaxValue)
                .OrderBy(c => c.Score)
                .FirstOrDefault();
            if (best.Bounds is { Width: > 0 } physical)
            {
                scales[window.WindowId] = (double)physical.Width / dip.Width;
            }
        }

        var facts = new List<PageFacts>();
        foreach (var tab in tabs.Tabs)
        {
            var window = windows.GetValueOrDefault(tab.WindowId);
            var minimized = string.Equals(window?.State, "minimized", StringComparison.OrdinalIgnoreCase);
            PageMetrics? metrics = null;
            if (tab is { Width: > 0, Height: > 0 } && scales.TryGetValue(tab.WindowId, out var scale))
            {
                metrics = new PageMetrics(scale, 0, 0, 1, tab.Active && !minimized && !tab.Discarded, tab.Width.Value, tab.Height.Value);
            }
            else if (!tab.Active || minimized || tab.Discarded)
            {
                metrics = new PageMetrics(1, 0, 0, 1, false, 0, 0); // known hidden: never takes a visible widget
            }

            facts.Add(new PageFacts(Key(tab.TabId), metrics, tab.WindowId, window is null ? null : Dip(window)));
        }

        var placements = PageWindowMapper.Map(facts, own, windowBounds);
        return tabs.Tabs.Select(tab =>
        {
            var placement = placements.GetValueOrDefault(Key(tab.TabId));
            return new WebPage(sessionKey, tab.TabId, tab.WindowId, tab.Url, tab.Title, tab.Active, placement?.AttachWindow ?? 0, placement?.Widget, processId, processName);
        }).ToArray();
    }

    private static string Key(int tabId) => tabId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static NodeBounds? Dip(BridgeWindow window) =>
        window is { Width: > 0, Height: > 0 } ? new NodeBounds(window.Left ?? 0, window.Top ?? 0, window.Width.Value, window.Height.Value) : null;
}
