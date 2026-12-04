using System.Text.Json.Nodes;

namespace Uix.Driver.Cdp;

/// <summary>
/// The only Chrome DevTools Protocol methods Uix may send (CLAUDE.md invariant 13), in two tiers:
/// <list type="bullet">
/// <item><b>Read tier</b> (<see cref="Allowed"/>, SPEC-PHASE3 §6): targets, the DOM, layout and accessibility. Never <c>Input.*</c>.</item>
/// <item><b>Action tier</b> (<see cref="ActionAllowed"/>, SPEC-PHASE4 §6.2): <c>Input.dispatchMouseEvent/dispatchKeyEvent/insertText</c>,
/// <c>DOM.focus/scrollIntoViewIfNeeded/resolveNode</c>, <c>Runtime.releaseObject</c> and <c>Runtime.callFunctionOn</c> with a function
/// of <see cref="CdpActionFunctions"/> – only with a <see cref="CdpActionGrant"/>, which only the action executor of a daemon with
/// actions issues, for one action on one page.</item>
/// </list>
/// <see cref="CdpConnection"/> refuses every other method before it reaches the wire, and a contract test checks that the code names
/// no other method. Never, whatever the tier: navigation, closing or creating targets, <c>Overlay.*</c>, <c>Emulation.*</c>, drag and
/// touch events, free JavaScript.
/// </summary>
public static class CdpMethods
{
    public const string TargetGetTargets = "Target.getTargets";
    public const string TargetAttachToTarget = "Target.attachToTarget";

    /// <summary>Session-level: report out-of-process iframes as own sessions (flat mode, never paused).</summary>
    public const string TargetSetAutoAttach = "Target.setAutoAttach";
    public const string BrowserGetVersion = "Browser.getVersion";
    public const string BrowserGetWindowForTarget = "Browser.getWindowForTarget";
    public const string DomGetDocument = "DOM.getDocument";
    public const string DomDescribeNode = "DOM.describeNode";
    public const string DomGetBoxModel = "DOM.getBoxModel";
    public const string DomGetContentQuads = "DOM.getContentQuads";
    public const string DomGetNodeForLocation = "DOM.getNodeForLocation";
    public const string DomGetFrameOwner = "DOM.getFrameOwner";

    /// <summary>After a capture: <c>DOM.getDocument</c> switches the DOM agent on, which streams mutation events (load in the browser).</summary>
    public const string DomDisable = "DOM.disable";
    public const string DomSnapshotCaptureSnapshot = "DOMSnapshot.captureSnapshot";
    public const string AccessibilityGetPartialAXTree = "Accessibility.getPartialAXTree";
    public const string AccessibilityQueryAXTree = "Accessibility.queryAXTree";
    public const string PageGetLayoutMetrics = "Page.getLayoutMetrics";
    public const string PageGetFrameTree = "Page.getFrameTree";

    /// <summary>Only with a fixed expression from <see cref="CdpExpressions"/> and <c>throwOnSideEffect: true</c>.</summary>
    public const string RuntimeEvaluate = "Runtime.evaluate";

    // ---- Action tier (S21a): only with a CdpActionGrant ----

    /// <summary>Mouse events in CSS pixels of the main frame's viewport (no OS mouse; Chromium routes them into OOPIFs).</summary>
    public const string InputDispatchMouseEvent = "Input.dispatchMouseEvent";
    public const string InputDispatchKeyEvent = "Input.dispatchKeyEvent";
    public const string InputInsertText = "Input.insertText";
    public const string DomFocus = "DOM.focus";
    public const string DomScrollIntoViewIfNeeded = "DOM.scrollIntoViewIfNeeded";

    /// <summary>A remote object for <see cref="RuntimeCallFunctionOn"/>; released with <see cref="RuntimeReleaseObject"/>.</summary>
    public const string DomResolveNode = "DOM.resolveNode";

    /// <summary>Only with a function of <see cref="CdpActionFunctions"/>, word for word.</summary>
    public const string RuntimeCallFunctionOn = "Runtime.callFunctionOn";
    public const string RuntimeReleaseObject = "Runtime.releaseObject";

    /// <summary>The read tier.</summary>
    public static IReadOnlySet<string> Allowed { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        TargetGetTargets, TargetAttachToTarget, TargetSetAutoAttach,
        BrowserGetVersion, BrowserGetWindowForTarget,
        DomGetDocument, DomDescribeNode, DomGetBoxModel, DomGetContentQuads, DomGetNodeForLocation, DomGetFrameOwner, DomDisable,
        DomSnapshotCaptureSnapshot,
        AccessibilityGetPartialAXTree, AccessibilityQueryAXTree,
        PageGetLayoutMetrics, PageGetFrameTree,
        RuntimeEvaluate,
    };

    /// <summary>The action tier (SPEC-PHASE4 §6.2): only with a <see cref="CdpActionGrant"/>.</summary>
    public static IReadOnlySet<string> ActionAllowed { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        InputDispatchMouseEvent, InputDispatchKeyEvent, InputInsertText,
        DomFocus, DomScrollIntoViewIfNeeded, DomResolveNode,
        RuntimeCallFunctionOn, RuntimeReleaseObject,
    };

    /// <summary>Domains the read tier never touches (the action tier has the listed <c>Input.*</c> methods only).</summary>
    public static IReadOnlyList<string> ReadOnlyForbiddenDomains { get; } = ["Input", "Overlay", "Emulation"];

    /// <summary>Domains that change what the user sees; never allowed, whatever the tier.</summary>
    public static IReadOnlyList<string> ForbiddenDomains { get; } = ["Overlay", "Emulation"];

    /// <summary>Single methods that are never allowed, whatever the tier (navigation, targets, drag/touch/gesture input, IME).</summary>
    public static IReadOnlyList<string> ForbiddenMethods { get; } =
    [
        "Page.navigate", "Page.reload", "Target.createTarget", "Target.closeTarget", "Browser.close",
        "Input.dispatchDragEvent", "Input.dispatchTouchEvent", "Input.setIgnoreInputEvents", "Input.imeSetComposition",
        "Input.emulateTouchFromMouseEvent", "Input.setInterceptDrags", "Input.cancelDragging",
    ];

    /// <summary>Method prefixes that are never allowed (synthesized gestures).</summary>
    public static IReadOnlyList<string> ForbiddenPrefixes { get; } = ["Input.synthesize"];

    /// <summary>Mouse event types of the action tier (no wheel: scrolling goes through <see cref="DomScrollIntoViewIfNeeded"/>).</summary>
    public static IReadOnlySet<string> MouseEventTypes { get; } = new HashSet<string>(StringComparer.Ordinal) { "mouseMoved", "mousePressed", "mouseReleased" };

    public static IReadOnlySet<string> KeyEventTypes { get; } = new HashSet<string>(StringComparer.Ordinal) { "keyDown", "keyUp", "rawKeyDown", "char" };

    /// <summary>Editing commands a key event may carry (<c>type</c> with <c>replace</c>/append, SPEC-PHASE4 §5.3).</summary>
    public static IReadOnlySet<string> KeyCommands { get; } = new HashSet<string>(StringComparer.Ordinal) { "selectAll", "moveToEndOfDocument" };

    /// <summary>Whether <paramref name="method"/> is never allowed, whatever the tier.</summary>
    public static bool IsForbidden(string method) =>
        ForbiddenMethods.Contains(method) ||
        ForbiddenPrefixes.Any(p => method.StartsWith(p, StringComparison.Ordinal)) ||
        ForbiddenDomains.Any(d => method.StartsWith(d + ".", StringComparison.Ordinal));

    /// <summary>Whether <paramref name="method"/> may be sent without a grant (read tier, never <c>Input.*</c>).</summary>
    public static bool IsAllowed(string method) =>
        Allowed.Contains(method) &&
        !IsForbidden(method) &&
        !ReadOnlyForbiddenDomains.Any(d => method.StartsWith(d + ".", StringComparison.Ordinal));

    /// <summary>Whether <paramref name="method"/> belongs to the action tier (sent only with a valid grant).</summary>
    public static bool IsActionAllowed(string method) => ActionAllowed.Contains(method) && !IsForbidden(method);

    /// <summary>
    /// Checks a request before it is sent. Read tier: an allowlisted method; <c>Runtime.evaluate</c> only with one of the fixed
    /// expressions, <c>throwOnSideEffect: true</c> and no other parameters than <c>returnByValue</c>; <c>Target.setAutoAttach</c> never
    /// pauses new targets; <c>Target.attachToTarget</c> only in flat mode. Action tier: only with a live grant that covers the session,
    /// and only with the parameters an action needs (<see cref="CheckActionParameters"/>).
    /// </summary>
    /// <exception cref="CdpForbiddenException">The request is not allowed.</exception>
    public static void EnsureAllowed(string method, JsonObject? parameters, CdpActionGrant? grant = null, string? sessionId = null)
    {
        if (IsActionAllowed(method))
        {
            if (grant is null)
            {
                throw new CdpForbiddenException($"CDP method '{method}' acts on the page and needs an action grant (issued only for an action the ActionGuard allowed).");
            }

            grant.EnsureCovers(sessionId);
            CheckActionParameters(method, parameters);
            return;
        }

        if (!IsAllowed(method))
        {
            throw new CdpForbiddenException($"CDP method '{method}' is not on Uix's allowlist.");
        }

        if (method == TargetSetAutoAttach && parameters?["waitForDebuggerOnStart"]?.GetValue<bool>() != false)
        {
            throw new CdpForbiddenException("Target.setAutoAttach requires waitForDebuggerOnStart: false (Uix never pauses a page).");
        }

        if (method == TargetAttachToTarget && parameters?["flatten"]?.GetValue<bool>() != true)
        {
            throw new CdpForbiddenException("Target.attachToTarget requires flatten: true.");
        }

        if (method != RuntimeEvaluate)
        {
            return;
        }

        var expression = parameters?["expression"]?.GetValue<string>();
        if (expression is null || !CdpExpressions.All.Contains(expression))
        {
            throw new CdpForbiddenException("Runtime.evaluate is only allowed with one of Uix's fixed expressions.");
        }

        if (parameters!["throwOnSideEffect"]?.GetValue<bool>() != true)
        {
            throw new CdpForbiddenException("Runtime.evaluate requires throwOnSideEffect: true.");
        }

        if (parameters.Any(p => p.Key is not ("expression" or "throwOnSideEffect" or "returnByValue")))
        {
            throw new CdpForbiddenException("Runtime.evaluate accepts only expression, throwOnSideEffect and returnByValue.");
        }
    }

    /// <summary>
    /// The parameters an action-tier method may carry: mouse events only moved/pressed/released (no wheel), key events only the
    /// listed types and editing commands, node methods only by <c>backendNodeId</c>, <c>Runtime.callFunctionOn</c> only with a
    /// catalog function on an object and plain values as arguments.
    /// </summary>
    private static void CheckActionParameters(string method, JsonObject? parameters)
    {
        parameters ??= [];
        switch (method)
        {
            case InputDispatchMouseEvent:
                Only(method, parameters, "type", "x", "y", "modifiers", "button", "buttons", "clickCount", "pointerType");
                if (parameters["type"]?.GetValue<string>() is not { } mouseType || !MouseEventTypes.Contains(mouseType))
                {
                    throw new CdpForbiddenException("Input.dispatchMouseEvent: only mouseMoved, mousePressed and mouseReleased.");
                }

                if (parameters["pointerType"] is { } pointer && pointer.GetValue<string>() != "mouse")
                {
                    throw new CdpForbiddenException("Input.dispatchMouseEvent: only pointerType mouse.");
                }

                // No back/forward buttons (Chromium may turn them into history navigation, which invariant 13 forbids).
                if (parameters["button"] is { } mouseButton &&
                    (mouseButton is not JsonValue buttonValue || !buttonValue.TryGetValue<string>(out var buttonName) || buttonName is not ("none" or "left" or "middle" or "right")))
                {
                    throw new CdpForbiddenException("Input.dispatchMouseEvent: only the buttons none, left, middle and right.");
                }

                if (!InRange(parameters["buttons"], 0, 7) || !InRange(parameters["clickCount"], 0, 3))
                {
                    throw new CdpForbiddenException("Input.dispatchMouseEvent: buttons must be 0…7 (left, right, middle) and clickCount 0…3.");
                }

                break;
            case InputDispatchKeyEvent:
                Only(method, parameters, "type", "modifiers", "text", "unmodifiedText", "key", "code", "windowsVirtualKeyCode", "nativeVirtualKeyCode",
                    "autoRepeat", "isKeypad", "isSystemKey", "location", "commands");
                if (parameters["type"]?.GetValue<string>() is not { } keyType || !KeyEventTypes.Contains(keyType))
                {
                    throw new CdpForbiddenException("Input.dispatchKeyEvent: only keyDown, keyUp, rawKeyDown and char.");
                }

                if (parameters["commands"] is { } commands &&
                    (commands is not JsonArray list || list.Any(c => c?.GetValue<string>() is not { } command || !KeyCommands.Contains(command))))
                {
                    throw new CdpForbiddenException($"Input.dispatchKeyEvent: only the editing commands {string.Join(", ", KeyCommands)}.");
                }

                break;
            case InputInsertText:
                Only(method, parameters, "text");
                break;
            case DomFocus or DomScrollIntoViewIfNeeded:
                Only(method, parameters, "backendNodeId");
                RequireNode(method, parameters);
                break;
            case DomResolveNode:
                Only(method, parameters, "backendNodeId", "objectGroup");
                RequireNode(method, parameters);
                break;
            case RuntimeReleaseObject:
                Only(method, parameters, "objectId");
                break;
            case RuntimeCallFunctionOn:
                Only(method, parameters, "functionDeclaration", "objectId", "arguments", "returnByValue", "silent");
                if (parameters["functionDeclaration"]?.GetValue<string>() is not { } function || !CdpActionFunctions.All.Contains(function))
                {
                    throw new CdpForbiddenException("Runtime.callFunctionOn is only allowed with a function of Uix's fixed catalog (CdpActionFunctions).");
                }

                if (parameters["objectId"] is null)
                {
                    throw new CdpForbiddenException("Runtime.callFunctionOn needs the objectId of a resolved node.");
                }

                if (parameters["arguments"] is { } arguments &&
                    (arguments is not JsonArray values || values.Any(a => a is not JsonObject value || value.Count != 1 || value["value"] is JsonObject or JsonArray || !value.ContainsKey("value"))))
                {
                    throw new CdpForbiddenException("Runtime.callFunctionOn: arguments may only be plain values.");
                }

                break;
        }
    }

    /// <summary>Absent, or an integer within [min, max].</summary>
    private static bool InRange(JsonNode? value, int min, int max) =>
        value is null || (value is JsonValue number && number.TryGetValue<int>(out var n) && n >= min && n <= max);

    private static void Only(string method, JsonObject parameters, params string[] names)
    {
        if (parameters.FirstOrDefault(p => !names.Contains(p.Key)) is { Key: { } extra })
        {
            throw new CdpForbiddenException($"{method} does not accept '{extra}' from Uix.");
        }
    }

    private static void RequireNode(string method, JsonObject parameters)
    {
        if (parameters["backendNodeId"] is null)
        {
            throw new CdpForbiddenException($"{method} needs a backendNodeId.");
        }
    }
}

/// <summary>
/// The fixed functions Uix may run in a page with <c>Runtime.callFunctionOn</c> (SPEC-PHASE4 §6.2, CLAUDE.md invariant 13): the
/// whole catalog, word for word (a contract test keeps a copy). Nothing else is ever executed in a page.
/// </summary>
public static class CdpActionFunctions
{
    /// <summary>
    /// <c>this</c> = an <c>option</c>: selects it in its <c>select</c> (with <c>additive</c> and a multiple select: adds it to the
    /// selection, otherwise replaces it), fires <c>input</c> and <c>change</c> on the select (bubbling) and returns whether the option
    /// is selected afterwards. A disabled option or one outside a select is left alone (<c>false</c>).
    /// </summary>
    public const string SelectOption =
        "function (additive) { const select = this.closest('select'); if (!select || this.disabled) { return false; } " +
        "if (!additive || !select.multiple) { for (const option of select.options) { if (option !== this) { option.selected = false; } } } " +
        "this.selected = true; select.dispatchEvent(new Event('input', { bubbles: true })); " +
        "select.dispatchEvent(new Event('change', { bubbles: true })); return this.selected; }";

    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal) { SelectOption };
}

/// <summary>
/// Permission to send action-tier commands (SPEC-PHASE4 §6.2) for one action on one page: issued only by the CDP action executor –
/// which exists only in a daemon with <c>--allow-actions</c> and runs only after the <c>ActionGuard</c> – for the sessions of the
/// target page (and its out-of-process iframes), and revoked when the action ends (<see cref="Dispose"/>). A connection refuses
/// action-tier commands without a live grant or for another session.
/// </summary>
public sealed class CdpActionGrant : IDisposable
{
    private readonly HashSet<string> _sessions;
    private int _revoked;

    internal CdpActionGrant(string endpointKey, IEnumerable<string> sessions)
    {
        EndpointKey = endpointKey;
        _sessions = new HashSet<string>(sessions, StringComparer.Ordinal);
    }

    /// <summary>The browser the grant is for.</summary>
    public string EndpointKey { get; }

    public bool IsRevoked => Volatile.Read(ref _revoked) != 0;

    /// <summary>Revokes the grant: no further action command passes.</summary>
    public void Dispose() => Interlocked.Exchange(ref _revoked, 1);

    /// <exception cref="CdpForbiddenException">Revoked, or the session is not one of the grant's page.</exception>
    internal void EnsureCovers(string? sessionId)
    {
        if (IsRevoked)
        {
            throw new CdpForbiddenException("The action grant was revoked (the action ended).");
        }

        if (sessionId is null || !_sessions.Contains(sessionId))
        {
            throw new CdpForbiddenException("The action grant does not cover this DevTools session (only the target page and its frames).");
        }
    }
}

/// <summary>The fixed, side-effect-free expressions Uix evaluates (SPEC-PHASE3 §6); nothing else is ever evaluated.</summary>
public static class CdpExpressions
{
    /// <summary>
    /// Viewport metrics of a page, read fresh per evaluation: <c>[devicePixelRatio, visualViewport.offsetLeft,
    /// visualViewport.offsetTop, visualViewport.scale, visibilityState, innerWidth, innerHeight]</c> (probe §14.3).
    /// </summary>
    public const string ViewportMetrics =
        "[devicePixelRatio, visualViewport.offsetLeft, visualViewport.offsetTop, visualViewport.scale, document.visibilityState, innerWidth, innerHeight]";

    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal) { ViewportMetrics };
}

/// <summary>A CDP request outside the allowlist, or an action-tier request without a valid grant (a bug in Uix, never sent).</summary>
public sealed class CdpForbiddenException(string message) : InvalidOperationException(message);
