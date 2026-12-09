using System.Text.Json;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Actions;

/// <summary>
/// One entry of the process allowlist or of a client's <c>processScope</c> (SPEC-PHASE4 §3.3): a full image path if it contains
/// <c>\</c>, else an image name; both compared case-insensitively. A trailing <c>!</c> confirms a <c>guarded</c> process.
/// </summary>
public sealed record ProcessRule(string Text, string Pattern, bool IsPath, bool Confirmed)
{
    /// <exception cref="ArgumentException">Empty, a wildcard, or <c>!</c> where it is not allowed.</exception>
    public static ProcessRule Parse(string text, bool allowConfirmation)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim();
        var confirmed = trimmed.EndsWith('!');
        var pattern = confirmed ? trimmed[..^1].TrimEnd() : trimmed;
        if (pattern.Length == 0)
        {
            throw new ArgumentException($"'{text}' is not a process: expected an image name like 'app.exe' or a full path.");
        }

        if (confirmed && !allowConfirmation)
        {
            throw new ArgumentException($"'{text}': '!' (confirming a guarded process) is only allowed in the daemon's allowlist.");
        }

        if (pattern.IndexOfAny(['*', '?', '!', '"', '<', '>', '|']) >= 0)
        {
            throw new ArgumentException($"'{text}' contains a wildcard or an invalid character; name each process exactly.");
        }

        var isPath = pattern.Contains('\\', StringComparison.Ordinal);
        if (isPath)
        {
            if (!Path.IsPathFullyQualified(pattern))
            {
                throw new ArgumentException($"'{text}' is not a full path (e.g. 'C:\\Tools\\app.exe').");
            }

            try
            {
                pattern = Path.GetFullPath(pattern);
            }
            catch (Exception ex) when (ex is NotSupportedException or PathTooLongException or ArgumentException)
            {
                throw new ArgumentException($"'{text}' is not a valid path: {ex.Message}");
            }
        }

        return new ProcessRule(text, pattern, isPath, confirmed);
    }

    /// <param name="imagePath">Full image path as Windows reports it (<c>QueryFullProcessImageName</c>).</param>
    public bool Matches(string? imageName, string? imagePath) => IsPath
        ? imagePath is not null && string.Equals(imagePath, Pattern, StringComparison.OrdinalIgnoreCase)
        : imageName is not null && string.Equals(imageName, Pattern, StringComparison.OrdinalIgnoreCase);

    public override string ToString() => Text;
}

/// <param name="Path">Audit file; <c>null</c> = <c>%LOCALAPPDATA%\Uix\logs\actions.log</c>.</param>
/// <param name="LogText">Log typed text of non-sensitive targets (never of sensitive ones).</param>
public sealed record ActionAuditOptions(string? Path = null, bool LogText = false, int MaxSizeMb = 10, int Keep = 5)
{
    public static string DefaultPath { get; } =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Uix", "logs", "actions.log");

    public string EffectivePath => Path ?? DefaultPath;
}

/// <summary>
/// The action policy of a daemon (SPEC-PHASE4 §3.2/§3.3). Fixed for the daemon's lifetime (CLAUDE.md invariant 16): nothing
/// changes it after the start, clients can only narrow it per call (<c>processScope</c>).
/// </summary>
public sealed record ActionPolicy
{
    public static IReadOnlyList<string> KnownTechs { get; } = ["uia", "cdp", "msaa", "java", "ocr", "web", "sap"];

    /// <summary>A read-only daemon (the default, also for every auto-start).</summary>
    public static ActionPolicy Disabled { get; } = new() { Enabled = false };

    public required bool Enabled { get; init; }

    public IReadOnlyList<ProcessRule> AllowedProcesses { get; init; } = [];

    public bool AllowSemantic { get; init; } = true;

    public bool AllowHardware { get; init; } = true;

    public IReadOnlyList<string> Techs { get; init; } = KnownTechs;

    /// <summary>The policy names its drivers (<c>actions.techs</c>); otherwise <see cref="Techs"/> is the default "all drivers".</summary>
    public bool TechsExplicit { get; init; }

    public bool AllowSensitiveInput { get; init; }

    public int DefaultTimeoutMs { get; init; } = Protocol.ProtocolLimits.DefaultActionTimeoutMs;

    public bool RestoreCursor { get; init; } = true;

    public bool Flash { get; init; } = true;

    /// <summary>
    /// URL prefixes of the documents actions may target (<see cref="OriginPrefix"/>). <c>cdp</c>: empty = all pages of an allowed
    /// browser. <c>web</c> (SPEC-PHASE6 §8.3): required – empty = no web action at all.
    /// </summary>
    public IReadOnlyList<string> AllowedOrigins { get; init; } = [];

    /// <summary>Whether a document URL lies within one of <see cref="AllowedOrigins"/> (structural match, never a raw prefix).</summary>
    public bool AllowsOrigin(string? url) => AllowedOrigins.Any(prefix => OriginPrefix.TryParse(prefix)?.Matches(url) == true);

    public ActionAuditOptions Audit { get; init; } = new();

    /// <summary>
    /// <c>actions.sap.allowOkCode</c> (SPEC-PHASE6 §11.8): <c>type</c>/<c>sendKeys</c> into a SAP OK-code field (a command line for
    /// transactions) – off by default (<c>ActionDenied okCodeNotAllowed</c>).
    /// </summary>
    public bool AllowSapOkCode { get; init; }

    public bool AllowsTech(string tech) => Techs.Contains(tech, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> Modes => [.. AllowSemantic ? ["semantic"] : Array.Empty<string>(), .. AllowHardware ? ["hardware"] : Array.Empty<string>()];

    public ActionPolicyInfo ToInfo() => Enabled
        ? new ActionPolicyInfo
        {
            Enabled = true,
            Processes = AllowedProcesses.Select(p => p.Text).ToArray(),
            Modes = Modes,
            Techs = Techs,
            SensitiveInput = AllowSensitiveInput ? "allow" : "deny",
        }
        : new ActionPolicyInfo { Enabled = false, Processes = [], Modes = [], Techs = [], SensitiveInput = "deny" };

    /// <summary>
    /// Warnings for the daemon log at the start (SPEC-PHASE6 §8.3): a policy without <c>actions.techs</c> allows every driver, since
    /// Phase 6 also <c>web</c>; web actions then still need <c>actions.allowedOrigins</c>.
    /// </summary>
    public IReadOnlyList<string> StartWarnings => !Enabled || TechsExplicit || !AllowsTech("web")
        ? []
        : AllowedOrigins.Count == 0
            ? ["actions.techs is not set, so every driver is allowed, including the browser extension (web); web actions are denied until actions.allowedOrigins names the pages"]
            : [$"actions.techs is not set, so every driver is allowed, including the browser extension (web), for the pages in actions.allowedOrigins ({string.Join(", ", AllowedOrigins)})"];

    /// <summary>One line for the log: <c>enabled for A.exe, B.exe; modes …</c> or <c>disabled (read-only)</c>.</summary>
    public string Describe() => Enabled ? "enabled " + DescribeScope() : "disabled (read-only)";

    /// <summary><c>for A.exe, B.exe; modes semantic, hardware; techs …; sensitive input denied</c>.</summary>
    public string DescribeScope() =>
        $"for {string.Join(", ", AllowedProcesses)}; modes {string.Join(", ", Modes)}; techs {string.Join(", ", Techs)}; sensitive input {(AllowSensitiveInput ? "allowed" : "denied")}" +
        (AllowSapOkCode ? "; SAP OK-code field allowed" : "");
}

/// <summary>Start options of <c>uix daemon</c> that concern actions (SPEC-PHASE4 §8). Flags replace the file's value.</summary>
public sealed record ActionStartOptions
{
    public bool AllowActions { get; init; }

    /// <summary><c>--allow-process</c>; empty = from the policy file.</summary>
    public IReadOnlyList<string> AllowProcesses { get; init; } = [];

    /// <summary><c>--policy</c>: a file with only the <c>actions</c> section; <c>null</c> = <c>config.json</c>.</summary>
    public string? PolicyFile { get; init; }

    public bool NoHardware { get; init; }

    public bool AllowSensitiveInput { get; init; }

    public string? AuditLog { get; init; }

    public bool NoActionFlash { get; init; }
}

/// <summary>The policy is invalid: the daemon does not start (exit code 2, SPEC-PHASE4 §3.3).</summary>
public sealed class ActionPolicyException(string message) : Exception(message);

/// <summary>
/// Builds the policy from <c>uix daemon</c> options and the <c>actions</c> section of <c>config.json</c> or <c>--policy</c>.
/// Strict: unknown keys or invalid values stop the start (better no daemon than a misread policy). Without
/// <c>--allow-actions</c> no file is read at all: configuration alone never enables actions (CLAUDE.md invariant 8).
/// </summary>
public static class ActionPolicyLoader
{
    private static readonly string[] s_actionKeys =
        ["allowedProcesses", "modes", "techs", "sensitiveInput", "defaultTimeoutMs", "restoreCursor", "flash", "allowedOrigins", "audit", "sap"];

    private static readonly string[] s_sapKeys = ["allowOkCode"];

    private static readonly string[] s_auditKeys = ["path", "logText", "maxSizeMb", "keep"];

    public static string DefaultConfigPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Uix", "config.json");

    /// <exception cref="ActionPolicyException">The policy is invalid or the allowlist is empty.</exception>
    public static ActionPolicy Load(ActionStartOptions options, string? configPath = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.AllowActions)
        {
            if (options.AllowProcesses.Count > 0 || options.PolicyFile is not null || options.NoHardware || options.AllowSensitiveInput ||
                options.AuditLog is not null || options.NoActionFlash)
            {
                throw new ActionPolicyException("Action options need --allow-actions (without it the daemon is read-only).");
            }

            return ActionPolicy.Disabled;
        }

        var policy = new ActionPolicy { Enabled = true };
        if (options.PolicyFile is { } file)
        {
            if (!File.Exists(file))
            {
                throw new ActionPolicyException($"Policy file '{file}' does not exist.");
            }

            policy = FromFile(file, policy, policyFileOnly: true);
        }
        else
        {
            var config = configPath ?? DefaultConfigPath;
            if (File.Exists(config))
            {
                policy = FromFile(config, policy, policyFileOnly: false);
            }
        }

        if (options.AllowProcesses.Count > 0)
        {
            policy = policy with { AllowedProcesses = ParseRules(options.AllowProcesses, "--allow-process") };
        }

        if (options.NoHardware)
        {
            policy = policy with { AllowHardware = false };
        }

        if (options.AllowSensitiveInput)
        {
            policy = policy with { AllowSensitiveInput = true };
        }

        if (options.AuditLog is { } audit)
        {
            policy = policy with { Audit = policy.Audit with { Path = Path.GetFullPath(audit) } };
        }

        if (options.NoActionFlash)
        {
            policy = policy with { Flash = false };
        }

        if (policy.AllowedProcesses.Count == 0)
        {
            throw new ActionPolicyException(
                "--allow-actions needs a process allowlist: --allow-process <exe> (repeatable) or actions.allowedProcesses in the policy.");
        }

        if (!policy.AllowSemantic && !policy.AllowHardware)
        {
            throw new ActionPolicyException("The policy allows no mode (actions.modes is empty and --no-hardware).");
        }

        if (policy.TechsExplicit && policy.AllowsTech("web") && policy.AllowedOrigins.Count == 0)
        {
            throw new ActionPolicyException(
                "actions.techs names 'web', but actions.allowedOrigins is empty: actions through the browser extension need the pages they may target (SPEC-PHASE6 §8.3).");
        }

        return policy;
    }

    private static ActionPolicy FromFile(string path, ActionPolicy policy, bool policyFileOnly)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new ActionPolicyException($"Cannot read '{path}': {ex.Message}");
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new ActionPolicyException($"'{path}': expected a JSON object.");
            }

            if (policyFileOnly)
            {
                foreach (var property in document.RootElement.EnumerateObject().Where(p => p.Name != "actions"))
                {
                    throw new ActionPolicyException($"'{path}': unknown key '{property.Name}'; a policy file contains only the 'actions' section.");
                }
            }

            if (!document.RootElement.TryGetProperty("actions", out var actions))
            {
                return policy;
            }

            try
            {
                return Parse(actions, policy);
            }
            catch (ActionPolicyException ex)
            {
                throw new ActionPolicyException($"'{path}': {ex.Message}");
            }
        }
    }

    internal static ActionPolicy Parse(JsonElement actions, ActionPolicy policy)
    {
        RequireObject(actions, "actions");
        RejectUnknown(actions, "actions", s_actionKeys);
        foreach (var property in actions.EnumerateObject())
        {
            var key = "actions." + property.Name;
            var value = property.Value;
            policy = property.Name switch
            {
                "allowedProcesses" => policy with { AllowedProcesses = ParseRules(Strings(value, key), key) },
                "modes" => ParseModes(Strings(value, key), key, policy),
                "techs" => policy with { Techs = ParseTechs(Strings(value, key), key), TechsExplicit = true },
                "sensitiveInput" => policy with
                {
                    AllowSensitiveInput = String(value, key) switch
                    {
                        "deny" => false,
                        "allow" => true,
                        var other => throw new ActionPolicyException($"{key}: '{other}' is invalid; expected 'deny' or 'allow'."),
                    },
                },
                "defaultTimeoutMs" => policy with { DefaultTimeoutMs = Int(value, key, 0, Protocol.ProtocolLimits.MaxActionTimeoutMs) },
                "restoreCursor" => policy with { RestoreCursor = Bool(value, key) },
                "flash" => policy with { Flash = Bool(value, key) },
                "allowedOrigins" => policy with { AllowedOrigins = ParseOrigins(Strings(value, key), key) },
                "audit" => policy with { Audit = ParseAudit(value, policy.Audit) },
                "sap" => ParseSap(value, policy),
                _ => policy,
            };
        }

        return policy;
    }

    private static ActionPolicy ParseSap(JsonElement sap, ActionPolicy policy)
    {
        RequireObject(sap, "actions.sap");
        RejectUnknown(sap, "actions.sap", s_sapKeys);
        return sap.TryGetProperty("allowOkCode", out var allow) ? policy with { AllowSapOkCode = Bool(allow, "actions.sap.allowOkCode") } : policy;
    }

    private static ActionAuditOptions ParseAudit(JsonElement audit, ActionAuditOptions options)
    {
        RequireObject(audit, "actions.audit");
        RejectUnknown(audit, "actions.audit", s_auditKeys);
        foreach (var property in audit.EnumerateObject())
        {
            var key = "actions.audit." + property.Name;
            options = property.Name switch
            {
                "path" => options with
                {
                    Path = property.Value.ValueKind == JsonValueKind.Null ? null : Environment.ExpandEnvironmentVariables(String(property.Value, key)),
                },
                "logText" => options with { LogText = Bool(property.Value, key) },
                "maxSizeMb" => options with { MaxSizeMb = Int(property.Value, key, 1, 1024) },
                "keep" => options with { Keep = Int(property.Value, key, 1, 100) },
                _ => options,
            };
        }

        return options;
    }

    private static IReadOnlyList<ProcessRule> ParseRules(IReadOnlyList<string> entries, string key)
    {
        var rules = new List<ProcessRule>(entries.Count);
        foreach (var entry in entries)
        {
            try
            {
                rules.Add(ProcessRule.Parse(entry, allowConfirmation: true));
            }
            catch (ArgumentException ex)
            {
                throw new ActionPolicyException($"{key}: {ex.Message}");
            }
        }

        return rules;
    }

    private static ActionPolicy ParseModes(IReadOnlyList<string> modes, string key, ActionPolicy policy)
    {
        foreach (var mode in modes)
        {
            if (mode is not ("semantic" or "hardware"))
            {
                throw new ActionPolicyException($"{key}: '{mode}' is invalid; expected 'semantic' and/or 'hardware'.");
            }
        }

        return policy with { AllowSemantic = modes.Contains("semantic"), AllowHardware = modes.Contains("hardware") };
    }

    private static IReadOnlyList<string> ParseTechs(IReadOnlyList<string> techs, string key)
    {
        if (techs.Count == 0)
        {
            throw new ActionPolicyException($"{key}: name at least one driver ({string.Join(", ", ActionPolicy.KnownTechs)}).");
        }

        foreach (var tech in techs)
        {
            if (!ActionPolicy.KnownTechs.Contains(tech))
            {
                throw new ActionPolicyException($"{key}: unknown driver '{tech}'; expected {string.Join(", ", ActionPolicy.KnownTechs)}.");
            }
        }

        return techs.Distinct().ToArray();
    }

    private static IReadOnlyList<string> ParseOrigins(IReadOnlyList<string> origins, string key)
    {
        foreach (var origin in origins)
        {
            try
            {
                OriginPrefix.Parse(origin);
            }
            catch (FormatException ex)
            {
                throw new ActionPolicyException(
                    $"{key}: '{origin}' {ex.Message} (expected a URL prefix such as 'http://127.0.0.1:' for any port or 'https://intranet.example/').");
            }
        }

        return origins;
    }

    private static void RequireObject(JsonElement element, string key)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new ActionPolicyException($"{key}: expected an object.");
        }
    }

    private static void RejectUnknown(JsonElement element, string key, IReadOnlyCollection<string> known)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!known.Contains(property.Name))
            {
                throw new ActionPolicyException($"{key}: unknown key '{property.Name}' (known: {string.Join(", ", known)}).");
            }
        }
    }

    private static string[] Strings(JsonElement value, string key)
    {
        if (value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.String))
        {
            throw new ActionPolicyException($"{key}: expected an array of strings.");
        }

        return value.EnumerateArray().Select(e => e.GetString()!).ToArray();
    }

    private static string String(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.String ? value.GetString()! : throw new ActionPolicyException($"{key}: expected a string.");

    private static bool Bool(JsonElement value, string key) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw new ActionPolicyException($"{key}: expected true or false."),
    };

    private static int Int(JsonElement value, string key, int min, int max) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= min && number <= max
            ? number
            : throw new ActionPolicyException($"{key}: expected a whole number from {min} to {max}.");
}
