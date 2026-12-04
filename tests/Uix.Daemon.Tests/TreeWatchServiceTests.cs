using Uix.Daemon.Events;
using Uix.Daemon.Tests.Fakes;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary>
/// <c>tree.watch</c> logic (SPEC-PHASE5 §3.1–§3.4) against a fake element tree with a manual clock: debouncing, diff, polling, storm
/// protection, picker pause, limits and cleanup (S24, AK-E1…E3 on the logic level).
/// </summary>
public sealed class TreeWatchServiceTests : IAsyncDisposable
{
    private readonly FakeWatchElements _elements = new();
    private readonly ManualTime _time = new();
    private readonly FakeWatchClient _client = new();
    private bool _picking;
    private readonly TreeWatchService _watch;

    public TreeWatchServiceTests()
    {
        _watch = new TreeWatchService(_elements, new ListLog(), () => _picking, TreeWatchOptions.Default, _time, autoRun: false);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync() => await _watch.DisposeAsync();

    private Task<TreeWatchResult> WatchAsync(params string[] ids) => _watch.WatchAsync(_client, ids, null, null, Ct);

    private Task PumpAsync() => _watch.PumpAsync(untilIdle: true);

    private async Task AdvanceAsync(int ms)
    {
        _time.Now += TimeSpan.FromMilliseconds(ms);
        await PumpAsync();
    }

    [Fact]
    public async Task Watched_elements_are_pinned_and_subscribed_and_unwatch_releases_both()
    {
        var result = await WatchAsync("e:2", "e:10");
        Assert.Equal(2, result.Watched);
        Assert.Null(result.Rejected);
        Assert.Equal(1, _elements.Pins["e:2"]);
        Assert.Equal(2, _elements.LiveSubscriptions);
        Assert.Equal(2, _watch.SubscriptionCount);

        await _watch.UnwatchAsync(_client);
        Assert.Equal(0, _elements.PinCount);
        Assert.Equal(0, _elements.LiveSubscriptions);
        Assert.Equal(0, _watch.WatchedCount);
    }

    [Fact]
    public async Task Adding_twice_is_idempotent_and_unknown_ids_are_rejected_as_stale()
    {
        await WatchAsync("e:2");
        var result = await WatchAsync("e:2", "e:999");
        Assert.Equal(1, result.Watched);
        Assert.Equal([new WatchRejection { ElementId = "e:999", Reason = WatchRejectionReason.Stale }], result.Rejected!);
        Assert.Equal(1, _elements.Pins["e:2"]);
        Assert.Equal(1, _elements.LiveSubscriptions);
    }

    [Fact]
    public async Task A_structure_change_is_reported_after_the_quiet_time()
    {
        await WatchAsync("e:2");
        _elements.AddChild("e:2", "e:13", "Eintrag 4");
        _elements.Fire("e:2");

        await AdvanceAsync(100);
        Assert.Empty(_client.Notifications); // still within the 150-ms quiet time

        await AdvanceAsync(60);
        var change = Assert.Single(_client.Changes);
        Assert.Equal(new TreeChange { ElementId = "e:2", Kind = TreeChangeKind.Children }, change);
    }

    [Fact]
    public async Task A_steady_trickle_of_events_is_evaluated_after_at_most_500_ms()
    {
        await WatchAsync("e:2");
        _elements.Rename("e:11", "Neu");
        for (var t = 0; t < 400; t += 100)
        {
            _elements.Fire("e:2");
            await AdvanceAsync(100);
            Assert.Empty(_client.Notifications);
        }

        _elements.Fire("e:2");
        await AdvanceAsync(100);
        Assert.Equal(TreeChangeKind.Children, Assert.Single(_client.Changes).Kind);
    }

    [Fact]
    public async Task Events_without_a_change_stay_silent()
    {
        await WatchAsync("e:2");
        _elements.Fire("e:2", times: 20);
        await AdvanceAsync(200);
        Assert.Empty(_client.Notifications);
        Assert.True(_watch.Evaluations >= 1);
    }

    [Fact]
    public async Task A_change_of_the_element_itself_is_updated_with_the_fresh_summary()
    {
        await WatchAsync("e:2");
        _elements.Rename("e:2", "Fake App – Dokument");
        _elements.Fire("e:2");
        await AdvanceAsync(200);

        var change = Assert.Single(_client.Changes);
        Assert.Equal(TreeChangeKind.Updated, change.Kind);
        Assert.Equal("Fake App – Dokument", change.Node!.Name);
    }

    [Fact]
    public async Task Changes_of_one_round_come_in_one_notification()
    {
        await WatchAsync("e:2", "e:10");
        _elements.AddChild("e:2", "e:13", "Eintrag 4");
        _elements.Rename("e:10", "Erster");
        _elements.Fire("e:2");
        _elements.Fire("e:10");
        await AdvanceAsync(200);

        var notification = Assert.Single(_client.Notifications);
        Assert.Equal(
            [("e:2", TreeChangeKind.Children), ("e:10", TreeChangeKind.Updated)],
            notification.Changes.Select(c => (c.ElementId, c.Kind)).OrderBy(c => c.ElementId.Length));
    }

    [Fact]
    public async Task Elements_without_events_are_polled_once_per_second()
    {
        _elements.Events = _ => false;
        await WatchAsync("e:2");
        Assert.Equal(0, _elements.LiveSubscriptions);
        _elements.AddChild("e:2", "e:13", "Eintrag 4");

        await AdvanceAsync(900);
        Assert.Empty(_client.Notifications);

        await AdvanceAsync(150);
        Assert.Equal(TreeChangeKind.Children, Assert.Single(_client.Changes).Kind);

        var captures = _elements.Captures;
        await AdvanceAsync(500);
        Assert.Equal(captures, _elements.Captures); // not before the next second
        await AdvanceAsync(550);
        Assert.Equal(captures + 1, _elements.Captures);
    }

    [Fact]
    public async Task A_vanished_element_is_removed_once_and_leaves_the_set()
    {
        await WatchAsync("e:2", "e:11");
        _elements.RemoveElement("e:11");
        _elements.Fire("e:2");
        _elements.Fire("e:11");
        await AdvanceAsync(200);

        Assert.Contains(new TreeChange { ElementId = "e:11", Kind = TreeChangeKind.Removed }, _client.Changes);
        Assert.Contains(new TreeChange { ElementId = "e:2", Kind = TreeChangeKind.Children }, _client.Changes);
        Assert.Equal(1, _watch.WatchedCount);
        Assert.Equal(0, _elements.Pins["e:11"]);

        await AdvanceAsync(2000);
        Assert.Single(_client.Changes, c => c.Kind == TreeChangeKind.Removed);
    }

    [Fact]
    public async Task An_event_storm_switches_to_polling_with_one_resync_and_subscribes_again_afterwards()
    {
        await WatchAsync("e:2", "e:10");
        _elements.Fire("e:2", times: 301);
        await AdvanceAsync(10);

        var resync = Assert.Single(_client.Notifications);
        Assert.True(resync.Resync);
        Assert.Empty(resync.Changes);
        Assert.Equal(1, _watch.Storms);
        Assert.Equal(0, _elements.LiveSubscriptions); // handlers of the whole window are off
        Assert.Equal(0, _watch.SubscriptionCount);

        // Polled during the pause: a change shows up within a second.
        _elements.AddChild("e:2", "e:13", "Eintrag 4");
        await AdvanceAsync(1000);
        Assert.Contains(_client.Changes, c => c is { ElementId: "e:2", Kind: TreeChangeKind.Children });

        await AdvanceAsync(1100);
        Assert.Equal(2, _elements.LiveSubscriptions);
        Assert.Equal(2, _watch.SubscriptionCount);
        Assert.Single(_client.Notifications, n => n.Resync == true);
    }

    [Fact]
    public async Task A_window_that_closes_during_a_storm_leaves_no_group_behind()
    {
        await WatchAsync("e:2");
        _elements.Fire("e:2", times: 301);
        await AdvanceAsync(10);
        Assert.Equal(1, _watch.Storms);

        _elements.RemoveElement("e:2");
        await AdvanceAsync(1000);
        Assert.Contains(_client.Changes, c => c is { ElementId: "e:2", Kind: TreeChangeKind.Removed });

        await AdvanceAsync(1100); // the storm is over
        Assert.Equal(0, _watch.GroupCount);
    }

    [Fact]
    public async Task A_cancelled_watch_gives_every_reservation_back()
    {
        await using var watch = new TreeWatchService(
            _elements, new ListLog(), () => false, TreeWatchOptions.Default with { MaxPerDaemon = 12 }, _time, autoRun: false);
        var gate = new TaskCompletionSource();
        var ids = Enumerable.Range(100, 12).Select(i => $"e:{i}").ToArray();
        foreach (var id in ids)
        {
            _elements.Set(id, id);
            _elements.Hang[id] = gate;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var watching = watch.WatchAsync(_client, ids, null, null, cts.Token);
        await Wait.UntilAsync(() => _elements.Captures == 8, TimeSpan.FromSeconds(5), "eight elements arming, four waiting for a slot");
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => watching);
        Assert.Equal(0, watch.WatchedCount);
        Assert.Equal(0, _elements.PinCount);
        Assert.Equal(0, _elements.LiveSubscriptions);

        // No reservation leaked: the same twelve fit the daemon's limit of twelve again, none is skipped.
        gate.SetResult();
        var again = await watch.WatchAsync(_client, ids, null, null, Ct);
        Assert.Equal(12, again.Watched);
        Assert.Null(again.Rejected);
    }

    [Fact]
    public async Task Unwatch_while_elements_are_still_arming_drops_them_too()
    {
        var gate = new TaskCompletionSource();
        _elements.Hang["e:10"] = gate;
        var watching = WatchAsync("e:2", "e:10");
        await Wait.UntilAsync(() => _elements.Captures == 2, TimeSpan.FromSeconds(5), "e:10 arming");

        await _watch.UnwatchAsync(_client);
        gate.SetResult();
        await watching;
        Assert.Equal(0, _watch.WatchedCount);
        Assert.Equal(0, _elements.PinCount);
        Assert.Equal(0, _elements.LiveSubscriptions);

        Assert.Equal(1, (await WatchAsync("e:10")).Watched);
    }

    [Fact]
    public async Task A_client_that_does_not_read_gets_one_notification_in_flight_and_the_rest_merged()
    {
        var slow = new SlowWatchClient();
        await _watch.WatchAsync(slow, ["e:2"], null, null, Ct);
        for (var i = 0; i < 5; i++)
        {
            _elements.Rename("e:2", $"Name {i}");
            _elements.Fire("e:2");
            _time.Now += TimeSpan.FromMilliseconds(200);
            await _watch.PumpAsync();
            await Task.Delay(30, Ct);
            await _watch.PumpAsync();
        }

        await Wait.UntilAsync(() => slow.Calls == 1, TimeSpan.FromSeconds(5), "first notification");
        await Task.Delay(100, Ct);
        Assert.Equal(1, slow.Calls); // the rest waits, merged

        slow.Gate.SetResult();
        await Wait.UntilAsync(() => slow.Calls == 2, TimeSpan.FromSeconds(5), "the merged notification");
        var merged = slow.Received.Last();
        Assert.True(merged.Changes.Count >= 2, $"{merged.Changes.Count} changes");
        Assert.All(merged.Changes, c => Assert.Equal(TreeChangeKind.Updated, c.Kind));
        Assert.Equal("Name 4", merged.Changes[^1].Node!.Name);
    }

    [Fact]
    public async Task Below_the_storm_threshold_events_stay_events()
    {
        await WatchAsync("e:2");
        _elements.Fire("e:2", times: 300);
        await AdvanceAsync(200);
        Assert.Equal(0, _watch.Storms);
        Assert.Equal(1, _elements.LiveSubscriptions);
        Assert.Empty(_client.Notifications);
    }

    [Fact]
    public async Task While_the_picker_runs_nothing_is_evaluated_and_afterwards_one_round_reports()
    {
        await WatchAsync("e:2");
        var evaluations = _watch.Evaluations;
        _picking = true;
        _elements.AddChild("e:2", "e:13", "Eintrag 4");
        _elements.Fire("e:2");
        await AdvanceAsync(2000);
        Assert.Equal(evaluations, _watch.Evaluations);
        Assert.Empty(_client.Notifications);

        _picking = false;
        await AdvanceAsync(10);
        Assert.Equal(TreeChangeKind.Children, Assert.Single(_client.Changes).Kind);
    }

    [Fact]
    public async Task At_most_200_elements_per_connection()
    {
        for (var i = 0; i < 205; i++)
        {
            _elements.Set($"e:{1000 + i}", $"n{i}");
        }

        var result = await _watch.WatchAsync(_client, Enumerable.Range(0, 205).Select(i => $"e:{1000 + i}").ToArray(), null, null, Ct);
        Assert.Equal(200, result.Watched);
        Assert.Equal(5, result.Rejected!.Count);
        Assert.All(result.Rejected, r => Assert.Equal(WatchRejectionReason.Limit, r.Reason));
    }

    [Fact]
    public async Task At_most_1000_elements_in_the_daemon()
    {
        for (var i = 0; i < 1001; i++)
        {
            _elements.Set($"e:{1000 + i}", $"n{i}");
        }

        for (var c = 0; c < 5; c++)
        {
            var result = await _watch.WatchAsync(new FakeWatchClient(c), Enumerable.Range(c * 200, 200).Select(i => $"e:{1000 + i}").ToArray(), null, null, Ct);
            Assert.Equal(200, result.Watched);
        }

        var over = await _watch.WatchAsync(new FakeWatchClient(9), ["e:2000"], null, null, Ct);
        Assert.Equal(WatchRejectionReason.Limit, Assert.Single(over.Rejected!).Reason);
    }

    [Fact]
    public async Task Event_registrations_in_at_most_16_windows()
    {
        _elements.GroupOf = id => "w" + id;
        for (var i = 0; i < 17; i++)
        {
            _elements.Set($"e:{1000 + i}", $"n{i}");
        }

        var result = await _watch.WatchAsync(_client, Enumerable.Range(0, 17).Select(i => $"e:{1000 + i}").ToArray(), null, null, Ct);
        Assert.Equal(16, result.Watched);
        Assert.Equal(WatchRejectionReason.Limit, Assert.Single(result.Rejected!).Reason);
        Assert.Equal(16, _elements.LiveSubscriptions);
        Assert.Equal(0, _elements.Pins[Assert.Single(result.Rejected!).ElementId]);

        // Polled elements do not count against the window limit.
        _elements.Events = _ => false;
        _elements.Set("e:3000", "polled");
        Assert.Null((await WatchAsync("e:3000")).Rejected);
    }

    [Fact]
    public async Task Disconnect_clears_the_set_pins_and_handlers()
    {
        await WatchAsync("e:2", "e:10", "e:11");
        await _watch.OnClientDisconnectedAsync(_client);
        Assert.Equal(0, _watch.WatchedCount);
        Assert.Equal(0, _elements.PinCount);
        Assert.Equal(0, _elements.LiveSubscriptions);

        // A late event of a removed handler is ignored.
        foreach (var subscription in _elements.Subscriptions)
        {
            subscription.OnEvent();
        }

        await AdvanceAsync(1000);
        Assert.Empty(_client.Notifications);
    }

    [Fact]
    public async Task Removing_one_element_keeps_the_others()
    {
        await WatchAsync("e:2", "e:10");
        var result = await _watch.WatchAsync(_client, null, ["e:10", "e:77"], null, Ct);
        Assert.Equal(1, result.Watched);
        Assert.Equal(0, _elements.Pins["e:10"]);
        Assert.Equal(1, _elements.LiveSubscriptions);
    }

    [Fact]
    public async Task A_new_view_is_a_new_baseline_not_a_change()
    {
        await WatchAsync("e:2");
        _elements.AddChild("e:2", "e:13", "Eintrag 4");
        await _watch.WatchAsync(_client, null, null, TreeView.Raw, Ct);
        _elements.Fire("e:2");
        await AdvanceAsync(200);
        Assert.Empty(_client.Notifications);
    }

    [Fact]
    public async Task Lost_handlers_fall_back_to_polling_and_are_registered_again()
    {
        await WatchAsync("e:2");
        Assert.Single(_elements.Subscriptions).Alive = false;
        await AdvanceAsync(10);
        Assert.Equal(0, _watch.SubscriptionCount);

        _elements.AddChild("e:2", "e:13", "Eintrag 4");
        await AdvanceAsync(1000);
        Assert.Equal(TreeChangeKind.Children, Assert.Single(_client.Changes).Kind);

        await AdvanceAsync(1100);
        Assert.Equal(1, _watch.SubscriptionCount);
        Assert.Equal(1, _elements.LiveSubscriptions);
    }

    [Fact]
    public async Task At_most_50_diffs_run_at_the_same_time_and_a_hung_element_does_not_block_the_others()
    {
        _elements.Events = _ => false;
        for (var i = 0; i < 60; i++)
        {
            _elements.Set($"e:{1000 + i}", $"n{i}");
        }

        await _watch.WatchAsync(_client, Enumerable.Range(0, 60).Select(i => $"e:{1000 + i}").ToArray(), null, null, Ct);
        var hung = new TaskCompletionSource();
        foreach (var i in Enumerable.Range(0, 60))
        {
            _elements.Hang[$"e:{1000 + i}"] = hung;
        }

        var captures = _elements.Captures;
        _time.Now += TimeSpan.FromMilliseconds(1100);
        await _watch.PumpAsync();
        Assert.Equal(captures + 50, _elements.Captures);

        hung.SetResult();
        await PumpAsync();
        await _watch.PumpAsync(); // the remaining 10 follow in the next round
        await PumpAsync();
        Assert.Equal(captures + 60, _elements.Captures);
    }

    [Fact]
    public async Task While_an_evented_target_does_not_respond_every_evented_element_is_polled_too()
    {
        _elements.GroupOf = id => id == "e:10" ? "hung" : "healthy";
        await WatchAsync("e:2", "e:10");
        _elements.Subscriptions.Single(s => s.ElementId == "e:10").Responding = false;
        await AdvanceAsync(1000);
        Assert.True(_watch.EventsDegraded);

        // No event arrives for e:2 (UIA's delivery is stalled), but the poll finds the change.
        _elements.AddChild("e:2", "e:13", "Eintrag 4");
        await AdvanceAsync(1100);
        Assert.Contains(_client.Changes, c => c is { ElementId: "e:2", Kind: TreeChangeKind.Children });

        _elements.Subscriptions.Single(s => s.ElementId == "e:10").Responding = true;
        await AdvanceAsync(1100);
        Assert.False(_watch.EventsDegraded);
        var captures = _elements.Captures;
        await AdvanceAsync(1100);
        Assert.Equal(captures, _elements.Captures); // events only again
    }

    [Fact]
    public void Summaries_compare_by_value_including_alternate_techs()
    {
        var a = new NodeSummary { ElementId = "e:1", Tech = "uia", Role = "pane", Pid = 1, IsOffscreen = false, AlternateTechs = ["cdp"] };
        Assert.True(TreeWatchService.SameSummary(a, a with { AlternateTechs = ["cdp"] }));
        Assert.False(TreeWatchService.SameSummary(a, a with { AlternateTechs = null }));
        Assert.False(TreeWatchService.SameSummary(a, a with { Rect = new Rect(0, 0, 1, 1) }));
        Assert.False(TreeWatchService.SameSummary(a, a with { IsOffscreen = true }));
    }
}

/// <summary>A client whose first notification is not read until <see cref="Gate"/> completes.</summary>
internal sealed class SlowWatchClient : IWatchClient
{
    private int _calls;

    public int Id => 7;

    public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Calls => Volatile.Read(ref _calls);

    public System.Collections.Concurrent.ConcurrentQueue<TreeChangedNotification> Received { get; } = new();

    public Task NotifyTreeChangedAsync(TreeChangedNotification notification)
    {
        Received.Enqueue(notification);
        return Interlocked.Increment(ref _calls) == 1 ? Gate.Task : Task.CompletedTask;
    }
}
