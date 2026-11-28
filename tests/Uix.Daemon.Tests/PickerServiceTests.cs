using Uix.Daemon.Picker;
using Uix.Daemon.Elements;
using Uix.Daemon.Tests.Fakes;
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
        _elements.Failures["e:102"] = new Driver.Uia.ElementStaleException("vanished right after the click");
        await _picker.StartAsync(_owner);
        _platform.Input!.Click(10, 250);

        var picked = await _owner.NextAsync<PickerPickedNotification>();
        Assert.Equal("el2", picked.Node.AutomationId);
        Assert.Empty(picked.Ancestors);
        Assert.True(_platform.Input.Stopped);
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
