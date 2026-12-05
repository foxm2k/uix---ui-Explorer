using Uix.Client;
using Uix.Daemon.Tests.Fakes;
using Uix.Platform.Windows.Imaging;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary>
/// <c>page.snapshot</c> and <c>page.annotatedScreenshot</c> (S26, SPEC-PHASE5 §5) over a real pipe with the fake element service
/// (window e:2 with buttons e:100… at (0, 100·i, 80, 100), process 4242) and a fake screen.
/// </summary>
public sealed class SnapshotRpcTests : IAsyncDisposable
{
    private readonly string _pipe = $"uix.test.{Guid.NewGuid():N}";
    private readonly FakeElementService _elements = new();
    private readonly FakeScreenCapturePlatform _screen = new() { ProcessAt = _ => 4242 };
    private readonly DaemonServer _server;
    private readonly Task _run;

    public SnapshotRpcTests()
    {
        _server = new DaemonServer(new DaemonServerOptions(_pipe, "9.9.9-test", ["snapshot"]), new FakePickerPlatform(), _elements, capture: _screen);
        _run = _server.RunAsync(CancellationToken.None);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_window_snapshot_lists_its_interactive_elements_with_ids()
    {
        await using var client = await ConnectAsync();
        var result = await client.PageSnapshotAsync(new PageSnapshotParams { ElementId = FakeElementService.WindowId }, Ct);

        Assert.Equal(
            """
            window "Fake App" e:2 fake.exe
              button "Element 0" e:100
              button "Element 1" e:101
              button "Element 2" e:102
              button "Element 3" e:103
              button "Element 4" e:104
            """.ReplaceLineEndings("\n"),
            result.Text);
        Assert.Equal(6, result.Total);
        Assert.False(result.Truncated);
        Assert.Empty(result.Diagnostics);
        Assert.Equal(["e:2", "e:100", "e:101", "e:102", "e:103", "e:104"], result.Nodes.Select(n => n.ElementId));
        Assert.Equal([0, 1, 1, 1, 1, 1], result.Nodes.Select(n => n.Depth));
        Assert.Equal(new Rect(0, 100, 80, 100), result.Nodes[2].Rect);
        Assert.All(result.Nodes, n => Assert.Null(n.States));
    }

    [Fact]
    public async Task A_selector_root_must_match_exactly_one_element()
    {
        await using var client = await ConnectAsync();
        var bySelector = await client.PageSnapshotAsync(new PageSnapshotParams { Selector = "window[name=\"Fake App\"]" }, Ct);
        Assert.StartsWith("window \"Fake App\" e:2", bySelector.Text, StringComparison.Ordinal);

        var many = await Assert.ThrowsAsync<UixRpcException>(() => client.PageSnapshotAsync(new PageSnapshotParams { Selector = "window >> button" }, Ct));
        Assert.Equal(UixErrorCodes.InvalidParams, many.Code);
        Assert.Contains("matches 5 elements", many.Message);

        var none = await Assert.ThrowsAsync<UixRpcException>(() => client.PageSnapshotAsync(new PageSnapshotParams { Selector = "window >> edit" }, Ct));
        Assert.Contains("matches 0 elements", none.Message);

        var syntax = await Assert.ThrowsAsync<UixRpcException>(() => client.PageSnapshotAsync(new PageSnapshotParams { Selector = "window[" }, Ct));
        Assert.Equal(UixErrorCodes.SelectorSyntax, syntax.Code);
    }

    [Theory]
    [InlineData(null, null, null, null)]
    [InlineData("e:2", "window", null, null)]
    [InlineData("nope", null, null, null)]
    [InlineData("e:2", null, 0, null)]
    [InlineData("e:2", null, 2001, null)]
    [InlineData("e:2", null, null, 999)]
    [InlineData("e:2", null, null, 100001)]
    public async Task Invalid_parameters_are_InvalidParams(string? elementId, string? selector, int? maxNodes, int? maxChars)
    {
        await using var client = await ConnectAsync();
        var ex = await Assert.ThrowsAsync<UixRpcException>(() => client.PageSnapshotAsync(
            new PageSnapshotParams { ElementId = elementId, Selector = selector, MaxNodes = maxNodes, MaxChars = maxChars }, Ct));
        Assert.Equal(UixErrorCodes.InvalidParams, ex.Code);
    }

    [Fact]
    public async Task Budgets_truncate_with_a_hint_and_ocr_without_a_driver_is_a_warning()
    {
        await using var client = await ConnectAsync();
        var result = await client.PageSnapshotAsync(new PageSnapshotParams { ElementId = FakeElementService.WindowId, MaxNodes = 3, IncludeOcr = true }, Ct);

        Assert.True(result.Truncated);
        Assert.Equal(3, result.Nodes.Count);
        Assert.EndsWith("… truncated: 3 more nodes; call again with elementId=e:102 for the subtree", result.Text, StringComparison.Ordinal);
        var warning = Assert.Single(result.Diagnostics);
        Assert.Equal((DiagnosticSeverity.Warning, "TechUnavailable"), (warning.Severity, warning.Code));
    }

    [Fact]
    public async Task Stale_and_hung_roots_map_to_their_errors()
    {
        await using var client = await ConnectAsync();
        _elements.Failures["e:2"] = new Uix.Core.Drivers.ElementStaleException("gone");
        var stale = await Assert.ThrowsAsync<UixRpcException>(() => client.PageSnapshotAsync(new PageSnapshotParams { ElementId = "e:2" }, Ct));
        Assert.Equal(UixErrorCodes.ElementStale, stale.Code);

        _elements.Failures["e:2"] = new TimeoutException("hung");
        var hung = await Assert.ThrowsAsync<UixRpcException>(() => client.PageSnapshotAsync(new PageSnapshotParams { ElementId = "e:2" }, Ct));
        Assert.Equal(UixErrorCodes.Timeout, hung.Code);
    }

    [Fact]
    public async Task Annotated_screenshot_marks_visible_interactive_elements_with_their_id_numbers()
    {
        await using var client = await ConnectAsync();
        _screen.ProcessAt = p => p.Y is >= 300 and < 400 ? 999 : 4242; // button 3 is covered by another process

        var result = await client.PageAnnotatedScreenshotAsync(new AnnotatedScreenshotParams { ElementId = FakeElementService.WindowId, MaxDimension = 200 }, Ct);

        Assert.Equal((200, 150, 0.25), (result.Width, result.Height, result.Scale));
        Assert.Equal(new Rect(0, 0, 800, 600), result.Rect);
        Assert.False(result.Truncated);
        Assert.Equal([100, 101, 102, 104], result.Marks.Select(m => m.Label));
        var mark = result.Marks[1];
        Assert.Equal(("e:101", "uia", "button", "Element 1"), (mark.ElementId, mark.Tech, mark.Role, mark.Name));
        Assert.Equal(new Rect(0, 100, 80, 100), mark.Rect);
        Assert.Equal(new Rect(0, 25, 20, 25), mark.ImageRect);

        // The frames are drawn after scaling, in image pixels (AK-V2).
        var marks = Assert.Single(_screen.Marks);
        Assert.Equal(new ImageBox(0, 25, 20, 25), marks[1].Box);
        var png = PngTestDecoder.Decode(Convert.FromBase64String(result.Data));
        var (r, g, b) = png.Pixel(19, 37);
        Assert.Equal(SetOfMarkRenderer.Palette[1], ((uint)r << 16) | ((uint)g << 8) | b);
        Assert.Equal(0x336699u, png.Pixels().ElementAt((140 * 200) + 150)); // far from every mark
    }

    [Fact]
    public async Task Annotated_screenshot_keeps_the_largest_marks_and_reports_truncation()
    {
        await using var client = await ConnectAsync();
        var result = await client.PageAnnotatedScreenshotAsync(new AnnotatedScreenshotParams { ElementId = FakeElementService.WindowId, MaxMarks = 2 }, Ct);
        Assert.True(result.Truncated);
        Assert.Equal(["e:100", "e:101"], result.Marks.Select(m => m.ElementId)); // equal sizes: top first

        _screen.ProcessAt = _ => 0; // nothing visible at the centres (e.g. covered by nothing / outside the screens)
        var none = await client.PageAnnotatedScreenshotAsync(new AnnotatedScreenshotParams { ElementId = FakeElementService.WindowId }, Ct);
        Assert.Empty(none.Marks);
        Assert.False(none.Truncated);
    }

    [Theory]
    [InlineData(0, null, null)]
    [InlineData(201, null, null)]
    [InlineData(null, 15, null)]
    [InlineData(null, null, -1)]
    public async Task Invalid_annotated_parameters_are_InvalidParams(int? maxMarks, int? maxDimension, int? padding)
    {
        await using var client = await ConnectAsync();
        var ex = await Assert.ThrowsAsync<UixRpcException>(() => client.PageAnnotatedScreenshotAsync(
            new AnnotatedScreenshotParams { ElementId = "e:2", MaxMarks = maxMarks, MaxDimension = maxDimension, Padding = padding }, Ct));
        Assert.Equal(UixErrorCodes.InvalidParams, ex.Code);
    }

    [Fact]
    public async Task Annotated_screenshot_of_an_offscreen_root_is_NotCapturable()
    {
        await using var client = await ConnectAsync();
        _elements.Offscreen.Add(2);
        var ex = await Assert.ThrowsAsync<UixRpcException>(() =>
            client.PageAnnotatedScreenshotAsync(new AnnotatedScreenshotParams { ElementId = "e:102" }, Ct));
        Assert.Equal(UixErrorCodes.NotCapturable, ex.Code);
    }

    public async ValueTask DisposeAsync()
    {
        _server.RequestShutdown();
        await _run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private Task<UixClient> ConnectAsync() =>
        UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "snapshot-test", PipeName = _pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) },
            Ct);
}
