using Uix.Core.Selectors.Generation;

namespace Uix.Core.Drivers;

/// <summary>
/// Driver-specific rules for the selector generator (SPEC §5.5). The generator itself is driver-neutral; everything
/// that depends on the driver's vocabulary or platform quirks (e.g. UWP frame windows) is expressed here.
/// </summary>
public sealed record GeneratorProfile
{
    /// <summary>Keys tried on the target, in priority order (UIA: <c>aid, name, class</c>).</summary>
    public required IReadOnlyList<string> TargetKeys { get; init; }

    /// <summary>Keys the anchor always carries when present (UIA: <c>process</c>).</summary>
    public required IReadOnlyList<string> AnchorBaseKeys { get; init; }

    /// <summary>The anchor additionally carries the first stable one of these (UIA: <c>aid, class</c>, then <c>name</c>).</summary>
    public required IReadOnlyList<string> AnchorKeys { get; init; }

    /// <summary>Keys of the top-level segment when the anchor lies below it (UIA/UWP: <c>class</c> of the frame window).</summary>
    public IReadOnlyList<string> FrameKeys { get; init; } = [];

    /// <summary>
    /// Index of the anchor in the chain (top-level → target, root excluded). Default 0 = the top-level element.
    /// </summary>
    public Func<IReadOnlyList<INode>, int> FindAnchor { get; init; } = static _ => 0;

    /// <summary>
    /// Roles of label-like elements the generator may use as spatial anchors (SPEC-PHASE2 §5.1 step 4b; UIA: <c>text</c>).
    /// Empty = no spatial anchors.
    /// </summary>
    public IReadOnlyList<string> LabelRoles { get; init; } = [];

    /// <summary>Keys a spatial anchor is identified by, in priority order (UIA: <c>aid</c>, <c>name</c>).</summary>
    public IReadOnlyList<string> LabelKeys { get; init; } = [];

    /// <summary>Values that are unlikely to survive a restart (GUIDs, numbers, hashes) are never used as key.</summary>
    public Func<string, string, bool> IsVolatile { get; init; } = static (_, value) => ValueStability.LooksVolatile(value);

    /// <summary>A value worth using: present and not volatile.</summary>
    public bool IsStable(string key, string? value) => !string.IsNullOrEmpty(value) && !IsVolatile(key, value);

    /// <summary>Generic profile from a vocabulary: target keys = vocabulary keys, anchor at the top level.</summary>
    public static GeneratorProfile FromVocabulary(DriverVocabulary vocabulary) => new()
    {
        TargetKeys = vocabulary.Keys,
        AnchorBaseKeys = [],
        AnchorKeys = vocabulary.Keys,
    };
}
