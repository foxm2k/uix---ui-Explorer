using System.Text.Json.Nodes;

namespace Uix.Driver.Cdp;

/// <summary>
/// The only Chrome DevTools Protocol methods Uix may send (SPEC-PHASE3 §6, CLAUDE.md invariant 13): reading targets, the DOM,
/// layout and accessibility. <see cref="CdpConnection"/> refuses every other method before it reaches the wire, and a contract
/// test checks that the code names no other method. Never <c>Input.*</c>, <c>Page.navigate</c>, <c>Overlay.*</c>,
/// <c>Emulation.*</c> – highlights are drawn by Uix's own overlay.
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

    /// <summary>The allowlist.</summary>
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

    /// <summary>Domains that change what the user sees or does; never allowed, whatever the allowlist says.</summary>
    public static IReadOnlyList<string> ForbiddenDomains { get; } = ["Input", "Overlay", "Emulation"];

    /// <summary>Single methods that are never allowed (navigation and the like).</summary>
    public static IReadOnlyList<string> ForbiddenMethods { get; } = ["Page.navigate", "Page.reload", "Target.createTarget", "Target.closeTarget", "Browser.close"];

    /// <summary>Whether <paramref name="method"/> may be sent (allowlisted and not in a forbidden domain).</summary>
    public static bool IsAllowed(string method) =>
        Allowed.Contains(method) &&
        !ForbiddenMethods.Contains(method) &&
        !ForbiddenDomains.Any(d => method.StartsWith(d + ".", StringComparison.Ordinal));

    /// <summary>
    /// Checks a request before it is sent: an allowlisted method; <c>Runtime.evaluate</c> only with one of the fixed expressions,
    /// <c>throwOnSideEffect: true</c> and no other parameters than <c>returnByValue</c>; <c>Target.setAutoAttach</c> never pauses
    /// new targets (<c>waitForDebuggerOnStart: false</c>); <c>Target.attachToTarget</c> only in flat mode.
    /// </summary>
    /// <exception cref="CdpForbiddenException">The request is not allowed.</exception>
    public static void EnsureAllowed(string method, JsonObject? parameters)
    {
        if (!IsAllowed(method))
        {
            throw new CdpForbiddenException($"CDP method '{method}' is not on Uix's read-only allowlist.");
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

/// <summary>A CDP request outside the read-only allowlist (a bug in Uix, never sent).</summary>
public sealed class CdpForbiddenException(string message) : InvalidOperationException(message);
