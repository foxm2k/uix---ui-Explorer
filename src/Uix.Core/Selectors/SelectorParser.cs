using System.Globalization;

namespace Uix.Core.Selectors;

/// <summary>Result of <see cref="SelectorParser.Parse"/>: either an AST or the first syntax error.</summary>
public sealed record SelectorParseResult(SelectorAst? Ast, SelectorDiagnostic? Error)
{
    public bool Success => Ast is not null;
}

/// <summary>
/// Purely syntactic, hand-written recursive-descent parser of the selector language (SPEC §5.1, v2 additions in
/// SPEC-PHASE2 §4.1: <c>~=</c> with an optional threshold). Roles, keys and
/// techs stay open strings; their meaning is checked later by the driver. Stops at the first syntax error.
/// Whitespace is allowed around combinators, at both ends, and anywhere inside <c>[…]</c> and <c>:nth(…)</c>.
/// </summary>
public static class SelectorParser
{
    private const string EndOfSelector = "end of selector";

    public static SelectorParseResult Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            return new SelectorParseResult(new Parser(text).ParseSelector(), null);
        }
        catch (SyntaxException ex)
        {
            return new SelectorParseResult(null, ex.Diagnostic);
        }
    }

    /// <summary>
    /// Parses a relative anchor selector on its own (<c>ModelAnchor.selector</c>, SPEC-PHASE2 §5.2): <c>['&gt;' | '&gt;&gt;']
    /// aseg (combinator aseg)*</c>, without spatial pseudo-classes. Positions refer to <paramref name="text"/>.
    /// </summary>
    public static SelectorParseResult ParseAnchor(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            return new SelectorParseResult(new Parser(text).ParseStandaloneAnchor(), null);
        }
        catch (SyntaxException ex)
        {
            return new SelectorParseResult(null, ex.Diagnostic);
        }
    }

    private sealed class SyntaxException(SelectorDiagnostic diagnostic) : Exception(diagnostic.Message)
    {
        public SelectorDiagnostic Diagnostic { get; } = diagnostic;
    }

    private sealed class Parser(string text)
    {
        private int _pos;
        private bool _inAnchor;
        private bool _standalone;

        private bool AtEnd => _pos >= text.Length;

        private char Current => text[_pos];

        public SelectorAst ParseSelector()
        {
            SkipWhitespace();
            var first = Combinator.Child;
            if (Peek(">>"))
            {
                first = Combinator.Descendant;
                _pos += 2;
                SkipWhitespace();
            }

            var steps = new List<Step> { new(first, ParseSegment()) };
            while (true)
            {
                SkipWhitespace();
                if (AtEnd)
                {
                    return new SelectorAst(steps);
                }

                if (Current != '>')
                {
                    throw Unexpected("'>'", "'>>'", EndOfSelector);
                }

                var combinator = Combinator.Child;
                _pos++;
                if (!AtEnd && Current == '>')
                {
                    combinator = Combinator.Descendant;
                    _pos++;
                }

                SkipWhitespace();
                steps.Add(new Step(combinator, ParseSegment()));
            }
        }

        private Segment ParseSegment()
        {
            var start = _pos;
            string? tech = null;
            TextSpan? techSpan = null;

            var roleStart = _pos;
            var role = ParseRole();
            if (Peek("::"))
            {
                tech = role;
                techSpan = new TextSpan(roleStart, _pos);
                _pos += 2;
                roleStart = _pos;
                role = ParseRole();
            }
            else if (!AtEnd && Current == ':' && _pos + 1 < text.Length && text[_pos + 1] != 'n' && IsIdentStart(text[_pos + 1]) &&
                     !IsPseudoClass(_pos + 1))
            {
                // "uia:button": a single colon followed by an identifier is a typo for the tech prefix.
                throw Error(new TextSpan(_pos, _pos + 1), "Expected '::' after a tech name, or ':nth(' for a position.", "'::'", "':nth('");
            }

            var roleSpan = new TextSpan(roleStart, _pos);
            var filters = !AtEnd && Current == '[' ? ParseFilters() : [];

            // Spatial anchors before :nth (SPEC-PHASE2 §4.1); ":nth(1):right-of(…)" fails in the caller (combinator expected).
            List<SpatialPseudo>? spatial = null;
            while (!AtEnd && Current == ':' && !Peek(":nth"))
            {
                (spatial ??= []).Add(ParseSpatial());
            }

            int? nth = null;
            if (!AtEnd && Current == ':')
            {
                nth = ParseNth();
            }

            return new Segment(tech, role, filters, nth, new TextSpan(start, _pos), roleSpan, techSpan, spatial);
        }

        public SelectorAst ParseStandaloneAnchor()
        {
            SkipWhitespace();
            _inAnchor = true;
            _standalone = true;
            var anchor = ParseAnchorSelector(standalone: true);
            SkipWhitespace();
            if (!AtEnd)
            {
                throw Unexpected("'>'", "'>>'", EndOfSelector);
            }

            return anchor;
        }

        /// <summary><c>':' relation '(' anchor [',' int] ')'</c>; the anchor is a relative selector without spatial pseudo-classes.</summary>
        private SpatialPseudo ParseSpatial()
        {
            var start = _pos;
            _pos++; // ':'
            var name = !AtEnd && IsIdentStart(Current) ? ReadIdent() : "";
            var nameSpan = new TextSpan(start, _pos);
            if (!SpatialRelations.TryParse(name, out var relation))
            {
                throw Error(nameSpan,
                    $"Unknown pseudo-class ':{name}'. Expected :right-of(…), :left-of(…), :above(…), :below(…), :near(…) or :nth(n).",
                    "':right-of('", "':left-of('", "':above('", "':below('", "':near('", "':nth('");
            }

            if (_inAnchor)
            {
                throw _standalone
                    ? Error(nameSpan, "Spatial pseudo-classes cannot be nested inside an anchor.", "'>'", "'>>'", EndOfSelector)
                    : Error(nameSpan, "Spatial pseudo-classes cannot be nested inside an anchor.", "','", "')'");
            }

            if (AtEnd || Current != '(')
            {
                throw Unexpected("'('");
            }

            _pos++;
            SkipWhitespace();
            var anchorStart = _pos;
            _inAnchor = true;
            SelectorAst anchor;
            try
            {
                anchor = ParseAnchorSelector(standalone: false);
            }
            finally
            {
                _inAnchor = false;
            }

            var anchorSpan = new TextSpan(anchorStart, anchor.Steps[^1].Segment.Span.End);
            SkipWhitespace();
            int? maxDistance = null;
            if (!AtEnd && Current == ',')
            {
                _pos++;
                SkipWhitespace();
                maxDistance = ParsePositiveInt("maxDistance", $"maxDistance is in physical pixels and must be between 1 and {int.MaxValue}.");
                SkipWhitespace();
            }

            if (AtEnd || Current != ')')
            {
                throw Unexpected("','", "')'");
            }

            _pos++;
            return new SpatialPseudo(relation, anchor, maxDistance, new TextSpan(start, _pos), anchorSpan);
        }

        /// <summary>
        /// <c>['&gt;' | '&gt;&gt;'] aseg (combinator aseg)*</c>, ended by <c>','</c> or <c>')'</c>. Without a prefix the first
        /// step is <see cref="Combinator.Descendant"/> (like <c>&gt;&gt;</c>).
        /// </summary>
        private SelectorAst ParseAnchorSelector(bool standalone)
        {
            var first = Combinator.Descendant;
            if (Peek(">>"))
            {
                _pos += 2;
            }
            else if (!AtEnd && Current == '>')
            {
                first = Combinator.Child;
                _pos++;
            }

            SkipWhitespace();
            var steps = new List<Step> { new(first, ParseSegment()) };
            while (true)
            {
                SkipWhitespace();
                if (standalone ? AtEnd : !AtEnd && Current is ',' or ')')
                {
                    return new SelectorAst(steps);
                }

                if (AtEnd || Current != '>')
                {
                    throw standalone ? Unexpected("'>'", "'>>'", EndOfSelector) : Unexpected("'>'", "'>>'", "','", "')'");
                }

                var combinator = Combinator.Child;
                _pos++;
                if (!AtEnd && Current == '>')
                {
                    combinator = Combinator.Descendant;
                    _pos++;
                }

                SkipWhitespace();
                steps.Add(new Step(combinator, ParseSegment()));
            }
        }

        private int ParsePositiveInt(string what, string rangeMessage)
        {
            var digitsStart = _pos;
            while (!AtEnd && char.IsAsciiDigit(Current))
            {
                _pos++;
            }

            if (_pos == digitsStart)
            {
                throw Unexpected("positive integer");
            }

            if (!int.TryParse(text.AsSpan(digitsStart, _pos - digitsStart), NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 1)
            {
                throw Error(new TextSpan(digitsStart, _pos), rangeMessage, what);
            }

            return n;
        }

        /// <summary>
        /// The identifier at <paramref name="at"/> starts a pseudo-class: a known relation, or any identifier followed by
        /// <c>(</c> (then the error names the relations). Otherwise <c>role:ident</c> is a typo for <c>tech::role</c>.
        /// </summary>
        private bool IsPseudoClass(int at)
        {
            var end = at;
            while (end < text.Length && IsIdentPart(text[end]))
            {
                end++;
            }

            return SpatialRelations.TryParse(text[at..end], out _) || (end < text.Length && text[end] == '(');
        }

        private string ParseRole()
        {
            if (!AtEnd && Current == '*')
            {
                _pos++;
                return Segment.AnyRole;
            }

            if (AtEnd || !IsIdentStart(Current))
            {
                throw Unexpected("role", "'*'");
            }

            return ReadIdent();
        }

        private List<Filter> ParseFilters()
        {
            _pos++; // '['
            var filters = new List<Filter>();
            while (true)
            {
                SkipWhitespace();
                filters.Add(ParseFilter());
                SkipWhitespace();
                if (AtEnd)
                {
                    throw Unexpected("','", "']'");
                }

                if (Current == ',')
                {
                    _pos++;
                    continue;
                }

                if (Current == ']')
                {
                    _pos++;
                    return filters;
                }

                throw Unexpected("','", "']'");
            }
        }

        private Filter ParseFilter()
        {
            var start = _pos;
            if (AtEnd || !IsIdentStart(Current))
            {
                throw Unexpected("attribute key");
            }

            var key = ReadIdent();
            while (!AtEnd && Current == '.')
            {
                _pos++;
                if (AtEnd || !IsIdentStart(Current))
                {
                    throw Unexpected("identifier after '.'");
                }

                key += "." + ReadIdent();
            }

            var keySpan = new TextSpan(start, _pos);
            SkipWhitespace();

            // Presence filter [key] (SPEC-PHASE3 §4.4): no operator, no value, no flags.
            if (!AtEnd && Current is ',' or ']')
            {
                return new Filter(key, FilterOp.Exists, "", false, keySpan, keySpan, new TextSpan(keySpan.End, keySpan.End), null,
                    new TextSpan(keySpan.End, keySpan.End));
            }

            var opStart = _pos;
            var op = ParseOperator();
            var opSpan = new TextSpan(opStart, _pos);
            SkipWhitespace();

            if (AtEnd || Current != '"')
            {
                throw Unexpected("string in double quotes");
            }

            var valueStart = _pos;
            var value = ReadString();
            var valueSpan = new TextSpan(valueStart, _pos);
            var end = _pos;

            // Optional threshold (a number; v1 allowed none here, so this is conflict-free), only valid after '~='.
            double? threshold = null;
            var save = _pos;
            SkipWhitespace();
            if (!AtEnd && char.IsAsciiDigit(Current))
            {
                threshold = ParseThreshold(op);
                end = _pos;
            }
            else
            {
                _pos = save;
            }

            // Optional case flag: exactly the identifier "i". Anything else is reported by the caller (expected ',' or ']').
            var caseInsensitive = false;
            save = _pos;
            SkipWhitespace();
            if (!AtEnd && IsIdentStart(Current) && ReadIdent() == "i")
            {
                caseInsensitive = true;
                end = _pos;
            }
            else
            {
                _pos = save;
            }

            return new Filter(key, op, value, caseInsensitive, new TextSpan(start, end), keySpan, valueSpan, threshold, opSpan);
        }

        /// <summary><c>digit ['.' digit{1,3}]</c> with <c>0 &lt; t ≤ 1</c>, parsed culture-independently.</summary>
        private double ParseThreshold(FilterOp op)
        {
            var start = _pos;
            while (!AtEnd && char.IsAsciiDigit(Current))
            {
                _pos++;
            }

            var decimals = 0;
            if (!AtEnd && Current == '.')
            {
                _pos++;
                var fractionStart = _pos;
                while (!AtEnd && char.IsAsciiDigit(Current))
                {
                    _pos++;
                }

                if (_pos == fractionStart)
                {
                    throw Unexpected("digit");
                }

                decimals = _pos - fractionStart;
            }

            var span = new TextSpan(start, _pos);
            if (op != FilterOp.Fuzzy)
            {
                throw Error(span, "A threshold is only allowed after '~=' (fuzzy match), e.g. [name~=\"Save\" 0.7].", "','", "']'");
            }

            if (decimals > 3)
            {
                throw Error(span, "The threshold has at most 3 decimal places, e.g. 0.75.", "threshold");
            }

            var value = double.Parse(text.AsSpan(start, _pos - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
            if (value is <= 0 or > 1)
            {
                throw Error(span, "The threshold must be greater than 0 and at most 1 (default 0.8).", "threshold");
            }

            // Grammar: exactly one digit before the point (SPEC-PHASE2 §4.1). Longer runs are read in full only for the
            // clearer messages above ("10" is out of range); "00.5" or "01" are rejected here.
            if (span.Length - (decimals > 0 ? decimals + 1 : 0) != 1)
            {
                throw Error(span, "The threshold has one digit before the point, e.g. 0.75 or 1.", "threshold");
            }

            return value;
        }

        private FilterOp ParseOperator()
        {
            if (!AtEnd)
            {
                var next = _pos + 1 < text.Length ? text[_pos + 1] : '\0';
                switch (Current)
                {
                    case '=' when next == '~':
                        _pos += 2;
                        return FilterOp.Regex;
                    case '=':
                        _pos++;
                        return FilterOp.Equals;
                    case '!' when next == '=':
                        _pos += 2;
                        return FilterOp.NotEquals;
                    case '*' when next == '=':
                        _pos += 2;
                        return FilterOp.Contains;
                    case '^' when next == '=':
                        _pos += 2;
                        return FilterOp.StartsWith;
                    case '$' when next == '=':
                        _pos += 2;
                        return FilterOp.EndsWith;
                    case '~' when next == '=':
                        _pos += 2;
                        return FilterOp.Fuzzy;
                }
            }

            throw Unexpected("'='", "'!='", "'=~'", "'*='", "'^='", "'$='", "'~='", "','", "']'");
        }

        private string ReadString()
        {
            var start = _pos;
            _pos++; // opening quote
            var value = new System.Text.StringBuilder();
            while (true)
            {
                if (AtEnd)
                {
                    throw Error(new TextSpan(start, text.Length), "Unterminated string: missing closing '\"'.", "'\"'");
                }

                var c = Current;
                if (c == '"')
                {
                    _pos++;
                    return value.ToString();
                }

                // \" and \\ are escapes; any other backslash is kept literally, so regexes like "\d+" need no doubling
                // (SPEC §5.1/§5.4).
                if (c == '\\' && _pos + 1 < text.Length && text[_pos + 1] is '"' or '\\')
                {
                    value.Append(text[_pos + 1]);
                    _pos += 2;
                    continue;
                }

                value.Append(c);
                _pos++;
            }
        }

        private int ParseNth()
        {
            if (!Peek(":nth("))
            {
                throw Error(new TextSpan(_pos, Math.Min(_pos + 1, text.Length)), "Expected ':nth(<n>)'.", "':nth('");
            }

            _pos += 5;
            SkipWhitespace();
            var digitsStart = _pos;
            while (!AtEnd && char.IsAsciiDigit(Current))
            {
                _pos++;
            }

            if (_pos == digitsStart)
            {
                throw Unexpected("positive integer");
            }

            var digits = new TextSpan(digitsStart, _pos);
            if (!int.TryParse(text.AsSpan(digitsStart, _pos - digitsStart), NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 1)
            {
                throw Error(digits, $":nth() is 1-based and must be between 1 and {int.MaxValue}.", "positive integer");
            }

            SkipWhitespace();
            if (AtEnd || Current != ')')
            {
                throw Unexpected("')'");
            }

            _pos++;
            return n;
        }

        private string ReadIdent()
        {
            var start = _pos;
            _pos++;
            while (!AtEnd && IsIdentPart(Current))
            {
                _pos++;
            }

            return text[start.._pos];
        }

        private void SkipWhitespace()
        {
            while (!AtEnd && char.IsWhiteSpace(Current))
            {
                _pos++;
            }
        }

        private bool Peek(string token) => string.CompareOrdinal(text, _pos, token, 0, token.Length) == 0;

        private SyntaxException Unexpected(params string[] expected)
        {
            var found = AtEnd ? EndOfSelector : char.IsWhiteSpace(Current) ? "whitespace" : $"'{text[_pos]}'";
            var span = AtEnd ? new TextSpan(text.Length, text.Length) : new TextSpan(_pos, _pos + 1);
            return Error(span, $"Expected {Describe(expected)}, found {found} at position {_pos}.", expected);
        }

        private static SyntaxException Error(TextSpan span, string message, params string[] expected) =>
            new(SelectorDiagnostic.Error(DiagnosticCodes.SyntaxError, message, span, expected));

        private static string Describe(string[] expected) =>
            expected.Length == 1 ? expected[0] : string.Join(", ", expected[..^1]) + " or " + expected[^1];

        private static bool IsIdentStart(char c) => char.IsAsciiLetter(c) || c == '_';

        private static bool IsIdentPart(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '-';
    }
}
