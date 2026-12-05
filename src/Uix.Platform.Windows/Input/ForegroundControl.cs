using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.StationsAndDesktops;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Uix.Platform.Windows.Input;

/// <summary>
/// Foreground, cursor and desktop facts for hardware input (SPEC-PHASE4 §5.9, decision D1). Only clean ways: no
/// <c>AttachThreadInput</c>, no simulated Alt press, no <c>SwitchToThisWindow</c>. Never calls into a target app except the
/// <c>WM_NCHITTEST</c> probe (<c>SendMessageTimeout</c>, abort if hung).
/// </summary>
public static class ForegroundControl
{
    private const int CaptionProbeTimeoutMs = 250;

    /// <summary>The foreground window (0 = none, e.g. while switching or on the secure desktop).</summary>
    public static nint ForegroundWindow() => PInvoke.GetForegroundWindow();

    /// <summary>Process of the foreground window (0 = none).</summary>
    public static int ForegroundProcessId()
    {
        var window = PInvoke.GetForegroundWindow();
        return window.IsNull ? 0 : WindowProbe.ProcessIdOf(window);
    }

    /// <summary>
    /// Process of the window with the keyboard focus in the foreground thread (<c>GetGUIThreadInfo().hwndFocus</c>): an embedded
    /// child process (e.g. a WebView or a plug-in window) instead of its host; the foreground window's process if no focus window is
    /// known (0 = none).
    /// </summary>
    public static unsafe int FocusProcessId()
    {
        var foreground = PInvoke.GetForegroundWindow();
        if (foreground.IsNull)
        {
            return 0;
        }

        var thread = PInvoke.GetWindowThreadProcessId(foreground, null);
        var info = new GUITHREADINFO { cbSize = (uint)sizeof(GUITHREADINFO) };
        if (thread != 0 && PInvoke.GetGUIThreadInfo(thread, ref info) && !info.hwndFocus.IsNull)
        {
            var focusProcess = WindowProbe.ProcessIdOf(info.hwndFocus);
            if (focusProcess != 0)
            {
                return focusProcess;
            }
        }

        return WindowProbe.ProcessIdOf(foreground);
    }

    /// <summary>
    /// <c>SetForegroundWindow</c> on a top-level window and whether it is in front afterwards. From a background process this
    /// normally fails (probe P1): Windows only flashes the taskbar button.
    /// </summary>
    public static bool TrySetForeground(nint topLevelWindow)
    {
        if (topLevelWindow == 0)
        {
            return false;
        }

        var window = new HWND(topLevelWindow);
        PInvoke.SetForegroundWindow(window);
        var foreground = PInvoke.GetForegroundWindow();
        return !foreground.IsNull && PInvoke.GetAncestor(foreground, GET_ANCESTOR_FLAGS.GA_ROOT) == window;
    }

    /// <summary>
    /// Whether the window reports <c>HTCAPTION</c> for this physical point (dead title-bar area, D1 step 4). A hung window or
    /// any other hit code is "no".
    /// </summary>
    public static unsafe bool IsCaptionAt(nint topLevelWindow, int x, int y)
    {
        if (topLevelWindow == 0 || x is < short.MinValue or > short.MaxValue || y is < short.MinValue or > short.MaxValue)
        {
            return false;
        }

        using var dpi = PerMonitorScope.Enter();
        var lParam = (nint)(((y & 0xFFFF) << 16) | (x & 0xFFFF));
        nuint result;
        var ok = PInvoke.SendMessageTimeout(
            new HWND(topLevelWindow), PInvoke.WM_NCHITTEST, default, lParam,
            SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG | SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_BLOCK, CaptionProbeTimeoutMs, &result);
        return ok != 0 && (int)result == (int)PInvoke.HTCAPTION;
    }

    /// <summary>The cursor in physical pixels.</summary>
    public static ScreenPoint CursorPosition()
    {
        using var dpi = PerMonitorScope.Enter();
        return PInvoke.GetCursorPos(out var point) ? new ScreenPoint(point.X, point.Y) : new ScreenPoint(int.MinValue, int.MinValue);
    }

    /// <summary>
    /// Whether the input desktop is not the user's normal desktop: locked workstation, UAC or sign-in screen (SPEC-PHASE4 §5.9
    /// <c>desktopLocked</c>). If the input desktop cannot be opened at all, that is the secure desktop as well.
    /// </summary>
    public static unsafe bool IsDesktopLocked()
    {
        var desktop = PInvoke.OpenInputDesktop(0, false, (DESKTOP_ACCESS_FLAGS)0x0001 /* DESKTOP_READOBJECTS */);
        if (desktop.IsNull)
        {
            return true;
        }

        var buffer = stackalloc char[64];
        try
        {
            uint needed;
            if (!PInvoke.GetUserObjectInformation((HANDLE)desktop.Value, USER_OBJECT_INFORMATION_INDEX.UOI_NAME, buffer, 63 * sizeof(char), &needed))
            {
                return true;
            }
        }
        finally
        {
            PInvoke.CloseDesktop(desktop);
        }

        var name = new string(buffer);
        return !string.Equals(name, "Default", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Physical keyboard and mouse button state (<c>GetAsyncKeyState</c>).</summary>
public static class KeyboardState
{
    private static readonly ushort[] s_modifiers = [KeyboardMap.Control, KeyboardMap.Shift, KeyboardMap.Menu, KeyboardMap.LeftWindows, KeyboardMap.RightWindows];

    /// <summary>The user holds Ctrl, Shift, Alt or a Windows key: a hardware action would combine with it (SPEC-PHASE4 §5.4).</summary>
    public static bool AnyModifierHeld() => s_modifiers.Any(IsDown);

    /// <summary>Every virtual key (including mouse buttons) that is down right now – empty after every hardware action.</summary>
    public static IReadOnlyList<int> PressedKeys()
    {
        var pressed = new List<int>();
        for (var vk = 1; vk < 255; vk++)
        {
            if (IsDown((ushort)vk))
            {
                pressed.Add(vk);
            }
        }

        return pressed;
    }

    public static bool IsDown(ushort virtualKey) => (PInvoke.GetAsyncKeyState(virtualKey) & 0x8000) != 0;
}
