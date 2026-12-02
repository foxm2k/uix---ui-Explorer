using System.Diagnostics;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Platform.Windows.Threading;
using Uix.Tests.Shared;

namespace Uix.Driver.Uia.Tests;

/// <summary>
/// S8 regression: UIA calls run on isolated workers per target process, so a hung application neither blocks a parallel
/// call to another application nor a desktop-wide <c>&gt;&gt;</c> search (ARCHITECTURE §6, invariant 3).
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class UiaWorkerLaneDesktopTests : IDisposable
{
    private static readonly TimeSpan HangDuration = TimeSpan.FromSeconds(4);

    private readonly string _eventName = $@"Local\Uix.Tests.Lanes.{Guid.NewGuid():N}";
    private readonly EventWaitHandle _hang;
    private readonly TestAppSession _wpf;
    private readonly TestAppSession _winForms;

    public UiaWorkerLaneDesktopTests()
    {
        _hang = new EventWaitHandle(false, EventResetMode.AutoReset, _eventName);
        _wpf = TestAppSession.Launch(TestAppKind.Wpf, $"--hang-event {_eventName} --hang-ms {(int)HangDuration.TotalMilliseconds}");
        _winForms = TestAppSession.Launch(TestAppKind.WinForms);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Hung_app_does_not_block_a_parallel_call_to_another_app_or_a_desktop_search()
    {
        // Long UIA timeouts: the call into the hung app really stays blocked for the whole hang.
        using var driver = new UiaDriver(UiaDriverOptions.Default with
        {
            ConnectionTimeout = TimeSpan.FromSeconds(30),
            TransactionTimeout = TimeSpan.FromSeconds(30),
            DispatcherTimeout = TimeSpan.FromSeconds(20),
        });
        var wpfButton = await LocateAsync(driver, _wpf, "ClickTargetButton");
        var okButton = await LocateAsync(driver, _winForms, "OkButton");
        Assert.NotEqual(wpfButton.Info.ProcessId, okButton.Info.ProcessId);

        _hang.Set();
        await Task.Delay(300, Ct);
        var hung = driver.GetPropertiesAsync(wpfButton.NativeElement, cancellationToken: Ct);
        await Task.Delay(200, Ct);

        // A call to the other application is served right away by its own lane.
        var sw = Stopwatch.StartNew();
        var props = await driver.GetPropertiesAsync(okButton.NativeElement, cancellationToken: Ct);
        Assert.Contains(props.Properties, p => p is { Name: "AutomationId", Value: "OkButton" });
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"call to the responsive app took {sw.Elapsed.TotalMilliseconds:0} ms");
        Assert.False(hung.IsCompleted, "the call into the hung app should still be blocked");

        // A desktop-wide ">>" search skips the hung window (PartialResult) instead of waiting for it.
        var drivers = new DriverRegistry([new UiaSelectorDriver(driver)], UiaDriver.TechName);
        var analysis = SelectorEngine.Analyze(">> button[aid=\"OkButton\"]", drivers);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        budget.CancelAfter(TimeSpan.FromSeconds(3));
        sw.Restart();
        var result = await SelectorMatcher.MatchAsync(analysis.Ast!, drivers, cancellationToken: budget.Token);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"desktop search took {sw.Elapsed.TotalMilliseconds:0} ms");
        var match = Assert.Single(result.Matches);
        Assert.Equal(okButton.IdentityKey, match.Identity);
        var warning = Assert.Single(result.Diagnostics, d => d.Code == DiagnosticCodes.PartialResult);
        Assert.Contains("Uix.TestApp.Wpf.exe", warning.Message);
        Assert.False(hung.IsCompleted, "the search must not have waited for the hung app");

        // The blocked call returns once the app recovers; its lane serves the element again.
        var properties = await hung.WaitAsync(HangDuration + TimeSpan.FromSeconds(10), Ct);
        Assert.Contains(properties.Properties, p => p is { Name: "AutomationId", Value: "ClickTargetButton" });
        Assert.Equal(0, driver.AbandonedWorkers);
    }

    [Fact]
    public async Task Elements_stay_usable_after_their_idle_lane_was_closed()
    {
        using var driver = new UiaDriver(UiaDriverOptions.Default with { LaneIdleTimeout = TimeSpan.FromHours(1) });
        var button = await LocateAsync(driver, _wpf, "ClickTargetButton");
        await driver.GetPropertiesAsync(button.NativeElement, cancellationToken: Ct);
        Assert.True(driver.ProcessLaneCount >= 1);

        var closed = new List<string>();
        driver.LaneClosed += closed.Add;
        Assert.True(driver.Workers.CleanupIdle(idleFor: TimeSpan.Zero) >= 1);
        Assert.Contains($"p{button.Info.ProcessId}", closed);

        // The element (created by the closed lane's UIA instance) works on the lane's successor.
        var fresh = await driver.DescribeAsync(button.NativeElement, cancellationToken: Ct);
        Assert.Equal("ClickTargetButton", fresh.Info.AutomationId);
        var props = await driver.GetPropertiesAsync(button.NativeElement, cancellationToken: Ct);
        Assert.Contains(props.Properties, p => p is { Name: "AutomationId", Value: "ClickTargetButton" });
    }

    public void Dispose()
    {
        _wpf.Dispose();
        _winForms.Dispose();
        _hang.Dispose();
    }

    private static async Task<LocatedElement> LocateAsync(UiaDriver driver, TestAppSession app, string automationId)
    {
        var bounds = app.BoundsOf(automationId);
        var element = await driver.ElementFromPointAsync(bounds.Center.X, bounds.Center.Y, cancellationToken: Ct);
        Assert.Equal(automationId, element?.Info.AutomationId);
        Assert.Equal(WorkerLane.ForProcess(app.ProcessId), ((UiaElementHandle)element!.NativeElement).Lane);
        return element;
    }
}
