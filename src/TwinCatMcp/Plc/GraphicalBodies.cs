using System.Xml.Linq;
using EnvDTE;
using TwinCatMcp.Session;

namespace TwinCatMcp.Plc;

/// <summary>What a text search found in the saved files of graphical bodies (SPEC_0_6 5.2).</summary>
public sealed record GraphicalSearch(List<(string Path, int Count)> Found, List<string> NotSearched, int Searched)
{
    public static readonly GraphicalSearch None = new([], [], 0);

    public bool Any => Found.Count > 0 || NotSearched.Count > 0;

    /// <summary>The objects with places, as "PRG_A (2), PRG_B (1)".</summary>
    public string FoundList(int max) =>
        string.Join(", ", Found.Take(max).Select(f => $"{f.Path} ({f.Count})")) + (Found.Count > max ? ", ..." : "");

    public string NotSearchedList(int max) => string.Join(", ", NotSearched.Take(max)) + (NotSearched.Count > max ? ", ..." : "");

    /// <summary>Found places, for a line in front of or inside a reply.</summary>
    public string FoundText(string name, int max) =>
        $"{name} found as text in graphical bodies, not changed: {FoundList(max)}. A text match in the saved file; it can also be a comment or the title of a network.";
}

/// <summary>
/// Bodies of FBD, LD, SFC and CFC objects cannot be read through COM. Their saved file is read as text, never written
/// (SPEC_0_6 5.2). STA thread only, except Texts.
/// </summary>
public static class GraphicalBodies
{
    /// <param name="count">Places in one text of the body, e.g. a whole-word search.</param>
    public static GraphicalSearch Search(XaeSession session, PlcReader reader, IEnumerable<PlcCode> codes, Func<string, int> count)
    {
        var graphical = codes.Where(c => c.GraphicalLanguage is not null).ToList();
        if (graphical.Count == 0)
        {
            return GraphicalSearch.None;
        }

        var unsaved = session.Dte.Documents.Cast<Document>().Where(d => !d.Saved).Select(d => d.FullName).ToList();
        var found = new List<(string, int)>();
        var notSearched = new List<string>();
        foreach (var code in graphical)
        {
            var texts = FileOf(reader, code.Path) is { } file && !unsaved.Any(u => SolutionFiles.SamePath(u, file)) ? Read(file, code.Path) : null;
            if (texts is null)
            {
                notSearched.Add(code.Path);
                continue;
            }

            var places = texts.Sum(count);
            if (places > 0)
            {
                found.Add((code.Path, places));
            }
        }

        return new GraphicalSearch(found, notSearched, graphical.Count);
    }

    /// <summary>
    /// The texts of the body of the object at the path, in a saved .TcPOU: the values of the archive, without their quotes.
    /// Null when the body is not in the file. The path ends with the object and its members, e.g. ".../FB_A/M_Run".
    /// </summary>
    public static List<string>? Texts(string xml, string path)
    {
        var root = XDocument.Parse(xml).Root?.Elements().FirstOrDefault(e => e.Attribute("Name") is not null);
        if (root is null)
        {
            return null;
        }

        var segments = path.Split('/');
        var start = Array.FindLastIndex(segments, s => s.Equals((string?)root.Attribute("Name"), StringComparison.OrdinalIgnoreCase));
        if (start < 0)
        {
            return null;
        }

        var element = root;
        foreach (var segment in segments[(start + 1)..])
        {
            element = element.Elements().FirstOrDefault(e => segment.Equals((string?)e.Attribute("Name"), StringComparison.OrdinalIgnoreCase));
            if (element is null)
            {
                return null;
            }
        }

        return element.Element("Implementation")?.DescendantNodes().OfType<XText>().Select(t => Unquote(t.Value.Trim())).Where(t => t.Length > 0).ToList();
    }

    private static List<string>? Read(string file, string path)
    {
        try
        {
            return Texts(File.ReadAllText(file), path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>The file of the object, or of the object it is a member of.</summary>
    private static string? FileOf(PlcReader reader, string path)
    {
        for (var at = path.Length; at > 0; at = path.LastIndexOf('/', at - 1))
        {
            try
            {
                if (Visualizations.PathIn(reader.Resolve(path[..at]).Item.ProduceXml(false)) is { } file && file.EndsWith(".TcPOU", StringComparison.OrdinalIgnoreCase))
                {
                    return file;
                }
            }
            catch (Exception e) when (e is ToolException or System.Runtime.InteropServices.COMException or System.Xml.XmlException)
            {
                // Try the object this one is a member of.
            }
        }

        return null;
    }

    /// <summary>Values of the archive are written as "text".</summary>
    private static string Unquote(string value) =>
        value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal) : value;
}
