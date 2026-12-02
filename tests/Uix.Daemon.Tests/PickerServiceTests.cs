using Uix.Core.Drivers;
using Uix.Daemon.Elements;
using Uix.Daemon.Picker;
using Uix.Daemon.Tests.Fakes;
using Uix.Platform.Windows;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

public sealed class PickerServiceTests : IAsyncDisposable
{
    private readonly FakePickerPlatform _platform = new();
    private readonly FakeElementService _elements = new();
    private readonly PickerService _picker;
    private readonly FakePickerClient _owner = new(1);

    public PickerServiceTests() => _picker = new PickerService(_platform, _elements, NullLog.Instance);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Hover_highlights_the_element_and_notifies_the_owner_once_per_element()
    {
        await _picker.StartAsync(_owner);

        _platform.Input!.Move(10, 50);
        var hover = await _owner.NextAsync<PickerHoverNotification>();
        Assert.Equal("el0", hover.Node.AutomationId);
        Assert.True(_platform.OverlayVisible);
        Assert.Contains(_platform.Shown, s => s.Label == "button · Element 0");

        _platform.Input.Move(20, 60); // same element: no new notification
        await Task.Delay(50);
        _platform.Input.Move(30, 150); // next element
        var next = await _owner.NextAsync<PickerHoverNotification>();
        Assert.Equal("el1", next.Node.AutomationId);
    }

    [Fact]
    public async Task Click_picks_the_element_then_removes_hooks_and_overlay()
    {
        await _picker.StartAsync(_owner);
        _platform.Input!.Move(10, 250);
        await _owner.NextAsync<PickerHoverNotification>();

        _platform.Input.Click(10, 250);
        var picked = await _owner.NextAsync<PickerPickedNotification>();

        Assert.Equal("el2", picked.Node.AutomationId);
        Assert.True(_platform.Input.Stopped);
        Assert.False(_platform.OverlayVisible);
        Assert.False(_picker.IsActive);
    }

    [Fact]
    public async Task Picked_notification_carries_the_control_view_path()
    {
        await _picker.StartAsync(_owner);
        _platform.Input!.Click(10, 250);
        var picked = await _owner.NextAsync<PickerPickedNotification>();

        Assert.Equal([FakeElementService.DesktopId, FakeElementService.WindowId, picked.Node.ElementId], picked.Ancestors.Select(n => n.ElementId));
        Assert.Contains(_elements.Calls, c => c is { Method: "path", View: TreeView.Control });
    }

    [Fact]
    public async Task Pick_still_succeeds_if_the_path_cannot_be_resolved()
    {
        _elements.Failures["e:102"] = new ElementStaleException("vanished right after the click");
        await _picker.StartAsync(_owner);
        _platform.Input!.Click(10, 250);

        var picked = await _owner.NextAsync<PickerPickedNotification>();
        Assert.Equal("el2", picked.Node.AutomationId);
        Assert.Empty(picked.Ancestors);
        Assert.True(_platform.Input.Stopped);
    }

    /// <summary>S8: F2 pauses hovering with a countdown on the overlay; afterwards hovering resumes at the mouse.</summary>
    [Fact]
    public async Task F2_pauses_hovering_with_a_countdown_and_resumes_at_the_mouse_position()
    {
        await using var picker = new PickerService(_platform, _elements, NullLog.Instance) { PauseDuration = TimeSpan.FromMilliseconds(1500) };
        await picker.StartAsync(_owner);
        _platform.Input!.Move(10, 50);
        Assert.Equal("el0", (await _owner.NextAsync<PickerHoverNotification>()).Node.AutomationId);

        _platform.Input.PressF2();
        Assert.Equal(1500, (await _owner.NextAsync<PickerPausedNotification>()).DurationMs);
        await Wait.UntilAsync(() => _platform.Shown.Any(s => s.Label.StartsWith("Paused · 2 s", StringComparison.Ordinal)),
            because: "the overlay shows the countdown on the hovered element");
        Assert.Contains(_platform.Shown, s => s.Label.StartsWith("Paused", StringComparison.Ordinal) && s.Bounds == new ScreenRect(0, 0, 80, 100));

        // Moves during the pause do not hover (e.g. while the user opens a menu) ...
        _platform.Input.Move(10, 350);
        await Task.Delay(300, Ct);
        Assert.False(_owner.HasPending);
        await Wait.UntilAsync(() => _platform.Shown.Any(s => s.Label.StartsWith("Paused · 1 s", StringComparison.Ordinal)));

        // ... afterwards the element under the mouse is reported without another move.
        var resumed = await _owner.NextAsync<PickerHoverNotification>(TimeSpan.FromSeconds(3));
        Assert.Equal("el3", resumed.Node.AutomationId);
        Assert.Equal("button · Element 3", _platform.Shown.Last().Label);

        _platform.Input.Click(10, 350);
        Assert.Equal("el3", (await _owner.NextAsync<PickerPickedNotification>()).Node.AutomationId);
    }

    [Fact]
    public async Task F2_again_restarts_the_pause_and_escape_cancels_during_it()
    {
        await using var picker = new PickerService(_platform, _elements, NullLog.Instance) { PauseDuration = TimeSpan.FromMilliseconds(800) };
        await picker.StartAsync(_owner);
        _platform.Input!.Move(10, 50);
        await _owner.NextAsync<PickerHoverNotification>();

        _platform.Input.PressF2();
        await _owner.NextAsync<PickerPausedNotification>();
        await Task.Delay(500, Ct);
        _platform.Input.PressF2();
        await _owner.NextAsync<PickerPausedNotification>();
        _platform.Input.Move(10, 150);
        await Task.Delay(500, Ct); // 1000 ms after the first F2, 500 ms into the second pause
        Assert.False(_owner.HasPending, "the restarted pause must still be running");

        _platform.Input.Escape();
        Assert.Equal(PickerCancelReason.User, (await _owner.NextAsync<PickerCancelledNotification>()).Reason);
        Assert.True(_platform.Input.Stopped);
        Assert.False(_platform.OverlayVisible);
        await Task.Delay(600, Ct);
        Assert.False(_owner.HasPending, "no hover after the session ended");
        Assert.False(_platform.OverlayVisible, "the countdown must not show the overlay again after the end");
    }

    /// <summary>S8: a hit test over a hung app does not freeze the overlay once the mouse has moved on.</summary>
    [Fact]
    public async Task Slow_hit_test_is_dropped_when_the_mouse_moves_on()
    {
        var hungCancelled = false;
        _elements.OverrideWithToken = async (_, y, ct) =>
        {
            if (y >= 400)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), ct); // a hung target: only the token ends it
                }
                catch (OperationCanceledException)
                {
                    hungCancelled = true;
                    throw;
                }
            }

            return new LocatedNode(FakeElementService.NodeFor(y / 100), $"fake:{y / 100}");
        };
        await _picker.StartAsync(_owner);
        _platform.Input!.Move(10, 450); // over the "hung" element
        await Task.Delay(300, Ct);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _platform.Input.Move(10, 50);

        var hover = await _owner.NextAsync<PickerHoverNotification>(TimeSpan.FromSeconds(2));
        Assert.Equal("el0", hover.Node.AutomationId);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"took {sw.Elapsed.TotalMilliseconds:0} ms");
        await Wait.UntilAsync(() => hungCancelled, because: "the slow lookup must be cancelled");
        Assert.True(_picker.IsActive);
    }

    /// <summary>S8 regression: a hung target delays the pick by at most the 3-s budget (path and selector share it).</summary>
    [Fact]
    public async Task Path_resolution_is_bound_to_the_pick_budget()
    {
        var pathCancelled = false;
        _elements.BeforePath = async (_, ct) =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, ct); // never answers, like a hung application
            }
            catch (OperationCanceledException)
            {
                pathCancelled = true;
                throw;
            }
        };
        await _picker.StartAsync(_owner);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _platform.Input!.Click(10, 250);

        var picked = await _owner.NextAsync<PickerPickedNotification>(TimeSpan.FromSeconds(10));
        Assert.Equal("el2", picked.Node.AutomationId);
        Assert.Empty(picked.Ancestors);
        Assert.True(pathCancelled, "the path request must be cancelled when the budget ends");
        Assert.InRange(sw.Elapsed, PickerService.PickedBudget - TimeSpan.FromMilliseconds(200), PickerService.PickedBudget + TimeSpan.FromSeconds(1.5));
    }

    [Fact]
    public async Task Escape_cancels_with_reason_user()
    {
        await _picker.StartAsync(_owner);
        _platform.Input!.Escape();

        var cancelled = await _owner.NextAsync<PickerCancelledNotification>();
        Assert.Equal(PickerCancelReason.User, cancelled.Reason);
        Assert.True(_platform.Input.Stopped);
        Assert.False(_picker.IsActive);
    }

    [Fact]
    public async Task Owner_disconnect_cancels_immediately_without_notification()
    {
        await _picker.StartAsync(_owner);
        _platform.Input!.Move(10, 10);
        await _owner.NextAsync<PickerHoverNotification>();

        await _picker.OnClientDisconnectedAsync(_owner);

        Assert.True(_platform.Input.Stopped);
        Assert.False(_platform.OverlayVisible);
        Assert.False(_picker.IsActive);
        Assert.False(_owner.HasPending);
    }

    [Fact]
    public async Task Disconnect_of_another_client_does_not_affect_the_picker()
    {
        await _picker.StartAsync(_owner);
        await _picker.OnClientDisconnectedAsync(new FakePickerClient(2));
        Assert.True(_picker.IsActive);
        Assert.False(_platform.Input!.Stopped);
    }

    [Fact]
    public async Task Unreachable_owner_cancels_the_session()
    {
        _owner.FailOnHover = true;
        await _picker.StartAsync(_owner);
        _platform.Input!.Move(10, 10);

        await Wait.UntilAsync(() => !_picker.IsActive, because: "picker should stop when the owner is unreachable");
        Assert.True(_platform.Input.Stopped);
        Assert.False(_platform.OverlayVisible);
    }

    [Fact]
    public async Task Second_start_is_rejected_while_active()
    {
        await _picker.StartAsync(_owner);
        await Assert.ThrowsAsync<PickerBusyException>(() => _picker.StartAsync(new FakePickerClient(2)));
        await Assert.ThrowsAsync<PickerBusyException>(() => _picker.StartAsync(_owner));
        Assert.Equal(1, _platform.StartCount);
    }

    [Fact]
    public async Task Picker_can_be_restarted_after_it_ended()
    {
        await _picker.StartAsync(_owner);
        _platform.Input!.Escape();
        await _owner.NextAsync<PickerCancelledNotification>();

        await _picker.StartAsync(_owner);
        Assert.Equal(2, _platform.StartCount);
    }

    [Fact]
    public async Task Cancel_request_notifies_reason_request()
    {
        await _picker.StartAsync(_owner);
        await _picker.CancelAsync(PickerCancelReason.Request);
        Assert.Equal(PickerCancelReason.Request, (await _owner.NextAsync<PickerCancelledNotification>()).Reason);
    }

    [Fact]
    public async Task Dispose_cancels_with_reason_shutdown()
    {
        await _picker.StartAsync(_owner);
        await _picker.DisposeAsync();
        Assert.Equal(PickerCancelReason.Shutdown, (await _owner.NextAsync<PickerCancelledNotification>()).Reason);
        Assert.True(_platform.Input!.Stopped);
    }

    [Fact]
    public async Task Click_on_nothing_is_ignored_and_picker_stays_active()
    {
        await _picker.StartAsync(_owner);
        _platform.Input!.Click(5, -10);
        await Task.Delay(100);
        Assert.True(_picker.IsActive);

        _platform.Input.Click(5, 5);
        Assert.Equal("el0", (await _owner.NextAsync<PickerPickedNotification>()).Node.AutomationId);
    }

    [Fact]
    public async Task Lookup_timeouts_are_tolerated()
    {
        var calls = 0;
        _elements.Override = (_, y) => Interlocked.Increment(ref calls) == 1
            ? Task.FromException<LocatedNode?>(new TimeoutException())
            : Task.FromResult<LocatedNode?>(new LocatedNode(FakeElementService.NodeFor(y / 100), $"fake:{y / 100}"));

        await _picker.StartAsync(_owner);
        _platform.Input!.Move(1, 1);
        await Wait.UntilAsync(() => Volatile.Read(ref calls) >= 1);
        _platform.Input.Move(1, 101);
        Assert.Equal("el1", (await _owner.NextAsync<PickerHoverNotification>()).Node.AutomationId);
    }

    [Fact]
    public async Task Failing_hook_installation_leaves_the_picker_idle()
    {
        _platform.StartFailure = new InvalidOperationException("no hooks");
        await Assert.ThrowsAsync<InvalidOperationException>(() => _picker.StartAsync(_owner));
        Assert.False(_picker.IsActive);

        _platform.StartFailure = null;
        await _picker.StartAsync(_owner);
        Assert.True(_picker.IsActive);
    }

    public async ValueTask DisposeAsync() => await _picker.DisposeAsync();
}
