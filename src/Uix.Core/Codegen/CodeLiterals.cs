using System.Globalization;
using System.Text;

namespace Uix.Core.Codegen;

/// <summary>
/// String literals for generated code. Content from the target application (names, values, typed text) can never end a literal,
/// start a new line of code or hide characters: quotes and backslashes are escaped, and control, format (bidi, zero-width) and line
/// or paragraph separators are written as escapes (no "Trojan Source" in exported code).
/// </summary>
public static class CodeLiterals
{
    /// <summary>
    /// A character that must not appear raw in a literal: control, format (bidi, zero-width, tag characters U+E0000–E007F),
    /// separator, private use, unassigned, or a lone surrogate. Judged per code point: both halves of a surrogate pair share the
    /// verdict of their code point.
    /// </summary>
    public static bool IsInvisible(string text, int index)
    {
        ArgumentNullException.ThrowIfNull(text);
        var c = text[index];
        if (char.IsHighSurrogate(c))
        {
            return index + 1 >= text.Length || !char.IsLowSurrogate(text[index + 1]) || IsInvisibleCategory(CharUnicodeInfo.GetUnicodeCategory(text, index));
        }

        if (char.IsLowSurrogate(c))
        {
            return index == 0 || !char.IsHighSurrogate(text[index - 1]) || IsInvisibleCategory(CharUnicodeInfo.GetUnicodeCategory(text, index - 1));
        }

        return IsInvisibleCategory(char.GetUnicodeCategory(c));
    }

    private static bool IsInvisibleCategory(UnicodeCategory category) =>
        category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
            or UnicodeCategory.Surrogate or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse;

    /// <summary>The code point of an invisible surrogate pair starting at <paramref name="index"/>, else <c>null</c> (single unit).</summary>
    private static int? InvisiblePair(string text, int index) =>
        char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]) && IsInvisible(text, index)
            ? char.ConvertToUtf32(text[index], text[index + 1])
            : null;

    private static bool HasInvisible(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (IsInvisible(text, i))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A Python <c>"…"</c> literal (UTF-8 source).</summary>
    public static string Python(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = new StringBuilder(text.Length + 2).Append('"');
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            switch (c)
            {
                case '\\':
                    result.Append(@"\\");
                    break;
                case '"':
                    result.Append("\\\"");
                    break;
                case '\n':
                    result.Append(@"\n");
                    break;
                case '\r':
                    result.Append(@"\r");
                    break;
                case '\t':
                    result.Append(@"\t");
                    break;
                default:
                    if (InvisiblePair(text, i) is { } codePoint)
                    {
                        result.Append(CultureInfo.InvariantCulture, $"\\U{codePoint:x8}");
                        i++;
                    }
                    else if (IsInvisible(text, i))
                    {
                        result.Append(c <= 0xFF ? $"\\x{(int)c:x2}" : $"\\u{(int)c:x4}");
                    }
                    else
                    {
                        result.Append(c);
                    }

                    break;
            }
        }

        return result.Append('"').ToString();
    }

    /// <summary>A regular C# <c>"…"</c> literal.</summary>
    public static string CSharp(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = new StringBuilder(text.Length + 2).Append('"');
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            switch (c)
            {
                case '\\':
                    result.Append(@"\\");
                    break;
                case '"':
                    result.Append("\\\"");
                    break;
                case '\n':
                    result.Append(@"\n");
                    break;
                case '\r':
                    result.Append(@"\r");
                    break;
                case '\t':
                    result.Append(@"\t");
                    break;
                case '\0':
                    result.Append(@"\0");
                    break;
                default:
                    if (InvisiblePair(text, i) is { } codePoint)
                    {
                        result.Append(CultureInfo.InvariantCulture, $"\\U{codePoint:X8}");
                        i++;
                    }
                    else
                    {
                        result.Append(IsInvisible(text, i) ? $"\\u{(int)c:X4}" : c);
                    }

                    break;
            }
        }

        return result.Append('"').ToString();
    }

    /// <summary>
    /// A C# raw string literal (<c>"""…"""</c>) where one is possible: one line, no invisible characters, not starting or ending
    /// with a quote; the delimiter is longer than the longest run of quotes in the text. Otherwise a regular literal.
    /// </summary>
    public static string CSharpRaw(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0 || text[0] == '"' || text[^1] == '"' || HasInvisible(text))
        {
            return CSharp(text);
        }

        int longest = 0, run = 0;
        foreach (var c in text)
        {
            run = c == '"' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        var delimiter = new string('"', Math.Max(3, longest + 1));
        return delimiter + text + delimiter;
    }

    /// <summary>
    /// A PowerShell literal: single-quoted (<c>'</c> and the typographic single quotes U+2018–U+201B doubled, which PowerShell also
    /// treats as quotes); with invisible characters a double-quoted literal with backtick escapes (<c>`n</c>, <c>`u{…}</c>, PowerShell 6+).
    /// </summary>
    public static string PowerShell(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!HasInvisible(text))
        {
            var single = new StringBuilder(text.Length + 2).Append('\'');
            foreach (var c in text)
            {
                single.Append(c);
                if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B')
                {
                    single.Append(c);
                }
            }

            return single.Append('\'').ToString();
        }

        var result = new StringBuilder(text.Length + 2).Append('"');
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            switch (c)
            {
                case '`':
                    result.Append("``");
                    break;
                case '$':
                    result.Append("`$");
                    break;
                case '"' or '\u201C' or '\u201D' or '\u201E':
                    // PowerShell treats the typographic double quotes as quotes too.
                    result.Append('`').Append(c);
                    break;
                case '\n':
                    result.Append("`n");
                    break;
                case '\r':
                    result.Append("`r");
                    break;
                case '\t':
                    result.Append("`t");
                    break;
                case '\0':
                    result.Append("`0");
                    break;
                default:
                    if (InvisiblePair(text, i) is { } codePoint)
                    {
                        result.Append(CultureInfo.InvariantCulture, $"`u{{{codePoint:X}}}");
                        i++;
                    }
                    else
                    {
                        result.Append(IsInvisible(text, i) ? $"`u{{{(int)c:X4}}}" : c);
                    }

                    break;
            }
        }

        return result.Append('"').ToString();
    }

    /// <summary>Text for a one-line comment: invisible characters and line breaks become <c>?</c>, at most <paramref name="max"/> characters.</summary>
    public static string Comment(string text, int max = 80)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = new StringBuilder(Math.Min(text.Length, max));
        for (var i = 0; i < text.Length && result.Length < max; i++)
        {
            if (InvisiblePair(text, i) is not null)
            {
                result.Append('?');
                i++;
            }
            else
            {
                result.Append(IsInvisible(text, i) ? '?' : text[i]);
            }
        }

        return result.ToString();
    }
}
