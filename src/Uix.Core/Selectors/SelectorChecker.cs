using System.Text.RegularExpressions;
using Uix.Core.Drivers;

namespace Uix.Core.Selectors;

/// <summary>
/// Semantic checks (SPEC §5.2, SPEC-PHASE3 §4.2): every <c>tech</c> must have a driver; a switch is allowed only where the new
/// driver can attach to the previous tech (<see cref="IDriver.CanAttachTo"/>), a driver that is not ready gives
/// <see cref="DiagnosticCodes.TechUnavailable"/>, and spatial anchors stay in the tech of their segment. The driver checks its
/// vocabulary (unknown role → warning, unknown key → error); <c>=~</c> values must be valid .NET regexes; <c>~=</c> values that
/// look like a regex get a <see cref="DiagnosticCodes.FuzzyLooksLikeRegex"/> warning.
/// </summary>
public static class SelectorChecker
{
    private static readonly string[] s_regexMarkers = [@"\d", @"\w", @"\s", ".*", ".+", "(?"];

    public static IReadOnlyList<SelectorDiagnostic> Check(SelectorAst ast, DriverRegistry drivers)
    {
        ArgumentNullException.ThrowIfNull(ast);
        ArgumentNullException.ThrowIfNull(drivers);
        var diagnostics = new List<SelectorDiagnostic>();
        CheckSteps(ast.Steps, drivers, drivers.DefaultTech, anchor: false, diagnostics);
        return diagnostics.OrderBy(d => d.Span.Start).ThenBy(d => d.Span.End).ToArray();
    }

    /// <summary>
    /// Checks the steps of a selector or of a spatial anchor (<paramref name="anchor"/>: its first segment inherits the tech of
    /// its carrier, which it must not leave). The first segment of a selector may name any tech (it starts at that driver's root).
    /// </summary>
    private static void CheckSteps(IReadOnlyList<Step> steps, DriverRegistry drivers, string inherited, bool anchor, List<SelectorDiagnostic> diagnostics)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            var segment = steps[i].Segment;
            var tech = segment.Tech ?? inherited;
            var techSpan = segment.TechSpan ?? segment.RoleSpan;
            if (!drivers.TryGet(tech, out var driver))
            {
                diagnostics.Add(SelectorDiagnostic.Error(DiagnosticCodes.UnsupportedTech,
                    $"No driver for tech '{tech}'. Available: {string.Join(", ", drivers.All.Select(d => d.Tech))}.", techSpan));
            }
            else
            {
                var switched = !CrossTech.SameTech(tech, inherited);
                if (switched && anchor)
                {
                    diagnostics.Add(SelectorDiagnostic.Error(DiagnosticCodes.UnsupportedTech,
                        $"A spatial anchor stays in the technology of its segment ('{inherited}'); '{tech}::' is not allowed here.", techSpan));
                }
                else if (switched && i > 0 && !driver.CanAttachTo(inherited))
                {
                    diagnostics.Add(SelectorDiagnostic.Error(DiagnosticCodes.UnsupportedTech,
                        $"Switching from '{inherited}' to '{tech}' is not supported: '{tech}' content cannot be found below '{inherited}' elements.", techSpan));
                }

                if (segment.Tech is not null && driver.Availability is { IsReady: false } availability)
                {
                    diagnostics.Add(SelectorDiagnostic.Error(DiagnosticCodes.TechUnavailable,
                        $"The '{driver.Tech}' driver is not available: {availability.Reason}", techSpan));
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

            // Inside an anchor the carrier's tech stays in force even after a (reported) foreign prefix.
            inherited = !anchor && drivers.TryGet(tech, out _) ? tech.ToLowerInvariant() : inherited;
            foreach (var pseudo in segment.Anchors)
            {
                if (pseudo.Anchor is { } anchorAst)
                {
                    CheckSteps(anchorAst.Steps, drivers, inherited, anchor: true, diagnostics);
                }
            }
        }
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
