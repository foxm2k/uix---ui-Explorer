using System.Diagnostics;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Capture;

namespace Uix.Tests.Shared;

/// <summary>The WPF TestApp's colour swatch (AutomationId <c>ColorSwatch</c>, S10): four solid quadrants.</summary>
internal static class Swatch
{
    public const uint Red = 0xDC2828;
    public const uint Green = 0x28A03C;
    public const uint Blue = 0x1E5ADC;
    public const uint Yellow = 0xF0C81E;

    /// <summary>Waits until the swatch at <paramref name="bounds"/> is on screen (the window exists before its first frame).</summary>
    public static async Task WaitUntilPaintedAsync(ScreenRect bounds, TimeSpan? timeout = null)
    {
        var probe = new ScreenRect(bounds.X + (bounds.Width / 4), bounds.Y + (bounds.Height / 4), 1, 1);
        var watch = Stopwatch.StartNew();
        uint seen = 0;
        while (watch.Elapsed < (timeout ?? TimeSpan.FromSeconds(10)))
        {
            var pixels = ScreenCapture.Capture(probe);
            seen = ((uint)pixels.Bgra[2] << 16) | ((uint)pixels.Bgra[1] << 8) | pixels.Bgra[0];
            if (Near(seen, Red))
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.Fail($"The TestApp did not paint its colour swatch (top left is #{seen:X6}); is it started with --software-rendering?");
    }

    /// <summary>Centre pixel of each quadrant has its colour (orientation check).</summary>
    public static void AssertQuadrants(DecodedPng image)
    {
        int left = image.Width / 4, right = image.Width * 3 / 4, top = image.Height / 4, bottom = image.Height * 3 / 4;
        AssertColor(Red, image.Pixel(left, top), "top left");
        AssertColor(Green, image.Pixel(right, top), "top right");
        AssertColor(Blue, image.Pixel(left, bottom), "bottom left");
        AssertColor(Yellow, image.Pixel(right, bottom), "bottom right");
    }

    public static bool Near(uint a, uint b, int tolerance = 12) =>
        Math.Abs((int)(a >> 16) - (int)(b >> 16)) <= tolerance &&
        Math.Abs((int)((a >> 8) & 0xFF) - (int)((b >> 8) & 0xFF)) <= tolerance &&
        Math.Abs((int)(a & 0xFF) - (int)(b & 0xFF)) <= tolerance;

    private static void AssertColor(uint expected, (byte R, byte G, byte B) actual, string where)
    {
        var rgb = ((uint)actual.R << 16) | ((uint)actual.G << 8) | actual.B;
        Assert.True(Near(rgb, expected, 8), $"{where}: expected #{expected:X6}, got #{rgb:X6}");
    }
}
