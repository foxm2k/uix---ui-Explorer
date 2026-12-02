using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Uix.Driver.Cdp;

/// <summary>
/// A DevTools HTTP endpoint on the loopback interface (CLAUDE.md invariant 13: Uix connects to nothing else).
/// <c>localhost</c> is normalised to <c>127.0.0.1</c> (DevTools binds IPv4 loopback by default).
/// </summary>
public sealed partial record CdpEndpoint
{
    private CdpEndpoint(string host, int port)
    {
        Host = host;
        Port = port;
    }

    public string Host { get; }

    public int Port { get; }

    /// <summary>Unique key (<c>127.0.0.1:9222</c>), also the first part of element identities.</summary>
    public string Key => $"{HostForUri}:{Port.ToString(CultureInfo.InvariantCulture)}";

    public Uri HttpBase => new($"http://{Key}/");

    private string HostForUri => Host.Contains(':', StringComparison.Ordinal) ? $"[{Host}]" : Host;

    public static CdpEndpoint Loopback(int port) =>
        port is > 0 and <= 65535 ? new CdpEndpoint("127.0.0.1", port) : throw new ArgumentOutOfRangeException(nameof(port));

    /// <summary>Loopback IP address (127.0.0.0/8, ::1) or <c>localhost</c>.</summary>
    public static bool IsLoopbackHost(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var trimmed = host.Trim('[', ']');
        return string.Equals(trimmed, "localhost", StringComparison.OrdinalIgnoreCase) ||
               (IPAddress.TryParse(trimmed, out var address) && IPAddress.IsLoopback(address));
    }

    /// <summary>
    /// Parses <c>http://127.0.0.1:9222</c>, <c>ws://127.0.0.1:9222/devtools/browser/…</c>, <c>127.0.0.1:9222</c> or
    /// <c>localhost:9222</c>. Anything that is not loopback is refused with a reason.
    /// </summary>
    public static bool TryParse(string? text, out CdpEndpoint? endpoint, out string? error)
    {
        endpoint = null;
        error = null;
        var value = text?.Trim() ?? "";
        if (value.Length == 0)
        {
            error = "empty endpoint";
            return false;
        }

        var match = EndpointPattern().Match(value);
        if (!match.Success || !int.TryParse(match.Groups["port"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
        {
            error = $"'{text}' is not an endpoint like http://127.0.0.1:9222";
            return false;
        }

        var host = match.Groups["host"].Value.Trim('[', ']');
        if (!IsLoopbackHost(host))
        {
            error = $"'{text}' is not a loopback address; Uix only connects to DevTools endpoints on 127.0.0.1/::1";
            return false;
        }

        endpoint = new CdpEndpoint(string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ? "127.0.0.1" : host, port);
        return true;
    }

    /// <summary>
    /// Reads a profile's <c>DevToolsActivePort</c> file (line 1: port, line 2: <c>/devtools/browser/…</c>), as written by a
    /// browser started with <c>--remote-debugging-port=0</c>.
    /// </summary>
    public static CdpEndpoint? FromDevToolsActivePort(string? content)
    {
        var first = content?.Split('\n', 2)[0].Trim();
        return int.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and <= 65535 ? Loopback(port) : null;
    }

    public override string ToString() => $"http://{Key}";

    [GeneratedRegex(@"^(?:(?:http|ws)://)?(?<host>\[[^\]/]+\]|[^/:\[\]]+):(?<port>[0-9]{1,5})(?:/.*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EndpointPattern();
}

/// <summary>
/// Settings of the CDP driver (SPEC-PHASE3 §6 discovery): explicit endpoints from <c>%LOCALAPPDATA%\Uix\config.json</c>
/// (<c>drivers.cdp.endpoints</c>) and <c>UIX_CDP_ENDPOINTS</c>, profile folders whose <c>DevToolsActivePort</c> is read
/// (<c>drivers.cdp.userDataDirs</c>), and automatic discovery via the listening loopback ports of Chromium processes.
/// </summary>
public sealed record CdpOptions
{
    public const string EnvironmentVariable = "UIX_CDP_ENDPOINTS";

    /// <summary><c>false</c>: the driver is configured off (<c>drivers.cdp.enabled: false</c>, state <c>disabled</c>).</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Probe the listening loopback ports of processes that own Chromium render widgets.</summary>
    public bool AutoDiscover { get; init; } = true;

    public IReadOnlyList<CdpEndpoint> Endpoints { get; init; } = [];

    public IReadOnlyList<string> UserDataDirs { get; init; } = [];

    /// <summary>Budget of one DevTools command (SPEC-PHASE3 §6: 2 s, then <c>Timeout</c> for this page only).</summary>
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Budget of a <c>GET /json/version</c> probe (SPEC-PHASE3 §6: 300 ms).</summary>
    public TimeSpan ProbeTimeout { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Configuration problems (e.g. refused non-loopback endpoints), for the daemon log.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public static string DefaultConfigPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Uix", "config.json");

    /// <summary>Loads the settings from the config file (if present) and the environment variable (endpoints are merged).</summary>
    public static CdpOptions Load(string? configPath = null, string? environmentValue = null)
    {
        var warnings = new List<string>();
        var endpoints = new List<CdpEndpoint>();
        var userDataDirs = new List<string>();
        bool enabled = true, auto = true;
        var path = configPath ?? DefaultConfigPath;
        if (File.Exists(path))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (document.RootElement.TryGetProperty("drivers", out var drivers) && drivers.ValueKind == JsonValueKind.Object &&
                    drivers.TryGetProperty("cdp", out var cdp) && cdp.ValueKind == JsonValueKind.Object)
                {
                    enabled = !cdp.TryGetProperty("enabled", out var e) || e.ValueKind != JsonValueKind.False;
                    auto = !cdp.TryGetProperty("autoDiscover", out var a) || a.ValueKind != JsonValueKind.False;
                    AddEndpoints(Strings(cdp, "endpoints"), $"{path}: drivers.cdp.endpoints", endpoints, warnings);
                    userDataDirs.AddRange(Strings(cdp, "userDataDirs"));
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                warnings.Add($"could not read {path}: {ex.Message}");
            }
        }

        var env = environmentValue ?? Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(env))
        {
            AddEndpoints(env.Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries), EnvironmentVariable, endpoints, warnings);
        }

        return new CdpOptions
        {
            Enabled = enabled,
            AutoDiscover = auto,
            Endpoints = endpoints.Distinct().ToArray(),
            UserDataDirs = userDataDirs,
            Warnings = warnings,
        };
    }

    private static IEnumerable<string> Strings(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!)
            : [];

    private static void AddEndpoints(IEnumerable<string> values, string source, List<CdpEndpoint> endpoints, List<string> warnings)
    {
        foreach (var value in values)
        {
            if (CdpEndpoint.TryParse(value, out var endpoint, out var error))
            {
                endpoints.Add(endpoint!);
            }
            else
            {
                warnings.Add($"{source}: ignored endpoint ({error})");
            }
        }
    }
}
