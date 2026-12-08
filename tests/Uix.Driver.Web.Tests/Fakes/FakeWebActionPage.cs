using Uix.Protocol.Bridge;

namespace Uix.Driver.Web.Tests.Fakes;

/// <summary>
/// Tab 1 of <see cref="FakeBrowser"/> with form fields for the S29a action tests: a text field <c>name</c>, a read-only field <c>ro</c>,
/// a disabled button <c>off</c>, a button <c>covered</c> under an overlay, a <c>select</c> <c>color</c> (rot / blau / lila disabled),
/// a one-time-code field <c>otp</c>; plus the page's password field <c>pw</c>, the shadow button and the frame button (frame 4 =
/// <c>http://127.0.0.1/frame.html</c>, a document of another origin). The emulated content script answers <c>dom.state</c> from
/// the attributes and <c>dom.hitTest</c> from the rectangles (the last element in document order on top), through linked frames.
/// </summary>
internal static class FakeWebActionPage
{
    public const string Window = "window[name^=\"Uix Web TestApp\"]";

    /// <summary>
    /// Installs the page. Every part of the window is readable (no tab without site access, no unlinked frame): unreadable parts
    /// could hold a second match, so actions refuse to run while there are any (invariant 18, see <c>Unreadable_parts_*</c>).
    /// </summary>
    public static FakeBrowser Install(FakeBrowser browser)
    {
        browser.Bridge.Tabs = browser.Bridge.Tabs with { Tabs = browser.Bridge.Tabs.Tabs.Where(t => t.TabId != 3).ToArray() };
        browser.Bridge.Snapshots[1] = () => Snapshot(browser);
        browser.Bridge.HitTest = p => HitTest(Snapshot(browser), p);
        browser.Bridge.State = p => StateOf(Snapshot(browser), p);
        return browser;
    }

    public static DomSnapshotResult Snapshot(FakeBrowser browser)
    {
        var main = browser.MainSnapshot(browser.MainDocumentId);
        var top = main.Frames[0];
        BridgeNode[] extra =
        [
            FakeBrowser.Node(20, 4, "input", rect: FakeBrowser.Rect(500, 100, 200, 30), attributes: [("id", "name"), ("type", "text")]),
            FakeBrowser.Node(21, 4, "select", rect: FakeBrowser.Rect(500, 140, 150, 30), attributes: [("id", "color")]),
            FakeBrowser.Node(22, 21, "option", text: "rot", attributes: [("value", "r")]),
            FakeBrowser.Node(23, 21, "option", text: "blau", attributes: [("value", "b")]),
            FakeBrowser.Node(24, 21, "option", text: "lila", attributes: [("value", "l"), ("disabled", "")]),
            FakeBrowser.Node(25, 4, "button", rect: FakeBrowser.Rect(500, 180, 100, 30), name: "Verdeckt", attributes: [("id", "covered")]),
            FakeBrowser.Node(26, 4, "div", rect: FakeBrowser.Rect(490, 170, 150, 60), attributes: [("id", "overlay")]),
            FakeBrowser.Node(27, 4, "input", rect: FakeBrowser.Rect(500, 250, 200, 30), attributes: [("id", "otp"), ("autocomplete", "one-time-code")]) with { Sensitive = true },
            FakeBrowser.Node(28, 4, "input", rect: FakeBrowser.Rect(500, 290, 200, 30), attributes: [("id", "ro"), ("readonly", "")]),
            FakeBrowser.Node(29, 4, "button", rect: FakeBrowser.Rect(500, 330, 100, 30), name: "Aus", attributes: [("id", "off"), ("disabled", "")]),
        ];
        return main with { Frames = [top with { Nodes = [.. top.Nodes, .. extra] }, .. main.Frames.Skip(1).Where(f => f.FrameId != 9)] };
    }

    public static BridgeNode? Node(DomSnapshotResult snapshot, int frameId, int index) =>
        snapshot.Frames.FirstOrDefault(f => f.FrameId == frameId)?.Nodes.FirstOrDefault(n => n.Index == index);

    public static BridgeNode NodeById(FakeBrowser browser, string id) =>
        Snapshot(browser).Frames.SelectMany(f => f.Nodes).Single(n => n.Attributes?.Any(a => a is { Name: "id" } && a.Value == id) == true);

    private static string? Attribute(BridgeNode node, string name) => node.Attributes?.FirstOrDefault(a => a.Name == name)?.Value;

    private static DomStateResult StateOf(DomSnapshotResult snapshot, DomStateParams p)
    {
        var frame = snapshot.Frames.FirstOrDefault(f => f.FrameId == p.Target.FrameId);
        if (frame is null || frame.DocumentId != p.Target.DocumentId || frame.Nodes.FirstOrDefault(n => n.Index == p.Target.Index) is not { Kind: BridgeNodeKind.Element } node)
        {
            return new DomStateResult { Found = false };
        }

        var type = Attribute(node, "type") ?? "text";
        var textField = node.Role == "textarea" || (node.Role == "input" && type is "text" or "password" or "email" or "search");
        return new DomStateResult
        {
            Found = true,
            Enabled = Attribute(node, "disabled") is null,
            Editable = textField && Attribute(node, "readonly") is null,
            Focusable = node.Role is "button" or "input" or "select" or "textarea" && Attribute(node, "disabled") is null,
            Sensitive = node.Sensitive == true,
        };
    }

    private static DomHitTestResult HitTest(DomSnapshotResult snapshot, DomHitTestParams p)
    {
        var frame = snapshot.Frames.First(f => f.FrameId == 0);
        double x = p.X, y = p.Y;
        for (var depth = 0; depth < 4; depth++)
        {
            var hit = frame.Nodes.LastOrDefault(n => n.Kind == BridgeNodeKind.Element && n.Rect is { } r && Contains(r, x, y));
            if (hit is null)
            {
                return new DomHitTestResult { FrameId = -1, Index = -1 };
            }

            if (hit.ChildFrameId is { } child && hit.ContentBox is { } box && Contains(box, x, y) && snapshot.Frames.FirstOrDefault(f => f.FrameId == child) is { } inner)
            {
                frame = inner;
                x -= box.X;
                y -= box.Y;
                continue;
            }

            return new DomHitTestResult { FrameId = frame.FrameId, DocumentId = frame.DocumentId, Index = hit.Index };
        }

        return new DomHitTestResult { FrameId = -1, Index = -1 };
    }

    private static bool Contains(BridgeRect r, double x, double y) => x >= r.X && y >= r.Y && x < r.X + r.Width && y < r.Y + r.Height;
}
