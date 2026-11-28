using System.Text.RegularExpressions;

namespace Uix.Core.Selectors.Generation;

/// <summary>
/// Heuristics for attribute values that are generated at runtime and therefore make bad selectors (SPEC §5.5: "nicht rein
/// numerisch oder GUID-artig"). Deliberately conservative towards readable identifiers like <c>ClickTargetButton</c>.
/// </summary>
public static partial class ValueStability
{
    /// <summary>Why <paramref name="value"/> looks volatile, or <c>null</c> if it looks stable.</summary>
    public static string? VolatileReason(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "empty";
        }

        var v = value.Trim();
        if (Guid().IsMatch(v))
        {
            return "GUID";
        }

        if (Numeric().IsMatch(v))
        {
            return "numeric";
        }

        // A run of hex characters with digits and single-case letters mixed in, e.g. "Button_3f9a2c7d" or the WinForms window
        // class "WindowsForms10.Window.8.app.0.141b42a_r6_ad1" (the hash changes per build/app domain). Mixed case ("Feb2026",
        // "D3D11Device") and short runs ("abc123") are words, not hashes.
        foreach (Match run in HexRun().Matches(v))
        {
            var digits = run.Value.Count(char.IsAsciiDigit);
            var letters = run.Value.Where(char.IsAsciiLetter).ToArray();
            var singleCase = letters.All(char.IsAsciiLetterLower) || letters.All(char.IsAsciiLetterUpper);
            if (digits >= 2 && letters.Length > 0 && singleCase && run.Length >= 7)
            {
                return "hash";
            }
        }

        // Long digit runs inside a value: timestamps, counters ("item_20261128", "row_123456").
        if (DigitRun().IsMatch(v))
        {
            return "numeric run";
        }

        // Random tokens such as "aZ3kQ9xLmP2vR7tY": long, no separators, digits scattered between letters. CamelCase
        // identifiers ("ItemsListBox", "num7Button") switch between digits and letters rarely, so they stay stable.
        if (v.Length >= 12 && !v.Any(c => char.IsWhiteSpace(c) || c is '_' or '-' or '.') && DigitLetterSwitches(v) >= 6)
        {
            return "random token";
        }

        return null;
    }

    public static bool LooksVolatile(string? value) => VolatileReason(value) is not null;

    private static int DigitLetterSwitches(string value)
    {
        var switches = 0;
        for (var i = 1; i < value.Length; i++)
        {
            if (char.IsAsciiDigit(value[i]) != char.IsAsciiDigit(value[i - 1]))
            {
                switches++;
            }
        }

        return switches;
    }

    [GeneratedRegex(@"^[{(]?[0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12}[})]?$")]
    private static partial Regex Guid();

    [GeneratedRegex(@"^[+-]?[0-9]+([.,][0-9]+)?$")]
    private static partial Regex Numeric();

    [GeneratedRegex(@"[0-9a-fA-F]{7,}")]
    private static partial Regex HexRun();

    [GeneratedRegex(@"[0-9]{6,}")]
    private static partial Regex DigitRun();
}
