using System.Buffers.Binary;
using Uix.Protocol.Bridge;

namespace Uix.NativeHost;

/// <summary>Why a frame from the browser could not be read; the stream is out of sync then and the host ends (exit 3).</summary>
public sealed class FramingException(string message) : Exception(message);

/// <summary>
/// Chromium's Native Messaging framing (SPEC-PHASE6 §4.1): a 4-byte length in native byte order (little endian on Windows x64/ARM64)
/// followed by that many bytes of UTF-8 JSON.
/// </summary>
public static class NativeMessaging
{
    /// <summary>
    /// Reads one frame; <c>null</c> at a clean end of the stream (EOF before a length). A partial length or body, a length of 0 or
    /// one above <paramref name="maxLength"/> is a <see cref="FramingException"/>.
    /// </summary>
    public static async Task<byte[]?> ReadFrameAsync(Stream input, int maxLength, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var header = new byte[4];
        var read = await ReadFullyAsync(input, header, cancellationToken).ConfigureAwait(false);
        if (read == 0)
        {
            return null;
        }

        if (read < header.Length)
        {
            throw new FramingException($"Truncated frame header ({read} of 4 bytes).");
        }

        var length = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (length == 0 || length > (uint)maxLength)
        {
            throw new FramingException($"Frame length {length} is outside 1..{maxLength}.");
        }

        var body = new byte[length];
        if (await ReadFullyAsync(input, body, cancellationToken).ConfigureAwait(false) < body.Length)
        {
            throw new FramingException($"Truncated frame body (expected {length} bytes).");
        }

        return body;
    }

    /// <summary>Writes one frame; the body must not exceed <see cref="BridgeInfo.MaxHostToBrowserBytes"/> (the caller checks).</summary>
    public static async Task WriteFrameAsync(Stream output, ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);
        var header = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)body.Length);
        await output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await output.WriteAsync(body, cancellationToken).ConfigureAwait(false);
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> ReadFullyAsync(Stream input, byte[] buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = await input.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false);
            if (n == 0)
            {
                break;
            }

            total += n;
        }

        return total;
    }
}
