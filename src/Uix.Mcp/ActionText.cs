using System.Globalization;
using System.Text;
using Uix.Client;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Mcp;

/// <summary>
/// Text of the action tools (SPEC-PHASE4 §9): one line per result with target, mode, method, waited time and warnings; errors
/// with the reason and what to do next. Never the typed text (invariant 19) – only its length.
/// </summary>
internal static class ActionText
{
    public const string StartCommand = "uix daemon --allow-actions --allow-process <app.exe> --replace";

    /// <summary>
    /// <c>Clicked e:42 button "OK" (Uix.TestApp.Wpf.exe pid=4711): semantic, uia.invoke, waited 120 ms, verified.</c>; a dry run:
    /// <c>Dry run, nothing done: click e:42 … would use semantic (uia.invoke), waited 0 ms; checks: unique ok, …; policy: allowed.</c>
    /// </summary>
    public static string Result(string verb, ActionResult result, int? textLength)
    {
        var target = Target(result.Target);
        var mode = result.Mode.ToString().ToLowerInvariant();
        var text = new StringBuilder();
        if (result.DryRun)
        {
            text.Append("Dry run, nothing done: ").Append(verb).Append(' ');
            if (textLength is { } planned)
            {
                text.Append(ToolText.Plural(planned, "char")).Append(" into ");
            }

            text.Append(target).Append(CultureInfo.InvariantCulture, $" would use {mode} ({result.Method}), waited {result.WaitedMs} ms");
            if (result.Checks.Count > 0)
            {
                text.Append("; checks: ").Append(string.Join(", ", result.Checks.Select(c =>
                    c.Passed ? $"{c.Name} ok" : $"{c.Name} FAILED{(c.Detail is { } d ? $" ({ToolText.Shorten(d, 80)})" : "")}")));
            }

            text.Append(result.Policy is { } policy
                ? $"; policy: {policy} – the real action would be refused{PolicyHint(policy)}"
                : "; policy: allowed");
        }
        else
        {
            text.Append(Past(verb)).Append(' ');
            if (textLength is { } length)
            {
                text.Append(ToolText.Plural(length, "char")).Append(" into ");
            }

            text.Append(target).Append(CultureInfo.InvariantCulture, $": {mode}, {result.Method}, waited {result.WaitedMs} ms");
            if (result.Dispatched == true)
            {
                text.Append(", dispatched (the call had not returned after 1 s)");
            }

            if (result.Verified is { } verified)
            {
                text.Append(verified ? ", verified" : ", NOT verified");
            }
        }

        if (result.Warnings.Count > 0)
        {
            text.Append("; warnings: ").Append(string.Join(", ", result.Warnings.Select(Warning)));
        }

        return text.Append('.').ToString();
    }

    /// <summary><c>NotActionable (ambiguous, 3 matches, waited 512 ms): … hint</c> plus the first matches.</summary>
    public static string Error(UixRpcException ex, IReadOnlyList<string> allowlist)
    {
        var data = ex.ActionError;
        var details = new List<string>();
        if (data is not null)
        {
            details.Add(data.Reason);
            if (data.Count is { } count && data.Reason is "ambiguous" or "notFound")
            {
                details.Add(ToolText.Plural(count, "match", "matches"));
            }

            if (data.Process is { } process)
            {
                details.Add(process);
            }

            if (data.Unmet is { Count: > 0 } unmet)
            {
                details.Add("unmet: " + string.Join(", ", unmet));
            }

            if (data.Partial == true)
            {
                details.Add("partly done");
            }
        }

        var text = new StringBuilder(ToolText.ErrorName(ex.Code));
        if (details.Count > 0)
        {
            text.Append(" (").Append(string.Join(", ", details)).Append(')');
        }

        text.Append(": ").Append(ex.Message).Append(Hint(ex.Code, data?.Reason, allowlist));
        foreach (var match in data?.Matches ?? [])
        {
            text.AppendLine().Append(ToolText.Node(match));
        }

        return text.ToString();
    }

    private static string Hint(int code, string? reason, IReadOnlyList<string> allowlist) => code switch
    {
        UixErrorCodes.ActionsDisabled =>
            $" The Uix daemon is read-only (uix mcp only ever starts read-only daemons). Ask the user to restart it with actions enabled: {StartCommand}. dryRun works without that.",
        UixErrorCodes.AccessDenied =>
            " The target runs with higher rights (e.g. \"as administrator\") than the daemon or this client; Uix cannot act on it.",
        _ => reason switch
        {
            "notAllowlisted" => $" This MCP server acts only on {string.Join(", ", allowlist)}, and the daemon's own allowlist applies as well. Do not try to get around it; ask the user if the process should be allowed.",
            "protectedProcess" => " Uix never acts on itself, sign-in or UAC UI, and on terminals, shells, Explorer or SAP Logon only if the daemon's allowlist confirms them with '!'.",
            "clientIntegrity" => " This client runs with lower rights than the daemon.",
            "sensitiveTarget" => " The target is a password-like field; the daemon refuses typing into it unless it was started with --allow-sensitive-input.",
            "modeNotAllowed" => " The daemon's policy does not allow this mode (e.g. no hardware input); try mode semantic or another element.",
            "techNotAllowed" => " The daemon's policy does not allow actions for this technology.",
            "originNotAllowed" => " The daemon's policy does not allow actions on this web page (allowedOrigins).",
            "okCodeNotAllowed" => " The target is SAP's OK-code field (a command line for transactions); the daemon's policy allows typing there only with actions.sap.allowOkCode. Do not try to get around it; use the screen's own fields and buttons.",
            "blockedChord" => " This key combination is never sent (Win key, Alt+Tab, Ctrl+Esc, Ctrl+Alt+…).",
            "notFound" => " Nothing matched within timeoutMs: check the selector with uix_selector_validate.",
            "ambiguous" => " More than one element matched: make the selector unique (uix_selector_generate gives a unique one) or use an elementId.",
            "notVisible" => " The element is not on screen (minimized, scrolled out or hidden).",
            "notEnabled" => " The element is disabled.",
            "notEditable" => " The element does not take text input (read-only or not a text field).",
            "notStable" => " The element kept moving.",
            "occluded" => " Another window or element covers the click point; ask the user to uncover it.",
            "noSemanticEquivalent" => " There is no semantic way for this action on this element; mode auto or hardware may work if the policy allows it.",
            "unsupported" => " The element does not support this action.",
            "invalidSelector" => " Fix the selector (see the diagnostics).",
            "foregroundDenied" => " The window could not be brought to the front for keyboard input; ask the user to bring it to the front, or use mode semantic.",
            "userInput" => " The user used the mouse or keyboard during the action; nothing more was sent. Retry when they are done.",
            "desktopLocked" => " The Windows session is locked.",
            "pickerActive" => " A pick is running; hardware input waits until it ends.",
            "cancelled" => " The action was cancelled.",
            _ => "",
        },
    };

    private static string PolicyHint(string policy) => policy switch
    {
        "actionsDisabled" => $" (the daemon is read-only; the user can start it with: {StartCommand})",
        "notAllowlisted" => " (the process is not on the allowlist)",
        _ => "",
    };

    private static string Warning(string warning) => warning switch
    {
        "TargetBusy" => "TargetBusy (the target may not answer until the action ends, e.g. while a modal dialog is open or SAP waits for its server)",
        "VerifyMismatch" => "VerifyMismatch (a re-read did not show the expected effect)",
        "TargetMayBlock" => "TargetMayBlock (the semantic call may block until a dialog closes)",
        "ForegroundChanged" => "ForegroundChanged (another window is in front now)",
        _ => warning,
    };

    private static string Past(string verb) => verb switch
    {
        "click" => "Clicked",
        "type" => "Typed",
        "send keys to" => "Sent keys to",
        "invoke" => "Invoked",
        "select" => "Selected",
        "focus" => "Focused",
        _ => verb,
    };

    private static string Target(NodeSummary n)
    {
        var line = new StringBuilder(n.ElementId).Append(' ');
        if (!string.Equals(n.Tech, "uia", StringComparison.OrdinalIgnoreCase))
        {
            line.Append(n.Tech).Append(':');
        }

        line.Append(n.Role);
        if (!string.IsNullOrEmpty(n.Name))
        {
            line.Append(' ').Append(ToolText.Quote(n.Name, ToolText.MaxNameLength));
        }

        return line.Append(CultureInfo.InvariantCulture, $" ({n.Process ?? "?"} pid={n.Pid})").ToString();
    }
}
