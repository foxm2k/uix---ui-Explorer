using System.Threading.Channels;
using Uix.Daemon.Picker;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Input;
using Uix.Platform.Windows.Overlay;

namespace Uix.Daemon.Windows;

/// <summary>Real picker platform: low-level hooks and the highlight overlay on the Win32 UI thread.</summary>
public sealed class WindowsPickerPlatform(Win32UiThread ui, HighlightOverlay overlay) : IPickerPlatform
{
    public async Task<IPickerInput> StartInputAsync() => new HooksInput(await PickerInputHooks.InstallAsync(ui).ConfigureAwait(false));

    public Task ShowHighlightAsync(ScreenRect bounds, string label) => overlay.ShowAsync(bounds, label);

    public Task HideHighlightAsync() => overlay.HideAsync();

    private sealed class HooksInput(PickerInputHooks hooks) : IPickerInput
    {
        public ChannelReader<PickerInputEvent> Moves => hooks.Moves;

        public ChannelReader<PickerInputEvent> Events => hooks.Events;

        public Task StopAsync() => hooks.StopAsync();
    }
}
