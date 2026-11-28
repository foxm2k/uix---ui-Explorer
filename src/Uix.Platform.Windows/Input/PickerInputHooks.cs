using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Channels;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Uix.Platform.Windows.Input;

/// <summary>
/// WH_MOUSE_LL + WH_KEYBOARD_LL hooks for one picker session, installed on the <see cref="Win32UiThread"/>.
/// Callbacks only run the <see cref="PickerInputFilter"/> and write to channels (CLAUDE.md invariant 4).
/// </summary>
public sealed class PickerInputHooks : IAsyncDisposable
{
    /// <summary>Upper bound for waiting on a pending button-up/key-up before the hooks are removed anyway.</summary>
    public static readonly TimeSpan ReleaseGracePeriod = TimeSpan.FromMilliseconds(500);

    private readonly Win32UiThread _ui;
    private readonly PickerInputFilter _filter = new();
    private readonly Channel<PickerInputEvent> _moves = Channel.CreateBounded<PickerInputEvent>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });
    private readonly Channel<PickerInputEvent> _events = Channel.CreateUnbounded<PickerInputEvent>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly TaskCompletionSource _uninstalled = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Delegates must stay referenced while the hooks are installed.
    private HOOKPROC? _mouseProc;
    private HOOKPROC? _keyboardProc;
    private HHOOK _mouseHook;
    private HHOOK _keyboardHook;
    private bool _stopRequested;

    private PickerInputHooks(Win32UiThread ui) => _ui = ui;

    /// <summary>Latest mouse position only (older moves are dropped).</summary>
    public ChannelReader<PickerInputEvent> Moves => _moves.Reader;

    /// <summary>Click and cancel events, in order.</summary>
    public ChannelReader<PickerInputEvent> Events => _events.Reader;

    /// <summary>Completes when both hooks have been removed.</summary>
    public Task Uninstalled => _uninstalled.Task;

    public static async Task<PickerInputHooks> InstallAsync(Win32UiThread ui)
    {
        ArgumentNullException.ThrowIfNull(ui);
        var hooks = new PickerInputHooks(ui);
        await ui.InvokeAsync(hooks.InstallOnUiThread).ConfigureAwait(false);
        return hooks;
    }

    /// <summary>
    /// Stops producing events and removes the hooks as soon as pending releases were swallowed
    /// (at most <see cref="ReleaseGracePeriod"/>).
    /// </summary>
    public async Task StopAsync()
    {
        try
        {
            await _ui.InvokeAsync(() =>
            {
                _stopRequested = true;
                _filter.Complete();
                if (!_filter.HasPendingRelease)
                {
                    UninstallOnUiThread();
                }
            }).ConfigureAwait(false);

            if (!_uninstalled.Task.IsCompleted)
            {
                var first = await Task.WhenAny(_uninstalled.Task, Task.Delay(ReleaseGracePeriod)).ConfigureAwait(false);
                if (first != _uninstalled.Task)
                {
                    await _ui.InvokeAsync(UninstallOnUiThread).ConfigureAwait(false);
                }
            }
        }
        catch (ObjectDisposedException)
        {
            // UI thread is gone; Windows removed the hooks with it.
            CompleteChannels();
            _uninstalled.TrySetResult();
        }

        await _uninstalled.Task.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private void InstallOnUiThread()
    {
        var hInstance = NativeConstants.CurrentModuleInstance;

        _mouseProc = MouseProc;
        _keyboardProc = KeyboardProc;

        _mouseHook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_MOUSE_LL, _mouseProc, hInstance, 0);
        if (_mouseHook.IsNull)
        {
            throw new Win32Exception();
        }

        _keyboardHook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, _keyboardProc, hInstance, 0);
        if (_keyboardHook.IsNull)
        {
            var error = new Win32Exception();
            PInvoke.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = default;
            throw error;
        }
    }

    private void UninstallOnUiThread()
    {
        if (!_mouseHook.IsNull)
        {
            PInvoke.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = default;
        }

        if (!_keyboardHook.IsNull)
        {
            PInvoke.UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = default;
        }

        CompleteChannels();
        _uninstalled.TrySetResult();
    }

    private void CompleteChannels()
    {
        _moves.Writer.TryComplete();
        _events.Writer.TryComplete();
    }

    private unsafe LRESULT MouseProc(int code, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (code >= 0)
            {
                MouseInput? input = (uint)wParam.Value switch
                {
                    PInvoke.WM_MOUSEMOVE => MouseInput.Move,
                    PInvoke.WM_LBUTTONDOWN => MouseInput.LeftDown,
                    PInvoke.WM_LBUTTONUP => MouseInput.LeftUp,
                    _ => null,
                };

                if (input is { } mouse)
                {
                    var info = (MSLLHOOKSTRUCT*)lParam.Value;
                    var injected = (info->flags & PInvoke.LLMHF_INJECTED) != 0;
                    var decision = _filter.OnMouse(mouse, info->pt.X, info->pt.Y, injected);
                    if (Apply(decision))
                    {
                        return new LRESULT(1);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            // Never let an exception escape into the OS hook chain.
            Trace.TraceError($"PickerInputHooks: mouse hook failed: {ex}");
        }

        return PInvoke.CallNextHookEx(HHOOK.Null, code, wParam, lParam);
    }

    private unsafe LRESULT KeyboardProc(int code, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (code >= 0)
            {
                KeyInput? input = (uint)wParam.Value switch
                {
                    PInvoke.WM_KEYDOWN or PInvoke.WM_SYSKEYDOWN => KeyInput.Down,
                    PInvoke.WM_KEYUP or PInvoke.WM_SYSKEYUP => KeyInput.Up,
                    _ => null,
                };

                if (input is { } key)
                {
                    var info = (KBDLLHOOKSTRUCT*)lParam.Value;
                    var injected = (info->flags & KBDLLHOOKSTRUCT_FLAGS.LLKHF_INJECTED) != 0;
                    var decision = _filter.OnKey(key, (int)info->vkCode, injected);
                    if (Apply(decision))
                    {
                        return new LRESULT(1);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError($"PickerInputHooks: keyboard hook failed: {ex}");
        }

        return PInvoke.CallNextHookEx(HHOOK.Null, code, wParam, lParam);
    }

    /// <returns>Whether to swallow the input.</returns>
    private bool Apply(FilterDecision decision)
    {
        if (decision.Event is { } e)
        {
            _ = e.Kind == PickerInputKind.Move ? _moves.Writer.TryWrite(e) : _events.Writer.TryWrite(e);
        }

        if (_stopRequested && !_filter.HasPendingRelease && !_uninstalled.Task.IsCompleted)
        {
            // Last pending release was just swallowed: remove the hooks after this callback returns.
            _ui.Post(UninstallOnUiThread);
        }

        return decision.Swallow;
    }
}
