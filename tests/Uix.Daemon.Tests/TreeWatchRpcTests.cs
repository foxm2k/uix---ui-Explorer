using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json;
using Uix.Client;
using Uix.Daemon.Tests.Fakes;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary><c>tree.watch</c>/<c>tree.unwatch</c>/<c>tree.changed</c> over a real pipe against the fake watch tree (S24, SPEC-PHASE5 §3.5).</summary>
public sealed class TreeWatchRpcTests : IAsyncDisposable
{
    private readonly string _pipe = $"uix.test.{Guid.NewGuid():N}";
    private readonly FakeWatchElements _elements = new();
    private readonly DaemonServer _server;
    private readonly Task _run;

    public TreeWatchRpcTests()
    {
        _server = new DaemonServer(new DaemonServerOptions(_pipe, "9.9.9-test", ["tree", "treeWatch"]), new FakePickerPlatform(), _elements);
        _run = _server.RunAsync(CancellationToken.None);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        _server.RequestShutdown();
        await _run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_change_reaches_the_watching_connection_only()
    {
        await using var watcher = await ConnectAsync();
        await using var other = await ConnectAsync();
        var received = new ConcurrentQueue<TreeChangedNotification>();
        var unrelated = new ConcurrentQueue<TreeChangedNotification>();
        watcher.TreeChanged += received.Enqueue;
        other.TreeChanged += unrelated.Enqueue;

        var result = await watcher.TreeWatchAsync(new TreeWatchParams { Add = ["e:2"] }, Ct);
        Assert.Equal(1, result.Watched);

        _elements.AddChild("e:2", "e:13", "Eintrag 4");
        _elements.Fire("e:2");
        await Wait.UntilAsync(() => !received.IsEmpty, TimeSpan.FromSeconds(3), "tree.changed");

        var change = Assert.Single(Assert.Single(received).Changes);
        Assert.Equal(("e:2", TreeChangeKind.Children), (change.ElementId, change.Kind));
        Assert.Empty(unrelated);
    }

    [Fact]
    public async Task The_notification_is_ndjson_with_string_enums()
    {
        await using var raw = await RawAsync();
        await DaemonRpcTests.SendLineAsync(raw, """{"jsonrpc":"2.0","id":1,"method":"tree.watch","params":{"add":["e:2","e:404"],"view":"control"}}""");
        using (var response = JsonDocument.Parse(await DaemonRpcTests.ReadLineAsync(raw)))
        {
            var result = response.RootElement.GetProperty("result");
            Assert.Equal(1, result.GetProperty("watched").GetInt32());
            var rejected = Assert.Single(result.GetProperty("rejected").EnumerateArray());
            Assert.Equal("e:404", rejected.GetProperty("elementId").GetString());
            Assert.Equal("stale", rejected.GetProperty("reason").GetString());
        }

        _elements.Rename("e:2", "Umbenannt");
        _elements.Fire("e:2");
        using var notification = JsonDocument.Parse(await DaemonRpcTests.ReadLineAsync(raw));
        Assert.Equal("tree.changed", notification.RootElement.GetProperty("method").GetString());
        var item = Assert.Single(notification.RootElement.GetProperty("params").GetProperty("changes").EnumerateArray());
        Assert.Equal("updated", item.GetProperty("kind").GetString());
        Assert.Equal("Umbenannt", item.GetProperty("node").GetProperty("name").GetString());
    }

    [Theory]
    [InlineData("""{"add":["nope"]}""")]
    [InlineData("""{"remove":["e:0"]}""")]
    [InlineData("""{"view":"sideways"}""")]
    public async Task Malformed_params_are_InvalidParams(string parameters)
    {
        await using var raw = await RawAsync();
        await DaemonRpcTests.SendLineAsync(raw, $$"""{"jsonrpc":"2.0","id":1,"method":"tree.watch","params":{{parameters}}}""");
        using var response = JsonDocument.Parse(await DaemonRpcTests.ReadLineAsync(raw));
        Assert.Equal(UixErrorCodes.InvalidParams, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task More_than_200_entries_per_call_are_InvalidParams()
    {
        await using var client = await ConnectAsync();
        var ids = Enumerable.Range(1, ProtocolLimits.MaxWatchPerConnection + 1).Select(i => $"e:{i}").ToArray();
        var ex = await Assert.ThrowsAsync<UixRpcException>(() => client.TreeWatchAsync(new TreeWatchParams { Add = ids }, Ct));
        Assert.Equal(UixErrorCodes.InvalidParams, ex.Code);
    }

    [Fact]
    public async Task Unwatch_and_disconnect_release_pins_and_handlers()
    {
        await using (var client = await ConnectAsync())
        {
            await client.TreeWatchAsync(new TreeWatchParams { Add = ["e:2", "e:10"] }, Ct);
            Assert.Equal(2, _elements.LiveSubscriptions);
            await client.TreeUnwatchAsync(Ct);
            Assert.Equal(0, _elements.LiveSubscriptions);
            Assert.Equal(0, _elements.PinCount);

            await client.TreeWatchAsync(new TreeWatchParams { Add = ["e:2", "e:10", "e:11"] }, Ct);
            Assert.Equal(3, _server.Watches.WatchedCount);
        }

        // Connection end (CLAUDE.md invariant 4a): the set is emptied right away.
        await Wait.UntilAsync(() => _server.Watches.WatchedCount == 0 && _elements.LiveSubscriptions == 0 && _elements.PinCount == 0,
            TimeSpan.FromSeconds(3), "cleanup after disconnect");
    }

    private async Task<NamedPipeClientStream> RawAsync()
    {
        var raw = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await raw.ConnectAsync(Ct);
        return raw;
    }

    private Task<UixClient> ConnectAsync() =>
        UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "watch-test", PipeName = _pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) },
            Ct);
}
