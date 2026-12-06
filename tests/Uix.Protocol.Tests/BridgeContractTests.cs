using System.Text.Json.Nodes;
using Uix.Protocol.Bridge;
using Uix.Protocol.Schema;

namespace Uix.Protocol.Tests;

/// <summary>
/// S28: the bridge protocol between daemon and extension (SPEC-PHASE6 §5.4) is its own surface. Its schema and the generated
/// TypeScript are checked in; the client pipe and the bridge pipe share no method (invariant 24); no <c>act.*</c> in S28.
/// </summary>
public class BridgeContractTests
{
    private static readonly string Root = FindRoot();

    [Fact]
    public void Checked_in_bridge_schema_and_typescript_are_up_to_date()
    {
        var schema = ProtocolSchema.Format(ProtocolSchema.BuildBridge());
        Assert.True(Read(ProtocolSchema.BridgeFile) == schema, $"{ProtocolSchema.BridgeFile} is out of date. Run: dotnet run --project tools/SchemaExport");
        Assert.True(Read(Uix.Tools.SchemaExport.BridgeTypeScriptGenerator.OutputFile) == Uix.Tools.SchemaExport.BridgeTypeScriptGenerator.Generate(schema),
            "bridge.ts is out of date. Run: dotnet run --project tools/SchemaExport");
    }

    [Fact]
    public void Bridge_and_client_methods_are_disjoint()
    {
        var client = ProtocolMethods.Methods.Select(m => m.Name).Concat(ProtocolMethods.Notifications.Select(n => n.Name)).ToHashSet();
        var bridge = typeof(BridgeMethods).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.Equal(bridge.Count, bridge.Distinct().Count());
        Assert.DoesNotContain(bridge, client.Contains);
        Assert.DoesNotContain(bridge, m => m.StartsWith("act.", StringComparison.Ordinal));
        Assert.Equal(["tabs.list", "dom.snapshot", "dom.hitTest"], BridgeMethods.DaemonRequests);
        Assert.Equal(BridgeMethods.DaemonRequests.Order(), BridgeProtocol.Requests.Select(r => r.Name).Order());
        Assert.Equal(new[] { BridgeMethods.HostHello, BridgeMethods.ExtHello, BridgeMethods.DaemonHello, BridgeMethods.TabsChanged, BridgeMethods.Chunk }.Order(),
            BridgeProtocol.Notifications.Select(n => n.Name).Order());
    }

    [Fact]
    public void Bridge_schema_follows_the_flat_dto_rules_and_names_its_error_codes()
    {
        var bridge = ProtocolSchema.BuildBridge();
        Assert.Equal(BridgeInfo.Version, bridge["bridgeVersion"]!.GetValue<int>());
        foreach (var item in Descendants(bridge).OfType<JsonObject>())
        {
            Assert.False(item.ContainsKey("oneOf"));
            Assert.False(item.ContainsKey("allOf"));
            if (item["anyOf"] is JsonArray anyOf)
            {
                Assert.Equal(2, anyOf.Count);
                Assert.Equal("null", anyOf[1]!["type"]!.GetValue<string>());
            }
        }

        var codes = bridge["errorCodes"]!.AsObject();
        Assert.Equal(-32100, codes["TabGone"]!.GetValue<int>());
        Assert.Equal(-32103, codes["TooLarge"]!.GetValue<int>());
        Assert.True(bridge["$defs"]!.AsObject().ContainsKey("BridgeNode"));
        // Sensitive fields carry a flag, never a value field of their own.
        Assert.True(bridge["$defs"]!["BridgeNode"]!["properties"]!.AsObject().ContainsKey("sensitive"));
    }

    [Fact]
    public void Origins_and_pipe_names_follow_the_conventions()
    {
        Assert.Equal("uix.v1.3.web", BridgeInfo.PipeName("uix.v1.3"));
        Assert.Equal("chrome-extension://ojlnpanoofjepfhkkehjgkmfeggbnkbn/", BridgeInfo.OriginOf(BridgeInfo.ProductionExtensionId));
        Assert.NotEqual(BridgeInfo.ProductionExtensionId, BridgeInfo.TestExtensionId);
        Assert.True(BridgeInfo.MaxChunkBytes * 4 == BridgeInfo.MaxReassembledBytes);
        Assert.True(BridgeInfo.MaxHostToBrowserBytes == 1024 * 1024);
    }

    private static IEnumerable<JsonNode> Descendants(JsonNode node)
    {
        yield return node;
        IEnumerable<JsonNode?> children = node switch
        {
            JsonObject obj => obj.Select(p => p.Value),
            JsonArray array => array,
            _ => [],
        };
        foreach (var child in children.OfType<JsonNode>().SelectMany(Descendants))
        {
            yield return child;
        }
    }

    private static string Read(string relative) => File.ReadAllText(Path.Combine(Root, relative)).ReplaceLineEndings("\n");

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
}
