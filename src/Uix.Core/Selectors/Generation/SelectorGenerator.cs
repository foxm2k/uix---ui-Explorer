using Uix.Core.Drivers;
using Uix.Core.Selectors.Model;

namespace Uix.Core.Selectors.Generation;

/// <summary>The element cannot be addressed by a selector (the root itself).</summary>
public sealed class UnaddressableElementException(string message) : Exception(message);

/// <summary>How the generated selector became unique (for diagnostics and tests).</summary>
public enum GenerationStrategy
{
    /// <summary>Anchor plus attributes of the target.</summary>
    Attributes,

    /// <summary>An ancestor with stable attributes was added between anchor and target.</summary>
    IntermediateAnchor,

    /// <summary>A spatial anchor (a unique label next to the target) instead of <c>:nth</c> (SPEC-PHASE2 §5.1 step 4b).</summary>
    SpatialAnchor,

    /// <summary>Last resort: <c>:nth(n)</c>.</summary>
    Nth,
}

/// <param name="Chain">The element's chain (top-level → target), parallel to <see cref="SelectorModel.Segments"/>.</param>
/// <param name="Unique">The final selector was validated and matches exactly the target.</param>
/// <param name="Alternatives">Up to three further unique selectors (other attribute choices).</param>
public sealed record GenerationResult(
    SelectorModel Model,
    IReadOnlyList<INode> Chain,
    string Text,
    bool Unique,
    IReadOnlyList<string> Alternatives,
    GenerationStrategy Strategy);

/// <summary>
/// Generates a selector for one element (SPEC §5.5):
/// <list type="number">
/// <item>Anchor: the top-level segment with the profile's base keys (UIA: <c>process</c>) plus the first stable anchor key
/// (UIA: <c>aid</c> or <c>class</c>); the profile can move it below a frame window (UWP). If the anchor matches several
/// windows, further stable keys (<c>name</c>) narrow it.</item>
/// <item>Target: attribute sets in priority order (single keys, role only, pairs, triple); only stable values are used.
/// The candidates under the anchor are fetched <b>once</b> per role and every set is evaluated locally – no desktop scan.</item>
/// <item>If no set is unique, the nearest ancestor with a stable attribute becomes an intermediate anchor.</item>
/// <item>Step 4b (SPEC-PHASE2 §5.1): a unique label next to the target becomes a spatial anchor (<c>:right-of</c>, <c>:below</c>, …),
/// unique if possible, else with <c>:nth(1)</c> when the target is the nearest match.</item>
/// <item>Last resort: <c>:nth(n)</c> (on the anchor too, if it is ambiguous).</item>
/// <item>The result is always validated with a full evaluation that stops at the second match.</item>
/// </list>
/// </summary>
public static class SelectorGenerator
{
    public const int MaxAlternatives = 3;

    /// <summary>An intermediate-anchor key that matches more contexts than this is too weak to be worth the searches.</summary>
    public const int MaxIntermediateContexts = 10;

    /// <summary>Labels nearest to the target that step 4b tries.</summary>
    public const int MaxSpatialAnchors = 5;

    public static async Task<GenerationResult> GenerateAsync(INode target, DriverRegistry drivers, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(drivers);
        if (!drivers.TryGet(target.Tech, out _))
        {
            throw new NotSupportedException($"No driver for tech '{target.Tech}'.");
        }

        // Across technologies: host path to the attach point, then the foreign path (SPEC-PHASE3 §5.1).
        var (root, chain) = await CrossTech.GetChainAsync(target, drivers, cancellationToken).ConfigureAwait(false);
        return await new Run(drivers, root, chain, cancellationToken).ExecuteAsync().ConfigureAwait(false);
    }

    /// <remarks>
    /// Every chain element is handled by its own driver and profile (SPEC-PHASE3 §5.2): the anchor (top-level window) by the
    /// host profile, the target and its attribute sets by the target's. Searches go through <see cref="CrossTech.FindAsync"/>, so
    /// a context of the host tech reaches foreign candidates through the entry roots.
    /// </remarks>
    private sealed class Run(DriverRegistry drivers, INode root, IReadOnlyList<INode> chain, CancellationToken ct)
    {
        private readonly GeneratorProfile _profile = DriverOf(drivers, chain[^1]).Generation;
        private readonly GeneratorProfile _anchorProfile = DriverOf(drivers, chain[0]).Generation;
        private readonly Dictionary<string, IReadOnlyList<INode>> _candidates = new(StringComparer.Ordinal);
        private readonly List<SelectorDiagnostic> _ignored = [];
        private SelectorModel _model = SelectorModelMapper.Create(chain, drivers);

        private int Target => chain.Count - 1;

        private IDriver Driver(int index) => DriverOf(drivers, chain[index]);

        private GeneratorProfile ProfileOf(INode node) => DriverOf(drivers, node).Generation;

        public async Task<GenerationResult> ExecuteAsync()
        {
            // The anchor rule (UWP frame → content window) only looks at the host part of the chain.
            var hostPart = chain.TakeWhile(n => CrossTech.SameTech(n.Tech, chain[0].Tech)).ToArray();
            var anchor = Math.Clamp(_anchorProfile.FindAnchor(hostPart), 0, Math.Min(Target, hostPart.Length - 1));
            if (anchor > 0)
            {
                Include(0, StableKeys(chain[0], _anchorProfile.FrameKeys));
            }

            var anchorKeys = AnchorKeys(chain[anchor]);
            Include(anchor, anchorKeys);
            var contexts = await MatchPrefixAsync(anchor).ConfigureAwait(false);

            // An ambiguous anchor (two windows of the same app) is narrowed with further stable keys, e.g. the title.
            foreach (var key in _anchorProfile.AnchorKeys.Where(k => !anchorKeys.Contains(k) && _anchorProfile.IsStable(k, chain[anchor].GetAttribute(k))))
            {
                if (contexts.Count <= 1)
                {
                    break;
                }

                Include(anchor, [.. anchorKeys, key]);
                var narrowed = await MatchPrefixAsync(anchor).ConfigureAwait(false);
                if (narrowed.Count < contexts.Count && Contains(narrowed, chain[anchor]))
                {
                    anchorKeys = [.. anchorKeys, key];
                    contexts = narrowed;
                }
                else
                {
                    Include(anchor, anchorKeys);
                }
            }

            var strategy = GenerationStrategy.Attributes;
            var alternatives = new List<string>();
            if (anchor == Target)
            {
                if (contexts.Count != 1 || !Contains(contexts, chain[anchor]))
                {
                    await IncludeAnchorNthAsync(anchor, anchorKeys).ConfigureAwait(false);
                    strategy = GenerationStrategy.Nth;
                }
            }
            else
            {
                var sets = CandidateSets(chain[Target]);
                var evaluations = await EvaluateAsync(contexts, anchor, Target, sets).ConfigureAwait(false);
                var unique = evaluations.Where(e => e.Count == 1 && e.ContainsTarget).ToList();
                if (unique.Count > 0)
                {
                    Include(Target, unique[0].Keys);
                    alternatives.AddRange(unique.Skip(1).Take(MaxAlternatives).Select(u => TextWith(Target, u.Keys)));
                }
                else if (contexts.Count > 1 && await UniqueInOwnAnchorAsync(anchor, sets).ConfigureAwait(false) is { } own)
                {
                    // Unique within its own window, only the window is ambiguous: :nth on the anchor suffices.
                    Include(Target, own.Keys);
                    await IncludeAnchorNthAsync(anchor, anchorKeys).ConfigureAwait(false);
                    strategy = GenerationStrategy.Nth;
                }
                else if (_profile.SpatialBeforeIntermediate && contexts.Count == 1 && Contains(contexts, chain[anchor]) &&
                         await TrySpatialAnchorAsync(anchor, evaluations).ConfigureAwait(false))
                {
                    strategy = GenerationStrategy.SpatialAnchor; // OCR: a neighbouring word first (SPEC-PHASE5 §4.5)
                }
                else if (await TryIntermediateAnchorAsync(contexts, anchor, sets).ConfigureAwait(false))
                {
                    strategy = GenerationStrategy.IntermediateAnchor;
                }
                else if (!_profile.SpatialBeforeIntermediate && contexts.Count == 1 && Contains(contexts, chain[anchor]) &&
                         await TrySpatialAnchorAsync(anchor, evaluations).ConfigureAwait(false))
                {
                    strategy = GenerationStrategy.SpatialAnchor;
                }
                else if (evaluations.Where(e => e.ContainsTarget && e.Position >= 1).OrderBy(e => e.Count).FirstOrDefault() is { } best)
                {
                    // Last resort: the most selective set that still finds the target, plus its position.
                    Include(Target, best.Keys, best.Position);
                    if (contexts.Count > 1)
                    {
                        await IncludeAnchorNthAsync(anchor, anchorKeys).ConfigureAwait(false);
                    }

                    strategy = GenerationStrategy.Nth;
                }
                else
                {
                    // The target is not among the candidates (e.g. not a control element, or its subtree did not respond):
                    // never invent a position that would point at another element. The validation reports "not unique".
                    Include(Target, sets[0]);
                }
            }

            var built = SelectorModelBuilder.Build(_model, drivers);
            var isUnique = false;
            if (built.Ast is { } ast)
            {
                var check = await SelectorMatcher.MatchAsync(ast, drivers, MatchOptions.Default with { StopAfter = 2 }, ct).ConfigureAwait(false);
                isUnique = check.Matches.Count == 1 && check.Matches[0].Identity == chain[Target].Identity;
            }

            return new GenerationResult(_model, chain, built.Text, isUnique, alternatives, strategy);
        }

        private async Task<Evaluation?> UniqueInOwnAnchorAsync(int anchor, IReadOnlyList<string[]> sets) =>
            (await EvaluateAsync([chain[anchor]], anchor, Target, sets).ConfigureAwait(false)).FirstOrDefault(e => e.Count == 1 && e.ContainsTarget);

        /// <summary>The nearest ancestor (between anchor and target) with a stable key that makes the target unique below it.</summary>
        private async Task<bool> TryIntermediateAnchorAsync(IReadOnlyList<INode> contexts, int anchor, IReadOnlyList<string[]> sets)
        {
            for (var i = Target - 1; i > anchor; i--)
            {
                foreach (var key in StableKeys(chain[i], ProfileOf(chain[i]).TargetKeys))
                {
                    ct.ThrowIfCancellationRequested();
                    var middle = await MatchNodesAsync(contexts, anchor, i, [key]).ConfigureAwait(false);
                    if (!Contains(middle, chain[i]) || middle.Count > MaxIntermediateContexts)
                    {
                        continue;
                    }

                    var evaluations = await EvaluateAsync(middle, i, Target, sets).ConfigureAwait(false);
                    if (evaluations.FirstOrDefault(e => e.Count == 1 && e.ContainsTarget) is { } unique)
                    {
                        Include(i, [key]);
                        Include(Target, unique.Keys);
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Step 4b: labels (profile's label roles with a stable label key, unique in the target's context) are tried nearest
        /// first, each in the relation order <c>right-of, below, left-of, above, near</c>, with the target's role and the
        /// most selective attribute set that still finds it. The first pair that makes the target unique wins; otherwise
        /// the first pair where the target is the nearest match, with <c>:nth(1)</c>. One extra search per label role.
        /// </summary>
        private async Task<bool> TrySpatialAnchorAsync(int anchor, IReadOnlyList<Evaluation> evaluations)
        {
            var target = chain[Target];
            if (_profile.LabelRoles.Count == 0 || !SpatialGeometry.HasUsableBounds(target))
            {
                return false;
            }

            var context = chain[anchor];
            var labels = await LabelCandidatesAsync(context, target).ConfigureAwait(false);
            if (labels.Count == 0)
            {
                return false;
            }

            var keys = evaluations.Where(e => e.ContainsTarget && e.Position >= 1)
                .OrderBy(e => e.Count).ThenBy(e => e.Keys.Length).Select(e => e.Keys).FirstOrDefault() ?? [];
            var predicate = Predicate(Target, keys);
            var candidates = (await CandidatesAsync(context, anchor, Target).ConfigureAwait(false))
                .Where(c => predicate.Matches(c, _ignored) && SpatialGeometry.HasUsableBounds(c)).ToArray();
            (Label Label, SpatialRelation Relation)? fallback = null;
            foreach (var label in labels)
            {
                foreach (var relation in SpatialRelations.GeneratorOrder)
                {
                    ct.ThrowIfCancellationRequested();
                    if (SpatialGeometry.BestDistance(target, [label.Node], relation, null) is null)
                    {
                        continue;
                    }

                    var ranked = candidates
                        .Select((c, i) => (Node: c, Order: i, Distance: SpatialGeometry.BestDistance(c, [label.Node], relation, null)))
                        .Where(c => c.Distance is not null)
                        .OrderBy(c => c.Distance).ThenBy(c => c.Order)
                        .ToArray();
                    if (ranked.Length == 1 && ranked[0].Node.Identity == target.Identity)
                    {
                        IncludeSpatial(label, relation, keys, nth: null);
                        return true;
                    }

                    if (fallback is null && ranked.Length > 1 && ranked[0].Node.Identity == target.Identity)
                    {
                        fallback = (label, relation);
                    }
                }
            }

            if (fallback is { } best)
            {
                IncludeSpatial(best.Label, best.Relation, keys, nth: 1);
                return true;
            }

            return false;
        }

        /// <summary>Label elements unique in <paramref name="context"/> by a stable label key, nearest to the target first.</summary>
        private async Task<List<Label>> LabelCandidatesAsync(INode context, INode target)
        {
            var labels = new List<Label>();
            var driver = Driver(Target);
            foreach (var role in _profile.LabelRoles)
            {
                var segment = new Segment(null, role, [], null, default, default);
                var nodes = (await CrossTech.FindAsync(driver, context, segment, Combinator.Descendant, _profile.LabelKeys, ct).ConfigureAwait(false)).Result.Candidates
                    .Where(n => driver.Vocabulary.Comparer.Equals(n.Role, driver.Vocabulary.CanonicalRole(role)))
                    .ToArray();
                foreach (var node in nodes)
                {
                    if (node.Identity == target.Identity || !SpatialGeometry.HasUsableBounds(node) ||
                        node.Bounds!.Value.Contains(target.Bounds!.Value) || target.Bounds!.Value.Contains(node.Bounds!.Value))
                    {
                        continue;
                    }

                    foreach (var key in _profile.LabelKeys)
                    {
                        var value = node.GetAttribute(key);
                        if (_profile.IsStable(key, value) && nodes.Count(n => _profile.ValueMatches(key, n.GetAttribute(key), value!)) == 1)
                        {
                            labels.Add(new Label(node, role, key, value!, SpatialGeometry.Gap(target.Bounds!.Value, node.Bounds!.Value)));
                            break;
                        }
                    }
                }
            }

            return labels.OrderBy(l => l.Gap).Take(MaxSpatialAnchors).ToList();
        }

        private void IncludeSpatial(Label label, SpatialRelation relation, string[] keys, int? nth)
        {
            var anchorAst = new SelectorAst([new Step(Combinator.Descendant, new Segment(null, label.Role,
                [new Filter(label.Key, _profile.OperatorFor(label.Key), label.Value, false, default, default, default)], null, default, default))]);
            var text = SelectorFormatter.FormatAnchor(anchorAst, drivers, Driver(Target).Tech);
            Include(Target, keys, nth);
            _model = _model.With(Target, s => s with { Anchors = [new ModelAnchor(relation, text, null, Included: true, label.Node)] });
        }

        /// <summary>
        /// <c>:nth</c> on the anchor; <c>:nth</c> counts per context, so a frame segment above it (UWP) gets its own position too
        /// (two identical frames would otherwise both yield their n-th content window).
        /// </summary>
        private async Task IncludeAnchorNthAsync(int anchor, string[] anchorKeys)
        {
            var previous = PreviousIncluded(anchor);
            var context = previous < 0 ? root : chain[previous];
            var evaluation = (await EvaluateAsync([context], previous, anchor, [anchorKeys]).ConfigureAwait(false))[0];
            Include(anchor, anchorKeys, Math.Max(1, evaluation.Position));

            if (previous >= 0)
            {
                var frameKeys = _model.Segments[previous].Attributes.Where(a => a.Included).Select(a => a.Key).ToArray();
                var frame = (await EvaluateAsync([root], PreviousIncluded(previous), previous, [frameKeys]).ConfigureAwait(false))[0];
                Include(previous, frameKeys, Math.Max(1, frame.Position));
            }
        }

        /// <summary>Counts per attribute set below <paramref name="contexts"/>; candidates are fetched once per context.</summary>
        private async Task<List<Evaluation>> EvaluateAsync(IReadOnlyList<INode> contexts, int previous, int index, IReadOnlyList<string[]> sets)
        {
            var perContext = new List<(INode Context, IReadOnlyList<INode> Candidates)>(contexts.Count);
            foreach (var context in contexts)
            {
                perContext.Add((context, await CandidatesAsync(context, previous, index).ConfigureAwait(false)));
            }

            var own = previous < 0 ? root : chain[previous];
            var result = new List<Evaluation>(sets.Count);
            foreach (var keys in sets)
            {
                var predicate = Predicate(index, keys);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var position = 0;
                foreach (var (context, candidates) in perContext)
                {
                    var n = 0;
                    foreach (var candidate in candidates)
                    {
                        if (!predicate.Matches(candidate, _ignored))
                        {
                            continue;
                        }

                        n++;
                        seen.Add(candidate.Identity);
                        if (position == 0 && context.Identity == own.Identity && candidate.Identity == chain[index].Identity)
                        {
                            position = n;
                        }
                    }
                }

                result.Add(new Evaluation(keys, seen.Count, seen.Contains(chain[index].Identity), position));
            }

            return result;
        }

        /// <summary>Nodes matching chain[index] with <paramref name="keys"/>; the keys go to the driver as native filters.</summary>
        private async Task<IReadOnlyList<INode>> MatchNodesAsync(IReadOnlyList<INode> contexts, int previous, int index, string[] keys)
        {
            var predicate = Predicate(index, keys);
            var combinator = previous == index - 1 ? Combinator.Child : Combinator.Descendant;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<INode>();
            foreach (var context in contexts)
            {
                ct.ThrowIfCancellationRequested();
                var found = (await CrossTech.FindAsync(Driver(index), context, predicate.Segment, combinator, null, ct).ConfigureAwait(false)).Result;
                foreach (var candidate in found.Candidates)
                {
                    if (predicate.Matches(candidate, _ignored) && seen.Add(candidate.Identity))
                    {
                        result.Add(candidate);
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Candidates of chain[<paramref name="index"/>]'s role below a context, with the combinator the built selector will use
        /// (<c>&gt;</c> for direct neighbours), so counts and <c>:nth</c> positions match the final evaluation. Cached.
        /// </summary>
        private async Task<IReadOnlyList<INode>> CandidatesAsync(INode context, int previous, int index)
        {
            var combinator = previous == index - 1 ? Combinator.Child : Combinator.Descendant;
            var cacheKey = $"{context.Identity}|{index}|{combinator}";
            if (!_candidates.TryGetValue(cacheKey, out var candidates))
            {
                ct.ThrowIfCancellationRequested();
                var segment = new Segment(null, _model.Segments[index].Role, [], null, default, default);
                // On-demand keys (UIA: labeledby) only if the element has a value for them: the sets are evaluated locally.
                var keys = StableKeys(chain[index], ProfileOf(chain[index]).TargetKeys);
                candidates = (await CrossTech.FindAsync(Driver(index), context, segment, combinator, keys, ct).ConfigureAwait(false)).Result.Candidates;
                _candidates[cacheKey] = candidates;
            }

            return candidates;
        }

        private async Task<IReadOnlyList<INode>> MatchPrefixAsync(int index)
        {
            var ast = SelectorModelBuilder.ToAst(_model, index)!;
            return (await SelectorMatcher.MatchAsync(ast, drivers, MatchOptions.Default, ct).ConfigureAwait(false)).Matches;
        }

        private SelectorMatcher.CompiledStep Predicate(int index, string[] keys)
        {
            var node = chain[index];
            var profile = ProfileOf(node);
            var filters = keys.Select(k => new Filter(k, profile.OperatorFor(k), node.GetAttribute(k) ?? "", false, default, default, default)).ToArray();
            var segment = new Segment(null, _model.Segments[index].Role, filters, null, default, default);
            return new SelectorMatcher.CompiledStep(new Step(Combinator.Descendant, segment), Driver(index), MatchOptions.Default);
        }

        /// <summary>Single keys in priority order, then role only, then pairs, then all three (SPEC §5.5: minimal set).</summary>
        private List<string[]> CandidateSets(INode node)
        {
            var stable = StableKeys(node, _profile.TargetKeys);
            var sets = stable.Select(k => new[] { k }).ToList();
            sets.Add([]);
            for (var i = 0; i < stable.Length; i++)
            {
                for (var j = i + 1; j < stable.Length; j++)
                {
                    sets.Add([stable[i], stable[j]]);
                }
            }

            if (stable.Length >= 3)
            {
                sets.Add(stable);
            }

            return sets;
        }

        private string[] AnchorKeys(INode node)
        {
            var keys = _anchorProfile.AnchorBaseKeys.Where(k => !string.IsNullOrEmpty(node.GetAttribute(k))).ToList();
            if (_anchorProfile.AnchorKeys.FirstOrDefault(k => !keys.Contains(k) && _anchorProfile.IsStable(k, node.GetAttribute(k))) is { } extra)
            {
                keys.Add(extra);
            }

            return [.. keys];
        }

        private string[] StableKeys(INode node, IEnumerable<string> keys) =>
            keys.Where(k => ProfileOf(node).IsStable(k, node.GetAttribute(k))).ToArray();

        private void Include(int index, IReadOnlyCollection<string> keys, int? nth = null) =>
            _model = _model.With(index, s => s.WithAttributes(a => a with { Included = keys.Contains(a.Key) }) with { Included = true, Nth = nth });

        private string TextWith(int index, string[] keys)
        {
            var saved = _model;
            Include(index, keys);
            var text = SelectorModelBuilder.Build(_model, drivers).Text;
            _model = saved;
            return text;
        }

        private int PreviousIncluded(int index)
        {
            for (var i = index - 1; i >= 0; i--)
            {
                if (_model.Segments[i].Included)
                {
                    return i;
                }
            }

            return -1;
        }

        private static bool Contains(IReadOnlyList<INode> nodes, INode node) => nodes.Any(n => n.Identity == node.Identity);
    }

    private static IDriver DriverOf(DriverRegistry drivers, INode node) =>
        drivers.TryGet(node.Tech, out var driver) ? driver : throw new NotSupportedException($"No driver for tech '{node.Tech}'.");

    /// <param name="Position">1-based position of the target among the matches in its own context (0 = not found there).</param>
    private sealed record Evaluation(string[] Keys, int Count, bool ContainsTarget, int Position);

    private sealed record Label(INode Node, string Role, string Key, string Value, double Gap);
}
