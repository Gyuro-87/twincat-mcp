using System.Globalization;
using System.Text.RegularExpressions;

namespace TwinCatMcp.Plc;

/// <summary>One compiler message as printed. Member is "FB_A.Level.Get" for a method, accessor, action or transition.</summary>
public sealed record RawMessage(string Severity, string? Code, string Text, string? File, string? Member, int? Line);

/// <summary>Parsed text of the Build pane. The counts are null when the compiler printed no summary.</summary>
public sealed record BuildOutput(IReadOnlyList<RawMessage> Messages, int? Errors, int? Warnings)
{
    public const string GenericError = "The operation could not be completed";
}

public static partial class BuildOutputParser
{
    // 4024: "C:\...\FB_A.TcPOU;FB_A.Reset(4) : error: text", the number may be missing. 4026 puts a code in front of the text.
    [GeneratedRegex(
        @"^(?:(?<source>\S.*?)(?:\((?<line>\d+)\))?\s*:\s+)?(?<level>error|warning|Fehler|Warnung)\s*(?:(?<code>[A-Z]+\d+)\s*)?:\s*(?:(?<code>[A-Z]+\d+)\s*:\s*)?(?<text>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Message();

    // "Compile complete -- 2 errors, 0 warnings" and "Build complete -- 2 errors, 0 warnings : no download possible!"
    [GeneratedRegex(@"^(?<what>\S.*?) -- (?<errors>\d+) (?:errors?|Fehler), (?<warnings>\d+) (?:warnings?|Warnung(?:en)?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Summary();

    public static bool HasSummary(string text) => Lines(text).Any(l => Summary().IsMatch(l));

    /// <summary>At least one PLC project was not compiled, because nothing had changed.</summary>
    public static bool IsUpToDate(string text) => Lines(text).Any(l => l.Equals("The application is up to date", StringComparison.OrdinalIgnoreCase));

    public static BuildOutput Parse(string text)
    {
        var messages = new List<RawMessage>();
        var summaries = new List<(string What, int Errors, int Warnings)>();
        var continued = 0;
        foreach (var line in Lines(text))
        {
            if (Summary().Match(line) is { Success: true } summary)
            {
                summaries.Add((summary.Groups["what"].Value, Number(summary.Groups["errors"]), Number(summary.Groups["warnings"])));
                continued = MaxContinued;
            }
            else if (Message().Match(line) is { Success: true } match)
            {
                messages.Add(Message(match));
                continued = 0;
            }
            else if (messages.Count > 0 && continued < MaxContinued && IsOpen(messages[^1].Text))
            {
                // A quoted piece of code may end with a line end: "'(n = 1);" + "' is no valid statement".
                messages[^1] = messages[^1] with { Text = messages[^1].Text + line };
                continued++;
            }
        }

        if (messages.Any(m => m.Severity == "error" && !IsGeneric(m)))
        {
            messages.RemoveAll(IsGeneric);
        }

        // Both summary lines repeat the same counts; each PLC project prints its own.
        var totals = summaries.GroupBy(s => s.What, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Errors: g.Sum(s => s.Errors), Warnings: g.Sum(s => s.Warnings)))
            .ToList();
        return totals.Count == 0
            ? new BuildOutput(messages, null, null)
            : new BuildOutput(messages, totals.Max(t => t.Errors), totals.Max(t => t.Warnings));
    }

    private const int MaxContinued = 5;

    private static bool IsOpen(string text) => text.Count(c => c == '\'') % 2 == 1;

    private static bool IsGeneric(RawMessage message) => message.Text.StartsWith(BuildOutput.GenericError, StringComparison.OrdinalIgnoreCase);

    private static RawMessage Message(Match match)
    {
        var source = match.Groups["source"] is { Success: true } s ? s.Value.Trim() : null;
        var parts = source?.Split(';', 2);
        return new RawMessage(
            match.Groups["level"].Value.ToUpperInvariant() is "ERROR" or "FEHLER" ? "error" : "warning",
            match.Groups["code"].Success ? match.Groups["code"].Value : null,
            match.Groups["text"].Value.Trim(),
            parts?[0].Trim(),
            parts?.Length > 1 ? parts[1].Trim() : null,
            match.Groups["line"].Success && int.TryParse(match.Groups["line"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null);
    }

    private static int Number(Group group) => int.Parse(group.Value, CultureInfo.InvariantCulture);

    private static IEnumerable<string> Lines(string text) => PlcCode.Normalize(text).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);
}

/// <summary>
/// A message with its place in the code. XaeLine is the number printed by the compiler and shown in the error list of XAE. Section and Line are only set
/// when the number certainly belongs to a line of the object.
/// </summary>
public sealed record BuildMessage(
    string Severity, string? Code, string Message, string? Object, string? Section, int? Line, string? SourceLine, int? XaeLine, string? Source)
{
    public static BuildMessage Locate(RawMessage raw, PlcCode? code)
    {
        // The compiler counts the declaration lines, including the empty one after a final line end, and then the body.
        string? section = null;
        int? line = null;
        string? text = null;
        if (code is not null && raw.Line is > 0 and var number)
        {
            var declaration = code.Declaration?.Split('\n') ?? [];
            var implementation = code.Implementation?.Split('\n') ?? [];
            if (number <= declaration.Length)
            {
                (section, line, text) = ("declaration", number, declaration[number - 1]);
            }
            else if (number - declaration.Length <= implementation.Length)
            {
                (section, line, text) = ("implementation", number - declaration.Length, implementation[number - declaration.Length - 1]);
            }
        }

        var source = raw.Member is null ? raw.File : $"{raw.File};{raw.Member}";
        return new BuildMessage(raw.Severity, raw.Code, raw.Text, code?.Path, section, line, text?.Trim(), raw.Line, code is null ? source : null);
    }

    /// <summary>The object a message belongs to, or null when it is not certain.</summary>
    public static string? FindObject(RawMessage raw, IReadOnlyCollection<string> paths)
    {
        if (raw.File is null)
        {
            return null;
        }

        var file = raw.File.Replace('/', '\\');
        var name = Path.GetFileNameWithoutExtension(file);
        var members = raw.Member?.Split('.') ?? [];
        if (members.Length > 0)
        {
            if (!members[0].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            members = members[1..];
        }

        var below = string.Concat(members.Select(m => "/" + m));
        var ending = $"/{name}{below}";
        var found = paths.Where(p => p.EndsWith(ending, StringComparison.OrdinalIgnoreCase)).ToList();
        if (found.Count > 1)
        {
            // The folders on disk are normally those of the tree: ...\Plc1\POUs\FB_A.TcPOU is Plc1/POUs/FB_A.
            var stem = "/" + file[..^Path.GetExtension(file).Length].Replace('\\', '/') + below;
            found = found.Where(p => stem.EndsWith("/" + p, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return found.Count == 1 ? found[0] : null;
    }
}
