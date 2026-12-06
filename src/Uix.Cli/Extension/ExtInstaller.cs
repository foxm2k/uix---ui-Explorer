using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using Uix.Protocol.Bridge;

namespace Uix.Cli.Extension;

/// <summary>A browser whose Native Messaging hosts live under <c>HKCU\&lt;RegistryPath&gt;</c>.</summary>
internal sealed record BrowserTarget(string Name, string RegistryPath)
{
    public static IReadOnlyList<BrowserTarget> All { get; } =
    [
        new("edge", @"Software\Microsoft\Edge\NativeMessagingHosts"),
        new("chrome", @"Software\Google\Chrome\NativeMessagingHosts"),
        new("chromium", @"Software\Chromium\NativeMessagingHosts"),
    ];

    /// <summary><c>edge</c> and <c>chrome</c> unless named (SPEC-PHASE6 §4.2).</summary>
    public static IReadOnlyList<BrowserTarget> Select(IReadOnlyCollection<string> names)
    {
        if (names.Count == 0)
        {
            return [All[0], All[1]];
        }

        if (names.Any(n => string.Equals(n, "all", StringComparison.OrdinalIgnoreCase)))
        {
            return All;
        }

        return names.Select(n => All.FirstOrDefault(b => string.Equals(b.Name, n, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Unknown browser '{n}'. Use edge, chrome, chromium or all.")).Distinct().ToArray();
    }
}

/// <summary>State of one browser's registration (<c>uix ext status</c>).</summary>
internal sealed record BrowserRegistration(string Browser, string? ManifestPath, bool ManifestValid, string? HostPath, bool HostExists, IReadOnlyList<string> Origins, string? Problem);

/// <summary>
/// <c>uix ext install/uninstall/status</c> (SPEC-PHASE6 §4.2, invariant 25): the only code that writes Native Messaging registry
/// entries, only below the given user root (HKCU in production, a private app hive in tests), only the host name
/// <see cref="BridgeInfo.HostName"/>. <c>install</c> copies the host versioned to <c>&lt;root&gt;\native-host\&lt;version&gt;-&lt;hash&gt;</c>
/// (a running host keeps its files locked for the browser's lifetime and would otherwise lock <c>artifacts/bin</c>), writes the host
/// manifest <c>uix.bridge.json</c> there and points the registry at it. All operations are idempotent.
/// </summary>
internal sealed partial class ExtInstaller(RegistryKey userRoot, string uixRoot, string hostSourceDirectory, string hostName = BridgeInfo.HostName)
{
    public const string HostExe = "Uix.NativeHost.exe";

    /// <summary>
    /// <see cref="BridgeInfo.HostName"/>; only the opt-in registry test (<c>UIX_TEST_REGISTRY=1</c>, SPEC-PHASE6 §13) passes a unique
    /// <c>uix.test.&lt;32 hex&gt;</c> instead – no other name is ever written (invariant 25).
    /// </summary>
    public string HostName { get; } = hostName == BridgeInfo.HostName || TestHostName().IsMatch(hostName)
        ? hostName
        : throw new ArgumentException($"'{hostName}' is not a Uix native host name.", nameof(hostName));

    public string ManifestFileName => HostName + ".json";

    [System.Text.RegularExpressions.GeneratedRegex(@"^uix\.test\.[0-9a-f]{32}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex TestHostName();

    public string HostsDirectory => Path.Combine(uixRoot, "native-host");

    /// <summary>Production defaults: HKCU, <c>%LOCALAPPDATA%\Uix</c>, the host next to <c>uix.exe</c>.</summary>
    public static ExtInstaller ForCurrentUser() =>
        new(Registry.CurrentUser, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Uix"), AppContext.BaseDirectory);

    /// <summary>Copies the host, writes its manifest and registers it for the browsers. Returns the manifest path.</summary>
    public string Install(IReadOnlyList<BrowserTarget> browsers, IReadOnlyCollection<string> extraExtensionIds)
    {
        foreach (var id in extraExtensionIds)
        {
            if (!NativeHost.NativeHostProgram.IsExtensionOrigin(BridgeInfo.OriginOf(id)))
            {
                throw new ArgumentException($"'{id}' is not an extension id (32 letters a–p).");
            }
        }

        var files = HostFiles();
        var target = Path.Combine(HostsDirectory, $"{NativeHost.NativeHostProgram.Version}-{ContentHash(files)}");
        Directory.CreateDirectory(target);
        foreach (var file in files)
        {
            var destination = Path.Combine(target, Path.GetFileName(file));
            if (!File.Exists(destination) || !SameContent(file, destination))
            {
                File.Copy(file, destination, overwrite: true);
            }
        }

        var origins = new[] { BridgeInfo.ProductionExtensionId }.Concat(extraExtensionIds).Select(BridgeInfo.OriginOf).Distinct().ToArray();
        var manifest = new JsonObject
        {
            ["name"] = HostName,
            ["description"] = "Uix bridge between the Uix browser extension and the Uix daemon",
            ["path"] = Path.Combine(target, HostExe),
            ["type"] = "stdio",
            ["allowed_origins"] = new JsonArray(origins.Select(o => (JsonNode)o).ToArray()),
        };
        var manifestPath = Path.Combine(target, ManifestFileName);
        File.WriteAllText(manifestPath, manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);

        foreach (var browser in browsers)
        {
            using var key = userRoot.CreateSubKey(browser.RegistryPath + @"\" + HostName, writable: true);
            key.SetValue("", manifestPath, RegistryValueKind.String);
        }

        RemoveUnusedVersions(keep: target);
        return manifestPath;
    }

    /// <summary>Removes the registration for the browsers and every host copy no browser still points at (and no process uses).</summary>
    public void Uninstall(IReadOnlyList<BrowserTarget> browsers)
    {
        foreach (var browser in browsers)
        {
            using (var hosts = userRoot.OpenSubKey(browser.RegistryPath, writable: true))
            {
                hosts?.DeleteSubKeyTree(HostName, throwOnMissingSubKey: false); // only our own key, never the browser's parent
            }
        }

        RemoveUnusedVersions(keep: null);
    }

    /// <summary>Read-only: the registration per browser.</summary>
    public IReadOnlyList<BrowserRegistration> Status() => BrowserTarget.All.Select(StatusOf).ToArray();

    /// <summary>Installed host copies (directory names).</summary>
    public IReadOnlyList<string> InstalledVersions() =>
        Directory.Exists(HostsDirectory) ? Directory.GetDirectories(HostsDirectory).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal).ToArray() : [];

    private BrowserRegistration StatusOf(BrowserTarget browser)
    {
        using var key = userRoot.OpenSubKey(browser.RegistryPath + @"\" + HostName);
        if (key?.GetValue("") is not string manifestPath)
        {
            return new BrowserRegistration(browser.Name, null, false, null, false, [], "not installed");
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var root = document.RootElement;
            var name = root.TryGetProperty("name", out var n) ? n.GetString() : null;
            var host = root.TryGetProperty("path", out var p) ? p.GetString() : null;
            var origins = root.TryGetProperty("allowed_origins", out var o) && o.ValueKind == JsonValueKind.Array
                ? o.EnumerateArray().Select(e => e.GetString()).OfType<string>().ToArray()
                : [];
            var valid = name == HostName && host is not null && root.TryGetProperty("type", out var t) && t.GetString() == "stdio" && origins.Length > 0;
            var exists = host is not null && File.Exists(host);
            return new BrowserRegistration(browser.Name, manifestPath, valid, host, exists, origins,
                !valid ? "manifest is not a valid uix.bridge manifest" : !exists ? "host executable is missing (run 'uix ext install' again)" : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new BrowserRegistration(browser.Name, manifestPath, false, null, false, [], $"manifest cannot be read: {ex.Message}");
        }
    }

    /// <summary>The host executable and the runtime files its <c>deps.json</c> names, from the source directory.</summary>
    private string[] HostFiles()
    {
        var deps = Path.Combine(hostSourceDirectory, "Uix.NativeHost.deps.json");
        if (!File.Exists(Path.Combine(hostSourceDirectory, HostExe)) || !File.Exists(deps))
        {
            throw new FileNotFoundException($"The native host ({HostExe}) was not found next to uix.exe in '{hostSourceDirectory}'.");
        }

        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase) { HostExe, "Uix.NativeHost.dll", "Uix.NativeHost.deps.json", "Uix.NativeHost.runtimeconfig.json" };
        using var document = JsonDocument.Parse(File.ReadAllText(deps));
        foreach (var target in document.RootElement.GetProperty("targets").EnumerateObject())
        {
            foreach (var library in target.Value.EnumerateObject())
            {
                if (library.Value.TryGetProperty("runtime", out var runtime))
                {
                    foreach (var asset in runtime.EnumerateObject())
                    {
                        names.Add(Path.GetFileName(asset.Name));
                    }
                }
            }
        }

        return names.Select(n => Path.Combine(hostSourceDirectory, n)).Where(File.Exists).ToArray();
    }

    private static string ContentHash(IEnumerable<string> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in files.Order(StringComparer.OrdinalIgnoreCase))
        {
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(Path.GetFileName(file).ToLowerInvariant()));
            hash.AppendData(File.ReadAllBytes(file));
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset())[..8];
    }

    private static bool SameContent(string a, string b) => new FileInfo(a).Length == new FileInfo(b).Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));

    /// <summary>Deletes host copies that no browser registration points at; copies in use by a running host stay.</summary>
    private void RemoveUnusedVersions(string? keep)
    {
        var referenced = Status().Select(s => s.ManifestPath).OfType<string>().Select(Path.GetDirectoryName).OfType<string>()
            .Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (keep is not null)
        {
            referenced.Add(Path.GetFullPath(keep));
        }

        foreach (var directory in Directory.Exists(HostsDirectory) ? Directory.GetDirectories(HostsDirectory) : [])
        {
            if (referenced.Contains(Path.GetFullPath(directory)))
            {
                continue;
            }

            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // a browser still runs this host; removed by a later install/uninstall
            }
        }
    }
}
