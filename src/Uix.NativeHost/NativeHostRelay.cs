using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Uix.Protocol;
using Uix.Protocol.Bridge;

namespace Uix.NativeHost;

/// <summary>Connects to the daemon's bridge pipe, or returns <c>null</c> if no (trusted) daemon is there right now.</summary>
public delegate Task<Stream?> DaemonConnector(CancellationToken cancellationToken);

/// <summary>
/// The relay of the native host (SPEC-PHASE6 §3/§4.1): frames from the browser (stdin) become one compact NDJSON line each on the
/// bridge pipe, lines from the daemon become frames on stdout. Every message is parsed (System.Text.Json, <see cref="BridgeInfo.MaxDepth"/>),
/// so only well-formed JSON objects pass. The host never starts a daemon (E3): without one it keeps the port open and looks again
/// every <see cref="DiscoveryInterval"/>; after a daemon restart it connects again and repeats <c>host.hello</c> and the last
/// <c>ext.hello</c>. When a daemon connection ends, the host tells the extension with its own <c>host.daemonClosed</c> (S29b).
/// stdin EOF ends the host (exit 0).
/// </summary>
public sealed class NativeHostRelay
{
    /// <summary>
    /// Re-serialization of relayed messages: compact and without HTML-safe escaping (page text would otherwise grow up to six times);
    /// control characters stay escaped, so a line never holds a raw newline (invariant 9).
    /// </summary>
    private static readonly JsonSerializerOptions Compact = new(UixJson.Options) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = false };

    public const int ExitOk = 0;
    public const int ExitFraming = 3;

    /// <summary>At most this many chunked results are reassembled at the same time.</summary>
    private const int MaxOpenChunks = 16;

    private static readonly JsonDocumentOptions s_parse = new() { MaxDepth = BridgeInfo.MaxDepth };

    private readonly HostHello _hello;
    private readonly DaemonConnector _connect;
    private readonly IHostLog _log;
    private readonly SemaphoreSlim _stdoutGate = new(1, 1);
    private readonly SemaphoreSlim _pipeGate = new(1, 1);
    private readonly Dictionary<long, ChunkBuffer> _chunks = [];
    private Stream? _pipe;
    private string? _extHello;

    public NativeHostRelay(HostHello hello, DaemonConnector connect, IHostLog log)
    {
        _hello = hello ?? throw new ArgumentNullException(nameof(hello));
        _connect = connect ?? throw new ArgumentNullException(nameof(connect));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public TimeSpan DiscoveryInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Set once a daemon connection carries messages (tests).</summary>
    public event Action? Connected;

    /// <summary>Runs until stdin ends (0) or the browser breaks the framing (<see cref="ExitFraming"/>).</summary>
    public async Task<int> RunAsync(Stream stdin, Stream stdout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stdin);
        ArgumentNullException.ThrowIfNull(stdout);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var daemon = Task.Run(() => DaemonLoopAsync(stdout, stop.Token), CancellationToken.None);
        int exit;
        try
        {
            exit = await BrowserLoopAsync(stdin, stop.Token).ConfigureAwait(false);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await DropPipeAsync().ConfigureAwait(false);
            try
            {
                await daemon.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // stopping
            }
        }

        return exit;
    }

    // ---- browser → daemon ----

    private async Task<int> BrowserLoopAsync(Stream stdin, CancellationToken cancellationToken)
    {
        while (true)
        {
            byte[]? frame;
            try
            {
                frame = await NativeMessaging.ReadFrameAsync(stdin, BridgeInfo.MaxBrowserToHostBytes, cancellationToken).ConfigureAwait(false);
            }
            catch (FramingException ex)
            {
                _log.Write($"framing error from the browser: {ex.Message}; exiting");
                return ExitFraming;
            }
            catch (OperationCanceledException)
            {
                return ExitOk;
            }
            catch (IOException ex)
            {
                _log.Write($"stdin failed ({ex.GetType().Name}); exiting");
                return ExitOk;
            }

            if (frame is null)
            {
                _log.Write("stdin closed (port closed, service worker stopped or browser exited); exiting");
                return ExitOk;
            }

            await FromBrowserAsync(frame, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task FromBrowserAsync(byte[] frame, CancellationToken cancellationToken)
    {
        if (Parse(frame) is not { } message)
        {
            _log.Write($"dropped a malformed message from the extension ({frame.Length} bytes)");
            return;
        }

        var method = message["method"] is JsonValue m && m.TryGetValue<string>(out var name) ? name : null;
        if (method == BridgeMethods.Chunk)
        {
            if (Reassemble(message) is { } complete)
            {
                if (Parse(Encoding.UTF8.GetBytes(complete.Text)) is { } whole)
                {
                    await ToDaemonAsync(whole, null, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    _log.Write($"dropped a malformed chunked message (id {complete.Id})");
                    await SendDaemonErrorAsync(complete.Id, BridgeErrorCodes.InvalidParams, "The extension sent a malformed chunked result.", cancellationToken).ConfigureAwait(false);
                }
            }

            return;
        }

        await ToDaemonAsync(message, method, cancellationToken).ConfigureAwait(false);
    }

    private async Task ToDaemonAsync(JsonObject message, string? method, CancellationToken cancellationToken)
    {
        // One compact line: System.Text.Json escapes control characters, so the line has no raw newline (invariant 9).
        var line = message.ToJsonString(Compact);
        if (method == BridgeMethods.ExtHello)
        {
            _extHello = line;
        }

        if (!await WriteLineAsync(line, cancellationToken).ConfigureAwait(false))
        {
            _log.Write($"no daemon connected; dropped {Describe(message, method)}");
        }
    }

    private ChunkResult? Reassemble(JsonObject message)
    {
        BridgeChunk? chunk;
        try
        {
            chunk = message["params"]?.Deserialize<BridgeChunk>(UixJson.Options);
        }
        catch (JsonException)
        {
            chunk = null;
        }

        if (chunk is null)
        {
            _log.Write("dropped a malformed chunk");
            return null;
        }

        var size = Encoding.UTF8.GetByteCount(chunk.Data);
        if (!_chunks.TryGetValue(chunk.Id, out var buffer))
        {
            if (chunk.Seq != 0 || _chunks.Count >= MaxOpenChunks)
            {
                _log.Write($"dropped chunk {chunk.Seq} of id {chunk.Id} (no open result or too many open results)");
                return null;
            }

            buffer = new ChunkBuffer();
            _chunks[chunk.Id] = buffer;
        }

        if (!buffer.Failed)
        {
            if (chunk.Seq != buffer.NextSeq || size > BridgeInfo.MaxChunkBytes || buffer.Bytes + size > BridgeInfo.MaxReassembledBytes)
            {
                buffer.Failed = true;
                buffer.Text.Clear();
                _log.Write($"chunked result of id {chunk.Id} rejected (seq {chunk.Seq}, {buffer.Bytes + size} bytes)");
                _ = SendDaemonErrorAsync(chunk.Id, BridgeErrorCodes.TooLarge, $"The result is larger than {BridgeInfo.MaxReassembledBytes} bytes or its pieces are out of order.", CancellationToken.None);
            }
            else
            {
                buffer.Text.Append(chunk.Data);
                buffer.Bytes += size;
                buffer.NextSeq++;
            }
        }

        if (!chunk.Last)
        {
            return null;
        }

        _chunks.Remove(chunk.Id);
        return buffer.Failed ? null : new ChunkResult(chunk.Id, buffer.Text.ToString());
    }

    // ---- daemon → browser ----

    private async Task DaemonLoopAsync(Stream stdout, CancellationToken cancellationToken)
    {
        var waiting = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            Stream? pipe;
            try
            {
                pipe = await _connect(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
            {
                pipe = null;
            }

            if (pipe is null)
            {
                if (!waiting)
                {
                    _log.Write("no Uix daemon found; waiting (the host never starts one)");
                    waiting = true;
                }

                try
                {
                    await Task.Delay(DiscoveryInterval, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                continue;
            }

            waiting = false;
            await _pipeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                _pipe = pipe;
                await WriteLineCoreAsync(pipe, JsonSerializer.Serialize(new { jsonrpc = "2.0", method = BridgeMethods.HostHello, @params = _hello }, UixJson.Options), cancellationToken).ConfigureAwait(false);
                if (_extHello is { } extHello)
                {
                    await WriteLineCoreAsync(pipe, extHello, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (IOException)
            {
                _pipe = null;
            }
            finally
            {
                _pipeGate.Release();
            }

            if (_pipe is null)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                continue;
            }

            _log.Write("connected to the Uix daemon");
            Connected?.Invoke();
            try
            {
                await PumpDaemonAsync(pipe, stdout, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                // the daemon went away
            }
            finally
            {
                await DropPipeAsync().ConfigureAwait(false);
            }

            _log.Write("daemon connection closed; looking for a daemon again");
            // S29b: tell the extension, so its popup stops saying "connected" and it refuses act.* until the next daemon.hello.
            if (!await TellBrowserDaemonClosedAsync(stdout, cancellationToken).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    /// <summary>Methods only the host sends (<c>host.hello</c> to the daemon, <c>host.daemonClosed</c> to the extension).</summary>
    private const string HostMethodPrefix = "host.";

    private async Task PumpDaemonAsync(Stream pipe, Stream stdout, CancellationToken cancellationToken)
    {
        var reader = new BoundedLineReader(pipe, BridgeInfo.MaxHostToBrowserBytes * 2);
        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                return;
            }

            if (line.Length == 0)
            {
                continue;
            }

            if (line.TooLong || line.Bytes.Length > BridgeInfo.MaxHostToBrowserBytes)
            {
                var id = line.TooLong ? null : (Parse(line.Bytes)?["id"] as JsonValue);
                _log.Write($"daemon message of {(line.TooLong ? "more than " + reader.MaxLineBytes : line.Bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))} bytes exceeds the browser limit; not sent");
                if (id is not null && id.TryGetValue<long>(out var requestId))
                {
                    await SendDaemonErrorAsync(requestId, BridgeErrorCodes.TooLarge, $"The message exceeds the browser's limit of {BridgeInfo.MaxHostToBrowserBytes} bytes.", cancellationToken).ConfigureAwait(false);
                }

                continue;
            }

            if (Parse(line.Bytes) is not { } message)
            {
                _log.Write($"dropped a malformed message from the daemon ({line.Bytes.Length} bytes)");
                continue;
            }

            // host.* notifications belong to the host alone (S29b review: a daemon must not fake host.daemonClosed or host.hello).
            if (message["method"] is JsonValue method && method.TryGetValue<string>(out var name) && name.StartsWith(HostMethodPrefix, StringComparison.Ordinal))
            {
                _log.Write("dropped a host.* message from the daemon");
                continue;
            }

            var body = Encoding.UTF8.GetBytes(message.ToJsonString(Compact));
            if (body.Length > BridgeInfo.MaxHostToBrowserBytes)
            {
                _log.Write($"daemon message of {body.Length} bytes exceeds the browser limit; not sent");
                if (message["id"] is JsonValue bodyId && bodyId.TryGetValue<long>(out var tooLargeId))
                {
                    await SendDaemonErrorAsync(tooLargeId, BridgeErrorCodes.TooLarge, $"The message exceeds the browser's limit of {BridgeInfo.MaxHostToBrowserBytes} bytes.", cancellationToken).ConfigureAwait(false);
                }

                continue;
            }

            await _stdoutGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await NativeMessaging.WriteFrameAsync(stdout, body, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _stdoutGate.Release();
            }
        }
    }

    /// <summary>The host's own message to the extension (<see cref="BridgeMethods.HostDaemonClosed"/>); <c>false</c> once stdout is gone or stopping.</summary>
    private async Task<bool> TellBrowserDaemonClosedAsync(Stream stdout, CancellationToken cancellationToken)
    {
        var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new { jsonrpc = "2.0", method = BridgeMethods.HostDaemonClosed, @params = new HostDaemonClosed() }, UixJson.Options));
        try
        {
            await _stdoutGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await NativeMessaging.WriteFrameAsync(stdout, body, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _stdoutGate.Release();
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (IOException)
        {
            return false; // the browser closed the port; the browser loop ends the host
        }
    }

    // ---- helpers ----

    private async Task<bool> WriteLineAsync(string line, CancellationToken cancellationToken)
    {
        await _pipeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_pipe is not { } pipe)
            {
                return false;
            }

            await WriteLineCoreAsync(pipe, line, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        finally
        {
            _pipeGate.Release();
        }
    }

    private static async Task WriteLineCoreAsync(Stream pipe, string line, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        await pipe.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await pipe.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private Task SendDaemonErrorAsync(long id, int code, string message, CancellationToken cancellationToken) =>
        WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, error = new { code, message } }, UixJson.Options), cancellationToken);

    private async Task DropPipeAsync()
    {
        await _pipeGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_pipe is { } pipe)
            {
                _pipe = null;
                await pipe.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _pipeGate.Release();
        }
    }

    private static JsonObject? Parse(byte[] bytes)
    {
        try
        {
            return JsonNode.Parse(bytes, documentOptions: s_parse) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Describe(JsonObject message, string? method) =>
        method ?? (message["id"] is not null ? $"a result for id {message["id"]!.ToJsonString()}" : "a message");

    private sealed class ChunkBuffer
    {
        public StringBuilder Text { get; } = new();

        public long Bytes { get; set; }

        public int NextSeq { get; set; }

        public bool Failed { get; set; }
    }

    private sealed record ChunkResult(long Id, string Text);
}

/// <summary>Reads LF-terminated lines of at most <see cref="MaxLineBytes"/> bytes (longer lines are skipped and flagged).</summary>
internal sealed class BoundedLineReader(Stream stream, int maxLineBytes)
{
    private readonly byte[] _buffer = new byte[64 * 1024];
    private int _start;
    private int _end;

    public int MaxLineBytes { get; } = maxLineBytes;

    /// <summary>The next line (without LF/CR), <c>null</c> at the end of the stream.</summary>
    public async Task<Line?> ReadLineAsync(CancellationToken cancellationToken)
    {
        using var line = new MemoryStream();
        var tooLong = false;
        while (true)
        {
            var newline = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
            var take = newline >= 0 ? newline - _start : _end - _start;
            if (!tooLong)
            {
                if (line.Length + take > MaxLineBytes)
                {
                    tooLong = true;
                    line.SetLength(0);
                }
                else
                {
                    line.Write(_buffer, _start, take);
                }
            }

            if (newline >= 0)
            {
                _start = newline + 1;
                var bytes = line.ToArray();
                if (bytes.Length > 0 && bytes[^1] == (byte)'\r')
                {
                    bytes = bytes[..^1];
                }

                return new Line(bytes, tooLong);
            }

            _start = 0;
            _end = await stream.ReadAsync(_buffer, cancellationToken).ConfigureAwait(false);
            if (_end == 0)
            {
                return null;
            }
        }
    }

    internal sealed record Line(byte[] Bytes, bool TooLong)
    {
        public int Length => TooLong ? 1 : Bytes.Length;
    }
}
