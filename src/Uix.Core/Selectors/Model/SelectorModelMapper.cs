using Uix.Core.Drivers;

namespace Uix.Core.Selectors.Model;

/// <summary>Creates models from an element chain and maps selector text onto them (SPEC §5.6 "Text → Panel").</summary>
public static class SelectorModelMapper
{
    public const string UnmappedSegment = "UnmappedSegment";
    public const string UnmappedFilter = "UnmappedFilter";
    public const string LooseMapping = "LooseMapping";
    public const string TargetNotMapped = "TargetNotMapped";

    /// <summary>Most namespaced attributes (e.g. <c>attr.*</c>) listed per segment (SPEC-PHASE3 §4.3).</summary>
    public const int MaxNamespacedAttributes = 32;

    /// <summary>Longer namespaced values are left out of the model (they make poor selectors).</summary>
    public const int MaxNamespacedValueLength = 1024;

    /// <summary>
    /// Model of <paramref name="chain"/> (top-level → target) with nothing selected: every segment lists all known keys
    /// for which the element has a value, in canonical key order, with <c>=</c> and the element's value, followed by the
    /// element's namespaced attributes (alphabetically, at most <see cref="MaxNamespacedAttributes"/>).
    /// </summary>
    public static SelectorModel Create(IReadOnlyList<INode> chain, IDriver driver)
    {
        ArgumentNullException.ThrowIfNull(driver);
        return Create(chain, new DriverRegistry([driver], driver.Tech));
    }

    /// <summary>Like <see cref="Create(IReadOnlyList{INode}, IDriver)"/> for a chain across technologies (each node's own driver).</summary>
    public static SelectorModel Create(IReadOnlyList<INode> chain, DriverRegistry drivers)
    {
        ArgumentNullException.ThrowIfNull(chain);
        ArgumentNullException.ThrowIfNull(drivers);
        return new SelectorModel(chain.Select(node =>
        {
            var driver = DriverOf(drivers, node.Tech);
            var vocabulary = driver.Vocabulary;
            var fixedKeys = vocabulary.Keys
                .Select(key => (Key: key, Value: node.GetAttribute(key)))
                .Where(a => !string.IsNullOrEmpty(a.Value));
            var namespaced = node.NamespacedKeys
                .Select(vocabulary.CanonicalKey)
                .Where(key => vocabulary.IsNamespacedKey(key))
                .Distinct(vocabulary.Comparer)
                .Order(StringComparer.Ordinal)
                .Select(key => (Key: key, Value: node.GetAttribute(key)))
                .Where(a => a.Value is { Length: <= MaxNamespacedValueLength })
                .Take(MaxNamespacedAttributes);
            return new ModelSegment(
                Included: false,
                Tech: node.Tech,
                Role: vocabulary.CanonicalRole(node.Role),
                Nth: null,
                Attributes: fixedKeys.Concat(namespaced)
                    // An empty namespaced value (boolean HTML attribute such as 'disabled') is offered as presence filter.
                    .Select(a => a.Value!.Length == 0
                        ? new ModelAttribute(a.Key, FilterOp.Exists, "", Included: false)
                        : new ModelAttribute(a.Key, driver.Generation.OperatorFor(a.Key), a.Value!, Included: false, Volatile: driver.Generation.IsVolatile(a.Key, a.Value!)))
                    .ToArray());
        }).ToArray());
    }

    /// <summary>
    /// Best-effort mapping of <paramref name="ast"/> onto the element's chain. First a strict mapping is searched: the last
    /// segment is the element itself, every segment matches its chain element (tech, role and filters), <c>&gt;</c> means the
    /// parent, <c>&gt;&gt;</c> any ancestor (the nearest is preferred), and without a leading <c>&gt;&gt;</c> the first segment is
    /// the top-level element. If there is none, segments are mapped right to left by tech and role alone, and whatever cannot be
    /// mapped is reported (<see cref="UnmappedSegment"/>, <see cref="UnmappedFilter"/> warnings).
    /// </summary>
    public static (SelectorModel Model, IReadOnlyList<SelectorDiagnostic> Diagnostics) Map(
        SelectorAst ast, IReadOnlyList<INode> chain, SelectorModel baseModel, IDriver driver)
    {
        ArgumentNullException.ThrowIfNull(driver);
        return Map(ast, chain, baseModel, new DriverRegistry([driver], driver.Tech));
    }

    /// <summary>Like <see cref="Map(SelectorAst, IReadOnlyList{INode}, SelectorModel, IDriver)"/> across technologies.</summary>
    public static (SelectorModel Model, IReadOnlyList<SelectorDiagnostic> Diagnostics) Map(
        SelectorAst ast, IReadOnlyList<INode> chain, SelectorModel baseModel, DriverRegistry drivers)
    {
        ArgumentNullException.ThrowIfNull(ast);
        ArgumentNullException.ThrowIfNull(chain);
        ArgumentNullException.ThrowIfNull(baseModel);
        ArgumentNullException.ThrowIfNull(drivers);
        var diagnostics = new List<SelectorDiagnostic>();
        var stepDrivers = new IDriver[ast.Steps.Count];
        var inherited = drivers.DefaultTech;
        for (var k = 0; k < ast.Steps.Count; k++)
        {
            inherited = ast.Steps[k].Segment.Tech ?? inherited;
            stepDrivers[k] = DriverOf(drivers, inherited);
        }

        var predicates = ast.Steps.Select((s, k) => new SelectorMatcher.CompiledStep(new Step(Combinator.Descendant, s.Segment), stepDrivers[k], MatchOptions.Default)).ToArray();

        var mapping = new int[ast.Steps.Count];
        var failed = new HashSet<(int, int)>();
        if (!Strict(ast, chain, predicates, ast.Steps.Count - 1, chain.Count - 1, mapping, diagnostics, failed))
        {
            mapping = Loose(ast, chain, stepDrivers);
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

            var driver = stepDrivers[k];
            model = model.With(mapping[k], s => Apply(s, segment, driver, diagnostics));
        }

        return (model, diagnostics.OrderBy(d => d.Span.Start).ToArray());
    }

    private static IDriver DriverOf(DriverRegistry drivers, string tech) =>
        drivers.TryGet(tech, out var driver) ? driver : throw new NotSupportedException($"No driver for tech '{tech}'.");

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

            if (CrossTech.SameTech(chain[i].Tech, predicates[k].Driver.Tech) && predicates[k].Matches(chain[i], diagnostics))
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

    /// <summary>Right to left by tech and role only; unmatched segments get -1.</summary>
    private static int[] Loose(SelectorAst ast, IReadOnlyList<INode> chain, IDriver[] stepDrivers)
    {
        var mapping = new int[ast.Steps.Count];
        var upper = chain.Count - 1;
        for (var k = ast.Steps.Count - 1; k >= 0; k--)
        {
            var segment = ast.Steps[k].Segment;
            var vocabulary = stepDrivers[k].Vocabulary;
            mapping[k] = -1;
            for (var i = upper; i >= 0; i--)
            {
                if (!CrossTech.SameTech(chain[i].Tech, stepDrivers[k].Tech))
                {
                    continue;
                }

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
