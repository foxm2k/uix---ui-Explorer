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

/// <summary>Drivers by tech. In v1 only <c>uia</c> exists; it is the default tech of the first segment.</summary>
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
