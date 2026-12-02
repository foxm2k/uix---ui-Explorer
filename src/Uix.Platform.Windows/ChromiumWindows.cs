using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Uix.Platform.Windows;

/// <summary>
/// A Chromium render widget (<c>Chrome_RenderWidgetHostHWND</c>): the window that shows the web content of one tab or WebView.
/// </summary>
/// <param name="Handle">The render widget window.</param>
/// <param name="ProcessId">Owner: the browser process (sandboxed renderers own no windows).</param>
/// <param name="AttachWindow">
/// The outermost window of the same process that contains the widget (Edge/Chrome: the top-level browser window; WebView2: its
/// <c>Chrome_WidgetWin_*</c> child inside the host application). Since Chromium hangs its UI Automation fragment below the Views
/// tree of that window, it is the closest ancestor with an own UIA element (SPEC-PHASE3 §3.4 attach point).
/// </param>
/// <param name="Visible">The widget and all its ancestors are visible (background tabs keep a hidden widget).</param>
/// <param name="Client">Client area in physical screen pixels: the page's viewport.</param>
public readonly record struct ChromiumRenderWidget(nint Handle, int ProcessId, nint AttachWindow, bool Visible, ScreenRect Client);

/// <summary>Enumerates Chromium render widgets with plain Win32 (no call into the target, safe on any thread).</summary>
public static class ChromiumWindows
{
    public const string RenderWidgetClass = "Chrome_RenderWidgetHostHWND";

    /// <summary>All render widgets below the visible top-level windows of the desktop.</summary>
    public static IReadOnlyList<ChromiumRenderWidget> RenderWidgets()
    {
        var result = new List<ChromiumRenderWidget>();
        foreach (var top in WindowProbe.TopLevelWindows())
        {
            Collect(top.Handle, result);
        }

        return result;
    }

    /// <summary>Render widgets that are <paramref name="window"/> itself or lie below it.</summary>
    public static IReadOnlyList<ChromiumRenderWidget> RenderWidgetsBelow(nint window)
    {
        var result = new List<ChromiumRenderWidget>();
        if (window != 0 && PInvoke.IsWindow(new HWND(window)))
        {
            if (ClassOf(new HWND(window)) == RenderWidgetClass && Describe(new HWND(window)) is { } self)
            {
                result.Add(self);
            }

            Collect(window, result);
        }

        return result;
    }

    /// <summary><paramref name="window"/> is <paramref name="ancestor"/> or one of its descendants (parent chain, not owners).</summary>
    public static bool IsSelfOrDescendant(nint window, nint ancestor) =>
        window != 0 && ancestor != 0 && WindowProbe.WindowAndAncestors(window).Contains(ancestor);

    /// <summary>Window rectangle in physical pixels, <c>null</c> if the window is gone.</summary>
    public static ScreenRect? WindowBounds(nint window)
    {
        if (window == 0 || !PInvoke.GetWindowRect(new HWND(window), out var r))
        {
            return null;
        }

        return new ScreenRect(r.left, r.top, r.right - r.left, r.bottom - r.top);
    }

    /// <summary>Window class name, empty if the window is gone.</summary>
    public static string ClassName(nint window) => window == 0 ? "" : ClassOf(new HWND(window));

    private static void Collect(nint parent, List<ChromiumRenderWidget> result)
    {
        var found = new List<HWND>();
        WNDENUMPROC collect = (hwnd, _) =>
        {
            try
            {
                if (ClassOf(hwnd) == RenderWidgetClass)
                {
                    found.Add(hwnd);
                }
            }
            catch (Exception)
            {
                // Never throw into the OS callback.
            }

            return true;
        };
        PInvoke.EnumChildWindows(new HWND(parent), collect, default); // recursive: all descendants
        GC.KeepAlive(collect);
        foreach (var hwnd in found)
        {
            if (Describe(hwnd) is { } widget)
            {
                result.Add(widget);
            }
        }
    }

    private static ChromiumRenderWidget? Describe(HWND hwnd)
    {
        var pid = WindowProbe.ProcessIdOf(hwnd);
        if (pid == 0 || !PInvoke.GetClientRect(hwnd, out var client))
        {
            return null;
        }

        var origin = new System.Drawing.Point(0, 0);
        if (!PInvoke.ClientToScreen(hwnd, ref origin))
        {
            return null;
        }

        // Outermost ancestor of the same process (stops at the top-level window).
        var attach = hwnd;
        var root = PInvoke.GetAncestor(hwnd, GET_ANCESTOR_FLAGS.GA_ROOT);
        for (var current = hwnd; !current.IsNull && current != root;)
        {
            var parent = PInvoke.GetAncestor(current, GET_ANCESTOR_FLAGS.GA_PARENT);
            if (parent.IsNull || WindowProbe.ProcessIdOf(parent) != pid)
            {
                break;
            }

            attach = parent;
            current = parent;
        }

        return new ChromiumRenderWidget(
            hwnd, pid, attach, PInvoke.IsWindowVisible(hwnd),
            new ScreenRect(origin.X, origin.Y, client.right - client.left, client.bottom - client.top));
    }

    private static unsafe string ClassOf(HWND hwnd)
    {
        const int capacity = 256;
        var buffer = stackalloc char[capacity];
        var length = PInvoke.GetClassName(hwnd, buffer, capacity);
        return length > 0 ? new string(buffer, 0, length) : "";
    }
}
