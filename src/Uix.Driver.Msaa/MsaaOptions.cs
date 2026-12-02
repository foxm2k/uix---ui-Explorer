using System.Text.Json;

namespace Uix.Driver.Msaa;

/// <summary>
/// Settings of the MSAA/IA2 driver (SPEC-PHASE3 §7). Configuration file: <c>%LOCALAPPDATA%\Uix\config.json</c>,
/// <c>{"drivers":{"msaa":{"enabled":false}}}</c> switches the driver off (state <c>disabled</c>).
/// </summary>
public sealed record MsaaOptions
{
    /// <summary><c>false</c>: the driver is configured off (<c>drivers.msaa.enabled: false</c>).</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Watchdog budget of one call on an STA lane (describe, children, path, properties).</summary>
    public TimeSpan CallTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Watchdog budget of one search below one window (a hung MSAA server is abandoned after it).</summary>
    public TimeSpan SearchTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Watchdog budget of one hit test (picker, <c>element.fromPoint</c>).</summary>
    public TimeSpan HitTestTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary><c>WM_NULL</c> probe before calls into a window: a hung window fails fast instead of blocking a lane.</summary>
    public TimeSpan PingTimeout { get; init; } = TimeSpan.FromMilliseconds(250);

    public int MaxProcessLanes { get; init; } = 16;

    /// <summary>Stuck workers per lane before calls to that process fail fast.</summary>
    public int MaxStuckWorkersPerLane { get; init; } = 2;

    /// <summary>An STA lane without calls and without referenced elements is closed after this time.</summary>
    public TimeSpan LaneIdleTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Elements visited by one search below one window at most (the rest is reported as skipped).</summary>
    public int MaxNodes { get; init; } = 20_000;

    public int MaxDepth { get; init; } = 64;

    /// <summary>Children read per object at most.</summary>
    public int MaxChildren { get; init; } = 10_000;

    /// <summary>Top-level windows searched at the same time by a desktop-wide search.</summary>
    public int MaxParallelWindows { get; init; } = 8;

    /// <summary>Configuration problems, for the daemon log.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public static string DefaultConfigPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Uix", "config.json");

    /// <summary>Loads <c>drivers.msaa</c> from the config file (if present).</summary>
    public static MsaaOptions Load(string? configPath = null)
    {
        var path = configPath ?? DefaultConfigPath;
        if (!File.Exists(path))
        {
            return new MsaaOptions();
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("drivers", out var drivers) && drivers.ValueKind == JsonValueKind.Object &&
                drivers.TryGetProperty("msaa", out var msaa) && msaa.ValueKind == JsonValueKind.Object)
            {
                return new MsaaOptions { Enabled = !msaa.TryGetProperty("enabled", out var e) || e.ValueKind != JsonValueKind.False };
            }

            return new MsaaOptions();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new MsaaOptions { Warnings = [$"could not read {path}: {ex.Message}"] };
        }
    }
}
