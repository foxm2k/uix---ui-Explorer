using System.Runtime.InteropServices;

namespace Uix.Driver.Ocr;

/// <summary>Pixel helpers of the OCR pipeline (managed, no GDI): crop, bilinear 2× enlargement and a content hash.</summary>
public static class OcrImaging
{
    /// <summary>The part <c>[x, x + width) × [y, y + height)</c> of an image.</summary>
    public static OcrImage Crop(OcrImage image, int x, int y, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (x < 0 || y < 0 || width < 1 || height < 1 || x + width > image.Width || y + height > image.Height)
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"Crop {x},{y},{width},{height} lies outside {image.Width}x{image.Height}.");
        }

        if (x == 0 && y == 0 && width == image.Width && height == image.Height)
        {
            return image;
        }

        var result = new byte[width * height * 4];
        for (var row = 0; row < height; row++)
        {
            Buffer.BlockCopy(image.Bgra, ((y + row) * image.Width + x) * 4, result, row * width * 4, width * 4);
        }

        return new OcrImage(width, height, result);
    }

    /// <summary>
    /// Bilinear enlargement by an integer factor (pixel centres aligned: destination pixel <c>d</c> samples source position
    /// <c>(d + 0.5) / factor - 0.5</c>, clamped at the edges). Factor 1 returns the image itself.
    /// </summary>
    public static OcrImage Upscale(OcrImage image, int factor)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentOutOfRangeException.ThrowIfLessThan(factor, 1);
        if (factor == 1)
        {
            return image;
        }

        int sw = image.Width, sh = image.Height, dw = sw * factor, dh = sh * factor;
        var src = image.Bgra;
        var dst = new byte[checked(dw * dh * 4)];

        // Per destination column: the two source columns and the weight of the right one (fixed point, 8 bits).
        var x0 = new int[dw];
        var x1 = new int[dw];
        var wx = new int[dw];
        for (var dx = 0; dx < dw; dx++)
        {
            Sample(dx, factor, sw, out x0[dx], out x1[dx], out wx[dx]);
        }

        for (var dy = 0; dy < dh; dy++)
        {
            Sample(dy, factor, sh, out var y0, out var y1, out var wy);
            var row0 = y0 * sw * 4;
            var row1 = y1 * sw * 4;
            var target = dy * dw * 4;
            for (var dx = 0; dx < dw; dx++)
            {
                int a = row0 + (x0[dx] * 4), b = row0 + (x1[dx] * 4), c = row1 + (x0[dx] * 4), d = row1 + (x1[dx] * 4);
                int fx = wx[dx], gx = 256 - fx, gy = 256 - wy;
                for (var channel = 0; channel < 3; channel++)
                {
                    var top = (src[a + channel] * gx) + (src[b + channel] * fx);
                    var bottom = (src[c + channel] * gx) + (src[d + channel] * fx);
                    dst[target + channel] = (byte)(((top * gy) + (bottom * wy) + 32768) >> 16);
                }

                dst[target + 3] = 255;
                target += 4;
            }
        }

        return new OcrImage(dw, dh, dst);
    }

    /// <summary>64-bit content hash of the colour channels (the alpha byte of a screen capture is undefined and ignored).</summary>
    public static ulong Hash(OcrImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        const ulong prime = 0x100000001B3UL;
        var hash = 0xCBF29CE484222325UL ^ (ulong)image.Width ^ ((ulong)image.Height << 32);
        var words = MemoryMarshal.Cast<byte, ulong>(image.Bgra.AsSpan(0, image.Bgra.Length & ~7));
        foreach (var word in words)
        {
            hash = (hash ^ (word & 0x00FFFFFF00FFFFFFUL)) * prime;
            hash ^= hash >> 29;
        }

        for (var i = image.Bgra.Length & ~7; i < image.Bgra.Length; i++)
        {
            if ((i & 3) != 3)
            {
                hash = (hash ^ image.Bgra[i]) * prime;
            }
        }

        return hash;
    }

    private static void Sample(int destination, int factor, int size, out int lower, out int upper, out int weight)
    {
        // Source position in 1/256 pixel: ((d + 0.5) / f - 0.5) * 256.
        var position = (((2 * destination) + 1) * 128 / factor) - 128;
        if (position <= 0)
        {
            lower = upper = 0;
            weight = 0;
            return;
        }

        lower = position >> 8;
        weight = position & 255;
        if (lower >= size - 1)
        {
            lower = upper = size - 1;
            weight = 0;
            return;
        }

        upper = lower + 1;
    }
}
