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
    public void Shared_options_are_frozen() =>
        Assert.True(UixJson.Options.IsReadOnly);

    [Fact]
    public void Pipe_name_contains_protocol_version_and_session() =>
        Assert.Equal("uix.v1.5", ProtocolInfo.GetPipeName(5));
}
