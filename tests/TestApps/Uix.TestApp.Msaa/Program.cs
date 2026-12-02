using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Uix.Driver.Msaa.Interop;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.WindowsAndMessaging;

[assembly: DisableRuntimeMarshalling]

namespace Uix.TestApp.Msaa;

/// <summary>
/// MSAA/IA2 TestApp (S16): a raw Win32 window (no UIA provider, no framework) whose client object is served by own COM objects
/// via <c>WM_GETOBJECT</c> → <c>LresultFromObject</c>. Content (client pixels):
/// <list type="bullet">
/// <item><c>Speichern</c>: push-button with IA2 (uniqueID -101, attributes <c>id:save;data-testid:save\;button;empty:;</c>)</item>
/// <item><c>Abbrechen</c>: push-button, plain MSAA (no IA2)</item>
/// <item><c>Rechnungen</c>: list with IA2 (<c>id:invoices</c>) and three simple list items (child ids 1–3)</item>
/// <item>groupings <c>Kopf</c> and <c>Fuß</c>, each with a push-button <c>OK</c> (same name twice)</item>
/// <item>a simple static text <c>Status: bereit</c> (child id 6 of the client) and an IA2 heading <c>Übersicht</c></item>
/// </list>
/// With <c>--child-window</c> a standard <c>BUTTON</c> child window <c>Hilfe</c> (own HWND, served by oleacc's proxies) follows as the
/// last child of the client object (S16 review: elements of child windows).
/// Arguments: <c>--topmost</c>, <c>--position x,y</c>, <c>--dpi-unaware</c>, <c>--child-window</c>, <c>--events &lt;prefix&gt;</c> (named events
/// <c>&lt;prefix&gt;.hang</c>: the UI thread sleeps <c>--hang-ms</c> (default 8000); <c>.slow</c>: the help getter of
/// <c>Speichern</c> blocks as long; <c>.remove</c>: <c>Speichern</c> becomes defunct and leaves the tree, the first invoice goes).
/// </summary>
internal static unsafe class Program
{
    private const uint WmHang = PInvoke.WM_APP + 1;
    private const uint WmSlow = PInvoke.WM_APP + 2;
    private const uint WmRemove = PInvoke.WM_APP + 3;
    private const int ObjIdClient = -4;

    private static Accessible s_root = null!;
    private static nint s_rootUnknown;
    private static int s_hangMilliseconds = 8000;

    public static HWND Window { get; private set; }

    /// <summary>Screen position of the client area's top-left corner.</summary>
    public static System.Drawing.Point ClientOrigin()
    {
        var point = new System.Drawing.Point(0, 0);
        PInvoke.ClientToScreen(Window, &point);
        return point;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        var topmost = args.Contains("--topmost");
        var (x, y) = (200, 200);
        string? events = null;
        for (var i = 0; i < args.Length - 1; i++)
        {
            switch (args[i])
            {
                case "--position":
                    var parts = args[i + 1].Split(',');
                    (x, y) = (int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture));
                    break;
                case "--events":
                    events = args[i + 1];
                    break;
                case "--hang-ms":
                    s_hangMilliseconds = int.Parse(args[i + 1], CultureInfo.InvariantCulture);
                    Accessible2.SlowHelpMilliseconds = s_hangMilliseconds;
                    break;
            }
        }

        if (!args.Contains("--dpi-unaware"))
        {
            PInvoke.SetProcessDpiAwarenessContext((DPI_AWARENESS_CONTEXT)(nint)(-4)); // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
        }

        s_root = BuildContent();
        s_rootUnknown = new StrategyBasedComWrappers().GetOrCreateComInterfaceForObject(s_root, CreateComInterfaceFlags.None);

        var instance = PInvoke.GetModuleHandle((char*)null);
        fixed (char* className = "UixMsaaTestApp")
        fixed (char* title = "Uix MSAA TestApp")
        {
            var windowClass = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &WindowProc,
                hInstance = (HINSTANCE)instance.Value,
                lpszClassName = className,
                hbrBackground = (HBRUSH)(nint)6, // COLOR_WINDOW + 1
            };
            if (PInvoke.RegisterClassEx(&windowClass) == 0)
            {
                return 1;
            }

            Window = PInvoke.CreateWindowEx(
                topmost ? WINDOW_EX_STYLE.WS_EX_TOPMOST : 0, className, title,
                WINDOW_STYLE.WS_OVERLAPPEDWINDOW | WINDOW_STYLE.WS_VISIBLE, x, y, 520, 360, HWND.Null, HMENU.Null, (HINSTANCE)instance.Value, null);
        }

        if (Window.IsNull)
        {
            return 2;
        }

        if (args.Contains("--child-window"))
        {
            fixed (char* buttonClass = "BUTTON")
            fixed (char* text = "Hilfe")
            {
                var button = PInvoke.CreateWindowEx(
                    0, buttonClass, text, WINDOW_STYLE.WS_CHILD | WINDOW_STYLE.WS_VISIBLE, 380, 20, 100, 30, Window, (HMENU)(nint)100,
                    (HINSTANCE)instance.Value, null);
                if (button.IsNull)
                {
                    return 3;
                }

                s_root.Add(new ChildWindow(button, (380, 20, 100, 30)));
            }
        }

        if (events is not null)
        {
            StartEventThread(events);
        }

        MSG msg;
        while (PInvoke.GetMessage(&msg, HWND.Null, 0, 0) > 0)
        {
            PInvoke.TranslateMessage(&msg);
            PInvoke.DispatchMessage(&msg);
        }

        return 0;
    }

    private static Accessible BuildContent()
    {
        var root = new Accessible { Name = "Uix MSAA TestApp", Role = 10, Rect = (0, 0, 500, 320) };
        root.Add(new Accessible2
        {
            Name = "Speichern", Role = 43, State = Accessible.StateFocusable, Rect = (20, 20, 120, 30), UniqueId = -101,
            Description = "Speichert die Rechnung", Help = "Hilfe zu Speichern", Attributes = @"id:save;data-testid:save\;button;empty:;",
        });
        root.Add(new Accessible { Name = "Abbrechen", Role = 43, State = Accessible.StateFocusable, Rect = (160, 20, 120, 30) });
        var list = new Accessible2 { Name = "Rechnungen", Role = 33, Rect = (20, 70, 200, 110), UniqueId = -102, Attributes = "id:invoices;xml-roles:list;" };
        for (var i = 0; i < 3; i++)
        {
            list.Add(new SimpleElement($"Rechnung {2023 + i}", 34, Accessible.StateSelectable | Accessible.StateFocusable, (24, 74 + (34 * i), 192, 30)));
        }

        root.Add(list);
        foreach (var (name, top) in new[] { ("Kopf", 70), ("Fuß", 130) })
        {
            var group = new Accessible { Name = name, Role = 20, Rect = (240, top, 120, 50) };
            group.Add(new Accessible { Name = "OK", Role = 43, State = Accessible.StateFocusable, Rect = (250, top + 10, 100, 30) });
            root.Add(group);
        }

        root.Add(new SimpleElement("Status: bereit", 41, 0, (20, 200, 200, 24)));
        root.Add(new Accessible2 { Name = "Übersicht", Role = 41, Ia2Role = 0x414, Rect = (20, 240, 200, 30), UniqueId = -103, Attributes = "level:2;" });
        return root;
    }

    private static void StartEventThread(string prefix)
    {
        var handles = new[]
        {
            new EventWaitHandle(false, EventResetMode.AutoReset, prefix + ".hang"),
            new EventWaitHandle(false, EventResetMode.AutoReset, prefix + ".slow"),
            new EventWaitHandle(false, EventResetMode.AutoReset, prefix + ".remove"),
        };
        var thread = new Thread(() =>
        {
            while (true)
            {
                var index = WaitHandle.WaitAny(handles);
                PInvoke.PostMessage(Window, WmHang + (uint)index, default, default);
            }
        })
        {
            IsBackground = true,
            Name = "events",
        };
        thread.Start();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT WindowProc(HWND hwnd, uint message, WPARAM wParam, LPARAM lParam)
    {
        switch (message)
        {
            case PInvoke.WM_GETOBJECT when (int)lParam.Value == ObjIdClient:
                var iid = MsaaIds.IAccessible;
                return PInvoke.LresultFromObject(&iid, wParam, (Windows.Win32.System.Com.IUnknown*)s_rootUnknown);
            case PInvoke.WM_PAINT:
                Paint(hwnd);
                return default;
            case WmHang:
                Thread.Sleep(s_hangMilliseconds); // the UI thread does not pump: the window is hung
                return default;
            case WmSlow:
                Accessible2.SlowHelp = true;
                return default;
            case WmRemove:
                Remove();
                PInvoke.InvalidateRect(hwnd, (RECT*)null, true);
                return default;
            case PInvoke.WM_DESTROY:
                PInvoke.PostQuitMessage(0);
                return default;
        }

        return PInvoke.DefWindowProc(hwnd, message, wParam, lParam);
    }

    /// <summary>The save button leaves the tree and becomes defunct; the first invoice is removed (child ids shift).</summary>
    private static void Remove()
    {
        if (s_root.Children.OfType<Accessible2>().FirstOrDefault(a => a.Name == "Speichern") is { } save)
        {
            save.Defunct = true;
            s_root.Children.Remove(save);
        }

        if (s_root.Children.OfType<Accessible2>().FirstOrDefault(a => a.Name == "Rechnungen") is { Children.Count: > 0 } list)
        {
            list.Children.RemoveAt(0);
        }
    }

    private static void Paint(HWND hwnd)
    {
        PAINTSTRUCT paint;
        var dc = PInvoke.BeginPaint(hwnd, &paint);
        Draw(dc, s_root, root: true);
        PInvoke.EndPaint(hwnd, &paint);
    }

    private static void Draw(HDC dc, Accessible accessible, bool root)
    {
        if (!root)
        {
            DrawBox(dc, accessible.Rect, accessible.Name);
        }

        foreach (var child in accessible.Children)
        {
            switch (child)
            {
                case Accessible inner:
                    Draw(dc, inner, root: false);
                    break;
                case SimpleElement simple:
                    DrawBox(dc, simple.Rect, simple.Name);
                    break;
            }
        }
    }

    private static void DrawBox(HDC dc, (int X, int Y, int W, int H) r, string text)
    {
        PInvoke.Rectangle(dc, r.X, r.Y, r.X + r.W, r.Y + r.H);
        var rect = new RECT(r.X + 4, r.Y + 2, r.X + r.W - 4, r.Y + r.H - 2);
        fixed (char* chars = text)
        {
            PInvoke.DrawText(dc, chars, text.Length, &rect, DRAW_TEXT_FORMAT.DT_SINGLELINE | DRAW_TEXT_FORMAT.DT_VCENTER | DRAW_TEXT_FORMAT.DT_LEFT);
        }
    }
}
