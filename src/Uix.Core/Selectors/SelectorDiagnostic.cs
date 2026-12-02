namespace Uix.Core.Selectors;

public enum DiagnosticSeverity
{
    Error,
    Warning,
}

/// <summary>A syntax or semantic finding about a selector, with its position in the text.</summary>
/// <param name="Expected">For syntax errors: what the parser expected at <see cref="Span"/> (e.g. <c>']'</c>).</param>
public sealed record SelectorDiagnostic(
    DiagnosticSeverity Severity,
    string Code,
    string Message,
    TextSpan Span,
    IReadOnlyList<string>? Expected = null)
{
    public bool IsError => Severity == DiagnosticSeverity.Error;

    public static SelectorDiagnostic Error(string code, string message, TextSpan span, IReadOnlyList<string>? expected = null) =>
        new(DiagnosticSeverity.Error, code, message, span, expected);

    public static SelectorDiagnostic Warning(string code, string message, TextSpan span) =>
        new(DiagnosticSeverity.Warning, code, message, span);
}

/// <summary>Diagnostic codes (SPEC §5.2, §6.3). Stable strings: clients may switch on them.</summary>
public static class DiagnosticCodes
{
    /// <summary>The text does not follow the grammar (always an error; parsing stops at the first one).</summary>
    public const string SyntaxError = "SyntaxError";

    /// <summary>The role is not known to the driver (warning: the selector still runs).</summary>
    public const string UnknownRole = "UnknownRole";

    /// <summary>The attribute key is not known to the driver (error).</summary>
    public const string UnknownKey = "UnknownKey";

    /// <summary>
    /// The <c>tech::</c> prefix names no driver, switches to a driver that cannot attach to the previous tech, or leaves the
    /// carrier's tech inside a spatial anchor (error; SPEC-PHASE3 §4.2, §4.5).
    /// </summary>
    public const string UnsupportedTech = "UnsupportedTech";

    /// <summary>The driver of a <c>tech::</c> prefix is known but not ready, e.g. no Java Access Bridge (error; SPEC-PHASE3 §4.2).</summary>
    public const string TechUnavailable = "TechUnavailable";

    /// <summary>After a technology switch no host had any content of the new technology (warning; SPEC-PHASE3 §4.2).</summary>
    public const string NoForeignContent = "NoForeignContent";

    /// <summary>The value of a <c>=~</c> filter is not a valid .NET regular expression (error).</summary>
    public const string InvalidRegex = "InvalidRegex";

    /// <summary>Parts of the tree did not respond (e.g. a hung application) and were skipped; the matches are incomplete (warning).</summary>
    public const string PartialResult = "PartialResult";

    /// <summary>A <c>=~</c> filter exceeded its match timeout; it was treated as "no match" from then on (warning).</summary>
    public const string RegexTimeout = "RegexTimeout";

    /// <summary>The value of a <c>~=</c> filter looks like a regular expression; probably <c>=~</c> was meant (warning).</summary>
    public const string FuzzyLooksLikeRegex = "FuzzyLooksLikeRegex";

    /// <summary>An anchor selector found more than one element in a context; the nearest qualifying one counts (warning).</summary>
    public const string AmbiguousAnchor = "AmbiguousAnchor";

    /// <summary>An anchor selector found nothing in any context; its segment has no matches (warning).</summary>
    public const string AnchorNotFound = "AnchorNotFound";

    /// <summary>Elements without a rectangle or offscreen were left out of a spatial comparison (warning).</summary>
    public const string MissingBounds = "MissingBounds";
}
