using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Uix.Inspector.DevBridge;
using Uix.Tests.Shared;

namespace Uix.Inspector.Tests;

public class WebSocketHandshakeTests
{
    private const string Origin = "http://localhost:5173";
    private const string Token = "s3cr3t-token_value";
    private const string Key = "dGhlIHNhbXBsZSBub25jZQ==";

    private static string Request(
        string target = "/?token=" + Token + "&autostart=1",
        string host = "127.0.0.1:47800",
        string? origin = Origin,
        string version = "13",
        string key = Key,
        string extra = "") =>
        $"GET {target} HTTP/1.1\r\nHost: {host}\r\nUpgrade: websocket\r\nConnection: keep-alive, Upgrade\r\n" +
        (origin is null ? "" : $"Origin: {origin}\r\n") +
        $"Sec-WebSocket-Version: {version}\r\nSec-WebSocket-Key: {key}\r\n{extra}";

    private static HandshakeResult Evaluate(string request) => WebSocketHandshake.Evaluate(request, 47800, Origin, Token);

    [Fact]
    public void Accepts_the_dev_page_with_the_rfc_6455_accept_value()
    {
        var result = Evaluate(Request());
        Assert.True(result.Accepted);
        Assert.True(result.AutoStart);
        // Example key and accept value from RFC 6455 §1.3.
        Assert.Contains("Sec-WebSocket-Accept: s3pPLMBiTxaQ9kYGzzhZRbK+xOo=\r\n", result.Response);
        Assert.StartsWith("HTTP/1.1 101 Switching Protocols\r\n", result.Response);
        Assert.EndsWith("\r\n\r\n", result.Response);
        Assert.False(Evaluate(Request(target: "/?token=" + Token)).AutoStart);
    }

    [Theory]
    [InlineData("/?token=wrong", 403)]
    [InlineData("/?token=", 403)]
    [InlineData("/", 403)]
    [InlineData("/other?token=" + Token, 404)]
    public void Refuses_a_wrong_or_missing_token_and_other_paths(string target, int status) =>
        Assert.Equal(status, Evaluate(Request(target: target)).Status);

    [Theory]
    [InlineData("localhost:47800")]
    [InlineData("127.0.0.1:47801")]
    [InlineData("attacker.example:47800")]
    public void Refuses_other_host_headers_against_dns_rebinding(string host) =>
        Assert.Equal(403, Evaluate(Request(host: host)).Status);

    [Theory]
    [InlineData("http://evil.example")]
    [InlineData("http://localhost:5174")]
    [InlineData("https://localhost:5173")]
    [InlineData("null")]
    [InlineData(null)]
    public void Refuses_every_origin_but_the_dev_server(string? origin) =>
        Assert.Equal(403, Evaluate(Request(origin: origin)).Status);

    [Fact]
    public void Refuses_malformed_upgrades()
    {
        Assert.Equal(426, Evaluate(Request(version: "8")).Status);
        Assert.Contains("Sec-WebSocket-Version: 13", Evaluate(Request(version: "8")).Response);
        Assert.Equal(400, Evaluate(Request(key: "short")).Status);
        Assert.Equal(400, Evaluate(Request(extra: "Origin: http://evil.example\r\n")).Status); // duplicate Origin
        Assert.Equal(405, Evaluate(Request().Replace("GET ", "POST ", StringComparison.Ordinal)).Status);
        Assert.Equal(400, Evaluate("garbage").Status);
        Assert.Equal(426, Evaluate(Request().Replace("Upgrade: websocket", "Upgrade: h2c", StringComparison.Ordinal)).Status);
    }

    [Fact]
    public void Tokens_are_random_and_url_safe()
    {
        var a = WebSocketHandshake.CreateToken();
        var b = WebSocketHandshake.CreateToken();
        Assert.NotEqual(a, b);
        Assert.Equal(43, a.Length);
        Assert.Matches("^[A-Za-z0-9_-]+$", a);
    }

    [Fact]
    public void Close_reasons_are_cut_to_123_utf8_bytes()
    {
        var reason = DevWebSocketServer.TruncateUtf8(new string('ä', 100), 123);
        Assert.True(Encoding.UTF8.GetByteCount(reason) <= 123);
        Assert.EndsWith("…", reason);
        Assert.Equal("short", DevWebSocketServer.TruncateUtf8("short", 123));
    }
}

/// <summary>The dev bridge end to end: browser-like WebSocket client ↔ bridge ↔ real daemon RPC host (fake platform).</summary>
public sealed class DevWebSocketServerTests : IAsyncDisposable
{
    private const string Origin = "http://localhost:5173";
    private readonly TestDaemon _daemon = new();
    private readonly DevWebSocketServer _server;

    public DevWebSocketServerTests()
    {
        _server = new DevWebSocketServer(0, Origin, _daemon.Connector);
        _server.Start();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        await _daemon.DisposeAsync();
    }

    private async Task<ClientWebSocket> OpenAsync(string? token = null, string origin = Origin, string host = "127.0.0.1")
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", origin);
        socket.Options.CollectHttpResponseDetails = true;
        var uri = new Uri($"ws://{host}:{_server.Port}/?token={Uri.EscapeDataString(token ?? _server.Token)}&autostart=0");
        await socket.ConnectAsync(uri, Ct);
        return socket;
    }

    private static async Task SendAsync(ClientWebSocket socket, string text) =>
        await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, Ct);

    private static async Task<WebSocketReceiveResult> ReceiveAsync(ClientWebSocket socket, StringBuilder text)
    {
        var buffer = new byte[64 * 1024];
        while (true)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var result = await socket.ReceiveAsync(buffer, timeout.Token);
            text.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
            if (result.EndOfMessage || result.MessageType == WebSocketMessageType.Close)
            {
                return result;
            }
        }
    }

    private static async Task<JsonDocument> ReceiveJsonAsync(ClientWebSocket socket)
    {
        var text = new StringBuilder();
        var result = await ReceiveAsync(socket, text);
        Assert.Equal(WebSocketMessageType.Text, result.MessageType);
        return JsonDocument.Parse(text.ToString());
    }

    [Fact]
    public async Task Relays_json_rpc_frames_to_the_daemon_and_back()
    {
        using var socket = await OpenAsync();
        Assert.Equal(HttpStatusCode.SwitchingProtocols, socket.HttpStatusCode);

        await SendAsync(socket, """{"jsonrpc":"2.0","id":1,"method":"system.hello","params":{"client":"browser","protocolVersion":1}}""");
        using (var hello = await ReceiveJsonAsync(socket))
        {
            Assert.Equal("9.9.9-test", hello.RootElement.GetProperty("result").GetProperty("serverVersion").GetString());
        }

        await SendAsync(socket, """{"jsonrpc":"2.0","id":2,"method":"selector.validate","params":{"text":"window["}}""");
        using var syntax = await ReceiveJsonAsync(socket);
        var error = syntax.RootElement.GetProperty("error");
        Assert.Equal(-32001, error.GetProperty("code").GetInt32());
        Assert.Equal(7, error.GetProperty("data").GetProperty("start").GetInt32());
    }

    [Theory]
    [InlineData("wrong-token", Origin, "127.0.0.1")]
    [InlineData(null, "http://evil.example", "127.0.0.1")]
    [InlineData(null, Origin, "localhost")]
    public async Task Refuses_wrong_token_origin_or_host_with_403(string? token, string origin, string host)
    {
        var ex = await Assert.ThrowsAsync<WebSocketException>(() => OpenAsync(token, origin, host));
        Assert.Contains("403", ex.Message + ex.InnerException?.Message);
        Assert.Equal(0, _daemon.Server.ConnectedClients);
    }

    [Fact]
    public async Task Listens_on_loopback_ipv4_only()
    {
        using var v6 = new System.Net.Sockets.TcpClient(System.Net.Sockets.AddressFamily.InterNetworkV6);
        await Assert.ThrowsAnyAsync<System.Net.Sockets.SocketException>(() => v6.ConnectAsync(IPAddress.IPv6Loopback, _server.Port, Ct).AsTask());
        Assert.Equal($"ws://127.0.0.1:{_server.Port}/", _server.BridgeUri.ToString());
        var page = _server.PageUri(new Uri("http://localhost:5173/"));
        Assert.Equal($"http://localhost:5173/?bridge=ws%3A%2F%2F127.0.0.1%3A{_server.Port}%2F&token={_server.Token}", page.AbsoluteUri);
    }

    /// <summary>Invariant 4a through the dev bridge: closing the socket closes the pipe, so the daemon ends the picker.</summary>
    [Fact]
    public async Task Closing_the_socket_ends_a_picker_started_through_it()
    {
        var socket = await OpenAsync();
        await SendAsync(socket, """{"jsonrpc":"2.0","id":1,"method":"picker.start","params":{}}""");
        using (var started = await ReceiveJsonAsync(socket))
        {
            Assert.True(started.RootElement.TryGetProperty("result", out _));
        }

        Assert.True(_daemon.Server.Picker.IsActive);
        socket.Abort(); // like a closed browser tab or an HMR reload
        socket.Dispose();

        await Wait.UntilAsync(() => _daemon.Platform.Input!.Stopped && !_daemon.Server.Picker.IsActive,
            because: "the daemon must end the picker when the dev page goes away");
        await Wait.UntilAsync(() => _daemon.Server.ConnectedClients == 0);
    }

    [Fact]
    public async Task Daemon_shutdown_closes_the_socket_with_a_reason()
    {
        using var socket = await OpenAsync();
        await SendAsync(socket, """{"jsonrpc":"2.0","id":1,"method":"tree.roots","params":{}}""");
        (await ReceiveJsonAsync(socket)).Dispose();

        // The daemon must have registered the session; a client accepted during DisposeAsync is not swept (see handover).
        await Wait.UntilAsync(() => _daemon.Server.ConnectedClients == 1);
        await _daemon.Server.DisposeAsync();
        var text = new StringBuilder();
        var result = await ReceiveAsync(socket, text);
        Assert.Equal(WebSocketMessageType.Close, result.MessageType);
        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, result.CloseStatus);
        Assert.Contains("daemon", result.CloseStatusDescription);
    }

    [Fact]
    public async Task No_daemon_closes_the_socket_with_the_connect_error()
    {
        await using var server = new DevWebSocketServer(0, Origin, async (_, ct) =>
        {
            var connection = await Uix.Client.DaemonConnection.ConnectAsync(
                new Uix.Client.UixClientOptions { PipeName = $"uix.test.none.{Guid.NewGuid():N}", AutoStart = false }, ct);
            return new Bridge.DaemonLink(connection.Stream, false);
        });
        server.Start();
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", Origin);
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Port}/?token={server.Token}"), Ct);
        var result = await ReceiveAsync(socket, new StringBuilder());
        Assert.Equal(WebSocketCloseStatus.InternalServerError, result.CloseStatus);
        Assert.Contains("No Uix daemon", result.CloseStatusDescription);
    }

    [Fact]
    public async Task Binary_frames_close_the_socket()
    {
        using var socket = await OpenAsync();
        await socket.SendAsync(new byte[] { 1, 2, 3 }, WebSocketMessageType.Binary, true, Ct);
        var result = await ReceiveAsync(socket, new StringBuilder());
        Assert.Equal(WebSocketCloseStatus.InvalidMessageType, result.CloseStatus);
    }

    [Fact]
    public async Task Fragmented_messages_are_joined_and_raw_newlines_close_the_socket()
    {
        using var socket = await OpenAsync();
        var bytes = Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":1,"method":"tree.roots","params":{}}""");
        await socket.SendAsync(bytes.AsMemory(0, 10), WebSocketMessageType.Text, false, Ct);
        await socket.SendAsync(bytes.AsMemory(10), WebSocketMessageType.Text, true, Ct);
        using (var roots = await ReceiveJsonAsync(socket))
        {
            Assert.Equal(1, roots.RootElement.GetProperty("id").GetInt32());
        }

        await SendAsync(socket, "{\"jsonrpc\":\"2.0\",\n\"id\":2}");
        var result = await ReceiveAsync(socket, new StringBuilder());
        Assert.Equal(WebSocketCloseStatus.InvalidPayloadData, result.CloseStatus);
    }
}
