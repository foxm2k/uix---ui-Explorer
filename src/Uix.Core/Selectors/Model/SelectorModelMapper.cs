using Uix.Core.Drivers;

namespace Uix.Core.Selectors.Model;

/// <summary>Creates models from an element chain and maps selector text onto them (SPEC §5.6 "Text → Panel").</summary>
public static class SelectorModelMapper
{
    public const string UnmappedSegment = "UnmappedSegment";
    public const string UnmappedFilter = "UnmappedFilter";
    public const string LooseMapping = "LooseMapping";
    public const string TargetNotMapped = "TargetNotMapped";

    /// <summary>
    /// Model of <paramref name="chain"/> (top-level → target) with nothing selected: every segment lists all known keys
    /// for which the element has a value, in canonical key order, with <c>=</c> and the element's value.
    /// </summary>
    public static SelectorModel Create(IReadOnlyList<INode> chain, IDriver driver)
    {
        ArgumentNullException.ThrowIfNull(chain);
        ArgumentNullException.ThrowIfNull(driver);
        var vocabulary = driver.Vocabulary;
        return new SelectorModel(chain.Select(node => new ModelSegment(
            Included: false,
            Tech: node.Tech,
            Role: vocabulary.CanonicalRole(node.Role),
            Nth: null,
            Attributes: vocabulary.Keys
                .Select(key => (Key: key, Value: node.GetAttribute(key)))
                .Where(a => !string.IsNullOrEmpty(a.Value))
                .Select(a => new ModelAttribute(a.Key, FilterOp.Equals, a.Value!, Included: false, Volatile: driver.Generation.IsVolatile(a.Key, a.Value!)))
                .ToArray())).ToArray());
    }

    /// <summary>
    /// Best-effort mapping of <paramref name="ast"/> onto the element's chain. First a strict mapping is searched: the last
    /// segment is the element itself, every segment matches its chain element (role and filters), <c>&gt;</c> means the
    /// parent, <c>&gt;&gt;</c> any ancestor (the nearest is preferred), and without a leading <c>&gt;&gt;</c> the first segment is
    /// the top-level element. If there is none, segments are mapped right to left by role alone, and whatever cannot be
    /// mapped is reported (<see cref="UnmappedSegment"/>, <see cref="UnmappedFilter"/> warnings).
    /// </summary>
    public static (SelectorModel Model, IReadOnlyList<SelectorDiagnostic> Diagnostics) Map(
        SelectorAst ast, IReadOnlyList<INode> chain, SelectorModel baseModel, IDriver driver)
    {
        ArgumentNullException.ThrowIfNull(ast);
        ArgumentNullException.ThrowIfNull(chain);
        ArgumentNullException.ThrowIfNull(baseModel);
        ArgumentNullException.ThrowIfNull(driver);
        var diagnostics = new List<SelectorDiagnostic>();
        var predicates = ast.Steps.Select(s => new SelectorMatcher.CompiledStep(new Step(Combinator.Descendant, s.Segment), driver, MatchOptions.Default)).ToArray();

        var mapping = new int[ast.Steps.Count];
        var failed = new HashSet<(int, int)>();
        if (!Strict(ast, chain, predicates, ast.Steps.Count - 1, chain.Count - 1, mapping, diagnostics, failed))
        {
            mapping = Loose(ast, chain, driver.Vocabulary);
            var whole = new TextSpan(ast.Steps[0].Segment.Span.Start, ast.Steps[^1].Segment.Span.End);
            diagnostics.Add(mapping[^1] == chain.Count - 1
                ? SelectorDiagnostic.Warning(LooseMapping,
                    "The selector does not match this element exactly; its segments were assigned by role, values from the text kept.", whole)
                : SelectorDiagnostic.Warning(TargetNotMapped,
                    "The last segment does not fit this element; the panel would describe a different element.", ast.Steps[^1].Segment.Span));
        }

        var model = baseModel.Cleared();
        for (var k = 0; k < ast.Steps.Count; k++)
        {
            var segment = ast.Steps[k].Segment;
            if (mapping[k] < 0)
            {
                diagnostics.Add(SelectorDiagnostic.Warning(UnmappedSegment,
                    $"Segment '{segment.Role}' matches no ancestor of the element; it is left out of the panel.", segment.Span));
                continue;
            }

            model = model.With(mapping[k], s => Apply(s, segment, driver, diagnostics));
        }

        return (model, diagnostics.OrderBy(d => d.Span.Start).ToArray());
    }

    private static ModelSegment Apply(ModelSegment target, Segment segment, IDriver driver, List<SelectorDiagnostic> diagnostics)
    {
        var vocabulary = driver.Vocabulary;
        var attributes = target.Attributes.ToList();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var filter in segment.Filters)
        {
            var key = vocabulary.CanonicalKey(filter.Key);
            if (!used.Add(key))
            {
                diagnostics.Add(SelectorDiagnostic.Warning(UnmappedFilter,
                    $"Only one filter per attribute fits the panel; the second '{key}' filter is left out.", filter.Span));
                continue;
            }

            var index = attributes.FindIndex(a => a.Key == key);
            // An explicit default threshold maps to "none" (the panel shows the default as an empty field).
            var threshold = filter is { Op: FilterOp.Fuzzy, Threshold: { } t } && t != FuzzySimilarity.DefaultThreshold ? t : (double?)null;
            var mapped = new ModelAttribute(key, filter.Op, filter.Value, Included: true, filter.CaseInsensitive,
                Volatile: index >= 0 && attributes[index].Volatile, Threshold: threshold);
            if (index >= 0)
            {
                attributes[index] = mapped;
            }
            else
            {
                attributes.Add(mapped); // e.g. [aid=""] on an element without AutomationId
            }
        }

        // Spatial anchors are taken over structurally (SPEC-PHASE2 §5.2): unchecked, without element; Validate shows whether they fit.
        var registry = new DriverRegistry([driver], driver.Tech);
        var anchors = segment.Anchors.Select(p => new ModelAnchor(p.Relation,
            p.Anchor is { } a ? SelectorFormatter.FormatAnchor(a, registry, driver.Tech) : p.AnchorText ?? "", p.MaxDistance, Included: true)).ToArray();
        return target with { Included = true, Nth = segment.Nth, Attributes = attributes, Anchors = anchors.Length > 0 ? anchors : null };
    }

    /// <summary>
    /// Backtracking search, right to left: step <paramref name="k"/> goes to a chain index ≤ <paramref name="upper"/>
    /// (the last step exactly to the element; before a <c>&gt;</c> exactly to the parent of the next step's element;
    /// before a <c>&gt;&gt;</c> to any ancestor, nearest first).
    /// </summary>
    /// <remarks><paramref name="failed"/> memoises (step, upper) pairs without a solution: O(steps · depth²) instead of exponential.</remarks>
    private static bool Strict(SelectorAst ast, IReadOnlyList<INode> chain, SelectorMatcher.CompiledStep[] predicates,
        int k, int upper, int[] mapping, List<SelectorDiagnostic> diagnostics, HashSet<(int, int)> failed)
    {
        if (k < 0)
        {
            return true;
        }

        if (failed.Contains((k, upper)))
        {
            return false;
        }

        var isLast = k == ast.Steps.Count - 1;
        var lowest = isLast || ast.Steps[k + 1].Combinator == Combinator.Child ? upper : 0;
        for (var i = upper; i >= lowest && i >= 0; i--)
        {
            if (k == 0 && ast.Steps[0].Combinator == Combinator.Child && i != 0)
            {
                continue; // without a leading '>>' the first segment is the top-level element
            }

            if (predicates[k].Matches(chain[i], diagnostics))
            {
                mapping[k] = i;
                if (Strict(ast, chain, predicates, k - 1, i - 1, mapping, diagnostics, failed))
                {
                    return true;
                }
            }
        }

        failed.Add((k, upper));
        return false;
    }

    /// <summary>Right to left by role only; unmatched segments get -1.</summary>
    private static int[] Loose(SelectorAst ast, IReadOnlyList<INode> chain, DriverVocabulary vocabulary)
    {
        var mapping = new int[ast.Steps.Count];
        var upper = chain.Count - 1;
        for (var k = ast.Steps.Count - 1; k >= 0; k--)
        {
            var segment = ast.Steps[k].Segment;
            mapping[k] = -1;
            for (var i = upper; i >= 0; i--)
            {
                if (segment.IsAnyRole || vocabulary.Comparer.Equals(vocabulary.CanonicalRole(segment.Role), chain[i].Role))
                {
                    mapping[k] = i;
                    upper = i - 1;
                    break;
                }
            }
        }

        return mapping;
    }
}
