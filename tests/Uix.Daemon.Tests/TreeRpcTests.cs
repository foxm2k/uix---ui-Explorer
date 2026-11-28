using System.IO.Pipes;
using System.Text.Json;
using StreamJsonRpc;
using Uix.Client;
using Uix.Daemon.Tests.Fakes;
using Uix.Driver.Uia;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Tests;

/// <summary><c>tree.*</c> and <c>element.*</c> over a real pipe against the fake element tree: shapes, paging, validation, error codes.</summary>
public sealed class TreeRpcTests : IAsyncDisposable
{
    private readonly string _pipe = $"uix.test.{Guid.NewGuid():N}";
    private readonly FakeElementService _elements = new();
    private readonly DaemonServer _server;
    private readonly Task _run;

    public TreeRpcTests()
    {
        _server = new DaemonServer(new DaemonServerOptions(_pipe, "9.9.9-test", ["uia"], ["picker", "tree"]), new FakePickerPlatform(), _elements);
        _run = _server.RunAsync(CancellationToken.None);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Roots_return_the_desktop_and_default_to_the_control_view()
    {
        await using var client = await ConnectAsync();
        var roots = await client.TreeRootsAsync(cancellationToken: Ct);
        Assert.Equal(FakeElementService.DesktopId, Assert.Single(roots.Nodes).ElementId);
        Assert.Contains(_elements.Calls, c => c is { Method: "roots", View: TreeView.Control });
    }

    [Fact]
    public async Task Children_are_paged_and_report_the_total()
    {
        _elements.ChildCount = 7;
        await using var client = await ConnectAsync();

        var all = await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = FakeElementService.WindowId }, Ct);
        Assert.Equal(7, all.Total);
        Assert.Equal(7, all.Nodes.Count);

        var page = await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = FakeElementService.WindowId, Offset = 5, Limit = 10 }, Ct);
        Assert.Equal(7, page.Total);
        Assert.Equal(["el5", "el6"], page.Nodes.Select(n => n.AutomationId));
    }

    [Fact]
    public async Task View_is_passed_through_as_string_enum()
    {
        await using var raw = await RawAsync();
        await DaemonRpcTests.SendLineAsync(raw, """{"jsonrpc":"2.0","id":1,"method":"tree.children","params":{"elementId":"e:2","view":"raw"}}""");
        using var response = JsonDocument.Parse(await DaemonRpcTests.ReadLineAsync(raw));
        Assert.Equal(5, response.RootElement.GetProperty("result").GetProperty("total").GetInt32());
        Assert.Contains(_elements.Calls, c => c is { Method: "children", ElementId: "e:2", View: TreeView.Raw });
    }

    [Fact]
    public async Task Ancestors_run_from_the_desktop_to_the_element_itself()
    {
        await using var client = await ConnectAsync();
        var path = await client.TreeAncestorsAsync("e:103", cancellationToken: Ct);
        Assert.Equal([FakeElementService.DesktopId, FakeElementService.WindowId, "e:103"], path.Nodes.Select(n => n.ElementId));
    }

    [Fact]
    public async Task Properties_and_patterns_are_returned()
    {
        await using var client = await ConnectAsync();
        var result = await client.ElementPropertiesAsync("e:100", Ct);
        Assert.Contains(result.Properties, p => p is { Name: "IsEnabled", Value: "true", ValueType: PropertyValueType.Bool });
        Assert.Equal(["Invoke"], result.Patterns);
    }

    [Fact]
    public async Task FromPoint_returns_the_node_or_NotFound()
    {
        await using var client = await ConnectAsync();
        Assert.Equal("el2", (await client.ElementFromPointAsync(10, 250, Ct)).Node.AutomationId);

        var ex = await Assert.ThrowsAsync<UixRpcException>(() => client.ElementFromPointAsync(10, -5, Ct));
        Assert.Equal(UixErrorCodes.NotFound, ex.Code);
    }

    [Theory]
    [InlineData("""{"elementId":"42"}""")]
    [InlineData("""{"elementId":"e:"}""")]
    [InlineData("""{"elementId":"e:-1"}""")]
    [InlineData("""{"elementId":"e:2","offset":-1}""")]
    [InlineData("""{"elementId":"e:2","limit":0}""")]
    [InlineData("""{"elementId":"e:2","limit":5001}""")]
    [InlineData("""{}""")]
    [InlineData("""{"elementId":null}""")]
    [InlineData("""{"elementId":"e:2","view":"weird"}""")]
    public async Task Invalid_children_params_are_rejected_with_InvalidParams(string parameters)
    {
        await using var raw = await RawAsync();
        await DaemonRpcTests.SendLineAsync(raw, $$"""{"jsonrpc":"2.0","id":7,"method":"tree.children","params":{{parameters}}}""");
        using var response = JsonDocument.Parse(await DaemonRpcTests.ReadLineAsync(raw));
        Assert.Equal(UixErrorCodes.InvalidParams, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    /// <summary>Regression: StreamJsonRpc maps -32602/-32003 to special exception types; the client normalises them.</summary>
    [Fact]
    public async Task Client_reports_InvalidParams_and_Timeout_as_UixRpcException()
    {
        await using var client = await ConnectAsync();
        var invalid = await Assert.ThrowsAsync<UixRpcException>(() => client.TreeChildrenAsync(new TreeChildrenParams { ElementId = "nope" }, Ct));
        Assert.Equal(UixErrorCodes.InvalidParams, invalid.Code);

        _elements.Failures["e:100"] = new TimeoutException("hung");
        var timeout = await Assert.ThrowsAsync<UixRpcException>(() => client.ElementPropertiesAsync("e:100", Ct));
        Assert.Equal(UixErrorCodes.Timeout, timeout.Code);
    }

    [Fact]
    public async Task Unknown_element_id_is_ElementStale()
    {
        await using var client = await ConnectAsync();
        var ex = await Assert.ThrowsAsync<UixRpcException>(() => client.ElementPropertiesAsync("e:999999", Ct));
        Assert.Equal(UixErrorCodes.ElementStale, ex.Code);
    }

    public static TheoryData<string, int> FailureCases => new()
    {
        { "stale", UixErrorCodes.ElementStale },
        { "denied", UixErrorCodes.AccessDenied },
        { "timeout", UixErrorCodes.Timeout },
    };

    [Theory]
    [MemberData(nameof(FailureCases))]
    public async Task Driver_failures_map_to_protocol_error_codes(string failure, int expectedCode)
    {
        _elements.Failures[FakeElementService.WindowId] = failure switch
        {
            "stale" => new ElementStaleException("gone"),
            "denied" => new ElementAccessDeniedException(UiaErrorsHint),
            _ => new TimeoutException("UI Automation call timed out."),
        };
        await using var client = await ConnectAsync();

        foreach (var call in new Func<Task>[]
                 {
                     () => client.TreeChildrenAsync(new TreeChildrenParams { ElementId = FakeElementService.WindowId }, Ct),
                     () => client.TreeAncestorsAsync(FakeElementService.WindowId, cancellationToken: Ct),
                     () => client.ElementPropertiesAsync(FakeElementService.WindowId, Ct),
                 })
        {
            var ex = await Assert.ThrowsAsync<UixRpcException>(call);
            Assert.Equal(expectedCode, ex.Code);
        }

        // The daemon stays usable for everything else (AK5).
        Assert.Single((await client.TreeRootsAsync(cancellationToken: Ct)).Nodes);
    }

    [Fact]
    public async Task Unexpected_driver_failure_does_not_kill_the_connection()
    {
        _elements.Failures[FakeElementService.WindowId] = new InvalidOperationException("boom");
        await using var client = await ConnectAsync();
        await Assert.ThrowsAsync<UixRpcException>(() => client.ElementPropertiesAsync(FakeElementService.WindowId, Ct));
        Assert.Single((await client.TreeRootsAsync(cancellationToken: Ct)).Nodes);
    }

    public async ValueTask DisposeAsync()
    {
        _server.RequestShutdown();
        await _run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private const string UiaErrorsHint = "The target process runs with higher privileges.";

    private async Task<NamedPipeClientStream> RawAsync()
    {
        var raw = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await raw.ConnectAsync(Ct);
        return raw;
    }

    private Task<UixClient> ConnectAsync() =>
        UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "tree-test", PipeName = _pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) },
            Ct);
}
