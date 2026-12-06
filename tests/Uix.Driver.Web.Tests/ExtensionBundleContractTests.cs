using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Uix.Driver.Web.Tests.Desktop;
using Uix.Protocol.Bridge;

namespace Uix.Driver.Web.Tests;

/// <summary>
/// AK-W5 / invariant 24 over the <b>built</b> extension bundles (<c>artifacts/browser-extension/prod|test</c>, built by
/// <c>dotnet build</c>): the Vitest contract test checks the sources, this one what a browser would load.
/// </summary>
public sealed partial class ExtensionBundleContractTests
{
    private static string Bundle(string variant) => Path.Combine(Paths.Root, "artifacts", "browser-extension", variant);

    private static string Scripts(string variant) =>
        string.Concat(Directory.GetFiles(Bundle(variant), "*.js").Order(StringComparer.Ordinal).Select(File.ReadAllText));

    private static JsonObject Manifest(string variant) => JsonNode.Parse(File.ReadAllText(Path.Combine(Bundle(variant), "manifest.json")))!.AsObject();

    /// <summary>Chromium's extension id: SHA-256 of the public key, first 16 bytes, each nibble as 'a'…'p'.</summary>
    private static string IdOf(string key) =>
        string.Concat(SHA256.HashData(Convert.FromBase64String(key)).Take(16).SelectMany(b => new[] { (char)('a' + (b >> 4)), (char)('a' + (b & 15)) }));

    [GeneratedRegex(@"\beval\s*\(|new\s+Function\b|chrome\.debugger\b|\.debugger\.attach|onMessageExternal|onConnectExternal|chrome\.(history|downloads|cookies|management|webRequest)\b|" +
        @"\.tabs\.(create|update|reload|remove|duplicate|discard|goBack|goForward)\b|\.windows\.(create|remove|update)\b|\bfunc\s*:")]
    private static partial Regex Forbidden();

    [Theory]
    [InlineData("prod")]
    [InlineData("test")]
    public void Bundles_use_no_forbidden_api(string variant)
    {
        var scripts = Scripts(variant);
        Assert.DoesNotMatch(Forbidden(), scripts);
        var manifest = Manifest(variant);
        foreach (var key in new[] { "externally_connectable", "web_accessible_resources", "content_scripts" })
        {
            Assert.False(manifest.ContainsKey(key), $"{variant}: {key}");
        }

        var permissions = manifest["permissions"]!.AsArray().Select(p => (string)p!).ToArray();
        Assert.Equal(["alarms", "nativeMessaging", "scripting", "storage", "tabs", "webNavigation"], permissions.Order(StringComparer.Ordinal));
        Assert.Equal(["<all_urls>"], manifest["optional_host_permissions"]!.AsArray().Select(p => (string)p!));
    }

    [Fact]
    public void The_production_bundle_has_the_pinned_id_no_websocket_and_no_fixed_host_access()
    {
        var manifest = Manifest("prod");
        Assert.Equal(BridgeInfo.ProductionExtensionId, IdOf((string)manifest["key"]!));
        Assert.False(manifest.ContainsKey("host_permissions"));
        Assert.DoesNotContain("WebSocket", Scripts("prod"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_test_bundle_has_another_id_and_only_loopback_host_access()
    {
        var manifest = Manifest("test");
        Assert.Equal(BridgeInfo.TestExtensionId, IdOf((string)manifest["key"]!));
        Assert.NotEqual(BridgeInfo.ProductionExtensionId, BridgeInfo.TestExtensionId);
        Assert.All(manifest["host_permissions"]!.AsArray().Select(p => (string)p!),
            origin => Assert.Matches(@"^http://(localhost|127\.0\.0\.1|\[::1\])/\*$", origin));
        Assert.Contains("WebSocket", Scripts("test"), StringComparison.Ordinal);
    }
}
