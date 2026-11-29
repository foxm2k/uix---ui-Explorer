using System.Text.RegularExpressions;
using Uix.Core.Drivers;

namespace Uix.Core.Selectors;

/// <summary>
/// Semantic checks (SPEC §5.2): every <c>tech</c> must have a driver and v1 must not switch technology; the driver
/// checks its vocabulary (unknown role → warning, unknown key → error); <c>=~</c> values must be valid .NET regexes;
/// <c>~=</c> values that look like a regex get a <see cref="DiagnosticCodes.FuzzyLooksLikeRegex"/> warning.
/// </summary>
public static class SelectorChecker
{
    private static readonly string[] s_regexMarkers = [@"\d", @"\w", @"\s", ".*", ".+", "(?"];

    public static IReadOnlyList<SelectorDiagnostic> Check(SelectorAst ast, DriverRegistry drivers)
    {
        ArgumentNullException.ThrowIfNull(ast);
        ArgumentNullException.ThrowIfNull(drivers);
        var diagnostics = new List<SelectorDiagnostic>();
        var inherited = drivers.DefaultTech;
        foreach (var step in ast.Steps)
        {
            var segment = step.Segment;
            var tech = segment.Tech ?? inherited;
            var techSpan = segment.TechSpan ?? segment.RoleSpan;
            if (!drivers.TryGet(tech, out var driver))
            {
                diagnostics.Add(SelectorDiagnostic.Error(DiagnosticCodes.UnsupportedTech,
                    $"No driver for tech '{tech}'. Available: {string.Join(", ", drivers.All.Select(d => d.Tech))}.", techSpan));
            }
            else
            {
                if (!string.Equals(tech, inherited, StringComparison.OrdinalIgnoreCase))
                {
                    diagnostics.Add(SelectorDiagnostic.Error(DiagnosticCodes.UnsupportedTech,
                        $"Switching from '{inherited}' to '{tech}' within a selector is reserved for Phase 3 (SPEC §5.3).", techSpan));
                }

                diagnostics.AddRange(driver.Check(segment));
            }

            foreach (var filter in segment.Filters.Where(f => f.Op == FilterOp.Regex))
            {
                if (RegexFilter.TryCreate(filter, MatchOptions.DefaultRegexTimeout, out _, out var error) is false)
                {
                    diagnostics.Add(SelectorDiagnostic.Error(DiagnosticCodes.InvalidRegex, $"Invalid regular expression: {error}", filter.ValueSpan));
                }
            }

            foreach (var filter in segment.Filters.Where(f => f.Op == FilterOp.Fuzzy && LooksLikeRegex(f.Value)))
            {
                diagnostics.Add(SelectorDiagnostic.Warning(DiagnosticCodes.FuzzyLooksLikeRegex,
                    "'~=' compares by similarity, but the value looks like a regular expression. Did you mean '=~'?", filter.OpSpan));
            }

            inherited = drivers.TryGet(tech, out _) ? tech.ToLowerInvariant() : inherited;
        }

        return diagnostics.OrderBy(d => d.Span.Start).ThenBy(d => d.Span.End).ToArray();
    }

    /// <summary>SPEC-PHASE2 §4.2: starts with <c>^</c>, ends with <c>$</c> or contains a typical regex construct.</summary>
    private static bool LooksLikeRegex(string value) =>
        value.StartsWith('^') || value.EndsWith('$') ||
        s_regexMarkers.Any(marker => value.Contains(marker, StringComparison.Ordinal));
}

/// <summary>A compiled <c>=~</c> filter with a match timeout (so a pathological pattern cannot block the daemon).</summary>
internal static class RegexFilter
{
    public static bool TryCreate(Filter filter, TimeSpan timeout, out Regex? regex, out string? error)
    {
        var options = RegexOptions.CultureInvariant | (filter.CaseInsensitive ? RegexOptions.IgnoreCase : RegexOptions.None);
        try
        {
            regex = new Regex(filter.Value, options, timeout);
            error = null;
            return true;
        }
        catch (ArgumentException ex)
        {
            regex = null;
            error = ex.Message;
            return false;
        }
    }
}
