using System.Text.Json;

namespace Uix.Driver.Sap;

/// <summary>
/// Settings of the SAP GUI Scripting driver (SPEC-PHASE6 §11). Configuration file: <c>%LOCALAPPDATA%\Uix\config.json</c>,
/// <c>{"drivers":{"sap":{"enabled":false}}}</c> switches the driver off (state <c>disabled</c>). The driver is used only explicitly
/// (<c>sap::</c>, <c>tech: "sap"</c>); nothing here makes it attach on its own.
/// </summary>
public sealed record SapOptions
{
    /// <summary>
    /// Test switch for real processes (<c>uix daemon</c>, CLI tests): with this variable set to a ROT name, the driver looks for that
    /// name and claims the windows of the SAP-like test COM app (<see cref="TestWindowClass"/>, <see cref="TestProcessImage"/>) instead
    /// of SAP GUI, and assumes an installed SAP GUI with scripting on. Whoever can set the daemon's environment is the same user.
    /// </summary>
    public const string TestRotVariable = "UIX_SAP_TEST_ROT";

    /// <summary>Window class of the test COM app's session windows (plays <c>SAP_FRONTEND_SESSION</c>).</summary>
    public const string TestWindowClass = "UixSapTestSession";

    public const string TestProcessImage = "Uix.TestApp.Sap.exe";

    /// <summary><c>false</c>: the driver is configured off (<c>drivers.sap.enabled: false</c>).</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Display names of the ROT entry of SAP GUI (compared without a leading <c>!</c>, case-insensitive).</summary>
    public IReadOnlyList<string> RotNames { get; init; } = ["SAPGUI"];

    /// <summary>Window classes of SAP GUI session windows (main and modal windows).</summary>
    public IReadOnlyList<string> WindowClasses { get; init; } = ["SAP_FRONTEND_SESSION"];

    /// <summary>Images of SAP GUI processes (claims, driver status; SPEC-PHASE6 §11.2).</summary>
    public IReadOnlyList<string> ProcessImages { get; init; } = ["saplogon.exe", "saplgpad.exe"];

    /// <summary>Set by <see cref="TestRotVariable"/>: the environment counts as "SAP GUI installed, scripting on".</summary>
    public bool TestProfile { get; init; }

    /// <summary>Watchdog budget of one call on an STA lane (describe, children, path, properties).</summary>
    public TimeSpan CallTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Watchdog budget of one search below one window.</summary>
    public TimeSpan SearchTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Watchdog budget of one hit test (picker, <c>element.fromPoint</c>).</summary>
    public TimeSpan HitTestTimeout { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary><c>WM_NULL</c> probe of the SAP window before every call: a hung SAP GUI fails fast instead of blocking a lane.</summary>
    public TimeSpan PingTimeout { get; init; } = TimeSpan.FromMilliseconds(250);

    public int MaxProcessLanes { get; init; } = 8;

    public int MaxStuckWorkersPerLane { get; init; } = 2;

    public TimeSpan LaneIdleTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Components visited by one search below one window at most (the rest is reported as skipped).</summary>
    public int MaxNodes { get; init; } = 5_000;

    public int MaxDepth { get; init; } = 64;

    /// <summary>Rows of one table or grid listed at most (virtual <c>row</c> children); only loaded rows are ever read.</summary>
    public int MaxTableRows { get; init; } = 1_000;

    /// <summary>How long the driver status (registry, processes) is reused.</summary>
    public TimeSpan StatusCacheTime { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Configuration problems, for the daemon log.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public static string DefaultConfigPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Uix", "config.json");

    /// <summary>The profile of the SAP-like test COM app (tests and <see cref="TestRotVariable"/>).</summary>
    public static SapOptions ForTestApp(string rotName) => new()
    {
        RotNames = [rotName],
        WindowClasses = [TestWindowClass],
        ProcessImages = [TestProcessImage],
        TestProfile = true,
    };

    /// <summary>Loads <c>drivers.sap</c> from the config file (if present), then <see cref="TestRotVariable"/>.</summary>
    public static SapOptions Load(string? configPath = null, string? testRot = null)
    {
        var options = LoadFile(configPath ?? DefaultConfigPath);
        testRot ??= Environment.GetEnvironmentVariable(TestRotVariable);
        return string.IsNullOrWhiteSpace(testRot)
            ? options
            : ForTestApp(testRot.Trim()) with { Enabled = options.Enabled, Warnings = [.. options.Warnings, $"test profile: ROT name '{testRot.Trim()}' ({TestRotVariable})"] };
    }

    private static SapOptions LoadFile(string path)
    {
        if (!File.Exists(path))
        {
            return new SapOptions();
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("drivers", out var drivers) && drivers.ValueKind == JsonValueKind.Object &&
                drivers.TryGetProperty("sap", out var sap) && sap.ValueKind == JsonValueKind.Object)
            {
                var warnings = new List<string>();
                foreach (var property in sap.EnumerateObject())
                {
                    if (property.Name != "enabled")
                    {
                        warnings.Add($"drivers.sap.{property.Name} is unknown and ignored");
                    }
                }

                return new SapOptions { Enabled = !sap.TryGetProperty("enabled", out var e) || e.ValueKind != JsonValueKind.False, Warnings = warnings };
            }

            return new SapOptions();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new SapOptions { Warnings = [$"could not read {path}: {ex.Message}"] };
        }
    }
}
