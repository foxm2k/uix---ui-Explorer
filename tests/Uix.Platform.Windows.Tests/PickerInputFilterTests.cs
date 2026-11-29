using Uix.Platform.Windows.Input;

namespace Uix.Platform.Windows.Tests;

public class PickerInputFilterTests
{
    private const int VkA = 0x41;
    private readonly PickerInputFilter _filter = new();

    [Fact]
    public void Move_passes_through_and_reports_position()
    {
        var d = _filter.OnMouse(MouseInput.Move, 10, 20, injected: false);
        Assert.False(d.Swallow);
        Assert.Equal(new PickerInputEvent(PickerInputKind.Move, 10, 20), d.Event);
    }

    [Fact]
    public void Left_click_is_swallowed_together_with_its_button_up()
    {
        var down = _filter.OnMouse(MouseInput.LeftDown, 5, 6, injected: false);
        Assert.True(down.Swallow);
        Assert.Equal(new PickerInputEvent(PickerInputKind.Click, 5, 6), down.Event);
        Assert.True(_filter.HasPendingRelease);

        var up = _filter.OnMouse(MouseInput.LeftUp, 5, 6, injected: false);
        Assert.True(up.Swallow);
        Assert.Null(up.Event);
        Assert.False(_filter.HasPendingRelease);
    }

    [Fact]
    public void Button_up_without_swallowed_down_passes_through() =>
        Assert.Equal(FilterDecision.Pass, _filter.OnMouse(MouseInput.LeftUp, 0, 0, injected: false));

    [Fact]
    public void Injected_clicks_pass_through_without_event()
    {
        Assert.Equal(FilterDecision.Pass, _filter.OnMouse(MouseInput.LeftDown, 1, 1, injected: true));
        Assert.Equal(FilterDecision.Pass, _filter.OnMouse(MouseInput.LeftUp, 1, 1, injected: true));
        Assert.False(_filter.HasPendingRelease);
    }

    [Fact]
    public void Escape_cancels_and_is_swallowed_including_key_up_and_autorepeat()
    {
        var down = _filter.OnKey(KeyInput.Down, PickerInputFilter.VkEscape, injected: false);
        Assert.True(down.Swallow);
        Assert.Equal(PickerInputKind.Cancel, down.Event?.Kind);

        var repeat = _filter.OnKey(KeyInput.Down, PickerInputFilter.VkEscape, injected: false);
        Assert.True(repeat.Swallow);
        Assert.Null(repeat.Event);

        var up = _filter.OnKey(KeyInput.Up, PickerInputFilter.VkEscape, injected: false);
        Assert.True(up.Swallow);
        Assert.False(_filter.HasPendingRelease);
    }

    [Fact]
    public void Other_keys_and_injected_escape_pass_through()
    {
        Assert.Equal(FilterDecision.Pass, _filter.OnKey(KeyInput.Down, VkA, injected: false));
        Assert.Equal(FilterDecision.Pass, _filter.OnKey(KeyInput.Down, PickerInputFilter.VkEscape, injected: true));
        Assert.Equal(FilterDecision.Pass, _filter.OnKey(KeyInput.Up, PickerInputFilter.VkEscape, injected: true));
    }

    [Fact]
    public void After_completion_no_new_events_but_pending_release_is_still_swallowed()
    {
        _filter.OnMouse(MouseInput.LeftDown, 1, 1, injected: false);
        _filter.Complete();

        Assert.Equal(FilterDecision.Pass, _filter.OnMouse(MouseInput.Move, 2, 2, injected: false));
        Assert.True(_filter.OnMouse(MouseInput.LeftUp, 1, 1, injected: false).Swallow);

        // A fresh click after completion reaches the application normally.
        Assert.Equal(FilterDecision.Pass, _filter.OnMouse(MouseInput.LeftDown, 3, 3, injected: false));
        Assert.Equal(FilterDecision.Pass, _filter.OnMouse(MouseInput.LeftUp, 3, 3, injected: false));
        Assert.Equal(FilterDecision.Pass, _filter.OnKey(KeyInput.Down, PickerInputFilter.VkEscape, injected: false));
    }

    /// <summary>S8: F2 pauses the picker for 3 s; clicks reach the application meanwhile (e.g. to open a menu).</summary>
    [Fact]
    public void F2_pauses_for_three_seconds_and_lets_clicks_through()
    {
        long now = 1000;
        var filter = new PickerInputFilter(() => now);

        var f2 = filter.OnKey(KeyInput.Down, PickerInputFilter.VkF2, injected: false);
        Assert.True(f2.Swallow);
        Assert.Equal(PickerInputKind.Pause, f2.Event?.Kind);
        Assert.True(filter.OnKey(KeyInput.Down, PickerInputFilter.VkF2, injected: false).Swallow); // auto-repeat
        Assert.Null(filter.OnKey(KeyInput.Down, PickerInputFilter.VkF2, injected: false).Event);
        Assert.True(filter.OnKey(KeyInput.Up, PickerInputFilter.VkF2, injected: false).Swallow);
        Assert.False(filter.HasPendingRelease);
        Assert.True(filter.IsPaused);

        // During the pause a click is the application's (no pick, nothing swallowed, also not its button-up).
        now += 2900;
        Assert.Equal(FilterDecision.Pass, filter.OnMouse(MouseInput.LeftDown, 5, 5, injected: false));
        now += 200; // the pause ends between down and up: the up still belongs to the application
        Assert.Equal(FilterDecision.Pass, filter.OnMouse(MouseInput.LeftUp, 5, 5, injected: false));
        Assert.False(filter.IsPaused);

        // Moves are still reported (the daemon ignores them while paused) and Esc still cancels.
        Assert.Equal(PickerInputKind.Move, filter.OnMouse(MouseInput.Move, 7, 7, injected: false).Event?.Kind);

        // Afterwards a click picks again.
        var click = filter.OnMouse(MouseInput.LeftDown, 6, 6, injected: false);
        Assert.True(click.Swallow);
        Assert.Equal(PickerInputKind.Click, click.Event?.Kind);
    }

    [Fact]
    public void F2_again_restarts_the_pause_and_escape_still_cancels_during_it()
    {
        long now = 0;
        var filter = new PickerInputFilter(() => now);
        filter.OnKey(KeyInput.Down, PickerInputFilter.VkF2, injected: false);
        filter.OnKey(KeyInput.Up, PickerInputFilter.VkF2, injected: false);
        now = 2000;
        Assert.Equal(PickerInputKind.Pause, filter.OnKey(KeyInput.Down, PickerInputFilter.VkF2, injected: false).Event?.Kind);
        filter.OnKey(KeyInput.Up, PickerInputFilter.VkF2, injected: false);
        now = 4500;
        Assert.True(filter.IsPaused); // 2000 + 3000

        var esc = filter.OnKey(KeyInput.Down, PickerInputFilter.VkEscape, injected: false);
        Assert.True(esc.Swallow);
        Assert.Equal(PickerInputKind.Cancel, esc.Event?.Kind);
    }

    [Fact]
    public void Injected_or_late_F2_passes_through()
    {
        Assert.Equal(FilterDecision.Pass, _filter.OnKey(KeyInput.Down, PickerInputFilter.VkF2, injected: true));
        Assert.Equal(FilterDecision.Pass, _filter.OnKey(KeyInput.Up, PickerInputFilter.VkF2, injected: true));
        Assert.False(_filter.IsPaused);

        _filter.Complete();
        Assert.Equal(FilterDecision.Pass, _filter.OnKey(KeyInput.Down, PickerInputFilter.VkF2, injected: false));
        Assert.False(_filter.IsPaused);
    }
}
