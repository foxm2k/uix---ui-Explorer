using System.Text.Json.Nodes;
using Uix.Tests.Shared;
using Uix.Tests.Shared.Mcp;

namespace Uix.Cli.Tests;

/// <summary>
/// AK-X1 over MCP (S18): the real <c>uix.exe mcp</c> on stdio, the real daemon (auto-started) and real foreign drivers –
/// MSAA/IAccessible2 against the MSAA TestApp, the Java Access Bridge against the Swing TestApp (skipped without a JDK).
/// Cross-tech selectors with <c>tech::</c>, <c>attr.*</c> and <c>[key]</c>, the generator, the strict hit test with
/// <c>tech</c>, the stitched path, <c>also:</c> at the attach point and the driver status in <c>uix_tree_roots</c>.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class McpMultiTechDesktopTests : IDisposable
{
    private const string MsaaWindow = "window[name=\"Uix MSAA TestApp\"]";

    public McpMultiTechDesktopTests() => CliDesktopTests.StopDaemon();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => CliDesktopTests.StopDaemon();

    [Fact]
    public async Task Agent_uses_cross_tech_selectors_into_msaa()
    {
        using var app = TestAppSession.Launch(TestAppKind.Msaa);
        await using var mcp = McpProcess.Start();
        var client = mcp.Client;
        await client.InitializeAsync(Ct);

        var roots = await client.CallToolAsync("uix_tree_roots", ct: Ct);
        Assert.False(roots.IsError, roots.Text);
        Assert.Contains("Drivers: uia ready", roots.Text, StringComparison.Ordinal);
        Assert.Contains("msaa ready", roots.Text, StringComparison.Ordinal);

        // tech:: switch with a child id: one match, shown with its tech in front of the role.
        var found = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = MsaaWindow + " >> msaa::list-item[childid=\"2\"]" }, ct: Ct);
        Assert.False(found.IsError, found.Text);
        Assert.StartsWith("1 match in", found.Text, StringComparison.Ordinal);
        var item = found.Structured!.Value.GetProperty("matches")[0];
        var itemId = item.GetProperty("elementId").GetString()!;
        Assert.Contains($"{itemId} msaa:list-item \"Rechnung 2024\"", found.Text, StringComparison.Ordinal);
        Assert.Equal(app.ProcessId, item.GetProperty("pid").GetInt32());

        // attr.* (IA2 object attributes) and the presence filter [key].
        var withId = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = MsaaWindow + " > msaa::push-button[attr.id=\"save\"]" }, ct: Ct);
        Assert.StartsWith("1 match in", withId.Text, StringComparison.Ordinal);
        Assert.Contains("msaa:push-button \"Speichern\"", withId.Text, StringComparison.Ordinal);
        var present = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = MsaaWindow + " >> msaa::*[attr.data-testid]" }, ct: Ct);
        Assert.False(present.IsError, present.Text);
        Assert.DoesNotContain("0 matches", present.Text, StringComparison.Ordinal);

        // Without a prefix it is UIA (invariant 12): there is no UIA role push-button.
        var uia = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = MsaaWindow + " >> push-button" }, ct: Ct);
        Assert.StartsWith("0 matches", uia.Text, StringComparison.Ordinal);

        // The generator switches tech once and stays unique.
        var generated = await client.CallToolAsync("uix_selector_generate", new JsonObject { ["elementId"] = itemId }, ct: Ct);
        Assert.False(generated.IsError, generated.Text);
        Assert.Contains("(unique, validated)", generated.Text, StringComparison.Ordinal);
        var selector = generated.Structured!.Value.GetProperty("text").GetString()!;
        Assert.Contains(" msaa::", selector, StringComparison.Ordinal);
        Assert.Equal(["uia", "msaa"], generated.Structured!.Value.GetProperty("model").GetProperty("segments").EnumerateArray()
            .Select(s => s.GetProperty("tech").GetString()!).Distinct().ToArray());
        var check = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = selector }, ct: Ct);
        Assert.Equal(itemId, check.Structured!.Value.GetProperty("matches")[0].GetProperty("elementId").GetString());

        // Path across the boundary; the attach point lists msaa as alternate tech (also:msaa).
        var path = await client.CallToolAsync("uix_tree_ancestors", new JsonObject { ["elementId"] = itemId }, ct: Ct);
        Assert.False(path.IsError, path.Text);
        var nodes = path.Structured!.Value.GetProperty("nodes").EnumerateArray().ToArray();
        Assert.Equal("msaa", nodes[^1].GetProperty("tech").GetString());
        var window = nodes.First(n => n.GetProperty("tech").GetString() == "uia" && n.GetProperty("role").GetString() == "window");
        Assert.Contains("msaa", window.GetProperty("alternateTechs").EnumerateArray().Select(t => t.GetString()));

        // Strict hit test with tech: the MSAA element at the centre of the item; without tech UIA stays the default.
        var rect = item.GetProperty("rect");
        var (x, y) = (rect.GetProperty("x").GetInt32() + (rect.GetProperty("width").GetInt32() / 2), rect.GetProperty("y").GetInt32() + (rect.GetProperty("height").GetInt32() / 2));
        if (Uix.Platform.Windows.WindowProbe.ProcessIdAt(x, y) == app.ProcessId)
        {
            var atMsaa = await client.CallToolAsync("uix_element_from_point", new JsonObject { ["x"] = x, ["y"] = y, ["tech"] = "msaa" }, ct: Ct);
            Assert.False(atMsaa.IsError, atMsaa.Text);
            Assert.Contains($"{itemId} msaa:list-item", atMsaa.Text, StringComparison.Ordinal);
            var atUia = await client.CallToolAsync("uix_element_from_point", new JsonObject { ["x"] = x, ["y"] = y }, ct: Ct);
            Assert.Equal("uia", atUia.Structured!.Value.GetProperty("node").GetProperty("tech").GetString());
        }

        var unknown = await client.CallToolAsync("uix_element_from_point", new JsonObject { ["x"] = x, ["y"] = y, ["tech"] = "nope" }, ct: Ct);
        Assert.True(unknown.IsError);
        Assert.Contains("UnsupportedTech", unknown.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Agent_uses_cross_tech_selectors_into_java()
    {
        SwingTestApp.SkipUnlessAvailable();
        using var app = SwingTestApp.Launch();
        await using var mcp = McpProcess.Start();
        var client = mcp.Client;
        await client.InitializeAsync(Ct);

        var found = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = app.Selector + " >> java::push-button[name=\"Tief\"]" }, ct: Ct);
        Assert.False(found.IsError, found.Text);
        Assert.StartsWith("1 match in", found.Text, StringComparison.Ordinal);
        var id = found.Structured!.Value.GetProperty("matches")[0].GetProperty("elementId").GetString()!;
        Assert.Contains($"{id} java:push-button \"Tief\"", found.Text, StringComparison.Ordinal);

        var labelled = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = app.Selector + " >> java::text[vname=\"Ort:\"]" }, ct: Ct);
        Assert.StartsWith("1 match in", labelled.Text, StringComparison.Ordinal);

        var generated = await client.CallToolAsync("uix_selector_generate", new JsonObject { ["elementId"] = id }, ct: Ct);
        Assert.Contains("(unique, validated)", generated.Text, StringComparison.Ordinal);
        Assert.Contains(" java::", generated.Structured!.Value.GetProperty("text").GetString(), StringComparison.Ordinal);

        var properties = await client.CallToolAsync("uix_element_properties", new JsonObject { ["elementId"] = id }, ct: Ct);
        Assert.False(properties.IsError, properties.Text);
        Assert.Contains("JavaVersion", properties.Text, StringComparison.Ordinal);

        var roots = await client.CallToolAsync("uix_tree_roots", ct: Ct);
        Assert.Contains("java ready", roots.Text, StringComparison.Ordinal);
    }
}
