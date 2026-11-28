using Uix.Core.Drivers;

namespace Uix.Core.Selectors;

/// <param name="Ast">Parsed selector; <c>null</c> on a syntax error.</param>
/// <param name="Canonical">Canonical text; <c>null</c> on a syntax error.</param>
/// <param name="Diagnostics">The syntax error, or all semantic findings, sorted by position.</param>
public sealed record SelectorAnalysis(SelectorAst? Ast, string? Canonical, IReadOnlyList<SelectorDiagnostic> Diagnostics)
{
    /// <summary>No errors (warnings allowed): the selector can be evaluated.</summary>
    public bool Ok => Ast is not null && !Diagnostics.Any(d => d.IsError);

    public SelectorDiagnostic? SyntaxError => Ast is null ? Diagnostics.FirstOrDefault() : null;
}

/// <summary>Entry points shared by all frontends (daemon RPC, later the generator).</summary>
public static class SelectorEngine
{
    /// <summary>Parse, check and canonicalise in one go (<c>selector.parse</c>). Pure: no UI calls.</summary>
    public static SelectorAnalysis Analyze(string text, DriverRegistry drivers)
    {
        ArgumentNullException.ThrowIfNull(drivers);
        var parsed = SelectorParser.Parse(text);
        if (parsed.Ast is not { } ast)
        {
            return new SelectorAnalysis(null, null, [parsed.Error!]);
        }

        return new SelectorAnalysis(ast, SelectorFormatter.Format(ast, drivers), SelectorChecker.Check(ast, drivers));
    }
}
