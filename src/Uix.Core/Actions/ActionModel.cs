using System.Text;
using Uix.Core.Drivers;

namespace Uix.Core.Actions;

/// <summary>The six actions of SPEC-PHASE4 §5.</summary>
public enum ActionKind
{
    Click,
    Type,
    SendKeys,
    Invoke,
    Select,
    Focus,
}

/// <summary>How an action is carried out (SPEC-PHASE4 §5.8). <see cref="Auto"/> is resolved before the dispatch.</summary>
public enum ActionMode
{
    Auto,
    Semantic,
    Hardware,
}

public enum ClickButton
{
    Left,
    Right,
    Middle,
}

/// <summary>A point in physical screen pixels, or an offset relative to an element's top-left corner.</summary>
public readonly record struct ActionPoint(int X, int Y);

/// <summary>
/// What a client asks for, driver-neutral. <see cref="Text"/> is the only secret: <see cref="ToString"/> never prints it
/// (CLAUDE.md invariant 19), and nothing in the daemon may log the request object itself either.
/// </summary>
public sealed record ActionRequest
{
    public required ActionKind Kind { get; init; }

    public ActionMode Mode { get; init; } = ActionMode.Auto;

    public ClickButton Button { get; init; } = ClickButton.Left;

    /// <summary>1 or 2.</summary>
    public int ClickCount { get; init; } = 1;

    public KeyModifiers Modifiers { get; init; }

    /// <summary>Click point relative to the element's top-left corner; <c>null</c> = its centre.</summary>
    public ActionPoint? Offset { get; init; }

    /// <summary><c>type</c>: the text (never logged, never part of a result or an error).</summary>
    public string? Text { get; init; }

    /// <summary><c>type</c>: replace the content (default) or append.</summary>
    public bool Replace { get; init; } = true;

    /// <summary>
    /// <c>type</c>: the caller marks the target as sensitive (in addition to what the driver reports). For the executor: whether the
    /// guard treated the target as sensitive (caller or driver).
    /// </summary>
    public bool Sensitive { get; init; }

    /// <summary><c>sendKeys</c>: the parsed key sequence.</summary>
    public KeySequence? Keys { get; init; }

    /// <summary><c>select</c> on a container: the item's exact name.</summary>
    public string? ItemText { get; init; }

    /// <summary><c>select</c> on a container: the item's 1-based position among the selectable items.</summary>
    public int? ItemNth { get; init; }

    /// <summary><c>select</c>: add to the selection instead of replacing it.</summary>
    public bool Additive { get; init; }

    /// <summary>Left button, single click, no modifiers, no offset: the only click with semantic equivalents in most drivers.</summary>
    public bool IsPlainClick => Kind == ActionKind.Click && Button == ClickButton.Left && ClickCount == 1 && Modifiers == KeyModifiers.None && Offset is null;

    /// <summary><c>select</c> names an item of a container (<see cref="ItemText"/> or <see cref="ItemNth"/>).</summary>
    public bool SelectsItemOfContainer => ItemText is not null || ItemNth is not null;

    /// <summary>Redacted: the text appears only as its length.</summary>
    public override string ToString()
    {
        var text = new StringBuilder($"{Kind} mode={Mode}");
        if (Kind == ActionKind.Click)
        {
            text.Append($" button={Button} clicks={ClickCount} modifiers={Modifiers}{(Offset is { } o ? $" offset={o.X},{o.Y}" : "")}");
        }

        if (Text is not null)
        {
            text.Append($" text=<redacted {Text.Length} chars> replace={Replace} sensitive={Sensitive}");
        }

        if (Keys is not null)
        {
            text.Append($" keys={Keys}");
        }

        if (SelectsItemOfContainer || Additive)
        {
            text.Append($" item={ItemText ?? ItemNth?.ToString(System.Globalization.CultureInfo.InvariantCulture)} additive={Additive}");
        }

        return text.ToString();
    }
}

/// <summary>
/// What a driver knows about an element for one <see cref="ActionRequest"/> (read in one round trip where possible,
/// SPEC-PHASE4 §6.1). The driver decides the semantic method and whether a hardware path exists; the planner and the
/// actionability rules are driver-neutral.
/// </summary>
public sealed record ActionTargetState
{
    public required bool IsEnabled { get; init; }

    public bool IsOffscreen { get; init; }

    public NodeBounds? Bounds { get; init; }

    /// <summary>Text input is possible (not read-only).</summary>
    public bool IsEditable { get; init; }

    /// <summary>The driver reports a secret field (UIA <c>IsPassword</c>, <c>input[type=password]</c>, …).</summary>
    public bool IsSensitive { get; init; }

    public bool IsFocusable { get; init; }

    /// <summary><c>null</c> = unknown.</summary>
    public bool? HasFocus { get; init; }

    /// <summary>Process of the element itself.</summary>
    public int ProcessId { get; init; }

    /// <summary>Opaque handle of the element's top-level window (0 = unknown); its process decides the policy (SPEC-PHASE4 §3.5).</summary>
    public long TopLevelWindow { get; init; }

    /// <summary>The driver's semantic method for this request (e.g. <c>uia.invoke</c>); <c>null</c> = none.</summary>
    public string? SemanticMethod { get; init; }

    /// <summary>
    /// The semantic method can block until a modal dialog closes and make the target unreachable meanwhile (probe P2: UIA
    /// <c>Invoke</c> on WinForms, JAB <c>doAccessibleActions</c>); <c>auto</c> then prefers hardware (SPEC-PHASE4 §5.8).
    /// </summary>
    public bool SemanticMayBlock { get; init; }

    /// <summary>The semantic method aims at a point (CDP <c>Input.dispatchMouseEvent</c>): it needs <c>receivesEvents</c> too.</summary>
    public bool SemanticTargetsPoint { get; init; }

    /// <summary>A hardware path exists for this request on this element (e.g. not for <c>invoke</c>/<c>focus</c>).</summary>
    public bool HardwarePossible { get; init; }

    /// <summary>
    /// <c>focus</c> has a hardware path: a click into the element (SPEC-PHASE5 §4.6, OCR text, which has no semantic focus).
    /// </summary>
    public bool FocusByClick { get; init; }

    /// <summary>
    /// The driver has no semantic actions at all (OCR): a request without a hardware path fails with <c>noSemanticEquivalent</c>
    /// in every mode, never with <c>unsupported</c> (SPEC-PHASE5 §4.6).
    /// </summary>
    public bool NoSemanticActions { get; init; }

    /// <summary>The element can be scrolled into view (an offscreen element is then not "not visible" yet).</summary>
    public bool CanScrollIntoView { get; init; }

    /// <summary>Why the request is not supported on this element at all (no semantic and no hardware path), for messages.</summary>
    public string? UnsupportedDetail { get; init; }

    /// <summary>
    /// The element is a command line that runs what is typed into it (SAP OK-code field, SPEC-PHASE6 §11.8): <c>type</c> and
    /// <c>sendKeys</c> into it need an extra policy flag (<c>actions.sap.allowOkCode</c>), otherwise <c>ActionDenied okCodeNotAllowed</c>.
    /// </summary>
    public bool IsCommandField { get; init; }

    /// <summary>
    /// URL of the document the element belongs to (CDP: its frame's document), for the policy's <c>allowedOrigins</c>
    /// (SPEC-PHASE4 §3.3); <c>null</c> = the driver has no URLs (UIA, MSAA, Java).
    /// </summary>
    public string? DocumentUrl { get; init; }

    /// <summary>URL of the page (top-level document) the element belongs to; <c>null</c> = no URLs (see <see cref="DocumentUrl"/>).</summary>
    public string? PageUrl { get; init; }
}

/// <param name="Mode">The resolved mode (never <see cref="ActionMode.Auto"/>).</param>
/// <param name="Method">The concrete implementation, e.g. <c>uia.invoke</c> or <c>sendInput.click</c>.</param>
public sealed record ActionPlan(ActionMode Mode, string Method)
{
    /// <summary>Semantic method that can block (warning <c>TargetBusy</c> if it does not return in time).</summary>
    public bool MayBlock { get; init; }
}

/// <summary>Outcome of one prerequisite (<c>ActionCheck</c> on the wire).</summary>
public sealed record ActionCheck(string Name, bool Passed, string? Detail = null);

/// <summary>Result of the driver's executor.</summary>
/// <param name="Dispatched">The call did not return within 1 s (e.g. a modal dialog); not an error.</param>
/// <param name="Verified">Outcome of a re-read where possible; <c>null</c> = not checkable.</param>
/// <param name="Activation">Hardware keyboard: how the window came to the front (<c>setForeground</c>, <c>click</c>, <c>titleBar</c>;
/// <c>null</c> = it already was), for the audit (SPEC-PHASE4 §5.9).</param>
public sealed record ActionExecution(bool Dispatched = false, bool? Verified = null, IReadOnlyList<string>? Warnings = null, string? Activation = null);

/// <summary>
/// Reads what an action needs to know about an element of this driver's tech (S19: for <c>dryRun</c> and the waiter). Pure
/// reads: never changes the target (no scrolling, no focus).
/// </summary>
public interface IActionableDriver
{
    string Tech { get; }

    /// <exception cref="ElementStaleException">The element is gone.</exception>
    ValueTask<ActionTargetState> ReadStateAsync(INode node, ActionRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Whether input at <paramref name="point"/> reaches the element: the hit-tested element there is the target or lies inside
    /// it, and – for hardware input – the window under the point belongs to the target's process (SPEC-PHASE4 §4.2
    /// <c>receivesEvents</c>). A semantic path that targets a point (CDP <c>Input.*</c>, <paramref name="mode"/>
    /// <see cref="ActionMode.Semantic"/>) only needs the page's own hit test: its events never pass through the OS windows.
    /// </summary>
    /// <param name="mode">The planned mode (never <see cref="ActionMode.Auto"/>).</param>
    ValueTask<bool> ReceivesEventsAsync(INode node, ActionTargetState state, ActionPoint point, ActionMode mode, CancellationToken cancellationToken);

    /// <summary>
    /// The current value of a text field for the recorder (SPEC-PHASE5 §6.2: the text comes from the field's value when the focus
    /// leaves it). Never reads a sensitive field (CLAUDE.md invariant 19): such a field answers <see cref="FieldValue.Secret"/>.
    /// Default: the driver has no readable value (the recorder then translates keystrokes of non-sensitive fields).
    /// </summary>
    /// <exception cref="ElementStaleException">The element is gone.</exception>
    ValueTask<FieldValue> ReadValueAsync(INode node, CancellationToken cancellationToken) => ValueTask.FromResult(FieldValue.Unsupported);
}

/// <summary>A field's value as <see cref="IActionableDriver.ReadValueAsync"/> reports it. <see cref="ToString"/> never shows it.</summary>
/// <param name="Supported">The driver could read a value (it may be empty).</param>
/// <param name="Value">The text; <c>null</c> unless <paramref name="Supported"/>.</param>
/// <param name="Sensitive">The field turned out to be sensitive; nothing was read.</param>
public sealed record FieldValue(bool Supported, string? Value, bool Sensitive = false)
{
    public static FieldValue Unsupported { get; } = new(false, null);

    public static FieldValue Secret { get; } = new(false, null, Sensitive: true);

    public static FieldValue Of(string? value) => new(true, value ?? "");

    public override string ToString() => Supported ? $"value <redacted {Value?.Length ?? 0} chars>" : Sensitive ? "sensitive" : "unsupported";
}

/// <summary>Carries out a planned action (semantic: the driver's thread model; hardware: the input thread). S20+.</summary>
public interface IActionExecutor
{
    ValueTask<ActionExecution> ExecuteAsync(INode node, ActionRequest request, ActionPlan plan, CancellationToken cancellationToken);
}

/// <summary>
/// The action started (or was about to) but could not be completed (→ <c>ActionFailed</c>, -32012). Never carries typed text.
/// </summary>
/// <param name="reason"><c>foregroundDenied</c>, <c>userInput</c>, <c>desktopLocked</c>, <c>pickerActive</c>, <c>driverError</c>,
/// <c>cancelled</c>, <c>verifyFailed</c>.</param>
/// <param name="partial">Parts of the action were already carried out (e.g. some chunks of <c>type</c>).</param>
public sealed class ActionFailedException(string reason, string message, bool partial = false, Exception? inner = null) : Exception(message, inner)
{
    public string Reason { get; } = reason;

    public bool Partial { get; } = partial;

    /// <summary>Hardware keyboard: how far the window activation got before the failure (for the audit).</summary>
    public string? Activation { get; init; }
}

/// <summary>
/// What hardware input needs from a driver besides reading state (S20): scrolling into view, keyboard focus inside the target's
/// window, the current value for checks and verification, and the dead title-bar points for activating a background window
/// (SPEC-PHASE4 §5.9, D1). Only executors of a daemon with actions provide it; these calls may change the target (scroll,
/// focus), so they are never used by <c>dryRun</c>.
/// </summary>
public interface IActionTargetControl
{
    /// <returns>Whether the element was scrolled (it supports scrolling into view).</returns>
    ValueTask<bool> ScrollIntoViewAsync(INode node, CancellationToken cancellationToken);

    /// <summary>Keyboard focus inside the element's window (UIA <c>SetFocus</c>); does not bring the window to the front (probe P1).</summary>
    /// <returns>Whether the element has the keyboard focus afterwards.</returns>
    ValueTask<bool> FocusAsync(INode node, CancellationToken cancellationToken);

    /// <summary>The element's text value, <c>null</c> if not readable. Never called for sensitive targets.</summary>
    ValueTask<string?> ReadValueAsync(INode node, CancellationToken cancellationToken);

    /// <summary>
    /// Points of the top-level window's title bar that are verifiably dead caption area (D1 step 4): the window reports
    /// <c>HTCAPTION</c> there, it is not covered, and the hit test returns the title bar itself, no child. Empty = none.
    /// </summary>
    ValueTask<IReadOnlyList<ActionPoint>> DeadCaptionPointsAsync(long topLevelWindow, CancellationToken cancellationToken);
}
