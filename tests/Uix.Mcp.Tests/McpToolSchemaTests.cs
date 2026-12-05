using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Uix.Client;
using Uix.Protocol;
using Uix.Protocol.Schema;
using Uix.Tests.Shared;

namespace Uix.Mcp.Tests;

/// <summary>
/// SPEC §7.2 / DoD 1.5: the tool schemas come from the protocol export. Each <c>inputSchema</c> is exactly
/// <see cref="ProtocolSchema.BuildInputSchema"/> of the method's params DTO plus documentation (description, default,
/// minimum, maximum) and <c>additionalProperties: false</c> – no hand-written shapes.
/// </summary>
public sealed class McpToolSchemaTests
{
    /// <summary>Tool → protocol method (SPEC §7.2); <c>uix_pick</c> wraps <c>picker.start</c> with its own MCP-only params.</summary>
    private static readonly Dictionary<string, string> MethodOf = new()
    {
        ["uix_tree_roots"] = UixMethods.TreeRoots,
        ["uix_tree_children"] = UixMethods.TreeChildren,
        ["uix_tree_ancestors"] = UixMethods.TreeAncestors,
        ["uix_element_properties"] = UixMethods.ElementProperties,
        ["uix_element_from_point"] = UixMethods.ElementFromPoint,
        ["uix_element_screenshot"] = UixMethods.ElementScreenshot,
        ["uix_selector_validate"] = UixMethods.SelectorValidate,
        ["uix_selector_generate"] = UixMethods.SelectorGenerate,
        ["uix_selector_build"] = UixMethods.SelectorBuild,
        ["uix_highlight"] = UixMethods.HighlightShow,
        ["uix_highlight_clear"] = UixMethods.HighlightClear,
        ["uix_page_snapshot"] = UixMethods.PageSnapshot,
        ["uix_annotated_screenshot"] = UixMethods.PageAnnotatedScreenshot,
    };

    /// <summary>The opt-in action tools (SPEC-PHASE4 §9): their schemas lack <c>processScope</c>, which uix mcp sets itself.</summary>
    private static readonly Dictionary<string, string> ActionMethodOf = new()
    {
        ["uix_click"] = UixMethods.ActionClick,
        ["uix_type"] = UixMethods.ActionType,
        ["uix_send_keys"] = UixMethods.ActionSendKeys,
        ["uix_invoke"] = UixMethods.ActionInvoke,
        ["uix_select"] = UixMethods.ActionSelect,
        ["uix_focus"] = UixMethods.ActionFocus,
    };

    private static readonly string[] DocumentationKeys = ["description", "default", "minimum", "maximum"];

    private readonly UixToolset _tools = new(
        new DaemonGateway(new UixClientOptions { AutoStart = false }, new McpLog(TextWriter.Null)), new McpLog(TextWriter.Null),
        actionProcesses: ["app.exe"]);

    private readonly UixToolset _readOnly = new(
        new DaemonGateway(new UixClientOptions { AutoStart = false }, new McpLog(TextWriter.Null)), new McpLog(TextWriter.Null));

    [Fact]
    public void Every_tool_uses_the_params_DTO_of_its_protocol_method()
    {
        Assert.Equal(MethodOf.Keys.Append("uix_pick").Order(), _readOnly.ParamsTypes.Keys.Order());
        Assert.Equal(MethodOf.Keys.Concat(ActionMethodOf.Keys).Append("uix_pick").Order(), _tools.ParamsTypes.Keys.Order());
        foreach (var (tool, method) in MethodOf.Concat(ActionMethodOf))
        {
            Assert.Equal(ProtocolMethods.Methods.Single(m => m.Name == method).ParamsType, _tools.ParamsTypes[tool]);
        }

        Assert.Equal(typeof(PickToolParams), _tools.ParamsTypes["uix_pick"]);
    }

    [Fact]
    public void Input_schemas_are_the_exported_schemas_plus_documentation()
    {
        foreach (var tool in _tools.Tools)
        {
            var schema = JsonNode.Parse(tool.InputSchema.GetRawText())!.AsObject();
            Assert.False(schema["additionalProperties"]!.GetValue<bool>(), tool.Name);
            var properties = schema["properties"]!.AsObject();
            foreach (var (name, property) in properties)
            {
                Assert.False(string.IsNullOrWhiteSpace(property!["description"]?.GetValue<string>()), $"{tool.Name}.{name} has no description");
            }

            var stripped = (JsonObject)schema.DeepClone();
            stripped.Remove("additionalProperties");
            foreach (var (_, property) in stripped["properties"]!.AsObject())
            {
                foreach (var key in DocumentationKeys)
                {
                    property!.AsObject().Remove(key);
                }
            }

            var exported = ProtocolSchema.BuildInputSchema(_tools.ParamsTypes[tool.Name]);
            if (ActionMethodOf.ContainsKey(tool.Name))
            {
                Assert.True(exported["properties"]!.AsObject().Remove("processScope"), tool.Name);
            }

            Assert.True(JsonNode.DeepEquals(exported, stripped), $"{tool.Name}: {stripped.ToJsonString()} != {exported.ToJsonString()}");
        }
    }

    [Fact]
    public void Input_schemas_are_self_contained_and_acceptable_for_claude_code()
    {
        var name = new Regex("^[A-Za-z0-9_.-]{1,64}$");
        foreach (var tool in _tools.Tools)
        {
            Assert.Matches(name, tool.Name);
            var text = tool.InputSchema.GetRawText();
            Assert.DoesNotContain("$ref", text);
            Assert.DoesNotContain("$defs", text);
            var schema = JsonNode.Parse(text)!.AsObject();
            Assert.Equal("object", schema["type"]!.GetValue<string>());
            Assert.Null(schema["anyOf"]); // root-level combinators would be flattened by the host
            foreach (var (property, _) in schema["properties"]!.AsObject())
            {
                Assert.Matches(name, property);
            }
        }
    }

    [Fact]
    public void Defaults_and_ranges_document_the_mcp_limits()
    {
        var children = Property("uix_tree_children", "limit");
        Assert.Equal(McpLimits.DefaultChildren, children["default"]!.GetValue<int>());
        Assert.Equal(McpLimits.MaxChildren, children["maximum"]!.GetValue<int>());
        var matches = Property("uix_selector_validate", "maxResults");
        Assert.Equal(McpLimits.DefaultMatches, matches["default"]!.GetValue<int>());
        Assert.Equal(McpLimits.MaxMatches, matches["maximum"]!.GetValue<int>());
        Assert.Equal(McpLimits.DefaultPickTimeoutMs, Property("uix_pick", "timeoutMs")["default"]!.GetValue<int>());
        Assert.True(McpLimits.MaxChildren <= ProtocolLimits.MaxChildrenLimit);
        Assert.True(McpLimits.MaxMatches <= ProtocolLimits.MaxValidateMaxResults);
    }

    [Fact]
    public void Mcp_project_references_only_the_client()
    {
        var references = typeof(McpHost).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToArray();
        foreach (var forbidden in new[] { "Uix.Core", "Uix.Driver.Uia", "Uix.Daemon", "Uix.Platform.Windows" })
        {
            Assert.DoesNotContain(forbidden, references);
        }

        var project = XDocument.Load(Path.Combine(RepoPaths.Root, "src", "Uix.Mcp", "Uix.Mcp.csproj"));
        Assert.Equal(["Uix.Client"], project.Descendants("ProjectReference").Select(r => Path.GetFileNameWithoutExtension((string)r.Attribute("Include")!)));
    }

    private JsonObject Property(string tool, string name) =>
        JsonNode.Parse(_tools.Tools.Single(t => t.Name == tool).InputSchema.GetRawText())!["properties"]![name]!.AsObject();
}
