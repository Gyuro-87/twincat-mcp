using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace TwinCatMcp.Plc;

/// <summary>A row of the GlobalTextList of a PLC project.</summary>
public sealed record TextRow(string Id, string Text);

/// <summary>The static text of an element and its text id; Id is empty when the element has none.</summary>
public sealed record PageText(string Page, string Uid, string Name, string Text, string Id)
{
    public override string ToString() => $"{Page} | {Uid} (\"{Name}\") \"{Text}\" id {(Id.Length > 0 ? Id : "none")}";
}

/// <summary>
/// Ids of the texts of one PLC project (SPEC_0_6 section 4.2). XAE takes the text of an imported page into the list only in
/// some sessions (PROBES T1), so the pages count as well as the list: a new text never gets an id that a page already uses.
/// </summary>
public sealed class VisuTexts
{
    private readonly Dictionary<string, string> _ids = new(StringComparer.Ordinal);
    private readonly HashSet<string> _used = new(StringComparer.Ordinal);

    /// <param name="textLists">Text of the .TcGTLO files.</param>
    /// <param name="pages">Text of the .TcVIS files of the same PLC project.</param>
    public static VisuTexts Parse(IEnumerable<string> textLists, IEnumerable<string>? pages = null) =>
        Of(textLists.SelectMany(VisuTextIds.ListRows), (pages ?? []).SelectMany(p => VisuTextIds.PageTexts("", p)));

    /// <summary>The list decides first, then the pages in their order: the first text with a free id keeps it.</summary>
    public static VisuTexts Of(IEnumerable<TextRow> list, IEnumerable<PageText> pages)
    {
        var texts = new VisuTexts();
        foreach (var row in list)
        {
            texts._used.Add(row.Id);
            texts._ids.TryAdd(row.Text, row.Id);
        }

        foreach (var page in pages.Where(p => p.Id.Length > 0))
        {
            if (!texts._ids.ContainsKey(page.Text) && !texts._used.Contains(page.Id))
            {
                texts._ids.Add(page.Text, page.Id);
            }

            texts._used.Add(page.Id);
        }

        return texts;
    }

    /// <summary>The id of the same text, or the lowest number that neither the list nor a page uses.</summary>
    public string IdOf(string text)
    {
        if (!_ids.TryGetValue(text, out var id))
        {
            id = Enumerable.Range(1, int.MaxValue).Select(i => i.ToString(CultureInfo.InvariantCulture)).First(_used.Add);
            _ids.Add(text, id);
        }

        return id;
    }
}

/// <summary>What is wrong with the text ids of one PLC project.</summary>
public sealed class TextFindings
{
    /// <summary>One id with different texts, on pages or in the list; each entry lists all uses of the id.</summary>
    public List<string> Collisions { get; } = [];

    /// <summary>Texts of pages whose id the list does not hold.</summary>
    public List<PageText> NotInList { get; } = [];

    public List<PageText> WithoutId { get; } = [];

    /// <summary>A text that the list holds under several ids.</summary>
    public List<string> ListTwice { get; } = [];

    /// <summary>Texts of pages that are missing from the runtime list or have another text there. Null: not compared.</summary>
    public List<PageText>? NotInRuntime { get; set; }

    public bool Clean => Collisions.Count == 0 && NotInList.Count == 0 && WithoutId.Count == 0 && ListTwice.Count == 0 && NotInRuntime is null or { Count: 0 };

    /// <summary>Pages with a text that a repair changes or imports again.</summary>
    public HashSet<string> PagesToRepair { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string Format(int max = 30)
    {
        var text = new StringBuilder();
        Section("Ids with different texts", Collisions);
        Section("Texts of pages that are not in the GlobalTextList", NotInList.Select(p => p.ToString()).ToList());
        Section("Texts without an id", WithoutId.Select(p => p.ToString()).ToList());
        Section("Texts that the GlobalTextList holds under several ids", ListTwice);
        if (NotInRuntime is { } runtime)
        {
            Section("Texts missing from the runtime text list of the last build, or with another text there", runtime.Select(p => p.ToString()).ToList());
        }

        return text.ToString();

        void Section(string title, List<string> lines)
        {
            if (lines.Count == 0)
            {
                return;
            }

            text.Append($"{title}: {lines.Count}\n").AppendJoin("", lines.Take(max).Select(l => $"  {l}\n"));
            if (lines.Count > max)
            {
                text.Append($"  ... and {lines.Count - max} more\n");
            }
        }
    }
}

/// <summary>Reads text ids from the files and compares them. No XAE needed.</summary>
public static partial class VisuTextIds
{
    /// <summary>Member of the element with the id of its static text.</summary>
    internal const long TextId = 823443203;

    /// <summary>Member with the static text itself (Texts.Text).</summary>
    internal const long StaticText = 390574330;

    [GeneratedRegex(@"<Project\b[^>]*>")]
    private static partial Regex ProjectTag();

    /// <summary>Rows of a .TcGTLO file in file order.</summary>
    public static IEnumerable<TextRow> ListRows(string textList) =>
        Rows(XmlSpan.Parse(textList.TrimStart('\uFEFF'))).Select(r => new TextRow(VisuEditor.Plain(r.Child("TextID")), VisuEditor.Plain(r.Child("TextDefault"))));

    /// <summary>Static texts of the elements of a .TcVIS file. Elements inside other elements are not read.</summary>
    public static IEnumerable<PageText> PageTexts(string page, string visualization)
    {
        var document = VisuDocument.Parse(visualization);
        var elements = VisuEditor.ElementSpans(visualization);
        for (var i = 0; i < elements.Count; i++)
        {
            var members = VisuEditor.MembersOf(elements[i]);
            var text = VisuEditor.Plain(members.FirstOrDefault(m => VisuEditor.IdOfMember(m) == StaticText)?.Child("Value"));
            if (text.Length == 0)
            {
                continue;
            }

            var id = VisuEditor.Plain(members.FirstOrDefault(m => VisuEditor.IdOfMember(m) == TextId)?.Child("Value"));
            yield return new PageText(page, document.Elements[i].Uid, document.Elements[i].Name, text, id);
        }
    }

    /// <summary>The runtime text list "Id;Default", one row a line. Null for an empty content.</summary>
    public static Dictionary<string, string> RuntimeRows(byte[] content)
    {
        var rows = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in Decode(content).Split('\n').Skip(1))
        {
            var row = line.TrimEnd('\r');
            var split = row.IndexOf(';', StringComparison.Ordinal);
            if (split > 0)
            {
                rows.TryAdd(row[..split], row[(split + 1)..]);
            }
        }

        return rows;
    }

    /// <summary>All findings of one PLC project. Pages in tree order; runtime null when there is no runtime list to compare.</summary>
    public static TextFindings Check(IReadOnlyList<TextRow> list, IReadOnlyList<PageText> pages, IReadOnlyDictionary<string, string>? runtime)
    {
        var findings = new TextFindings();
        var listed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in list)
        {
            listed.TryAdd(row.Id, row.Text);
        }

        foreach (var twice in list.GroupBy(r => r.Text, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            findings.ListTwice.Add($"\"{twice.Key}\": ids {string.Join(", ", twice.Select(r => r.Id))}");
        }

        foreach (var id in pages.Where(p => p.Id.Length > 0).GroupBy(p => p.Id, StringComparer.Ordinal))
        {
            var texts = id.Select(p => p.Text).Distinct(StringComparer.Ordinal).ToList();
            var inList = listed.TryGetValue(id.Key, out var listText);
            if (texts.Count > 1 || (inList && texts[0] != listText))
            {
                findings.Collisions.Add($"id {id.Key}: " + string.Join(", ", (inList ? [$"\"{listText}\" (GlobalTextList)"] : Array.Empty<string>())
                    .Concat(id.Select(p => $"\"{p.Text}\" ({p.Page} | {p.Uid})"))));
            }
        }

        findings.NotInList.AddRange(pages.Where(p => p.Id.Length > 0 && !listed.ContainsKey(p.Id)));
        findings.WithoutId.AddRange(pages.Where(p => p.Id.Length == 0));
        if (runtime is not null)
        {
            findings.NotInRuntime = pages.Where(p => p.Id.Length > 0 && (!runtime.TryGetValue(p.Id, out var shown) || !SameText(shown, p.Text))).ToList();
        }

        // The pages that a repair imports again: an id changes, or XAE still has to take a text into the list.
        var ids = VisuTexts.Of(list, pages);
        foreach (var page in pages.Where(p => p.Id != ids.IdOf(p.Text) || !listed.TryGetValue(p.Id, out var t) || t != p.Text))
        {
            findings.PagesToRepair.Add(page.Page);
        }

        return findings;
    }

    /// <summary>Texts of one page that the list does not hold as they are: the check after a write.</summary>
    public static List<PageText> AgainstList(IReadOnlyList<TextRow> list, IEnumerable<PageText> page)
    {
        var listed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in list)
        {
            listed.TryAdd(row.Id, row.Text);
        }

        return page.Where(p => p.Id.Length == 0 || !listed.TryGetValue(p.Id, out var text) || text != p.Text).ToList();
    }

    /// <summary>AMS port of the PLC project from the &lt;Project&gt; tag of a .tsproj or .xti, matched by the file name of its .plcproj.</summary>
    public static int? AmsPort(string systemFile, string plcProjectFile)
    {
        foreach (Match tag in ProjectTag().Matches(systemFile))
        {
            var path = Attribute(tag.Value, "PrjFilePath");
            if (path is not null && Path.GetFileName(path.Replace('\\', '/')).Equals(plcProjectFile, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(Attribute(tag.Value, "AmsPort"), CultureInfo.InvariantCulture, out var port))
            {
                return port;
            }
        }

        return null;

        static string? Attribute(string tag, string name) => Regex.Match(tag, $"\\b{name}=\"([^\"]*)\"") is { Success: true } m ? m.Groups[1].Value : null;
    }

    /// <summary>
    /// The runtime list was written with the ANSI code page of Windows (PROBES T3). A text with characters outside of it shows
    /// as '?' there, so a '?' matches any character.
    /// </summary>
    private static bool SameText(string shown, string text) =>
        shown.Length == text.Length && shown.Zip(text).All(c => c.First == c.Second || c.First == '?');

    private static string Decode(byte[] content)
    {
        if (content.Length >= 3 && content[0] == 0xEF && content[1] == 0xBB && content[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(content, 3, content.Length - 3);
        }

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content);
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding((int)GetACP()).GetString(content);
        }
    }

    private static IEnumerable<XmlSpan> Rows(XmlSpan span) => span.Child("TextID") is not null ? [span] : span.Children.SelectMany(Rows);

    [DllImport("kernel32.dll")]
    private static extern uint GetACP();
}
