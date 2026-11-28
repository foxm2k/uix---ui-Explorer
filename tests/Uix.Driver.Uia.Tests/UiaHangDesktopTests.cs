using System.Diagnostics;
using Uix.Tests.Shared;

namespace Uix.Driver.Uia.Tests;

/// <summary>
/// AK5: a hung target app yields <see cref="TimeoutException"/>, and the driver stays usable. The TestApp blocks its UI
/// thread for 4 s whenever the named event is signalled, so no input has to be sent to it.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class UiaHangDesktopTests : IDisposable
{
    private static readonly TimeSpan HangDuration = TimeSpan.FromSeconds(4);

    private readonly string _eventName = $@"Local\Uix.Tests.Hang.{Guid.NewGuid():N}";
    private readonly EventWaitHandle _hang;
    private readonly TestAppSession _app;

    public UiaHangDesktopTests()
    {
        _hang = new EventWaitHandle(false, EventResetMode.AutoReset, _eventName);
        _app = TestAppSession.Launch(TestAppKind.Wpf, $"--hang-event {_eventName} --hang-ms {(int)HangDuration.TotalMilliseconds}");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Hung_target_times_out_via_UIA_and_the_driver_stays_usable()
    {
        using var driver = new UiaDriver(UiaDriverOptions.Default with
        {
            ConnectionTimeout = TimeSpan.FromSeconds(1),
            TransactionTimeout = TimeSpan.FromSeconds(1),
            DispatcherTimeout = TimeSpan.FromSeconds(6),
        });
        var button = await LocateButtonAsync(driver);

        await FreezeAppAsync();
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => driver.GetPropertiesAsync(button.NativeElement, cancellationToken: Ct));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3.5), $"timeout took {sw.Elapsed.TotalSeconds:0.0}s");

        // Other targets still answer while the app hangs.
        sw.Restart();
        Assert.NotNull(await driver.GetRootAsync(cancellationToken: Ct));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"root took {sw.Elapsed.TotalSeconds:0.0}s");

        // UIA's own timeout fired; the watchdog did not have to give up a worker.
        Assert.Equal(0, driver.AbandonedWorkers);

        // Once the app recovers, the very same element works again.
        await RecoveredAsync(driver, button);
    }

    [Fact]
    public async Task Watchdog_abandons_a_worker_stuck_in_a_hung_target()
    {
        using var driver = new UiaDriver(UiaDriverOptions.Default with
        {
            ConnectionTimeout = TimeSpan.FromSeconds(30),
            TransactionTimeout = TimeSpan.FromSeconds(30),
            DispatcherTimeout = TimeSpan.FromMilliseconds(500),
        });
        var abandoned = 0;
        driver.WorkerAbandoned += _ => Interlocked.Increment(ref abandoned);
        var button = await LocateButtonAsync(driver);

        await FreezeAppAsync();
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => driver.GetPropertiesAsync(button.NativeElement, cancellationToken: Ct));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"watchdog took {sw.Elapsed.TotalSeconds:0.0}s");
        Assert.Equal(1, Volatile.Read(ref abandoned));
        Assert.Equal(1, driver.AbandonedWorkers);

        // A fresh worker serves the next call right away.
        sw.Restart();
        Assert.NotNull(await driver.GetRootAsync(cancellationToken: Ct));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"root took {sw.Elapsed.TotalSeconds:0.0}s");

        // The stuck worker returns once the app recovers and is then retired.
        await Wait.UntilAsync(() => driver.AbandonedWorkers == 0, HangDuration + TimeSpan.FromSeconds(6), "the abandoned worker should exit");
        await RecoveredAsync(driver, button);
    }

    public void Dispose()
    {
        _app.Dispose();
        _hang.Dispose();
    }

    private async Task<LocatedElement> LocateButtonAsync(UiaDriver driver)
    {
        var bounds = _app.BoundsOf("ClickTargetButton");
        var button = await driver.ElementFromPointAsync(bounds.Center.X, bounds.Center.Y, cancellationToken: Ct);
        Assert.Equal("ClickTargetButton", button?.Info.AutomationId);
        return button!;
    }

    private async Task FreezeAppAsync()
    {
        _hang.Set();
        await Task.Delay(300, Ct); // let the dispatcher pick up the freeze
    }

    private static async Task RecoveredAsync(UiaDriver driver, LocatedElement button)
    {
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var fresh = await driver.DescribeAsync(button.NativeElement, TimeSpan.FromSeconds(3), Ct);
                Assert.Equal("ClickTargetButton", fresh.Info.AutomationId);
                return;
            }
            catch (TimeoutException) when (deadline.Elapsed < HangDuration + TimeSpan.FromSeconds(6))
            {
                await Task.Delay(200, Ct);
            }
        }
    }
}
