using System.IO.Pipes;
using System.Text.Json;
using Uix.Client;
using Uix.Daemon.Tests.Fakes;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Overlay;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary><c>highlight.show</c>/<c>highlight.clear</c> over a real pipe with a fake overlay.</summary>
public sealed class HighlightRpcTests : IAsyncDisposable
{
    private readonly string _pipe = $"uix.test.{Guid.NewGuid():N}";
    private readonly FakeElementService _elements = new();
    private readonly FakeHighlightPlatform _highlight = new();
    private readonly DaemonServer _server;
    private readonly Task _run;

    public HighlightRpcTests()
    {
        _server = new DaemonServer(new DaemonServerOptions(_pipe, "9.9.9-test", ["uia"], ["highlight"]), new FakePickerPlatform(), _elements,
            highlight: _highlight);
        _run = _server.RunAsync(CancellationToken.None);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Elements_are_highlighted_at_their_current_rectangle_with_default_labels()
    {
        await using var client = await ConnectAsync();
        var result = await client.HighlightShowAsync(new HighlightShowParams
        {
            Targets = [new HighlightTarget { ElementId = "e:101" }, new HighlightTarget { ElementId = "e:103" }],
        }, Ct);

        Assert.Matches("^h:[0-9]+$", result.HighlightId);
        var (boxes, color) = Assert.Single(_highlight.Shown);
        Assert.Equal(0x0091FFu, color);
        Assert.Equal([new HighlightBox(new ScreenRect(0, 100, 80, 100), "button · Element 1"), new HighlightBox(new ScreenRect(0, 300, 80, 100), "button · Element 3")],
            boxes.Select(b => new HighlightBox(b.Bounds, b.Label)));
        Assert.Contains(_elements.Calls, c => c is { Method: "describe", ElementId: "e:103" });
    }

    [Fact]
    public async Task Rectangles_color_and_label()
    {
        await using var client = await ConnectAsync();
        await client.HighlightShowAsync(new HighlightShowParams
        {
            Targets = [new HighlightTarget { Rect = new Rect(10, 20, 30, 40) }, new HighlightTarget { ElementId = "e:100" }],
            Color = "#00ff7F",
            Label = "Treffer",
        }, Ct);

        var (boxes, color) = Assert.Single(_highlight.Shown);
        Assert.Equal(0x00FF7Fu, color);
        Assert.Equal(new ScreenRect(10, 20, 30, 40), boxes[0].Bounds);
        Assert.All(boxes, b => Assert.Equal("Treffer", b.Label));
    }

    [Fact]
    public async Task Rectangles_without_label_have_none()
    {
        await using var client = await ConnectAsync();
        await client.HighlightShowAsync(new HighlightShowParams { Targets = [new HighlightTarget { Rect = new Rect(1, 2, 3, 4) }] }, Ct);
        Assert.Null(Assert.Single(Assert.Single(_highlight.Shown).Boxes).Label);
    }

    [Fact]
    public async Task Highlight_expires_after_its_duration()
    {
        await using var client = await ConnectAsync();
        var result = await client.HighlightShowAsync(new HighlightShowParams { Targets = [new HighlightTarget { ElementId = "e:100" }], DurationMs = 100 }, Ct);
        Assert.Equal(result.HighlightId, _server.Highlights.CurrentId);
        await Wait.UntilAsync(() => _highlight.Visible.Count == 0, TimeSpan.FromSeconds(3), "highlight should expire");
        Assert.Null(_server.Highlights.CurrentId);
    }

    [Fact]
    public async Task A_new_highlight_replaces_the_previous_one_and_its_timer()
    {
        await using var client = await ConnectAsync();
        var first = await client.HighlightShowAsync(new HighlightShowParams { Targets = [new HighlightTarget { ElementId = "e:100" }], DurationMs = 150 }, Ct);
        var second = await client.HighlightShowAsync(new HighlightShowParams { Targets = [new HighlightTarget { ElementId = "e:101" }], DurationMs = 5000 }, Ct);
        Assert.NotEqual(first.HighlightId, second.HighlightId);

        // The first highlight's expiry must not hide the second one.
        await Task.Delay(400, Ct);
        Assert.Equal(second.HighlightId, _server.Highlights.CurrentId);
        Assert.Single(_highlight.Visible);

        // Clearing the replaced id is a no-op; clearing the current one hides it.
        await client.HighlightClearAsync(first.HighlightId, Ct);
        Assert.Single(_highlight.Visible);
        await client.HighlightClearAsync(second.HighlightId, Ct);
        Assert.Empty(_highlight.Visible);
        Assert.Null(_server.Highlights.CurrentId);
    }

    [Fact]
    public async Task Clear_without_id_clears_whatever_is_shown_and_is_idempotent()
    {
        await using var client = await ConnectAsync();
        await client.HighlightShowAsync(new HighlightShowParams { Targets = [new HighlightTarget { ElementId = "e:100" }] }, Ct);
        await client.HighlightClearAsync(cancellationToken: Ct);
        Assert.Empty(_highlight.Visible);
        await client.HighlightClearAsync("h:999", Ct);
        Assert.Equal(1, _highlight.HideCount); // a stale id hides nothing
        await client.HighlightClearAsync(cancellationToken: Ct);
        Assert.Equal(2, _highlight.HideCount); // an unconditional clear always hides (cheap, idempotent)
    }

    [Fact]
    public async Task Offscreen_elements_are_not_framed()
    {
        _elements.Offscreen.Add(1);
        await using var client = await ConnectAsync();
        await client.HighlightShowAsync(new HighlightShowParams { Targets = [new HighlightTarget { ElementId = "e:100" }, new HighlightTarget { ElementId = "e:101" }] }, Ct);
        Assert.Equal(["button · Element 0"], Assert.Single(_highlight.Shown).Boxes.Select(b => b.Label));

        var validate = await client.SelectorValidateAsync(new SelectorValidateParams { Text = ">> button", Highlight = true }, Ct);
        Assert.Equal(5, validate.Count); // still matched, just not framed
        Assert.Equal(4, _highlight.Shown.Last().Boxes.Count);
    }

    [Fact]
    public async Task A_failed_show_leaves_nothing_on_screen()
    {
        await using var client = await ConnectAsync();
        var first = await client.HighlightShowAsync(new HighlightShowParams { Targets = [new HighlightTarget { ElementId = "e:100" }] }, Ct);

        _highlight.FailNextShow = true;
        await Assert.ThrowsAsync<UixRpcException>(() =>
            client.HighlightShowAsync(new HighlightShowParams { Targets = [new HighlightTarget { ElementId = "e:101" }, new HighlightTarget { ElementId = "e:102" }] }, Ct));
        Assert.Empty(_highlight.Visible);
        Assert.Null(_server.Highlights.CurrentId);

        // The old id is gone; the service keeps working.
        await client.HighlightClearAsync(first.HighlightId, Ct);
        Assert.StartsWith("h:", (await client.HighlightShowAsync(new HighlightShowParams { Targets = [new HighlightTarget { ElementId = "e:100" }] }, Ct)).HighlightId);
    }

    [Fact]
    public async Task Clear_without_id_hides_even_if_nothing_is_tracked()
    {
        await using var client = await ConnectAsync();
        await client.HighlightClearAsync(cancellationToken: Ct);
        Assert.Equal(1, _highlight.HideCount);
    }

    [Fact]
    public async Task Stale_element_is_ElementStale_and_nothing_changes()
    {
        await using var client = await ConnectAsync();
        var ex = await Assert.ThrowsAsync<UixRpcException>(() =>
            client.HighlightShowAsync(new HighlightShowParams { Targets = [new HighlightTarget { ElementId = "e:100" }, new HighlightTarget { ElementId = "e:999" }] }, Ct));
        Assert.Equal(UixErrorCodes.ElementStale, ex.Code);
        Assert.Empty(_highlight.Shown);
    }

    [Fact]
    public async Task Shutdown_hides_the_highlight()
    {
        await using (var client = await ConnectAsync())
        {
            await client.HighlightShowAsync(new HighlightShowParams { Targets = [new HighlightTarget { ElementId = "e:100" }], DurationMs = 60000 }, Ct);
        }

        Assert.Single(_highlight.Visible); // not bound to the connection
        _server.RequestShutdown();
        await _run.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Empty(_highlight.Visible);
    }

    [Theory]
    [InlineData("""{"targets":[]}""")]
    [InlineData("""{"targets":[{}]}""")]
    [InlineData("""{"targets":[{"elementId":"e:100","rect":{"x":0,"y":0,"width":5,"height":5}}]}""")]
    [InlineData("""{"targets":[{"elementId":"100"}]}""")]
    [InlineData("""{"targets":[{"rect":{"x":0,"y":0,"width":0,"height":5}}]}""")]
    [InlineData("""{"targets":[{"rect":{"x":0,"y":0,"width":5,"height":-1}}]}""")]
    [InlineData("""{"targets":[{"rect":{"x":0,"y":0,"width":5}}]}""")]
    [InlineData("""{"targets":[{"elementId":"e:100"}],"color":"red"}""")]
    [InlineData("""{"targets":[{"elementId":"e:100"}],"color":"#12345"}""")]
    [InlineData("""{"targets":[{"elementId":"e:100"}],"color":"#GG0000"}""")]
    [InlineData("""{"targets":[{"elementId":"e:100"}],"durationMs":0}""")]
    [InlineData("""{"targets":[{"elementId":"e:100"}],"durationMs":60001}""")]
    [InlineData("""{"targets":[null]}""")]
    [InlineData("""{}""")]
    public async Task Invalid_show_params_are_InvalidParams(string parameters)
    {
        await using var raw = await RawAsync();
        await DaemonRpcTests.SendLineAsync(raw, $$"""{"jsonrpc":"2.0","id":4,"method":"highlight.show","params":{{parameters}}}""");
        using var response = JsonDocument.Parse(await DaemonRpcTests.ReadLineAsync(raw));
        Assert.Equal(UixErrorCodes.InvalidParams, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Empty(_highlight.Shown);
    }

    [Fact]
    public async Task More_than_50_targets_are_InvalidParams()
    {
        await using var client = await ConnectAsync();
        var targets = Enumerable.Range(0, 51).Select(i => new HighlightTarget { Rect = new Rect(i, 0, 5, 5) }).ToArray();
        var ex = await Assert.ThrowsAsync<UixRpcException>(() => client.HighlightShowAsync(new HighlightShowParams { Targets = targets }, Ct));
        Assert.Equal(UixErrorCodes.InvalidParams, ex.Code);

        await client.HighlightShowAsync(new HighlightShowParams { Targets = targets[..50] }, Ct);
        Assert.Equal(50, Assert.Single(_highlight.Shown).Boxes.Count);
    }

    [Fact]
    public async Task Clear_accepts_missing_params()
    {
        await using var raw = await RawAsync();
        await DaemonRpcTests.SendLineAsync(raw, """{"jsonrpc":"2.0","id":5,"method":"highlight.clear"}""");
        using var response = JsonDocument.Parse(await DaemonRpcTests.ReadLineAsync(raw));
        Assert.Equal("{}", response.RootElement.GetProperty("result").GetRawText());
    }

    public async ValueTask DisposeAsync()
    {
        _server.RequestShutdown();
        await _run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private async Task<NamedPipeClientStream> RawAsync()
    {
        var raw = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await raw.ConnectAsync(Ct);
        return raw;
    }

    private Task<UixClient> ConnectAsync() =>
        UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "highlight-test", PipeName = _pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) },
            Ct);
}
