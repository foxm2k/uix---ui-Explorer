using ModelContextProtocol.Protocol;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Mcp;

/// <summary>
/// The six action tools of SPEC-PHASE4 §9, only with <c>uix mcp --allow-actions --allow-process …</c> (invariant 21):
/// <c>uix_click</c>, <c>uix_type</c>, <c>uix_send_keys</c>, <c>uix_invoke</c>, <c>uix_select</c>, <c>uix_focus</c>. Their schemas are
/// the params DTOs without <c>processScope</c>: every call sends this server's allowlist as <c>processScope</c>, so the daemon
/// acts only on the intersection with its own policy – MCP can only narrow, never widen it.
/// </summary>
internal sealed partial class UixToolset
{
    /// <summary>Set by <c>uix mcp</c> itself (its <c>--allow-process</c> list), never by the agent.</summary>
    private static readonly string[] ServerSetArguments = ["processScope"];

    private void DefineActionTools(IReadOnlyList<string> processes)
    {
        var scope = processes.ToArray();
        var common = new[]
        {
            new ToolArgument("elementId", "Target element (\"e:N\") from another uix tool. Give exactly one of elementId or selector; a stale id fails at once."),
            new ToolArgument("selector", "Target selector (same syntax as uix_selector_validate); it must match exactly one element, which is waited for (appears, becomes enabled, …)."),
            new ToolArgument("timeoutMs", "How long to wait for an actionable target; 0 = check once.",
                ProtocolLimits.DefaultActionTimeoutMs, 0, ProtocolLimits.MaxActionTimeoutMs),
            new ToolArgument("mode", "auto (default): semantic where possible, hardware input otherwise; semantic: UI Automation/MSAA/Java/CDP calls only, no mouse or keyboard; hardware: real mouse/keyboard input (the daemon's policy may forbid it)."),
            new ToolArgument("dryRun", "Resolve, wait and check everything, but do nothing: returns the plan (mode, method), the checks and the policy rule a real action would violate. Works on a read-only daemon too."),
        };
        var annotations = new Func<string, ToolAnnotations>(title => new ToolAnnotations
        {
            Title = title,
            ReadOnlyHint = false,
            DestructiveHint = true,
            IdempotentHint = false,
            OpenWorldHint = true,
        });
        var budget = static (int? timeoutMs, int extraMs) =>
            McpLimits.BudgetFor((timeoutMs ?? ProtocolLimits.DefaultActionTimeoutMs) + extraMs);
        var scopeText = string.Join(", ", scope);
        var targetText = $"The target must be one element of an allowed process ({scopeText}).";

        Define<ClickParams>(
            "uix_click", "Click an element",
            $"Clicks an element. {targetText} auto uses the semantic action (Invoke, Toggle, select, MSAA/Java default action, CDP " +
            "page events) where possible, otherwise a real mouse click at the element (only if nothing covers it). Right/middle " +
            "button, double click, modifiers and offset need hardware input (or a CDP page).",
            [.. common,
             new ToolArgument("button", "left (default), right or middle."),
             new ToolArgument("clickCount", "1 (default) or 2 (double click).", 1, 1, 2),
             new ToolArgument("modifiers", "Keys held during the click: ctrl, shift, alt."),
             new ToolArgument("offset", "Click point { x, y } in physical pixels from the element's top-left corner (default: centre).")],
            annotations("Click an element"), p => budget(p.TimeoutMs, 0),
            (client, p, ct) => RunActionAsync("click", client.ActionClickAsync(p, ct), null),
            p => PrepareAction(p, p.ElementId, p.Selector, p.TimeoutMs, p.ProcessScope) with { TimeoutMs = p.TimeoutMs ?? ProtocolLimits.DefaultActionTimeoutMs, ProcessScope = scope },
            ServerSetArguments);

        Define<TypeParams>(
            "uix_type", "Type text into an element",
            $"Types text into an editable element (replaces its content by default). {targetText} The text is never echoed, " +
            "logged or returned. Password-like fields are refused unless the daemon allows sensitive input. Only type what the " +
            "user asked for.",
            [.. common,
             new ToolArgument("text", $"The text, 1-{ProtocolLimits.MaxTypeTextLength} UTF-16 units; newlines and tabs are typed as Enter/Tab where hardware input is used."),
             new ToolArgument("replace", "true (default): replace the content; false: append."),
             new ToolArgument("sensitive", "Treat the target as sensitive (like a password field) even if it does not say so.")],
            annotations("Type text into an element"), p => budget(p.TimeoutMs, p.Text.Length),
            (client, p, ct) => RunActionAsync("type", client.ActionTypeAsync(p, ct), p.Text.Length),
            p => PrepareAction(p, p.ElementId, p.Selector, p.TimeoutMs, p.ProcessScope) with { TimeoutMs = p.TimeoutMs ?? ProtocolLimits.DefaultActionTimeoutMs, ProcessScope = scope },
            ServerSetArguments);

        Define<SendKeysParams>(
            "uix_send_keys", "Send key chords",
            $"Focuses the element and sends key chords (real keyboard input to its window, which must come to the front; page " +
            $"events for CDP). {targetText} Grammar: chords separated by spaces, modifiers Ctrl/Shift/Alt joined with '+', keys " +
            "Enter Tab Esc Space Backspace Delete Insert Home End PageUp PageDown Up Down Left Right F1-F24 Apps Plus Minus Comma " +
            "Period, letters and digits, '*n' repeats (Tab*3). Text with punctuation goes through uix_type. Never sent: the Win " +
            "key, Alt+Tab, Ctrl+Esc, Ctrl+Alt+…",
            [.. common, new ToolArgument("keys", "Chords, e.g. \"Ctrl+A Delete\" or \"Tab*2 Enter\" (at most 256 characters).")],
            annotations("Send key chords"), p => budget(p.TimeoutMs, 0),
            (client, p, ct) => RunActionAsync("send keys to", client.ActionSendKeysAsync(p, ct), null),
            p => PrepareAction(p, p.ElementId, p.Selector, p.TimeoutMs, p.ProcessScope) with { TimeoutMs = p.TimeoutMs ?? ProtocolLimits.DefaultActionTimeoutMs, ProcessScope = scope },
            ServerSetArguments);

        Define<InvokeParams>(
            "uix_invoke", "Invoke an element",
            $"Runs the element's default action semantically (UIA Invoke, MSAA/Java default action; a click event for CDP), " +
            $"never with the mouse. {targetText} If the call opens a modal dialog the result says dispatched with TargetBusy.",
            common,
            annotations("Invoke an element"), p => budget(p.TimeoutMs, 0),
            (client, p, ct) => RunActionAsync("invoke", client.ActionInvokeAsync(p, ct), null),
            p => PrepareAction(p, p.ElementId, p.Selector, p.TimeoutMs, p.ProcessScope) with { TimeoutMs = p.TimeoutMs ?? ProtocolLimits.DefaultActionTimeoutMs, ProcessScope = scope },
            ServerSetArguments);

        Define<SelectParams>(
            "uix_select", "Select an item",
            $"Selects an item: either the target is the item itself (list item, option), or the target is a container (combo " +
            $"box, list, select) and itemText or itemNth names the item. {targetText}",
            [.. common,
             new ToolArgument("itemText", "Container target: the item with exactly this name (case-sensitive)."),
             new ToolArgument("itemNth", "Container target: the n-th selectable item (1-based).", Minimum: 1),
             new ToolArgument("additive", "Add to the selection (multi-select) instead of replacing it.")],
            annotations("Select an item"), p => budget(p.TimeoutMs, 0),
            (client, p, ct) => RunActionAsync("select", client.ActionSelectAsync(p, ct), null),
            p => PrepareAction(p, p.ElementId, p.Selector, p.TimeoutMs, p.ProcessScope) with { TimeoutMs = p.TimeoutMs ?? ProtocolLimits.DefaultActionTimeoutMs, ProcessScope = scope },
            ServerSetArguments);

        Define<FocusParams>(
            "uix_focus", "Focus an element",
            $"Gives the element the keyboard focus semantically (no mouse or keyboard input). {targetText}",
            common,
            annotations("Focus an element"), p => budget(p.TimeoutMs, 0),
            (client, p, ct) => RunActionAsync("focus", client.ActionFocusAsync(p, ct), null),
            p => PrepareAction(p, p.ElementId, p.Selector, p.TimeoutMs, p.ProcessScope) with { TimeoutMs = p.TimeoutMs ?? ProtocolLimits.DefaultActionTimeoutMs, ProcessScope = scope },
            ServerSetArguments);
    }

    /// <summary>Checks the common arguments; the caller then sets the MCP defaults and the server's <c>processScope</c>.</summary>
    private static T PrepareAction<T>(T parameters, string? elementId, string? selector, int? timeoutMs, IReadOnlyList<string>? processScope)
    {
        if (processScope is not null)
        {
            throw new ToolInputException("processScope is set by uix mcp itself (the processes it was started with); leave it out.");
        }

        if ((elementId is null) == (selector is null))
        {
            throw new ToolInputException("give exactly one of elementId or selector.");
        }

        CheckRange("timeoutMs", timeoutMs, 0, ProtocolLimits.MaxActionTimeoutMs);
        return parameters;
    }

    private static async Task<ToolResult> RunActionAsync(string verb, Task<ActionResult> call, int? textLength)
    {
        var result = await call.ConfigureAwait(false);
        return new ToolResult(ActionText.Result(verb, result, textLength), result);
    }
}
