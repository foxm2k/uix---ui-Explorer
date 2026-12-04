using System.Diagnostics;
using System.Text.Json.Nodes;
using Uix.Driver.Cdp.Tests.Fakes;

namespace Uix.Driver.Cdp.Tests;

/// <summary>The DevTools connection: correlation, events, errors, per-command timeout, hung sessions and closing (ARCHITECTURE §6.4).</summary>
public sealed class CdpConnectionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Answers_are_matched_by_id_and_events_carry_their_session()
    {
        var transport = new ScriptedTransport();
        await using var connection = new CdpConnection(transport);
        var events = new List<CdpEvent>();
        connection.EventReceived += events.Add;
        transport.OnSend = request =>
        {
            var id = request["id"]!.GetValue<long>();
            transport.Event("Target.attachedToTarget", new JsonObject { ["sessionId"] = "child" }, "S1");
            transport.Answer(id, new JsonObject { ["echo"] = request["method"]!.GetValue<string>() }, request["sessionId"]?.GetValue<string>());
        };

        var first = connection.SendAsync(CdpMethods.DomGetDocument, null, "S1", Ct);
        var second = connection.SendAsync(CdpMethods.TargetGetTargets, cancellationToken: Ct);
        Assert.Equal(CdpMethods.DomGetDocument, (await first).GetProperty("echo").GetString());
        Assert.Equal(CdpMethods.TargetGetTargets, (await second).GetProperty("echo").GetString());
        Assert.Equal("S1", Assert.IsType<CdpEvent>(events[0]).SessionId);
        Assert.Equal("S1", transport.Sent.First()["sessionId"]!.GetValue<string>());
        Assert.Null(transport.Sent.Last()["sessionId"]);
    }

    [Fact]
    public async Task Error_answers_become_cdp_errors()
    {
        var transport = new ScriptedTransport { OnSend = null };
        await using var connection = new CdpConnection(transport);
        transport.OnSend = r => transport.Fail(r["id"]!.GetValue<long>(), "No node with given id found");
        var error = await Assert.ThrowsAsync<CdpErrorException>(() => connection.SendAsync(CdpMethods.DomDescribeNode, cancellationToken: Ct));
        Assert.Equal(("No node with given id found", -32000), (error.Message, error.Code));
    }

    [Fact]
    public async Task A_hung_session_times_out_once_and_then_fails_fast_while_others_keep_working()
    {
        var transport = new ScriptedTransport();
        await using var connection = new CdpConnection(transport, TimeSpan.FromMilliseconds(200));
        transport.OnSend = request =>
        {
            if (request["sessionId"]?.GetValue<string>() != "HUNG")
            {
                transport.Answer(request["id"]!.GetValue<long>(), [], request["sessionId"]?.GetValue<string>());
            }
        };

        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => connection.SendAsync(CdpMethods.DomGetDocument, null, "HUNG", Ct));
        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(150));

        sw.Restart();
        await Assert.ThrowsAsync<CdpSessionHungException>(() => connection.SendAsync(CdpMethods.DomGetDocument, null, "HUNG", Ct)); // "not sent"
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(100), $"waited {sw.Elapsed}");
        Assert.Single(transport.Sent, r => r["sessionId"]?.GetValue<string>() == "HUNG"); // the second one was never sent

        await connection.SendAsync(CdpMethods.DomGetDocument, null, "OTHER", Ct); // other pages are not affected
        await connection.SendAsync(CdpMethods.TargetGetTargets, cancellationToken: Ct);

        // The late answer clears the hung state.
        transport.Answer(transport.Sent.First(r => r["sessionId"]?.GetValue<string>() == "HUNG")["id"]!.GetValue<long>(), [], "HUNG");
        await Task.Delay(50, Ct);
        transport.OnSend = request => transport.Answer(request["id"]!.GetValue<long>(), [], request["sessionId"]?.GetValue<string>());
        await connection.SendAsync(CdpMethods.DomGetDocument, null, "HUNG", Ct);
    }

    [Fact]
    public async Task Closing_fails_pending_and_later_commands()
    {
        var transport = new ScriptedTransport();
        await using var connection = new CdpConnection(transport, TimeSpan.FromSeconds(5));
        var closed = new TaskCompletionSource();
        connection.Closed += () => closed.TrySetResult();
        var pending = connection.SendAsync(CdpMethods.TargetGetTargets, cancellationToken: Ct);
        transport.Close();
        await Assert.ThrowsAsync<CdpConnectionClosedException>(() => pending);
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(2), Ct);
        Assert.True(connection.IsClosed);
        await Assert.ThrowsAsync<CdpConnectionClosedException>(() => connection.SendAsync(CdpMethods.TargetGetTargets, cancellationToken: Ct));
    }

    [Fact]
    public async Task Cancellation_of_the_caller_is_not_a_timeout()
    {
        var transport = new ScriptedTransport();
        await using var connection = new CdpConnection(transport, TimeSpan.FromSeconds(5));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connection.SendAsync(CdpMethods.TargetGetTargets, cancellationToken: cts.Token));
        transport.OnSend = request => transport.Answer(request["id"]!.GetValue<long>(), []);
        await connection.SendAsync(CdpMethods.TargetGetTargets, cancellationToken: Ct); // the browser session is not marked hung
    }

    [Fact]
    public async Task Deep_answers_are_parsed_and_unreadable_ones_fail_their_command_at_once()
    {
        var transport = new ScriptedTransport();
        await using var connection = new CdpConnection(transport, TimeSpan.FromSeconds(5));
        transport.OnSend = request =>
        {
            var id = request["id"]!.GetValue<long>();
            if (request["method"]!.GetValue<string>() == CdpMethods.DomGetDocument)
            {
                var deep = string.Concat(Enumerable.Repeat("{\"c\":[", 400)) + "1" + string.Concat(Enumerable.Repeat("]}", 400));
                transport.Raw($"{{\"id\":{id},\"result\":{{\"root\":{deep}}}}}");
            }
            else
            {
                transport.Raw($"{{\"id\":{id},\"result\":{{\"broken\": [}}");
            }
        };

        Assert.True((await connection.SendAsync(CdpMethods.DomGetDocument, cancellationToken: Ct)).TryGetProperty("root", out _));
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAsync<CdpErrorException>(() => connection.SendAsync(CdpMethods.TargetGetTargets, cancellationToken: Ct));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"waited {sw.Elapsed}"); // not the 5 s timeout
    }

    [Fact]
    public async Task Answers_without_result_object_are_empty_objects()
    {
        var transport = new ScriptedTransport();
        await using var connection = new CdpConnection(transport);
        transport.OnSend = request => transport.Raw($"{{\"id\":{request["id"]!.GetValue<long>()}}}");
        var result = await connection.SendAsync(CdpMethods.TargetGetTargets, cancellationToken: Ct);
        Assert.Equal(System.Text.Json.JsonValueKind.Object, result.ValueKind);
        Assert.False(result.TryGetProperty("targetInfos", out _));
    }

    [Fact]
    public async Task Dispose_is_idempotent()
    {
        var connection = new CdpConnection(new ScriptedTransport());
        await connection.DisposeAsync();
        await connection.DisposeAsync();
    }

    [Fact]
    public async Task Web_socket_transport_refuses_non_loopback_urls()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => WebSocketCdpTransport.ConnectAsync(new Uri("ws://192.168.1.10:9222/devtools/browser/x"), TimeSpan.FromSeconds(1), Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => WebSocketCdpTransport.ConnectAsync(new Uri("wss://127.0.0.1:9222/devtools/browser/x"), TimeSpan.FromSeconds(1), Ct));
    }
}
