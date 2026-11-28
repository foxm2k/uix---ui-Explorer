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
}
