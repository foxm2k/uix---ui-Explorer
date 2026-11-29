using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Uix.Tests.Shared;

/// <summary>A decoded 8-bit RGB PNG (row-major, 3 bytes per pixel).</summary>
internal sealed record DecodedPng(int Width, int Height, byte[] Rgb)
{
    public (byte R, byte G, byte B) Pixel(int x, int y)
    {
        var i = ((y * Width) + x) * 3;
        return (Rgb[i], Rgb[i + 1], Rgb[i + 2]);
    }

    /// <summary>All pixels as 0xRRGGBB.</summary>
    public IEnumerable<uint> Pixels()
    {
        for (var i = 0; i < Rgb.Length; i += 3)
        {
            yield return ((uint)Rgb[i] << 16) | ((uint)Rgb[i + 1] << 8) | Rgb[i + 2];
        }
    }
}

/// <summary>
/// Independent test decoder for the PNGs Uix writes (colour type 2, bit depth 8, no interlace): checks the signature, every
/// chunk CRC and the chunk order, inflates the IDAT data and undoes all five filter types.
/// </summary>
internal static class PngTestDecoder
{
    public static DecodedPng Decode(byte[] png)
    {
        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        if (!png.AsSpan(0, 8).SequenceEqual(signature))
        {
            throw new InvalidDataException("not a PNG signature");
        }

        int width = 0, height = 0;
        var idat = new MemoryStream();
        var chunks = new List<string>();
        var pos = 8;
        while (pos < png.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(pos));
            var type = Encoding.ASCII.GetString(png, pos + 4, 4);
            var data = png.AsSpan(pos + 8, length);
            var crc = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(pos + 8 + length));
            if (Crc(png.AsSpan(pos + 4, 4 + length)) != crc)
            {
                throw new InvalidDataException($"CRC mismatch in {type}");
            }

            chunks.Add(type);
            switch (type)
            {
                case "IHDR":
                    width = BinaryPrimitives.ReadInt32BigEndian(data);
                    height = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
                    if (data[8] != 8 || data[9] != 2 || data[10] != 0 || data[11] != 0 || data[12] != 0)
                    {
                        throw new InvalidDataException("unexpected IHDR format");
                    }

                    break;
                case "IDAT":
                    idat.Write(data);
                    break;
            }

            pos += 12 + length;
        }

        if (chunks.FirstOrDefault() != "IHDR" || chunks.LastOrDefault() != "IEND")
        {
            throw new InvalidDataException($"unexpected chunk order: {string.Join(",", chunks)}");
        }

        idat.Position = 0;
        using var zlib = new ZLibStream(idat, CompressionMode.Decompress);
        var raw = new MemoryStream();
        zlib.CopyTo(raw);
        var bytes = raw.ToArray();
        var stride = width * 3;
        if (bytes.Length != (stride + 1) * height)
        {
            throw new InvalidDataException($"IDAT holds {bytes.Length} bytes, expected {(stride + 1) * height}");
        }

        var rgb = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            var filter = bytes[y * (stride + 1)];
            for (var i = 0; i < stride; i++)
            {
                int x = bytes[(y * (stride + 1)) + 1 + i];
                int a = i >= 3 ? rgb[(y * stride) + i - 3] : 0;
                int b = y > 0 ? rgb[((y - 1) * stride) + i] : 0;
                int c = y > 0 && i >= 3 ? rgb[((y - 1) * stride) + i - 3] : 0;
                var predictor = filter switch
                {
                    0 => 0,
                    1 => a,
                    2 => b,
                    3 => (a + b) / 2,
                    4 => Paeth(a, b, c),
                    _ => throw new InvalidDataException($"filter {filter}"),
                };
                rgb[(y * stride) + i] = (byte)(x + predictor);
            }
        }

        return new DecodedPng(width, height, rgb);
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static uint Crc(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var d in data)
        {
            crc ^= d;
            for (var k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return crc ^ 0xFFFFFFFFu;
    }
}
