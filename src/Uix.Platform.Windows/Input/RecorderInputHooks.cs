using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Channels;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Uix.Platform.Windows.Input;

public enum RecorderInputKind
{
    Move,
    MouseDown,
    MouseUp,
    KeyDown,
    KeyUp,
}

public enum RecorderMouseButton
{
    None,
    Left,
    Right,
    Middle,
}

/// <summary>
/// One physical input seen by the recorder hooks (S27). Keys carry only the virtual key, scan code and layout – never a character:
/// characters are translated later and only for fields classified as not sensitive (SPEC-PHASE5 §6.2, D14).
/// </summary>
/// <param name="TimeMs">The hook's timestamp (milliseconds since system start, wraps after 49.7 days).</param>
/// <param name="KeyboardLayout">Keys: the layout (HKL) of the foreground window's thread at the time of the key.</param>
/// <param name="ForegroundWindow">Keys: the foreground window at the time of the key.</param>
public readonly record struct RecorderInputEvent(
    RecorderInputKind Kind,
    long TimeMs,
    int X = 0,
    int Y = 0,
    RecorderMouseButton Button = RecorderMouseButton.None,
    int VirtualKey = 0,
    int ScanCode = 0,
    bool Extended = false,
    nint KeyboardLayout = 0,
    nint ForegroundWindow = 0);

/// <summary>
/// WH_MOUSE_LL + WH_KEYBOARD_LL hooks of one recording, installed on the <see cref="Win32UiThread"/> (S27). Unlike the picker's
/// hooks they never swallow or inject input (CLAUDE.md invariant 23): the callbacks only filter, write to channels and pass every
/// event on (invariant 4). Injected input (<c>LLMHF_INJECTED</c>, also lower-IL injection) is ignored – except, for in-process
/// tests only, input whose <c>dwExtraInfo</c> carries <see cref="TestMarker"/> when the hooks were installed with
/// <c>acceptTestMarker</c> (the daemon never does that).
/// </summary>
public sealed class RecorderInputHooks
{
    /// <summary><c>dwExtraInfo</c> of simulated input that in-process tests may let through ("UIXR").</summary>
    public const nuint TestMarker = 0x55495852;

    private readonly Win32UiThread _ui;
    private readonly bool _acceptTestMarker;
    private readonly Channel<RecorderInputEvent> _moves = Channel.CreateBounded<RecorderInputEvent>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });
    private readonly Channel<RecorderInputEvent> _events = Channel.CreateUnbounded<RecorderInputEvent>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

    // Delegates must stay referenced while the hooks are installed.
    private HOOKPROC? _mouseProc;
    private HOOKPROC? _keyboardProc;
    private HHOOK _mouseHook;
    private HHOOK _keyboardHook;
    private bool _stopped;

    private RecorderInputHooks(Win32UiThread ui, bool acceptTestMarker)
    {
        _ui = ui;
        _acceptTestMarker = acceptTestMarker;
    }

    /// <summary>Latest mouse position only (older moves are dropped).</summary>
    public ChannelReader<RecorderInputEvent> Moves => _moves.Reader;

    /// <summary>Button and key events, in order.</summary>
    public ChannelReader<RecorderInputEvent> Events => _events.Reader;

    public static async Task<RecorderInputHooks> InstallAsync(Win32UiThread ui, bool acceptTestMarker = false)
    {
        ArgumentNullException.ThrowIfNull(ui);
        var hooks = new RecorderInputHooks(ui, acceptTestMarker);
        await ui.InvokeAsync(hooks.InstallOnUiThread).ConfigureAwait(false);
        return hooks;
    }

    /// <summary>Removes both hooks at once (nothing is held back, so there is nothing to wait for) and completes the channels.</summary>
    public async Task StopAsync()
    {
        try
        {
            await _ui.InvokeAsync(UninstallOnUiThread).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // UI thread is gone; Windows removed the hooks with it.
            CompleteChannels();
        }
    }

    /// <summary>Whether an event with these flags and extra info counts as physical input.</summary>
    internal static bool Accept(bool injected, nuint extraInfo, bool acceptTestMarker) => !injected || (acceptTestMarker && extraInfo == TestMarker);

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
        _stopped = true;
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
            if (code >= 0 && !_stopped)
            {
                var message = (uint)wParam.Value;
                (RecorderInputKind Kind, RecorderMouseButton Button)? input = message switch
                {
                    PInvoke.WM_MOUSEMOVE => (RecorderInputKind.Move, RecorderMouseButton.None),
                    PInvoke.WM_LBUTTONDOWN => (RecorderInputKind.MouseDown, RecorderMouseButton.Left),
                    PInvoke.WM_LBUTTONUP => (RecorderInputKind.MouseUp, RecorderMouseButton.Left),
                    PInvoke.WM_RBUTTONDOWN => (RecorderInputKind.MouseDown, RecorderMouseButton.Right),
                    PInvoke.WM_RBUTTONUP => (RecorderInputKind.MouseUp, RecorderMouseButton.Right),
                    PInvoke.WM_MBUTTONDOWN => (RecorderInputKind.MouseDown, RecorderMouseButton.Middle),
                    PInvoke.WM_MBUTTONUP => (RecorderInputKind.MouseUp, RecorderMouseButton.Middle),
                    _ => null,
                };

                if (input is { } mouse)
                {
                    var info = (MSLLHOOKSTRUCT*)lParam.Value;
                    var injected = (info->flags & (PInvoke.LLMHF_INJECTED | PInvoke.LLMHF_LOWER_IL_INJECTED)) != 0;
                    if (Accept(injected, info->dwExtraInfo, _acceptTestMarker))
                    {
                        var e = new RecorderInputEvent(mouse.Kind, info->time, info->pt.X, info->pt.Y, mouse.Button);
                        _ = mouse.Kind == RecorderInputKind.Move ? _moves.Writer.TryWrite(e) : _events.Writer.TryWrite(e);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            // Never let an exception escape into the OS hook chain.
            Trace.TraceError($"RecorderInputHooks: mouse hook failed: {ex}");
        }

        return PInvoke.CallNextHookEx(HHOOK.Null, code, wParam, lParam);
    }

    private unsafe LRESULT KeyboardProc(int code, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (code >= 0 && !_stopped)
            {
                RecorderInputKind? kind = (uint)wParam.Value switch
                {
                    PInvoke.WM_KEYDOWN or PInvoke.WM_SYSKEYDOWN => RecorderInputKind.KeyDown,
                    PInvoke.WM_KEYUP or PInvoke.WM_SYSKEYUP => RecorderInputKind.KeyUp,
                    _ => null,
                };

                if (kind is { } k)
                {
                    var info = (KBDLLHOOKSTRUCT*)lParam.Value;
                    var injected = (info->flags & (KBDLLHOOKSTRUCT_FLAGS.LLKHF_INJECTED | KBDLLHOOKSTRUCT_FLAGS.LLKHF_LOWER_IL_INJECTED)) != 0;
                    if (Accept(injected, info->dwExtraInfo, _acceptTestMarker))
                    {
                        var foreground = PInvoke.GetForegroundWindow();
                        nint layout = 0;
                        if (k == RecorderInputKind.KeyDown && !foreground.IsNull)
                        {
                            var thread = PInvoke.GetWindowThreadProcessId(foreground, out _);
                            layout = (nint)PInvoke.GetKeyboardLayout(thread).Value;
                        }

                        _events.Writer.TryWrite(new RecorderInputEvent(
                            k, info->time, VirtualKey: (int)info->vkCode, ScanCode: (int)info->scanCode,
                            Extended: (info->flags & KBDLLHOOKSTRUCT_FLAGS.LLKHF_EXTENDED) != 0,
                            KeyboardLayout: layout, ForegroundWindow: (nint)foreground.Value));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError($"RecorderInputHooks: keyboard hook failed: {ex}");
        }

        return PInvoke.CallNextHookEx(HHOOK.Null, code, wParam, lParam);
    }
}
