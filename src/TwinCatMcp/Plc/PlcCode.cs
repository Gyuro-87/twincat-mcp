using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TwinCatMcp.Plc;

/// <summary>
/// Text of one object with \n line ends. A null section does not exist for the kind. GraphicalLanguage is set when the
/// implementation is a diagram, which is never read or written as text.
/// </summary>
public sealed record PlcCode(string Path, int Kind, string? Declaration, string? Implementation, string? GraphicalLanguage)
{
    /// <summary>Identifies the content, so that a later change can detect edits made in between.</summary>
    public string Hash { get; } = Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes($"{Declaration ?? "\u0001"}\0{Implementation ?? "\u0001"}\0{GraphicalLanguage}")))[..12];

    public int Length => (Declaration?.Length ?? 0) + (Implementation?.Length ?? 0);

    public static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>Lines as an editor shows them: a final line end does not add an empty line.</summary>
    public static string[] Lines(string text)
    {
        var lines = text.Split('\n');
        return lines.Length > 1 && lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    /// <param name="section">"declaration", "implementation" or null for both.</param>
    public string Format(string? section = null, int? startLine = null, int? endLine = null)
    {
        var text = new StringBuilder($"=== {Path} ({PlcKinds.NameOf(Kind)}) hash={Hash}\n");
        if (section != "implementation")
        {
            Append(text, "declaration", Declaration, startLine, endLine);
        }

        if (section != "declaration")
        {
            if (GraphicalLanguage is not null)
            {
                text.Append($"--- implementation: {GraphicalLanguage} diagram, not available as text\n");
            }
            else
            {
                Append(text, "implementation", Implementation, startLine, endLine);
            }
        }

        return text.ToString();
    }

    private static void Append(StringBuilder text, string name, string? content, int? startLine, int? endLine)
    {
        if (content is null)
        {
            return;
        }

        var lines = Lines(content);
        if (startLine is null && endLine is null)
        {
            text.Append($"--- {name}{(content.Length == 0 ? " (empty)" : "")}\n").Append(content);
            if (content.Length > 0 && !content.EndsWith('\n'))
            {
                text.Append('\n');
            }

            return;
        }

        var first = Math.Max(startLine ?? 1, 1);
        var last = Math.Min(endLine ?? lines.Length, lines.Length);
        text.Append($"--- {name}, lines {first}-{Math.Max(last, first - 1)} of {lines.Length}\n");
        for (var i = first; i <= last; i++)
        {
            text.Append(lines[i - 1]).Append('\n');
        }
    }

    public IEnumerable<CodeHit> Search(Regex pattern)
    {
        foreach (var (section, content) in new[] { ("declaration", Declaration), ("implementation", Implementation) })
        {
            var lines = content is null ? [] : Lines(content);
            for (var i = 0; i < lines.Length; i++)
            {
                if (pattern.IsMatch(lines[i]))
                {
                    yield return new CodeHit(Path, section, i + 1, lines[i].Trim());
                }
            }
        }
    }

    public static Regex SearchPattern(string pattern, bool regex, bool caseSensitive)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            throw new ToolException("pattern must not be empty.");
        }

        try
        {
            return new Regex(
                regex ? pattern : Regex.Escape(pattern),
                RegexOptions.CultureInvariant | (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase),
                TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException e)
        {
            throw new ToolException($"Invalid regular expression: {e.Message}", e);
        }
    }
}

public sealed record CodeHit(string Path, string Section, int Line, string Text)
{
    public override string ToString() => $"{Path} | {Section}:{Line} | {Text}";
}
