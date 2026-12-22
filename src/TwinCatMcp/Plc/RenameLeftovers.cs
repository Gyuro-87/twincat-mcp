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

    /// <summary>Header keywords before the name of the object itself.</summary>
    private static readonly HashSet<string> Headers = new(StringComparer.OrdinalIgnoreCase)
    {
        "PROGRAM", "FUNCTION_BLOCK", "FUNCTION", "TYPE", "INTERFACE", "METHOD", "PROPERTY", "ACTION",
    };

    /// <summary>
    /// The doubled form "New.New." that XAE itself makes when it renames a variable list on some projects (PROBES, probe H9-1).
    /// Each hit is the first of the two words. Comments and strings are skipped; "X.New.New." is a member of X and not a hit.
    /// </summary>
    public static List<StWord> Doubled(string text, string name)
    {
        var words = StLexer.Words(text).ToList();
        var hits = new List<StWord>();
        for (var i = 0; i + 1 < words.Count; i++)
        {
            var (first, second) = (words[i], words[i + 1]);
            if (first.Text.Equals(name, StringComparison.OrdinalIgnoreCase) && second.Text.Equals(name, StringComparison.OrdinalIgnoreCase)
                && IsQualified(text, first) && IsQualified(text, second)
                && text.AsSpan(first.Index + first.Text.Length, second.Index - first.Index - first.Text.Length).Trim().SequenceEqual(".")
                && !AfterDot(text, first.Index))
            {
                hits.Add(first);
            }
        }

        return hits;
    }

    /// <summary>"New.New.x" becomes "New.x"; nothing else changes.</summary>
    public static string FixDoubled(string text, string name)
    {
        var hits = Doubled(text, name);
        if (hits.Count == 0)
        {
            return text;
        }

        var words = StLexer.Words(text).ToList();
        var result = new System.Text.StringBuilder(text.Length);
        var at = 0;
        foreach (var hit in hits)
        {
            // Drop "New." up to the second word.
            var second = words[words.FindIndex(w => w.Index == hit.Index) + 1];
            result.Append(text, at, hit.Index - at);
            at = second.Index;
        }

        // "New.New.New." loses one "New." per pass.
        return FixDoubled(result.Append(text, at, text.Length - at).ToString(), name);
    }

    /// <summary>
    /// True when the renamed object may have a member of its own new name, so that "New.New." can be a valid reference and is
    /// not corrected. Conservative: any use of the name in its declaration counts, except the name in the header line.
    /// </summary>
    public static bool HasMember(string? declaration, IEnumerable<string> children, string name)
    {
        if (children.Any(c => c.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (declaration is null)
        {
            return false;
        }

        var words = StLexer.Words(declaration).ToList();
        return words.Where((w, i) => w.Text.Equals(name, StringComparison.OrdinalIgnoreCase) && !(i > 0 && Headers.Contains(words[i - 1].Text))).Any();
    }

    private static bool AfterDot(string text, int index)
    {
        var i = index - 1;
        while (i >= 0 && text[i] is ' ' or '\t')
        {
            i--;
        }

        // "1..New" is a range, not a member access.
        return i >= 0 && text[i] == '.' && (i == 0 || text[i - 1] != '.');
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
