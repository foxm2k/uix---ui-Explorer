using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Uix.Inspector.Bridge;

namespace Uix.Inspector.DevBridge;

/// <summary>
/// Optional dev bridge (<c>--dev-ws</c>): a WebSocket endpoint on <c>127.0.0.1</c> so the page can run on the Vite dev
/// server (HMR) in a normal browser. One socket = one daemon pipe; text frames are relayed unchanged as NDJSON lines.
/// Access rules: loopback only, exact <c>Host</c>, exact dev-server <c>Origin</c>, per-session token
/// (<see cref="WebSocketHandshake"/>).
/// </summary>
internal sealed class DevWebSocketServer : IAsyncDisposable
{
    /// <summary>Most simultaneous dev connections (a browser tab or two, plus HMR reloads).</summary>
    public const int MaxConnections = 8;

    /// <summary>Largest accepted message from the page.</summary>
    public const int MaxMessageBytes = 16 * 1024 * 1024;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(5);

    private readonly TcpListener _listener;
    private readonly string _allowedOrigin;
    private readonly DaemonConnector _connector;
    private readonly IInspectorLog _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _connections = [];
    private readonly object _gate = new();
    private Task? _acceptLoop;
    private int _active;

    /// <param name="port">0 = any free port.</param>
    /// <param name="allowedOrigin">Exact <c>Origin</c> of the dev server, e.g. <c>http://localhost:5173</c>.</param>
    public DevWebSocketServer(int port, string allowedOrigin, DaemonConnector connector, IInspectorLog? log = null, string? token = null)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        _allowedOrigin = allowedOrigin ?? throw new ArgumentNullException(nameof(allowedOrigin));
        _connector = connector ?? throw new ArgumentNullException(nameof(connector));
        _log = log ?? NullInspectorLog.Instance;
        Token = token ?? WebSocketHandshake.CreateToken();
    }

    public string Token { get; }

    public int Port { get; private set; }

    /// <summary>Address the page connects to (without token).</summary>
    public Uri BridgeUri => new($"ws://127.0.0.1:{Port}/");

    public int ActiveConnections => Volatile.Read(ref _active);

    /// <summary>The page URL that connects through this bridge: <paramref name="devUrl"/> plus <c>?bridge=…&amp;token=…</c>.</summary>
    public Uri PageUri(Uri devUrl)
    {
        var builder = new UriBuilder(devUrl)
        {
            Query = $"bridge={Uri.EscapeDataString(BridgeUri.ToString())}&token={Uri.EscapeDataString(Token)}",
        };
        return builder.Uri;
    }

    public void Start()
    {
        _listener.Start(backlog: MaxConnections);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _log.Info($"dev bridge listening on {BridgeUri} (origin {_allowedOrigin})");
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        if (_acceptLoop is not null)
        {
            await _acceptLoop.ConfigureAwait(false);
        }

        Task[] connections;
        lock (_gate)
        {
            connections = [.. _connections];
        }

        await Task.WhenAll(connections).ConfigureAwait(false);
        _stop.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                break;
            }

            var task = Task.Run(() => HandleAsync(client));
            lock (_gate)
            {
                _connections.RemoveAll(t => t.IsCompleted);
                _connections.Add(task);
            }
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using var _ = client;
        client.NoDelay = true;
        var stream = client.GetStream();
        var active = Interlocked.Increment(ref _active);
        try
        {
            using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            handshakeTimeout.CancelAfter(HandshakeTimeout);
            string? head;
            try
            {
                head = await ReadRequestHeadAsync(stream, handshakeTimeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException)
            {
                return;
            }

            if (head is null)
            {
                await WriteAsciiAsync(stream, "HTTP/1.1 400 Bad Request\r\nConnection: close\r\nContent-Length: 0\r\n\r\n").ConfigureAwait(false);
                return;
            }

            var result = active > MaxConnections
                ? new HandshakeResult(503, "HTTP/1.1 503 Service Unavailable\r\nConnection: close\r\nContent-Length: 0\r\n\r\n", "too many connections", false)
                : WebSocketHandshake.Evaluate(head, Port, _allowedOrigin, Token);
            await WriteAsciiAsync(stream, result.Response).ConfigureAwait(false);
            if (!result.Accepted)
            {
                _log.Warn($"dev bridge: refused a connection ({result.Status}: {result.Problem})");
                return;
            }

            using var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions
            {
                IsServer = true,
                KeepAliveInterval = TimeSpan.FromSeconds(30),
            });
            await RelayAsync(socket, result.AutoStart).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn($"dev bridge: connection failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            Interlocked.Decrement(ref _active);
        }
    }

    private async Task RelayAsync(WebSocket socket, bool autoStart)
    {
        DaemonLink link;
        try
        {
            link = await _connector(autoStart, _stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Warn($"dev bridge: daemon connect failed: {ex.Message}");
            await CloseAsync(socket, WebSocketCloseStatus.InternalServerError, ex.Message).ConfigureAwait(false);
            return;
        }

        var sendLock = new SemaphoreSlim(1, 1);
        await using var bridge = new LineBridge(link.Stream, async line =>
        {
            var bytes = Utf8.GetBytes(line);
            await sendLock.WaitAsync(_stop.Token).ConfigureAwait(false);
            try
            {
                await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, _stop.Token).ConfigureAwait(false);
            }
            finally
            {
                sendLock.Release();
            }
        });
        _log.Info($"dev bridge: page connected{(link.DaemonStarted ? " (daemon started)" : "")}");
        bridge.Start();

        var receive = ReceiveLoopAsync(socket, bridge);
        var finished = await Task.WhenAny(receive, bridge.Completion).ConfigureAwait(false);
        if (finished == bridge.Completion)
        {
            // Daemon side ended first: tell the page why, then stop.
            var reason = await bridge.Completion.ConfigureAwait(false);
            _log.Info($"dev bridge: daemon side ended: {reason}");
            await CloseAsync(socket, WebSocketCloseStatus.EndpointUnavailable, reason).ConfigureAwait(false);

            // Give the page a moment to answer the close frame, so it sees a clean close with the reason.
            await Task.WhenAny(receive, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
        }
        else
        {
            var (status, reason) = await receive.ConfigureAwait(false);
            _log.Info($"dev bridge: page side ended: {reason}");
            if (status is { } code)
            {
                await CloseAsync(socket, code, reason).ConfigureAwait(false);
            }
        }

        // Disposing the bridge closes the pipe: the daemon sees this client go (and ends a picker it started).
    }

    /// <returns>The close status to send (<c>null</c> if the page already closed) and a reason for the log.</returns>
    private async Task<(WebSocketCloseStatus? Status, string Reason)> ReceiveLoopAsync(WebSocket socket, LineBridge bridge)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        try
        {
            while (true)
            {
                var result = await socket.ReceiveAsync(buffer, _stop.Token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return (WebSocketCloseStatus.NormalClosure, "page closed the socket");
                }

                if (result.MessageType != WebSocketMessageType.Text)
                {
                    return (WebSocketCloseStatus.InvalidMessageType, "binary frames are not supported");
                }

                if (message.Length + result.Count > MaxMessageBytes)
                {
                    return (WebSocketCloseStatus.MessageTooBig, "message too big");
                }

                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage)
                {
                    continue;
                }

                string text;
                try
                {
                    text = Utf8.GetString(message.GetBuffer(), 0, (int)message.Length);
                }
                catch (DecoderFallbackException)
                {
                    return (WebSocketCloseStatus.InvalidPayloadData, "invalid UTF-8");
                }
                finally
                {
                    message.SetLength(0);
                }

                try
                {
                    await bridge.SendAsync(text, _stop.Token).ConfigureAwait(false);
                }
                catch (ArgumentException)
                {
                    return (WebSocketCloseStatus.InvalidPayloadData, "a message contained a raw line break");
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    return (WebSocketCloseStatus.EndpointUnavailable, "the daemon connection is gone");
                }
            }
        }
        catch (OperationCanceledException)
        {
            return (WebSocketCloseStatus.EndpointUnavailable, "the Inspector is shutting down");
        }
        catch (WebSocketException ex)
        {
            return (null, $"socket error: {ex.Message}");
        }
        catch (ObjectDisposedException)
        {
            return (null, "socket closed");
        }
    }

    private static async Task CloseAsync(WebSocket socket, WebSocketCloseStatus status, string reason)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await socket.CloseOutputAsync(status, TruncateUtf8(reason, 123), timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException)
        {
            // The peer is gone already.
        }
    }

    /// <summary>A close reason may have at most 123 bytes (RFC 6455 §5.5).</summary>
    internal static string TruncateUtf8(string text, int maxBytes)
    {
        if (Utf8.GetByteCount(text) <= maxBytes)
        {
            return text;
        }

        var length = text.Length;
        while (length > 0 && Utf8.GetByteCount(text.AsSpan(0, length)) > maxBytes - 3)
        {
            length--;
        }

        if (length > 0 && char.IsHighSurrogate(text[length - 1]))
        {
            length--;
        }

        return text[..length] + "…";
    }

    /// <summary>Reads up to the empty line that ends the request head. <c>null</c> = too long or extra bytes after it.</summary>
    private static async Task<string?> ReadRequestHeadAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[WebSocketHandshake.MaxRequestBytes];
        var length = 0;
        while (length < buffer.Length)
        {
            // One byte at a time: nothing after the head may be consumed (the client waits for 101 anyway).
            var read = await stream.ReadAsync(buffer.AsMemory(length, 1), ct).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            length += read;
            if (length >= 4 && buffer[length - 4] == '\r' && buffer[length - 3] == '\n' && buffer[length - 2] == '\r' && buffer[length - 1] == '\n')
            {
                return Encoding.ASCII.GetString(buffer, 0, length - 4);
            }
        }

        return null;
    }

    private static async Task WriteAsciiAsync(NetworkStream stream, string text)
    {
        try
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(text)).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }
        catch (IOException)
        {
        }
    }
}
