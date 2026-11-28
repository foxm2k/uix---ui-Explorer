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
        for (var stepIndex = 0; stepIndex < plan.Count; stepIndex++)
        {
            var step = plan[stepIndex];
            var limit = stepIndex == plan.Count - 1 ? options.StopAfter : null;
            if (contexts.Count == 0)
            {
                counts.Add(0);
                continue;
            }

            var next = new List<INode>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var skipped = new List<string>();
            foreach (var context in contexts)
            {
                if (next.Count >= limit)
                {
                    break; // early exit: enough matches for the caller's question
                }

                cancellationToken.ThrowIfCancellationRequested();
                var found = await step.Driver.FindAsync(context, step.Segment, step.Combinator, cancellationToken).ConfigureAwait(false);
                skipped.AddRange(found.Skipped);
                var position = 0;
                foreach (var candidate in found.Candidates)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!step.Matches(candidate, diagnostics))
                    {
                        continue;
                    }

                    position++;
                    if (step.Segment.Nth is { } nth && position != nth)
                    {
                        continue;
                    }

                    if (seen.Add(candidate.Identity))
                    {
                        next.Add(candidate);
                    }

                    if (step.Segment.Nth is not null || next.Count >= limit)
                    {
                        break;
                    }
                }
            }

            if (skipped.Count > 0)
            {
                var names = string.Join("; ", skipped.Distinct(StringComparer.Ordinal).Take(3)) + (skipped.Count > 3 ? "; …" : "");
                diagnostics.Add(SelectorDiagnostic.Warning(DiagnosticCodes.PartialResult,
                    $"{skipped.Count} part(s) of the tree did not respond and were skipped, so the matches may be incomplete: {names}",
                    step.Segment.Span));
            }

            counts.Add(next.Count);
            contexts = next;
        }

        return new MatchResult(contexts, counts, diagnostics);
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
