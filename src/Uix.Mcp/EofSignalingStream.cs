namespace Uix.Mcp;

/// <summary>
/// Read-only wrapper that reports the end of the input (a read returning 0 bytes) once. The MCP SDK lets running tool
/// handlers continue after stdin EOF and waits for them; <see cref="McpHost"/> uses this signal to cancel everything,
/// so <c>uix mcp</c> exits right after the host closed stdin.
/// </summary>
internal sealed class EofSignalingStream(Stream inner, Action onEof) : Stream
{
    private int _signaled;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        try
        {
            return Check(inner.Read(buffer), buffer.Length);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            Signal();
            throw;
        }
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        try
        {
            return Check(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false), buffer.Length);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // A broken input pipe ends the session like EOF.
            Signal();
            throw;
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }

    private int Check(int read, int requested)
    {
        if (read == 0 && requested > 0)
        {
            Signal();
        }

        return read;
    }

    private void Signal()
    {
        if (Interlocked.Exchange(ref _signaled, 1) == 0)
        {
            onEof();
        }
    }
}
