using System.ComponentModel;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.WindowsAndMessaging;
using Uix.Platform.Windows.Imaging;

namespace Uix.Platform.Windows.Capture;

/// <summary>The screen could not be read (e.g. secure desktop, locked workstation, GDI failure).</summary>
public sealed class ScreenCaptureException(string message) : Exception(message);

/// <summary>32-bit BGRA pixels, top-down rows, <c>stride = 4 * width</c>; the alpha byte is undefined.</summary>
public sealed record CapturedPixels(int Width, int Height, byte[] Bgra)
{
    public int Stride => Width * 4;
}

/// <summary>
/// Reads what the user sees (SPEC-PHASE2 §3.1): GDI <c>BitBlt</c> from the screen DC with <c>CAPTUREBLT</c> (layered windows
/// included), optionally scaled down by area averaging (<see cref="ImageScaler"/>). Runs on any thread; the calling
/// thread is switched to the per-monitor-v2 DPI context for the call so all coordinates are
/// physical pixels (invariant 7), whatever the process default is. Never talks to the target application, so a hung app
/// cannot block a capture. Windows marked with <c>WDA_EXCLUDEFROMCAPTURE</c> (the daemon's overlays) are not in the image.
/// </summary>
public static class ScreenCapture
{
    /// <summary>Bounding rectangle of all monitors in physical pixels.</summary>
    public static ScreenRect VirtualScreen
    {
        get
        {
            using var dpi = PerMonitorScope.Enter();
            return new ScreenRect(
                PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_XVIRTUALSCREEN),
                PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_YVIRTUALSCREEN),
                PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXVIRTUALSCREEN),
                PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYVIRTUALSCREEN));
        }
    }

    /// <summary>
    /// Image size for an area of <paramref name="width"/> × <paramref name="height"/> whose longest edge must not exceed
    /// <paramref name="maxDimension"/>: scaled down proportionally (each edge at least 1 px), never up.
    /// </summary>
    public static (int Width, int Height) ScaledSize(int width, int height, int? maxDimension)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (maxDimension is not { } max || Math.Max(width, height) <= max)
        {
            return (width, height);
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(max, 1, nameof(maxDimension));
        var factor = (double)max / Math.Max(width, height);
        return (Math.Clamp((int)Math.Round(width * factor), 1, max), Math.Clamp((int)Math.Round(height * factor), 1, max));
    }

    /// <summary>Captures <paramref name="area"/> (physical pixels) and scales it to <see cref="ScaledSize"/>.</summary>
    /// <exception cref="ScreenCaptureException">The screen could not be read.</exception>
    public static unsafe CapturedPixels Capture(ScreenRect area, int? maxDimension = null)
    {
        if (area.IsEmpty)
        {
            throw new ArgumentException("The capture area is empty.", nameof(area));
        }

        var (width, height) = ScaledSize(area.Width, area.Height, maxDimension);
        using var dpi = PerMonitorScope.Enter();
        var screen = PInvoke.GetDC(HWND.Null);
        if (screen.IsNull)
        {
            throw new ScreenCaptureException("The screen device context is not available.");
        }

        try
        {
            using var source = Dib.Create(screen, area.Width, area.Height);
            if (!PInvoke.BitBlt(source.Dc, 0, 0, area.Width, area.Height, screen, area.X, area.Y, ROP_CODE.SRCCOPY | ROP_CODE.CAPTUREBLT))
            {
                throw new ScreenCaptureException($"Reading the screen failed ({new Win32Exception().Message}); the desktop may be locked or secure.");
            }

            PInvoke.GdiFlush();
            var pixels = source.ToPixels();
            return width == area.Width && height == area.Height
                ? pixels
                : new CapturedPixels(width, height, ImageScaler.DownscaleBgra(pixels.Bgra, area.Width, area.Height, width, height));
        }
        finally
        {
            _ = PInvoke.ReleaseDC(HWND.Null, screen);
        }
    }

    /// <summary>A top-down 32-bit DIB section selected into its own memory DC.</summary>
    private sealed unsafe class Dib : IDisposable
    {
        private readonly HGDIOBJ _previous;
        private readonly HBITMAP _bitmap;
        private readonly void* _bits;
        private readonly int _width;
        private readonly int _height;

        private Dib(HDC dc, HBITMAP bitmap, HGDIOBJ previous, void* bits, int width, int height)
        {
            Dc = dc;
            _bitmap = bitmap;
            _previous = previous;
            _bits = bits;
            _width = width;
            _height = height;
        }

        public HDC Dc { get; }

        public static Dib Create(HDC compatibleTo, int width, int height)
        {
            var dc = PInvoke.CreateCompatibleDC(compatibleTo);
            if (dc.IsNull)
            {
                throw new ScreenCaptureException($"CreateCompatibleDC failed ({new Win32Exception().Message}).");
            }

            var info = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)sizeof(BITMAPINFOHEADER),
                    biWidth = width,
                    biHeight = -height, // negative = top-down rows
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0, // BI_RGB
                },
            };
            void* bits;
            var bitmap = PInvoke.CreateDIBSection(dc, &info, DIB_USAGE.DIB_RGB_COLORS, &bits, HANDLE.Null, 0);
            if (bitmap.IsNull || bits is null)
            {
                PInvoke.DeleteDC(dc);
                throw new ScreenCaptureException($"Allocating a {width}x{height} bitmap failed ({new Win32Exception().Message}).");
            }

            var previous = PInvoke.SelectObject(dc, bitmap);
            return new Dib(dc, bitmap, previous, bits, width, height);
        }

        public CapturedPixels ToPixels()
        {
            var bytes = new byte[checked(_width * _height * 4)];
            Marshal.Copy((nint)_bits, bytes, 0, bytes.Length);
            return new CapturedPixels(_width, _height, bytes);
        }

        public void Dispose()
        {
            PInvoke.SelectObject(Dc, _previous);
            PInvoke.DeleteObject(_bitmap);
            PInvoke.DeleteDC(Dc);
        }
    }

    /// <summary>Switches the calling thread to the per-monitor-v2 DPI context and back.</summary>
    private readonly struct PerMonitorScope : IDisposable
    {
        private readonly DPI_AWARENESS_CONTEXT _previous;

        private PerMonitorScope(DPI_AWARENESS_CONTEXT previous) => _previous = previous;

        public static PerMonitorScope Enter() =>
            new(PInvoke.SetThreadDpiAwarenessContext(NativeConstants.DpiAwarenessContextPerMonitorAwareV2));

        public void Dispose()
        {
            if (_previous != default)
            {
                PInvoke.SetThreadDpiAwarenessContext(_previous);
            }
        }
    }
}
