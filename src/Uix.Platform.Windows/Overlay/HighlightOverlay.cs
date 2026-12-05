using System.Collections.Concurrent;
using System.ComponentModel;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Uix.Platform.Windows.Overlay;

/// <summary>
/// Click-through highlight: a colour-keyed layered frame window around the target plus a small label window.
/// Both are WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_TOOLWINDOW,
/// so they never take focus and are skipped by hit-testing (incl. UIA ElementFromPoint).
/// All window work is marshalled to the owning <see cref="Win32UiThread"/>.
/// </summary>
public sealed class HighlightOverlay : IAsyncDisposable
{
    internal const string WindowClassName = "Uix.HighlightOverlay";

    internal const WINDOW_EX_STYLE ExStyle =
        WINDOW_EX_STYLE.WS_EX_LAYERED | WINDOW_EX_STYLE.WS_EX_TRANSPARENT | WINDOW_EX_STYLE.WS_EX_NOACTIVATE |
        WINDOW_EX_STYLE.WS_EX_TOPMOST | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW;

    /// <summary>
    /// WS_DISABLED matters: UIA ElementFromPoint ignores WS_EX_TRANSPARENT on opaque layered windows,
    /// but window hit-testing skips disabled windows (verified by OverlayHitTestDesktopTests).
    /// </summary>
    internal const WINDOW_STYLE WindowStyle = WINDOW_STYLE.WS_POPUP | WINDOW_STYLE.WS_DISABLED;

    private const uint ColorKeyRgb = 0xFF00FF; // magenta = transparent
    private const int LabelFontSizeDip = 12;
    private const int LabelMaxWidthDip = 520;

    private static readonly ConcurrentDictionary<nint, Part> s_parts = new();
    private static readonly Lock s_classLock = new();
    private static WNDPROC? s_wndProc; // kept alive for the process lifetime
    private static bool s_classRegistered;
    private static bool s_captureExclusionFailed;

    private readonly Win32UiThread _ui;
    private readonly OverlayStyle _style;
    private Part? _frame;
    private Part? _label;
    private uint _fontDpi;
    private uint _colorRgb;
    private bool _disposed;

    private HighlightOverlay(Win32UiThread ui, OverlayStyle style)
    {
        _ui = ui;
        _style = style;
        _colorRgb = AvoidColorKey(style.ColorRgb);
    }

    /// <summary>
    /// <c>true</c> if Windows refused <c>WDA_EXCLUDEFROMCAPTURE</c> for any overlay window created so far, so overlays could
    /// show up in screenshots.
    /// </summary>
    public static bool CaptureExclusionFailed => Volatile.Read(ref s_captureExclusionFailed);

    /// <summary>
    /// Raised (on the UI thread, with the window title) whenever Windows refuses <c>WDA_EXCLUDEFROMCAPTURE</c>; pool overlays
    /// are created on demand, so this can happen long after start-up. Handlers must return quickly.
    /// </summary>
    public static event Action<string>? CaptureExclusionRefused;

    internal HWND FrameWindow => _frame?.Hwnd ?? HWND.Null;

    internal HWND LabelWindow => _label?.Hwnd ?? HWND.Null;

    /// <summary>Test hook: current visibility, extended style, bounds and colour of both windows.</summary>
    internal Task<(OverlayWindowState Frame, OverlayWindowState Label)> GetStateAsync() =>
        _ui.InvokeAsync(ReadStateCore);

    public static async Task<HighlightOverlay> CreateAsync(Win32UiThread ui, OverlayStyle? style = null)
    {
        ArgumentNullException.ThrowIfNull(ui);
        return await ui.InvokeAsync(() => CreateOnUiThread(ui, style ?? OverlayStyle.Picker)).ConfigureAwait(false);
    }

    public Task ShowAsync(ScreenRect target, string? label) => _ui.InvokeAsync(() => ShowCore(target, label));

    public Task HideAsync() => _ui.InvokeAsync(HideCore);

    /// <summary>
    /// Shows only the label as a badge at the top centre of the primary monitor's work area (no frame), e.g. the recorder's
    /// <c>● REC</c> (S27). Like every overlay it is click-through and excluded from screen captures.
    /// </summary>
    public Task ShowBadgeAsync(string text, uint? colorRgb = null) => _ui.InvokeAsync(() => ShowBadgeCore(text, colorRgb));

    /// <summary>See <see cref="ShowBadgeAsync"/>. Must run on the UI thread.</summary>
    internal void ShowBadgeCore(string text, uint? colorRgb = null)
    {
        RequireUiThread(_ui);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (_frame is null || _label is null)
        {
            return;
        }

        if (colorRgb is { } rgb)
        {
            SetColor(rgb);
        }

        PInvoke.ShowWindow(_frame.Hwnd, SHOW_WINDOW_CMD.SW_HIDE);
        var monitor = PInvoke.MonitorFromPoint(default, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTOPRIMARY);
        var dpi = 96u;
        if (PInvoke.GetDpiForMonitor(monitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out var dpiX, out _).Succeeded)
        {
            dpi = dpiX;
        }

        var workArea = GetWorkArea(monitor);
        EnsureFont(dpi);
        _label.Text = text;
        var padX = Scale(10, dpi);
        var padY = Scale(4, dpi);
        var textSize = _label.Measure(text, Scale(LabelMaxWidthDip, dpi));
        var width = textSize.Width + (2 * padX);
        var height = textSize.Height + (2 * padY);
        _label.Padding = new System.Drawing.Size(padX, padY);
        _label.Size = new System.Drawing.Size(width, height);
        var x = workArea.left + ((workArea.right - workArea.left - width) / 2);
        PlaceTopmost(_label.Hwnd, x, workArea.top + Scale(6, dpi), width, height);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _ui.InvokeAsync(DestroyCore).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // UI thread already gone; its windows died with it.
        }
    }

    /// <summary>Creates the overlay and its (hidden) windows synchronously. Must run on <paramref name="ui"/>.</summary>
    internal static HighlightOverlay CreateOnUiThread(Win32UiThread ui, OverlayStyle style)
    {
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(style);
        RequireUiThread(ui);
        var overlay = new HighlightOverlay(ui, style);
        try
        {
            overlay.CreateWindows();
        }
        catch
        {
            overlay.DestroyCore();
            throw;
        }

        return overlay;
    }

    /// <summary>
    /// Shows the frame around <paramref name="target"/> (and the label, unless <paramref name="text"/> is blank).
    /// <paramref name="colorRgb"/> (0xRRGGBB) replaces the frame/label colour; null keeps the current one.
    /// Must run on the UI thread.
    /// </summary>
    internal void ShowCore(ScreenRect target, string? text, uint? colorRgb = null)
    {
        RequireUiThread(_ui);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_frame is null || _label is null)
        {
            return;
        }

        if (target.IsEmpty)
        {
            HideCore();
            return;
        }

        if (colorRgb is { } rgb)
        {
            SetColor(rgb);
        }

        Show(target, text);
    }

    /// <summary>Hides both windows. Must run on the UI thread.</summary>
    internal void HideCore()
    {
        RequireUiThread(_ui);
        if (_frame is not null)
        {
            PInvoke.ShowWindow(_frame.Hwnd, SHOW_WINDOW_CMD.SW_HIDE);
        }

        if (_label is not null)
        {
            PInvoke.ShowWindow(_label.Hwnd, SHOW_WINDOW_CMD.SW_HIDE);
        }
    }

    /// <summary>Destroys both windows and frees all GDI objects; idempotent. Must run on the UI thread.</summary>
    internal void DestroyCore()
    {
        RequireUiThread(_ui);
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var part in new[] { _frame, _label })
        {
            if (part is null)
            {
                continue;
            }

            s_parts.TryRemove((nint)part.Hwnd, out _);
            PInvoke.DestroyWindow(part.Hwnd);
            part.ReleaseGdi();
        }

        _frame = null;
        _label = null;
    }

    /// <summary>
    /// Test hook: turns <c>WDA_EXCLUDEFROMCAPTURE</c> off (to prove a capture would contain the overlay) or back on. Must run
    /// on the UI thread.
    /// </summary>
    internal void SetCaptureExclusionCore(bool exclude)
    {
        RequireUiThread(_ui);
        foreach (var part in new[] { _frame, _label })
        {
            if (part is not null)
            {
                PInvoke.SetWindowDisplayAffinity(
                    part.Hwnd, exclude ? WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE : WINDOW_DISPLAY_AFFINITY.WDA_NONE);
            }
        }
    }

    /// <summary>Test hook: <see cref="SetCaptureExclusionCore"/> from any thread.</summary>
    internal Task SetCaptureExclusionAsync(bool exclude) => _ui.InvokeAsync(() => SetCaptureExclusionCore(exclude));

    /// <summary>Reads the state of both windows. Must run on the UI thread.</summary>
    internal (OverlayWindowState Frame, OverlayWindowState Label) ReadStateCore()
    {
        RequireUiThread(_ui);
        return (ReadState(_frame), ReadState(_label));
    }

    private static void RequireUiThread(Win32UiThread ui)
    {
        if (!ui.IsCurrentThread)
        {
            throw new InvalidOperationException("Overlay windows may only be touched on their Win32UiThread.");
        }
    }

    private static OverlayWindowState ReadState(Part? part)
    {
        if (part is null)
        {
            return default;
        }

        var hwnd = part.Hwnd;
        PInvoke.GetWindowRect(hwnd, out var r);
        _ = PInvoke.GetWindowDisplayAffinity(hwnd, out var affinity);
        return new OverlayWindowState(
            PInvoke.IsWindowVisible(hwnd),
            (WINDOW_EX_STYLE)PInvoke.GetWindowLong(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE),
            new ScreenRect(r.left, r.top, r.right - r.left, r.bottom - r.top),
            part.ColorRgb,
            affinity);
    }

    private static COLORREF ToColorRef(uint rgb) =>
        new(((rgb >> 16) & 0xFF) | (rgb & 0xFF00) | ((rgb & 0xFF) << 16));

    /// <summary>The colour key would render the frame invisible; nudge it to a visually identical colour.</summary>
    private static uint AvoidColorKey(uint rgb)
    {
        rgb &= 0xFFFFFF;
        return rgb == ColorKeyRgb ? ColorKeyRgb - 0x010000 : rgb;
    }

    private void SetColor(uint rgb)
    {
        rgb = AvoidColorKey(rgb);
        if (rgb == _colorRgb)
        {
            return;
        }

        _colorRgb = rgb;
        _frame?.SetColor(rgb);
        _label?.SetColor(rgb);
    }

    private static int Scale(int dip, uint dpi) => (int)Math.Round(dip * dpi / 96.0);

    private static unsafe void EnsureWindowClass(HINSTANCE instance)
    {
        lock (s_classLock)
        {
            if (s_classRegistered)
            {
                return;
            }

            s_wndProc = WndProc;
            {
                fixed (char* className = WindowClassName)
                {
                    var wc = new WNDCLASSEXW
                    {
                        cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<WNDCLASSEXW>(),
                        lpfnWndProc = s_wndProc,
                        hInstance = instance,
                        lpszClassName = className,
                    };
                    if (PInvoke.RegisterClassEx(in wc) == 0)
                    {
                        throw new Win32Exception();
                    }
                }
            }

            s_classRegistered = true;
        }
    }

    private static LRESULT WndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        switch (msg)
        {
            case PInvoke.WM_NCHITTEST:
                return new LRESULT(PInvoke.HTTRANSPARENT);
            case PInvoke.WM_ERASEBKGND:
                return new LRESULT(1);
            case PInvoke.WM_PAINT:
                if (s_parts.TryGetValue((nint)hwnd, out var part))
                {
                    part.Paint();
                    return new LRESULT(0);
                }

                break;
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void CreateWindows()
    {
        var instance = NativeConstants.CurrentModuleInstance;
        EnsureWindowClass(instance);

        var frameHwnd = CreateOverlayWindow(instance, "Uix Highlight");
        PInvoke.SetLayeredWindowAttributes(frameHwnd, ToColorRef(ColorKeyRgb), 255, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_COLORKEY);
        _frame = new Part(frameHwnd, isLabel: false, _colorRgb, ToColorRef(ColorKeyRgb), ToColorRef(_style.LabelTextRgb));
        s_parts[(nint)frameHwnd] = _frame;

        var labelHwnd = CreateOverlayWindow(instance, "Uix Highlight Label");
        PInvoke.SetLayeredWindowAttributes(labelHwnd, default, _style.LabelAlpha, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);
        _label = new Part(labelHwnd, isLabel: true, _colorRgb, ToColorRef(ColorKeyRgb), ToColorRef(_style.LabelTextRgb));
        s_parts[(nint)labelHwnd] = _label;
    }

    private static unsafe HWND CreateOverlayWindow(HINSTANCE instance, string title)
    {
        fixed (char* className = WindowClassName)
        fixed (char* windowName = title)
        {
            var hwnd = PInvoke.CreateWindowEx(
                ExStyle, className, windowName, WindowStyle,
                0, 0, 0, 0, HWND.Null, HMENU.Null, instance, null);
            if (hwnd.IsNull)
            {
                throw new Win32Exception();
            }

            // S10: overlays never appear in screenshots (element.screenshot, but also other capture tools).
            if (!PInvoke.SetWindowDisplayAffinity(hwnd, WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE))
            {
                Volatile.Write(ref s_captureExclusionFailed, true);
                CaptureExclusionRefused?.Invoke(title);
            }

            return hwnd;
        }
    }

    private void Show(ScreenRect target, string? text)
    {
        if (_frame is null || _label is null)
        {
            return;
        }

        var center = target.Center;
        var monitor = PInvoke.MonitorFromPoint(new System.Drawing.Point(center.X, center.Y), MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        var dpi = 96u;
        if (PInvoke.GetDpiForMonitor(monitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out var dpiX, out _).Succeeded)
        {
            dpi = dpiX;
        }

        var workArea = GetWorkArea(monitor);
        var thickness = Math.Max(2, Scale(_style.BorderThicknessDip, dpi));

        var frameRect = new RECT
        {
            left = target.X - thickness,
            top = target.Y - thickness,
            right = target.X + target.Width + thickness,
            bottom = target.Y + target.Height + thickness,
        };
        _frame.Thickness = thickness;
        _frame.Size = new System.Drawing.Size(frameRect.right - frameRect.left, frameRect.bottom - frameRect.top);
        PlaceTopmost(_frame.Hwnd, frameRect.left, frameRect.top, _frame.Size.Width, _frame.Size.Height);

        if (string.IsNullOrWhiteSpace(text))
        {
            PInvoke.ShowWindow(_label.Hwnd, SHOW_WINDOW_CMD.SW_HIDE);
            return;
        }

        EnsureFont(dpi);
        _label.Text = text;
        var padX = Scale(6, dpi);
        var padY = Scale(2, dpi);
        var textSize = _label.Measure(text, Scale(LabelMaxWidthDip, dpi));
        var width = textSize.Width + (2 * padX);
        var height = textSize.Height + (2 * padY);
        _label.Padding = new System.Drawing.Size(padX, padY);
        _label.Size = new System.Drawing.Size(width, height);

        // Above the frame; inside its top edge if there is no room above.
        var x = Math.Clamp(frameRect.left, workArea.left, Math.Max(workArea.left, workArea.right - width));
        var y = frameRect.top - height;
        if (y < workArea.top)
        {
            y = frameRect.top + thickness;
        }

        PlaceTopmost(_label.Hwnd, x, y, width, height);
    }

    private static void PlaceTopmost(HWND hwnd, int x, int y, int width, int height)
    {
        PInvoke.SetWindowPos(hwnd, NativeConstants.HwndTopmost, x, y, width, height,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);
        PInvoke.InvalidateRect(hwnd, (RECT?)null, false);
    }

    private static RECT GetWorkArea(HMONITOR monitor)
    {
        var info = new MONITORINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        return PInvoke.GetMonitorInfo(monitor, ref info) ? info.rcWork : new RECT { right = int.MaxValue, bottom = int.MaxValue };
    }

    private unsafe void EnsureFont(uint dpi)
    {
        if (_label is null || (_fontDpi == dpi && !_label.Font.IsNull))
        {
            return;
        }

        var logFont = new LOGFONTW
        {
            lfHeight = -Scale(LabelFontSizeDip, dpi),
            lfWeight = 600,
            lfQuality = FONT_QUALITY.CLEARTYPE_QUALITY,
        };
        "Segoe UI".AsSpan().CopyTo(logFont.lfFaceName.AsSpan());
        var font = PInvoke.CreateFontIndirect(&logFont);
        if (!_label.Font.IsNull)
        {
            PInvoke.DeleteObject(_label.Font);
        }

        _label.Font = font;
        _fontDpi = dpi;
    }

    /// <summary>State of one overlay window; only touched on the UI thread.</summary>
    private sealed unsafe class Part(HWND hwnd, bool isLabel, uint colorRgb, COLORREF colorKey, COLORREF textColor)
    {
        private HBRUSH _colorBrush;
        private HBRUSH _keyBrush;

        public HWND Hwnd { get; } = hwnd;

        /// <summary>Frame/label colour as 0xRRGGBB.</summary>
        public uint ColorRgb { get; private set; } = colorRgb;

        public int Thickness { get; set; }

        public System.Drawing.Size Size { get; set; }

        public System.Drawing.Size Padding { get; set; }

        public string Text { get; set; } = "";

        public HFONT Font { get; set; }

        public System.Drawing.Size Measure(string text, int maxWidth)
        {
            var hdc = PInvoke.GetDC(Hwnd);
            try
            {
                var old = PInvoke.SelectObject(hdc, Font);
                var rect = new RECT { right = maxWidth, bottom = 1000 };
                fixed (char* p = text)
                {
                    PInvoke.DrawText(hdc, p, text.Length, &rect,
                        DRAW_TEXT_FORMAT.DT_CALCRECT | DRAW_TEXT_FORMAT.DT_SINGLELINE | DRAW_TEXT_FORMAT.DT_NOPREFIX);
                }

                PInvoke.SelectObject(hdc, old);
                return new System.Drawing.Size(Math.Min(rect.right - rect.left, maxWidth), rect.bottom - rect.top);
            }
            finally
            {
                _ = PInvoke.ReleaseDC(Hwnd, hdc);
            }
        }

        public void Paint()
        {
            var hdc = PInvoke.BeginPaint(Hwnd, out var ps);
            try
            {
                EnsureBrushes();
                var all = new RECT { right = Size.Width, bottom = Size.Height };
                if (isLabel)
                {
                    PInvoke.FillRect(hdc, &all, _colorBrush);
                    var old = PInvoke.SelectObject(hdc, Font);
                    PInvoke.SetBkMode(hdc, BACKGROUND_MODE.TRANSPARENT);
                    PInvoke.SetTextColor(hdc, textColor);
                    var textRect = new RECT
                    {
                        left = Padding.Width,
                        top = Padding.Height,
                        right = Size.Width - Padding.Width,
                        bottom = Size.Height - Padding.Height,
                    };
                    fixed (char* p = Text)
                    {
                        PInvoke.DrawText(hdc, p, Text.Length, &textRect,
                            DRAW_TEXT_FORMAT.DT_SINGLELINE | DRAW_TEXT_FORMAT.DT_VCENTER | DRAW_TEXT_FORMAT.DT_NOPREFIX |
                            DRAW_TEXT_FORMAT.DT_END_ELLIPSIS);
                    }

                    PInvoke.SelectObject(hdc, old);
                }
                else
                {
                    PInvoke.FillRect(hdc, &all, _keyBrush);
                    var t = Thickness;
                    var top = new RECT { right = Size.Width, bottom = t };
                    var bottom = new RECT { top = Size.Height - t, right = Size.Width, bottom = Size.Height };
                    var left = new RECT { right = t, bottom = Size.Height };
                    var right = new RECT { left = Size.Width - t, right = Size.Width, bottom = Size.Height };
                    PInvoke.FillRect(hdc, &top, _colorBrush);
                    PInvoke.FillRect(hdc, &bottom, _colorBrush);
                    PInvoke.FillRect(hdc, &left, _colorBrush);
                    PInvoke.FillRect(hdc, &right, _colorBrush);
                }
            }
            finally
            {
                PInvoke.EndPaint(Hwnd, in ps);
            }
        }

        /// <summary>Changes the colour; the old brush is freed and the window repainted.</summary>
        public void SetColor(uint rgb)
        {
            if (rgb == ColorRgb)
            {
                return;
            }

            ColorRgb = rgb;
            if (!_colorBrush.IsNull)
            {
                PInvoke.DeleteObject(_colorBrush);
                _colorBrush = default;
            }

            PInvoke.InvalidateRect(Hwnd, (RECT?)null, false);
        }

        public void ReleaseGdi()
        {
            if (!_colorBrush.IsNull)
            {
                PInvoke.DeleteObject(_colorBrush);
                _colorBrush = default;
            }

            if (!_keyBrush.IsNull)
            {
                PInvoke.DeleteObject(_keyBrush);
                _keyBrush = default;
            }

            if (!Font.IsNull)
            {
                PInvoke.DeleteObject(Font);
                Font = default;
            }
        }

        private void EnsureBrushes()
        {
            if (_colorBrush.IsNull)
            {
                _colorBrush = PInvoke.CreateSolidBrush(ToColorRef(ColorRgb));
            }

            if (_keyBrush.IsNull)
            {
                _keyBrush = PInvoke.CreateSolidBrush(colorKey);
            }
        }
    }
}

/// <param name="ColorRgb">Frame/label colour as 0xRRGGBB (0 for a window that does not exist).</param>
internal readonly record struct OverlayWindowState(bool Visible, WINDOW_EX_STYLE ExStyle, ScreenRect Bounds, uint ColorRgb = 0, uint DisplayAffinity = 0);
