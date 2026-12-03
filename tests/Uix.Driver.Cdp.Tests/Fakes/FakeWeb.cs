using Uix.Core.Drivers;
using Uix.Tests.Shared;
using static Uix.Driver.Cdp.Tests.Fakes.FakeDom;

namespace Uix.Driver.Cdp.Tests.Fakes;

/// <summary>
/// A deterministic browser setup for protocol tests: one browser (port 9222, process 77) with a page at devicePixelRatio 2
/// (main document scrolled by 40 device pixels) shown by render widget <c>0x200</c> in window <c>0x100</c> (viewport origin
/// 100,200). The page has the cases of the Web TestApp: test ids, boolean attributes, open, closed and user-agent shadow roots,
/// a same-origin iframe, an out-of-process iframe, a scroll container, <c>display: none</c>, head/script and comments.
/// UIA host: a <see cref="FakeDriver"/> desktop with the browser window (handle 0x100).
/// </summary>
internal sealed class FakeWeb
{
    public const int Port = 9222;
    public const int ProcessId = 77;
    public const long Window = 0x100;
    public const long Widget = 0x200;

    public FakeWeb(TimeProvider? time = null)
    {
        Host.Windows[Window] = new NodeBounds(90, 120, 1620, 1290);
        Host.Parents[Widget] = Window;
        Host.Widgets.Add(new RenderWidgetInfo(Widget, ProcessId, Window, true, new NodeBounds(100, 200, 1600, 1200)));
        Browser = Host.AddBrowser(Port, ProcessId);

        var frameDocument = Document("http://localhost/frame.html", 400, 200,
            Element("html", [0, 0, 400, 200]).Add(Element("body", [6, 6, 388, 188]).Add(
                Element("button", [6, 8, 80, 40], ("id", "frame-btn"), ("data-testid", "frame-btn")).Add(Text("Im Frame")))));
        var oopDocument = Document("http://127.0.0.1/oopif.html", 400, 200,
            Element("html", [0, 0, 400, 200]).Add(Element("body", [6, 6, 388, 188]).Add(
                Element("button", [10, 10, 100, 40], ("id", "oop-btn")).Add(Text("Fremd")))));
        var main = new FakeDom { NodeType = 9, Name = "#document", Url = "http://localhost/index.html", Box = [0, 0, 1600, 1200], ScrollY = 40 };
        main.Add(
            Doctype(),
            Element("html", [0, 0, 1600, 2400]).Add(
                Element("head", null).Add(Element("title", null).Add(Text("Fake")), Element("style", null).Add(Text("body{}"))),
                Element("body", [16, 16, 1568, 2368]).Add(
                    Comment("a comment"),
                    Element("button", [20, 100, 120, 40], ("data-testid", "save"), ("type", "button")).Add(Text(" Speichern ")),
                    Element("button", [160, 100, 120, 40], ("id", "cancel")).Add(Text("Abbrechen")),
                    Element("input", [300, 100, 26, 26], ("id", "agree"), ("type", "checkbox"), ("disabled", "")),
                    Element("input", [340, 100, 200, 40], ("ID", "email"), ("type", "email"), ("style", "x"))
                        .WithShadow(Shadow("user-agent", Element("div", [340, 100, 200, 40]))),
                    Element("div", [20, 160, 400, 40], ("id", "host"))
                        .WithShadow(Shadow("open", Element("button", [20, 160, 100, 40], ("id", "open-inner")).Add(Text("Offen")))),
                    Element("div", [440, 160, 200, 40], ("id", "closed"))
                        .WithShadow(Shadow("closed", Element("button", [440, 160, 100, 40], ("data-testid", "closed-inner")).Add(Text("Zu")))),
                    new FakeDom { NodeType = 1, Name = "iframe", Box = [96, 236, 412, 212], Attributes = [("id", "same")], FrameId = "F1", ContentBox = [50, 120, 200, 100], ContentDocument = frameDocument },
                    new FakeDom { NodeType = 1, Name = "iframe", Box = [596, 236, 412, 212], Attributes = [("id", "oop")], FrameId = "OOP1", ContentBox = [300, 120, 200, 100] },
                    new FakeDom { NodeType = 1, Name = "div", Box = [20, 460, 300, 100], Attributes = [("id", "scroller")], Clips = true }.Add(
                        Element("button", [20, 700, 100, 40], ("id", "scroll-btn")).Add(Text("Unten"))),
                    Element("div", null, ("id", "gone")).Add(Element("button", null, ("id", "hidden-btn")).Add(Text("Weg"))),
                    Element("script", null).Add(Text("var x;")))));
        Page = new FakeTarget { TargetId = "PAGE1", Title = "Fake Page", Document = main, DevicePixelRatio = 2 };
        Page.Frames.Add(new FakeTarget { TargetId = "OOP1", Type = "iframe", Title = "oopif", Document = oopDocument, DevicePixelRatio = 2 });
        Page.Accessibility[main.ById("cancel").BackendNodeId] = ("Abbrechen", "button");
        Page.Accessibility[main.SelfAndDescendants().First(n => n.Attributes.Any(a => a.Value == "save")).BackendNodeId] = ("Speichern", "button");
        Page.Accessibility[main.ById("agree").BackendNodeId] = ("Bedingungen", "checkbox");
        Browser.Pages.Add(Page);

        Driver = new CdpDriver(new CdpOptions { AutoDiscover = true, CommandTimeout = TimeSpan.FromMilliseconds(300) }, Host, time);

        // UIA side: desktop → browser window (attach point).
        BrowserWindow = new FakeNode("window", ("name", "Fake Page - Edge"), ("process", "msedge.exe"), ("class", "Chrome_WidgetWin_1")).Hwnd(Window).At(90, 120, 1620, 1290);
        Desktop = new FakeNode("pane", ("name", "Desktop 1")).Add(
            new FakeNode("window", ("name", "Other"), ("process", "other.exe")).Hwnd(0x900),
            BrowserWindow);
        HostDriver = new FakeDriver(Desktop);
        Drivers = new DriverRegistry([HostDriver, Driver], "uia");
    }

    public FakeCdpHost Host { get; } = new();

    public FakeCdpBrowser Browser { get; }

    public FakeTarget Page { get; }

    public CdpDriver Driver { get; }

    public FakeNode Desktop { get; }

    public FakeNode BrowserWindow { get; }

    public FakeDriver HostDriver { get; }

    public DriverRegistry Drivers { get; }

    /// <summary>Adds a second page (background tab) of the same window.</summary>
    public FakeTarget AddBackgroundTab()
    {
        var tab = new FakeTarget
        {
            TargetId = "PAGE2",
            Title = "Second",
            Visible = false,
            Document = Document("http://localhost/second.html", 1600, 1200,
                Element("html", [0, 0, 1600, 1200]).Add(Element("body", [16, 16, 1568, 1168]).Add(
                    Element("button", [20, 20, 100, 40], ("id", "second-btn")).Add(Text("Zweiter"))))),
            DevicePixelRatio = 2,
        };
        Browser.Pages.Add(tab);
        Host.Widgets.Add(new RenderWidgetInfo(0x201, ProcessId, Window, false, new NodeBounds(100, 200, 1600, 1200)));
        Host.Parents[0x201] = Window;
        return tab;
    }
}
