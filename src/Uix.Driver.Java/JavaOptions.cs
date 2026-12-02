using System.Text.Json;
using Uix.Driver.Java.Jab;

namespace Uix.Driver.Java;

/// <summary>
/// Settings of the Java Access Bridge driver (SPEC-PHASE3 §8). Configuration file: <c>%LOCALAPPDATA%\Uix\config.json</c>,
/// <c>{"drivers":{"java":{"enabled":false}}}</c> switches the driver off (state <c>disabled</c>).
/// </summary>
public sealed record JavaOptions
{
    /// <summary><c>false</c>: the driver is configured off (<c>drivers.java.enabled: false</c>).</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// Budget of one native bridge call (probe §14.3): beyond it the bridge counts as busy (a blocked event dispatch thread) and
    /// every Java call fails fast with <see cref="TimeoutException"/> until the call returns.
    /// </summary>
    public TimeSpan CallBudget { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Budget of one inspection job (describe, children, path, properties, claims).</summary>
    public TimeSpan CallTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Budget of one search below one Java window.</summary>
    public TimeSpan SearchTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Budget of one hit test (picker hover, <c>element.fromPoint</c>).</summary>
    public TimeSpan HitTestTimeout { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long after <c>Windows_run</c> a Java window that is not (yet) known to the bridge is asked again: JVMs that were running
    /// before answer the bridge's hello within ~30 ms (probe §14.3); later "no" answers are final for the claim.
    /// </summary>
    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>An object no registered handle uses any more is released after this delay (registry eviction, stale, clear).</summary>
    public TimeSpan ReleaseDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// An object that was never registered (search candidates, children outside the requested page, path entries) is released once it
    /// was unused for this long; until then it keeps its identity for registration and generator comparisons.
    /// </summary>
    public TimeSpan UnpinnedLifetime { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How often the call thread looks for objects to release while idle.</summary>
    public TimeSpan MaintenanceInterval { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Unpinned objects kept at most (the least recently used beyond it are released early).</summary>
    public int MaxObjects { get; init; } = 20_000;

    /// <summary>Elements visited by one search below one window at most (the rest is reported as skipped).</summary>
    public int MaxNodes { get; init; } = 20_000;

    public int MaxDepth { get; init; } = 64;

    /// <summary>Children read per element at most (huge lists and tables).</summary>
    public int MaxChildren { get; init; } = 2_000;

    /// <summary>Children compared per level at most when a hit test descends by rectangles (long lists stop there).</summary>
    public int MaxHitTestChildren { get; init; } = 512;

    /// <summary>Where the bridge DLL comes from; <c>null</c> = <see cref="NativeJabProvider"/> with the default search order.</summary>
    public IJabProvider? Provider { get; init; }

    /// <summary>
    /// The per-user switch of <c>jabswitch -enable</c> (only read, never written): <c>%USERPROFILE%\.accessibility.properties</c>.
    /// </summary>
    public string AccessibilityPropertiesPath { get; init; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".accessibility.properties");

    /// <summary>Configuration problems, for the daemon log.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public static string DefaultConfigPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Uix", "config.json");

    /// <summary>Loads <c>drivers.java</c> from the config file (if present).</summary>
    public static JavaOptions Load(string? configPath = null)
    {
        var path = configPath ?? DefaultConfigPath;
        if (!File.Exists(path))
        {
            return new JavaOptions();
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("drivers", out var drivers) && drivers.ValueKind == JsonValueKind.Object &&
                drivers.TryGetProperty("java", out var java) && java.ValueKind == JsonValueKind.Object)
            {
                return new JavaOptions { Enabled = !java.TryGetProperty("enabled", out var e) || e.ValueKind != JsonValueKind.False };
            }

            return new JavaOptions();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new JavaOptions { Warnings = [$"could not read {path}: {ex.Message}"] };
        }
    }

    /// <summary>
    /// Whether <c>jabswitch -enable</c> switched the bridge on for every JVM of this user (an uncommented
    /// <c>assistive_technologies=…AccessBridge…</c> line); only read.
    /// </summary>
    public bool IsEnabledForAllJvms()
    {
        try
        {
            return File.Exists(AccessibilityPropertiesPath) && File.ReadLines(AccessibilityPropertiesPath)
                .Select(l => l.Trim())
                .Any(l => !l.StartsWith('#') && l.StartsWith("assistive_technologies", StringComparison.Ordinal) &&
                    l.Contains("AccessBridge", StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
