using System.Collections.Concurrent;
using System.Diagnostics;
using Uix.Client;
using Uix.Daemon.Tests.Fakes;
using Uix.Daemon.Windows;
using Uix.Driver.Uia;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary>
/// <c>tree.watch</c> against the real UIA driver and the live TestApps (S24): AK-E1 (changes in ≤ 500 ms, silence without a change,
/// polling for Win32), AK-E2 (event storm), AK-E3 (handlers removed; a hung app blocks neither other watches nor other requests).
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class TreeWatchDesktopTests : IAsyncDisposable
{
    private readonly string _pipe = $"uix.test.{Guid.NewGuid():N}";
    private readonly UiaDriver _driver = new();
    private readonly DaemonServer _server;
    private readonly Task _run;
    private readonly List<IDisposable> _apps = [];

    public TreeWatchDesktopTests()
    {
        _server = new DaemonServer(
            new DaemonServerOptions(_pipe, "9.9.9-test", DaemonHost.Capabilities), new FakePickerPlatform(),
            new UiaElementService(_driver, new ElementRegistry()));
        _run = _server.RunAsync(CancellationToken.None);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        _server.RequestShutdown();
        await _run.WaitAsync(TimeSpan.FromSeconds(10));
        foreach (var app in _apps)
        {
            app.Dispose();
        }

        _driver.Dispose();
    }

    [Fact]
    public async Task Structure_changes_arrive_within_500_ms_and_events_without_a_change_stay_silent()
    {
        var app = Own(LiveTestApp.Launch());
        await using var client = await ConnectAsync();
        var changes = Collect(client);
        var list = await FindAsync(client, """window[name="Uix Live TestApp"] >> list[aid="LiveList"]""");
        Assert.Null((await client.TreeWatchAsync(new TreeWatchParams { Add = [list] }, Ct)).Rejected);
        Assert.Equal(1, _driver.WatchRegistrations);

        foreach (var command in new[] { "add Eintrag 4", "remove Eintrag 2", "rename Eintrag 1|Erster Eintrag" })
        {
            changes.Clear();
            var sw = Stopwatch.StartNew();
            await app.CommandAsync(command);
            await Wait.UntilAsync(() => changes.Any(c => c is { Kind: TreeChangeKind.Children } && c.ElementId == list), TimeSpan.FromSeconds(3), command);
            Assert.True(sw.ElapsedMilliseconds <= 500, $"'{command}' took {sw.ElapsedMilliseconds} ms (AK-E1: ≤ 500 ms)");
        }

        var children = await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = list }, Ct);
        Assert.Equal(["Erster Eintrag", "Eintrag 3", "Eintrag 4"], children.Nodes.Select(n => n.Name));

        // Events without an end change (renamed and back) and changes outside the watched list: no notification.
        await Task.Delay(600, Ct);
        changes.Clear();
        await app.CommandAsync("blink Eintrag 3");
        await app.CommandAsync("label Status: anders");
        await Task.Delay(1200, Ct);
        Assert.Empty(changes);
    }

    [Fact]
    public async Task Win32_lists_without_events_are_polled()
    {
        var app = Own(LiveTestApp.Launch(TestAppKind.WinForms));
        await using var client = await ConnectAsync();
        var changes = Collect(client);
        var list = await FindAsync(client, """window[name="Uix Live WinForms"] >> list[aid="LiveList"]""");
        await client.TreeWatchAsync(new TreeWatchParams { Add = [list] }, Ct);
        Assert.Equal(0, _driver.WatchRegistrations); // WinForms behind UIA's MSAA proxy raises no structure events (P-E1)

        await app.CommandAsync("add Eintrag 4");
        await Wait.UntilAsync(() => changes.Any(c => c.ElementId == list && c.Kind == TreeChangeKind.Children), TimeSpan.FromSeconds(3), "polled change");
    }

    [Fact]
    public async Task An_event_storm_is_throttled_with_resync_and_the_daemon_stays_responsive()
    {
        var app = Own(LiveTestApp.Launch());
        var other = Own(LiveTestApp.Launch(TestAppKind.WinForms));
        await using var client = await ConnectAsync();
        var notifications = new ConcurrentQueue<(long At, TreeChangedNotification Notification)>();
        var clock = Stopwatch.StartNew();
        client.TreeChanged += n => notifications.Enqueue((clock.ElapsedMilliseconds, n));
        var list = await FindAsync(client, """window[name="Uix Live TestApp"] >> list[aid="LiveList"]""");
        await client.TreeWatchAsync(new TreeWatchParams { Add = [list] }, Ct);

        var start = clock.ElapsedMilliseconds;
        await app.CommandAsync("storm 4000");

        // Meanwhile hit tests into another application stay fast (the picker's hot path, overlay update p95 ≤ 50 ms).
        var target = other.Window.BoundingRectangle;
        var latencies = new List<double>();
        while (clock.ElapsedMilliseconds - start < 3500)
        {
            var sw = Stopwatch.StartNew();
            await client.ElementFromPointAsync(target.X + (target.Width / 2), target.Y + (target.Height / 2), Ct);
            latencies.Add(sw.Elapsed.TotalMilliseconds);
            await Task.Delay(20, Ct);
        }

        await app.WaitForLineAsync("done storm", TimeSpan.FromSeconds(10));
        var end = clock.ElapsedMilliseconds;
        await Task.Delay(500, Ct);

        Assert.True(_server.Watches.Storms >= 1, "storm mode was not entered");
        var during = notifications.Where(n => n.At >= start && n.At <= end + 500).ToArray();
        Assert.Contains(during, n => n.Notification.Resync == true);
        var seconds = (end + 500 - start) / 1000.0;
        Assert.True(during.Length <= Math.Ceiling(seconds * 2) + 1, $"{during.Length} notifications in {seconds:0.0} s (AK-E2: ≤ 2/s)");
        latencies.Sort();
        var p95 = latencies[(int)Math.Ceiling(latencies.Count * 0.95) - 1];
        Assert.True(p95 <= 50, $"hit test p95 {p95:0} ms during the storm (n={latencies.Count})");

        // Afterwards the handlers come back and changes are reported again.
        await Wait.UntilAsync(() => _server.Watches.SubscriptionCount == 1, TimeSpan.FromSeconds(6), "subscribed again");
        notifications.Clear();
        await app.CommandAsync("add Danach");
        await Wait.UntilAsync(() => notifications.Any(n => n.Notification.Changes.Any(c => c.ElementId == list)), TimeSpan.FromSeconds(3), "change after the storm");
    }

    [Fact]
    public async Task Unwatch_and_disconnect_remove_every_handler()
    {
        Own(LiveTestApp.Launch());
        await using (var client = await ConnectAsync())
        {
            var list = await FindAsync(client, """window[name="Uix Live TestApp"] >> list[aid="LiveList"]""");
            var window = await FindAsync(client, """window[name="Uix Live TestApp"]""");
            await client.TreeWatchAsync(new TreeWatchParams { Add = [list, window] }, Ct);
            Assert.Equal(2, _driver.WatchRegistrations);
            await client.TreeUnwatchAsync(Ct);
            Assert.Equal(0, _driver.WatchRegistrations);

            await client.TreeWatchAsync(new TreeWatchParams { Add = [list, window] }, Ct);
            Assert.Equal(2, _driver.WatchRegistrations);
        }

        await Wait.UntilAsync(() => _driver.WatchRegistrations == 0, TimeSpan.FromSeconds(5), "handlers removed after disconnect");
    }

    [Fact]
    public async Task A_hung_app_blocks_neither_other_watches_nor_other_requests()
    {
        var hangEvent = $"uix.test.hang.{Guid.NewGuid():N}";
        var hung = Own(LiveTestApp.Launch(extraArguments: $"--hang-event {hangEvent} --hang-ms 9000 --title \"Uix Live Hung\""));
        var healthy = Own(LiveTestApp.Launch(extraArguments: "--position 560,140 --title \"Uix Live Healthy\""));
        await using var client = await ConnectAsync();
        var changes = Collect(client);
        var hungList = await FindAsync(client, """window[name="Uix Live Hung"] >> list[aid="LiveList"]""");
        var healthyList = await FindAsync(client, """window[name="Uix Live Healthy"] >> list[aid="LiveList"]""");
        var hungWindow = await FindAsync(client, """window[name="Uix Live Hung"]""");
        await client.TreeWatchAsync(new TreeWatchParams { Add = [hungList, healthyList] }, Ct);

        // The hung app gets a change (its diff will hang), then freezes for 9 s.
        await hung.CommandAsync("add Vor dem Hänger");
        using (var signal = EventWaitHandle.OpenExisting(hangEvent))
        {
            signal.Set();
        }

        await Task.Delay(300, Ct);

        // A watch on the hung app's window returns within the call budget (it is polled until the app answers) and leaves no handlers.
        await using var other = await ConnectAsync();
        var lateWatch = other.TreeWatchAsync(new TreeWatchParams { Add = [hungWindow] }, Ct);
        changes.Clear();
        var sw = Stopwatch.StartNew();
        await healthy.CommandAsync("add Trotzdem");
        await Wait.UntilAsync(() => changes.Any(c => c.ElementId == healthyList), TimeSpan.FromSeconds(4), "change of the healthy app");

        // UIA delivers all events of the daemon one after another: while the hung app stalls them, the probe switches to polling.
        Assert.True(sw.ElapsedMilliseconds <= 2000, $"the healthy app's change took {sw.ElapsedMilliseconds} ms");
        Assert.True(_server.Watches.EventsDegraded);

        sw.Restart();
        await client.TreeRootsAsync(cancellationToken: Ct);
        Assert.True(sw.ElapsedMilliseconds <= 1000, $"tree.roots took {sw.ElapsedMilliseconds} ms");

        await lateWatch;
        await other.TreeUnwatchAsync(Ct);
        sw.Restart();
        await client.TreeUnwatchAsync(Ct);
        Assert.True(sw.ElapsedMilliseconds <= 3000, $"tree.unwatch took {sw.ElapsedMilliseconds} ms");
        await Wait.UntilAsync(() => _driver.WatchRegistrations == 0, TimeSpan.FromSeconds(15), "handlers removed once the app answers again");
    }

    private T Own<T>(T app)
        where T : IDisposable
    {
        _apps.Add(app);
        return app;
    }

    private static ConcurrentQueue<TreeChange> Collect(UixClient client)
    {
        var changes = new ConcurrentQueue<TreeChange>();
        client.TreeChanged += n =>
        {
            foreach (var change in n.Changes)
            {
                changes.Enqueue(change);
            }
        };
        return changes;
    }

    private static async Task<string> FindAsync(UixClient client, string selector)
    {
        var result = await client.SelectorValidateAsync(new SelectorValidateParams { Text = selector, TimeoutMs = 5000 }, Ct);
        return Assert.Single(result.Matches).ElementId;
    }

    private Task<UixClient> ConnectAsync() =>
        UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "watch-desktop", PipeName = _pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) },
            Ct);
}
