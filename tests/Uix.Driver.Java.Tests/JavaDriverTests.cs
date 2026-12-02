using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Driver.Java.Tests.Fakes;

namespace Uix.Driver.Java.Tests;

/// <summary>The Java driver against <see cref="FakeJab"/>: tree, identity, paths, hit tests, calibration, attach (no desktop).</summary>
public sealed class JavaDriverTests
{
    private static CancellationToken Ct => JavaTestFixture.Ct;

    [Fact]
    public async Task Entry_root_children_and_searches_follow_the_java_tree()
    {
        using var java = new JavaTestFixture();
        var roots = await java.Driver.GetChildrenAsync(java.Driver.Root.Handle, Ct);
        var root = Assert.Single(roots);
        Assert.Equal(("frame", "Fake App", JavaTestFixture.Window), (root.Role, root.GetAttribute("name"), root.NativeWindow));
        Assert.True(root.IsEntryRoot);

        var children = await java.Driver.GetChildrenAsync(root.Handle, Ct);
        Assert.Equal(["panel", "panel", "page-tab-list"], children.Select(c => c.Role));
        Assert.Equal(0, children[0].NativeWindow); // only entry roots carry the window

        var buttons = await java.FindAsync("push-button");
        Assert.Equal(["Speichern", "Speichern", "Tief"], buttons.Select(b => b.GetAttribute("name")));
        Assert.Equal(new NodeBounds(120, 140, 60, 20), buttons[0].Bounds);
        Assert.Equal("java.exe", buttons[0].GetAttribute("process"));

        // Child combinator from the driver root gives the entry roots; from a context its children.
        Assert.Single(await java.FindAsync("*", Combinator.Child));
        Assert.Equal(2, (await java.FindAsync("panel", Combinator.Child, root)).Count);
        java.AssertClean();
    }

    [Fact]
    public async Task Repeated_searches_return_the_same_identities_without_new_objects()
    {
        using var java = new JavaTestFixture();
        var first = await java.FindAsync("*");
        var objects = java.Driver.Objects.Count;
        var second = await java.FindAsync("*");
        Assert.Equal(first.Select(n => n.Identity), second.Select(n => n.Identity));
        Assert.Equal(objects, java.Driver.Objects.Count);
        Assert.All(first, n => Assert.StartsWith("j7:", n.Identity, StringComparison.Ordinal));
        Assert.Equal(first.Count, first.Select(n => n.Identity).Distinct().Count());
        java.AssertClean();
    }

    /// <summary>Regression (S17): Swing list/combo cells are new objects on every call; their identity must stay stable anyway.</summary>
    [Fact]
    public async Task Cells_that_are_new_objects_on_every_call_keep_their_identity()
    {
        using var java = new JavaTestFixture();
        java.Root.Find("Tief").FreshObjects = true;
        var first = await java.SingleAsync("push-button[name=\"Tief\"]");
        var second = await java.SingleAsync("push-button[name=\"Tief\"]");
        Assert.Equal(first.Identity, second.Identity);
        Assert.Equal(first.Identity, (await java.Driver.FromPointAsync(130, 275, Ct))?.Identity);
        Assert.Equal("Tief", (await java.Driver.DescribeAsync(first.Handle, Ct)).GetAttribute("name"));
        java.AssertClean();
    }

    /// <summary>A component replaced at the same place by one with the same name is a new element, and the new one is not stale.</summary>
    [Fact]
    public async Task Replaced_component_at_the_same_place_is_a_new_element()
    {
        using var java = new JavaTestFixture();
        var old = (await java.FindAsync("push-button"))[0];
        var kunde = java.Root.Find("Kunde");
        kunde.Children[0].Detach();
        kunde.Add(new FakeComponent("push button", "Speichern", 120, 140, 60, 20), index: 0);
        var replacement = (await java.FindAsync("push-button"))[0];
        Assert.NotEqual(old.Identity, replacement.Identity);
        Assert.Equal("Speichern", (await java.Driver.DescribeAsync(replacement.Handle, Ct)).GetAttribute("name"));
        await Assert.ThrowsAsync<ElementStaleException>(() => java.Driver.DescribeAsync(old.Handle, Ct));
        java.AssertClean();
    }

    /// <summary>Review S17 (7): structural identity also needs the same parent – a moved component does not lend its identity.</summary>
    [Fact]
    public async Task Structural_identity_requires_the_same_parent()
    {
        using var java = new JavaTestFixture();
        var moved = (await java.FindAsync("push-button"))[0]; // Kunde/0
        moved.Handle.Retain(); // registered: a moved object keeps its identity only while pinned
        var kunde = java.Root.Find("Kunde");
        var component = kunde.Children[0];
        component.Detach();
        java.Root.Find("Lieferant").Add(component, index: 0); // same index, other parent
        kunde.Add(new FakeComponent("push button", "Speichern", 120, 140, 60, 20), index: 0); // a new one at the old place
        var buttons = await java.FindAsync("push-button[name=\"Speichern\"]");
        Assert.Equal(3, buttons.Count);
        Assert.NotEqual(moved.Identity, buttons[0].Identity); // the new button in Kunde
        Assert.Equal(moved.Identity, buttons[1].Identity); // the moved one, found by isSameObject in Lieferant
        moved.Handle.Release();
        java.AssertClean();
    }

    /// <summary>Review S17 (3): cells (new objects on every call) never pay for the scan over moved pinned objects.</summary>
    [Fact]
    public async Task Cells_do_not_scan_pinned_objects_of_their_role()
    {
        using var java = new JavaTestFixture();
        var inner = java.Root.Find("Kunde");
        for (var i = 0; i < 20; i++)
        {
            inner.Add(new FakeComponent("push button", $"Extra {i}", 120, 200, 10, 10));
        }

        java.Root.Find("Tief").FreshObjects = true;
        foreach (var button in await java.FindAsync("push-button"))
        {
            button.Handle.Retain(); // 23 pinned push buttons
        }

        var nodes = (await java.FindAsync("*")).Count;
        var before = java.Jab.IsSameCalls;
        Assert.Single(await java.FindAsync("push-button[name=\"Tief\"]"));
        var calls = java.Jab.IsSameCalls - before;
        Assert.True(calls <= nodes + 3, $"{calls} isSameObject calls for {nodes} nodes");
        foreach (var button in await java.FindAsync("push-button"))
        {
            button.Handle.Release();
        }

        java.AssertClean();
    }

    /// <summary>Review S17 (2): a closed window's components still live in the JVM, but its elements are stale.</summary>
    [Fact]
    public async Task Elements_of_a_closed_window_are_stale_while_the_jvm_runs()
    {
        using var java = new JavaTestFixture();
        var save = (await java.FindAsync("push-button"))[0];
        var kunde = Assert.Single(await java.FindAsync("panel[name=\"Kunde\"]"));
        java.Host.RemoveWindow(JavaTestFixture.Window); // the window is gone, the fake JVM still answers
        await Assert.ThrowsAsync<ElementStaleException>(() => java.Driver.DescribeAsync(save.Handle, Ct));
        await Assert.ThrowsAsync<ElementStaleException>(() => java.Driver.GetChildrenAsync(kunde.Handle, Ct));
        Assert.Empty(await java.FindAsync("*", Combinator.Descendant, kunde));
        java.AssertClean();
    }

    /// <summary>Review S17 (1): a context released before its search is reported (PartialResult), never a silent "no match".</summary>
    [Fact]
    public async Task Released_search_context_is_reported_as_skipped()
    {
        using var java = new JavaTestFixture();
        var kunde = Assert.Single(await java.FindAsync("panel[name=\"Kunde\"]"));
        await java.SettleAsync(); // never registered: released after the unpinned lifetime
        Assert.True(kunde.Handle.IsReleased);
        var result = await java.Driver.FindAsync(kunde, JavaTestFixture.Segment("push-button"), Combinator.Descendant, Ct);
        Assert.Empty(result.Candidates);
        Assert.Contains(result.Skipped, s => s.Contains("was released during the search", StringComparison.Ordinal));
        java.AssertClean();
    }

    /// <summary>Review S17 (6): Retain and Release of one handle racing on two threads never leave a pin behind.</summary>
    [Fact]
    public async Task Racing_retain_and_release_never_leave_a_pin()
    {
        using var java = new JavaTestFixture(o => o with { UnpinnedLifetime = TimeSpan.FromMinutes(5) });
        var target = (await java.FindAsync("push-button"))[0].Handle;
        for (var i = 0; i < 2000; i++)
        {
            var handle = new JavaHandle(java.Driver.Objects, target.Object, target.ProcessId);
            using var start = new Barrier(2);
            var retain = Task.Run(() => { start.SignalAndWait(); handle.Retain(); }, Ct);
            var release = Task.Run(() => { start.SignalAndWait(); handle.Release(); }, Ct);
            await Task.WhenAll(retain, release);
            handle.Release();
            Assert.Equal(0, java.Driver.Objects.PinnedCount);
        }

        // One-shot: a dropped handle is never pinned again.
        var once = new JavaHandle(java.Driver.Objects, target.Object, target.ProcessId);
        once.Retain();
        once.Release();
        once.Retain();
        Assert.False(once.IsPinned);
        Assert.Equal(0, java.Driver.Objects.PinnedCount);
        java.AssertClean();
    }

    [Fact]
    public async Task Hidden_components_are_offscreen_without_bounds()
    {
        using var java = new JavaTestFixture();
        var details = await java.SingleAsync("toggle-button");
        Assert.True(details.IsOffscreen);
        Assert.Null(details.Bounds);
        Assert.False((await java.SingleAsync("push-button[name=\"Tief\"]")).IsOffscreen);
        java.AssertClean();
    }

    [Fact]
    public async Task Virtual_name_is_read_on_demand_and_in_describe()
    {
        using var java = new JavaTestFixture();
        var plain = await java.SingleAsync("text");
        Assert.Null(plain.GetAttribute("vname")); // not asked for: no extra call
        var filtered = await java.SingleAsync("text[vname=\"Vorname:\"]");
        Assert.Equal("Vorname:", filtered.GetAttribute("vname"));
        var described = await java.Driver.DescribeAsync(plain.Handle, Ct);
        Assert.Equal(("Vorname:", plain.Identity), (described.GetAttribute("vname"), described.Identity));
        var requested = await java.Driver.FindAsync(java.Driver.Root, JavaTestFixture.Segment("text"), Combinator.Descendant, ["vname"], Ct);
        Assert.Equal("Vorname:", Assert.Single(requested.Candidates).GetAttribute("vname"));
        java.AssertClean();
    }

    [Fact]
    public async Task Path_runs_from_the_driver_root_through_the_window_root()
    {
        using var java = new JavaTestFixture();
        var tief = await java.SingleAsync("push-button[name=\"Tief\"]");
        var path = await java.Driver.GetPathAsync(tief.Handle, Ct);
        Assert.Equal(["#root", "frame", "page-tab-list", "page-tab", "panel", "push-button"], path.Select(n => n.Role));
        Assert.Equal(tief.Identity, path[^1].Identity);
        Assert.Equal(JavaTestFixture.Window, path[1].NativeWindow);
        var tab = Assert.Single(await java.FindAsync("page-tab[name=\"Allgemein\"]"));
        Assert.Equal(tab.Identity, path[3].Identity);
        java.AssertClean();
    }

    [Fact]
    public async Task Properties_name_tech_role_states_and_versions()
    {
        using var java = new JavaTestFixture();
        var save = (await java.FindAsync("push-button"))[0];
        var properties = (await java.Driver.GetPropertiesAsync(save.Handle, Ct)).ToDictionary(p => p.Name, p => p.Value);
        Assert.Equal("java", properties["Tech"]);
        Assert.Equal("push-button", properties["Role"]);
        Assert.Equal("Speichern", properties["Name"]);
        Assert.Equal("push button (de)", properties["LocalizedRole"]);
        Assert.Contains("showing", properties["States"], StringComparison.Ordinal);
        Assert.Equal("false", properties["IsOffscreen"]);
        Assert.Equal("120,140,60,20", properties["BoundingRectangle"]);
        Assert.Equal("component, action", properties["Interfaces"]);
        Assert.Equal("23.0.1", properties["JavaVersion"]);
        Assert.Equal("0/0", properties["Path"]);
        java.AssertClean();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // getAccessibleContextAt only knows points the mouse was at: the driver descends by rectangles itself
    public async Task Hit_test_finds_the_deepest_component_also_below_a_page_tab_header(bool atAnswersRoot)
    {
        using var java = new JavaTestFixture();
        java.Jab.AtAnswersRoot = atAnswersRoot;
        Assert.Equal("Tief", (await java.Driver.FromPointAsync(130, 275, Ct))?.GetAttribute("name"));
        Assert.Equal("Speichern", (await java.Driver.FromPointAsync(320, 145, Ct))?.GetAttribute("name"));
        Assert.Equal("Kunde", (await java.Driver.FromPointAsync(280, 220, Ct))?.GetAttribute("name"));
        Assert.Equal("frame", (await java.Driver.FromPointAsync(105, 105, Ct))?.Role);
        Assert.Null(await java.Driver.FromPointAsync(10, 10, Ct)); // no Java window there

        // The hit and the search name the same canonical object.
        var hit = await java.Driver.FromPointAsync(130, 275, Ct);
        Assert.Equal((await java.SingleAsync("push-button[name=\"Tief\"]")).Identity, hit!.Identity);
        java.AssertClean();
    }

    [Fact]
    public async Task Logical_java_coordinates_are_calibrated_against_the_window_rectangle()
    {
        // The JVM reports logical pixels (root 100,100 400×300), the window is 150,150 600×450 physical: scale 1.5.
        using var java = new JavaTestFixture(rect: new NodeBounds(150, 150, 600, 450));
        var tief = await java.SingleAsync("push-button[name=\"Tief\"]");
        Assert.Equal(new NodeBounds(180, 405, 75, 30), tief.Bounds);
        Assert.Equal(tief.Identity, (await java.Driver.FromPointAsync(200, 415, Ct))?.Identity);
        var properties = (await java.Driver.GetPropertiesAsync(tief.Handle, Ct)).ToDictionary(p => p.Name, p => p.Value);
        Assert.Equal("120,270,50,20", properties["ReportedBounds"]);
        Assert.Equal("scale 1.5", properties["Calibration"]);
        java.AssertClean();
    }

    [Theory]
    [InlineData(100, 100, 400, 300, 120, 140)] // identity
    [InlineData(101, 99, 401, 301, 120, 140)] // within 2 px: still identity
    public void Calibration_keeps_physical_pixels(int x, int y, int w, int h, int ex, int ey)
    {
        var calibration = JavaCalibration.From(new NodeBounds(100, 100, 400, 300), new NodeBounds(x, y, w, h));
        Assert.True(calibration.IsIdentity);
        Assert.Equal(new NodeBounds(ex, ey, 60, 20), calibration.ToPhysical(120, 140, 60, 20));
    }

    [Fact]
    public void Calibration_scales_around_the_window_and_rounds_outwards()
    {
        var calibration = JavaCalibration.From(new NodeBounds(67, 67, 400, 300), new NodeBounds(100, 100, 600, 450));
        Assert.Equal(1.5, calibration.Scale, 3);
        var physical = calibration.ToPhysical(67, 67, 400, 300);
        Assert.Equal(new NodeBounds(100, 100, 600, 450), physical);
        var odd = calibration.ToPhysical(70, 70, 3, 3);
        Assert.True(odd.Width >= 4 && odd.Height >= 4);
        Assert.Equal((67, 67), calibration.FromPhysical(100, 100));
    }

    [Fact]
    public async Task Attach_gives_the_entry_root_of_a_java_host_window_and_all_windows_below_the_desktop()
    {
        using var java = new JavaTestFixture();
        java.Host.AddWindow(0x10, 1, className: JavaDriver.DesktopClass, topLevel: true);
        java.Host.AddWindow(0x20, 2, className: "Notepad");
        var direct = await java.Driver.AttachAsync(new HostNode(JavaTestFixture.Window), Combinator.Child, Ct);
        Assert.Equal("frame", Assert.Single(direct.Candidates).Role);
        Assert.Single((await java.Driver.AttachAsync(new HostNode(0x10), Combinator.Descendant, Ct)).Candidates);
        Assert.Empty((await java.Driver.AttachAsync(new HostNode(0x10), Combinator.Child, Ct)).Candidates);
        Assert.Empty((await java.Driver.AttachAsync(new HostNode(0x20), Combinator.Descendant, Ct)).Candidates);
        Assert.True(java.Driver.CanAttachTo("uia"));
        Assert.False(java.Driver.CanAttachTo("cdp"));
        java.AssertClean();
    }

    [Fact]
    public async Task Removed_components_and_closed_windows_are_stale()
    {
        using var java = new JavaTestFixture();
        var save = (await java.FindAsync("push-button"))[0];
        var root = Assert.Single(await java.FindAsync("frame", Combinator.Child));
        java.Root.Find("Kunde").Children[0].Detach();
        await Assert.ThrowsAsync<ElementStaleException>(() => java.Driver.DescribeAsync(save.Handle, Ct));
        await Assert.ThrowsAsync<ElementStaleException>(() => java.Driver.GetPathAsync(save.Handle, Ct));
        Assert.Equal(["Speichern", "Tief"], (await java.FindAsync("push-button")).Select(b => b.GetAttribute("name")));

        java.Host.RemoveWindow(JavaTestFixture.Window);
        java.Jab.RemoveWindow(JavaTestFixture.Window);
        await Assert.ThrowsAsync<ElementStaleException>(() => java.Driver.DescribeAsync(root.Handle, Ct));
        Assert.Empty(await java.FindAsync("*"));
        java.AssertClean();
    }

    [Fact]
    public async Task Released_objects_make_their_handles_stale_and_pinned_ones_survive()
    {
        using var java = new JavaTestFixture();
        var buttons = await java.FindAsync("push-button");
        var kept = buttons[2].Handle;
        var dropped = buttons[0].Handle;
        kept.Retain();
        dropped.Retain();
        dropped.Release();
        await java.SettleAsync();

        Assert.True(dropped.IsReleased);
        Assert.False(kept.IsReleased);
        await Assert.ThrowsAsync<ElementStaleException>(() => java.Driver.DescribeAsync(dropped, Ct));
        Assert.Equal("Tief", (await java.Driver.DescribeAsync(kept, Ct)).GetAttribute("name"));
        Assert.Equal(1, java.Driver.Objects.PinnedCount);

        // A fresh search finds the released element as a new object with a new identity.
        var again = (await java.FindAsync("push-button"))[0];
        Assert.NotEqual(dropped.Identity, again.Identity);

        // A handle retained after its object was released stays stale (no pin on a released object).
        dropped.Retain();
        Assert.True(dropped.IsReleased);
        kept.Release();
        java.AssertClean();
    }

    [Fact]
    public async Task Pinned_objects_are_found_again_after_they_moved()
    {
        using var java = new JavaTestFixture();
        var tief = await java.SingleAsync("push-button[name=\"Tief\"]");
        tief.Handle.Retain();
        var component = java.Root.Find("Tief");
        component.Detach();
        java.Root.Find("Kunde").Add(component); // other container: other path key
        var moved = await java.SingleAsync("push-button[name=\"Tief\"]");
        Assert.Equal(tief.Identity, moved.Identity);
        var path = await java.Driver.GetPathAsync(tief.Handle, Ct);
        Assert.Equal(["#root", "frame", "panel", "push-button"], path.Select(n => n.Role));
        tief.Handle.Release();
        java.AssertClean();
    }

    private sealed class HostNode(long window) : INode
    {
        public string Tech => "uia";

        public string Role => "window";

        public string Identity => $"hwnd:{window:X}";

        public NodeBounds? Bounds => null;

        public bool IsOffscreen => false;

        public long NativeWindow => window;

        public string? GetAttribute(string key) => null;
    }
}
