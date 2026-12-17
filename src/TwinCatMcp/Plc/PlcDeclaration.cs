using System.Text.RegularExpressions;

namespace TwinCatMcp.Plc;

internal enum StKind
{
    Name,
    Literal,
    Sign,
}

internal readonly record struct StToken(StKind Kind, string Text)
{
    public bool Is(string text) => Kind != StKind.Literal && Text.Equals(text, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A declared variable or field. Reachable is false for one that cannot be used from outside, such as VAR_TEMP.</summary>
internal sealed record PlcField(string Name, IReadOnlyList<StToken> Type, bool Reachable);

/// <summary>
/// The names that a declaration gives. Complete is false when something was not understood: then a name that is not in here
/// may still exist. Conditional: compiler directives decide what exists.
/// </summary>
internal sealed partial class PlcDeclaration
{
    private static readonly HashSet<string> Sections = new(StringComparer.OrdinalIgnoreCase)
    {
        "VAR", "VAR_INPUT", "VAR_OUTPUT", "VAR_IN_OUT", "VAR_STAT", "VAR_GLOBAL", "VAR_TEMP", "VAR_EXTERNAL", "VAR_INST", "VAR_CONFIG", "VAR_ACCESS",
    };

    private static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase) { "VAR_IN_OUT", "VAR_TEMP", "VAR_EXTERNAL", "VAR_INST", "VAR_CONFIG", "VAR_ACCESS" };

    private static readonly HashSet<string> Modifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        "CONSTANT", "RETAIN", "NON_RETAIN", "PERSISTENT", "PUBLIC", "PRIVATE", "PROTECTED", "INTERNAL", "READ_ONLY", "READ_WRITE",
    };

    private readonly List<StToken> _tokens;

    public Dictionary<string, PlcField> Fields { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> EnumValues { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Bases { get; } = [];
    public IReadOnlyList<StToken>? Alias { get; private set; }
    public bool QualifiedOnly { get; }
    public bool Conditional { get; }
    public bool Complete { get; private set; } = true;

    [GeneratedRegex(@"\A\{\s*(IF|ELSIF|ELSE|END_IF)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Directive();

    private PlcDeclaration(string text)
    {
        var pragmas = new List<string>();
        _tokens = Tokenize(text, pragmas);
        QualifiedOnly = pragmas.Any(p => p.Contains("qualified_only", StringComparison.OrdinalIgnoreCase));
        Conditional = pragmas.Any(p => Directive().IsMatch(p));
    }

    /// <summary>A POU, interface or variable list, or the interface of a visualization.</summary>
    public static PlcDeclaration OfVariables(string text)
    {
        var result = new PlcDeclaration(text);
        var i = 0;
        while (i < result._tokens.Count && !Sections.Contains(result._tokens[i].Text))
        {
            i = result._tokens[i].Is("EXTENDS") ? result.ReadBases(i + 1) : i + 1;
        }

        while (i < result._tokens.Count)
        {
            if (!Sections.Contains(result._tokens[i].Text))
            {
                result.Complete = false;
                i++;
                continue;
            }

            var reachable = !Hidden.Contains(result._tokens[i].Text);
            i++;
            while (i < result._tokens.Count && Modifiers.Contains(result._tokens[i].Text))
            {
                reachable &= !result._tokens[i].Is("PRIVATE") && !result._tokens[i].Is("PROTECTED");
                i++;
            }

            i = result.ReadFields(i, reachable, "END_VAR");
        }

        return result;
    }

    /// <summary>A data type: structure, union, enumeration or another name for a type.</summary>
    public static PlcDeclaration OfType(string text)
    {
        var result = new PlcDeclaration(text);
        var tokens = result._tokens;
        var i = 0;
        while (i < tokens.Count && !tokens[i].Is(":"))
        {
            i = tokens[i].Is("EXTENDS") ? result.ReadBases(i + 1) : i + 1;
        }

        i++;
        if (i >= tokens.Count)
        {
            result.Complete = false;
        }
        else if (tokens[i].Is("STRUCT") || tokens[i].Is("UNION"))
        {
            result.ReadFields(i + 1, true, $"END_{tokens[i].Text}");
        }
        else if (tokens[i].Is("("))
        {
            result.ReadEnum(i + 1);
        }
        else
        {
            result.Alias = result.ReadType(ref i);
        }

        return result;
    }

    /// <summary>Type after the colon of a PROPERTY header. Null when it is not readable from outside or not understood.</summary>
    public static IReadOnlyList<StToken>? OfProperty(string text)
    {
        var result = new PlcDeclaration(text);
        var i = result._tokens.FindIndex(t => t.Is(":"));
        return i < 0 || result.Conditional || result._tokens.Take(i).Any(t => t.Is("PRIVATE") || t.Is("PROTECTED")) || ++i >= result._tokens.Count ? null : result.ReadType(ref i);
    }

    public static List<StToken> Tokenize(string text, List<string>? pragmas = null)
    {
        var tokens = new List<StToken>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (At("//"))
            {
                i = text.IndexOf('\n', i) is >= 0 and var end ? end : text.Length;
            }
            else if (At("(*"))
            {
                var depth = 0;
                do
                {
                    (depth, i) = At("(*") ? (depth + 1, i + 2) : At("*)") ? (depth - 1, i + 2) : (depth, i + 1);
                }
                while (depth > 0 && i < text.Length);
            }
            else if (At("/*"))
            {
                i = text.IndexOf("*/", i + 2, StringComparison.Ordinal) is >= 0 and var end ? end + 2 : text.Length;
            }
            else if (c == '{')
            {
                var end = text.IndexOf('}', i) is >= 0 and var found ? found + 1 : text.Length;
                pragmas?.Add(text[i..end]);
                i = end;
            }
            else if (c is '\'' or '"')
            {
                var start = i++;
                while (i < text.Length && text[i] != c && text[i] != '\n')
                {
                    i += text[i] == '$' ? 2 : 1;
                }

                i = Math.Min(i + 1, text.Length);
                tokens.Add(new StToken(StKind.Literal, text[start..i]));
            }
            else if (char.IsAsciiDigit(c))
            {
                var start = i;
                Literal(digits: true);
                tokens.Add(new StToken(StKind.Literal, text[start..i]));
            }
            else if (char.IsAsciiLetter(c) || c == '_')
            {
                var start = i;
                while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] == '_'))
                {
                    i++;
                }

                var literal = i < text.Length && text[i] == '#' && StLexer.LiteralPrefixes.Contains(text[start..i]);
                if (literal)
                {
                    Literal(digits: false);
                }

                tokens.Add(new StToken(literal ? StKind.Literal : StKind.Name, text[start..i]));
            }
            else
            {
                var length = At(":=") || At("=>") || At("<=") || At(">=") || At("<>") || At("..") ? 2 : 1;
                tokens.Add(new StToken(StKind.Sign, text.Substring(i, length)));
                i += length;
            }
        }

        return tokens;

        bool At(string sign) => string.CompareOrdinal(text, i, sign, 0, sign.Length) == 0;

        // 5, 1.5, 1.5E-3, 16#FF, T#1S500MS, DT#2026-01-01-12:00:00; but 0..7 is three tokens.
        void Literal(bool digits)
        {
            var typed = !digits;
            while (i < text.Length)
            {
                var d = text[i];
                if (d == '#')
                {
                    typed = true;
                }
                else if (d == '.' ? At("..") || (!typed && !(i + 1 < text.Length && char.IsAsciiDigit(text[i + 1])))
                    : d is '-' or '+' or ':' ? !(typed ? d != ':' || !At(":=") : d != ':' && text[i - 1] is 'e' or 'E')
                    : !char.IsAsciiLetterOrDigit(d) && d != '_')
                {
                    return;
                }

                i++;
            }
        }
    }

    private int ReadBases(int i)
    {
        while (i < _tokens.Count && _tokens[i].Kind == StKind.Name && !Sections.Contains(_tokens[i].Text) && !_tokens[i].Is("IMPLEMENTS"))
        {
            var name = _tokens[i++].Text;
            while (i + 1 < _tokens.Count && _tokens[i].Is("."))
            {
                name += "." + _tokens[i + 1].Text;
                i += 2;
            }

            Bases.Add(name);
            if (i >= _tokens.Count || !_tokens[i].Is(","))
            {
                break;
            }

            i++;
        }

        return i;
    }

    /// <summary>a, b AT %I* : INT := 5; up to the end word. Returns the index after it.</summary>
    private int ReadFields(int i, bool reachable, string end)
    {
        while (i < _tokens.Count && !_tokens[i].Is(end))
        {
            var names = new List<string>();
            while (i < _tokens.Count && _tokens[i].Kind == StKind.Name && !_tokens[i].Is("AT"))
            {
                names.Add(_tokens[i++].Text);
                if (i < _tokens.Count && _tokens[i].Is(","))
                {
                    i++;
                }
            }

            if (i < _tokens.Count && _tokens[i].Is("AT"))
            {
                while (i < _tokens.Count && !_tokens[i].Is(":") && !_tokens[i].Is(";"))
                {
                    i++;
                }
            }

            if (names.Count == 0 || i >= _tokens.Count || !_tokens[i].Is(":"))
            {
                Complete = false;
                i = Math.Max(SkipTo(i, end), i);
                if (i < _tokens.Count && _tokens[i].Is(";"))
                {
                    i++;
                }

                continue;
            }

            i++;
            var type = ReadType(ref i);
            i = SkipTo(i, end);
            if (i < _tokens.Count && _tokens[i].Is(";"))
            {
                i++;
            }
            else
            {
                Complete = false;
            }

            names.ForEach(n => Fields[n] = new PlcField(n, type, reachable));
        }

        Complete &= i < _tokens.Count;
        return i + 1;
    }

    private List<StToken> ReadType(ref int i)
    {
        var type = new List<StToken>();
        var depth = 0;
        while (i < _tokens.Count && (depth > 0 || !(_tokens[i].Is(";") || _tokens[i].Is(":="))))
        {
            depth += Depth(_tokens[i]);
            type.Add(_tokens[i++]);
        }

        return type;
    }

    private void ReadEnum(int i)
    {
        while (i < _tokens.Count && !_tokens[i].Is(")"))
        {
            if (_tokens[i].Kind != StKind.Name)
            {
                Complete = false;
                return;
            }

            EnumValues.Add(_tokens[i++].Text);
            var depth = 0;
            while (i < _tokens.Count && (depth > 0 || !(_tokens[i].Is(",") || _tokens[i].Is(")"))))
            {
                depth += Depth(_tokens[i++]);
            }

            if (i < _tokens.Count && _tokens[i].Is(","))
            {
                i++;
            }
        }

        Complete &= i < _tokens.Count;
    }

    private int SkipTo(int i, string end)
    {
        var depth = 0;
        while (i < _tokens.Count && !_tokens[i].Is(end) && (depth > 0 || !_tokens[i].Is(";")))
        {
            depth += Depth(_tokens[i++]);
        }

        return i;
    }

    private static int Depth(StToken token) => token.Is("(") || token.Is("[") ? 1 : token.Is(")") || token.Is("]") ? -1 : 0;
}
