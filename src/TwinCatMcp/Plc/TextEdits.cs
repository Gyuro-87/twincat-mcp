using System.ComponentModel;
using System.Text;

namespace TwinCatMcp.Plc;

public sealed record TextEdit(
    [property: Description("Exact text to find, including whitespace. Must occur once unless replaceAll is set.")] string OldText,
    [property: Description("Text to put in its place; empty deletes it.")] string NewText,
    [property: Description("declaration or implementation; only needed when the text occurs in both.")] string? Section = null,
    [property: Description("Replace every occurrence.")] bool ReplaceAll = false);

/// <summary>Exact-text edits on the two sections of an object. All or nothing.</summary>
public static class TextEdits
{
    public sealed record Result(string? Declaration, string? Implementation, string Diff);

    public static Result Apply(PlcCode code, IReadOnlyList<TextEdit> edits)
    {
        if (edits.Count == 0)
        {
            throw new ToolException("edits must not be empty.");
        }

        var declaration = code.Declaration;
        var implementation = code.Implementation;
        var diff = new StringBuilder();
        for (var i = 0; i < edits.Count; i++)
        {
            var edit = edits[i];
            var number = edits.Count > 1 ? $"Edit {i + 1}: " : "";
            var suffix = edits.Count > 1 ? " Nothing was changed." : "";
            var oldText = PlcCode.Normalize(edit.OldText ?? "");
            var newText = PlcCode.Normalize(edit.NewText ?? "");
            if (oldText.Length == 0)
            {
                throw new ToolException($"{number}oldText must not be empty. Use set_pou_code to replace a whole section.{suffix}");
            }

            var section = FindSection(edit.Section, declaration, implementation, oldText, number, suffix);
            var text = section == "declaration" ? declaration! : implementation!;
            var positions = Positions(text, oldText);
            if (positions.Count > 1 && !edit.ReplaceAll)
            {
                throw new ToolException(
                    $"{number}oldText occurs {positions.Count} times in the {section} (lines {string.Join(", ", positions.Take(10).Select(p => LineOf(text, p)))}). "
                    + $"Add surrounding text or set replaceAll.{suffix}");
            }

            foreach (var position in positions)
            {
                AppendDiff(diff, section, text, position, oldText, newText);
            }

            var changed = text.Replace(oldText, newText, StringComparison.Ordinal);
            if (section == "declaration")
            {
                declaration = changed;
            }
            else
            {
                implementation = changed;
            }
        }

        return new Result(declaration, implementation, diff.ToString());
    }

    private static string FindSection(string? wanted, string? declaration, string? implementation, string oldText, string number, string suffix)
    {
        if (wanted is not (null or "" or "declaration" or "implementation"))
        {
            throw new ToolException($"{number}section must be 'declaration' or 'implementation'.{suffix}");
        }

        var inDeclaration = wanted != "implementation" && declaration?.Contains(oldText, StringComparison.Ordinal) == true;
        var inImplementation = wanted != "declaration" && implementation?.Contains(oldText, StringComparison.Ordinal) == true;
        return (inDeclaration, inImplementation) switch
        {
            (true, false) => "declaration",
            (false, true) => "implementation",
            (true, true) => throw new ToolException($"{number}oldText occurs in both sections. Set section.{suffix}"),
            _ => throw new ToolException($"{number}oldText not found.{Hint(declaration, implementation, oldText)}{suffix}"),
        };
    }

    /// <summary>The usual reason is different whitespace, so say where the text is when whitespace is ignored.</summary>
    private static string Hint(string? declaration, string? implementation, string oldText)
    {
        var needle = Squeeze(oldText).Text;
        foreach (var (section, text) in new[] { ("declaration", declaration), ("implementation", implementation) })
        {
            if (text is null || needle.Length == 0)
            {
                continue;
            }

            var (squeezed, map) = Squeeze(text);
            var index = squeezed.IndexOf(needle, StringComparison.Ordinal);
            if (index >= 0)
            {
                return $" It exists with different whitespace in the {section}, line {LineOf(text, map[index])}. Copy it exactly from get_pou_code.";
            }
        }

        return " The code may have changed; read it again with get_pou_code.";
    }

    private static (string Text, List<int> Map) Squeeze(string text)
    {
        var squeezed = new StringBuilder(text.Length);
        var map = new List<int>(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsWhiteSpace(text[i]))
            {
                squeezed.Append(text[i]);
                map.Add(i);
            }
        }

        return (squeezed.ToString(), map);
    }

    private static List<int> Positions(string text, string value)
    {
        var positions = new List<int>();
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
        {
            positions.Add(i);
        }

        return positions;
    }

    private static int LineOf(string text, int position) => text.AsSpan(0, position).Count('\n') + 1;

    /// <summary>Whole lines around one replacement.</summary>
    private static void AppendDiff(StringBuilder diff, string section, string text, int position, string oldText, string newText)
    {
        var start = position == 0 ? 0 : text.LastIndexOf('\n', position - 1) + 1;
        var after = position + oldText.Length;
        var end = after > 0 && after <= text.Length && text[after - 1] == '\n' ? after - 1 : text.IndexOf('\n', after);
        end = end < 0 ? text.Length : end;
        var before = text[start..Math.Max(end, start)];
        var rest = after <= end ? text[after..end] : "";
        var now = text[start..position] + newText + rest;
        diff.Append($"@@ {section} line {LineOf(text, position)}\n");
        foreach (var line in before.Split('\n'))
        {
            diff.Append('-').Append(line).Append('\n');
        }

        if (now.Length > 0)
        {
            foreach (var line in PlcCode.Lines(now))
            {
                diff.Append('+').Append(line).Append('\n');
            }
        }
    }
}
