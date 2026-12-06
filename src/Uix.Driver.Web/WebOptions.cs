using System.Text.Json;
using Uix.Protocol.Bridge;

namespace Uix.Driver.Web;

/// <summary>Settings of the <c>web</c> driver (<c>drivers.web</c> in <c>config.json</c> plus fixed limits, SPEC-PHASE6 §6.3).</summary>
public sealed record WebOptions
{
    /// <summary><c>drivers.web.enabled</c>; disabled = no bridge pipe, driver <c>disabled</c>.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Deadline of one bridge command (<c>tabs.list</c>, <c>dom.snapshot</c>).</summary>
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Deadline of a hit test (<c>dom.hitTest</c>).</summary>
    public TimeSpan HitTestTimeout { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Maximum age of a DOM snapshot for searches and trees (as CDP).</summary>
    public TimeSpan SnapshotLifetime { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Maximum age for <c>element.properties</c> and descriptions.</summary>
    public TimeSpan FreshLifetime { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>Maximum age of the tab list (invalidated by <c>tabs.changed</c>).</summary>
    public TimeSpan TabsLifetime { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Nodes per page snapshot (all frames together).</summary>
    public int MaxNodes { get; init; } = 20000;

    /// <summary>
    /// The browser named in <c>host.hello</c> must be an ancestor of the native host (SPEC-PHASE6 §4.1). Only tests that start the
    /// host themselves (loopback test bridge, SPEC-PHASE6 §13) turn this off in-process; there is no setting for it.
    /// </summary>
    public bool RequireBrowserAncestor { get; init; } = true;

    /// <summary>
    /// Images allowed as clients of the bridge pipe: the native host and its debug alias. Tests add their own process when they talk
    /// to the bridge directly (fake extension).
    /// </summary>
    public IReadOnlySet<string> HostImages { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Uix.NativeHost.exe", "uix.exe" };

    /// <summary>Images accepted as the browser above a host (<see cref="RequireBrowserAncestor"/>); tests name their own parent.</summary>
    public IReadOnlySet<string> BrowserImages { get; init; } = BridgeInfo.BrowserImages;

    /// <summary>Sent in <c>daemon.hello</c> (S29a); always <c>false</c> on a read-only daemon.</summary>
    public bool ActionsEnabled { get; init; }

    /// <summary>Configuration problems, for the daemon log.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public static string DefaultConfigPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Uix", "config.json");

    /// <summary>
    /// Loads <c>drivers.web</c> (<c>{"drivers":{"web":{"enabled":true}}}</c>) from the config file, if present. Nothing in it can
    /// turn on actions (invariant 8) or relax the host checks.
    /// </summary>
    public static WebOptions Load(string? configPath = null)
    {
        var path = configPath ?? DefaultConfigPath;
        if (!File.Exists(path))
        {
            return new WebOptions();
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("drivers", out var drivers) || drivers.ValueKind != JsonValueKind.Object ||
                !drivers.TryGetProperty("web", out var web) || web.ValueKind != JsonValueKind.Object)
            {
                return new WebOptions();
            }

            return Parse(web);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new WebOptions { Warnings = [$"could not read {path}: {ex.Message}"] };
        }
    }

    /// <summary>Reads the <c>drivers.web</c> object; unknown keys and invalid values are reported, defaults stay.</summary>
    public static WebOptions Parse(JsonElement web)
    {
        var warnings = new List<string>();
        var options = new WebOptions();
        foreach (var property in web.EnumerateObject())
        {
            switch (property.Name)
            {
                case "enabled" when property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                    options = options with { Enabled = property.Value.GetBoolean() };
                    break;
                case "enabled":
                    warnings.Add("drivers.web.enabled: expected true or false; using true");
                    break;
                default:
                    warnings.Add($"drivers.web.{property.Name}: unknown setting, ignored");
                    break;
            }
        }

        return options with { Warnings = warnings };
    }
}
