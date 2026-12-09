using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Driver.Cdp;
using Uix.Driver.Web;
using Uix.Protocol;

namespace Uix.Daemon.Actions;

/// <param name="IntegrityLevel">Mandatory integrity level (RID, e.g. 0x2000 medium); <c>null</c> = could not be read.</param>
/// <param name="ParentProcessId">0 = unknown.</param>
/// <param name="IsAppContainer"><c>null</c> = unknown (a client is then refused).</param>
public sealed record ProcessFacts(int ProcessId, string? ImageName, string? ImagePath, int? IntegrityLevel, int ParentProcessId = 0, bool? IsAppContainer = false);

/// <summary>Windows facts the action guard needs (real: Win32 in <c>Uix.Daemon.Windows</c>; tests: a fake). Never calls into a target app.</summary>
public interface IActionPlatform
{
    /// <summary>Integrity level of the daemon itself.</summary>
    int DaemonIntegrity { get; }

    /// <summary>Facts of a running process, <c>null</c> if it is gone or cannot be opened at all.</summary>
    ProcessFacts? DescribeProcess(int processId);

    /// <summary>Process at the other end of a pipe connection (<c>GetNamedPipeClientProcessId</c>), <c>null</c> if unknown.</summary>
    int? ClientProcessId(Stream connection);

    /// <summary>Process that owns a window (0 = gone).</summary>
    int ProcessOfWindow(long windowHandle);

    /// <summary>The virtual screen (all monitors) in physical pixels.</summary>
    NodeBounds VirtualScreen { get; }
}

/// <summary>Protection level of a process (SPEC-PHASE4 §3.5).</summary>
public enum ProcessProtection
{
    None,

    /// <summary>Only with <c>!</c> in the allowlist (terminals, shells, Explorer, system tools).</summary>
    Guarded,

    /// <summary>Never reachable (Uix itself, sign-in and security UI).</summary>
    Blocked,
}

/// <summary>The fixed process lists of SPEC-PHASE4 §3.5 (a contract test compares them with the specification).</summary>
public static class ProtectedProcesses
{
    public const string WebViewHost = "msedgewebview2.exe";
    public const string Inspector = "Uix.Inspector.exe";
    public const string UwpFrameHost = "ApplicationFrameHost.exe";

    /// <summary>Uix's own executables (the daemon itself is blocked by its process id as well).</summary>
    public static IReadOnlyList<string> Uix { get; } = ["uix.exe", Inspector];

    /// <summary>Security and sign-in UI.</summary>
    public static IReadOnlyList<string> Blocked { get; } =
        ["consent.exe", "LogonUI.exe", "winlogon.exe", "csrss.exe", "lsass.exe", "CredentialUIBroker.exe", "SecHealthUI.exe"];

    public static IReadOnlyList<string> Guarded { get; } =
    [
        "WindowsTerminal.exe", "OpenConsole.exe", "conhost.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "wsl.exe", "bash.exe", "mintty.exe",
        "explorer.exe", "Taskmgr.exe", "regedit.exe", "mmc.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe", "SearchHost.exe",

        // S25 (SPEC-PHASE5 §4.6): input into remote desktop and VM clients acts on another machine.
        "mstsc.exe", "msrdc.exe", "vmconnect.exe",

        // S30b (SPEC-PHASE6 §11.8): SAP GUI's OK-code field and its keys start transactions on a business system.
        "saplogon.exe", "saplgpad.exe", "sapgui.exe",
    ];

    /// <summary>How many parents of a WebView2 process are followed to find an Inspector.</summary>
    private const int MaxParentDepth = 8;

    public static ProcessProtection Classify(ProcessFacts process, IActionPlatform platform, int daemonProcessId)
    {
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(platform);
        var name = process.ImageName;
        if (process.ProcessId == daemonProcessId || Contains(Uix, name) || Contains(Blocked, name))
        {
            return ProcessProtection.Blocked;
        }

        if (string.Equals(name, WebViewHost, StringComparison.OrdinalIgnoreCase) && HasInspectorAncestor(process, platform))
        {
            return ProcessProtection.Blocked;
        }

        return Contains(Guarded, name) ? ProcessProtection.Guarded : ProcessProtection.None;
    }

    private static bool HasInspectorAncestor(ProcessFacts process, IActionPlatform platform)
    {
        var seen = new HashSet<int> { process.ProcessId };
        var parent = process.ParentProcessId;
        for (var depth = 0; depth < MaxParentDepth && parent > 0 && seen.Add(parent); depth++)
        {
            var facts = platform.DescribeProcess(parent);
            if (facts is null)
            {
                return false;
            }

            if (string.Equals(facts.ImageName, Inspector, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            parent = facts.ParentProcessId;
        }

        return false;
    }

    private static bool Contains(IReadOnlyList<string> list, string? name) =>
        name is not null && list.Contains(name, StringComparer.OrdinalIgnoreCase);
}

/// <summary>A guard decision against the action (SPEC-PHASE4 §3.4).</summary>
/// <param name="Code"><see cref="UixErrorCodes.ActionsDisabled"/>, <see cref="UixErrorCodes.ActionDenied"/> or <see cref="UixErrorCodes.AccessDenied"/>.</param>
/// <param name="Reason">The <c>data.reason</c>, and the <c>policy</c> value of a dry run.</param>
/// <param name="Process">Image name of the process that decided, if any.</param>
public sealed record GuardVerdict(int Code, string Reason, string Message, string? Process = null);

/// <summary>The process that decides the policy for a target, with the element's own process (SPEC-PHASE4 §3.5).</summary>
public sealed record TargetProcesses(ProcessFacts? Relevant, ProcessFacts? Element);

/// <summary>
/// The checks of SPEC-PHASE4 §3.4 that do not need the target's actionability: enabled (1), client (2), target process (4–6),
/// tech (7), sensitive input (8) and chords (9). The planner covers the modes (7). Pure decisions over platform facts; it never
/// calls into a target application.
/// </summary>
public sealed class ActionGuard(ActionPolicy policy, IActionPlatform? platform, int daemonProcessId)
{
    public ActionPolicy Policy { get; } = policy ?? throw new ArgumentNullException(nameof(policy));

    /// <summary>Step 1.</summary>
    public GuardVerdict? CheckEnabled() => Policy.Enabled
        ? null
        : new GuardVerdict(UixErrorCodes.ActionsDisabled, "actionsDisabled",
            "Actions are disabled: this daemon is read-only. Ask the user to start it with 'uix daemon --allow-actions --allow-process <exe> --replace'; dryRun works without.");

    /// <summary>Step 2: the client runs at least at the daemon's integrity level and is not an AppContainer.</summary>
    public GuardVerdict? CheckClient(int? clientProcessId) => CheckClient(clientProcessId, out _);

    /// <param name="integrity">The client's integrity level, for step 6 (<c>null</c> if unknown, which also denies).</param>
    public GuardVerdict? CheckClient(int? clientProcessId, out int? integrity)
    {
        integrity = null;
        if (platform is null || clientProcessId is not { } pid || platform.DescribeProcess(pid) is not { IntegrityLevel: { } level } client)
        {
            return Denied("clientIntegrity", "The client process could not be identified; actions are refused.");
        }

        integrity = level;
        if (client.IsAppContainer is not false)
        {
            return Denied("clientIntegrity", $"Clients in an AppContainer (or whose token cannot be read: {client.ImageName}) cannot run actions.", client.ImageName);
        }

        return level < platform.DaemonIntegrity
            ? Denied("clientIntegrity", $"The client ({client.ImageName}) runs at a lower integrity level than the daemon; actions are refused.", client.ImageName)
            : null;
    }

    /// <summary>Which processes count for a target (SPEC-PHASE4 §3.5): its top-level window's (UWP: the app's content), and its own.</summary>
    public TargetProcesses ResolveProcesses(ActionTargetState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (platform is null)
        {
            return new TargetProcesses(null, null);
        }

        var element = state.ProcessId > 0 ? platform.DescribeProcess(state.ProcessId) : null;
        var topPid = state.TopLevelWindow != 0 ? platform.ProcessOfWindow(state.TopLevelWindow) : 0;
        var top = topPid > 0 ? (topPid == state.ProcessId ? element : platform.DescribeProcess(topPid)) : element;
        if (top is not null && string.Equals(top.ImageName, ProtectedProcesses.UwpFrameHost, StringComparison.OrdinalIgnoreCase) && element is not null)
        {
            top = element; // the frame host owns every UWP window; the app's content decides
        }

        return new TargetProcesses(top, element);
    }

    /// <summary>Steps 4–7 (driver) for a resolved target; the mode part of 7 is the planner's, step 8 is <see cref="CheckSensitive"/>.</summary>
    /// <param name="scope">The client's <c>processScope</c>; <c>null</c> = not narrowed.</param>
    /// <param name="clientIntegrity">Integrity level of the client (step 6 uses min(client, daemon)); <c>null</c> = the daemon's.</param>
    public GuardVerdict? CheckTarget(
        string tech, ActionRequest request, ActionTargetState state, TargetProcesses processes, IReadOnlyList<ProcessRule>? scope, int? clientIntegrity)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(processes);
        if (platform is null || processes.Relevant is not { } relevant)
        {
            return Denied("notAllowlisted", "The target's process could not be identified; actions are refused.");
        }

        // 4: blocked processes, the deciding one and the element's own.
        foreach (var process in new[] { relevant, processes.Element })
        {
            if (process is not null && ProtectedProcesses.Classify(process, platform, daemonProcessId) == ProcessProtection.Blocked)
            {
                return Denied("protectedProcess", $"{process.ImageName ?? "This process"} is protected (Uix itself or sign-in/security UI); actions never reach it.", process.ImageName);
            }
        }

        // 5: allowlist ∩ processScope; guarded processes only when the allowlist confirms them with '!'.
        var name = relevant.ImageName ?? $"pid {relevant.ProcessId}";
        var rule = Policy.AllowedProcesses.FirstOrDefault(r => r.Matches(relevant.ImageName, relevant.ImagePath));
        if (rule is null)
        {
            return Denied("notAllowlisted", $"{name} is not on the daemon's process allowlist ({string.Join(", ", Policy.AllowedProcesses)}).", relevant.ImageName);
        }

        if (scope is not null && !scope.Any(r => r.Matches(relevant.ImageName, relevant.ImagePath)))
        {
            return Denied("notAllowlisted", $"{name} is outside this client's processScope ({string.Join(", ", scope)}).", relevant.ImageName);
        }

        if (ProtectedProcesses.Classify(relevant, platform, daemonProcessId) == ProcessProtection.Guarded &&
            !Policy.AllowedProcesses.Any(r => r.Confirmed && r.Matches(relevant.ImageName, relevant.ImagePath)))
        {
            return Denied("protectedProcess", $"{name} is a guarded process (terminal, shell, system tool, remote desktop or SAP Logon); the allowlist must confirm it as '{relevant.ImageName}!'.", relevant.ImageName);
        }

        // 6: UIPI – the target must not run above min(client, daemon).
        var limit = Math.Min(clientIntegrity ?? platform.DaemonIntegrity, platform.DaemonIntegrity);
        foreach (var process in new[] { relevant, processes.Element })
        {
            if (process is null)
            {
                continue;
            }

            if (process.IntegrityLevel is not { } level || level > limit)
            {
                return new GuardVerdict(UixErrorCodes.AccessDenied, "accessDenied",
                    $"{process.ImageName ?? "The target"} runs with higher privileges (e.g. as administrator); Windows (UIPI) blocks input from this daemon or client.",
                    process.ImageName);
            }
        }

        // 7: the driver.
        if (!Policy.AllowsTech(tech))
        {
            return Denied("techNotAllowed", $"The policy does not allow actions through the '{tech}' driver (allowed: {string.Join(", ", Policy.Techs)}).", relevant.ImageName);
        }

        // 7: allowedOrigins (SPEC-PHASE4 §3.3, SPEC-PHASE6 §8.3): the page and the element's own document (an iframe of another site
        // counts as well). cdp: only if the policy names origins. web: always – without allowedOrigins no web action at all. The URLs
        // are the browser's (CDP target/frame tree, extension webNavigation), never the page's own location. Without URLs the target
        // is refused; other drivers have none and are not affected.
        var web = string.Equals(tech, WebDriver.TechName, StringComparison.OrdinalIgnoreCase);
        if (web && Policy.AllowedOrigins.Count == 0)
        {
            return Denied("originNotAllowed",
                "Actions through the browser extension (web) need actions.allowedOrigins in the policy; it names no page (SPEC-PHASE6 §8.3).", relevant.ImageName);
        }

        if (Policy.AllowedOrigins.Count > 0 && (web || string.Equals(tech, CdpDriver.TechName, StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var url in new[] { state.PageUrl, state.DocumentUrl }.Distinct())
            {
                if (!Policy.AllowsOrigin(url))
                {
                    return Denied("originNotAllowed",
                        $"The document {(url is null ? "(unknown URL)" : $"'{Shorten(url)}'")} is outside the policy's allowedOrigins ({string.Join(", ", Policy.AllowedOrigins)}).",
                        relevant.ImageName);
                }
            }
        }

        // 7: SAP's OK-code field is a command line for transactions (SPEC-PHASE6 §11.8): typing or keys into it only with the flag.
        if (state.IsCommandField && request.Kind is ActionKind.Type or ActionKind.SendKeys && !Policy.AllowSapOkCode)
        {
            return Denied("okCodeNotAllowed",
                "The target is SAP's OK-code field (a command line for transactions); the policy denies typing into it (actions.sap.allowOkCode).", relevant.ImageName);
        }

        // Without the flag no input may reach that field from elsewhere either: in SAP only one key per sendKeys (a key sequence could move
        // the focus to the OK-code field, Ctrl+/, and run a transaction) and no text with tabs or line breaks.
        if (string.Equals(tech, "sap", StringComparison.OrdinalIgnoreCase) && !Policy.AllowSapOkCode && SapInputCouldReachOkCode(request))
        {
            return Denied("okCodeNotAllowed",
                "In SAP GUI a key sequence or text with tabs/line breaks could reach the OK-code field; without actions.sap.allowOkCode only one key per sendKeys and plain text are allowed.",
                relevant.ImageName);
        }

        return null;
    }

    private static bool SapInputCouldReachOkCode(ActionRequest request) => request.Kind switch
    {
        ActionKind.SendKeys => request.Keys is not { Chords: [{ Count: 1 }] },
        ActionKind.Type => (request.Text ?? "").Any(c => c is '\t' or '\r' or '\n'),
        _ => false,
    };

    private static string Shorten(string url) => url.Length > 120 ? url[..120] + "…" : url;

    /// <summary>Step 8: secrets.</summary>
    public GuardVerdict? CheckSensitive(ActionRequest request, ActionTargetState state, TargetProcesses processes)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(processes);
        return request.Kind == ActionKind.Type && (state.IsSensitive || request.Sensitive) && !Policy.AllowSensitiveInput
            ? Denied("sensitiveTarget", "The target is a sensitive field (e.g. a password); the policy denies typing into it (--allow-sensitive-input).", processes.Relevant?.ImageName)
            : null;
    }

    /// <summary>Step 9 (static, before any waiting).</summary>
    public static GuardVerdict? CheckChords(KeySequence? keys) =>
        keys is not null && KeyChordParser.BlockedReason(keys) is { } reason ? Denied("blockedChord", reason) : null;

    /// <summary>A planner verdict "mode not allowed" as a guard verdict.</summary>
    public static GuardVerdict ModeNotAllowed(string message, string? process) => Denied("modeNotAllowed", message, process);

    private static GuardVerdict Denied(string reason, string message, string? process = null) => new(UixErrorCodes.ActionDenied, reason, message, process);
}
