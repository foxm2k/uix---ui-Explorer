namespace Uix.Protocol.Dtos;

/// <summary>How an action is carried out (SPEC-PHASE4 §5.8). <c>auto</c> is resolved by the daemon before the dispatch.</summary>
public enum ActionMode
{
    Auto,
    Semantic,
    Hardware,
}

public enum MouseButton
{
    Left,
    Right,
    Middle,
}

/// <summary>A point or offset in physical pixels.</summary>
public sealed record Point(int X, int Y);

/// <summary>
/// <c>action.click</c> (SPEC-PHASE4 §5.2). Like every action: exactly one of <see cref="ElementId"/> or <see cref="Selector"/>
/// (checked by the server).
/// </summary>
public sealed record ClickParams
{
    /// <summary>Target element from an earlier response (a stale id fails at once; only a selector can wait for the element to appear).</summary>
    public string? ElementId { get; init; }

    /// <summary>Target selector; it must match exactly one element (waited for, SPEC-PHASE4 §4).</summary>
    public string? Selector { get; init; }

    /// <summary>How long to wait for an actionable target (default from the policy, else 5000; 0 = check once; at most 60000).</summary>
    public int? TimeoutMs { get; init; }

    /// <summary>Default <c>auto</c>.</summary>
    public ActionMode? Mode { get; init; }

    /// <summary>Resolve, wait and check everything, but do nothing (also on a read-only daemon).</summary>
    public bool? DryRun { get; init; }

    /// <summary>Narrows the daemon's process allowlist for this call (image names or full paths); never widens it.</summary>
    public IReadOnlyList<string>? ProcessScope { get; init; }

    /// <summary>Default <c>left</c>; other buttons need hardware input (or CDP input events).</summary>
    public MouseButton? Button { get; init; }

    /// <summary>1 (default) or 2.</summary>
    public int? ClickCount { get; init; }

    /// <summary>Held during the click: <c>ctrl</c>, <c>shift</c>, <c>alt</c>.</summary>
    public IReadOnlyList<string>? Modifiers { get; init; }

    /// <summary>Click point relative to the element's top-left corner (physical pixels); default: its centre.</summary>
    public Point? Offset { get; init; }
}

/// <summary><c>action.type</c> (SPEC-PHASE4 §5.3). The text never appears in logs, results or errors.</summary>
public sealed record TypeParams
{
    public string? ElementId { get; init; }

    public string? Selector { get; init; }

    public int? TimeoutMs { get; init; }

    public ActionMode? Mode { get; init; }

    public bool? DryRun { get; init; }

    public IReadOnlyList<string>? ProcessScope { get; init; }

    /// <summary>1 to 65536 UTF-16 code units.</summary>
    public required string Text { get; init; }

    /// <summary>Replace the content (default) or append.</summary>
    public bool? Replace { get; init; }

    /// <summary>Treat the target as sensitive (like a password field), in addition to what the driver reports.</summary>
    public bool? Sensitive { get; init; }

    /// <summary>Never prints the text (invariant 19), only its length.</summary>
    public override string ToString() =>
        $"TypeParams {{ ElementId = {ElementId}, Selector = {Selector}, Text = <redacted {Text?.Length ?? 0} chars>, Replace = {Replace}, Sensitive = {Sensitive}, DryRun = {DryRun} }}";
}

/// <summary><c>action.sendKeys</c> (SPEC-PHASE4 §5.4).</summary>
public sealed record SendKeysParams
{
    public string? ElementId { get; init; }

    public string? Selector { get; init; }

    public int? TimeoutMs { get; init; }

    public ActionMode? Mode { get; init; }

    public bool? DryRun { get; init; }

    public IReadOnlyList<string>? ProcessScope { get; init; }

    /// <summary>Chords separated by spaces, e.g. <c>Ctrl+A Delete Tab*2</c>; at most 256 characters.</summary>
    public required string Keys { get; init; }
}

/// <summary><c>action.invoke</c> (SPEC-PHASE4 §5.5): always semantic.</summary>
public sealed record InvokeParams
{
    public string? ElementId { get; init; }

    public string? Selector { get; init; }

    public int? TimeoutMs { get; init; }

    public ActionMode? Mode { get; init; }

    public bool? DryRun { get; init; }

    public IReadOnlyList<string>? ProcessScope { get; init; }
}

/// <summary>
/// <c>action.select</c> (SPEC-PHASE4 §5.6): on a container exactly one of <see cref="ItemText"/>/<see cref="ItemNth"/>; on an item
/// neither.
/// </summary>
public sealed record SelectParams
{
    public string? ElementId { get; init; }

    public string? Selector { get; init; }

    public int? TimeoutMs { get; init; }

    public ActionMode? Mode { get; init; }

    public bool? DryRun { get; init; }

    public IReadOnlyList<string>? ProcessScope { get; init; }

    /// <summary>Exact, case-sensitive name of the item.</summary>
    public string? ItemText { get; init; }

    /// <summary>1-based position among the selectable items.</summary>
    public int? ItemNth { get; init; }

    /// <summary>Add to the selection instead of replacing it.</summary>
    public bool? Additive { get; init; }
}

/// <summary><c>action.focus</c> (SPEC-PHASE4 §5.7): always semantic.</summary>
public sealed record FocusParams
{
    public string? ElementId { get; init; }

    public string? Selector { get; init; }

    public int? TimeoutMs { get; init; }

    public ActionMode? Mode { get; init; }

    public bool? DryRun { get; init; }

    public IReadOnlyList<string>? ProcessScope { get; init; }
}

/// <summary>Result of every action (SPEC-PHASE4 §5.1).</summary>
public sealed record ActionResult
{
    /// <summary>Something was done (false for <c>dryRun</c>).</summary>
    public required bool Executed { get; init; }

    public required bool DryRun { get; init; }

    public required NodeSummary Target { get; init; }

    /// <summary>The mode used (or planned), never <c>auto</c>.</summary>
    public required ActionMode Mode { get; init; }

    /// <summary>The implementation, e.g. <c>uia.invoke</c>, <c>sendInput.click</c>, <c>cdp.insertText</c>.</summary>
    public required string Method { get; init; }

    public required int WaitedMs { get; init; }

    /// <summary>The prerequisites checked for the target, in order.</summary>
    public required IReadOnlyList<ActionCheck> Checks { get; init; }

    /// <summary>A re-read confirmed the effect (value, selection, focus); absent = not checkable.</summary>
    public bool? Verified { get; init; }

    /// <summary>The action was triggered but its call had not returned after 1 s (e.g. it opened a modal dialog); not an error.</summary>
    public bool? Dispatched { get; init; }

    /// <summary><c>dryRun</c>: the policy rule the real action would violate (e.g. <c>actionsDisabled</c>, <c>notAllowlisted</c>); absent = allowed.</summary>
    public string? Policy { get; init; }

    /// <summary>E.g. <c>TargetBusy</c>, <c>VerifyMismatch</c>.</summary>
    public required IReadOnlyList<string> Warnings { get; init; }
}

/// <summary>One prerequisite of an action (SPEC-PHASE4 §4.2): <c>unique</c>, <c>visible</c>, <c>enabled</c>, <c>editable</c>, <c>stable</c>, …</summary>
public sealed record ActionCheck
{
    public required string Name { get; init; }

    public required bool Passed { get; init; }

    public string? Detail { get; init; }
}

/// <summary><c>error.data</c> of <c>ActionDenied</c>, <c>NotActionable</c> and <c>ActionFailed</c> (SPEC-PHASE4 §4.4).</summary>
public sealed record ActionErrorData
{
    /// <summary>E.g. <c>notAllowlisted</c>, <c>ambiguous</c>, <c>occluded</c>, <c>foregroundDenied</c>.</summary>
    public required string Reason { get; init; }

    /// <summary>Number of matches (<c>notFound</c>: 0, <c>ambiguous</c>: ≥ 2).</summary>
    public int? Count { get; init; }

    public int? WaitedMs { get; init; }

    /// <summary>Image name of the process that decided the policy.</summary>
    public string? Process { get; init; }

    /// <summary>Checks that did not pass in the last round.</summary>
    public IReadOnlyList<string>? Unmet { get; init; }

    /// <summary>Part of the action was carried out before it stopped (e.g. some of the text was typed).</summary>
    public bool? Partial { get; init; }

    /// <summary><c>ambiguous</c>: the first matches.</summary>
    public IReadOnlyList<NodeSummary>? Matches { get; init; }
}

/// <summary>The daemon's action policy as <c>system.hello</c> reports it (capability <c>actions</c>, SPEC-PHASE4 §3.2).</summary>
public sealed record ActionPolicyInfo
{
    /// <summary>Started with <c>--allow-actions</c>; otherwise only <c>dryRun</c> works.</summary>
    public required bool Enabled { get; init; }

    /// <summary>The process allowlist (entries as configured; <c>!</c> confirms a guarded process).</summary>
    public required IReadOnlyList<string> Processes { get; init; }

    /// <summary>Allowed modes: <c>semantic</c>, <c>hardware</c>.</summary>
    public required IReadOnlyList<string> Modes { get; init; }

    /// <summary>Drivers with actions, e.g. <c>uia</c>, <c>cdp</c>.</summary>
    public required IReadOnlyList<string> Techs { get; init; }

    /// <summary><c>deny</c> or <c>allow</c>.</summary>
    public required string SensitiveInput { get; init; }
}
