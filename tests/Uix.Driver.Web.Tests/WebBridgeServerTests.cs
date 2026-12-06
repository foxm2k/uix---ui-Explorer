using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Uix.Driver.Web.Tests.Fakes;
using Uix.Protocol.Bridge;

namespace Uix.Driver.Web.Tests;

/// <summary>
/// The bridge pipe with a real named pipe and raw NDJSON lines (no extension, no browser): hellos, the order of messages, client
/// checks, error answers and disconnects. The test process stands in for the native host (<see cref="WebOptions.HostImages"/>).
/// </summary>
public sealed class WebBridgeServerTests : IAsyncDisposable
{
    private readonly string _pipe = $"uix.test.{Guid.NewGuid():N}.web";
    private readonly FakeWebHost _host = new();
    private WebDriver? _driver;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string OwnImage => Path.GetFileName(Environment.ProcessPath!);

    public async ValueTask DisposeAsync()
    {
        if (_driver is not null)
        {
            await _driver.DisposeAsync();
        }
    }

    private WebDriver Start(bool requireAncestor = false, bool trustSelf = true, IReadOnlySet<string>? browserImages = null)
    {
        var images = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Uix.NativeHost.exe", "uix.exe" };
        if (trustSelf)
        {
            images.Add(OwnImage);
        }

        _driver = new WebDriver(new WebOptions
        {
            RequireBrowserAncestor = requireAncestor,
            HostImages = images,
            BrowserImages = browserImages ?? BridgeInfo.BrowserImages,
            CommandTimeout = TimeSpan.FromSeconds(2),
        }, _host);
        _driver.StartBridge(_pipe);
        return _driver;
    }

    private async Task<Line> ConnectAsync()
    {
        var pipe = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(5000, Ct);
        return new Line(pipe);
    }

    private static string Hello(string method, object payload) =>
        JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = payload }, Uix.Protocol.UixJson.Options);

    private static string HostHello(string origin = "chrome-extension://oghhnhgoaaclmmgmafifmfmkagplabhl/", int browserPid = 4242) =>
        Hello(BridgeMethods.HostHello, new HostHello { HostVersion = "0.1.0", Origin = origin, BrowserPid = browserPid });

    private static string ExtHello => Hello(BridgeMethods.ExtHello, FakeBrowser.ExtHello);

    private async Task WaitForSessionsAsync(int count)
    {
        var watch = Stopwatch.StartNew();
        while (_driver!.Sessions.Count != count)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"expected {count} sessions, have {_driver.Sessions.Count}");
            await Task.Delay(20, Ct);
        }
    }

    [Fact]
    public async Task A_host_with_both_hellos_becomes_a_session_and_gets_daemon_hello()
    {
        var driver = Start();
        await using var line = await ConnectAsync();
        await line.WriteAsync(HostHello());
        await line.WriteAsync(ExtHello);
        var hello = JsonNode.Parse(await line.ReadAsync())!;
        Assert.Equal(BridgeMethods.DaemonHello, (string?)hello["method"]);
        Assert.False((bool)hello["params"]!["actions"]!);
        await WaitForSessionsAsync(1);
        Assert.Equal("4242-profile-a", Assert.Single(driver.Sessions).Key);
        Assert.True(driver.Availability.IsReady);
    }

    [Fact]
    public async Task Requests_go_out_as_lines_and_error_answers_and_disconnects_are_reported()
    {
        var driver = Start();
        await using var line = await ConnectAsync();
        await line.WriteAsync(HostHello());
        await line.WriteAsync(ExtHello);
        await line.ReadAsync(); // daemon.hello
        await WaitForSessionsAsync(1);
        var session = Assert.Single(driver.Sessions);

        var pages = session.PagesAsync(Ct);
        var request = JsonNode.Parse(await line.ReadAsync())!;
        Assert.Equal(BridgeMethods.TabsList, (string?)request["method"]);
        await line.WriteAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = (int)request["id"]!, result = new { tabs = Array.Empty<object>(), windows = Array.Empty<object>() } }));
        Assert.Empty(await pages);

        var page = new WebPage(session.Key, 7, 1, "http://localhost/", "T", true, 0, null, 4242, null);
        var snapshot = session.SnapshotAsync(page, TimeSpan.Zero, Ct);
        request = JsonNode.Parse(await line.ReadAsync())!;
        Assert.Equal((BridgeMethods.DomSnapshot, 7), ((string?)request["method"], (int)request["params"]!["tabId"]!));
        await line.WriteAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = (int)request["id"]!, error = new { code = BridgeErrorCodes.TabGone, message = "Tab 7 is closed." } }));
        var error = await Assert.ThrowsAsync<BridgeException>(() => snapshot);
        Assert.Equal(BridgeErrorCodes.TabGone, error.Code);

        await line.DisposeAsync();
        await WaitForSessionsAsync(0);
        Assert.True(session.IsClosed);
        Assert.False(driver.Availability.IsReady);
    }

    [Fact]
    public async Task A_request_without_an_answer_times_out_without_closing_the_session()
    {
        var driver = Start();
        await using var line = await ConnectAsync();
        await line.WriteAsync(HostHello());
        await line.WriteAsync(ExtHello);
        await line.ReadAsync();
        await WaitForSessionsAsync(1);
        var session = Assert.Single(driver.Sessions);
        var watch = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => session.HitTestAsync(1, 1, 1, Ct));
        Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(2));
        Assert.False(session.IsClosed);
    }

    [Theory]
    [InlineData("chrome-extension://not-an-id/", 4242)]
    [InlineData("https://example.com/", 4242)]
    [InlineData("chrome-extension://oghhnhgoaaclmmgmafifmfmkagplabhl/", 0)]
    public async Task A_hello_with_a_bad_origin_or_browser_is_refused(string origin, int browserPid)
    {
        Start();
        await using var line = await ConnectAsync();
        await line.WriteAsync(HostHello(origin, browserPid));
        await line.WriteAsync(ExtHello);
        Assert.Null(await line.ReadOrEndAsync());
        Assert.Empty(_driver!.Sessions);
    }

    [Fact]
    public async Task Clients_that_are_no_native_host_or_whose_browser_is_no_ancestor_are_refused()
    {
        Start(trustSelf: false);
        await using (var line = await ConnectAsync())
        {
            await line.WriteAsync(HostHello());
            await line.WriteAsync(ExtHello);
            Assert.Null(await line.ReadOrEndAsync());
        }

        await _driver!.DisposeAsync();
        _driver = null;
        Start(requireAncestor: true);
        await using (var line = await ConnectAsync())
        {
            await line.WriteAsync(HostHello(browserPid: Environment.ProcessId)); // the test process is no Chromium browser
            await line.WriteAsync(ExtHello);
            Assert.Null(await line.ReadOrEndAsync());
        }

        Assert.Empty(_driver!.Sessions);
    }

    [Fact]
    public async Task A_host_below_the_named_browser_is_accepted_with_the_ancestor_check()
    {
        // The production check (§4.1) in its success case: the "browser" is the test process's real parent (e.g. dotnet.exe).
        var chain = Uix.Platform.Windows.ProcessInfo.AncestorChain(Environment.ProcessId);
        Assert.True(chain.Count >= 2, "the test process has no visible parent");
        Assert.Equal(Environment.ProcessId, chain[0].ProcessId);
        var parent = chain[1];
        var driver = Start(requireAncestor: true, browserImages: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { parent.ImageName });
        await using var line = await ConnectAsync();
        await line.WriteAsync(HostHello(browserPid: parent.ProcessId));
        await line.WriteAsync(ExtHello);
        Assert.Equal(BridgeMethods.DaemonHello, (string?)JsonNode.Parse(await line.ReadAsync())!["method"]);
        await WaitForSessionsAsync(1);

        // The same parent with an image that is no browser is refused.
        await driver.DisposeAsync();
        _driver = null;
        Start(requireAncestor: true);
        await using var refused = await ConnectAsync();
        await refused.WriteAsync(HostHello(browserPid: parent.ProcessId));
        await refused.WriteAsync(ExtHello);
        Assert.Null(await refused.ReadOrEndAsync());
    }

    [Fact]
    public async Task An_extension_with_another_bridge_version_is_refused()
    {
        Start();
        await using var line = await ConnectAsync();
        await line.WriteAsync(HostHello());
        await line.WriteAsync(Hello(BridgeMethods.ExtHello, new ExtHello
        {
            BridgeVersion = BridgeInfo.Version + 1,
            ExtensionVersion = FakeBrowser.ExtHello.ExtensionVersion,
            ProfileId = FakeBrowser.ExtHello.ProfileId,
            BrowserName = FakeBrowser.ExtHello.BrowserName,
            BrowserVersion = FakeBrowser.ExtHello.BrowserVersion,
        }));
        Assert.Null(await line.ReadOrEndAsync());
        Assert.Empty(_driver!.Sessions);
    }

    [Fact]
    public async Task Stopping_the_driver_closes_the_pipe_so_the_host_can_reconnect()
    {
        var driver = Start();
        await using var line = await ConnectAsync();
        await line.WriteAsync(HostHello());
        await line.WriteAsync(ExtHello);
        await line.ReadAsync(); // daemon.hello
        await WaitForSessionsAsync(1);
        await driver.DisposeAsync();
        _driver = null;
        Assert.Null(await line.ReadOrEndAsync()); // regression: the wire handler left the pipe open and the host never noticed
    }

    [Fact]
    public async Task The_bridge_pipe_does_not_answer_client_methods()
    {
        Start();
        await using var line = await ConnectAsync();
        await line.WriteAsync(HostHello());
        await line.WriteAsync(ExtHello);
        await line.ReadAsync();
        await line.WriteAsync("""{"jsonrpc":"2.0","id":1,"method":"system.hello","params":{}}""");
        var answer = JsonNode.Parse(await line.ReadAsync())!;
        Assert.Equal(-32601, (int)answer["error"]!["code"]!);
    }

    /// <summary>NDJSON over a client pipe.</summary>
    private sealed class Line(NamedPipeClientStream pipe) : IAsyncDisposable
    {
        private readonly StreamReader _reader = new(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);

        public async Task WriteAsync(string json)
        {
            var bytes = Encoding.UTF8.GetBytes(json + "\n");
            try
            {
                await pipe.WriteAsync(bytes, Ct);
                await pipe.FlushAsync(Ct);
            }
            catch (IOException)
            {
                // the daemon refused the connection and closed the pipe; the next read reports the end
            }
        }

        public async Task<string> ReadAsync() => await ReadOrEndAsync() ?? throw new EndOfStreamException("the daemon closed the bridge pipe");

        public async Task<string?> ReadOrEndAsync()
        {
            try
            {
                return await _reader.ReadLineAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct);
            }
            catch (IOException)
            {
                return null;
            }
        }

        public async ValueTask DisposeAsync()
        {
            _reader.Dispose();
            await pipe.DisposeAsync();
        }
    }
}
