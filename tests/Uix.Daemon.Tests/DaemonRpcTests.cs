using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using StreamJsonRpc;
using Uix.Client;
using Uix.Daemon.Tests.Fakes;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary>End-to-end over a real named pipe: daemon server (with fake platform) and the real client.</summary>
public sealed class DaemonRpcTests : IAsyncDisposable
{
    private readonly string _pipe = $"uix.test.{Guid.NewGuid():N}";
    private readonly FakePickerPlatform _platform = new();
    private readonly FakeElementService _elements = new();
    private readonly DaemonServer _server;
    private readonly Task _run;
    private readonly StringWriter _logText = new();

    public DaemonRpcTests()
    {
        _server = new DaemonServer(new DaemonServerOptions(_pipe, "9.9.9-test", ["uia"], ["picker"]), _platform, _elements,
            new TextWriterLog(TextWriter.Synchronized(_logText)));
        _run = _server.RunAsync(CancellationToken.None);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Hello_reports_server_version_drivers_and_capabilities()
    {
        await using var client = await ConnectAsync();
        Assert.Equal("9.9.9-test", client.Server.ServerVersion);
        Assert.Equal(ProtocolInfo.Version, client.Server.ProtocolVersion);
        Assert.Equal(["uia"], client.Server.Drivers);
        Assert.Equal(["picker"], client.Server.Capabilities);
        Assert.False(client.DaemonWasStarted);
    }

    [Fact]
    public async Task Picker_notifications_reach_the_client()
    {
        await using var client = await ConnectAsync();
        var hover = new TaskCompletionSource<PickerHoverNotification>(TaskCreationOptions.RunContinuationsAsynchronously);
        var picked = new TaskCompletionSource<PickerPickedNotification>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.PickerHover += n => hover.TrySetResult(n);
        client.PickerPicked += n => picked.TrySetResult(n);

        await client.PickerStartAsync(Ct);
        _platform.Input!.Move(5, 150);
        Assert.Equal("el1", (await hover.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct)).Node.AutomationId);

        _platform.Input.Click(5, 150);
        var result = await picked.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal("Element 1", result.Node.Name);
        Assert.Equal(new Rect(0, 100, 80, 100), result.Node.Rect);
        Assert.Equal(["desktop:pane", "FakeWindow:window", "el1:button"], result.Ancestors.Select(n => $"{n.AutomationId ?? "desktop"}:{n.Role}"));

        // S4: the generated selector and its model come with the pick.
        Assert.Equal("window[aid=\"FakeWindow\", process=\"fake.exe\"] > button[aid=\"el1\"]", result.Selector);
        Assert.True(result.Unique);
        Assert.Equal(["e:2", "e:101"], result.Model!.Segments.Select(s => s.ElementId));
        Assert.All(result.Model.Segments, s => Assert.True(s.Included));
    }

    /// <summary>Safety rule (S1): a vanished owner must not leave hooks or the overlay behind.</summary>
    [Fact]
    public async Task Owner_disconnect_removes_hooks_and_overlay()
    {
        var client = await ConnectAsync("owner");
        await client.PickerStartAsync(Ct);
        _platform.Input!.Move(5, 5);
        await Wait.UntilAsync(() => _platform.OverlayVisible, because: "overlay should be shown while hovering");

        await client.DisposeAsync(); // same as Ctrl+C / crash: the pipe goes away

        await Wait.UntilAsync(() => _platform.Input.Stopped, because: "hooks must be removed after the owner disconnects");
        await Wait.UntilAsync(() => !_platform.OverlayVisible, because: "overlay must be hidden after the owner disconnects");
        Assert.False(_server.Picker.IsActive);

        // The daemon stays usable: another client can pick right away.
        await using var next = await ConnectAsync("next");
        await next.PickerStartAsync(Ct);
        Assert.Equal(2, _platform.StartCount);
    }

    [Fact]
    public async Task Abruptly_closed_pipe_also_cancels_the_picker()
    {
        // Raw client without any JSON-RPC teardown – only the OS handle is closed, like a killed process.
        var raw = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await raw.ConnectAsync(Ct);
        await SendLineAsync(raw, """{"jsonrpc":"2.0","id":1,"method":"picker.start","params":{}}""");
        Assert.Contains("\"result\":{}", await ReadLineAsync(raw));
        Assert.True(_server.Picker.IsActive);

        await raw.DisposeAsync();

        await Wait.UntilAsync(() => _platform.Input!.Stopped && !_server.Picker.IsActive);
    }

    [Fact]
    public async Task Second_client_gets_PickerBusy()
    {
        await using var first = await ConnectAsync("first");
        await using var second = await ConnectAsync("second");
        await first.PickerStartAsync(Ct);

        var ex = await Assert.ThrowsAsync<UixRpcException>(() => second.PickerStartAsync(Ct));
        Assert.Equal(UixErrorCodes.PickerBusy, ex.Code);
    }

    [Fact]
    public async Task Picker_cancel_from_any_client_notifies_the_owner()
    {
        await using var owner = await ConnectAsync("owner");
        await using var other = await ConnectAsync("other");
        var cancelled = new TaskCompletionSource<PickerCancelledNotification>(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.PickerCancelled += n => cancelled.TrySetResult(n);

        await owner.PickerStartAsync(Ct);
        await other.PickerCancelAsync(Ct);

        Assert.Equal(PickerCancelReason.Request, (await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct)).Reason);
    }

    [Fact]
    public async Task Raw_ndjson_client_like_python_can_talk_to_the_daemon()
    {
        await using var raw = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await raw.ConnectAsync(Ct);

        await SendLineAsync(raw, """{"jsonrpc":"2.0","id":1,"method":"system.hello","params":{"client":"raw","protocolVersion":1}}""");
        using (var hello = JsonDocument.Parse(await ReadLineAsync(raw)))
        {
            Assert.Equal("9.9.9-test", hello.RootElement.GetProperty("result").GetProperty("serverVersion").GetString());
        }

        // Params may be omitted entirely for parameterless methods.
        await SendLineAsync(raw, """{"jsonrpc":"2.0","id":2,"method":"picker.cancel"}""");
        using (var cancel = JsonDocument.Parse(await ReadLineAsync(raw)))
        {
            Assert.Equal(2, cancel.RootElement.GetProperty("id").GetInt32());
            Assert.Equal(JsonValueKind.Object, cancel.RootElement.GetProperty("result").ValueKind);
        }
    }

    [Fact]
    public async Task Hello_with_unsupported_protocol_version_is_rejected()
    {
        await using var raw = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await raw.ConnectAsync(Ct);
        await SendLineAsync(raw, """{"jsonrpc":"2.0","id":1,"method":"system.hello","params":{"client":"raw","protocolVersion":99}}""");
        using var response = JsonDocument.Parse(await ReadLineAsync(raw));
        Assert.Equal(UixErrorCodes.InvalidParams, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    /// <summary>Regression: the final <c>picker.cancelled</c> was occasionally lost because the pipe was closed before the client read it.</summary>
    [Fact]
    public async Task Shutdown_stops_the_server_and_notifies_an_active_picker_owner()
    {
        await using var owner = await ConnectAsync("owner");
        var cancelled = new TaskCompletionSource<PickerCancelledNotification>(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.PickerCancelled += n => cancelled.TrySetResult(n);
        await owner.PickerStartAsync(Ct);

        await owner.ShutdownAsync(Ct);

        try
        {
            Assert.Equal(PickerCancelReason.Shutdown, (await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct)).Reason);
        }
        catch (TimeoutException)
        {
            Assert.Fail("no cancelled notification. Log: " + Environment.NewLine + _logText);
        }

        try
        {
            await _run.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        }
        catch (TimeoutException)
        {
            Assert.Fail("server did not stop. Log: " + Environment.NewLine + _logText);
        }

        Assert.True(_platform.Input!.Stopped);
    }

    /// <summary>
    /// S8 regression (shutdown race): a client whose pipe connects just as the shutdown begins must be closed with all
    /// others instead of escaping the sweep and only seeing EOF when the process ends.
    /// </summary>
    [Fact]
    public async Task Client_that_connects_during_shutdown_is_closed()
    {
        var pipe = $"uix.test.{Guid.NewGuid():N}";
        var server = new DaemonServer(new DaemonServerOptions(pipe, "9.9.9-test", ["uia"], ["picker"]), new FakePickerPlatform(), new FakeElementService());
        Task? disposal = null;
        server.OnConnectionAccepted = async () =>
        {
            // The shutdown starts between "connection accepted" and "session registered".
            disposal = server.DisposeAsync().AsTask();
            await Task.Delay(200, Ct);
        };
        var run = server.RunAsync(Ct);
        await server.Listening.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        await using var raw = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await raw.ConnectAsync(Ct);

        var buffer = new byte[1];
        var read = await raw.ReadAsync(buffer, Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(0, read); // EOF: the daemon closed the connection
        await run.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await disposal!.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await Wait.UntilAsync(() => server.ConnectedClients == 0, because: "the late session must be gone");
    }

    /// <summary>S9 regression: a client that goes away (uix mcp at stdin EOF) must not leave its requests running.</summary>
    [Fact]
    public async Task Requests_of_a_client_that_disconnects_are_cancelled()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _elements.BeforeFind = async (_, ct) =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                cancelled.TrySetResult();
                throw;
            }
        };
        var client = await ConnectAsync();
        var call = client.SelectorValidateAsync(new SelectorValidateParams { Text = ">> button", TimeoutMs = 60000 }, CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        await client.DisposeAsync();
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3), Ct); // not only after the 60 s selector timeout
        await Assert.ThrowsAnyAsync<Exception>(() => call);
        await Wait.UntilAsync(() => _server.ConnectedClients == 0);
    }

    [Fact]
    public async Task Concurrent_dispose_calls_share_one_shutdown()
    {
        var first = _server.DisposeAsync().AsTask();
        var second = _server.DisposeAsync().AsTask();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await _run.WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    public async ValueTask DisposeAsync()
    {
        _server.RequestShutdown();
        await _run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    internal static async Task SendLineAsync(Stream stream, string json)
    {
        await stream.WriteAsync(Encoding.UTF8.GetBytes(json + "\n"));
        await stream.FlushAsync();
    }

    internal static async Task<string> ReadLineAsync(Stream stream)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var bytes = new List<byte>();
        var buffer = new byte[1];
        while (await stream.ReadAsync(buffer, cts.Token) == 1)
        {
            if (buffer[0] == (byte)'\n')
            {
                return Encoding.UTF8.GetString([.. bytes]);
            }

            bytes.Add(buffer[0]);
        }

        throw new EndOfStreamException();
    }

    private Task<UixClient> ConnectAsync(string name = "test") =>
        UixClient.ConnectAsync(
            new UixClientOptions { ClientName = name, PipeName = _pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) },
            Ct);
}
