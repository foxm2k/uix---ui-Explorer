using System.IO.Pipes;
using System.Text.Json;
using Uix.Client;
using Uix.Daemon.Screenshots;
using Uix.Daemon.Tests.Fakes;
using Uix.Platform.Windows;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary><c>element.screenshot</c> (S10) over a real pipe with a fake screen and element tree.</summary>
public sealed class ScreenshotRpcTests : IAsyncDisposable
{
    private readonly string _pipe = $"uix.test.{Guid.NewGuid():N}";
    private readonly FakeElementService _elements = new();
    private readonly FakeScreenCapturePlatform _screen = new();
    private readonly DaemonServer _server;
    private readonly Task _run;

    public ScreenshotRpcTests()
    {
        _server = new DaemonServer(new DaemonServerOptions(_pipe, "9.9.9-test", ["uia"], ["screenshot"]), new FakePickerPlatform(), _elements,
            capture: _screen);
        _run = _server.RunAsync(CancellationToken.None);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Element_is_captured_at_its_current_rectangle_as_png()
    {
        await using var client = await ConnectAsync();
        var result = await client.ElementScreenshotAsync(new ElementScreenshotParams { ElementId = "e:102" }, Ct);

        Assert.Equal("image/png", result.MimeType);
        Assert.Equal(new Rect(0, 200, 80, 100), result.Rect);
        Assert.Equal((80, 100), (result.Width, result.Height));
        Assert.Equal(1.0, result.Scale);
        Assert.False(result.Occluded);
        var png = PngTestDecoder.Decode(Convert.FromBase64String(result.Data));
        Assert.Equal((80, 100), (png.Width, png.Height));
        Assert.All(png.Pixels(), p => Assert.Equal(0x336699u, p));
        Assert.Equal((new ScreenRect(0, 200, 80, 100), (int?)null), Assert.Single(_screen.Captures));
        Assert.Contains(_elements.Calls, c => c is { Method: "describe", ElementId: "e:102" });
    }

    [Fact]
    public async Task Padding_grows_the_area_and_is_clipped_to_the_virtual_screen()
    {
        await using var client = await ConnectAsync();
        var inside = await client.ElementScreenshotAsync(new ElementScreenshotParams { ElementId = "e:102", Padding = 10 }, Ct);
        Assert.Equal(new Rect(0, 190, 90, 120), inside.Rect); // left edge clipped at x = 0

        _screen.VirtualScreen = new ScreenRect(-1920, 0, 3840, 1080);
        var wide = await client.ElementScreenshotAsync(new ElementScreenshotParams { ElementId = "e:102", Padding = 10 }, Ct);
        Assert.Equal(new Rect(-10, 190, 100, 120), wide.Rect);

        var rect = await client.ElementScreenshotAsync(new ElementScreenshotParams { Rect = new Rect(1900, 1000, 100, 200), Padding = 5 }, Ct);
        Assert.Equal(new Rect(1895, 995, 25, 85), rect.Rect);
        Assert.Null(rect.Occluded); // occlusion is only probed for elements
    }

    [Fact]
    public async Task Max_dimension_scales_down_proportionally()
    {
        await using var client = await ConnectAsync();
        var result = await client.ElementScreenshotAsync(new ElementScreenshotParams { ElementId = FakeElementService.WindowId, MaxDimension = 200 }, Ct);
        Assert.Equal((200, 150), (result.Width, result.Height));
        Assert.Equal(0.25, result.Scale);
        Assert.Equal(new Rect(0, 0, 800, 600), result.Rect);
        Assert.Equal(200, Assert.Single(_screen.Captures).MaxDimension);
    }

    [Fact]
    public async Task Another_process_at_a_sample_point_means_occluded()
    {
        await using var client = await ConnectAsync();

        // Own process (pid 4242), the daemon's overlays (this process) and "nothing" do not count.
        _screen.ProcessAt = p => p.Y < 220 ? Environment.ProcessId : p.Y < 260 ? 4242 : 0;
        Assert.False((await client.ElementScreenshotAsync(new ElementScreenshotParams { ElementId = "e:102" }, Ct)).Occluded);

        // A window of another process over the lower quarter points.
        var probed = new List<ScreenPoint>();
        _screen.ProcessAt = p =>
        {
            probed.Add(p);
            return p.Y >= 270 ? 999 : 4242;
        };
        Assert.True((await client.ElementScreenshotAsync(new ElementScreenshotParams { ElementId = "e:102" }, Ct)).Occluded);
        // Centre first, then the quarter points of 0,200,80,100; the probe stops at the first foreign window.
        Assert.Equal([new(40, 250), new(20, 225), new(60, 225), new(20, 275)], probed);
    }

    [Fact]
    public async Task Child_window_of_another_process_inside_the_element_window_is_not_occlusion()
    {
        // Review S10: e.g. the WebView2 child of the Inspector window or the UWP CoreWindow under ApplicationFrameHost.
        _screen.ProcessAt = _ => 777;          // the deepest window belongs to another process …
        _screen.RootProcessAt = _ => 4242;     // … but sits inside a top-level window of the element's process
        await using var client = await ConnectAsync();
        Assert.False((await client.ElementScreenshotAsync(new ElementScreenshotParams { ElementId = "e:102" }, Ct)).Occluded);

        // The reverse (UWP content element of process 4242 in a frame window of another process) is not occlusion either.
        _screen.ProcessAt = _ => 4242;
        _screen.RootProcessAt = _ => 888;
        Assert.False((await client.ElementScreenshotAsync(new ElementScreenshotParams { ElementId = "e:102" }, Ct)).Occluded);

        // A foreign top-level window with a foreign child is.
        _screen.RootProcessAt = _ => 999;
        _screen.ProcessAt = _ => 999;
        Assert.True((await client.ElementScreenshotAsync(new ElementScreenshotParams { ElementId = "e:102" }, Ct)).Occluded);
    }

    [Theory]
    [InlineData("e:1", "no screen rectangle")]       // the desktop of the fake tree has none
    [InlineData("e:103", "offscreen")]
    public async Task Element_without_visible_rectangle_is_NotCapturable(string elementId, string reason)
    {
        _elements.Offscreen.Add(3);
        await using var client = await ConnectAsync();
        var ex = await Assert.ThrowsAsync<UixRpcException>(() => client.ElementScreenshotAsync(new ElementScreenshotParams { ElementId = elementId }, Ct));
        Assert.Equal(UixErrorCodes.NotCapturable, ex.Code);
        Assert.Contains(reason, ex.Message);
        Assert.Empty(_screen.Captures);
    }

    [Fact]
    public async Task Area_outside_the_screens_is_NotCapturable()
    {
        await using var client = await ConnectAsync();
        var ex = await Assert.ThrowsAsync<UixRpcException>(() =>
            client.ElementScreenshotAsync(new ElementScreenshotParams { Rect = new Rect(5000, 5000, 10, 10), Padding = 20 }, Ct));
        Assert.Equal(UixErrorCodes.NotCapturable, ex.Code);
        Assert.Contains("outside the screens", ex.Message);
    }

    [Fact]
    public async Task Capture_failure_is_NotCapturable_and_the_daemon_stays_usable()
    {
        _screen.Failure = new NotCapturableException("Reading the screen failed; the desktop may be locked or secure.");
        await using var client = await ConnectAsync();
        var ex = await Assert.ThrowsAsync<UixRpcException>(() => client.ElementScreenshotAsync(new ElementScreenshotParams { ElementId = "e:100" }, Ct));
        Assert.Equal(UixErrorCodes.NotCapturable, ex.Code);

        _screen.Failure = null;
        Assert.Equal("image/png", (await client.ElementScreenshotAsync(new ElementScreenshotParams { ElementId = "e:100" }, Ct)).MimeType);
    }

    [Fact]
    public async Task Too_large_areas_are_rejected()
    {
        _screen.VirtualScreen = new ScreenRect(0, 0, 10000, 3000);
        await using var client = await ConnectAsync();
        var rect = await Assert.ThrowsAsync<UixRpcException>(() =>
            client.ElementScreenshotAsync(new ElementScreenshotParams { Rect = new Rect(0, 0, 8193, 100) }, Ct));
        Assert.Equal(UixErrorCodes.InvalidParams, rect.Code);

        // Exactly the limit is fine.
        var max = await client.ElementScreenshotAsync(new ElementScreenshotParams { Rect = new Rect(0, 0, 8192, 10), MaxDimension = 64 }, Ct);
        Assert.Equal(new Rect(0, 0, 8192, 10), max.Rect);

        // An element that large is NotCapturable (nothing the caller could fix in the parameters).
        _elements.DescribeOverride = id => id == "e:100" ? FakeElementService.NodeFor(0) with { Rect = new Rect(0, 0, 9000, 100) } : null;
        var element = await Assert.ThrowsAsync<UixRpcException>(() =>
            client.ElementScreenshotAsync(new ElementScreenshotParams { ElementId = "e:100" }, Ct));
        Assert.Equal(UixErrorCodes.NotCapturable, element.Code);
        Assert.Contains("larger than 8192", element.Message);
    }

    [Fact]
    public async Task Stale_and_hung_elements_map_to_their_protocol_errors()
    {
        _elements.Failures["e:101"] = new Driver.Uia.ElementStaleException("vanished");
        _elements.Failures["e:102"] = new TimeoutException("hung");
        await using var client = await ConnectAsync();
        Assert.Equal(UixErrorCodes.ElementStale, (await Assert.ThrowsAsync<UixRpcException>(() =>
            client.ElementScreenshotAsync(new ElementScreenshotParams { ElementId = "e:101" }, Ct))).Code);
        Assert.Equal(UixErrorCodes.Timeout, (await Assert.ThrowsAsync<UixRpcException>(() =>
            client.ElementScreenshotAsync(new ElementScreenshotParams { ElementId = "e:102" }, Ct))).Code);
        Assert.Empty(_screen.Captures);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"elementId":"e:100","rect":{"x":0,"y":0,"width":5,"height":5}}""")]
    [InlineData("""{"elementId":"42"}""")]
    [InlineData("""{"rect":{"x":0,"y":0,"width":0,"height":5}}""")]
    [InlineData("""{"rect":{"x":0,"y":0,"width":5,"height":-1}}""")]
    [InlineData("""{"elementId":"e:100","padding":-1}""")]
    [InlineData("""{"elementId":"e:100","padding":501}""")]
    [InlineData("""{"elementId":"e:100","maxDimension":15}""")]
    [InlineData("""{"elementId":"e:100","maxDimension":8193}""")]
    [InlineData("""{"elementId":"e:100","padding":"5"}""")]
    public async Task Invalid_parameters_are_InvalidParams(string parameters)
    {
        await using var raw = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await raw.ConnectAsync(Ct);
        await DaemonRpcTests.SendLineAsync(raw, $$"""{"jsonrpc":"2.0","id":7,"method":"element.screenshot","params":{{parameters}}}""");
        using var response = JsonDocument.Parse(await DaemonRpcTests.ReadLineAsync(raw));
        Assert.Equal(UixErrorCodes.InvalidParams, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Empty(_screen.Captures);
    }

    [Fact]
    public async Task Daemon_without_screen_reports_NotCapturable()
    {
        var pipe = $"uix.test.{Guid.NewGuid():N}";
        await using var server = new DaemonServer(new DaemonServerOptions(pipe, "9.9.9-test", ["uia"], []), new FakePickerPlatform(), new FakeElementService());
        var run = server.RunAsync(CancellationToken.None);
        await using (var client = await UixClient.ConnectAsync(new UixClientOptions { PipeName = pipe, AutoStart = false }, Ct))
        {
            var ex = await Assert.ThrowsAsync<UixRpcException>(() => client.ElementScreenshotAsync(new ElementScreenshotParams { ElementId = "e:100" }, Ct));
            Assert.Equal(UixErrorCodes.NotCapturable, ex.Code);
        }

        server.RequestShutdown();
        await run.WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    [Fact]
    public async Task Cancelled_request_stops_the_capture()
    {
        var started = new TaskCompletionSource();
        _screen.BeforeCapture = async ct =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };
        await using var client = await ConnectAsync();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var call = client.ElementScreenshotAsync(new ElementScreenshotParams { ElementId = "e:100" }, cancel.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);

        // The daemon still answers.
        _screen.BeforeCapture = null;
        Assert.Equal("image/png", (await client.ElementScreenshotAsync(new ElementScreenshotParams { ElementId = "e:100" }, Ct)).MimeType);
    }

    [Fact]
    public void Clip_does_not_overflow_at_the_int_range()
    {
        var screen = new ScreenRect(0, 0, 1920, 1080);
        Assert.Equal(default, ScreenshotService.Clip(new ScreenRect(int.MinValue, int.MinValue, 10, 10), 500, screen));
        Assert.Equal(default, ScreenshotService.Clip(new ScreenRect(int.MaxValue - 5, 0, int.MaxValue, 10), 500, screen));
        Assert.Equal(new ScreenRect(0, 0, 1920, 1080), ScreenshotService.Clip(new ScreenRect(-100, -100, int.MaxValue, int.MaxValue), 0, screen));
    }

    public async ValueTask DisposeAsync()
    {
        _server.RequestShutdown();
        await _run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private Task<UixClient> ConnectAsync() =>
        UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "screenshot-test", PipeName = _pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) },
            Ct);
}
