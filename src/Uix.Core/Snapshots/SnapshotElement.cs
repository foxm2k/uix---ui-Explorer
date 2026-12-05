using Uix.Core.Drivers;

namespace Uix.Core.Snapshots;

/// <summary>States a snapshot line shows (SPEC-PHASE5 §5.2), in this order.</summary>
[Flags]
public enum SnapshotStates
{
    None = 0,
    Disabled = 1 << 0,
    Checked = 1 << 1,
    Selected = 1 << 2,
    Expanded = 1 << 3,
    Collapsed = 1 << 4,
    Focused = 1 << 5,
    Offscreen = 1 << 6,
    ReadOnly = 1 << 7,
    Password = 1 << 8,
}

/// <summary>
/// One element of a captured subtree before compaction (SPEC-PHASE5 §5.1). Drivers fill it from one bulk read; the snapshot code
/// never calls back into a driver, except through the id callback of <see cref="SnapshotRenderer"/>. <see cref="Tag"/> is opaque
/// (the daemon keeps the driver's handle there to register shown nodes).
/// </summary>
public sealed class SnapshotElement
{
    public required string Tech { get; init; }

    /// <summary>Role in the driver's vocabulary (open string, invariant 2).</summary>
    public required string Role { get; init; }

    public string? Name { get; init; }

    /// <summary>
    /// Current value; drivers set it only for editable fields that are not sensitive and never read it from password fields
    /// (invariant 19).
    /// </summary>
    public string? Value { get; init; }

    /// <summary>Name of the element's label (UIA <c>LabeledBy</c>), shown for elements without a name.</summary>
    public string? LabeledBy { get; init; }

    /// <summary>Image name of the owning process (shown on the root and where it changes).</summary>
    public string? Process { get; init; }

    /// <summary>Owning process id, 0 = unknown (then the nearest ancestor's applies).</summary>
    public int ProcessId { get; init; }

    public NodeBounds? Bounds { get; init; }

    public SnapshotStates States { get; init; }

    /// <summary>The driver counts the role as interactive (it gets an <c>elementId</c>, D9).</summary>
    public bool IsInteractive { get; init; }

    /// <summary>Opaque driver data (e.g. the handle used to register the element).</summary>
    public object? Tag { get; init; }

    public List<SnapshotElement> Children { get; } = [];

    public bool IsOffscreen => (States & SnapshotStates.Offscreen) != 0;

    /// <summary>Pre-order traversal of this element and all descendants.</summary>
    public IEnumerable<SnapshotElement> SelfAndDescendants()
    {
        var stack = new Stack<SnapshotElement>();
        stack.Push(this);
        while (stack.Count > 0)
        {
            var element = stack.Pop();
            yield return element;
            for (var i = element.Children.Count - 1; i >= 0; i--)
            {
                stack.Push(element.Children[i]);
            }
        }
    }

    public override string ToString() => $"{Tech}:{Role} \"{Name}\"";
}

/// <summary>An element after compaction: the kept children and, for long lists, how many were left out.</summary>
public sealed class CompactNode(SnapshotElement element)
{
    public SnapshotElement Element { get; } = element;

    public List<CompactNode> Children { get; } = [];

    /// <summary>Children left out of a long list (SPEC-PHASE5 §5.1: more than 50 → the first 20 plus one summary line).</summary>
    public int Omitted { get; set; }

    /// <summary>Most frequent role of the left-out children.</summary>
    public string? OmittedRole { get; set; }

    /// <summary>Number of nodes in this subtree (this one included, omitted list entries not).</summary>
    public int Count() => 1 + Children.Sum(c => c.Count());
}

/// <summary>What a snapshot reads besides the visible elements (SPEC-PHASE5 §5.1).</summary>
/// <param name="IncludeOffscreen">
/// Also elements that are not visible; otherwise drivers that read element by element may skip offscreen subtrees (CDP, the default
/// walk). The compaction drops offscreen elements in any case.
/// </param>
/// <param name="IncludeOcr">Also OCR lines of the root that no element names.</param>
/// <param name="ForeignBudget">
/// Time from the start of the capture for the stitched foreign parts and OCR (SPEC-PHASE5 §5.3: hung parts → <c>PartialResult</c>);
/// parts not done by then are left out with a warning instead of failing the whole snapshot. <c>null</c> = no own limit.
/// </param>
public sealed record SnapshotOptions(bool IncludeOffscreen = false, bool IncludeOcr = false, TimeSpan? ForeignBudget = null);

/// <summary>A driver's bulk read of a subtree (SPEC-PHASE5 §5.3).</summary>
/// <param name="Incomplete">The driver stopped early (node cap) or a part did not answer; the caller reports <c>PartialResult</c>.</param>
/// <param name="Shallow">
/// Only the root's direct children were read (UIA below the desktop: top-level windows only, so one hung app cannot block the read);
/// the router then stitches no foreign content either.
/// </param>
public sealed record SnapshotSubtree(SnapshotElement Root, bool Incomplete = false, bool Shallow = false);
