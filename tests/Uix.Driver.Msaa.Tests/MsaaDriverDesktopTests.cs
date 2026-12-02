using FlaUI.Core.Definitions;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Tests.Shared;

namespace Uix.Driver.Msaa.Tests;

/// <summary>
/// S16 on the real desktop, across processes (oleacc's IAccessible proxy, Windows' ia2comproxy.dll): the MSAA TestApp read by the
/// driver directly. AK-M1: addressing including child ids, IA2 attributes as <c>attr.*</c>, rectangles equal to UIA's MSAA proxy.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class MsaaDriverDesktopTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<MsaaNode> EntryRootAsync(MsaaDriver driver, MsaaTestApp app)
    {
        var roots = await driver.AttachAsync(app.Host, Combinator.Child, Ct);
        Assert.Empty(roots.Skipped);
        return Assert.IsType<MsaaNode>(Assert.Single(roots.Candidates));
    }

    private static async Task<IReadOnlyList<MsaaNode>> FindAsync(MsaaDriver driver, INode context, string segment, Combinator combinator = Combinator.Descendant) =>
        (await driver.FindAsync(context, MsaaTestApp.Segment(segment), combinator, Ct)).Candidates.Cast<MsaaNode>().ToArray();

    [Fact]
    public async Task The_client_object_is_the_entry_root_and_lists_objects_and_simple_elements()
    {
        using var app = MsaaTestApp.Launch();
        using var driver = new MsaaDriver();
        var root = await EntryRootAsync(driver, app);
        Assert.Equal(("client", "Uix MSAA TestApp"), (root.Role, root.GetAttribute("name")));
        Assert.Equal(app.Window, root.NativeWindow);
        Assert.Equal($"w{app.Window:X}/client", root.Identity);
        Assert.Equal("UixMsaaTestApp", root.GetAttribute("class"));
        Assert.Equal("Uix.TestApp.Msaa.exe", root.GetAttribute("process"));

        var children = await driver.GetChildrenAsync(root.Handle, Ct);
        Assert.Equal(
            [("push-button", "Speichern"), ("push-button", "Abbrechen"), ("list", "Rechnungen"), ("grouping", "Kopf"), ("grouping", "Fuß"),
             ("static-text", "Status: bereit"), ("heading", "Übersicht")],
            children.Select(c => (c.Role, c.GetAttribute("name"))));
        Assert.All(children, c => Assert.Equal(0, c.NativeWindow));

        var status = children[5];
        Assert.Equal("6", status.GetAttribute("childid"));
        Assert.Equal($"w{app.Window:X}/client#6", status.Identity);
        Assert.Null(children[0].GetAttribute("childid")); // a full object has no child id
    }

    [Fact]
    public async Task Simple_list_items_are_nodes_addressed_by_child_id()
    {
        using var app = MsaaTestApp.Launch();
        using var driver = new MsaaDriver();
        var root = await EntryRootAsync(driver, app);
        var items = await FindAsync(driver, root, "list-item");
        Assert.Equal(["Rechnung 2023", "Rechnung 2024", "Rechnung 2025"], items.Select(i => i.GetAttribute("name")));
        Assert.Equal(["1", "2", "3"], items.Select(i => i.GetAttribute("childid")));
        Assert.Equal($"w{app.Window:X}/ia2:-102#2", items[1].Identity); // parent's IA2 uniqueID + child id

        var described = await driver.DescribeAsync(items[1].Handle, Ct);
        Assert.Equal("Rechnung 2024", described.GetAttribute("name"));
        Assert.Same(items[1].Handle, described.Handle);
        var path = await driver.GetPathAsync(items[1].Handle, Ct);
        Assert.Equal(["#root", "client", "list", "list-item"], path.Select(n => n.Role));
        Assert.Same(items[1].Handle, path[^1].Handle);
        Assert.Empty(await driver.GetChildrenAsync(items[1].Handle, Ct));
    }

    [Fact]
    public async Task Ia2_object_attributes_are_attr_keys_and_identity_uses_the_unique_id()
    {
        using var app = MsaaTestApp.Launch();
        using var driver = new MsaaDriver();
        var root = await EntryRootAsync(driver, app);
        var buttons = await FindAsync(driver, root, "push-button");
        Assert.Equal(["Speichern", "Abbrechen", "OK", "OK"], buttons.Select(b => b.GetAttribute("name")));

        var save = buttons[0];
        Assert.Equal("save", save.GetAttribute("attr.id"));
        Assert.Equal("save;button", save.GetAttribute("attr.data-testid"));
        Assert.Equal("", save.GetAttribute("attr.empty")); // present but empty: [attr.empty] matches
        Assert.Null(save.GetAttribute("attr.missing"));
        Assert.Equal(["attr.id", "attr.data-testid", "attr.empty"], save.NamespacedKeys);
        Assert.Equal($"w{app.Window:X}/ia2:-101", save.Identity);
        Assert.Equal("Speichert die Rechnung", save.GetAttribute("description"));

        var cancel = buttons[1]; // plain MSAA: no IA2, identity by path
        Assert.Empty(cancel.NamespacedKeys);
        Assert.Null(cancel.GetAttribute("attr.id"));
        Assert.Equal($"w{app.Window:X}/client/1", cancel.Identity);

        var ok = buttons[3];
        Assert.Equal($"w{app.Window:X}/client/4/0", ok.Identity);
        var path = await driver.GetPathAsync(ok.Handle, Ct);
        Assert.Equal([("#root", null), ("client", "Uix MSAA TestApp"), ("grouping", "Fuß"), ("push-button", "OK")], path.Select(n => (n.Role, n.GetAttribute("name"))));

        Assert.Equal(["Übersicht"], (await FindAsync(driver, root, "heading")).Select(h => h.GetAttribute("name"))); // IA2-only role
        Assert.DoesNotContain(await FindAsync(driver, root, "static-text"), n => n.GetAttribute("name") == "Übersicht"); // replaced by the IA2 role
        Assert.Equal(["Speichern", "Abbrechen", "Rechnungen", "Kopf", "Fuß", "Status: bereit", "Übersicht"],
            (await FindAsync(driver, root, "*", Combinator.Child)).Select(n => n.GetAttribute("name")));
    }

    [Fact]
    public async Task Descendant_search_reports_nesting_in_document_order()
    {
        using var app = MsaaTestApp.Launch();
        using var driver = new MsaaDriver();
        var root = await EntryRootAsync(driver, app);
        var all = await driver.FindAsync(root, MsaaTestApp.Segment("*"), Combinator.Descendant, Ct);
        Assert.Equal(
            ["Speichern", "Abbrechen", "Rechnungen", "Rechnung 2023", "Rechnung 2024", "Rechnung 2025", "Kopf", "OK", "Fuß", "OK", "Status: bereit", "Übersicht"],
            all.Candidates.Select(c => c.GetAttribute("name")));
        Assert.Equal([-1, -1, -1, 2, 2, 2, -1, 6, -1, 8, -1, -1], all.Containers);
        Assert.Equal(all.Candidates.Count, all.Candidates.Select(c => c.Identity).Distinct().Count());
    }

    [Fact]
    public async Task Rectangles_match_the_uia_msaa_proxy()
    {
        using var app = MsaaTestApp.Launch();
        using var driver = new MsaaDriver();
        var root = await EntryRootAsync(driver, app);
        // "OK" twice (no unique name for the UIA lookup); the IA2-only heading has no control element in UIA's MSAA proxy.
        var all = (await FindAsync(driver, root, "*")).Where(n => n.GetAttribute("name") is not ("OK" or "Übersicht")).ToArray();
        Assert.Equal(9, all.Length);
        foreach (var node in all)
        {
            var name = node.GetAttribute("name")!;
            var uia = app.Session.BoundsOfName(name);
            var msaa = node.Bounds ?? throw new InvalidOperationException($"{name}: no bounds");
            Assert.True(
                Math.Abs(uia.X - msaa.X) <= 2 && Math.Abs(uia.Y - msaa.Y) <= 2 && Math.Abs(uia.Width - msaa.Width) <= 2 && Math.Abs(uia.Height - msaa.Height) <= 2,
                $"{name}: uia {uia}, msaa {msaa}");
            Assert.False(node.IsOffscreen);
        }

        // UIA's MSAA proxy maps the IA2 id to the AutomationId: the same element in both trees.
        Assert.Equal(ControlType.Button, app.Session.ElementOf("save").ControlType);
    }

    [Fact]
    public async Task Hit_test_finds_objects_simple_elements_and_nested_objects()
    {
        using var app = MsaaTestApp.Launch();
        using var driver = new MsaaDriver();
        var root = await EntryRootAsync(driver, app);
        var all = await FindAsync(driver, root, "*");
        foreach (var expected in all)
        {
            var b = expected.Bounds!.Value;
            var hit = await driver.FromPointAsync(b.X + (b.Width / 2), b.Y + (b.Height / 2), Ct);
            Assert.NotNull(hit);
            var innermost = expected.Role is "list" or "grouping" ? null : expected; // containers are hit at their children's centres
            if (innermost is not null)
            {
                Assert.Equal(expected.Identity, hit.Identity);
                Assert.Equal(expected.Info!.Path, hit.Info!.Path);
            }
        }

        var origin = root.Bounds!.Value;
        var client = await driver.FromPointAsync(origin.X + 420, origin.Y + 250, Ct);
        Assert.Equal(root.Identity, client!.Identity); // nothing there but the client object itself
    }

    [Fact]
    public async Task Properties_list_msaa_and_ia2_facts()
    {
        using var app = MsaaTestApp.Launch();
        using var driver = new MsaaDriver();
        var save = (await FindAsync(driver, await EntryRootAsync(driver, app), "push-button"))[0];
        Assert.Equal("Speichern", save.GetAttribute("name"));
        var properties = (await driver.GetPropertiesAsync(save.Handle, Ct)).ToDictionary(p => p.Name, p => p.Value);
        Assert.Equal("msaa", properties["Tech"]);
        Assert.Equal("push-button", properties["Role"]);
        Assert.Equal("43", properties["MsaaRole"]);
        Assert.Equal("Hilfe zu Speichern", properties["Help"]);
        Assert.Equal("Drücken", properties["DefaultAction"]);
        Assert.Contains("focusable", properties["StateNames"], StringComparison.Ordinal);
        Assert.Equal("true", properties["IAccessible2"]);
        Assert.Equal("-101", properties["Ia2UniqueId"]);
        Assert.Equal("save;button", properties["attr.data-testid"]);
        Assert.Equal("UixMsaaTestApp", properties["WindowClass"]);
        Assert.True(save.Handle.IsBound); // inspection binds the registered handle in its lane's apartment
    }

    /// <summary>
    /// Review S16: a DPI-unaware server reports logical pixels; the driver calibrates per window and converts rectangles and hit-test
    /// points (CLAUDE.md invariant 7). At 100 % scaling both are equal – the scaled case is in docs/manual-tests.md (S16-01).
    /// </summary>
    [Fact]
    public async Task Rectangles_and_hit_tests_of_a_dpi_unaware_window_are_physical_pixels()
    {
        using var app = MsaaTestApp.Launch("--dpi-unaware");
        using var driver = new MsaaDriver();
        var root = await EntryRootAsync(driver, app);
        foreach (var node in (await FindAsync(driver, root, "*")).Where(n => n.GetAttribute("name") is "Speichern" or "Rechnungen" or "Rechnung 2024"))
        {
            var uia = app.Session.BoundsOfName(node.GetAttribute("name")!);
            var msaa = node.Bounds!.Value;
            Assert.True(
                Math.Abs(uia.X - msaa.X) <= 2 && Math.Abs(uia.Y - msaa.Y) <= 2 && Math.Abs(uia.Width - msaa.Width) <= 2 && Math.Abs(uia.Height - msaa.Height) <= 2,
                $"{node.GetAttribute("name")}: uia {uia}, msaa {msaa}");
            if (node.Role != "list") // a container is hit at its children's centres
            {
                var hit = await driver.FromPointAsync(msaa.X + (msaa.Width / 2), msaa.Y + (msaa.Height / 2), Ct);
                Assert.Equal(node.Identity, hit?.Identity);
            }
        }
    }

    [Theory]
    [InlineData(100, 100, 200, 50, 100, 100, 200, 50, false)] // the same rectangle: physical
    [InlineData(101, 99, 200, 51, 100, 100, 200, 50, false)] // within 2 px: physical
    [InlineData(100, 100, 200, 50, 150, 150, 300, 75, true)] // 150 %: logical
    [InlineData(100, 100, 200, 50, 100, 100, 300, 75, true)] // only the size differs: logical
    public void Calibration_treats_a_root_rectangle_off_by_more_than_two_pixels_as_logical(int x, int y, int w, int h, int px, int py, int pw, int ph, bool logical) =>
        Assert.Equal(logical, MsaaCall.ReportsLogical(new System.Drawing.Rectangle(x, y, w, h), new System.Drawing.Rectangle(px, py, pw, ph)));

    /// <summary>Review S16: a child window's object is listed by the client, and its path restarts at the child window.</summary>
    [Fact]
    public async Task A_child_window_is_reached_through_its_window_object()
    {
        using var app = MsaaTestApp.Launch("--child-window");
        using var driver = new MsaaDriver();
        var root = await EntryRootAsync(driver, app);
        var children = await driver.GetChildrenAsync(root.Handle, Ct);
        Assert.Equal(8, children.Count);
        var window = children[^1];
        Assert.Equal(("window", "Hilfe"), (window.Role, window.GetAttribute("name")));
        Assert.NotEqual(0, window.NativeWindow);
        Assert.NotEqual(app.Window, window.NativeWindow);

        var help = Assert.Single(await FindAsync(driver, root, "push-button"), n => n.GetAttribute("name") == "Hilfe");
        Assert.Equal($"w{window.NativeWindow:X}/client", help.Identity);
        var path = await driver.GetPathAsync(help.Handle, Ct);
        Assert.Equal(["client", "window", "push-button"], path.Skip(1).Select(n => n.Role));
        Assert.Equal(root.Identity, path[1].Identity);
        Assert.Equal(help.Identity, path[^1].Identity);
    }
}
