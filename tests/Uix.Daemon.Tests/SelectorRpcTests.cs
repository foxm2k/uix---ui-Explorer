using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using Uix.Client;
using Uix.Daemon.Tests.Fakes;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Tests;

/// <summary><c>selector.parse</c>/<c>selector.validate</c> over a real pipe against the fake tree (desktop → window → buttons).</summary>
public sealed class SelectorRpcTests : IAsyncDisposable
{
    private readonly string _pipe = $"uix.test.{Guid.NewGuid():N}";
    private readonly FakeElementService _elements = new();
    private readonly FakeHighlightPlatform _highlight = new();
    private readonly DaemonServer _server;
    private readonly Task _run;

    public SelectorRpcTests()
    {
        _server = new DaemonServer(new DaemonServerOptions(_pipe, "9.9.9-test", ["uia"], ["selectors"]), new FakePickerPlatform(), _elements,
            highlight: _highlight);
        _run = _server.RunAsync(CancellationToken.None);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Parse_returns_the_canonical_form()
    {
        await using var client = await ConnectAsync();
        var result = await client.SelectorParseAsync("Window[PROCESS=\"fake.exe\", AID=\"FakeWindow\"]>>BUTTON", Ct);
        Assert.True(result.Ok);
        Assert.Equal("window[aid=\"FakeWindow\", process=\"fake.exe\"] >> button", result.Canonical);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public async Task Parse_reports_syntax_errors_as_diagnostics_not_as_rpc_error()
    {
        await using var client = await ConnectAsync();
        var result = await client.SelectorParseAsync("window[aid=\"x\"", Ct);
        Assert.False(result.Ok);
        Assert.Null(result.Canonical);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal((DiagnosticSeverity.Error, "SyntaxError", 14, 14), (diagnostic.Severity, diagnostic.Code, diagnostic.Start, diagnostic.End));
    }

    [Fact]
    public async Task Parse_reports_semantic_findings()
    {
        await using var client = await ConnectAsync();
        var result = await client.SelectorParseAsync("gadget[label=\"x\"]", Ct);
        Assert.False(result.Ok);
        Assert.Equal(["UnknownRole", "UnknownKey"], result.Diagnostics.Select(d => d.Code));
        Assert.Equal([DiagnosticSeverity.Warning, DiagnosticSeverity.Error], result.Diagnostics.Select(d => d.Severity));
        Assert.Equal((7, 12), (result.Diagnostics[1].Start, result.Diagnostics[1].End));

        var warningOnly = await client.SelectorParseAsync("gadget", Ct);
        Assert.True(warningOnly.Ok);
    }

    [Fact]
    public async Task Fuzzy_selectors_parse_canonically_and_warn_about_regex_lookalikes()
    {
        await using var client = await ConnectAsync();
        var canonical = await client.SelectorParseAsync("button[name ~= \"Element\"0.750i, aid~=\"x\" 0.8]", Ct);
        Assert.True(canonical.Ok);
        Assert.Equal("button[aid~=\"x\", name~=\"Element\" 0.75 i]", canonical.Canonical);

        const string text = "button[name~=\"^Element \\d$\"]";
        var lookalike = await client.SelectorParseAsync(text, Ct);
        Assert.True(lookalike.Ok);
        var warning = Assert.Single(lookalike.Diagnostics);
        Assert.Equal(("FuzzyLooksLikeRegex", DiagnosticSeverity.Warning), (warning.Code, warning.Severity));
        Assert.Equal("~=", text[warning.Start..warning.End]);

        var threshold = await client.SelectorParseAsync("button[name=\"x\" 0.7]", Ct);
        Assert.False(threshold.Ok);
        Assert.Contains("only allowed after '~='", Assert.Single(threshold.Diagnostics).Message);
    }

    [Fact]
    public async Task Validate_matches_fuzzily()
    {
        _elements.ChildCount = 7;
        await using var client = await ConnectAsync();
        var typo = await client.SelectorValidateAsync(new SelectorValidateParams { Text = "window[process=\"fake.exe\"] >> button[name~=\"Elemnt 3\"]" }, Ct);
        Assert.Equal(["e:103"], typo.Matches.Select(m => m.ElementId));
        Assert.Equal([("window[process=\"fake.exe\"]", 1), ("button[name~=\"Elemnt 3\"]", 1)], typo.Segments.Select(s => (s.Text, s.Candidates)));

        var loose = await client.SelectorValidateAsync(new SelectorValidateParams { Text = "window >> button[name~=\"ELEMNT 3\" 0.75 i]" }, Ct);
        Assert.Equal(7, loose.Count); // every "Element N" differs from "element 3" in at most two code points out of nine

        var warned = await client.SelectorValidateAsync(new SelectorValidateParams { Text = "window >> button[name~=\"Element.*\"]" }, Ct);
        Assert.Equal(0, warned.Count);
        Assert.Equal("FuzzyLooksLikeRegex", Assert.Single(warned.Diagnostics).Code);
    }

    [Fact]
    public async Task Validate_orders_anchored_matches_by_distance_and_reports_anchor_counts()
    {
        _elements.ChildCount = 5;
        await using var client = await ConnectAsync();
        var result = await client.SelectorValidateAsync(new SelectorValidateParams { Text = "window >> button:below(button[aid=\"el1\"])" }, Ct);
        Assert.Equal(["e:102", "e:103", "e:104"], result.Matches.Select(m => m.ElementId)); // nearest first
        Assert.Null(result.Segments[0].Anchors); // segments without anchors report none (v1 shape)
        var anchor = Assert.Single(result.Segments[1].Anchors!);
        Assert.Equal((0, "button[aid=\"el1\"]", 1), (anchor.Index, anchor.Text, anchor.Candidates));
        Assert.Empty(result.Diagnostics);

        var nth = await client.SelectorValidateAsync(new SelectorValidateParams { Text = "window >> button:above(button[aid=\"el3\"]):nth(1)" }, Ct);
        Assert.Equal(["e:102"], nth.Matches.Select(m => m.ElementId));

        var missing = await client.SelectorValidateAsync(new SelectorValidateParams { Text = "window >> button:below(button[aid=\"nope\"])" }, Ct);
        Assert.Equal(0, missing.Count);
        Assert.Equal("AnchorNotFound", Assert.Single(missing.Diagnostics).Code);
        Assert.Equal(0, missing.Segments[1].Anchors![0].Candidates);
    }

    [Fact]
    public async Task Spatial_syntax_errors_are_SelectorSyntax_with_positions()
    {
        await using var client = await ConnectAsync();
        var parsed = await client.SelectorParseAsync("button:nth(1):below(text)", Ct);
        Assert.False(parsed.Ok);
        Assert.Equal(13, Assert.Single(parsed.Diagnostics).Start);
        var canonical = await client.SelectorParseAsync("BUTTON:near( > TEXT ,40 )", Ct);
        Assert.Equal("button:near(> text, 40)", canonical.Canonical);
    }

    [Fact]
    public async Task Validate_counts_matches_per_segment_and_registers_them()
    {
        _elements.ChildCount = 7;
        await using var client = await ConnectAsync();
        var result = await client.SelectorValidateAsync(new SelectorValidateParams { Text = "window[process=\"fake.exe\"] >> button[name^=\"Element\"]" }, Ct);

        Assert.Equal(7, result.Count);
        Assert.False(result.Truncated);
        Assert.Equal(Enumerable.Range(100, 7).Select(i => $"e:{i}"), result.Matches.Select(m => m.ElementId));
        Assert.Equal([("window[process=\"fake.exe\"]", 1), ("button[name^=\"Element\"]", 7)], result.Segments.Select(s => (s.Text, s.Candidates)));
        Assert.Equal([0, 1], result.Segments.Select(s => s.Index));
        Assert.Empty(result.Diagnostics);
        Assert.InRange(result.DurationMs, 0, 5000);
        Assert.Null(result.HighlightId);
        Assert.Empty(_highlight.Shown);
    }

    [Fact]
    public async Task Validate_truncates_to_maxResults_but_counts_everything()
    {
        _elements.ChildCount = 10;
        await using var client = await ConnectAsync();
        var result = await client.SelectorValidateAsync(new SelectorValidateParams { Text = ">> button", MaxResults = 3 }, Ct);
        Assert.Equal(10, result.Count);
        Assert.True(result.Truncated);
        Assert.Equal(3, result.Matches.Count);
    }

    [Fact]
    public async Task Validate_without_matches()
    {
        await using var client = await ConnectAsync();
        var result = await client.SelectorValidateAsync(new SelectorValidateParams { Text = "window[aid=\"Nope\"] >> button" }, Ct);
        Assert.Equal(0, result.Count);
        Assert.Empty(result.Matches);
        Assert.Equal([0, 0], result.Segments.Select(s => s.Candidates));
    }

    [Fact]
    public async Task Validate_syntax_error_is_SelectorSyntax_with_position_data()
    {
        await using var raw = await RawAsync();
        await DaemonRpcTests.SendLineAsync(raw, """{"jsonrpc":"2.0","id":3,"method":"selector.validate","params":{"text":"window button"}}""");
        using var response = JsonDocument.Parse(await DaemonRpcTests.ReadLineAsync(raw));
        var error = response.RootElement.GetProperty("error");
        Assert.Equal(UixErrorCodes.SelectorSyntax, error.GetProperty("code").GetInt32());
        Assert.Contains("Expected", error.GetProperty("message").GetString());
        var data = error.GetProperty("data");
        Assert.Equal(7, data.GetProperty("start").GetInt32());
        Assert.Equal(8, data.GetProperty("end").GetInt32());
        Assert.Contains("'>>'", data.GetProperty("expected").EnumerateArray().Select(e => e.GetString()));

        await using var client = await ConnectAsync();
        var ex = await Assert.ThrowsAsync<UixRpcException>(() => client.SelectorValidateAsync(new SelectorValidateParams { Text = "[" }, Ct));
        Assert.Equal(UixErrorCodes.SelectorSyntax, ex.Code);
    }

    [Theory]
    [InlineData("window[label=\"x\"]", "UnknownKey")]
    [InlineData("window >> cdp::button", "UnsupportedTech")]
    [InlineData("window[name=~\"(\"]", "InvalidRegex")]
    public async Task Validate_semantic_errors_are_diagnostics_and_nothing_is_evaluated(string text, string code)
    {
        var finds = 0;
        _elements.BeforeFind = (_, _) =>
        {
            Interlocked.Increment(ref finds);
            return Task.CompletedTask;
        };
        await using var client = await ConnectAsync();
        var result = await client.SelectorValidateAsync(new SelectorValidateParams { Text = text }, Ct);
        Assert.Equal(0, result.Count);
        Assert.Contains(result.Diagnostics, d => d.Code == code && d.Severity == DiagnosticSeverity.Error);
        Assert.All(result.Segments, s => Assert.Equal(0, s.Candidates));
        Assert.Equal(0, finds);
    }

    [Fact]
    public async Task Validate_returns_warnings_with_the_matches()
    {
        await using var client = await ConnectAsync();
        var result = await client.SelectorValidateAsync(new SelectorValidateParams { Text = "window >> gadget" }, Ct);
        Assert.Equal(0, result.Count);
        Assert.Equal("UnknownRole", Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public async Task Catastrophic_regex_is_cut_off_and_reported()
    {
        _elements.ChildCount = 30;
        _elements.NamePadding = new string('a', 32) + "!"; // (a+)+$ backtracks exponentially on "aaa…a!"
        await using var client = await ConnectAsync();
        var sw = Stopwatch.StartNew();
        var result = await client.SelectorValidateAsync(new SelectorValidateParams { Text = ">> button[name=~\"(a+)+$\"]" }, Ct);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed.TotalMilliseconds:0} ms");
        Assert.Equal(0, result.Count);
        var warning = Assert.Single(result.Diagnostics);
        Assert.Equal(("RegexTimeout", DiagnosticSeverity.Warning), (warning.Code, warning.Severity));

        // The daemon is immediately usable again.
        Assert.Equal(30, (await client.SelectorValidateAsync(new SelectorValidateParams { Text = ">> button" }, Ct)).Count);
    }

    [Fact]
    public async Task Exceeding_timeoutMs_is_Timeout_and_the_daemon_stays_usable()
    {
        _elements.BeforeFind = (_, ct) => Task.Delay(TimeSpan.FromSeconds(10), ct);
        await using var client = await ConnectAsync();
        var sw = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<UixRpcException>(() =>
            client.SelectorValidateAsync(new SelectorValidateParams { Text = ">> button", TimeoutMs = 150 }, Ct));
        Assert.Equal(UixErrorCodes.Timeout, ex.Code);
        Assert.Contains("150 ms", ex.Message);
        Assert.DoesNotContain("hung", ex.Message);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3));

        _elements.BeforeFind = null;
        Assert.Equal(5, (await client.SelectorValidateAsync(new SelectorValidateParams { Text = ">> button" }, Ct)).Count);
    }

    [Fact]
    public async Task Driver_timeout_during_evaluation_maps_to_Timeout()
    {
        _elements.BeforeFind = (_, _) => throw new TimeoutException("UI Automation call timed out.");
        await using var client = await ConnectAsync();
        var ex = await Assert.ThrowsAsync<UixRpcException>(() => client.SelectorValidateAsync(new SelectorValidateParams { Text = ">> button" }, Ct));
        Assert.Equal(UixErrorCodes.Timeout, ex.Code);
        Assert.Contains("hung", ex.Message);
    }

    [Fact]
    public async Task Validate_with_highlight_shows_the_matches()
    {
        _elements.ChildCount = 3;
        await using var client = await ConnectAsync();
        var result = await client.SelectorValidateAsync(new SelectorValidateParams { Text = ">> button", Highlight = true }, Ct);
        Assert.NotNull(result.HighlightId);
        Assert.Equal(result.HighlightId, _server.Highlights.CurrentId);
        var (boxes, color) = Assert.Single(_highlight.Shown);
        Assert.Equal(0x0091FFu, color);
        Assert.Equal(["button · Element 0", "button · Element 1", "button · Element 2"], boxes.Select(b => b.Label));
        Assert.Equal(new Uix.Platform.Windows.ScreenRect(0, 100, 80, 100), boxes[1].Bounds);
    }

    [Fact]
    public async Task Validate_highlights_at_most_50_matches()
    {
        _elements.ChildCount = 60;
        await using var client = await ConnectAsync();
        var result = await client.SelectorValidateAsync(new SelectorValidateParams { Text = ">> button", Highlight = true }, Ct);
        Assert.Equal(60, result.Matches.Count);
        Assert.Equal(50, Assert.Single(_highlight.Shown).Boxes.Count);
    }

    [Theory]
    [InlineData("""{"text":"window","timeoutMs":0}""")]
    [InlineData("""{"text":"window","timeoutMs":60001}""")]
    [InlineData("""{"text":"window","maxResults":0}""")]
    [InlineData("""{"text":"window","maxResults":1001}""")]
    [InlineData("""{"text":"window","highlight":"yes"}""")]
    [InlineData("""{"text":null}""")]
    [InlineData("""{}""")]
    public async Task Invalid_validate_params_are_InvalidParams(string parameters)
    {
        await using var raw = await RawAsync();
        await DaemonRpcTests.SendLineAsync(raw, $$"""{"jsonrpc":"2.0","id":9,"method":"selector.validate","params":{{parameters}}}""");
        using var response = JsonDocument.Parse(await DaemonRpcTests.ReadLineAsync(raw));
        Assert.Equal(UixErrorCodes.InvalidParams, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Overlong_text_is_InvalidParams()
    {
        await using var client = await ConnectAsync();
        var text = "window[name=\"" + new string('x', ProtocolLimits.MaxSelectorLength) + "\"]";
        Assert.Equal(UixErrorCodes.InvalidParams,
            (await Assert.ThrowsAsync<UixRpcException>(() => client.SelectorParseAsync(text, Ct))).Code);
        Assert.Equal(UixErrorCodes.InvalidParams,
            (await Assert.ThrowsAsync<UixRpcException>(() => client.SelectorValidateAsync(new SelectorValidateParams { Text = text }, Ct))).Code);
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
            new UixClientOptions { ClientName = "selector-test", PipeName = _pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) },
            Ct);
}
