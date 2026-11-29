using System.Globalization;
using System.Text.RegularExpressions;
using Uix.Core.Drivers;

namespace Uix.Core.Selectors;

/// <param name="RegexTimeout">Match timeout per <c>=~</c> evaluation, so expensive patterns cannot block the daemon.</param>
/// <param name="StopAfter">Stop as soon as the last segment has this many matches (e.g. 2 for a uniqueness check).</param>
public sealed record MatchOptions(TimeSpan RegexTimeout, int? StopAfter = null)
{
    public static readonly TimeSpan DefaultRegexTimeout = TimeSpan.FromMilliseconds(200);

    public static MatchOptions Default { get; } = new(DefaultRegexTimeout);
}

/// <param name="Matches">Matches of the last segment in document order, de-duplicated.</param>
/// <param name="SegmentCandidates">Number of (de-duplicated) matches after each segment.</param>
/// <param name="Diagnostics">Runtime findings, e.g. <see cref="DiagnosticCodes.RegexTimeout"/>.</param>
public sealed record MatchResult(
    IReadOnlyList<INode> Matches,
    IReadOnlyList<int> SegmentCandidates,
    IReadOnlyList<SelectorDiagnostic> Diagnostics);

/// <summary>
/// Evaluates a checked selector left to right (SPEC §5.5): every segment turns the previous matches (contexts) into a new
/// candidate set, de-duplicated by <see cref="INode.Identity"/> in document order. The driver supplies candidates
/// (possibly pre-filtered natively); role, all filters and <c>:nth</c> are applied here, so the semantics live in one place.
/// <list type="bullet">
/// <item>Absent attributes compare as the empty string.</item>
/// <item><c>~=</c> compares by similarity (<see cref="FuzzySimilarity"/>); it is never delegated to the driver.</item>
/// <item><c>:nth(n)</c> picks the n-th match per context.</item>
/// <item>A regex that exceeds <see cref="MatchOptions.RegexTimeout"/> counts as "no match" and is disabled for the rest of
/// the evaluation (one <see cref="DiagnosticCodes.RegexTimeout"/> warning), which bounds its total cost.</item>
/// </list>
/// </summary>
public static class SelectorMatcher
{
    public static async Task<MatchResult> MatchAsync(
        SelectorAst ast, DriverRegistry drivers, MatchOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ast);
        ArgumentNullException.ThrowIfNull(drivers);
        options ??= MatchOptions.Default;

        var plan = Compile(ast, drivers, options);
        var diagnostics = new List<SelectorDiagnostic>();
        var counts = new List<int>(plan.Count);

        IReadOnlyList<INode> contexts = [await plan[0].Driver.GetRootAsync(cancellationToken).ConfigureAwait(false)];
        IReadOnlyList<int>? nesting = [-1];
        for (var stepIndex = 0; stepIndex < plan.Count; stepIndex++)
        {
            var step = plan[stepIndex];
            if (contexts.Count == 0)
            {
                counts.Add(0);
                continue;
            }

            var run = new StepRun(step, stepIndex == plan.Count - 1 ? options.StopAfter : null, diagnostics, cancellationToken);
            if (step.Combinator == Combinator.Descendant)
            {
                await run.DescendantsAsync(contexts, nesting).ConfigureAwait(false);
            }
            else
            {
                await run.ChildrenAsync(contexts, nesting).ConfigureAwait(false);
            }

            if (run.Skipped.Count > 0)
            {
                var skipped = run.Skipped;
                var names = string.Join("; ", skipped.Distinct(StringComparer.Ordinal).Take(3)) + (skipped.Count > 3 ? "; …" : "");
                diagnostics.Add(SelectorDiagnostic.Warning(DiagnosticCodes.PartialResult,
                    $"{skipped.Count} part(s) of the tree did not respond and were skipped, so the matches may be incomplete: {names}",
                    step.Segment.Span));
            }

            counts.Add(run.Next.Count);
            contexts = run.Next;
            nesting = run.NextNesting;
        }

        return new MatchResult(contexts, counts, diagnostics);
    }

    /// <summary>
    /// Evaluation of one segment over all contexts. Besides the matches it tracks their nesting (index of the nearest match
    /// that contains a match, -1 = none) as long as it is known, so the next segment can
    /// <list type="bullet">
    /// <item>skip <c>&gt;&gt;</c> searches below contexts that lie inside another context (without <c>:nth</c> their
    /// descendants are already covered), which also keeps the matches in strict document order, and</item>
    /// <item>place the children of nested contexts (<c>&gt;</c>) at their document position inside the outer context.</item>
    /// </list>
    /// </summary>
    private sealed class StepRun(CompiledStep step, int? limit, List<SelectorDiagnostic> diagnostics, CancellationToken cancellationToken)
    {
        private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
        private readonly List<int> _nesting = [];
        private bool _nestingKnown = true;

        public List<INode> Next { get; } = [];

        public List<string> Skipped { get; } = [];

        /// <summary>Nesting of <see cref="Next"/>, <c>null</c> if unknown.</summary>
        public IReadOnlyList<int>? NextNesting => _nestingKnown ? _nesting : null;

        private bool Full => Next.Count >= limit;

        public async Task DescendantsAsync(IReadOnlyList<INode> contexts, IReadOnlyList<int>? nesting)
        {
            // Without :nth the descendants of a nested context are a subset of its container's: search outer contexts only.
            var skipNested = step.Segment.Nth is null && nesting is not null;
            var searched = 0;
            var disjoint = true;
            for (var i = 0; i < contexts.Count && !Full; i++)
            {
                var nested = nesting is null || nesting[i] >= 0;
                if (skipNested && nested)
                {
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                var found = await FindAsync(contexts[i]).ConfigureAwait(false);
                disjoint &= !nested;
                searched++;
                Accept(found, found.Containers is { } c && c.Count == found.Candidates.Count ? c : null, inherited: -1);
            }

            // Results of overlapping searches have an unknown relation to each other.
            _nestingKnown &= searched <= 1 || disjoint;
        }

        public async Task ChildrenAsync(IReadOnlyList<INode> contexts, IReadOnlyList<int>? nesting)
        {
            var nestedUnder = new Dictionary<int, List<int>>();
            if (nesting is not null)
            {
                for (var i = 0; i < contexts.Count; i++)
                {
                    if (nesting[i] >= 0 && nesting[i] < i)
                    {
                        (nestedUnder.TryGetValue(nesting[i], out var list) ? list : nestedUnder[nesting[i]] = []).Add(i);
                    }
                }
            }
            else
            {
                _nestingKnown = contexts.Count <= 1;
            }

            // The children of a nested context belong right after the child of its container that contains it ("anchor").
            // Anchors are resolved lazily (when their container is emitted, so early exit saves them) and best effort:
            // a nested context that vanished or does not answer simply has no anchor.
            var anchors = new Dictionary<int, string?>();
            async Task<string?> AnchorAsync(int j)
            {
                if (anchors.TryGetValue(j, out var known))
                {
                    return known;
                }

                string? anchor = null;
                try
                {
                    var path = await step.Driver.GetPathAsync(contexts[j], cancellationToken).ConfigureAwait(false);
                    var container = contexts[nesting![j]].Identity;
                    for (var k = 0; k < path.Count - 1; k++)
                    {
                        if (path[k].Identity == container)
                        {
                            anchor = path[k + 1].Identity;
                            break;
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    // e.g. the element vanished or its application hangs: its children go after the container's
                }

                anchors[j] = anchor;
                return anchor;
            }

            for (var i = 0; i < contexts.Count && !Full; i++)
            {
                if (nesting is null || nesting[i] < 0 || nesting[i] >= i)
                {
                    await EmitChildrenAsync(i, inherited: -1).ConfigureAwait(false);
                }
            }

            async Task EmitChildrenAsync(int index, int inherited)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Full)
                {
                    return;
                }

                var found = await FindAsync(contexts[index]).ConfigureAwait(false);
                var inner = nestedUnder.GetValueOrDefault(index) ?? [];
                var pending = new List<int>(inner);
                foreach (var j in inner)
                {
                    await AnchorAsync(j).ConfigureAwait(false);
                }

                await AcceptChildrenAsync(found, inherited, inner.Count == 0 ? null : async (candidate, accepted) =>
                {
                    foreach (var j in inner)
                    {
                        if (pending.Contains(j) && anchors.GetValueOrDefault(j) == candidate.Identity)
                        {
                            pending.Remove(j);
                            await EmitChildrenAsync(j, accepted >= 0 ? accepted : inherited).ConfigureAwait(false);
                        }
                    }
                }).ConfigureAwait(false);

                foreach (var j in pending)
                {
                    if (Full)
                    {
                        return;
                    }

                    await EmitChildrenAsync(j, inherited).ConfigureAwait(false); // anchor not found: after the container's children
                }
            }
        }

        private async Task<FindResult> FindAsync(INode context)
        {
            var found = await step.Driver.FindAsync(context, step.Segment, step.Combinator, cancellationToken).ConfigureAwait(false);
            Skipped.AddRange(found.Skipped);
            return found;
        }

        /// <summary>Accepts the matches of one <c>&gt;&gt;</c> search; <paramref name="containers"/> maps them to their nearest matching container.</summary>
        private void Accept(FindResult found, IReadOnlyList<int>? containers, int inherited)
        {
            if (containers is null && found.Candidates.Count > 0)
            {
                _nestingKnown = false;
            }

            var accepted = new int[found.Candidates.Count];
            var position = 0;
            for (var c = 0; c < found.Candidates.Count && !Full; c++)
            {
                accepted[c] = TryAccept(found.Candidates[c], ref position, containers is null ? inherited : ContainerOf(c));
                if (step.Segment.Nth is { } nth && position >= nth)
                {
                    break; // the n-th match of this context is decided
                }
            }

            int ContainerOf(int c)
            {
                for (var p = containers[c]; p >= 0 && p < c; p = containers[p])
                {
                    if (accepted[p] >= 0)
                    {
                        return accepted[p];
                    }
                }

                return inherited;
            }
        }

        /// <summary>
        /// Accepts the matches among the children of one context. Children are siblings, never nested in each other;
        /// after each child <paramref name="afterCandidate"/> may emit the children of nested contexts it contains.
        /// </summary>
        private async Task AcceptChildrenAsync(FindResult found, int inherited, Func<INode, int, Task>? afterCandidate)
        {
            var position = 0;
            foreach (var candidate in found.Candidates)
            {
                if (Full)
                {
                    return;
                }

                var nthDecided = step.Segment.Nth is { } nth && position >= nth;
                var index = nthDecided ? -1 : TryAccept(candidate, ref position, inherited);
                if (afterCandidate is null)
                {
                    if (step.Segment.Nth is { } n && position >= n)
                    {
                        return;
                    }

                    continue;
                }

                await afterCandidate(candidate, index).ConfigureAwait(false);
            }
        }

        /// <returns>Index of the candidate in <see cref="Next"/>, or -1 if it was not accepted.</returns>
        private int TryAccept(INode candidate, ref int position, int container)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!step.Matches(candidate, diagnostics))
            {
                return -1;
            }

            position++;
            if (step.Segment.Nth is { } nth && position != nth)
            {
                return -1;
            }

            if (!_seen.Add(candidate.Identity))
            {
                _nestingKnown = false; // reached through two contexts
                return -1;
            }

            Next.Add(candidate);
            _nesting.Add(container);
            return Next.Count - 1;
        }
    }

    private static List<CompiledStep> Compile(SelectorAst ast, DriverRegistry drivers, MatchOptions options)
    {
        if (ast.Steps.Count == 0)
        {
            throw new ArgumentException("The selector has no segments.", nameof(ast));
        }

        var plan = new List<CompiledStep>(ast.Steps.Count);
        var inherited = drivers.DefaultTech;
        foreach (var step in ast.Steps)
        {
            var tech = step.Segment.Tech ?? inherited;
            if (!drivers.TryGet(tech, out var driver))
            {
                throw new NotSupportedException($"No driver for tech '{tech}'.");
            }

            if (!string.Equals(tech, inherited, StringComparison.OrdinalIgnoreCase))
            {
                throw new NotSupportedException($"Switching from '{inherited}' to '{tech}' is reserved for Phase 3 (SPEC §5.3).");
            }

            plan.Add(new CompiledStep(step, driver, options));
            inherited = tech;
        }

        return plan;
    }

    /// <summary>Role and filter check of one segment (also used by the generator to evaluate candidates locally).</summary>
    internal sealed class CompiledStep
    {
        private readonly string _role;
        private readonly StringComparison _roleComparison;
        private readonly CompiledFilter[] _filters;

        public CompiledStep(Step step, IDriver driver, MatchOptions options)
        {
            Segment = step.Segment;
            Combinator = step.Combinator;
            Driver = driver;
            var vocabulary = driver.Vocabulary;
            _role = vocabulary.CanonicalRole(Segment.Role);
            _roleComparison = vocabulary.CaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            _filters = Segment.Filters.Select(f => new CompiledFilter(f, vocabulary.CanonicalKey(f.Key), options.RegexTimeout)).ToArray();
        }

        public Segment Segment { get; }

        public Combinator Combinator { get; }

        public IDriver Driver { get; }

        public bool Matches(INode node, List<SelectorDiagnostic> diagnostics)
        {
            if (!Segment.IsAnyRole && !string.Equals(node.Role, _role, _roleComparison))
            {
                return false;
            }

            foreach (var filter in _filters)
            {
                if (!filter.Matches(node, diagnostics))
                {
                    return false;
                }
            }

            return true;
        }
    }

    private sealed class CompiledFilter
    {
        private readonly Filter _filter;
        private readonly string _key;
        private readonly StringComparison _comparison;
        private readonly TimeSpan _regexTimeout;
        private readonly Regex? _regex;
        private readonly int[]? _fuzzyValue;
        private bool _timedOut;

        public CompiledFilter(Filter filter, string key, TimeSpan regexTimeout)
        {
            _filter = filter;
            _key = key;
            _regexTimeout = regexTimeout;
            _comparison = filter.CaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (filter.Op == FilterOp.Regex)
            {
                // The checker rejects invalid patterns; an unchecked AST fails here with a clear message.
                if (!RegexFilter.TryCreate(filter, regexTimeout, out _regex, out var error))
                {
                    throw new ArgumentException($"Invalid regular expression '{filter.Value}': {error}");
                }
            }
            else if (filter.Op == FilterOp.Fuzzy)
            {
                _fuzzyValue = FuzzySimilarity.Normalize(filter.Value, filter.CaseInsensitive);
            }
        }

        public bool Matches(INode node, List<SelectorDiagnostic> diagnostics)
        {
            var value = node.GetAttribute(_key) ?? string.Empty;
            return _filter.Op switch
            {
                FilterOp.Equals => string.Equals(value, _filter.Value, _comparison),
                FilterOp.NotEquals => !string.Equals(value, _filter.Value, _comparison),
                FilterOp.Contains => value.Contains(_filter.Value, _comparison),
                FilterOp.StartsWith => value.StartsWith(_filter.Value, _comparison),
                FilterOp.EndsWith => value.EndsWith(_filter.Value, _comparison),
                FilterOp.Regex => MatchesRegex(value, diagnostics),
                FilterOp.Fuzzy => FuzzySimilarity.IsMatch(FuzzySimilarity.Normalize(value, _filter.CaseInsensitive), _fuzzyValue!, _filter.EffectiveThreshold),
                _ => false,
            };
        }

        private bool MatchesRegex(string value, List<SelectorDiagnostic> diagnostics)
        {
            if (_timedOut)
            {
                return false;
            }

            try
            {
                return _regex!.IsMatch(value);
            }
            catch (RegexMatchTimeoutException)
            {
                _timedOut = true;
                var ms = _regexTimeout.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture);
                diagnostics.Add(SelectorDiagnostic.Warning(DiagnosticCodes.RegexTimeout,
                    $"The regular expression exceeded its match timeout of {ms} ms; it was treated as 'no match' for all remaining elements. Simplify the pattern.",
                    _filter.ValueSpan));
                return false;
            }
        }
    }
}
