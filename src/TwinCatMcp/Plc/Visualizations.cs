using System.Text.RegularExpressions;
using System.Xml.Linq;
using EnvDTE;
using TwinCatMcp.Session;

namespace TwinCatMcp.Plc;

/// <summary>Visualizations of the open PLC projects, read from their saved files. STA thread only.</summary>
public sealed partial class Visualizations(XaeSession session)
{
    private readonly PlcReader _reader = new(session);

    [GeneratedRegex("""n="StartVisu">"([^"]+)"<""")]
    private static partial Regex StartVisu();

    /// <summary>The visualization itself or all below the path, in tree order.</summary>
    public IEnumerable<PlcNode> Find(string? path) =>
        _reader.Roots(path).SelectMany(r => _reader.Walk(r, foldersOnly: true).Prepend(r)).Where(n => n.Kind == PlcKinds.Visualization);

    public PlcNode Resolve(string path)
    {
        var node = _reader.Resolve(path);
        return node.Kind == PlcKinds.Visualization
            ? node
            : throw new ToolException($"{node.Path} is a {(node.Depth == 0 ? "PLC project" : PlcKinds.NameOf(node.Kind))}, not a visualization. Use list_visualizations.");
    }

    public bool IsUnsaved(PlcNode node)
    {
        var file = FileOf(node);
        return session.Dte.Documents.Cast<Document>().Any(d => !d.Saved && SolutionFiles.SamePath(d.FullName, file));
    }

    public static VisuDocument Read(PlcNode node)
    {
        try
        {
            return VisuDocument.Parse(File.ReadAllText(FileOf(node)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ToolException($"The file of {node.Path} cannot be read: {e.Message} If it was never saved, use save_project.", e);
        }
    }

    /// <summary>Elements of other visualizations that mention the name, one line per visualization.</summary>
    public IEnumerable<string> Uses(PlcNode node)
    {
        var word = new Regex($@"(?<!\w){Regex.Escape(node.Name)}(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return Find(null).Where(n => n.Path != node.Path)
            .Select(n => (n.Path, Places: string.Join(", ", Read(n).Mentions(word))))
            .Where(u => u.Places.Length > 0)
            .Select(u => $"{u.Path} | {u.Places}");
    }

    /// <summary>Visualizations that show the given one in a frame.</summary>
    public IReadOnlyList<string> ShownIn(PlcNode node) => Find(null)
        .Where(n => n.Path != node.Path && Read(n).Elements.Any(e => e.References.Any(r => r.Name.Equals(node.Name, StringComparison.OrdinalIgnoreCase))))
        .Select(n => n.Path)
        .ToList();

    /// <summary>
    /// True when a client starts with it. StartVisu33 does not count: XAE puts the first visualization there without any client
    /// and leaves it unchanged when that is renamed.
    /// </summary>
    public static bool IsStart(PlcNode node)
    {
        // The folders on the disk are those of the tree.
        var folder = Path.GetDirectoryName(FileOf(node));
        for (var i = 1; i < node.Depth; i++)
        {
            folder = Path.GetDirectoryName(folder);
        }

        return Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.TcVMO")
            .SelectMany(f => StartVisu().Matches(File.ReadAllText(f)))
            .Any(m => m.Groups[1].Value.Equals(node.Name, StringComparison.OrdinalIgnoreCase));
    }

    private static string FileOf(PlcNode node) => PathIn(node.Item.ProduceXml(false)) ?? throw new ToolException($"XAE reports no file for {node.Path}.");

    internal static string? PathIn(string xml) => XElement.Parse(xml).Descendants("VSProperty")
        .FirstOrDefault(p => (string?)p.Element("Name") == "FullPath")?.Element("Value")?.Value is { Length: > 0 } path ? path : null;
}
