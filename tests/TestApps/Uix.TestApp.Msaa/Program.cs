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
/// With <c>--actions</c> (S21b) the window "Uix MSAA Actions" serves the action targets instead (see <see cref="BuildActionContent"/>);
/// every reaction is a line in the action log (<c>--action-log PATH</c>), typed text never (only lengths).
/// Arguments: <c>--topmost</c>, <c>--position x,y</c>, <c>--dpi-unaware</c>, <c>--child-window</c>, <c>--actions</c>, <c>--action-log PATH</c>,
/// <c>--dialog-autoclose-ms N</c> (default 4000), <c>--delay-ms N</c> (default 1200), <c>--events &lt;prefix&gt;</c> (named events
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
    private static readonly Lock s_logGate = new();
    private static string? s_logPath;
    private static int s_dialogAutoCloseMs = 4000;
    private static int s_delayMs = 1200;
    private static (Accessible Owner, int ChildId)? s_focused;
    private static Timer? s_enableTimer;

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
                case "--action-log":
                    s_logPath = args[i + 1];
                    break;
                case "--dialog-autoclose-ms":
                    s_dialogAutoCloseMs = int.Parse(args[i + 1], CultureInfo.InvariantCulture);
                    break;
                case "--delay-ms":
                    s_delayMs = int.Parse(args[i + 1], CultureInfo.InvariantCulture);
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

        var actions = args.Contains("--actions");
        s_root = actions ? BuildActionContent() : BuildContent();
        s_rootUnknown = new StrategyBasedComWrappers().GetOrCreateComInterfaceForObject(s_root, CreateComInterfaceFlags.None);

        var instance = PInvoke.GetModuleHandle((char*)null);
        fixed (char* className = "UixMsaaTestApp")
        fixed (char* title = actions ? "Uix MSAA Actions" : "Uix MSAA TestApp")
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

        if (actions)
        {
            Log("ready");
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

    /// <summary>
    /// The action targets (S21b, AK-MS2): buttons with a default action (<c>Ausführen</c>; <c>Dialog…</c> runs a modal loop until the
    /// dialog closes itself; <c>Blockieren</c> sleeps on the UI thread for <c>--dialog-autoclose-ms</c> without pumping;
    /// <c>Aktivieren</c> enables <c>Verzögert</c> after <c>--delay-ms</c>), a button without one (<c>Ohne Aktion</c>, <c>E_NOTIMPL</c>:
    /// <c>auto</c> clicks by hardware), a check box, text fields (<c>Name</c>, the protected <c>Kennwort</c>, the read-only
    /// <c>Nur lesen</c>, <c>Ohne Wert</c> whose <c>put_accValue</c> is not implemented) and the multi-selection list <c>Farben</c> with
    /// simple items (child ids 1–3).
    /// </summary>
    private static Accessible BuildActionContent()
    {
        var root = new Accessible { Name = "Uix MSAA Actions", Role = 10, Rect = (0, 0, 500, 320) };
        const int focusable = Accessible.StateFocusable;
        root.Add(new Accessible { Name = "Ausführen", Role = 43, State = focusable, Rect = (20, 20, 120, 30), OnDefaultAction = a => Log($"click {a.Name}") });
        root.Add(new Accessible { Name = "Ohne Aktion", Role = 43, State = focusable, Rect = (160, 20, 120, 30), NoDefaultAction = true });
        root.Add(new Accessible { Name = "Dialog…", Role = 43, State = focusable, Rect = (300, 20, 120, 30), OnDefaultAction = _ => ModalDialog() });
        root.Add(new Accessible
        {
            Name = "Blockieren", Role = 43, State = focusable, Rect = (440, 20, 50, 30),
            OnDefaultAction = _ =>
            {
                Log("block start");
                Thread.Sleep(s_dialogAutoCloseMs); // no pumping: the call returns only afterwards
                Log("block end");
            },
        });
        root.Add(new Accessible
        {
            Name = "Option", Role = 44, State = focusable, Rect = (20, 60, 120, 24), DefaultActionName = "Aktivieren",
            OnDefaultAction = a =>
            {
                a.State ^= Accessible.StateChecked;
                a.DefaultActionName = (a.State & Accessible.StateChecked) != 0 ? "Deaktivieren" : "Aktivieren";
                Log($"toggle Option={((a.State & Accessible.StateChecked) != 0 ? "True" : "False")}");
            },
        });
        root.Add(new Accessible { Name = "Name", Role = 42, State = focusable, Rect = (20, 100, 200, 24), Value = "", OnValueChanged = a => Log($"value Name length {a.Value!.Length}") });
        root.Add(new Accessible
        {
            Name = "Kennwort", Role = 42, State = focusable | Accessible.StateProtected, Rect = (240, 100, 200, 24), Value = "",
            OnValueChanged = a => Log($"password length {a.Value!.Length}"),
        });
        root.Add(new Accessible { Name = "Nur lesen", Role = 42, State = focusable | Accessible.StateReadOnly, Rect = (20, 134, 200, 24), Value = "fest" });
        root.Add(new Accessible { Name = "Ohne Wert", Role = 42, State = focusable, Rect = (240, 134, 200, 24), Value = "", ValueNotImplemented = true });
        var colors = new Accessible
        {
            Name = "Farben", Role = 33, State = focusable | Accessible.StateMultiSelectable, Rect = (20, 170, 200, 110),
            OnSelectionChanged = list => Log("select Farben=" + string.Join(",", list.Children.OfType<SimpleElement>()
                .Where(i => (i.State & Accessible.StateSelected) != 0).Select(i => i.Name))),
        };
        foreach (var (name, i) in new[] { "Rot", "Grün", "Blau" }.Select((n, i) => (n, i)))
        {
            colors.Add(new SimpleElement(name, 34, Accessible.StateSelectable | Accessible.StateFocusable, (24, 174 + (34 * i), 192, 30)));
        }

        root.Add(colors);
        var delayed = new Accessible
        {
            Name = "Verzögert", Role = 43, State = focusable | Accessible.StateUnavailable, Rect = (240, 210, 120, 30), OnDefaultAction = a => Log($"click {a.Name}"),
        };
        root.Add(new Accessible
        {
            Name = "Aktivieren", Role = 43, State = focusable, Rect = (240, 170, 120, 30),
            OnDefaultAction = _ =>
            {
                delayed.State |= Accessible.StateUnavailable;
                Log("armed enable");
                s_enableTimer?.Dispose();
                s_enableTimer = new Timer(_ => delayed.State &= ~Accessible.StateUnavailable, null, s_delayMs, Timeout.Infinite);
            },
        });
        root.Add(delayed);
        return root;
    }

    /// <summary>One line of the action log (file, if given); thread-safe. Never typed text.</summary>
    public static void Log(string line)
    {
        lock (s_logGate)
        {
            if (s_logPath is not null)
            {
                File.AppendAllText(s_logPath, line + Environment.NewLine, System.Text.Encoding.UTF8);
            }
        }
    }

    /// <summary>Moves the keyboard focus (<c>STATE_SYSTEM_FOCUSED</c>) to an object or one of its simple children.</summary>
    public static void FocusOn(Accessible owner, int childId)
    {
        if (s_focused is var (previous, previousId))
        {
            if (previousId == 0)
            {
                previous.State &= ~Accessible.StateFocused;
            }
            else if (previous.Children[previousId - 1] is SimpleElement item)
            {
                item.State &= ~Accessible.StateFocused;
            }
        }

        if (childId == 0)
        {
            owner.State |= Accessible.StateFocused;
            Log($"focus {owner.Name}");
        }
        else if (owner.Children[childId - 1] is SimpleElement item)
        {
            item.State |= Accessible.StateFocused;
            Log($"focus {item.Name}");
        }

        s_focused = (owner, childId);
    }

    /// <summary>
    /// A modal dialog as the default action of <c>Dialog…</c>: the call does not return until the dialog closed itself after
    /// <c>--dialog-autoclose-ms</c>; meanwhile the thread keeps pumping (the window and other MSAA calls stay answered).
    /// </summary>
    private static void ModalDialog()
    {
        Log("dialog open");
        var deadline = Environment.TickCount64 + s_dialogAutoCloseMs;
        while (Environment.TickCount64 < deadline)
        {
            PInvoke.MsgWaitForMultipleObjectsEx(
                ReadOnlySpan<HANDLE>.Empty, (uint)Math.Max(1, deadline - Environment.TickCount64), QUEUE_STATUS_FLAGS.QS_ALLINPUT,
                MSG_WAIT_FOR_MULTIPLE_OBJECTS_EX_FLAGS.MWMO_INPUTAVAILABLE);
            while (PInvoke.PeekMessage(out var msg, HWND.Null, 0, 0, PEEK_MESSAGE_REMOVE_TYPE.PM_REMOVE))
            {
                PInvoke.TranslateMessage(msg);
                PInvoke.DispatchMessage(msg);
            }
        }

        Log("dialog closed");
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
