using System.Text;

namespace Uix.Inspector.Bridge;

/// <summary>Connects to the daemon pipe; returns the stream and whether the daemon had to be started.</summary>
internal delegate Task<DaemonLink> DaemonConnector(bool autoStart, CancellationToken cancellationToken);

/// <param name="Stream">Duplex pipe stream to the daemon (NDJSON).</param>
internal sealed record DaemonLink(Stream Stream, bool DaemonStarted);

/// <summary>
/// Relays NDJSON lines between the daemon pipe and a page without interpreting them (ARCHITECTURE §3 "Bridge"):
/// every line from the pipe goes to <c>onLine</c>, every <see cref="SendAsync"/> becomes one line on the pipe.
/// The only check is framing: a message with a raw line break would split into two messages, so it is rejected.
/// </summary>
internal sealed class LineBridge : IAsyncDisposable
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly Stream _pipe;
    private readonly Func<string, Task> _onLine;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource<string> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _started;
    private int _disposed;

    /// <param name="onLine">Receives each line (without the newline), awaited in order, so messages keep their order.</param>
    public LineBridge(Stream pipe, Func<string, Task> onLine)
    {
        _pipe = pipe ?? throw new ArgumentNullException(nameof(pipe));
        _onLine = onLine ?? throw new ArgumentNullException(nameof(onLine));
    }

    /// <summary>Completes with a human-readable reason when the pipe ends (daemon gone) or the bridge is disposed.</summary>
    public Task<string> Completion => _completion.Task;

    /// <summary>Starts relaying pipe → page. Call after the page knows it is connected.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 0)
        {
            _ = Task.Run(ReadLoopAsync);
        }
    }

    /// <summary>Writes one message as one line to the pipe.</summary>
    /// <exception cref="ArgumentException">The message contains a raw CR or LF.</exception>
    /// <exception cref="IOException">The pipe is broken (the read loop reports the disconnect).</exception>
    public async Task SendAsync(string message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.AsSpan().IndexOfAny('\r', '\n') >= 0)
        {
            throw new ArgumentException("A JSON-RPC message must be a single line (no raw CR/LF).", nameof(message));
        }

        var bytes = new byte[Utf8.GetByteCount(message) + 1];
        Utf8.GetBytes(message, bytes);
        bytes[^1] = (byte)'\n';

        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        // Also stop on dispose: a write stuck on a pipe nobody reads must not keep the lock DisposeAsync waits for.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
        try
        {
            await _writeLock.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new ObjectDisposedException(nameof(LineBridge));
        }

        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            await _pipe.WriteAsync(bytes, linked.Token).ConfigureAwait(false);
            await _pipe.FlushAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new ObjectDisposedException(nameof(LineBridge));
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            // Closing the pipe is what tells the daemon this client is gone (picker owner rule, invariant 4a).
            await _pipe.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }

        _completion.TrySetResult("closed by the Inspector");
    }

    private async Task ReadLoopAsync()
    {
        string reason;
        try
        {
            using var reader = new StreamReader(_pipe, Utf8, detectEncodingFromByteOrderMarks: false, bufferSize: 64 * 1024, leaveOpen: true);
            while (true)
            {
                var line = await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false);
                if (line is null)
                {
                    reason = "the daemon closed the connection";
                    break;
                }

                if (line.Length > 0)
                {
                    await _onLine(line).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            reason = "closed by the Inspector";
        }
        catch (ObjectDisposedException)
        {
            reason = "closed by the Inspector";
        }
        catch (IOException ex)
        {
            reason = $"connection to the daemon lost ({ex.Message})";
        }
        catch (Exception ex)
        {
            reason = $"bridge failed ({ex.GetType().Name}: {ex.Message})";
        }

        _completion.TrySetResult(reason);
    }
}
