using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace Uix.TestApp.Wpf;

/// <summary>
/// <c>--input-log PATH</c> (action window only): every mouse-button and keyboard message the UI thread takes from its queue, the
/// window-procedure messages around activation, capture and menu mode, and the window-level WPF mouse events (handled ones too), each
/// with the message time (GetTickCount basis, like the daemon's "hardware click … tick" lines). Lets a test tell a click that never
/// arrived from one that arrived somewhere else or was read differently. Never key characters, only virtual-key codes.
/// </summary>
internal sealed class InputDiagnostics
{
    private const int WmMouseMove = 0x0200;

    private static readonly Dictionary<int, string> Queued = new()
    {
        [0x0100] = "WM_KEYDOWN", [0x0101] = "WM_KEYUP", [0x0104] = "WM_SYSKEYDOWN", [0x0105] = "WM_SYSKEYUP",
        [WmMouseMove] = "WM_MOUSEMOVE",
        [0x0201] = "WM_LBUTTONDOWN", [0x0202] = "WM_LBUTTONUP", [0x0203] = "WM_LBUTTONDBLCLK",
        [0x0204] = "WM_RBUTTONDOWN", [0x0205] = "WM_RBUTTONUP", [0x0206] = "WM_RBUTTONDBLCLK",
        [0x0207] = "WM_MBUTTONDOWN", [0x0208] = "WM_MBUTTONUP", [0x0209] = "WM_MBUTTONDBLCLK",
    };

    private static readonly Dictionary<int, string> Sent = new()
    {
        [0x0006] = "WM_ACTIVATE", [0x001C] = "WM_ACTIVATEAPP", [0x0021] = "WM_MOUSEACTIVATE", [0x001F] = "WM_CANCELMODE",
        [0x0112] = "WM_SYSCOMMAND", [0x0211] = "WM_ENTERMENULOOP", [0x0212] = "WM_EXITMENULOOP", [0x0215] = "WM_CAPTURECHANGED",
        [0x007B] = "WM_CONTEXTMENU",
    };

    private readonly string _path;
    private readonly Lock _gate = new();
    private (int X, int Y)? _lastMove;

    public InputDiagnostics(Window window, FrameworkElement target, string path)
    {
        _path = path;
        ComponentDispatcher.ThreadFilterMessage += OnThreadMessage;
        window.SourceInitialized += (_, _) =>
        {
            var source = (HwndSource)PresentationSource.FromVisual(window)!;
            source.AddHook(OnWindowMessage);
            Write($"window hwnd 0x{source.Handle:X}");
        };
        window.Loaded += (_, _) => DescribeTarget(target);
        window.LocationChanged += (_, _) => DescribeTarget(target);
        window.Activated += (_, _) => Write("wpf Activated");
        window.Deactivated += (_, _) => Write("wpf Deactivated");
        window.AddHandler(UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler((_, e) => OnMouse("PreviewMouseDown", e, target)), handledEventsToo: true);
        window.AddHandler(UIElement.PreviewMouseUpEvent, new MouseButtonEventHandler((_, e) => OnMouse("PreviewMouseUp", e, target)), handledEventsToo: true);
    }

    private void DescribeTarget(FrameworkElement target)
    {
        if (PresentationSource.FromVisual(target) is null)
        {
            return;
        }

        var topLeft = target.PointToScreen(new Point(0, 0));
        var bottomRight = target.PointToScreen(new Point(target.ActualWidth, target.ActualHeight));
        Write(string.Create(CultureInfo.InvariantCulture, $"target {target.Name} screen {topLeft.X:0},{topLeft.Y:0}..{bottomRight.X:0},{bottomRight.Y:0}"));
    }

    private void OnThreadMessage(ref MSG msg, ref bool handled)
    {
        if (!Queued.TryGetValue(msg.message, out var name))
        {
            return;
        }

        if (msg.message == WmMouseMove)
        {
            // Only real position changes (WPF and Windows also synthesize moves at the same point).
            if (_lastMove == (msg.pt_x, msg.pt_y))
            {
                return;
            }

            _lastMove = (msg.pt_x, msg.pt_y);
        }

        Write(string.Create(
            CultureInfo.InvariantCulture,
            $"msg {name} time {msg.time} pt {msg.pt_x},{msg.pt_y} wParam 0x{msg.wParam:X} hwnd 0x{msg.hwnd:X}"));
    }

    private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (Sent.TryGetValue(message, out var name))
        {
            Write(string.Create(CultureInfo.InvariantCulture, $"wndproc {name} wParam 0x{wParam:X}"));
        }

        return IntPtr.Zero;
    }

    private void OnMouse(string kind, MouseButtonEventArgs e, FrameworkElement target)
    {
        var position = e.GetPosition(target);
        var source = e.OriginalSource is FrameworkElement { Name: { Length: > 0 } sourceName } element
            ? $"{element.GetType().Name} {sourceName}"
            : e.OriginalSource?.GetType().Name ?? "null";
        Write(string.Create(
            CultureInfo.InvariantCulture,
            $"wpf {kind} {e.ChangedButton} x{e.ClickCount} [{Keyboard.Modifiers}] time {e.Timestamp} source {source} handled {e.Handled} at target {position.X:0},{position.Y:0}"));
    }

    private void Write(string line)
    {
        lock (_gate)
        {
            File.AppendAllText(_path, string.Create(CultureInfo.InvariantCulture, $"{Environment.TickCount} {line}{Environment.NewLine}"), Encoding.UTF8);
        }
    }
}
