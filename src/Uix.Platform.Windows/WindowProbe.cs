using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Uix.Platform.Windows;

/// <summary>Result of <see cref="WindowProbe.Ping"/>.</summary>
public enum WindowResponse
{
    /// <summary>The window's thread processed the message in time.</summary>
    Responsive,

    /// <summary>The window's thread did not answer in time (hung or very busy).</summary>
    NotResponding,

    /// <summary>The window no longer exists.</summary>
    Gone,

    /// <summary>Could not be determined (e.g. blocked by UIPI); treat as responsive.</summary>
    Unknown,
}

/// <param name="Handle">Window handle.</param>
/// <param name="ProcessId">Owning process, 0 if unknown.</param>
public readonly record struct TopLevelWindow(nint Handle, int ProcessId);

/// <summary>Cheap Win32 checks that never touch UI Automation (safe on any thread, invariant 3 does not apply).</summary>
public static class WindowProbe
{
    /// <summary>
    /// Process that owns the window under a physical screen point (disabled windows such as the overlays are skipped by
    /// <c>WindowFromPoint</c>); 0 if there is none. Only a routing hint: UIA may report an element of another process.
    /// </summary>
    public static int ProcessIdAt(int x, int y)
    {
        var hwnd = PInvoke.WindowFromPoint(new System.Drawing.Point(x, y));
        return hwnd.IsNull ? 0 : ProcessIdOf(hwnd);
    }

    /// <summary>
    /// Owners of the window under a physical screen point (overlays skipped like <see cref="ProcessIdAt"/>): the hit window
    /// itself (the deepest child, e.g. a WebView2 or UWP CoreWindow of another process) and its top-level window. 0 = none.
    /// </summary>
    public static (int Window, int Root) ProcessIdsAt(int x, int y)
    {
        var hwnd = PInvoke.WindowFromPoint(new System.Drawing.Point(x, y));
        if (hwnd.IsNull)
        {
            return (0, 0);
        }

        var root = PInvoke.GetAncestor(hwnd, GET_ANCESTOR_FLAGS.GA_ROOT);
        return (ProcessIdOf(hwnd), root.IsNull ? 0 : ProcessIdOf(root));
    }

    /// <summary>Like <see cref="ProcessIdsAt"/>, plus the handle of the top-level window (0 = none).</summary>
    public static unsafe (int Window, int Root, nint RootWindow) OwnersAt(int x, int y)
    {
        var hwnd = PInvoke.WindowFromPoint(new System.Drawing.Point(x, y));
        if (hwnd.IsNull)
        {
            return (0, 0, 0);
        }

        var root = PInvoke.GetAncestor(hwnd, GET_ANCESTOR_FLAGS.GA_ROOT);
        return (ProcessIdOf(hwnd), root.IsNull ? 0 : ProcessIdOf(root), (nint)root.Value);
    }

    /// <summary>Top-level window (<c>GA_ROOT</c>) of a window; 0 if the handle is not a window (any more).</summary>
    public static unsafe nint RootWindowOf(nint windowHandle)
    {
        if (windowHandle == 0)
        {
            return 0;
        }

        var root = PInvoke.GetAncestor(new HWND(windowHandle), GET_ANCESTOR_FLAGS.GA_ROOT);
        return (nint)root.Value;
    }

    /// <summary>Process that owns the window, 0 if unknown.</summary>
    public static unsafe int ProcessIdOf(nint windowHandle) => ProcessIdOf(new HWND(windowHandle));

    /// <summary>
    /// Sends <c>WM_NULL</c> with a timeout (<c>SMTO_ABORTIFHUNG</c>): answers within microseconds for a live UI thread and
    /// returns after at most <paramref name="timeout"/> for a hung one (immediately if Windows already considers it hung).
    /// </summary>
    public static unsafe WindowResponse Ping(nint windowHandle, TimeSpan timeout)
    {
        if (windowHandle == 0)
        {
            return WindowResponse.Unknown;
        }

        var ok = PInvoke.SendMessageTimeout(
            new HWND(windowHandle), PInvoke.WM_NULL, default, default,
            SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG | SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_BLOCK,
            (uint)Math.Clamp(timeout.TotalMilliseconds, 1, int.MaxValue), null);
        if (ok != 0)
        {
            return WindowResponse.Responsive;
        }

        return (WIN32_ERROR)Marshal.GetLastPInvokeError() switch
        {
            WIN32_ERROR.ERROR_INVALID_WINDOW_HANDLE => WindowResponse.Gone,
            WIN32_ERROR.ERROR_ACCESS_DENIED => WindowResponse.Unknown,
            _ => WindowResponse.NotResponding, // ERROR_TIMEOUT, or 0 when SMTO_ABORTIFHUNG returned at once
        };
    }

    /// <summary>
    /// The top-level windows UIA lists below the desktop root, in z-order (top first): visible and not cloaked
    /// (cloaked = on another virtual desktop or a suspended UWP frame). Pure Win32, so a hung application cannot block it.
    /// </summary>
    public static unsafe IReadOnlyList<TopLevelWindow> TopLevelWindows()
    {
        var windows = new List<TopLevelWindow>();
        WNDENUMPROC collect = (hwnd, _) =>
        {
            try
            {
                if (!PInvoke.IsWindowVisible(hwnd))
                {
                    return true;
                }

                int cloaked = 0;
                if (PInvoke.DwmGetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, sizeof(int)).Succeeded && cloaked != 0)
                {
                    return true;
                }

                windows.Add(new TopLevelWindow(hwnd, ProcessIdOf(hwnd)));
            }
            catch (Exception)
            {
                // Never throw into the OS callback.
            }

            return true;
        };
        PInvoke.EnumWindows(collect, default);
        GC.KeepAlive(collect);
        return windows;
    }

    /// <summary>The deepest window under a physical screen point (overlays skipped like <see cref="ProcessIdAt"/>), 0 = none.</summary>
    public static nint WindowAt(int x, int y) => PInvoke.WindowFromPoint(new System.Drawing.Point(x, y));

    /// <summary>The window and its parents up to the top-level window (inclusive), innermost first; empty if it is gone.</summary>
    public static unsafe IReadOnlyList<nint> WindowAndAncestors(nint windowHandle)
    {
        var result = new List<nint>();
        var hwnd = new HWND(windowHandle);
        if (hwnd.IsNull || !PInvoke.IsWindow(hwnd))
        {
            return result;
        }

        var root = PInvoke.GetAncestor(hwnd, GET_ANCESTOR_FLAGS.GA_ROOT);
        for (var i = 0; i < 64 && !hwnd.IsNull; i++)
        {
            result.Add(hwnd);
            if (hwnd == root)
            {
                break;
            }

            hwnd = PInvoke.GetAncestor(hwnd, GET_ANCESTOR_FLAGS.GA_PARENT);
        }

        return result;
    }

    /// <summary>The window's rectangle (<c>GetWindowRect</c>, physical pixels in a per-monitor aware process); <c>null</c> if it is gone.</summary>
    public static ScreenRect? WindowRect(nint windowHandle)
    {
        var hwnd = new HWND(windowHandle);
        if (hwnd.IsNull || !PInvoke.GetWindowRect(hwnd, out var r))
        {
            return null;
        }

        return new ScreenRect(r.left, r.top, r.right - r.left, r.bottom - r.top);
    }

    /// <summary>
    /// The visible frame of a top-level window (<c>DWMWA_EXTENDED_FRAME_BOUNDS</c>, physical pixels for a PerMonitorV2-aware caller):
    /// without the invisible resize border that <see cref="WindowRect"/> includes (~7 px at 100 %; the pixels there belong to the
    /// windows behind). Falls back to <see cref="WindowRect"/>.
    /// </summary>
    public static unsafe ScreenRect? VisibleWindowRect(nint windowHandle)
    {
        var hwnd = new HWND(windowHandle);
        if (hwnd.IsNull)
        {
            return null;
        }

        RECT r;
        return PInvoke.DwmGetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_EXTENDED_FRAME_BOUNDS, &r, (uint)sizeof(RECT)).Succeeded && r.right > r.left && r.bottom > r.top
            ? new ScreenRect(r.left, r.top, r.right - r.left, r.bottom - r.top)
            : WindowRect(windowHandle);
    }

    /// <summary>The top-level window of a window (<c>GA_ROOT</c>; itself for a top-level window), 0 if it is gone.</summary>
    public static nint RootOf(nint windowHandle)
    {
        var hwnd = new HWND(windowHandle);
        return hwnd.IsNull || !PInvoke.IsWindow(hwnd) ? 0 : (nint)PInvoke.GetAncestor(hwnd, GET_ANCESTOR_FLAGS.GA_ROOT);
    }

    /// <summary>Owning process and window class of a live window; <c>null</c> if it no longer exists.</summary>
    public static unsafe (int ProcessId, string ClassName)? Describe(nint windowHandle)
    {
        var hwnd = new HWND(windowHandle);
        if (hwnd.IsNull || !PInvoke.IsWindow(hwnd))
        {
            return null;
        }

        const int capacity = 256;
        var buffer = stackalloc char[capacity];
        var length = PInvoke.GetClassName(hwnd, buffer, capacity);
        return (ProcessIdOf(hwnd), length > 0 ? new string(buffer, 0, length) : "");
    }

    internal static unsafe int ProcessIdOf(HWND hwnd)
    {
        uint pid = 0;
        return PInvoke.GetWindowThreadProcessId(hwnd, &pid) == 0 ? 0 : (int)pid;
    }
}
