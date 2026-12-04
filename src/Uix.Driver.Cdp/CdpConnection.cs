using System.Buffers;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Uix.Driver.Cdp;

/// <summary>A message transport to one DevTools endpoint (WebSocket in production, scripted in tests).</summary>
public interface ICdpTransport : IAsyncDisposable
{
    Task SendAsync(string message, CancellationToken cancellationToken);

    /// <returns>The next message, or <c>null</c> once the connection is closed.</returns>
    Task<string?> ReceiveAsync(CancellationToken cancellationToken);
}

/// <summary>A CDP event (<c>method</c> + <c>params</c>), with the session it belongs to (<c>null</c> = browser).</summary>
public sealed record CdpEvent(string Method, string? SessionId, JsonElement Params);

/// <summary>The endpoint answered a command with an error (e.g. "No node with given id found").</summary>
public sealed class CdpErrorException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>The connection to the endpoint is gone (browser closed); every pending and later command fails with this.</summary>
public sealed class CdpConnectionClosedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The session still has an unanswered command from earlier (page hung), so this command was <b>not sent</b>. A
/// <see cref="TimeoutException"/> for every reader; the action executor needs the difference to "sent, but no answer in time".
/// </summary>
public sealed class CdpSessionHungException(string message) : TimeoutException(message);

/// <summary>
/// JSON-RPC over one DevTools WebSocket (ARCHITECTURE §6.4): all sessions of a browser in flat mode on one connection, async
/// I/O only. Every command has its own timeout (default 2 s, SPEC-PHASE3 §6); when a command of a session times out, the session
/// counts as hung and further commands to it fail at once with <see cref="TimeoutException"/> until it answers again – a hung
/// renderer blocks only its own page. Only allowlisted methods leave this class (<see cref="CdpMethods.EnsureAllowed"/>); action-tier
/// methods only with a live <see cref="CdpActionGrant"/> for their session (SPEC-PHASE4 §6.2).
/// </summary>
public sealed class CdpConnection : IAsyncDisposable
{
    private const string BrowserSession = "";

    private readonly ICdpTransport _transport;
    private readonly TimeSpan _timeout;
    private readonly ConcurrentDictionary<long, Pending> _pending = new();
    private readonly ConcurrentDictionary<string, byte> _hungSessions = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _receiveLoop;
    private long _nextId;
    private int _disposed;
    private Exception? _closed;

    public CdpConnection(ICdpTransport transport, TimeSpan? commandTimeout = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _timeout = commandTimeout ?? TimeSpan.FromSeconds(2);
        _receiveLoop = Task.Run(ReceiveLoopAsync);
    }

    /// <summary>Raised on the receive loop for every event; handlers must be quick and must not block.</summary>
    public event Action<CdpEvent>? EventReceived;

    /// <summary>Raised once when the connection closes.</summary>
    public event Action? Closed;

    public bool IsClosed => Volatile.Read(ref _closed) is not null;

    public TimeSpan CommandTimeout => _timeout;

    /// <summary>Sends a command and returns its <c>result</c>.</summary>
    /// <param name="grant">Required for action-tier methods (<see cref="CdpMethods.ActionAllowed"/>); never for reads.</param>
    /// <param name="timeout">Overrides the command timeout for this command (actions: the 1-s dispatch limit).</param>
    /// <exception cref="CdpForbiddenException">Not on the allowlist, or an action without a valid grant (never sent).</exception>
    /// <exception cref="CdpErrorException">The endpoint returned an error.</exception>
    /// <exception cref="TimeoutException">No answer within the command timeout (the command was sent).</exception>
    /// <exception cref="CdpSessionHungException">The session is known to hang (the command was not sent).</exception>
    /// <exception cref="CdpConnectionClosedException">The connection is closed.</exception>
    public async Task<JsonElement> SendAsync(
        string method, JsonObject? parameters = null, string? sessionId = null, CancellationToken cancellationToken = default, CdpActionGrant? grant = null, TimeSpan? timeout = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(method);
        CdpMethods.EnsureAllowed(method, parameters, grant, sessionId);
        if (Volatile.Read(ref _closed) is { } closed)
        {
            throw new CdpConnectionClosedException("The DevTools connection is closed (browser gone?).", closed);
        }

        var session = sessionId ?? BrowserSession;
        if (_hungSessions.ContainsKey(session))
        {
            throw new CdpSessionHungException($"The page does not respond (an earlier DevTools command is still pending after {_timeout.TotalSeconds:0.#} s).");
        }

        var id = Interlocked.Increment(ref _nextId);
        var pending = new Pending();
        _pending[id] = pending;
        try
        {
            var message = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters ?? [] };
            if (sessionId is not null)
            {
                message["sessionId"] = sessionId;
            }

            // An action command is not cancelled while it waits for the (short) send lock: once it got here, a cancellation can only
            // hit the wait for its answer, so "cancelled" always means "sent" for actions (the executor relies on that).
            await _sendLock.WaitAsync(grant is null ? cancellationToken : CancellationToken.None).ConfigureAwait(false);
            try
            {
                // Never cancel a send: an aborted WebSocket send kills the connection of every page of the browser.
                await _transport.SendAsync(message.ToJsonString(), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Close(ex);
                throw new CdpConnectionClosedException("The DevTools connection is closed (browser gone?).", ex);
            }
            finally
            {
                _sendLock.Release();
            }

            var limit = timeout ?? _timeout;
            try
            {
                return await pending.Completion.Task.WaitAsync(limit, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // The answer may still come: keep the entry so the late answer clears the hung state. If it arrived between the
                // timeout and here, clear the flag again (otherwise a quiet page would stay "hung" for good).
                _hungSessions[session] = 0;
                pending.TimedOut = true;
                if (pending.Completion.Task.IsCompleted)
                {
                    _hungSessions.TryRemove(session, out _);
                }

                throw new TimeoutException($"DevTools command {method} did not answer within {limit.TotalSeconds:0.#} s (page hung?).");
            }
        }
        finally
        {
            if (!pending.TimedOut)
            {
                _pending.TryRemove(id, out _);
            }
        }
    }

    /// <summary>
    /// Sends an action-tier command without waiting for its answer and even to a session that hangs (the renderer queues it): for
    /// releasing what an earlier event pressed (a mouse button, a key) when that event did not return in time (CLAUDE.md
    /// invariant 20: every pressed key is released). The late answer is dropped.
    /// </summary>
    /// <exception cref="CdpForbiddenException">Not an action-tier method or no valid grant (never sent).</exception>
    public async Task PostAsync(string method, JsonObject? parameters, string sessionId, CdpActionGrant grant)
    {
        ArgumentException.ThrowIfNullOrEmpty(method);
        ArgumentNullException.ThrowIfNull(grant);
        if (!CdpMethods.IsActionAllowed(method))
        {
            throw new CdpForbiddenException($"Only action-tier methods can be posted, not '{method}'.");
        }

        CdpMethods.EnsureAllowed(method, parameters, grant, sessionId);
        if (Volatile.Read(ref _closed) is not null)
        {
            return;
        }

        var id = Interlocked.Increment(ref _nextId);
        _pending[id] = new Pending { TimedOut = true }; // its answer only clears the entry (and the hung state of the session)
        var message = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters ?? [], ["sessionId"] = sessionId };
        await _sendLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await _transport.SendAsync(message.ToJsonString(), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _pending.TryRemove(id, out _);
            Close(ex);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Close(new ObjectDisposedException(nameof(CdpConnection)));
        await _stop.CancelAsync().ConfigureAwait(false);
        await _transport.DisposeAsync().ConfigureAwait(false);
        try
        {
            await _receiveLoop.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // already closed
        }

        _stop.Dispose();
        _sendLock.Dispose();
    }

    private async Task ReceiveLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var text = await _transport.ReceiveAsync(_stop.Token).ConfigureAwait(false);
                if (text is null)
                {
                    break;
                }

                Dispatch(text);
            }

            Close(new CdpConnectionClosedException("The DevTools endpoint closed the connection."));
        }
        catch (Exception ex)
        {
            Close(ex);
        }
    }

    private void Dispatch(string text)
    {
        JsonDocument document;
        try
        {
            // DOM.getDocument { depth: -1 } nests two JSON levels per DOM level: deep pages exceed the default limit of 64.
            document = JsonDocument.Parse(text, s_parseOptions);
        }
        catch (JsonException ex)
        {
            // Fail the command it answers (if the id can be read) instead of letting it time out and mark the page hung.
            if (ReadId(text) is { } failedId && _pending.TryRemove(failedId, out var failed))
            {
                failed.Completion.TrySetException(new CdpErrorException(0, $"Unreadable DevTools answer: {ex.Message}"));
            }

            return;
        }

        using (document)
        {
            var root = document.RootElement;
            var session = root.TryGetProperty("sessionId", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()! : BrowserSession;
            _hungSessions.TryRemove(session, out _); // the session answers again
            if (root.TryGetProperty("id", out var idElement) && idElement.TryGetInt64(out var id))
            {
                if (!_pending.TryRemove(id, out var pending))
                {
                    return;
                }

                if (root.TryGetProperty("error", out var error))
                {
                    var code = error.TryGetProperty("code", out var c) && c.TryGetInt32(out var n) ? n : 0;
                    var message = error.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
                    pending.Completion.TrySetException(new CdpErrorException(code, message));
                }
                else
                {
                    pending.Completion.TrySetResult(root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object ? result.Clone() : s_emptyResult);
                }

                return;
            }

            if (root.TryGetProperty("method", out var method) && method.GetString() is { } name)
            {
                var parameters = root.TryGetProperty("params", out var p) ? p.Clone() : default;
                try
                {
                    EventReceived?.Invoke(new CdpEvent(name, session.Length == 0 ? null : session, parameters));
                }
                catch (Exception)
                {
                    // A faulty handler must not stop the receive loop.
                }
            }
        }
    }

    private void Close(Exception reason)
    {
        if (Interlocked.CompareExchange(ref _closed, reason, null) is not null)
        {
            return;
        }

        foreach (var (id, pending) in _pending)
        {
            if (_pending.TryRemove(id, out _))
            {
                pending.Completion.TrySetException(new CdpConnectionClosedException("The DevTools connection is closed (browser gone?).", reason));
            }
        }

        try
        {
            Closed?.Invoke();
        }
        catch (Exception)
        {
            // ignore
        }
    }

    private static readonly JsonDocumentOptions s_parseOptions = new() { MaxDepth = 8192 };

    /// <summary>An answer without a result object becomes <c>{}</c>, so callers can always use <c>TryGetProperty</c>.</summary>
    private static readonly JsonElement s_emptyResult = JsonDocument.Parse("{}").RootElement.Clone();

    /// <summary>The top-level <c>id</c> of a message that cannot be parsed as a whole.</summary>
    private static long? ReadId(string text)
    {
        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text), new JsonReaderOptions { MaxDepth = 8192 });
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 1 && reader.ValueTextEquals("id") &&
                    reader.Read() && reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var id))
                {
                    return id;
                }
            }
        }
        catch (JsonException)
        {
            // malformed before the id
        }

        return null;
    }

    private sealed class Pending
    {
        public TaskCompletionSource<JsonElement> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool TimedOut { get; set; }
    }
}

/// <summary>The production transport: a <see cref="ClientWebSocket"/> to a loopback DevTools endpoint.</summary>
public sealed class WebSocketCdpTransport : ICdpTransport
{
    private readonly ClientWebSocket _socket = new();

    private WebSocketCdpTransport()
    {
        _socket.Options.KeepAliveInterval = TimeSpan.Zero;
        _socket.Options.Proxy = null; // loopback only, never through a configured proxy (invariant 13)
    }

    /// <exception cref="ArgumentException">Not a loopback <c>ws://</c> URL (CLAUDE.md invariant 13: loopback only).</exception>
    public static async Task<WebSocketCdpTransport> ConnectAsync(Uri webSocketUrl, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(webSocketUrl);
        if (webSocketUrl.Scheme != "ws" || !CdpEndpoint.IsLoopbackHost(webSocketUrl.Host))
        {
            throw new ArgumentException($"Only loopback ws:// DevTools endpoints are allowed, not '{webSocketUrl}'.", nameof(webSocketUrl));
        }

        var transport = new WebSocketCdpTransport();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        try
        {
            await transport._socket.ConnectAsync(webSocketUrl, cts.Token).ConfigureAwait(false);
            return transport;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            transport._socket.Dispose();
            throw new TimeoutException($"Connecting to {webSocketUrl} took longer than {timeout.TotalSeconds:0.#} s.");
        }
        catch
        {
            transport._socket.Dispose();
            throw;
        }
    }

    public Task SendAsync(string message, CancellationToken cancellationToken) =>
        _socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, endOfMessage: true, cancellationToken);

    public async Task<string?> ReceiveAsync(CancellationToken cancellationToken)
    {
        var buffer = new ArrayBufferWriter<byte>(64 * 1024);
        while (true)
        {
            var memory = buffer.GetMemory(64 * 1024);
            ValueWebSocketReceiveResult result;
            try
            {
                result = await _socket.ReceiveAsync(memory, cancellationToken).ConfigureAwait(false);
            }
            catch (WebSocketException)
            {
                return null;
            }

            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            buffer.Advance(result.Count);
            if (result.EndOfMessage)
            {
                return Encoding.UTF8.GetString(buffer.WrittenSpan);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // best effort
        }

        _socket.Dispose();
    }
}
