using static Uix.Driver.Cdp.Tests.Fakes.FakeDom;

namespace Uix.Driver.Cdp.Tests.Fakes;

/// <summary>
/// The action page of the fake browser (S21a): fields, a password and a one-time-code field, a read-only field, a disabled button,
/// selects, a covered button, contenteditable, open and closed shadow roots, an out-of-process iframe with a field and a button,
/// and a button below the fold. Device pixels, device pixel ratio 2, viewport at (100, 200) physical (see <see cref="FakeWeb"/>).
/// </summary>
internal static class FakeActionPage
{
    public const string Url = "http://localhost/actions.html";
    public const string FrameUrl = "http://127.0.0.1/actions-oopif.html";
    public const string Window = "window[process=\"msedge.exe\"]";

    /// <summary>Replaces the page of <paramref name="web"/> with the action page; scrolling brings <c>#far</c> into view.</summary>
    public static FakeWeb Install(FakeWeb web)
    {
        var frame = Document(FrameUrl, 800, 300,
            Element("html", [0, 0, 800, 300]).Add(Element("body", [0, 0, 800, 300]).Add(
                Element("input", [20, 20, 300, 60], ("id", "oop-in"), ("type", "text")).With(n => n.InputValue = ""),
                Element("button", [20, 100, 200, 60], ("id", "oop-btn")).Add(Text("Fremd")))));
        var document = new FakeDom { NodeType = 9, Name = "#document", Url = Url, Box = [0, 0, 1600, 1200] };
        document.Add(
            Element("html", [0, 0, 1600, 4000]).Add(
                Element("body", [0, 0, 1600, 4000]).Add(
                    Element("button", [20, 20, 200, 60], ("id", "go")).Add(Text("Go")),
                    Element("input", [240, 20, 300, 60], ("id", "name"), ("type", "text")).With(n => n.InputValue = "alt"),
                    Element("input", [560, 20, 300, 60], ("id", "pw"), ("type", "password")).With(n => n.InputValue = ""),
                    Element("input", [880, 20, 200, 60], ("id", "otp"), ("autocomplete", "one-time-code")).With(n => n.InputValue = ""),
                    Element("input", [1100, 20, 200, 60], ("id", "ro"), ("readonly", "")).With(n => n.InputValue = "fix"),
                    Element("button", [1320, 20, 200, 60], ("id", "off"), ("disabled", "")).Add(Text("Aus")),
                    Element("select", [20, 100, 300, 60], ("id", "color")).Add(
                        Element("option", null).Add(Text("rot")),
                        Element("option", null).With(n => n.Selected = true).Add(Text("grün")),
                        Element("option", null, ("disabled", "")).Add(Text("lila")),
                        Element("option", null).Add(Text("blau"))),
                    Element("select", [340, 100, 300, 120], ("id", "multi"), ("multiple", "")).Add(
                        Element("option", null, ("id", "multi-a")).With(n => n.Selected = true).Add(Text("a")),
                        Element("option", null, ("id", "multi-b")).Add(Text("b"))),
                    Element("button", [20, 240, 200, 60], ("id", "covered")).Add(Text("Verdeckt")),
                    Element("div", [0, 230, 400, 100], ("id", "overlay")),
                    Element("div", [440, 240, 300, 60], ("id", "ce"), ("contenteditable", "true")).Add(Text("x")),
                    Element("div", [20, 320, 400, 60], ("id", "open-host")).WithShadow(Shadow("open",
                        Element("input", [20, 320, 300, 60], ("id", "sh-in")).With(n => n.InputValue = ""))),
                    Element("div", [440, 320, 400, 60], ("id", "closed-host")).WithShadow(Shadow("closed",
                        Element("button", [440, 320, 200, 60], ("data-testid", "sh-btn")).Add(Text("Zu")))),
                    new FakeDom { NodeType = 1, Name = "iframe", Box = [20, 400, 800, 300], Attributes = [("id", "oop")], FrameId = "OOP1", ContentBox = [10, 200, 400, 150] },
                    Element("button", [20, 3000, 200, 60], ("id", "far")).Add(Text("Weit")))));
        web.Page.Document = document;
        web.Page.Frames.Clear();
        web.Page.Frames.Add(new FakeTarget { TargetId = "OOP1", Type = "iframe", Title = "oopif", Document = frame, DevicePixelRatio = 2 });
        web.Browser.OnScroll = (target, node) =>
        {
            if (node.Box is { } box && (box[1] < target.Document.ScrollY || box[1] + box[3] > target.Document.ScrollY + 1200))
            {
                target.Document.ScrollY = Math.Max(0, box[1] - 400);
            }
        };
        web.Host.WindowProcesses[FakeWeb.Window] = FakeWeb.ProcessId;
        web.Host.RootProcessAtPoint = FakeWeb.ProcessId;
        return web;
    }

    public static FakeDom ById(FakeWeb web, string id) =>
        web.Page.Document.SelfAndDescendants().Concat(web.Page.Frames.SelectMany(f => f.Document.SelfAndDescendants()))
            .First(n => n.Attributes.Any(a => (a.Name is "id" or "data-testid") && a.Value == id));
}
