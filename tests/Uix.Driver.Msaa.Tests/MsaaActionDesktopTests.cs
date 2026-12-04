using System.Diagnostics;
using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Driver.Msaa.Actions;
using Uix.Platform.Windows;
using Uix.Tests.Shared;

namespace Uix.Driver.Msaa.Tests;

/// <summary>
/// S21b: MSAA actions in-process against the MSAA TestApp (<c>--actions</c>), for the lane cases the daemon tests cannot force: a hung
/// window fails fast with <c>Timeout</c> before anything is sent, a closed app is <c>ElementStale</c>, a late return frees the lane
/// for a fresh worker whose references are released on their own thread.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class MsaaActionDesktopTests : IDisposable
{
    private readonly string _log = Path.Combine(Path.GetTempPath(), $"uix-msaa-action-{Guid.NewGuid():N}.log");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_hung_window_fails_fast_with_a_timeout_and_nothing_is_sent()
    {
        using var app = MsaaTestApp.Launch($"--actions --action-log \"{_log}\" --hang-ms 3000");
        using var driver = new MsaaDriver();
        var button = await ButtonAsync(driver, app, "Ausführen");
        var executor = new MsaaActionExecutor(driver);

        app.Signal("hang");
        await Wait.UntilAsync(() => WindowProbe.Ping((nint)app.Window, TimeSpan.FromMilliseconds(100)) == WindowResponse.NotResponding, TimeSpan.FromSeconds(3));
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(async () => await executor.ExecuteAsync(button, Click, Plan, Ct));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"took {sw.Elapsed}");
        Assert.Equal(0, driver.AbandonedWorkers);

        await Wait.UntilAsync(() => WindowProbe.Ping((nint)app.Window, TimeSpan.FromMilliseconds(100)) == WindowResponse.Responsive, TimeSpan.FromSeconds(10));
        var result = await executor.ExecuteAsync(button, Click, Plan, Ct);
        Assert.False(result.Dispatched);
        await Wait.UntilAsync(() => Lines().Contains("click Ausführen"), TimeSpan.FromSeconds(5));
        Assert.Single(Lines(), l => l == "click Ausführen");
    }

    [Fact]
    public async Task A_closed_app_is_stale()
    {
        var app = MsaaTestApp.Launch($"--actions --action-log \"{_log}\"");
        using var driver = new MsaaDriver();
        MsaaNode button;
        try
        {
            button = await ButtonAsync(driver, app, "Ausführen");
        }
        finally
        {
            app.Dispose();
        }

        await Assert.ThrowsAsync<ElementStaleException>(async () => await new MsaaActionExecutor(driver).ExecuteAsync(button, Click, Plan, Ct));
    }

    /// <summary>
    /// A default action whose handler blocks the UI thread without pumping ("Blockieren"): oleacc's own marshaling returns only after
    /// ~3 s, so the 1-s guard reports <c>dispatched</c> + <c>TargetBusy</c>, hands the lane to a fresh worker, and the old worker ends
    /// (and disposes its context on its own thread) once the call returned. Meanwhile the hung window fails fast with <c>Timeout</c>.
    /// </summary>
    [Fact]
    public async Task A_late_return_is_dispatched_and_the_old_worker_ends_after_returning()
    {
        using var app = MsaaTestApp.Launch($"--actions --action-log \"{_log}\" --dialog-autoclose-ms 4000");
        using var driver = new MsaaDriver();
        var block = await ButtonAsync(driver, app, "Blockieren");
        var run = await ButtonAsync(driver, app, "Ausführen");
        var executor = new MsaaActionExecutor(driver);
        var references = driver.Diagnostics.LiveReferences;

        var watch = Stopwatch.StartNew();
        var result = await executor.ExecuteAsync(block, Click, Plan, Ct);
        Assert.True(result.Dispatched, $"{watch.ElapsedMilliseconds} ms, log {string.Join("|", Lines())}");
        Assert.Equal([MsaaActionExecutor.TargetBusy], result.Warnings);
        Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(900), TimeSpan.FromSeconds(2.5));
        Assert.Equal(1, driver.AbandonedWorkers);

        // The UI thread still sleeps: the next action fails fast (WM_NULL probe), nothing is sent.
        watch.Restart();
        await Assert.ThrowsAsync<TimeoutException>(async () => await executor.ExecuteAsync(run, Click, Plan, Ct));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"took {watch.Elapsed}");

        await Wait.UntilAsync(() => driver.AbandonedWorkers == 0, TimeSpan.FromSeconds(8), "the old worker ends after the call returned");
        await Wait.UntilAsync(() => Lines().Contains("block end"), TimeSpan.FromSeconds(8));
        await Wait.UntilAsync(() => WindowProbe.Ping((nint)app.Window, TimeSpan.FromMilliseconds(100)) == WindowResponse.Responsive, TimeSpan.FromSeconds(5));
        Assert.False((await executor.ExecuteAsync(run, Click, Plan, Ct)).Dispatched);
        await Wait.UntilAsync(() => Lines().Contains("click Ausführen"), TimeSpan.FromSeconds(5));
        Assert.Single(Lines(), l => l == "click Ausführen");

        // Invariant 15: the old worker released its references on its own thread; nothing is left over.
        Assert.Equal(references, driver.Diagnostics.LiveReferences);
        Assert.Equal(0, driver.Diagnostics.WrongThreadReleases);
    }

    /// <summary>
    /// Review S21b (1): reading action state (every waiter poll), values and the hit test of <c>receivesEvents</c> never bind a COM
    /// reference – the handles are not in the element registry, nobody would release them, and the lane would stay alive.
    /// </summary>
    [Fact]
    public async Task Action_state_reads_on_an_ia2_element_bind_no_references()
    {
        using var app = MsaaTestApp.Launch();
        using var driver = new MsaaDriver();
        var save = await ButtonAsync(driver, app, "Speichern"); // IA2 uniqueID: would be bound by the inspection paths
        Assert.False(save.Handle.IsBound);
        var actionable = new MsaaActionableDriver(driver);
        var executor = new MsaaActionExecutor(driver);
        var before = driver.Diagnostics.LiveReferences;
        for (var i = 0; i < 5; i++)
        {
            var state = await actionable.ReadStateAsync(save, Click, Ct);
            Assert.NotNull(state.Bounds);
            var b = state.Bounds!.Value;
            await actionable.ReceivesEventsAsync(save, state, new ActionPoint(b.X + (b.Width / 2), b.Y + (b.Height / 2)), ActionMode.Hardware, Ct);
            await executor.ReadValueAsync(save, Ct);
        }

        Assert.Equal(before, driver.Diagnostics.LiveReferences);
        Assert.False(save.Handle.IsBound);
        Assert.Equal(0, driver.Diagnostics.WrongThreadReleases);
    }

    public void Dispose()
    {
        try
        {
            File.Delete(_log);
        }
        catch (IOException)
        {
        }
    }

    private static ActionRequest Click => new() { Kind = ActionKind.Click };

    private static ActionPlan Plan => new(ActionMode.Semantic, MsaaActionableDriver.DoDefaultAction);

    private IReadOnlyList<string> Lines()
    {
        try
        {
            using var stream = new FileStream(_log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        }
        catch (IOException)
        {
            return [];
        }
    }

    private static async Task<MsaaNode> ButtonAsync(MsaaDriver driver, MsaaTestApp app, string name)
    {
        var root = Assert.IsType<MsaaNode>(Assert.Single((await driver.AttachAsync(app.Host, Combinator.Child, Ct)).Candidates));
        return Assert.IsType<MsaaNode>(Assert.Single(
            (await driver.FindAsync(root, MsaaTestApp.Segment("push-button"), Combinator.Descendant, Ct)).Candidates, c => c.GetAttribute("name") == name));
    }
}
