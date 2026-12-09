using System.Diagnostics;
using Microsoft.Win32;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Platform.Windows;
using Uix.Tests.Shared;
using Uix.Tests.Shared.Sap;

namespace Uix.Driver.Sap.Tests;

/// <summary>
/// AK-S2 (S30a): the real driver (raw <c>IDispatch</c>, ROT, STA lanes) against the SAP-like test COM app in another process – no SAP,
/// no registry, no input.
/// </summary>
[Collection(DesktopCollection.Name)]
[Trait("Category", "Desktop")]
public sealed class SapAppDesktopTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_engine_is_found_in_the_rot_and_read_on_an_sta_lane()
    {
        using var app = await SapTestApp.LaunchAsync();
        using var setup = Setup.For(app);
        var roots = await setup.Driver.GetEntryRootsAsync(setup.Hwnd, Ct);
        var main = Assert.Single(roots);
        Assert.Equal("main-window", main.Role);
        Assert.Equal(setup.Hwnd, main.NativeWindow);

        var user = (SapNode)Assert.Single(await setup.MatchAsync("sap::text-field[name=\"UIX-USER\"]"));
        Assert.Equal("alice", user.GetAttribute("text"));
        Assert.Equal("Uix.TestApp.Sap.exe", user.GetAttribute("process"));
        AssertClose(await app.RectAsync("wnd[0]/usr/txtUIX-USER"), user.Bounds!.Value);
        Assert.True(setup.Driver.HasLane(app.ProcessId));
        Assert.True(await app.CallsAsync() > 0);

        var properties = await setup.Driver.GetPropertiesAsync(user.Handle, Ct);
        Assert.Contains(properties, p => p.Name == "Program" && p.Value == SapFakeWorld.MainProgram);
        Assert.Empty(await app.ViolationsAsync());

        setup.Driver.Dispose();
        Assert.Equal(0, setup.Driver.Diagnostics.Contexts);
        Assert.Equal(0, setup.Driver.Diagnostics.WrongThread);
    }

    [Fact]
    public async Task Logical_sap_coordinates_are_calibrated_against_the_window()
    {
        using var app = await SapTestApp.LaunchAsync(coordinateScale: 1.5);
        using var setup = Setup.For(app);
        foreach (var id in new[] { "wnd[0]/usr/txtUIX-USER", "wnd[0]/usr/btnUIX-SAVE", "wnd[0]/sbar" })
        {
            var node = (SapNode)Assert.Single(await setup.MatchAsync($"sap::*[id=\"{id}\"]"));
            AssertClose(await app.RectAsync(id), node.Bounds!.Value);
        }

        var save = await app.RectAsync("wnd[0]/usr/btnUIX-SAVE");
        var hit = await setup.Driver.FromPointAsync(save.X + (save.Width / 2), save.Y + (save.Height / 2), Ct);
        if (hit is null && WindowProbe.ProcessIdAt(save.X + (save.Width / 2), save.Y + (save.Height / 2)) != app.ProcessId)
        {
            Assert.Skip("Another window covers the SAP TestApp.");
        }

        Assert.Equal("wnd[0]/usr/btnUIX-SAVE", hit?.Handle.Id);
    }

    [Fact]
    public async Task Hit_tests_stay_within_the_budget()
    {
        using var app = await SapTestApp.LaunchAsync();
        using var setup = Setup.For(app);
        var cell = await app.RectAsync("wnd[0]/usr/tabsUIX-TABS/tabpTAB1/ssubSUB1/txtUIX-NOTE");
        var (x, y) = (cell.X + 5, cell.Y + 5);
        if (WindowProbe.ProcessIdAt(x, y) != app.ProcessId)
        {
            Assert.Skip("Another window covers the SAP TestApp.");
        }

        await setup.Driver.FromPointAsync(x, y, Ct); // warm-up: lane, engine, DISPIDs
        var times = new List<double>();
        for (var i = 0; i < 20; i++)
        {
            var watch = Stopwatch.StartNew();
            var hit = await setup.Driver.FromPointAsync(x, y, Ct);
            times.Add(watch.Elapsed.TotalMilliseconds);
            Assert.Equal("wnd[0]/usr/tabsUIX-TABS/tabpTAB1/ssubSUB1/txtUIX-NOTE", hit?.Handle.Id);
        }

        times.Sort();
        Assert.True(times[18] <= 100, $"hit test p95 {times[18]:F1} ms (SPEC-PHASE6 §15)");
    }

    [Fact]
    public async Task A_hung_sap_app_times_out_alone()
    {
        using var hung = await SapTestApp.LaunchAsync();
        using var healthy = await SapTestApp.LaunchAsync(position: "200,200");
        using var setup = Setup.For(hung, healthy); // one engine per process in the ROT
        var user = (SapNode)Assert.Single(await setup.MatchAsync("sap::text-field[name=\"UIX-USER\"]"));
        var other = Setup.HwndOf(healthy);

        // Each lane finds its engine once (ROT: GetObject of every SAP entry, which would wait for a hung one) and keeps it.
        Assert.Single(await setup.Driver.GetEntryRootsAsync(other, Ct));
        await hung.CommandAsync("hang 4000");
        var watch = Stopwatch.StartNew();
        var timeout = await Assert.ThrowsAnyAsync<TimeoutException>(() => setup.Driver.DescribeAsync(user.Handle, Ct));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"timeout took {watch.Elapsed}: {timeout.Message}");

        // Another SAP process (own lane) answers meanwhile, and a desktop-wide search names the hung window as skipped.
        var otherRoot = Assert.Single(await setup.Driver.GetEntryRootsAsync(other, Ct));
        Assert.Equal("main-window", otherRoot.Role);
        var all = await setup.Driver.FindAsync(setup.Driver.Root, SelectorParser.Parse("sap::text-field").Ast!.Steps[0].Segment, Combinator.Descendant, Ct);
        Assert.True(all.Skipped.Any(s => s.Contains("does not respond", StringComparison.Ordinal)),
            $"after {watch.Elapsed}, skipped: {string.Join(" | ", all.Skipped)}; candidates of {string.Join(",", all.Candidates.Select(c => ((SapNode)c).Handle.ProcessId).Distinct())}, hung {hung.ProcessId}");
        Assert.Contains(all.Candidates, c => ((SapNode)c).Handle.ProcessId == healthy.ProcessId);
        Assert.DoesNotContain(all.Candidates, c => ((SapNode)c).Handle.ProcessId == hung.ProcessId);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"the healthy app waited for the hung one ({watch.Elapsed})");

        await Task.Delay(4500, Ct);
        Assert.Equal("alice", (await setup.Driver.DescribeAsync(user.Handle, Ct)).GetAttribute("text"));
    }

    [Fact]
    public async Task A_busy_session_is_skipped_without_reading_it()
    {
        using var app = await SapTestApp.LaunchAsync();
        using var setup = Setup.For(app);
        var user = (SapNode)Assert.Single(await setup.MatchAsync("sap::text-field[name=\"UIX-USER\"]"));
        await app.CommandAsync("busy on");

        var result = await setup.MatchFullAsync("sap::text-field");
        Assert.Empty(result.Matches);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.PartialResult && d.Message.Contains("busy", StringComparison.Ordinal));
        await Assert.ThrowsAsync<SapBusyException>(() => setup.Driver.DescribeAsync(user.Handle, Ct));

        await app.CommandAsync("busy off");
        Assert.Single(await setup.MatchAsync("sap::text-field[name=\"UIX-USER\"]"));
        Assert.Empty(await app.ViolationsAsync());
    }

    [Fact]
    public async Task Modal_windows_screens_and_a_closed_app()
    {
        using var app = await SapTestApp.LaunchAsync();
        using var setup = Setup.For(app);
        await app.CommandAsync("modal open");
        var modal = (long)WindowProbe.TopLevelWindows()
            .First(w => w.ProcessId == app.ProcessId && w.Handle != setup.Hwnd && WindowProbe.Describe(w.Handle)?.ClassName == SapOptions.TestWindowClass).Handle;
        var modalRoot = Assert.Single(await setup.Driver.GetEntryRootsAsync(modal, Ct));
        Assert.Equal("modal-window", modalRoot.Role);
        var children = await setup.Driver.GetChildrenAsync(modalRoot.Handle, Ct);
        Assert.Contains(children, c => c.Role == "toolbar");
        var buttons = await setup.Driver.FindAsync(modalRoot, SelectorParser.Parse("sap::button").Ast!.Steps[0].Segment, Combinator.Descendant, Ct);
        Assert.Equal(["Yes", "No"], buttons.Candidates.Select(b => b.GetAttribute("text")));
        AssertClose(await app.RectAsync("wnd[1]/tbar[0]/btn[0]"), buttons.Candidates[0].Bounds!.Value);

        await app.CommandAsync("modal close");
        await Assert.ThrowsAsync<ElementStaleException>(() => setup.Driver.DescribeAsync(((SapNode)buttons.Candidates[0]).Handle, Ct));

        var user = (SapNode)Assert.Single(await setup.MatchAsync("sap::text-field[name=\"UIX-USER\"]"));
        await app.CommandAsync("screen 200");
        await Assert.ThrowsAsync<ElementStaleException>(() => setup.Driver.DescribeAsync(user.Handle, Ct));
        Assert.Equal("bob", Assert.Single(await setup.MatchAsync("sap::text-field[name=\"UIX-USER\"]")).GetAttribute("text"));

        app.Dispose(); // SAP GUI closed: stale, never a hang
        var watch = Stopwatch.StartNew();
        await Assert.ThrowsAsync<ElementStaleException>(() => setup.Driver.DescribeAsync(user.Handle with { Screen = 200 }, Ct));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task Grids_and_the_password_field_are_read_safely_across_processes()
    {
        using var app = await SapTestApp.LaunchAsync();
        using var setup = Setup.For(app);
        var cells = await setup.MatchAsync("sap::grid-view >> sap::cell[column=\"MAKTX\"]");
        Assert.Equal(10, cells.Count);
        Assert.Equal("Grid row 9", cells[9].GetAttribute("text"));
        var password = (SapNode)Assert.Single(await setup.MatchAsync("sap::password-field"));
        Assert.Null(password.GetAttribute("text"));
        var subtree = await setup.Driver.GetSubtreeAsync(password.Handle with { Id = "wnd[0]", Kind = SapHandleKind.Component }, true, 5000, Ct);
        Assert.False(subtree.Incomplete);
        Assert.DoesNotContain(SapDriverTests.Flatten(subtree.Root), n => n.Node.Info?.Text == SapFakeWorld.Secret);
        Assert.Empty(await app.ViolationsAsync());
    }

    [Fact]
    public async Task The_test_app_registers_nothing_in_the_registry()
    {
        var before = ClassesSnapshot();
        using (var app = await SapTestApp.LaunchAsync())
        {
            using var setup = Setup.For(app);
            Assert.Single(await setup.MatchAsync("sap::okcode-field"));
            Assert.Null(Registry.ClassesRoot.OpenSubKey(app.RotName));
        }

        Assert.Equal(before, ClassesSnapshot());

        static int ClassesSnapshot()
        {
            using var classes = Registry.CurrentUser.OpenSubKey(@"Software\Classes");
            using var clsid = Registry.CurrentUser.OpenSubKey(@"Software\Classes\CLSID");
            return (classes?.SubKeyCount ?? 0) * 100_000 + (clsid?.SubKeyCount ?? 0);
        }
    }

    private static void AssertClose(NodeBounds expected, NodeBounds actual, int tolerance = 2)
    {
        Assert.True(
            Math.Abs(expected.X - actual.X) <= tolerance && Math.Abs(expected.Y - actual.Y) <= tolerance &&
            Math.Abs(expected.Width - actual.Width) <= tolerance && Math.Abs(expected.Height - actual.Height) <= tolerance,
            $"expected {expected}, got {actual}");
    }

    /// <summary>The real driver in the test profile of one app, and a UIA-like host window over its HWND for selectors.</summary>
    private sealed class Setup : IDisposable
    {
        private Setup(SapTestApp app, SapTestApp[] others)
        {
            Hwnd = HwndOf(app);
            Driver = new SapDriver(SapOptions.ForTestApp(app.RotName) with
            {
                RotNames = [app.RotName, .. others.Select(o => o.RotName)],
                StatusCacheTime = TimeSpan.Zero,
            });
            var window = new FakeNode("window", ("name", app.Title)).Hwnd(Hwnd);
            Drivers = new DriverRegistry([new FakeDriver(new FakeNode("pane", ("name", "Desktop 1")).Add(window)), Driver], "uia");
        }

        public long Hwnd { get; }

        public SapDriver Driver { get; }

        public DriverRegistry Drivers { get; }

        public static Setup For(SapTestApp app, params SapTestApp[] others) => new(app, others);

        public static long HwndOf(SapTestApp app)
        {
            for (var i = 0; i < 50; i++)
            {
                var window = WindowProbe.TopLevelWindows().FirstOrDefault(w => w.ProcessId == app.ProcessId && WindowProbe.Describe(w.Handle)?.ClassName == SapOptions.TestWindowClass);
                if (window.Handle != 0)
                {
                    return window.Handle;
                }

                Thread.Sleep(100);
            }

            throw new InvalidOperationException("The SAP TestApp window was not found.");
        }

        public async Task<IReadOnlyList<INode>> MatchAsync(string sapPart) => (await MatchFullAsync(sapPart)).Matches;

        public async Task<MatchResult> MatchFullAsync(string sapPart)
        {
            var analysis = SelectorEngine.Analyze("window >> " + sapPart, Drivers);
            Assert.True(analysis.Ok, string.Join("; ", analysis.Diagnostics.Select(d => $"{d.Code}: {d.Message}")));
            return await SelectorMatcher.MatchAsync(analysis.Ast!, Drivers, MatchOptions.Default, Ct);
        }

        public void Dispose() => Driver.Dispose();
    }
}
