using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Text;
using Uix.Tests.Shared.Sap;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.System.Com;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.WindowsAndMessaging;

[assembly: DisableRuntimeMarshalling]

namespace Uix.TestApp.Sap;

/// <summary>
/// SAP-like test COM app (S30, SPEC-PHASE6 §13): serves the fake SAP GUI object model (<see cref="SapFakeWorld"/>) cross-process through
/// a self-implemented late-bound <c>IDispatch</c>, registered in the Running Object Table under its own test name (item moniker
/// <c>!&lt;name&gt;</c>, <c>ROTFLAGS_REGISTRATIONKEEPSALIVE</c>) – no registry, no type library, nothing of SAP. Its session windows are
/// raw Win32 popups of class <c>UixSapTestSession</c> (the role of <c>SAP_FRONTEND_SESSION</c>) whose window rectangle equals the SAP
/// window rectangle; the components are painted where the model says they are.
/// <para>Arguments: <c>--rot-name NAME</c> (required), <c>--title T</c>, <c>--position x,y</c>, <c>--topmost</c>, <c>--coords-scale F</c>
/// (SAP reports physical / F, e.g. 1.5 = logical pixels of a DPI-unaware SAP GUI at 150 %), <c>--action-log PATH</c>, <c>--slow-ms N</c>.</para>
/// <para>stdin (one command per line, answered with <c>ok &lt;command&gt;</c>): <c>hang &lt;ms&gt;</c> (the STA sleeps; the answer comes before),
/// <c>busy on|off</c>, <c>screen 100|200</c>, <c>modal open|close</c>, <c>server-disable on|off</c>, <c>rect &lt;id&gt;</c> (answers
/// <c>rect &lt;id&gt; x,y,w,h</c> in physical pixels), <c>calls</c> (answers <c>calls &lt;n&gt;</c>), <c>violations</c> (answers
/// <c>violations &lt;n&gt;</c> and one line each), <c>exit</c>. EOF ends the app. The first line is <c>ready</c>.</para>
/// </summary>
internal static unsafe class Program
{
    private const string ClassName = "UixSapTestSession";
    private const uint WmCommand = PInvoke.WM_APP + 1;
    private const uint RotFlagsKeepAlive = 1;

    private static readonly ConcurrentQueue<string> s_commands = new();
    private static readonly Lock s_logGate = new();
    private static SapFakeWorld s_world = null!;
    private static DispatchServer s_server = null!;
    private static double s_scale = 1;
    private static string? s_logPath;
    private static HWND s_main;
    private static HWND s_modal;
    private static HINSTANCE s_instance;

    [STAThread]
    private static int Main(string[] args)
    {
        string? rotName = null;
        var title = "Uix SAP TestApp";
        var (x, y) = (200, 200);
        var slowMs = 3000;
        for (var i = 0; i < args.Length - 1; i++)
        {
            switch (args[i])
            {
                case "--rot-name":
                    rotName = args[i + 1];
                    break;
                case "--title":
                    title = args[i + 1];
                    break;
                case "--position":
                    var parts = args[i + 1].Split(',');
                    (x, y) = (int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture));
                    break;
                case "--coords-scale":
                    s_scale = double.Parse(args[i + 1], CultureInfo.InvariantCulture);
                    break;
                case "--action-log":
                    s_logPath = args[i + 1];
                    break;
                case "--slow-ms":
                    slowMs = int.Parse(args[i + 1], CultureInfo.InvariantCulture);
                    break;
            }
        }

        if (rotName is null)
        {
            Console.Error.WriteLine("--rot-name is required");
            return 1;
        }

        Console.OutputEncoding = new UTF8Encoding(false);
        PInvoke.SetProcessDpiAwarenessContext((DPI_AWARENESS_CONTEXT)(nint)(-4)); // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
        if (PInvoke.CoInitializeEx(null, COINIT.COINIT_APARTMENTTHREADED).Failed)
        {
            return 2;
        }

        s_world = new SapFakeWorld(title) { CoordinateScale = s_scale, SlowActionMs = slowMs };
        s_world.ActionCarriedOut += Log;
        s_server = new DispatchServer(s_world);
        s_instance = (HINSTANCE)PInvoke.GetModuleHandle((char*)null).Value;
        if (!RegisterClass())
        {
            return 3;
        }

        s_main = CreateSessionWindow(title, x, y, 800, 600, args.Contains("--topmost"), HWND.Null);
        if (s_main.IsNull)
        {
            return 4;
        }

        s_world.MainWindow.Handle = (nint)s_main.Value;
        s_world.MainWindow.WindowRect = () => WindowRect(s_main);

        var rotObject = s_server.DispatchFor(s_world.RotObject);
        IRunningObjectTable* rot = null;
        IMoniker* moniker = null;
        uint cookie = 0;
        try
        {
            if (PInvoke.GetRunningObjectTable(0, &rot).Failed || PInvoke.CreateItemMoniker("!", rotName, &moniker).Failed)
            {
                return 5;
            }

            rot->Register((ROT_FLAGS)RotFlagsKeepAlive, (IUnknown*)rotObject, moniker, &cookie); // throws on failure

            var reader = new Thread(ReadCommands) { IsBackground = true, Name = "stdin" };
            reader.Start();
            Console.Out.WriteLine("ready");
            Console.Out.Flush();

            MSG message;
            while (PInvoke.GetMessage(&message, HWND.Null, 0, 0) > 0)
            {
                PInvoke.TranslateMessage(&message);
                PInvoke.DispatchMessage(&message);
            }
        }
        finally
        {
            if (cookie != 0)
            {
                rot->Revoke(cookie);
            }

            if (moniker is not null)
            {
                moniker->Release();
            }

            if (rot is not null)
            {
                rot->Release();
            }

            Marshal.Release(rotObject);
        }

        return 0;
    }

    private static bool RegisterClass()
    {
        fixed (char* className = ClassName)
        {
            var windowClass = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &WindowProc,
                hInstance = s_instance,
                lpszClassName = className,
                hbrBackground = PInvoke.GetSysColorBrush(SYS_COLOR_INDEX.COLOR_BTNFACE),
            };
            return PInvoke.RegisterClassEx(&windowClass) != 0;
        }
    }

    /// <summary>A borderless session window (window rectangle = SAP rectangle), sized in SAP units × scale.</summary>
    private static HWND CreateSessionWindow(string title, int x, int y, int width, int height, bool topmost, HWND owner)
    {
        fixed (char* className = ClassName)
        fixed (char* text = title)
        {
            return PInvoke.CreateWindowEx(
                topmost ? WINDOW_EX_STYLE.WS_EX_TOPMOST : 0, className, text, WINDOW_STYLE.WS_POPUP | WINDOW_STYLE.WS_VISIBLE,
                x, y, (int)Math.Round(width * s_scale), (int)Math.Round(height * s_scale), owner, HMENU.Null, s_instance, null);
        }
    }

    private static (int X, int Y, int W, int H) WindowRect(HWND window) =>
        PInvoke.GetWindowRect(window, out var r) ? (r.left, r.top, r.right - r.left, r.bottom - r.top) : (0, 0, 0, 0);

    private static void ReadCommands()
    {
        while (Console.In.ReadLine() is { } line)
        {
            if (line.Trim().Length == 0)
            {
                continue;
            }

            s_commands.Enqueue(line.Trim());
            PInvoke.PostMessage(s_main, WmCommand, default, default);
        }

        s_commands.Enqueue("exit");
        PInvoke.PostMessage(s_main, WmCommand, default, default);
    }

    private static void Reply(string line)
    {
        Console.Out.WriteLine(line);
        Console.Out.Flush();
    }

    private static void Log(string line)
    {
        if (s_logPath is null)
        {
            return;
        }

        lock (s_logGate)
        {
            File.AppendAllText(s_logPath, line + Environment.NewLine);
        }
    }

    private static void Execute(string command)
    {
        var parts = command.Split(' ', 2, StringSplitOptions.TrimEntries);
        var argument = parts.Length > 1 ? parts[1] : "";
        switch (parts[0])
        {
            case "hang":
                Reply("ok " + command);
                // kernel32 Sleep, not Thread.Sleep: the CLR's waits pump COM calls on an STA, a real hang does not.
                PInvoke.Sleep(uint.Parse(argument, CultureInfo.InvariantCulture));
                return;
            case "busy":
                s_world.Session.Busy = argument == "on";
                break;
            case "screen":
                s_world.SwitchScreen(int.Parse(argument, CultureInfo.InvariantCulture));
                PInvoke.InvalidateRect(s_main, (RECT?)null, true);
                break;
            case "modal" when argument == "open" && s_modal.IsNull:
                {
                    var main = WindowRect(s_main);
                    s_modal = CreateSessionWindow("Confirm", main.X + (int)(100 * s_scale), main.Y + (int)(100 * s_scale), 300, 160, false, s_main);
                    var modal = s_modal;
                    s_world.OpenModal((nint)modal.Value, () => WindowRect(modal));
                    break;
                }

            case "modal" when argument == "close":
                s_world.CloseModal();
                if (!s_modal.IsNull)
                {
                    PInvoke.DestroyWindow(s_modal);
                    s_modal = HWND.Null;
                }

                break;
            case "server-disable":
                s_world.Connection.DisabledByServer = argument == "on";
                break;
            case "rect":
                {
                    var component = s_world.Find(argument);
                    if (component?.Window is not { } window)
                    {
                        Reply($"rect {argument} none");
                        return;
                    }

                    var origin = window.WindowRect?.Invoke() ?? (0, 0, 0, 0);
                    var r = component.IsWindow ? (0, 0, origin.W, origin.H) : Scaled(component.Rect);
                    Reply($"rect {argument} {origin.X + r.Item1},{origin.Y + r.Item2},{r.Item3},{r.Item4}");
                    return;
                }

            case "calls":
                Reply($"calls {s_world.TotalCalls.ToString(CultureInfo.InvariantCulture)}");
                return;
            case "violations":
                {
                    var violations = s_world.Violations;
                    Reply($"violations {violations.Count.ToString(CultureInfo.InvariantCulture)}");
                    foreach (var violation in violations)
                    {
                        Reply("violation " + violation);
                    }

                    return;
                }

            case "exit":
                PInvoke.DestroyWindow(s_main);
                return;
            default:
                Reply("error " + command);
                return;
        }

        Reply("ok " + command);
    }

    private static (int, int, int, int) Scaled((int X, int Y, int W, int H) r) =>
        ((int)Math.Floor(r.X * s_scale), (int)Math.Floor(r.Y * s_scale), (int)Math.Ceiling(r.W * s_scale), (int)Math.Ceiling(r.H * s_scale));

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static LRESULT WindowProc(HWND hwnd, uint message, WPARAM wParam, LPARAM lParam)
    {
        switch (message)
        {
            case WmCommand:
                while (s_commands.TryDequeue(out var command))
                {
                    Execute(command);
                }

                return default;
            case PInvoke.WM_PAINT:
                Paint(hwnd);
                return default;
            case PInvoke.WM_CLOSE:
                return default; // only "exit" (or EOF) ends the app
            case PInvoke.WM_DESTROY:
                if (hwnd == s_main)
                {
                    PInvoke.PostQuitMessage(0);
                }

                return default;
            default:
                return PInvoke.DefWindowProc(hwnd, message, wParam, lParam);
        }
    }

    private static void Paint(HWND hwnd)
    {
        PAINTSTRUCT paint;
        var dc = PInvoke.BeginPaint(hwnd, &paint);
        PInvoke.SetBkMode(dc, BACKGROUND_MODE.TRANSPARENT);
        lock (s_world.Gate)
        {
            var window = hwnd == s_main ? s_world.MainWindow : s_world.ModalWindow;
            if (window is not null)
            {
                var (_, _, w, h) = WindowRect(hwnd);
                PInvoke.Rectangle(dc, 0, 0, w, h);
                Draw(dc, window);
            }
        }

        PInvoke.EndPaint(hwnd, &paint);
    }

    private static void Draw(HDC dc, SapFakeComponent component)
    {
        foreach (var child in component.Children)
        {
            if (child.Type is "GuiTab" && !child.Selected)
            {
                DrawBox(dc, child.Rect, child.Text);
                continue;
            }

            var text = child.Type switch
            {
                "GuiPasswordField" => new string('*', 8),
                "GuiTableControl" or "GuiShell" => child.Name,
                _ => child.Text.Length > 0 ? child.Text : child.Tooltip,
            };
            if (child.Type is not ("GuiUserArea" or "GuiSimpleContainer" or "GuiCustomControl" or "GuiContainerShell" or "GuiTabStrip"))
            {
                DrawBox(dc, child.Rect, text);
            }

            if (child.Type == "GuiTableControl")
            {
                for (var row = 0; row < child.VisibleRowCount; row++)
                {
                    for (var column = 0; column < child.Columns.Count; column++)
                    {
                        var cell = (child.Rect.X + 5 + (column * 120), child.Rect.Y + 25 + (row * 20), 115, 18);
                        DrawBox(dc, cell, child.CellValue?.Invoke(child.FirstVisibleRow + row, child.Columns[column]) ?? "");
                    }
                }
            }

            Draw(dc, child);
        }
    }

    private static void DrawBox(HDC dc, (int X, int Y, int W, int H) r, string text)
    {
        var (x, y, w, h) = Scaled(r);
        PInvoke.Rectangle(dc, x, y, x + w, y + h);
        var rect = new RECT(x + 3, y, x + w - 3, y + h);
        fixed (char* chars = text)
        {
            PInvoke.DrawText(dc, chars, text.Length, &rect, DRAW_TEXT_FORMAT.DT_SINGLELINE | DRAW_TEXT_FORMAT.DT_VCENTER | DRAW_TEXT_FORMAT.DT_LEFT);
        }
    }
}
