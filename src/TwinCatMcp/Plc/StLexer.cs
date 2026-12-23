namespace TwinCatMcp.Plc;

/// <summary>An identifier in ST text. Line and Column count from 1; Index is the offset in the text.</summary>
public readonly record struct StWord(string Text, int Index, int Line, int Column);

/// <summary>
/// Finds identifiers in Structured Text, skipping comments, strings, pragmas and literals. Not a parser: it does not know
/// which declaration a word belongs to.
/// </summary>
public static class StLexer
{
    // A word before '#' that makes the rest a literal: T#1S, INT#5, DT#..., 16#FF. Any other word before '#' is an enum type.
    internal static readonly HashSet<string> LiteralPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "T", "TIME", "LT", "LTIME", "D", "DATE", "LD", "LDATE", "TOD", "TIME_OF_DAY", "LTOD", "LTIME_OF_DAY", "DT", "DATE_AND_TIME",
        "LDT", "LDATE_AND_TIME", "BOOL", "BYTE", "WORD", "DWORD", "LWORD", "SINT", "USINT", "INT", "UINT", "DINT", "UDINT", "LINT",
        "ULINT", "REAL", "LREAL", "STRING", "WSTRING",
    };

    /// <summary>ST keywords and elementary types. They are never symbols of the project.</summary>
    public static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "ABSTRACT", "ACTION", "AND", "AND_THEN", "ARRAY", "AT", "BY", "CASE", "CONSTANT", "CONTINUE", "DO", "ELSE", "ELSIF", "END_ACTION",
        "END_CASE", "END_FOR", "END_FUNCTION", "END_FUNCTION_BLOCK", "END_IF", "END_INTERFACE", "END_METHOD", "END_PROGRAM",
        "END_PROPERTY", "END_REPEAT", "END_STRUCT", "END_TYPE", "END_UNION", "END_VAR", "END_WHILE", "EXIT", "EXTENDS", "FALSE", "FINAL",
        "FOR", "FUNCTION", "FUNCTION_BLOCK", "IF", "IMPLEMENTS", "INTERFACE", "INTERNAL", "JMP", "METHOD", "MOD", "NOT", "OF", "OR",
        "OR_ELSE", "PERSISTENT", "POINTER", "PRIVATE", "PROGRAM", "PROPERTY", "PROTECTED", "PUBLIC", "READ_ONLY", "READ_WRITE",
        "REFERENCE", "REPEAT", "RETAIN", "RETURN", "REF", "STRUCT", "SUPER", "THEN", "THIS", "TO", "TRUE", "TYPE", "UNION", "UNTIL",
        "VAR", "VAR_ACCESS", "VAR_CONFIG", "VAR_EXTERNAL", "VAR_GLOBAL", "VAR_INPUT", "VAR_INST", "VAR_IN_OUT", "VAR_OUTPUT",
        "VAR_STAT", "VAR_TEMP", "WHILE", "XOR", "ANY", "ST", "IL", "LD", "FBD", "SFC", "CFC",
        "BOOL", "BYTE", "WORD", "DWORD", "LWORD", "SINT", "USINT", "INT", "UINT", "DINT", "UDINT", "LINT", "ULINT", "REAL", "LREAL",
        "STRING", "WSTRING", "TIME", "LTIME", "DATE", "LDATE", "TIME_OF_DAY", "TOD", "LTOD", "DATE_AND_TIME", "DT", "LDT", "BIT",
        "S", "R", "MOVE", "SEL", "MAX", "MIN", "LIMIT", "MUX", "SHL", "SHR", "ROL", "ROR", "ABS", "SQRT", "LN", "LOG", "EXP", "EXPT", "SIN", "COS",
        "TAN", "ASIN", "ACOS", "ATAN", "TRUNC", "SIZEOF", "ADR", "ADRINST", "BITADR", "INDEXOF", "ADD", "SUB", "MUL", "DIV",
        "__NEW", "__DELETE", "__QUERYINTERFACE", "__QUERYPOINTER", "__ISVALIDREF", "__TRY", "__CATCH", "__FINALLY", "__ENDTRY",
    };

    public static IEnumerable<StWord> Words(string text)
    {
        var i = 0;
        var line = 1;
        var lineStart = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\n')
            {
                line++;
                lineStart = ++i;
            }
            else if (c == '/' && Next(text, i) == '/')
            {
                while (i < text.Length && text[i] != '\n')
                {
                    i++;
                }
            }
            else if (c == '(' && Next(text, i) == '*')
            {
                Skip(text, ref i, ref line, ref lineStart, "(*", "*)", nested: true);
            }
            else if (c == '/' && Next(text, i) == '*')
            {
                Skip(text, ref i, ref line, ref lineStart, "/*", "*/", nested: false);
            }
            else if (c == '{')
            {
                Skip(text, ref i, ref line, ref lineStart, "{", "}", nested: false);
            }
            else if (c is '\'' or '"')
            {
                i++;
                while (i < text.Length && text[i] != c && text[i] != '\n')
                {
                    i += text[i] == '$' ? 2 : 1;
                }

                i++;
            }
            else if (char.IsAsciiDigit(c))
            {
                SkipNumber(text, ref i);
            }
            else if (char.IsAsciiLetter(c) || c == '_')
            {
                var start = i;
                while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] == '_'))
                {
                    i++;
                }

                var word = text[start..i];
                if (i < text.Length && text[i] == '#' && LiteralPrefixes.Contains(word))
                {
                    SkipLiteral(text, ref i);
                    continue;
                }

                yield return new StWord(word, start, line, start - lineStart + 1);
            }
            else
            {
                i++;
            }
        }
    }

    /// <summary>Whole-word occurrences outside comments, strings and pragmas; case is ignored, as in IEC 61131-3.</summary>
    public static IEnumerable<StWord> Find(string text, string name) =>
        Words(text).Where(w => w.Text.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The text with every occurrence of the name replaced.</summary>
    public static string Replace(string text, string name, string replacement)
    {
        var hits = Find(text, name).ToList();
        if (hits.Count == 0)
        {
            return text;
        }

        var result = new System.Text.StringBuilder(text.Length);
        var at = 0;
        foreach (var hit in hits)
        {
            result.Append(text, at, hit.Index - at).Append(replacement);
            at = hit.Index + hit.Text.Length;
        }

        return result.Append(text, at, text.Length - at).ToString();
    }

    /// <summary>
    /// The text without its comments (//, (* *) also nested, /* */); strings and pragmas stay. A comment over several lines leaves its
    /// line breaks, so the lines keep their numbers.
    /// </summary>
    public static string StripComments(string text)
    {
        var result = new System.Text.StringBuilder(text.Length);
        var i = 0;
        var line = 1;
        var lineStart = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '/' && Next(text, i) == '/')
            {
                while (i < text.Length && text[i] != '\n')
                {
                    i++;
                }
            }
            else if ((c == '(' && Next(text, i) == '*') || (c == '/' && Next(text, i) == '*'))
            {
                var start = i;
                if (c == '(')
                {
                    Skip(text, ref i, ref line, ref lineStart, "(*", "*)", nested: true);
                }
                else
                {
                    Skip(text, ref i, ref line, ref lineStart, "/*", "*/", nested: false);
                }

                result.Append(' ').Append('\n', text.AsSpan(start, Math.Min(i, text.Length) - start).Count('\n'));
            }
            else if (c is '\'' or '"' or '{')
            {
                var start = i;
                if (c == '{')
                {
                    Skip(text, ref i, ref line, ref lineStart, "{", "}", nested: false);
                }
                else
                {
                    i++;
                    while (i < text.Length && text[i] != c && text[i] != '\n')
                    {
                        i += text[i] == '$' ? 2 : 1;
                    }

                    i++;
                }

                result.Append(text, start, Math.Min(i, text.Length) - start);
            }
            else
            {
                result.Append(c);
                i++;
            }
        }

        return result.ToString();
    }

    private static char Next(string text, int i) => i + 1 < text.Length ? text[i + 1] : '\0';

    /// <summary>
    /// 12, 1_000, 1.5, 1.5E-3, 16#FF. Stops before "..", so in ARRAY[1..GVL_Par.nMax] the name after the range is a word of its own.
    /// </summary>
    private static void SkipNumber(string text, ref int i)
    {
        Digits(text, ref i);
        if (i < text.Length && text[i] == '#')
        {
            SkipLiteral(text, ref i);
            return;
        }

        if (i + 1 < text.Length && text[i] == '.' && char.IsAsciiDigit(text[i + 1]))
        {
            i++;
            Digits(text, ref i);
        }

        if (i + 1 < text.Length && text[i] is 'E' or 'e')
        {
            var sign = text[i + 1] is '+' or '-' ? 1 : 0;
            if (i + 1 + sign < text.Length && char.IsAsciiDigit(text[i + 1 + sign]))
            {
                i += 1 + sign;
                Digits(text, ref i);
            }
        }

        static void Digits(string text, ref int i)
        {
            while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] == '_'))
            {
                i++;
            }
        }
    }

    private static void SkipLiteral(string text, ref int i)
    {
        i++; // '#'
        while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] is '_' or '.' or ':' or '-' or '+'))
        {
            i++;
        }
    }

    private static void Skip(string text, ref int i, ref int line, ref int lineStart, string open, string close, bool nested)
    {
        var depth = 0;
        while (i < text.Length)
        {
            if (string.CompareOrdinal(text, i, open, 0, open.Length) == 0 && (nested || depth == 0))
            {
                depth++;
                i += open.Length;
            }
            else if (string.CompareOrdinal(text, i, close, 0, close.Length) == 0)
            {
                i += close.Length;
                if (--depth == 0)
                {
                    return;
                }
            }
            else
            {
                if (text[i] == '\n')
                {
                    line++;
                    lineStart = i + 1;
                }

                i++;
            }
        }
    }
}
