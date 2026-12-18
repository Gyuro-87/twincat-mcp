namespace TwinCatMcp.Plc;

/// <summary>What remains of the old name after XAE has renamed an object, and the part of it that is corrected here.</summary>
public static class RenameLeftovers
{
    /// <summary>Base types of a subrange, such as INT(0..GVL_Par.nMax).</summary>
    private static readonly HashSet<string> IntegerTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "SINT", "USINT", "INT", "UINT", "DINT", "UDINT", "LINT", "ULINT", "BYTE", "WORD", "DWORD", "LWORD",
    };

    /// <summary>
    /// The occurrences of the name that XAE leaves when it renames an object: a qualified name ("Name.") in a bound of a subrange type,
    /// and in an array bound that is an expression. Only constants can stand there, so the name is the renamed object.
    /// Proven for variable lists, parameter lists and enumerations, in variables, inputs, structure fields and aliases (PROBES, pilot H4).
    /// Anything else that is left is not certain to be the renamed object.
    /// </summary>
    public static List<StWord> InBounds(string declaration, string name) =>
        StLexer.Find(declaration, name).Where(w => IsQualified(declaration, w) && (InSubrange(declaration, w.Index) || InArray(declaration, w.Index))).ToList();

    public static string FixBounds(string declaration, string oldName, string newName)
    {
        var hits = InBounds(declaration, oldName);
        var result = new System.Text.StringBuilder(declaration.Length);
        var at = 0;
        foreach (var hit in hits)
        {
            result.Append(declaration, at, hit.Index - at).Append(newName);
            at = hit.Index + hit.Text.Length;
        }

        return result.Append(declaration, at, declaration.Length - at).ToString();
    }

    private static bool IsQualified(string text, StWord word)
    {
        var i = word.Index + word.Text.Length;
        while (i < text.Length && text[i] is ' ' or '\t')
        {
            i++;
        }

        return i < text.Length && text[i] == '.' && (i + 1 >= text.Length || text[i + 1] != '.');
    }

    /// <summary>Between "ARRAY[" and its "]" on the same statement.</summary>
    private static bool InArray(string text, int index)
    {
        for (var i = index - 1; i >= 0; i--)
        {
            if (text[i] is ';' or ']')
            {
                return false;
            }

            if (text[i] == '[')
            {
                var end = i - 1;
                while (end >= 0 && char.IsWhiteSpace(text[end]))
                {
                    end--;
                }

                return end >= 4 && text.AsSpan(end - 4, 5).Equals("ARRAY", StringComparison.OrdinalIgnoreCase)
                    && (end < 5 || !(char.IsAsciiLetterOrDigit(text[end - 5]) || text[end - 5] == '_'));
            }
        }

        return false;
    }

    /// <summary>Inside the parentheses of "INT(a..b)" on the same statement.</summary>
    private static bool InSubrange(string text, int index)
    {
        var depth = 0;
        var open = -1;
        for (var i = index - 1; i >= 0; i--)
        {
            var c = text[i];
            if (c == ';')
            {
                return false;
            }

            if (c == ')')
            {
                depth++;
            }
            else if (c == '(')
            {
                if (depth == 0)
                {
                    open = i;
                    break;
                }

                depth--;
            }
        }

        if (open < 0)
        {
            return false;
        }

        var end = open + 1;
        for (depth = 0; end < text.Length; end++)
        {
            if (text[end] == '(')
            {
                depth++;
            }
            else if (text[end] == ')')
            {
                if (depth == 0)
                {
                    break;
                }

                depth--;
            }
            else if (text[end] == ';')
            {
                return false;
            }
        }

        if (end >= text.Length || !text.AsSpan(open, end - open).Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        var before = open - 1;
        while (before >= 0 && char.IsWhiteSpace(text[before]))
        {
            before--;
        }

        var start = before;
        while (start >= 0 && (char.IsAsciiLetterOrDigit(text[start]) || text[start] == '_'))
        {
            start--;
        }

        return before > start && IntegerTypes.Contains(text[(start + 1)..(before + 1)]);
    }
}
