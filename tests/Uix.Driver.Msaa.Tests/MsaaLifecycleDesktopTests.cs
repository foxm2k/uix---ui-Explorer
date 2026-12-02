using System.Diagnostics;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Platform.Windows;
using Uix.Tests.Shared;

namespace Uix.Driver.Msaa.Tests;

/// <summary>
/// S16 thread model and handle hygiene on the real desktop (ARCHITECTURE §6.4, CLAUDE.md invariants 3 and 15): hung windows fail
/// fast without blocking other processes, the watchdog abandons a hanging call, references are released only on their own STA
/// thread, lanes stay open while registered elements use them and close afterwards, stale elements are reported as such.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class MsaaLifecycleDesktopTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<MsaaNode> EntryRootAsync(MsaaDriver driver, MsaaTestApp app) =>
        Assert.IsType<MsaaNode>(Assert.Single((await driver.AttachAsync(app.Host, Combinator.Child, Ct)).Candidates));

    /// <summary>The driver returns a superset (the engine checks filters): the test picks by name itself.</summary>
    private static async Task<MsaaNode> FindOneAsync(MsaaDriver driver, INode context, string role, string name) =>
        Assert.IsType<MsaaNode>(Assert.Single(
            (await driver.FindAsync(context, MsaaTestApp.Segment(role), Combinator.Descendant, Ct)).Candidates, c => c.GetAttribute("name") == name));

    [Fact]
    public async Task References_are_released_on_their_lane_and_the_lane_closes_only_afterwards()
    {
        using var app = MsaaTestApp.Launch();
        using var driver = new MsaaDriver(new MsaaOptions { LaneIdleTimeout = TimeSpan.FromMinutes(10) });
        var root = await EntryRootAsync(driver, app);
        Assert.False(root.Handle.IsBound); // the selector engine never binds

        var children = await driver.GetChildrenAsync(root.Handle, Ct); // inspection binds the registered handle …
        foreach (var child in children)
        {
            await driver.DescribeAsync(child.Handle, Ct);
        }

        // … but only one with an object identity (IA2 uniqueID). A path identity is resolved again on every call: a bound reference
        // would keep showing the old object after another one took its place (review S16).
        Assert.False(root.Handle.IsBound);
        Assert.All(children.Where(c => !c.Handle.HasObjectIdentity), c => Assert.False(c.Handle.IsBound, c.GetAttribute("name")));
        var bound = children.Where(c => c.Handle.HasObjectIdentity).ToArray();
        Assert.Equal(["Speichern", "Rechnungen", "Übersicht"], bound.Select(c => c.GetAttribute("name")));
        var handles = bound.Select(c => c.Handle).ToArray();
        Assert.All(handles, h => Assert.True(h.IsBound));
        Assert.Equal(handles.Length, driver.Diagnostics.LiveReferences);

        // Registered elements keep their lane open (SPEC-PHASE3 §7): no idle cleanup while references are in use.
        Assert.Equal(0, driver.CleanupIdleLanes(TimeSpan.Zero));
        Assert.True(driver.HasLane(app.ProcessId));

        foreach (var handle in handles)
        {
            handle.Release(); // what the registry does on eviction, removal and clear – from any thread
        }

        await Wait.UntilAsync(() => driver.Diagnostics.LiveReferences == 0, TimeSpan.FromSeconds(5), "released on the lane");
        Assert.Equal(handles.Length, driver.Diagnostics.Released);
        Assert.Equal(1, driver.CleanupIdleLanes(TimeSpan.Zero));
        Assert.False(driver.HasLane(app.ProcessId));
        await Wait.UntilAsync(() => driver.Diagnostics.Contexts == 0, TimeSpan.FromSeconds(5), "the STA worker ended");
        Assert.Equal(0, driver.Diagnostics.WrongThreadReleases);

        // A released handle still works, but only with temporary references (it never binds again).
        var again = await driver.DescribeAsync(handles[0], Ct);
        Assert.Equal("Speichern", again.GetAttribute("name"));
        Assert.False(handles[0].IsBound);
        Assert.Equal(0, driver.Diagnostics.LiveReferences);
    }

    [Fact]
    public async Task Disposing_the_driver_releases_every_reference_on_its_own_thread()
    {
        using var app = MsaaTestApp.Launch();
        var driver = new MsaaDriver();
        var root = await EntryRootAsync(driver, app);
        foreach (var child in await driver.GetChildrenAsync(root.Handle, Ct))
        {
            await driver.DescribeAsync(child.Handle, Ct);
        }

        Assert.Equal(3, driver.Diagnostics.LiveReferences); // the three children with an IA2 uniqueID
        driver.Dispose();
        await Wait.UntilAsync(() => driver.Diagnostics.Contexts == 0 && driver.Diagnostics.LiveReferences == 0, TimeSpan.FromSeconds(5));
        Assert.Equal(0, driver.Diagnostics.WrongThreadReleases);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => driver.DescribeAsync(root.Handle, Ct));
    }

    [Fact]
    public async Task Removed_and_replaced_elements_are_stale()
    {
        using var app = MsaaTestApp.Launch();
        using var driver = new MsaaDriver();
        var root = await EntryRootAsync(driver, app);
        var save = await FindOneAsync(driver, root, "push-button", "Speichern");
        var cancel = await FindOneAsync(driver, root, "push-button", "Abbrechen");
        await driver.DescribeAsync(save.Handle, Ct);
        await driver.DescribeAsync(cancel.Handle, Ct);
        Assert.True(save.Handle.IsBound);
        Assert.False(cancel.Handle.IsBound); // a path identity never binds (review S16: it would still show "Abbrechen" below)

        app.Signal("remove");
        await Wait.UntilAsync(() => driver.GetChildrenAsync(root.Handle, Ct).GetAwaiter().GetResult().Count == 6, TimeSpan.FromSeconds(5));

        // Bound: the server answers CO_E_OBJNOTCONNECTED (and IA2 defunct) for the removed object.
        await Assert.ThrowsAsync<ElementStaleException>(() => driver.DescribeAsync(save.Handle, Ct));
        Assert.False(save.Handle.IsBound);

        // Unbound, by path: another element (the list) is now at "client/1".
        Assert.Equal($"w{app.Window:X}/client/1", cancel.Identity);
        await Assert.ThrowsAsync<ElementStaleException>(() => driver.DescribeAsync(cancel.Handle, Ct));
        await Assert.ThrowsAsync<ElementStaleException>(() => driver.GetPathAsync(cancel.Handle, Ct));
        Assert.Equal($"w{app.Window:X}/client/0", (await FindOneAsync(driver, root, "push-button", "Abbrechen")).Identity);

        // The dead binding of "Speichern" was released on the lane; the root (a path identity) was never bound.
        Assert.False(root.Handle.IsBound);
        await Wait.UntilAsync(() => Drain(driver, root) == 0, TimeSpan.FromSeconds(5));
        Assert.Equal(0, driver.Diagnostics.WrongThreadReleases);
    }

    [Fact]
    public async Task A_closed_window_makes_its_elements_stale_and_its_searches_empty()
    {
        using var app = MsaaTestApp.Launch();
        using var driver = new MsaaDriver();
        var root = await EntryRootAsync(driver, app);
        var save = await FindOneAsync(driver, root, "push-button", "Speichern");
        await driver.DescribeAsync(save.Handle, Ct);
        app.Session.Close();

        await Assert.ThrowsAsync<ElementStaleException>(() => driver.DescribeAsync(save.Handle, Ct));
        await Assert.ThrowsAsync<ElementStaleException>(() => driver.GetChildrenAsync(root.Handle, Ct));
        Assert.Empty((await driver.FindAsync(root, MsaaTestApp.Segment("*"), Combinator.Descendant, Ct)).Candidates);
        Assert.Empty((await driver.AttachAsync(app.Host, Combinator.Child, Ct)).Candidates);
    }

    [Fact]
    public async Task A_hung_window_fails_fast_and_never_blocks_other_processes()
    {
        using var app = MsaaTestApp.Launch("--hang-ms 4000");
        using var other = MsaaTestApp.Launch("--position 1240,520");
        using var driver = new MsaaDriver();
        var root = await EntryRootAsync(driver, app);
        var otherRoot = await EntryRootAsync(driver, other);

        app.Signal("hang");
        await Wait.UntilAsync(() => WindowProbe.Ping((nint)app.Window, TimeSpan.FromMilliseconds(100)) == WindowResponse.NotResponding, TimeSpan.FromSeconds(3));

        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => driver.DescribeAsync(root.Handle, Ct));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"took {sw.Elapsed}");

        sw.Restart();
        Assert.Equal(7, (await driver.GetChildrenAsync(otherRoot.Handle, Ct)).Count);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"other process took {sw.Elapsed}");

        // Entry roots of a hung window are reported as skipped (PartialResult), not as an error.
        var attached = await driver.AttachAsync(app.Host, Combinator.Child, Ct);
        Assert.Empty(attached.Candidates);
        Assert.Contains("does not respond", Assert.Single(attached.Skipped), StringComparison.Ordinal);
        var search = await driver.FindAsync(root, MsaaTestApp.Segment("push-button"), Combinator.Descendant, Ct);
        Assert.Empty(search.Candidates);
        Assert.Single(search.Skipped);
        var windows = await driver.FindAsync(driver.Root, MsaaTestApp.Segment("*"), Combinator.Child, Ct);
        Assert.Contains(windows.Candidates, c => c.NativeWindow == other.Window);
        Assert.DoesNotContain(windows.Candidates, c => c.NativeWindow == app.Window);
        Assert.Contains(windows.Skipped, s => s.Contains($"0x{app.Window:X}", StringComparison.Ordinal));

        await Wait.UntilAsync(() => WindowProbe.Ping((nint)app.Window, TimeSpan.FromMilliseconds(100)) == WindowResponse.Responsive, TimeSpan.FromSeconds(10));
        Assert.Equal("client", (await driver.DescribeAsync(root.Handle, Ct)).Role);
        Assert.Equal(0, driver.AbandonedWorkers); // the probe kept every call off the hung window
    }

    [Fact]
    public async Task The_watchdog_abandons_a_hanging_call_and_the_element_is_resolved_again_through_its_path()
    {
        using var app = MsaaTestApp.Launch("--hang-ms 3000");
        using var driver = new MsaaDriver(new MsaaOptions { CallTimeout = TimeSpan.FromSeconds(1) });
        var root = await EntryRootAsync(driver, app);
        var save = await FindOneAsync(driver, root, "push-button", "Speichern");
        await driver.DescribeAsync(save.Handle, Ct);
        Assert.Equal(1, driver.Diagnostics.LiveReferences);

        app.Signal("slow"); // the help getter blocks after WM_NULL was answered: only the watchdog can stop it
        await Task.Delay(300, Ct);
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => driver.GetPropertiesAsync(save.Handle, Ct));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed}");
        Assert.Equal(1, driver.AbandonedWorkers);

        // The abandoned worker returns when the server does, then releases its apartment's references on its own thread.
        await Wait.UntilAsync(() => driver.AbandonedWorkers == 0, TimeSpan.FromSeconds(10), "abandoned worker ended");
        await Wait.UntilAsync(() => driver.Diagnostics.LiveReferences == 0, TimeSpan.FromSeconds(5));
        Assert.Equal(0, driver.Diagnostics.WrongThreadReleases);
        Assert.False(save.Handle.IsBound);

        var again = await driver.DescribeAsync(save.Handle, Ct); // new apartment: resolved through the path, uniqueID verified
        Assert.Equal("Speichern", again.GetAttribute("name"));
        Assert.True(save.Handle.IsBound);
        Assert.Equal(1, driver.Diagnostics.LiveReferences);
    }

    /// <summary>Any call on the lane drains queued releases first; returns the references still held.</summary>
    private static long Drain(MsaaDriver driver, MsaaNode root)
    {
        try
        {
            driver.FindAsync(root, MsaaTestApp.Segment("grouping"), Combinator.Child, Ct).AsTask().GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            // only for draining
        }

        return driver.Diagnostics.LiveReferences;
    }

    /// <summary>
    /// Review S16: references keep a lane open only while their process lives. The lane of an exited process closes, its context
    /// gives the references back on its own thread, and a later release of such a handle never opens a lane again.
    /// </summary>
    [Fact]
    public async Task The_lane_of_an_exited_process_closes_despite_bound_references()
    {
        using var driver = new MsaaDriver(new MsaaOptions { LaneIdleTimeout = TimeSpan.FromMinutes(10) });
        MsaaNode save;
        int processId;
        using (var app = MsaaTestApp.Launch())
        {
            processId = app.ProcessId;
            save = await FindOneAsync(driver, await EntryRootAsync(driver, app), "push-button", "Speichern");
            await driver.DescribeAsync(save.Handle, Ct);
            Assert.True(save.Handle.IsBound);
            Assert.Equal(0, driver.CleanupIdleLanes(TimeSpan.Zero)); // alive: the reference keeps the lane
        }

        await Wait.UntilAsync(() => driver.CleanupIdleLanes(TimeSpan.Zero) >= 0 && !driver.HasLane(processId), TimeSpan.FromSeconds(5), "lane closed");
        await Wait.UntilAsync(() => driver.Diagnostics.Contexts == 0 && driver.Diagnostics.LiveReferences == 0, TimeSpan.FromSeconds(5));
        Assert.Equal(0, driver.Diagnostics.WrongThreadReleases);

        save.Handle.Release(); // what the registry does later: no lane is opened for it
        await Task.Delay(200, Ct);
        Assert.False(driver.HasLane(processId));
        Assert.Equal(0, driver.Diagnostics.Contexts);
        await Assert.ThrowsAsync<ElementStaleException>(() => driver.DescribeAsync(save.Handle, Ct));
    }
}
