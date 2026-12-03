using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Channels;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Uix.Platform.Windows.Input;

/// <summary>A physical (not injected) input seen by <see cref="UserInputWatch"/>.</summary>
/// <param name="Tick"><see cref="Environment.TickCount64"/> when the hook saw it.</param>
public readonly record struct PhysicalInput(long Tick, bool IsKeyboard);

/// <summary>
/// Low-level mouse and keyboard hooks that notice <b>physical</b> input (SPEC-PHASE4 §5.9): injected events
/// (<c>LLMHF_INJECTED</c>, <c>LLKHF_INJECTED</c>) are ignored. Probe P3: <c>GetLastInputInfo</c> also counts injected input, so
/// the time of the last physical input comes from here. The callbacks only classify, store the time stamp and write to a channel
/// (CLAUDE.md invariant 4); they never swallow anything. Installed on a <see cref="Win32UiThread"/> for the duration of a
/// hardware action (daemon) or a test (idle check, "user interfered").
/// </summary>
public sealed class UserInputWatch : IAsyncDisposable
{
    private readonly Win32UiThread _ui;
    private readonly Channel<PhysicalInput> _events = Channel.CreateBounded<PhysicalInput>(
        new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest, SingleWriter = true });
    private readonly long _started = Environment.TickCount64;
    private HOOKPROC? _mouseProc;
    private HOOKPROC? _keyboardProc;
    private HHOOK _mouseHook;
    private HHOOK _keyboardHook;
    private long _lastPhysical;
    private int _count;
    private int _disposed;

    private UserInputWatch(Win32UiThread ui) => _ui = ui;

    /// <summary>Physical inputs since the watch started (newest kept when the reader is slow).</summary>
    public ChannelReader<PhysicalInput> Events => _events.Reader;

    /// <summary>How many physical inputs were seen.</summary>
    public int Count => Volatile.Read(ref _count);

    /// <summary>Tick of the last physical input, or of the start of the watch if there was none (conservative idle time).</summary>
    public long LastPhysicalTick
    {
        get
        {
            var last = Volatile.Read(ref _lastPhysical);
            return last == 0 ? _started : last;
        }
    }

    /// <summary>Time since the last physical input (or since the start of the watch).</summary>
    public TimeSpan IdleTime => TimeSpan.FromMilliseconds(Environment.TickCount64 - LastPhysicalTick);

    /// <summary>Whether physical input arrived after <paramref name="tick"/>.</summary>
    public bool InputSince(long tick) => Volatile.Read(ref _lastPhysical) > tick;

    public static async Task<UserInputWatch> StartAsync(Win32UiThread ui)
    {
        ArgumentNullException.ThrowIfNull(ui);
        var watch = new UserInputWatch(ui);
        await ui.InvokeAsync(watch.Install).ConfigureAwait(false);
        return watch;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await _ui.InvokeAsync(Uninstall).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // The UI thread is gone; Windows removed the hooks with it.
        }

        _events.Writer.TryComplete();
    }

    private void Install()
    {
        var instance = NativeConstants.CurrentModuleInstance;
        _mouseProc = MouseProc;
        _keyboardProc = KeyboardProc;
        _mouseHook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_MOUSE_LL, _mouseProc, instance, 0);
        if (_mouseHook.IsNull)
        {
            throw new Win32Exception();
        }

        _keyboardHook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, _keyboardProc, instance, 0);
        if (_keyboardHook.IsNull)
        {
            var error = new Win32Exception();
            PInvoke.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = default;
            throw error;
        }
    }

    private void Uninstall()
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
    }

    private unsafe LRESULT MouseProc(int code, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (code >= 0)
            {
                var info = (MSLLHOOKSTRUCT*)lParam.Value;
                if ((info->flags & (PInvoke.LLMHF_INJECTED | PInvoke.LLMHF_LOWER_IL_INJECTED)) == 0)
                {
                    Record(isKeyboard: false);
                }
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError($"UserInputWatch: mouse hook failed: {ex}");
        }

        return PInvoke.CallNextHookEx(HHOOK.Null, code, wParam, lParam);
    }

    private unsafe LRESULT KeyboardProc(int code, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (code >= 0)
            {
                var info = (KBDLLHOOKSTRUCT*)lParam.Value;
                if ((info->flags & (KBDLLHOOKSTRUCT_FLAGS.LLKHF_INJECTED | KBDLLHOOKSTRUCT_FLAGS.LLKHF_LOWER_IL_INJECTED)) == 0)
                {
                    Record(isKeyboard: true);
                }
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError($"UserInputWatch: keyboard hook failed: {ex}");
        }

        return PInvoke.CallNextHookEx(HHOOK.Null, code, wParam, lParam);
    }

    private void Record(bool isKeyboard)
    {
        var tick = Environment.TickCount64;
        Volatile.Write(ref _lastPhysical, tick);
        Interlocked.Increment(ref _count);
        _events.Writer.TryWrite(new PhysicalInput(tick, isKeyboard));
    }
}
