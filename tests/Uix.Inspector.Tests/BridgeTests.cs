using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Uix.Inspector.Bridge;
using Uix.Tests.Shared;

namespace Uix.Inspector.Tests;

public sealed class LineBridgeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(NamedPipeServerStream Server, NamedPipeClientStream Client)> PipePairAsync()
    {
        var name = $"uix.test.bridge.{Guid.NewGuid():N}";
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(server.WaitForConnectionAsync(Ct), client.ConnectAsync(Ct));
        return (server, client);
    }

    [Fact]
    public async Task Relays_lines_unchanged_in_both_directions_and_in_order()
    {
        var (server, client) = await PipePairAsync();
        await using var _ = server;
        var received = new ConcurrentQueue<string>();
        await using var bridge = new LineBridge(client, line =>
        {
            received.Enqueue(line);
            return Task.CompletedTask;
        });
        bridge.Start();

        // The test pipe has no buffer: the daemon side must already be reading, or the write waits forever.
        using var reader = new StreamReader(server, new UTF8Encoding(false), false, 1024, leaveOpen: true);
        var read = reader.ReadLineAsync(Ct).AsTask();
        await bridge.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"x","params":{"t":"ä\\n"}}""", Ct);
        Assert.Equal("""{"jsonrpc":"2.0","id":1,"method":"x","params":{"t":"ä\\n"}}""", await read.WaitAsync(TimeSpan.FromSeconds(5), Ct));

        var lines = Enumerable.Range(0, 200).Select(i => "{\"jsonrpc\":\"2.0\",\"id\":" + i + ",\"result\":{}}").ToArray();
        await server.WriteAsync(Encoding.UTF8.GetBytes(string.Join("\n", lines) + "\n\n"), Ct);
        await Wait.UntilAsync(() => received.Count == 200);
        Assert.Equal(lines, received);
    }

    [Theory]
    [InlineData("{\"a\":1}\n{\"b\":2}")]
    [InlineData("{\"a\":\r1}")]
    public async Task Rejects_messages_with_raw_line_breaks(string message)
    {
        var (server, client) = await PipePairAsync();
        await using var _ = server;
        await using var bridge = new LineBridge(client, _ => Task.CompletedTask);
        await Assert.ThrowsAsync<ArgumentException>(() => bridge.SendAsync(message, Ct));
    }

    /// <summary>Regression: a write stuck on a pipe nobody reads must not block disposing the bridge (session switch).</summary>
    [Fact]
    public async Task Dispose_does_not_wait_for_a_stuck_write()
    {
        var (server, client) = await PipePairAsync();
        await using var _ = server; // never reads; the test pipe has no buffer
        var bridge = new LineBridge(client, _ => Task.CompletedTask);
        var stuck = bridge.SendAsync("{\"big\":\"" + new string('x', 1024 * 1024) + "\"}", Ct);
        await Task.Delay(200, Ct);
        Assert.False(stuck.IsCompleted);

        await bridge.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3), Ct);
        await Assert.ThrowsAnyAsync<Exception>(() => stuck.WaitAsync(TimeSpan.FromSeconds(3), Ct));
    }

    [Fact]
    public async Task Completes_when_the_daemon_side_closes()
    {
        var (server, client) = await PipePairAsync();
        await using var bridge = new LineBridge(client, _ => Task.CompletedTask);
        bridge.Start();
        await server.DisposeAsync();
        Assert.Contains("daemon", await bridge.Completion.WaitAsync(TimeSpan.FromSeconds(5), Ct));
    }

    [Fact]
    public async Task Dispose_closes_the_pipe_so_the_daemon_sees_the_client_go()
    {
        var (server, client) = await PipePairAsync();
        await using var _ = server;
        var bridge = new LineBridge(client, _ => Task.CompletedTask);
        bridge.Start();
        await bridge.DisposeAsync();

        var buffer = new byte[1];
        Assert.Equal(0, await server.ReadAsync(buffer, Ct)); // EOF on the daemon side
        Assert.Equal("closed by the Inspector", await bridge.Completion.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => bridge.SendAsync("{}", Ct));
    }
}

/// <summary>WebView2 bridge logic against a real daemon RPC host (fake platform), with a fake page channel.</summary>
public sealed class WebViewBridgeHostTests : IAsyncDisposable
{
    private readonly TestDaemon _daemon = new();
    private readonly FakeWebChannel _page = new();
    private readonly WebViewBridgeHost _host;

    public WebViewBridgeHostTests()
    {
        _host = new WebViewBridgeHost(_page, _daemon.Connector);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        await _daemon.DisposeAsync();
    }

    private async Task ConnectAsync(int session = 1)
    {
        await _host.OnControlAsync($$"""{"type":"connect","session":{{session}},"autoStart":true}""");
        var control = await _page.NextControlAsync();
        Assert.Equal("connected", control.GetProperty("type").GetString());
        Assert.Equal(session, control.GetProperty("session").GetInt32());
        Assert.False(control.GetProperty("daemonStarted").GetBoolean());
        Assert.Equal([4711, 4712], control.GetProperty("hostProcessIds").EnumerateArray().Select(e => e.GetInt32()));
    }

    [Fact]
    public async Task Relays_raw_json_rpc_between_page_and_daemon()
    {
        await ConnectAsync();
        Assert.True(_host.IsConnected);

        await _host.OnLineAsync("""{"jsonrpc":"2.0","id":7,"method":"system.hello","params":{"client":"page","protocolVersion":1}}""");
        using var hello = JsonDocument.Parse(await _page.NextLineAsync());
        Assert.Equal(7, hello.RootElement.GetProperty("id").GetInt32());
        Assert.Equal("9.9.9-test", hello.RootElement.GetProperty("result").GetProperty("serverVersion").GetString());

        // Errors come back exactly as the daemon sent them (the shell does not interpret JSON-RPC).
        await _host.OnLineAsync("""{"jsonrpc":"2.0","id":8,"method":"element.properties","params":{"elementId":"e:999999"}}""");
        using var stale = JsonDocument.Parse(await _page.NextLineAsync());
        Assert.Equal(-32002, stale.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Reports_connectFailed_when_no_daemon_listens()
    {
        await using var host = new WebViewBridgeHost(_page, async (_, ct) =>
        {
            var connection = await Uix.Client.DaemonConnection.ConnectAsync(
                new Uix.Client.UixClientOptions { PipeName = $"uix.test.none.{Guid.NewGuid():N}", AutoStart = false }, ct);
            return new DaemonLink(connection.Stream, false);
        });
        await host.OnControlAsync("""{"type":"connect","session":3,"autoStart":false}""");
        var control = await _page.NextControlAsync();
        Assert.Equal("connectFailed", control.GetProperty("type").GetString());
        Assert.Equal(3, control.GetProperty("session").GetInt32());
        Assert.Contains("No Uix daemon", control.GetProperty("message").GetString());
        Assert.False(host.IsConnected);
    }

    [Fact]
    public async Task Daemon_shutdown_is_reported_as_disconnected()
    {
        await ConnectAsync(5);
        // The daemon must have registered the session; a client accepted during DisposeAsync is not swept (see handover).
        await Wait.UntilAsync(() => _daemon.Server.ConnectedClients == 1);
        await _daemon.Server.DisposeAsync();
        var control = await _page.NextControlAsync();
        Assert.Equal("disconnected", control.GetProperty("type").GetString());
        Assert.Equal(5, control.GetProperty("session").GetInt32());
        Assert.False(string.IsNullOrEmpty(control.GetProperty("reason").GetString()));
        Assert.False(_host.IsConnected);
    }

    [Fact]
    public async Task Page_disconnect_closes_the_pipe_and_ignores_other_sessions()
    {
        await ConnectAsync(2);
        await Wait.UntilAsync(() => _daemon.Server.ConnectedClients == 1);

        await _host.OnControlAsync("""{"type":"disconnect","session":1}"""); // stale session: ignored
        Assert.True(_host.IsConnected);

        await _host.OnControlAsync("""{"type":"disconnect","session":2}""");
        Assert.False(_host.IsConnected);
        await Wait.UntilAsync(() => _daemon.Server.ConnectedClients == 0, because: "the daemon must see the page's pipe close");
        Assert.True(_page.Controls.IsEmpty); // no "disconnected" echo for a page-initiated disconnect
    }

    /// <summary>Invariant 4a through the bridge: a reload/navigation drops the pipe, so the daemon ends the page's picker.</summary>
    [Fact]
    public async Task Navigation_reset_ends_a_picker_started_by_the_page()
    {
        await ConnectAsync();
        await _host.OnLineAsync("""{"jsonrpc":"2.0","id":1,"method":"picker.start","params":{}}""");
        Assert.Contains("\"result\":{}", await _page.NextLineAsync());
        _daemon.Platform.Input!.Move(5, 5);
        await Wait.UntilAsync(() => _daemon.Platform.OverlayVisible);

        await _host.ResetAsync("page navigation");

        await Wait.UntilAsync(() => _daemon.Platform.Input.Stopped, because: "hooks must go when the page's pipe closes");
        await Wait.UntilAsync(() => !_daemon.Platform.OverlayVisible);
        Assert.False(_daemon.Server.Picker.IsActive);
    }

    [Fact]
    public async Task Picker_notifications_reach_the_page_as_lines()
    {
        await ConnectAsync();
        await _host.OnLineAsync("""{"jsonrpc":"2.0","id":1,"method":"picker.start","params":{}}""");
        Assert.Contains("\"result\":{}", await _page.NextLineAsync());
        _daemon.Platform.Input!.Move(5, 150);
        using var hover = JsonDocument.Parse(await _page.NextLineAsync());
        Assert.Equal("picker.hover", hover.RootElement.GetProperty("method").GetString());
        Assert.Equal("el1", hover.RootElement.GetProperty("params").GetProperty("node").GetProperty("aid").GetString());
    }

    /// <summary>Regression: a line of the old session queued on a busy UI thread must not reach the page after a reload.</summary>
    [Fact]
    public async Task Queued_lines_of_an_old_session_are_dropped_at_posting_time()
    {
        await ConnectAsync(1);
        _page.Hold();
        await _host.OnLineAsync("""{"jsonrpc":"2.0","id":1,"method":"tree.roots","params":{}}""");
        await Wait.UntilAsync(() => _page.HeldCount == 1, because: "the response is queued for the UI thread");

        await _host.ResetAsync("page navigation");
        await _host.OnControlAsync("""{"type":"connect","session":77,"autoStart":false}""");
        await Wait.UntilAsync(() => _page.HeldCount == 2, because: "the new 'connected' is queued behind the old line");
        _page.Release();

        Assert.True(_page.Lines.IsEmpty, "the old session's response must be dropped");
        var control = await _page.NextControlAsync();
        Assert.Equal(77, control.GetProperty("session").GetInt32());
    }

    [Fact]
    public async Task Activate_brings_the_window_forward_only_for_the_connected_session()
    {
        await _host.OnControlAsync("""{"type":"activate","session":3}"""); // not connected
        Assert.Equal(0, _page.Activations);

        await ConnectAsync(3);
        await _host.OnControlAsync("""{"type":"activate","session":2}"""); // stale session
        Assert.Equal(0, _page.Activations);
        await _host.OnControlAsync("""{"type":"activate","session":3}""");
        Assert.Equal(1, _page.Activations);
    }

    [Fact]
    public async Task A_new_connect_replaces_the_old_session()
    {
        await ConnectAsync(1);
        await ConnectAsync(2);
        await Wait.UntilAsync(() => _daemon.Server.ConnectedClients == 1, because: "the first pipe must be closed");
        await _host.OnLineAsync("""{"jsonrpc":"2.0","id":1,"method":"tree.roots","params":{}}""");
        Assert.Contains("\"nodes\"", await _page.NextLineAsync());
    }

    [Fact]
    public async Task Messages_without_a_connection_and_invalid_messages_are_dropped()
    {
        await _host.OnLineAsync("""{"jsonrpc":"2.0","id":1,"method":"tree.roots","params":{}}""");
        await _host.OnControlAsync("""{"type":"bogus","session":1}""");
        await _host.OnControlAsync("""[1,2]""");
        await _host.OnControlAsync("""{"type":"connect"}""");
        Assert.True(_page.Lines.IsEmpty);
        Assert.True(_page.Controls.IsEmpty);

        await ConnectAsync();
        await _host.OnLineAsync("{\"jsonrpc\":\"2.0\",\n\"id\":1}"); // would split into two NDJSON messages
        await _host.OnLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tree.roots","params":{}}""");
        using var answer = JsonDocument.Parse(await _page.NextLineAsync());
        Assert.Equal(2, answer.RootElement.GetProperty("id").GetInt32());
    }

    [Fact]
    public void Control_messages_have_the_documented_shape()
    {
        Assert.Equal("""{"type":"connected","session":4,"daemonStarted":true,"hostProcessIds":[10,20]}""", BridgeControl.Connected(4, true, [10, 20]));
        Assert.Equal(new PageControl("activate", 9, false), BridgeControl.Parse("""{"type":"activate","session":9}"""));
        Assert.Equal("""{"type":"connectFailed","session":4,"message":"x"}""", BridgeControl.ConnectFailed(4, "x"));
        Assert.Equal("""{"type":"disconnected","session":4,"reason":"y"}""", BridgeControl.Disconnected(4, "y"));
        Assert.Equal(new PageControl("connect", 9, true), BridgeControl.Parse("""{"type":"connect","session":9,"autoStart":true}"""));
        Assert.Equal(new PageControl("disconnect", 9, false), BridgeControl.Parse("""{"type":"disconnect","session":9}"""));
        Assert.Null(BridgeControl.Parse("\"connect\""));
        Assert.Null(BridgeControl.Parse("{"));
    }
}

internal sealed class FakeWebChannel : IWebChannel
{
    public ConcurrentQueue<string> Lines { get; } = new();

    public ConcurrentQueue<string> Controls { get; } = new();

    private readonly object _gate = new();
    private List<Action>? _held;

    /// <summary>Like a busy UI thread: posts queue up (in order) until <see cref="Release"/>; guards are checked then.</summary>
    public void Hold()
    {
        lock (_gate)
        {
            _held ??= [];
        }
    }

    public void Release()
    {
        List<Action> held;
        lock (_gate)
        {
            held = _held ?? [];
            _held = null;
        }

        held.ForEach(post => post());
    }

    public int HeldCount
    {
        get
        {
            lock (_gate)
            {
                return _held?.Count ?? 0;
            }
        }
    }

    public Task PostLineAsync(string line, Func<bool> stillCurrent) => Post(() => Lines.Enqueue(line), stillCurrent);

    public Task PostControlAsync(string json, Func<bool>? stillCurrent = null) => Post(() => Controls.Enqueue(json), stillCurrent);

    public IReadOnlyList<int> HostProcessIds { get; } = [4711, 4712];

    public int Activations => Volatile.Read(ref _activations);

    private int _activations;

    public Task ActivateAsync()
    {
        Interlocked.Increment(ref _activations);
        return Task.CompletedTask;
    }

    private Task Post(Action post, Func<bool>? stillCurrent)
    {
        void Run()
        {
            if (stillCurrent is null || stillCurrent())
            {
                post();
            }
        }

        lock (_gate)
        {
            if (_held is not null)
            {
                _held.Add(Run);
                return Task.CompletedTask;
            }
        }

        Run();
        return Task.CompletedTask;
    }

    public async Task<string> NextLineAsync()
    {
        string? line = null;
        await Wait.UntilAsync(() => Lines.TryDequeue(out line), because: "expected a line from the daemon");
        return line!;
    }

    public async Task<JsonElement> NextControlAsync()
    {
        string? json = null;
        await Wait.UntilAsync(() => Controls.TryDequeue(out json), because: "expected a control message");
        return JsonDocument.Parse(json!).RootElement.Clone();
    }
}
