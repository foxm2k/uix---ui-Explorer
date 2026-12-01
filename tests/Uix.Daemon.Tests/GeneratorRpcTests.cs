using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using Uix.Client;
using Uix.Daemon.Tests.Fakes;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Tests;

/// <summary><c>selector.generate/model/build</c> over a real pipe against the fake tree (desktop → window → buttons).</summary>
public sealed class GeneratorRpcTests : IAsyncDisposable
{
    private const string Anchor = "window[aid=\"FakeWindow\", process=\"fake.exe\"]";

    private readonly string _pipe = $"uix.test.{Guid.NewGuid():N}";
    private readonly FakeElementService _elements = new();
    private readonly DaemonServer _server;
    private readonly Task _run;

    public GeneratorRpcTests()
    {
        _server = new DaemonServer(new DaemonServerOptions(_pipe, "9.9.9-test", ["uia"], ["generator"]), new FakePickerPlatform(), _elements);
        _run = _server.RunAsync(CancellationToken.None);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Generate_returns_text_alternatives_and_the_model()
    {
        await using var client = await ConnectAsync();
        var result = await Generate(client, "e:103");
        Assert.Equal($"{Anchor} > button[aid=\"el3\"]", result.Text);
        Assert.True(result.Unique);
        Assert.Contains($"{Anchor} > button[name=\"Element 3\"]", result.Alternatives);
        Assert.InRange(result.Alternatives.Count, 1, 3);

        Assert.Equal(["e:2", "e:103"], result.Model.Segments.Select(s => s.ElementId));
        var button = result.Model.Segments[1];
        Assert.Equal(("uia", "button", true, (int?)null), (button.Tech, button.Role, button.Included, button.Nth));
        Assert.Equal([("aid", true), ("name", false), ("process", false)], button.Attributes.Select(a => (a.Key, a.Included)));
        Assert.All(button.Attributes, a => Assert.Equal((FilterOp.Eq, false), (a.Op, a.CaseInsensitive)));
    }

    [Fact]
    public async Task Generated_selector_validates_to_exactly_the_element()
    {
        await using var client = await ConnectAsync();
        foreach (var id in new[] { "e:2", "e:100", "e:104" })
        {
            var generated = await Generate(client, id);
            var validated = await client.SelectorValidateAsync(new SelectorValidateParams { Text = generated.Text }, Ct);
            Assert.Equal(1, validated.Count);
            Assert.Equal(id, validated.Matches[0].ElementId);
        }
    }

    [Fact]
    public async Task Generate_errors_map_to_protocol_codes()
    {
        await using var client = await ConnectAsync();
        Assert.Equal(UixErrorCodes.InvalidParams, (await Assert.ThrowsAsync<UixRpcException>(() => Generate(client, FakeElementService.DesktopId))).Code);
        Assert.Equal(UixErrorCodes.ElementStale, (await Assert.ThrowsAsync<UixRpcException>(() => Generate(client, "e:999"))).Code);
        Assert.Equal(UixErrorCodes.InvalidParams, (await Assert.ThrowsAsync<UixRpcException>(() => Generate(client, "nope"))).Code);
    }

    [Fact]
    public async Task Slow_generation_ends_with_Timeout_and_the_daemon_stays_usable()
    {
        _elements.BeforeFind = (_, ct) => Task.Delay(TimeSpan.FromSeconds(30), ct);
        await using var client = await ConnectAsync();
        var sw = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<UixRpcException>(() => Generate(client, "e:101"));
        Assert.Equal(UixErrorCodes.Timeout, ex.Code);
        Assert.InRange(sw.Elapsed, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(10));

        _elements.BeforeFind = null;
        Assert.True((await Generate(client, "e:101")).Unique);
    }

    [Fact]
    public async Task Model_without_text_is_the_generated_selection()
    {
        await using var client = await ConnectAsync();
        var generated = await Generate(client, "e:101");
        var model = await client.InvokeAsync<SelectorModelResult>(UixMethods.SelectorModel, new SelectorModelParams { ElementId = "e:101" }, Ct);
        Assert.Empty(model.Diagnostics);
        Assert.Equal(Json(generated.Model), Json(model.Model));
    }

    [Fact]
    public async Task Model_with_text_relinks_the_panel()
    {
        await using var client = await ConnectAsync();
        var result = await client.InvokeAsync<SelectorModelResult>(UixMethods.SelectorModel,
            new SelectorModelParams { ElementId = "e:103", Text = ">> BUTTON[name^=\"element\" i]:nth(4)" }, Ct);
        Assert.Empty(result.Diagnostics);
        Assert.Equal([false, true], result.Model.Segments.Select(s => s.Included));
        var name = result.Model.Segments[1].Attributes.Single(a => a.Key == "name");
        Assert.Equal((FilterOp.Prefix, "element", true, true), (name.Op, name.Value, name.CaseInsensitive, name.Included));
        Assert.Equal(4, result.Model.Segments[1].Nth);

        var built = await Build(client, result.Model);
        Assert.Equal(">> button[name^=\"element\" i]:nth(4)", built.Text);
    }

    [Fact]
    public async Task Fuzzy_filters_relink_with_their_threshold_and_build_back()
    {
        await using var client = await ConnectAsync();
        var result = await client.InvokeAsync<SelectorModelResult>(UixMethods.SelectorModel,
            new SelectorModelParams { ElementId = "e:103", Text = ">> button[name~=\"elemnt 3\" 0.75 i]" }, Ct);
        Assert.Empty(result.Diagnostics);
        var name = result.Model.Segments[1].Attributes.Single(a => a.Key == "name");
        Assert.Equal((FilterOp.Fuzzy, "elemnt 3", true, true, (double?)0.75), (name.Op, name.Value, name.CaseInsensitive, name.Included, name.Threshold));
        Assert.Equal(">> button[name~=\"elemnt 3\" 0.75 i]", (await Build(client, result.Model)).Text);

        // Default threshold: absent in the model and in the text.
        var plain = await client.InvokeAsync<SelectorModelResult>(UixMethods.SelectorModel,
            new SelectorModelParams { ElementId = "e:103", Text = ">> button[name~=\"Element 3\" 0.8]" }, Ct);
        Assert.Null(plain.Model.Segments[1].Attributes.Single(a => a.Key == "name").Threshold);

        // A threshold left over after switching to another operator is ignored.
        var switched = Change(result.Model, 1, a => a.Key == "name" ? a with { Op = FilterOp.Eq, Value = "Element 3" } : a);
        Assert.Equal(">> button[name=\"Element 3\" i]", (await Build(client, switched)).Text);
        var other = Change(result.Model, 1, a => a.Key == "name" ? a with { Threshold = 0.5 } : a);
        Assert.Equal(">> button[name~=\"elemnt 3\" 0.5 i]", (await Build(client, other)).Text);
    }

    [Fact]
    public async Task Anchor_returns_the_relation_and_a_unique_anchor_selector()
    {
        await using var client = await ConnectAsync();
        var result = await client.SelectorAnchorAsync(new SelectorAnchorParams { ElementId = "e:102", AnchorElementId = "e:101" }, Ct);
        Assert.Equal((SpatialRelation.Below, "button[aid=\"el1\"]", (int?)null, true, "e:101"),
            (result.Anchor.Relation, result.Anchor.Selector, result.Anchor.MaxDistance, result.Anchor.Included, result.Anchor.ElementId));
        Assert.True(result.Unique);
        Assert.Empty(result.Diagnostics);

        var above = await client.SelectorAnchorAsync(new SelectorAnchorParams { ElementId = "e:100", AnchorElementId = "e:103", ContextElementId = "e:2" }, Ct);
        Assert.Equal(SpatialRelation.Above, above.Anchor.Relation);

        // Anchor into the model, build: the text gets the pseudo-class.
        var model = (await Generate(client, "e:102")).Model;
        var anchored = new SelectorModel
        {
            Segments = [model.Segments[0], model.Segments[1] with { Attributes = model.Segments[1].Attributes.Select(a => a with { Included = false }).ToArray(), Anchors = [result.Anchor] }],
        };
        var built = await Build(client, anchored);
        Assert.Equal($"{Anchor} > button:below(button[aid=\"el1\"])", built.Text);
        Assert.Empty(built.Diagnostics);
        Assert.Equal("e:102", (await client.SelectorValidateAsync(new SelectorValidateParams { Text = built.Text + ":nth(1)" }, Ct)).Matches[0].ElementId);
    }

    [Fact]
    public async Task Anchor_errors_map_to_protocol_codes()
    {
        await using var client = await ConnectAsync();
        var same = await Assert.ThrowsAsync<UixRpcException>(() =>
            client.SelectorAnchorAsync(new SelectorAnchorParams { ElementId = "e:102", AnchorElementId = "e:102" }, Ct));
        Assert.Equal(UixErrorCodes.InvalidParams, same.Code);
        var container = await Assert.ThrowsAsync<UixRpcException>(() =>
            client.SelectorAnchorAsync(new SelectorAnchorParams { ElementId = "e:102", AnchorElementId = "e:2" }, Ct));
        Assert.Equal(UixErrorCodes.InvalidParams, container.Code);
        var stale = await Assert.ThrowsAsync<UixRpcException>(() =>
            client.SelectorAnchorAsync(new SelectorAnchorParams { ElementId = "e:102", AnchorElementId = "e:999" }, Ct));
        Assert.Equal(UixErrorCodes.ElementStale, stale.Code);
        var badId = await Assert.ThrowsAsync<UixRpcException>(() =>
            client.SelectorAnchorAsync(new SelectorAnchorParams { ElementId = "e:102", AnchorElementId = "nope" }, Ct));
        Assert.Equal(UixErrorCodes.InvalidParams, badId.Code);
    }

    [Fact]
    public async Task Relink_takes_anchors_over_structurally_and_omits_them_otherwise()
    {
        await using var client = await ConnectAsync();
        var plain = await client.InvokeAsync<SelectorModelResult>(UixMethods.SelectorModel,
            new SelectorModelParams { ElementId = "e:103", Text = ">> button[aid=\"el3\"]" }, Ct);
        Assert.All(plain.Model.Segments, s => Assert.Null(s.Anchors));

        var result = await client.InvokeAsync<SelectorModelResult>(UixMethods.SelectorModel,
            new SelectorModelParams { ElementId = "e:103", Text = ">> button:below(button[aid=\"el9\"]):near(> button, 250):nth(1)" }, Ct);
        Assert.Empty(result.Diagnostics);
        var anchors = result.Model.Segments[1].Anchors!;
        Assert.Equal([(SpatialRelation.Below, "button[aid=\"el9\"]", (int?)null), (SpatialRelation.Near, "> button", 250)],
            anchors.Select(a => (a.Relation, a.Selector, a.MaxDistance)));
        Assert.All(anchors, a => Assert.Null(a.ElementId)); // structural: never checked against the element
        Assert.Equal(">> button:below(button[aid=\"el9\"]):near(> button, 250):nth(1)", (await Build(client, result.Model)).Text);
    }

    [Fact]
    public async Task Model_with_broken_or_foreign_text_reports_diagnostics()
    {
        await using var client = await ConnectAsync();
        var syntax = await client.InvokeAsync<SelectorModelResult>(UixMethods.SelectorModel,
            new SelectorModelParams { ElementId = "e:103", Text = "window[" }, Ct);
        Assert.Equal("SyntaxError", Assert.Single(syntax.Diagnostics).Code);
        Assert.All(syntax.Model.Segments, s => Assert.False(s.Included));

        var foreign = await client.InvokeAsync<SelectorModelResult>(UixMethods.SelectorModel,
            new SelectorModelParams { ElementId = "e:103", Text = "window >> tree >> button" }, Ct);
        Assert.Equal(["LooseMapping", "UnmappedSegment"], foreign.Diagnostics.Select(d => d.Code));
        Assert.All(foreign.Diagnostics, d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
        Assert.Equal([true, true], foreign.Model.Segments.Select(s => s.Included));

        // Semantic errors are diagnostics too (regression: an invalid regex used to fail the whole call).
        var regex = await client.InvokeAsync<SelectorModelResult>(UixMethods.SelectorModel,
            new SelectorModelParams { ElementId = "e:103", Text = "button[name=~\"(\"]" }, Ct);
        Assert.Equal("InvalidRegex", Assert.Single(regex.Diagnostics).Code);
        Assert.All(regex.Model.Segments, s => Assert.False(s.Included));

        var otherElement = await client.InvokeAsync<SelectorModelResult>(UixMethods.SelectorModel,
            new SelectorModelParams { ElementId = "e:103", Text = "window >> pane" }, Ct);
        Assert.Contains(otherElement.Diagnostics, d => d.Code == "TargetNotMapped");
    }

    [Fact]
    public async Task Build_turns_panel_toggles_into_text()
    {
        await using var client = await ConnectAsync();
        var model = (await Generate(client, "e:103")).Model;
        Assert.Equal($"{Anchor} > button[aid=\"el3\"]", (await Build(client, model)).Text);

        // Toggle on the name, switch the operator: only the model changes, the daemon writes the text.
        var withName = Change(model, 1, a => a.Key == "name" ? a with { Included = true, Op = FilterOp.Suffix, Value = " 3" } : a);
        Assert.Equal($"{Anchor} > button[aid=\"el3\", name$=\" 3\"]", (await Build(client, withName)).Text);

        // Without the window segment the selector starts with '>>'.
        var noWindow = new SelectorModel { Segments = [model.Segments[0] with { Included = false }, model.Segments[1]] };
        Assert.Equal(">> button[aid=\"el3\"]", (await Build(client, noWindow)).Text);

        var huge = Change(model, 1, a => a.Key == "name" ? a with { Included = true, Value = new string('x', 9000) } : a);
        Assert.Contains((await Build(client, huge)).Diagnostics, d => d.Code == "SelectorTooLong");

        var empty = new SelectorModel { Segments = model.Segments.Select(s => s with { Included = false }).ToArray() };
        var nothing = await Build(client, empty);
        Assert.Equal("", nothing.Text);
        Assert.Equal("EmptyModel", Assert.Single(nothing.Diagnostics).Code);
    }

    [Fact]
    public async Task Build_reports_semantic_problems_with_positions()
    {
        await using var client = await ConnectAsync();
        var model = (await Generate(client, "e:103")).Model;
        var bad = Change(model, 1, a => a.Key == "aid" ? a with { Key = "label" } : a);
        var result = await Build(client, bad);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("UnknownKey", diagnostic.Code);
        Assert.Equal("label", result.Text[diagnostic.Start..diagnostic.End]);
    }

    [Theory]
    [InlineData("""{"model":{"segments":[{"elementId":"e:2","included":true,"tech":"uia","role":"window","nth":0,"attributes":[]}]}}""")]
    [InlineData("""{"model":{"segments":[{"elementId":"e:2","included":true,"tech":"uia","role":"window","attributes":[{"key":"aid","op":"weird","value":"x","included":true,"caseInsensitive":false}]}]}}""")]
    [InlineData("""{"model":{"segments":[{"included":true,"tech":"uia","role":"window","attributes":[]}]}}""")]
    [InlineData("""{"model":{"segments":[{"elementId":"e:2","included":true,"tech":"uia","role":"window","attributes":[{"key":"aid","op":"fuzzy","value":"x","included":true,"caseInsensitive":false,"threshold":0}]}]}}""")]
    [InlineData("""{"model":{"segments":[{"elementId":"e:2","included":true,"tech":"uia","role":"window","attributes":[{"key":"aid","op":"fuzzy","value":"x","included":true,"caseInsensitive":false,"threshold":1.5}]}]}}""")]
    [InlineData("""{"model":{"segments":[{"elementId":"e:2","included":true,"tech":"uia","role":"window","attributes":[{"key":"aid","op":"fuzzy","value":"x","included":true,"caseInsensitive":false,"threshold":0.1234}]}]}}""")]
    [InlineData("""{"model":{"segments":[{"elementId":"e:2","included":true,"tech":"uia","role":"window","attributes":[],"anchors":[null]}]}}""")]
    [InlineData("""{"model":{"segments":[{"elementId":"e:2","included":true,"tech":"uia","role":"window","attributes":[],"anchors":[{"relation":"near","selector":"text","maxDistance":0,"included":true}]}]}}""")]
    [InlineData("""{"model":{"segments":[{"elementId":"e:2","included":true,"tech":"uia","role":"window","attributes":[],"anchors":[{"relation":"under","selector":"text","included":true}]}]}}""")]
    [InlineData("""{"model":{"segments":[null]}}""")]
    [InlineData("""{"model":{}}""")]
    [InlineData("""{}""")]
    public async Task Invalid_build_params_are_InvalidParams(string parameters)
    {
        await using var raw = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await raw.ConnectAsync(Ct);
        await DaemonRpcTests.SendLineAsync(raw, $$"""{"jsonrpc":"2.0","id":2,"method":"selector.build","params":{{parameters}}}""");
        using var response = JsonDocument.Parse(await DaemonRpcTests.ReadLineAsync(raw));
        Assert.Equal(UixErrorCodes.InvalidParams, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Model_wire_format_uses_string_ops_and_omits_absent_fields()
    {
        await using var raw = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await raw.ConnectAsync(Ct);
        await DaemonRpcTests.SendLineAsync(raw, """{"jsonrpc":"2.0","id":3,"method":"selector.generate","params":{"elementId":"e:100"}}""");
        using var response = JsonDocument.Parse(await DaemonRpcTests.ReadLineAsync(raw));
        var segment = response.RootElement.GetProperty("result").GetProperty("model").GetProperty("segments")[1];
        Assert.Equal("e:100", segment.GetProperty("elementId").GetString());
        Assert.False(segment.TryGetProperty("nth", out _));
        var attribute = segment.GetProperty("attributes")[0];
        Assert.Equal("eq", attribute.GetProperty("op").GetString());
        Assert.False(attribute.TryGetProperty("volatile", out _));
    }

    public async ValueTask DisposeAsync()
    {
        _server.RequestShutdown();
        await _run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static string Json<T>(T value) => JsonSerializer.Serialize(value, UixJson.Options);

    private static SelectorModel Change(SelectorModel model, int index, Func<ModelAttribute, ModelAttribute> change) => new()
    {
        Segments = model.Segments.Select((s, i) => i == index ? s with { Attributes = s.Attributes.Select(change).ToArray() } : s).ToArray(),
    };

    private static Task<SelectorGenerateResult> Generate(UixClient client, string elementId) =>
        client.InvokeAsync<SelectorGenerateResult>(UixMethods.SelectorGenerate, new SelectorGenerateParams { ElementId = elementId }, Ct);

    private static Task<SelectorBuildResult> Build(UixClient client, SelectorModel model) =>
        client.InvokeAsync<SelectorBuildResult>(UixMethods.SelectorBuild, new SelectorBuildParams { Model = model }, Ct);

    private Task<UixClient> ConnectAsync() =>
        UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "generator-test", PipeName = _pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) },
            Ct);
}
