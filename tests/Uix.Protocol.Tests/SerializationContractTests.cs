using System.Text.Json;
using Uix.Protocol.Dtos;

namespace Uix.Protocol.Tests;

public class SerializationContractTests
{
    private static string Json<T>(T value) => JsonSerializer.Serialize(value, UixJson.Options);

    private static T Parse<T>(string json) => JsonSerializer.Deserialize<T>(json, UixJson.Options)!;

    [Fact]
    public void NodeSummary_uses_camelCase_short_keys_and_rect_object()
    {
        var node = new NodeSummary
        {
            ElementId = "e:1",
            Tech = "uia",
            Role = "button",
            Name = "OK",
            AutomationId = "OkButton",
            ClassName = "Button",
            FrameworkId = "WPF",
            Pid = 42,
            Process = "app.exe",
            Rect = new Rect(1, 2, 3, 4),
            IsOffscreen = false,
        };

        Assert.Equal(
            """{"elementId":"e:1","tech":"uia","role":"button","name":"OK","aid":"OkButton","class":"Button","fw":"WPF","pid":42,"process":"app.exe","rect":{"x":1,"y":2,"width":3,"height":4},"isOffscreen":false}""",
            Json(node));
    }

    [Fact]
    public void Absent_optional_fields_are_omitted()
    {
        var node = new NodeSummary { ElementId = "e:2", Tech = "uia", Role = "pane", Pid = 7, IsOffscreen = true };
        Assert.Equal("""{"elementId":"e:2","tech":"uia","role":"pane","pid":7,"isOffscreen":true}""", Json(node));
    }

    [Fact]
    public void Enums_are_camelCase_strings_and_integers_are_rejected()
    {
        Assert.Equal("""{"reason":"user"}""", Json(new PickerCancelledNotification { Reason = PickerCancelReason.User }));
        Assert.Equal(PickerCancelReason.Shutdown, Parse<PickerCancelledNotification>("""{"reason":"shutdown"}""").Reason);
        Assert.Throws<JsonException>(() => Parse<PickerCancelledNotification>("""{"reason":0}"""));

        // S8: picker.paused (F2).
        Assert.Equal("""{"durationMs":3000}""", Json(new PickerPausedNotification { DurationMs = 3000 }));
        Assert.Throws<JsonException>(() => Parse<PickerPausedNotification>("""{}"""));
    }

    [Fact]
    public void Missing_required_field_is_rejected() =>
        Assert.Throws<JsonException>(() => Parse<HelloParams>("""{"client":"x"}"""));

    [Fact]
    public void Null_for_non_nullable_field_is_rejected() =>
        Assert.Throws<JsonException>(() => Parse<HelloParams>("""{"client":null,"protocolVersion":1}"""));

    [Fact]
    public void Numbers_as_strings_are_rejected() =>
        Assert.Throws<JsonException>(() => Parse<HelloParams>("""{"client":"x","protocolVersion":"1"}"""));

    [Fact]
    public void Serialized_messages_never_contain_raw_newlines()
    {
        var node = new NodeSummary { ElementId = "e:3", Tech = "uia", Role = "text", Name = "line1\nline2\r\n", Pid = 1, IsOffscreen = false };
        var json = Json(new PickerHoverNotification { Node = node });
        Assert.DoesNotContain('\n', json);
        Assert.DoesNotContain('\r', json);
        Assert.Equal("line1\nline2\r\n", Parse<PickerHoverNotification>(json).Node.Name);
    }

    [Fact]
    public void Empty_params_and_results_serialize_as_empty_objects()
    {
        Assert.Equal("{}", Json(new PickerStartParams()));
        Assert.Equal("{}", Json(EmptyResult.Instance));
    }

    [Fact]
    public void Tree_children_params_and_views_use_the_documented_shape()
    {
        Assert.Equal(
            """{"elementId":"e:1","view":"raw","offset":10,"limit":5}""",
            Json(new TreeChildrenParams { ElementId = "e:1", View = TreeView.Raw, Offset = 10, Limit = 5 }));
        Assert.Equal("""{"elementId":"e:1"}""", Json(new TreeChildrenParams { ElementId = "e:1" }));
        Assert.Equal(["control", "raw", "content"], Enum.GetValues<TreeView>().Select(v => Json(v).Trim('"')));
        Assert.Throws<JsonException>(() => Parse<TreeRootsParams>("""{"view":"weird"}"""));
        Assert.Throws<JsonException>(() => Parse<TreeRootsParams>("""{"view":"1"}"""));
        Assert.Throws<JsonException>(() => Parse<TreeRootsParams>("""{"view":1}"""));
    }

    [Fact]
    public void Property_uses_a_display_string_and_a_string_value_type()
    {
        Assert.Equal(
            """{"properties":[{"name":"Toggle.ToggleState","value":"Off","valueType":"enum"},{"name":"HelpText","valueType":"string"}],"patterns":["Toggle"]}""",
            Json(new ElementPropertiesResult
            {
                Properties =
                [
                    new Property { Name = "Toggle.ToggleState", Value = "Off", ValueType = PropertyValueType.Enum },
                    new Property { Name = "HelpText", ValueType = PropertyValueType.String },
                ],
                Patterns = ["Toggle"],
            }));
    }

    [Fact]
    public void Picked_notification_carries_node_and_ancestors()
    {
        var node = new NodeSummary { ElementId = "e:2", Tech = "uia", Role = "button", Pid = 1, IsOffscreen = false };
        var desktop = new NodeSummary { ElementId = "e:1", Tech = "uia", Role = "pane", Pid = 4, IsOffscreen = false };
        var json = Json(new PickerPickedNotification { Node = node, Ancestors = [desktop, node] });
        Assert.StartsWith("""{"node":{"elementId":"e:2",""", json);
        Assert.Contains(""","ancestors":[{"elementId":"e:1",""", json);
        Assert.Throws<JsonException>(() => Parse<PickerPickedNotification>("""{"node":{"elementId":"e:2","tech":"uia","role":"button","pid":1,"isOffscreen":false}}"""));
    }

    [Fact]
    public void From_point_params_require_both_coordinates() =>
        Assert.Throws<JsonException>(() => Parse<ElementFromPointParams>("""{"x":1}"""));

    [Fact]
    public void Selector_parse_result_and_diagnostic_shape()
    {
        Assert.Equal(
            """{"ok":false,"diagnostics":[{"severity":"error","code":"SyntaxError","message":"m","start":7,"end":8}]}""",
            Json(new SelectorParseResult
            {
                Ok = false,
                Diagnostics = [new Diagnostic { Severity = DiagnosticSeverity.Error, Code = "SyntaxError", Message = "m", Start = 7, End = 8 }],
            }));
        Assert.Equal("""{"ok":true,"canonical":"window","diagnostics":[]}""", Json(new SelectorParseResult { Ok = true, Canonical = "window", Diagnostics = [] }));
        Assert.Equal(["error", "warning"], Enum.GetValues<DiagnosticSeverity>().Select(v => Json(v).Trim('"')));
    }

    [Fact]
    public void Selector_validate_params_and_result_shape()
    {
        Assert.Equal("""{"text":"window"}""", Json(new SelectorValidateParams { Text = "window" }));
        Assert.Equal(
            """{"text":"w","timeoutMs":100,"maxResults":5,"highlight":true}""",
            Json(new SelectorValidateParams { Text = "w", TimeoutMs = 100, MaxResults = 5, Highlight = true }));
        Assert.Throws<JsonException>(() => Parse<SelectorValidateParams>("""{"timeoutMs":100}"""));

        var node = new NodeSummary { ElementId = "e:9", Tech = "uia", Role = "button", Pid = 1, IsOffscreen = false };
        Assert.Equal(
            """{"count":3,"truncated":true,"durationMs":12,"segments":[{"index":0,"text":"window","candidates":1}]""" +
            ""","matches":[{"elementId":"e:9","tech":"uia","role":"button","pid":1,"isOffscreen":false}],"diagnostics":[],"highlightId":"h:1"}""",
            Json(new SelectorValidateResult
            {
                Count = 3,
                Truncated = true,
                DurationMs = 12,
                Segments = [new SegmentResult { Index = 0, Text = "window", Candidates = 1 }],
                Matches = [node],
                Diagnostics = [],
                HighlightId = "h:1",
            }));
    }

    [Fact]
    public void Selector_syntax_error_data_shape()
    {
        // The default encoder escapes ' and > (', >): equivalent JSON, so compare the parsed values.
        using var doc = JsonDocument.Parse(Json(new SelectorSyntaxErrorData { Start = 7, End = 8, Expected = ["'>'", "'>>'"] }));
        Assert.Equal(["start", "end", "expected"], doc.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal(7, doc.RootElement.GetProperty("start").GetInt32());
        Assert.Equal(["'>'", "'>>'"], doc.RootElement.GetProperty("expected").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void Highlight_dtos_use_optional_fields_instead_of_unions()
    {
        Assert.Equal(
            """{"targets":[{"elementId":"e:1"},{"rect":{"x":1,"y":2,"width":3,"height":4}}],"color":"#FF0000","label":"L","durationMs":500}""",
            Json(new HighlightShowParams
            {
                Targets = [new HighlightTarget { ElementId = "e:1" }, new HighlightTarget { Rect = new Rect(1, 2, 3, 4) }],
                Color = "#FF0000",
                Label = "L",
                DurationMs = 500,
            }));
        Assert.Equal("""{"highlightId":"h:2"}""", Json(new HighlightShowResult { HighlightId = "h:2" }));
        Assert.Equal("{}", Json(new HighlightClearParams()));
        Assert.Throws<JsonException>(() => Parse<HighlightShowParams>("""{"color":"#FF0000"}"""));
    }

    [Fact]
    public void Selector_model_shape_and_filter_op_names()
    {
        var model = new SelectorModel
        {
            Segments =
            [
                new ModelSegment
                {
                    ElementId = "e:2", Included = true, Tech = "uia", Role = "window",
                    Attributes = [new ModelAttribute { Key = "aid", Op = FilterOp.Eq, Value = "Main", Included = true, CaseInsensitive = false }],
                },
                new ModelSegment
                {
                    ElementId = "e:9", Included = false, Tech = "uia", Role = "button", Nth = 2,
                    Attributes = [new ModelAttribute { Key = "aid", Op = FilterOp.Regex, Value = "x", Included = false, CaseInsensitive = true, Volatile = true }],
                },
            ],
        };
        Assert.Equal(
            """{"segments":[{"elementId":"e:2","included":true,"tech":"uia","role":"window","attributes":[{"key":"aid","op":"eq","value":"Main","included":true,"caseInsensitive":false}]},""" +
            """{"elementId":"e:9","included":false,"tech":"uia","role":"button","nth":2,"attributes":[{"key":"aid","op":"regex","value":"x","included":false,"caseInsensitive":true,"volatile":true}]}]}""",
            Json(model));
        Assert.Equal(["eq", "ne", "regex", "contains", "prefix", "suffix", "fuzzy", "exists"], Enum.GetValues<FilterOp>().Select(v => Json(v).Trim('"')));
        Assert.Throws<JsonException>(() => Parse<ModelAttribute>("""{"key":"aid","op":"equals","value":"x","included":true,"caseInsensitive":false}"""));
        Assert.Throws<JsonException>(() => Parse<ModelSegment>("""{"included":true,"tech":"uia","role":"window","attributes":[]}"""));
    }

    [Fact]
    public void Spatial_anchor_shapes_are_additive()
    {
        // S12a (SPEC-PHASE2 §5.2/§6): absent anchors are not written, so v1 results keep their shape.
        Assert.Equal(["rightOf", "leftOf", "above", "below", "near"], Enum.GetValues<SpatialRelation>().Select(v => Json(v).Trim('"')));
        Assert.Equal("""{"index":0,"text":"button","candidates":3}""", Json(new SegmentResult { Index = 0, Text = "button", Candidates = 3 }));
        Assert.Equal("""{"index":1,"text":"edit:right-of(text)","candidates":1,"anchors":[{"index":0,"text":"text","candidates":2}]}""",
            Json(new SegmentResult { Index = 1, Text = "edit:right-of(text)", Candidates = 1, Anchors = [new AnchorResult { Index = 0, Text = "text", Candidates = 2 }] }));
        Assert.Equal("""{"relation":"near","selector":"text","maxDistance":40,"included":true,"elementId":"e:7"}""",
            Json(new ModelAnchor { Relation = SpatialRelation.Near, Selector = "text", MaxDistance = 40, Included = true, ElementId = "e:7" }));
        Assert.Equal("""{"elementId":"e:2","included":true,"tech":"uia","role":"edit","attributes":[]}""",
            Json(new ModelSegment { ElementId = "e:2", Included = true, Tech = "uia", Role = "edit", Attributes = [] }));
        Assert.Equal("""{"elementId":"e:1","anchorElementId":"e:2"}""", Json(new SelectorAnchorParams { ElementId = "e:1", AnchorElementId = "e:2" }));
        Assert.Throws<JsonException>(() => Parse<ModelAnchor>("""{"relation":"under","selector":"x","included":true}"""));
    }

    [Fact]
    public void Fuzzy_attribute_carries_an_optional_threshold()
    {
        // S11 (SPEC-PHASE2 §5.2): additive; absent threshold = 0.8 and is not written.
        Assert.Equal("""{"key":"name","op":"fuzzy","value":"Speichern","included":true,"caseInsensitive":true,"threshold":0.75}""",
            Json(new ModelAttribute { Key = "name", Op = FilterOp.Fuzzy, Value = "Speichern", Included = true, CaseInsensitive = true, Threshold = 0.75 }));
        Assert.Equal("""{"key":"name","op":"fuzzy","value":"x","included":false,"caseInsensitive":false}""",
            Json(new ModelAttribute { Key = "name", Op = FilterOp.Fuzzy, Value = "x", Included = false, CaseInsensitive = false }));
        var parsed = Parse<ModelAttribute>("""{"key":"name","op":"fuzzy","value":"x","included":true,"caseInsensitive":false,"threshold":1}""");
        Assert.Equal((FilterOp.Fuzzy, (double?)1.0), (parsed.Op, parsed.Threshold));
    }

    [Fact]
    public void Generate_model_build_and_picked_shapes()
    {
        var model = new SelectorModel { Segments = [] };
        Assert.Equal("""{"elementId":"e:1"}""", Json(new SelectorGenerateParams { ElementId = "e:1" }));
        Assert.Equal("""{"text":"window","unique":true,"alternatives":[],"model":{"segments":[]}}""",
            Json(new SelectorGenerateResult { Text = "window", Unique = true, Alternatives = [], Model = model }));
        Assert.Equal("""{"elementId":"e:1"}""", Json(new SelectorModelParams { ElementId = "e:1" }));
        Assert.Equal("""{"model":{"segments":[]},"diagnostics":[]}""", Json(new SelectorModelResult { Model = model, Diagnostics = [] }));
        Assert.Equal("""{"text":"","diagnostics":[]}""", Json(new SelectorBuildResult { Text = "", Diagnostics = [] }));

        var node = new NodeSummary { ElementId = "e:2", Tech = "uia", Role = "button", Pid = 1, IsOffscreen = false };
        Assert.EndsWith(""","ancestors":[],"selector":"window","unique":true,"model":{"segments":[]}}""",
            Json(new PickerPickedNotification { Node = node, Ancestors = [], Selector = "window", Unique = true, Model = model }));
        Assert.EndsWith(""","ancestors":[]}""", Json(new PickerPickedNotification { Node = node, Ancestors = [] }));
    }

    [Fact]
    public void Method_names_of_S3()
    {
        Assert.Equal("selector.parse", UixMethods.SelectorParse);
        Assert.Equal("selector.validate", UixMethods.SelectorValidate);
        Assert.Equal("highlight.show", UixMethods.HighlightShow);
        Assert.Equal("highlight.clear", UixMethods.HighlightClear);
    }

    [Fact]
    public void Screenshot_dtos_use_the_documented_shape()
    {
        Assert.Equal("element.screenshot", UixMethods.ElementScreenshot);
        Assert.Equal(-32008, UixErrorCodes.NotCapturable);
        Assert.Equal("""{"elementId":"e:7","padding":4,"maxDimension":512}""",
            Json(new ElementScreenshotParams { ElementId = "e:7", Padding = 4, MaxDimension = 512 }));
        Assert.Equal("""{"rect":{"x":-10,"y":2,"width":3,"height":4}}""", Json(new ElementScreenshotParams { Rect = new Rect(-10, 2, 3, 4) }));
        Assert.Equal(
            """{"mimeType":"image/png","data":"iVBORw==","width":3,"height":4,"rect":{"x":1,"y":2,"width":6,"height":8},"scale":0.5,"occluded":true}""",
            Json(new ElementScreenshotResult
            {
                MimeType = "image/png",
                Data = "iVBORw==",
                Width = 3,
                Height = 4,
                Rect = new Rect(1, 2, 6, 8),
                Scale = 0.5,
                Occluded = true,
            }));
        Assert.DoesNotContain("occluded", Json(new ElementScreenshotResult
        {
            MimeType = "image/png", Data = "", Width = 1, Height = 1, Rect = new Rect(0, 0, 1, 1), Scale = 1,
        }));
        Assert.Throws<JsonException>(() => Parse<ElementScreenshotParams>("""{"padding":"4"}"""));
    }

    [Fact]
    public void Shared_options_are_frozen() =>
        Assert.True(UixJson.Options.IsReadOnly);

    [Fact]
    public void Pipe_name_contains_protocol_version_and_session() =>
        Assert.Equal("uix.v1.5", ProtocolInfo.GetPipeName(5));
}
