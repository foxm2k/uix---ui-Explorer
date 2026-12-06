using System.Buffers.Binary;

namespace Uix.NativeHost.Tests;

/// <summary>SPEC-PHASE6 §4.1: the 4-byte framing of Native Messaging, including garbage from a broken or hostile peer.</summary>
public class FramingTests
{
    [Fact]
    public async Task Frames_round_trip_and_a_clean_eof_is_null()
    {
        using var stream = new MemoryStream();
        await NativeMessaging.WriteFrameAsync(stream, "{\"a\":1}"u8.ToArray(), CancellationToken.None);
        await NativeMessaging.WriteFrameAsync(stream, "{}"u8.ToArray(), CancellationToken.None);
        stream.Position = 0;
        Assert.Equal("{\"a\":1}"u8.ToArray(), await NativeMessaging.ReadFrameAsync(stream, 100, CancellationToken.None));
        Assert.Equal("{}"u8.ToArray(), await NativeMessaging.ReadFrameAsync(stream, 100, CancellationToken.None));
        Assert.Null(await NativeMessaging.ReadFrameAsync(stream, 100, CancellationToken.None));
    }

    [Theory]
    [InlineData(new byte[] { 1 })]
    [InlineData(new byte[] { 1, 0, 0 })]
    [InlineData(new byte[] { 0, 0, 0, 0 })]
    [InlineData(new byte[] { 5, 0, 0, 0, (byte)'{', (byte)'}' })]
    [InlineData(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF })]
    [InlineData(new byte[] { 101, 0, 0, 0 })]
    public async Task Broken_frames_are_framing_errors(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        await Assert.ThrowsAsync<FramingException>(() => NativeMessaging.ReadFrameAsync(stream, 100, CancellationToken.None));
    }

    [Fact]
    public async Task Bytes_arriving_one_at_a_time_still_form_a_frame()
    {
        var bytes = new byte[4 + 3];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 3);
        "[1]"u8.CopyTo(bytes.AsSpan(4));
        using var stream = new TrickleStream(bytes);
        Assert.Equal("[1]"u8.ToArray(), await NativeMessaging.ReadFrameAsync(stream, 100, CancellationToken.None));
    }

    /// <summary>Fuzzing: random byte streams only ever yield frames within the limit or a <see cref="FramingException"/>.</summary>
    [Fact]
    public async Task Random_input_never_escapes_as_another_exception()
    {
        var random = new Random(28);
        for (var round = 0; round < 2000; round++)
        {
            var bytes = new byte[random.Next(0, 64)];
            random.NextBytes(bytes);
            if (bytes.Length >= 4 && random.Next(2) == 0)
            {
                // plausible lengths, too
                BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)random.Next(0, 80));
            }

            using var stream = new MemoryStream(bytes);
            try
            {
                while (await NativeMessaging.ReadFrameAsync(stream, 50, CancellationToken.None) is { } frame)
                {
                    Assert.InRange(frame.Length, 1, 50);
                }
            }
            catch (FramingException)
            {
                // expected for garbage
            }
        }
    }

    private sealed class TrickleStream(byte[] data) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => data.Length;

        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_position >= data.Length || count == 0)
            {
                return 0;
            }

            buffer[offset] = data[_position++];
            return 1;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
