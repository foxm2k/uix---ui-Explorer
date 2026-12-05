using Uix.Core.Selectors;

namespace Uix.Core.Drivers;

/// <summary>
/// A UI element as the selector engine sees it. Attribute reads work on a snapshot taken by the driver: they never
/// call into the target application (CLAUDE.md invariant 3 stays inside the driver).
/// </summary>
public interface INode
{
    /// <summary>Technology/driver that owns the node, e.g. <c>uia</c>.</summary>
    string Tech { get; }

    /// <summary>Canonical role (driver vocabulary).</summary>
    string Role { get; }

    /// <summary>Stable for the element's lifetime and unique per element (used to de-duplicate candidates).</summary>
    string Identity { get; }

    /// <summary>Value of a canonical attribute key; <c>null</c> = absent (compared as the empty string).</summary>
    string? GetAttribute(string key);

    /// <summary>Snapshot rectangle in physical screen pixels; <c>null</c> = the element has none (SPEC-PHASE2 §4.3).</summary>
    NodeBounds? Bounds { get; }

    /// <summary>The element is not visible on screen (e.g. scrolled away or in a minimised window).</summary>
    bool IsOffscreen { get; }

    /// <summary>
    /// Opaque platform window handle of the element itself (UIA: its <c>NativeWindowHandle</c>; a foreign entry root: the
    /// window it is attached to), 0 = none. The engine never interprets it; drivers use it to attach across technologies
    /// (SPEC-PHASE3 §3.4).
    /// </summary>
    long NativeWindow => 0;

    /// <summary>
    /// Keys of a namespace (e.g. <c>attr.id</c>) this element has a value for, so a model can list them (SPEC-PHASE3 §4.3).
    /// Empty for drivers without namespaces.
    /// </summary>
    IReadOnlyList<string> NamespacedKeys => [];

    /// <summary>
    /// For an entry root that is attached to a host element without a window of its own (SPEC-PHASE5 §4.2, OCR: any element with a
    /// rectangle): that host element (a node of the host tech); <c>null</c> = attached by <see cref="NativeWindow"/> (CDP, MSAA, Java)
    /// or no entry root. Chains and paths of foreign elements start with the host path down to this element.
    /// </summary>
    INode? AttachHost => null;
}

/// <summary>Whether a driver can work right now (SPEC-PHASE3 §3.1: missing prerequisites never stop the daemon).</summary>
/// <param name="Reason">Why it is not ready, with a hint (e.g. how to enable the Java Access Bridge).</param>
public sealed record DriverAvailability(bool IsReady, string? Reason = null)
{
    public static DriverAvailability Ready { get; } = new(true);

    public static DriverAvailability Unavailable(string reason) => new(false, reason);
}

/// <summary>A technology driver (SPEC §5.2: the driver gives roles and keys their meaning).</summary>
public interface IDriver
{
    string Tech { get; }

    DriverVocabulary Vocabulary { get; }

    /// <summary>Semantic check of one segment (unknown role → warning, unknown key → error). Pure, no UI calls.</summary>
    IEnumerable<SelectorDiagnostic> Check(Segment segment);

    /// <summary>The root the first segment is evaluated against (UIA: the desktop).</summary>
    ValueTask<INode> GetRootAsync(CancellationToken cancellationToken);

    /// <summary>How the generator builds selectors for this driver's elements (key priority, anchor, volatile values).</summary>
    GeneratorProfile Generation { get; }

    /// <summary>
    /// Path from the root down to and including <paramref name="node"/>, in the same tree view the searches use
    /// (UIA: Control View); consecutive entries are parent and child.
    /// </summary>
    ValueTask<IReadOnlyList<INode>> GetPathAsync(INode node, CancellationToken cancellationToken);

    /// <summary>
    /// Candidates for <paramref name="segment"/> below <paramref name="context"/>: its children
    /// (<see cref="Combinator.Child"/>) or all its descendants (<see cref="Combinator.Descendant"/>), in document order.
    /// The result may be a superset: the driver may pre-filter natively (e.g. exact <c>=</c> filters as UIA
    /// conditions), the engine re-checks role and every filter. A context that vanished yields no candidates; parts
    /// of the tree that did not respond (e.g. a hung application) are left out and named in <see cref="FindResult.Skipped"/>.
    /// </summary>
    ValueTask<FindResult> FindAsync(INode context, Segment segment, Combinator combinator, CancellationToken cancellationToken);

    /// <summary>
    /// Like <see cref="FindAsync(INode, Segment, Combinator, CancellationToken)"/>, but the candidates also carry the
    /// attributes in <paramref name="keys"/> that the driver only reads on demand (UIA: <c>labeledby</c>, one extra round
    /// trip per labelled element). The plain overload reads on-demand keys only for the segment's own filters. Used by the
    /// generator, which evaluates attribute sets locally on role-only candidates.
    /// </summary>
    ValueTask<FindResult> FindAsync(INode context, Segment segment, Combinator combinator, IReadOnlyCollection<string> keys, CancellationToken cancellationToken) =>
        FindAsync(context, segment, combinator, cancellationToken);

    /// <summary>Ready, or why not (a selector using this tech then gets <see cref="DiagnosticCodes.TechUnavailable"/>).</summary>
    DriverAvailability Availability => DriverAvailability.Ready;

    /// <summary>
    /// Whether this driver can attach to elements of <paramref name="hostTech"/> (SPEC-PHASE3 §4.2), i.e. whether a selector may
    /// switch from <paramref name="hostTech"/> to this tech. The host driver (UIA) attaches to nothing.
    /// </summary>
    bool CanAttachTo(string hostTech) => false;

    /// <summary>
    /// The entry roots of this driver below a host element of another tech (SPEC-PHASE3 §4.2): for
    /// <see cref="Combinator.Child"/> only those attached to <paramref name="host"/> itself, for
    /// <see cref="Combinator.Descendant"/> all attached anywhere in the host's window subtree (a host without its own window
    /// may have none; the engine then still searches nested hosts that have one). Entry roots are disjoint
    /// (never nested in each other); they are contexts, never matches. Unreachable content is named in
    /// <see cref="FindResult.Skipped"/>.
    /// </summary>
    ValueTask<FindResult> AttachAsync(INode host, Combinator combinator, CancellationToken cancellationToken) =>
        ValueTask.FromResult(FindResult.Empty);

    /// <summary>
    /// Host side of an attachment: this driver's element for a platform window handle (UIA: <c>ElementFromHandle</c>), i.e.
    /// the attach point of a foreign entry root; <c>null</c> if there is none (window gone, not a control element).
    /// </summary>
    ValueTask<INode?> FromNativeWindowAsync(long handle, CancellationToken cancellationToken) => ValueTask.FromResult<INode?>(null);
}

/// <param name="Candidates">In document order; may be a superset of the matches.</param>
/// <param name="Skipped">Human-readable names of unreachable parts (reported as a <c>PartialResult</c> warning).</param>
/// <param name="Containers">
/// Optional nesting of a <see cref="Combinator.Descendant"/> search: <c>Containers[i]</c> is the index of the nearest
/// candidate that contains candidate <c>i</c>, or -1 if none does; <c>null</c> = unknown. The matcher uses it to skip
/// contexts that lie inside another context (their descendants are already covered) and to keep document order.
/// Children (<see cref="Combinator.Child"/>) are never nested in each other, so it is ignored there.
/// </param>
public sealed record FindResult(IReadOnlyList<INode> Candidates, IReadOnlyList<string> Skipped, IReadOnlyList<int>? Containers = null)
{
    public static FindResult Empty { get; } = new([], [], []);

    public static FindResult Of(IReadOnlyList<INode> candidates) => new(candidates, []);
}

/// <summary>
/// Drivers by tech. The default tech (<c>uia</c>) is the host: the first segment's tech and the driver foreign drivers attach
/// to (SPEC-PHASE3 §3.1).
/// </summary>
public sealed class DriverRegistry
{
    private readonly Dictionary<string, IDriver> _drivers = new(StringComparer.OrdinalIgnoreCase);

    public DriverRegistry(IEnumerable<IDriver> drivers, string defaultTech)
    {
        ArgumentNullException.ThrowIfNull(drivers);
        ArgumentException.ThrowIfNullOrEmpty(defaultTech);
        foreach (var driver in drivers)
        {
            _drivers.Add(driver.Tech, driver);
        }

        if (!_drivers.ContainsKey(defaultTech))
        {
            throw new ArgumentException($"No driver for the default tech '{defaultTech}'.", nameof(defaultTech));
        }

        DefaultTech = defaultTech.ToLowerInvariant();
    }

    public string DefaultTech { get; }

    public IDriver Default => _drivers[DefaultTech];

    public IEnumerable<IDriver> All => _drivers.Values;

    public bool TryGet(string tech, out IDriver driver) => _drivers.TryGetValue(tech, out driver!);
}
