using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Uix.Protocol.Schema;

namespace Uix.Protocol.Tests;

/// <summary>
/// The exported schema (protocol/schema/*.json) and the generated TypeScript (src/inspector-web/src/generated/protocol.ts)
/// are checked in; these tests fail when a DTO changed without running <c>dotnet run --project tools/SchemaExport</c>.
/// </summary>
public partial class SchemaExportContractTests
{
    private static readonly string Root = FindRoot();

    private const string Regenerate = "Run: dotnet run --project tools/SchemaExport";

    [Fact]
    public void Every_method_and_notification_is_registered_once()
    {
        var constants = typeof(UixMethods).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToHashSet();
        var registered = ProtocolMethods.Methods.Select(m => m.Name).Concat(ProtocolMethods.Notifications.Select(n => n.Name)).ToList();
        Assert.Equal(registered.Count, registered.Distinct().Count());
        Assert.Equal(constants.Order(), registered.Order());
    }

    [Fact]
    public void Error_codes_are_exported_in_declaration_order()
    {
        Assert.Equal(
            ["InvalidParams", "SelectorSyntax", "ElementStale", "Timeout", "AccessDenied", "PickerBusy", "NotFound", "UnsupportedTech", "NotCapturable",
             "ActionsDisabled", "ActionDenied", "NotActionable", "ActionFailed"],
            ProtocolMethods.ErrorCodes.Select(e => e.Key));
        Assert.Equal(UixErrorCodes.SelectorSyntax, ProtocolMethods.ErrorCodes.Single(e => e.Key == "SelectorSyntax").Value);
        Assert.Equal(-32008, ProtocolMethods.ErrorCodes.Single(e => e.Key == "NotCapturable").Value);
        Assert.Equal(-32012, ProtocolMethods.ErrorCodes.Single(e => e.Key == "ActionFailed").Value);
    }

    /// <summary>S9: the MCP tool input schemas are the checked-in definitions with every <c>$ref</c> resolved.</summary>
    [Fact]
    public void Input_schemas_are_the_exported_definitions_with_references_inlined()
    {
        var defs = JsonNode.Parse(ReadNormalized(ProtocolSchema.TypesFile))!["$defs"]!.AsObject();
        foreach (var method in ProtocolMethods.Methods)
        {
            var expected = Resolve(defs[method.ParamsType.Name]!, defs);
            var actual = ProtocolSchema.BuildInputSchema(method.ParamsType);
            Assert.True(JsonNode.DeepEquals(expected, actual), $"{method.Name}: {actual.ToJsonString()} != {expected.ToJsonString()}");
            Assert.DoesNotContain("$ref", actual.ToJsonString());
        }

        Assert.Throws<InvalidOperationException>(() => ProtocolSchema.BuildInputSchema(typeof(Dtos.TreeView))); // not an object
    }

    private static JsonNode Resolve(JsonNode node, JsonObject defs) => node switch
    {
        JsonObject obj when obj["$ref"] is { } reference => Resolve(defs[reference.GetValue<string>()["#/$defs/".Length..]]!, defs),
        JsonObject obj => new JsonObject(obj.Where(p => p.Key != "title")
            .Select(p => KeyValuePair.Create(p.Key, p.Value is null ? null : Resolve(p.Value, defs)))),
        JsonArray array => new JsonArray(array.Select(i => i is null ? null : Resolve(i, defs)).ToArray()),
        _ => node.DeepClone(),
    };

    [Fact]
    public void Checked_in_schema_files_are_up_to_date()
    {
        Assert.True(ReadNormalized(ProtocolSchema.TypesFile) == ProtocolSchema.Format(ProtocolSchema.BuildTypes()), $"{ProtocolSchema.TypesFile} is out of date. {Regenerate}");
        Assert.True(ReadNormalized(ProtocolSchema.MethodsFile) == ProtocolSchema.Format(ProtocolSchema.BuildMethods()), $"{ProtocolSchema.MethodsFile} is out of date. {Regenerate}");
    }

    [Fact]
    public void Generated_typescript_matches_the_schema()
    {
        var expected = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            ReadNormalized(ProtocolSchema.TypesFile) + ReadNormalized(ProtocolSchema.MethodsFile))));
        var ts = ReadNormalized("src/inspector-web/src/generated/protocol.ts");
        var match = HashLine().Match(ts);
        Assert.True(match.Success, "protocol.ts has no schema-sha256 header.");
        Assert.True(match.Groups[1].Value == expected, $"protocol.ts was generated from another schema. {Regenerate}");

        foreach (var method in ProtocolMethods.Methods)
        {
            Assert.Contains($"'{method.Name}': {{ params: {method.ParamsType.Name}; result: {method.ResultType.Name} }};", ts);
        }

        foreach (var (name, code) in ProtocolMethods.ErrorCodes)
        {
            Assert.Contains($"  {name}: {code},", ts);
        }
    }

    [Fact]
    public void Export_is_deterministic() =>
        Assert.Equal(ProtocolSchema.Format(ProtocolSchema.BuildTypes()), ProtocolSchema.Format(ProtocolSchema.BuildTypes()));

    /// <summary>SPEC §6.2: flat DTOs. The only union in the schema is "type or null" for optional fields.</summary>
    [Fact]
    public void Schema_follows_the_flat_dto_rules()
    {
        var types = ProtocolSchema.BuildTypes();
        var defs = types["$defs"]!.AsObject();
        foreach (var item in Descendants(types))
        {
            if (item is not JsonObject obj)
            {
                continue;
            }

            Assert.False(obj.ContainsKey("oneOf"), "oneOf is not allowed");
            Assert.False(obj.ContainsKey("allOf"), "allOf is not allowed");
            if (obj["anyOf"] is JsonArray anyOf)
            {
                Assert.Equal(2, anyOf.Count);
                Assert.Equal("null", anyOf[1]!["type"]!.GetValue<string>());
            }

            if (obj["$ref"] is JsonValue reference)
            {
                var target = reference.GetValue<string>();
                Assert.StartsWith("#/$defs/", target);
                Assert.True(defs.ContainsKey(target["#/$defs/".Length..]), $"dangling {target}");
            }

            if (obj["enum"] is JsonArray values)
            {
                Assert.All(values, v => Assert.Equal(System.Text.Json.JsonValueKind.String, v!.GetValueKind()));
            }
        }

        var node = defs["NodeSummary"]!;
        Assert.Equal(["elementId", "tech", "role", "pid", "isOffscreen"], node["required"]!.AsArray().Select(r => r!.GetValue<string>()));
        Assert.Equal("#/$defs/Rect", node["properties"]!["rect"]!["anyOf"]![0]!["$ref"]!.GetValue<string>());
        Assert.True(node["properties"]!.AsObject().ContainsKey("aid"));
        Assert.Equal(["control", "raw", "content"], defs["TreeView"]!["enum"]!.AsArray().Select(v => v!.GetValue<string>()));
    }

    private static IEnumerable<JsonNode> Descendants(JsonNode node)
    {
        yield return node;
        var children = node switch
        {
            JsonObject obj => obj.Select(p => p.Value),
            JsonArray array => array.AsEnumerable(),
            _ => [],
        };
        foreach (var child in children.OfType<JsonNode>())
        {
            foreach (var descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    private static string ReadNormalized(string relative) =>
        File.ReadAllText(Path.Combine(Root, relative)).ReplaceLineEndings("\n");

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Uix.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root (Uix.slnx) not found.");
    }

    [GeneratedRegex(@"^// schema-sha256: ([0-9a-f]{64})$", RegexOptions.Multiline)]
    private static partial Regex HashLine();
}
