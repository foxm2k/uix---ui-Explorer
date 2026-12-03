using Uix.Core.Actions;
using Uix.Daemon.Actions;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Input;

namespace Uix.Daemon.Windows;

/// <summary>
/// Real hardware input: <c>SendInput</c> on the thread <c>Uix.Input</c>, the physical-input hooks on the daemon's Win32 UI thread
/// (only while an action runs), foreground and keyboard state via Win32. Created only by a daemon with actions.
/// </summary>
public sealed class WindowsHardwarePlatform(Win32UiThread ui) : IHardwarePlatform, IDisposable
{
    private readonly InputThread _input = new();
    private readonly InputInjector _injector = new();

    public bool IsDesktopLocked() => ForegroundControl.IsDesktopLocked();

    public int ForegroundProcessId() => ForegroundControl.ForegroundProcessId();

    public bool TrySetForeground(long topLevelWindow) => ForegroundControl.TrySetForeground((nint)topLevelWindow);

    public ActionPoint CursorPosition()
    {
        var point = ForegroundControl.CursorPosition();
        return new ActionPoint(point.X, point.Y);
    }

    public bool UserHoldsModifier() => KeyboardState.AnyModifierHeld();

    public async Task<IUserInputMonitor> WatchAsync() => new Monitor(await UserInputWatch.StartAsync(ui).ConfigureAwait(false));

    public Task<int> InjectAsync(IReadOnlyList<NativeInput> batch) => _input.InvokeAsync(() => _injector.Inject(batch));

    public void Dispose() => _input.Dispose();

    private sealed class Monitor(UserInputWatch watch) : IUserInputMonitor
    {
        public int Count => watch.Count;

        public ValueTask DisposeAsync() => watch.DisposeAsync();
    }
}
