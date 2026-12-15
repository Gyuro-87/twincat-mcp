using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using EnvDTE;
using TwinCatMcp.Session;

namespace TwinCatMcp.Plc;

/// <summary>Visualizations of the open PLC projects, read from their saved files. STA thread only.</summary>
public sealed partial class Visualizations(XaeSession session)
{
    /// <summary>Sub type of CreateChild: import a file of XAE.</summary>
    private const int ImportFile = 58;

    /// <summary>Every new content is imported under this name first: an import that fails must not cost the original.</summary>
    private const string TrialName = "VIS_MCP_Trial";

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
    public static bool IsStart(PlcNode node) => ProjectFolder(node) is var folder && Directory.Exists(folder)
        && Directory.EnumerateFiles(folder, "*.TcVMO")
            .SelectMany(f => StartVisu().Matches(File.ReadAllText(f)))
            .Any(m => m.Groups[1].Value.Equals(node.Name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Texts of the PLC project of the visualization.</summary>
    public static VisuTexts Texts(PlcNode node) => VisuTexts.Parse(
        Directory.EnumerateFiles(ProjectFolder(node), "*.TcGTLO", SearchOption.AllDirectories).Select(File.ReadAllText));

    public static string ReadText(PlcNode node) => File.ReadAllText(FileOf(node));

    /// <summary>
    /// Replaces the content: DeleteChild and import of a file, the only way XAE offers (PROBES V3, route R2). The caller has
    /// checked that nothing is unsaved. Saves everything. On failure the old content is imported again.
    /// </summary>
    public PlcNode Replace(PlcNode node, string content)
    {
        var old = ReadText(node);
        var parent = _reader.Resolve(node.Path[..node.Path.LastIndexOf('/')]);
        var folder = Directory.CreateTempSubdirectory("twincat-mcp").FullName;
        try
        {
            Remove(parent, TrialName);
            if (!Import(parent, folder, TrialName, Trial(content, node.Name)))
            {
                var lines = VisuEditor.NamedLines(content);
                throw new ToolException($"XAE cannot load the new content of {node.Path}. Nothing was changed."
                    + (lines.Count > 0 ? $" The reason is probably {string.Join(", ", lines)}: XAE imports a Line only with the name Line. Ask the user to rename it in XAE." : ""));
            }

            Remove(parent, TrialName);
            PlcWriter.Delete(node);
            var imported = Import(parent, folder, node.Name, content);
            if (imported)
            {
                session.SaveAll();
                if (VisuEditor.SameContent(content, ReadText(node = PlcWriter.Child(parent, node.Name)!)))
                {
                    return node;
                }

                PlcWriter.Delete(node);
            }

            if (!Import(parent, folder, node.Name, old))
            {
                throw new ToolException($"XAE did not take the new content of {node.Path} and also not the old one: the visualization is missing now, also in the saved project. "
                    + "Ask the user to close XAE and to restore the files from git.");
            }

            session.SaveAll();
            throw new ToolException($"XAE {(imported ? "stored another content than was written for" : "did not load the new content of")} {node.Path}. The old content is back.");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A failed import leaves an entry without an object, which crashes XAE at the next opening once it is saved. So it is always removed.</summary>
    private static bool Import(PlcNode parent, string folder, string name, string content)
    {
        var file = Path.Combine(folder, name + ".TcVIS");
        File.WriteAllText(file, content.StartsWith('\uFEFF') ? content : "\uFEFF" + content, new UTF8Encoding(false));
        try
        {
            parent.Item.CreateChild("", ImportFile, null, file);
        }
        catch (Exception e) when (!XaeGateway.IsGone(e))
        {
            // Content that is not readable gives an exception, other errors give none.
        }

        if (PlcWriter.Child(parent, name) is not null)
        {
            return true;
        }

        Remove(parent, name);
        return false;
    }

    /// <summary>Removes the object and the entry of a failed import, if there is one.</summary>
    private static void Remove(PlcNode parent, string name)
    {
        foreach (var child in PlcWriter.Child(parent, name) is null ? new[] { name + ".TcVIS" } : [name])
        {
            try
            {
                parent.Item.DeleteChild(child);
            }
            catch (Exception e) when (!XaeGateway.IsGone(e) && child != name)
            {
                // There was no such entry.
            }
        }
    }

    /// <summary>The same content as another object.</summary>
    private static string Trial(string content, string name)
    {
        var id = Regex.Match(content, "<Visu Name=\"[^\"]+\" Id=\"\\{([^}]+)\\}\"").Groups[1].Value;
        return content.Replace(id, Guid.NewGuid().ToString()).Replace($"<Visu Name=\"{name}\"", $"<Visu Name=\"{TrialName}\"");
    }

    private static string ProjectFolder(PlcNode node)
    {
        // The folders on the disk are those of the tree.
        var folder = Path.GetDirectoryName(FileOf(node))!;
        for (var i = 1; i < node.Depth; i++)
        {
            folder = Path.GetDirectoryName(folder)!;
        }

        return folder;
    }

    private static string FileOf(PlcNode node) => PathIn(node.Item.ProduceXml(false)) ?? throw new ToolException($"XAE reports no file for {node.Path}.");

    internal static string? PathIn(string xml) => XElement.Parse(xml).Descendants("VSProperty")
        .FirstOrDefault(p => (string?)p.Element("Name") == "FullPath")?.Element("Value")?.Value is { Length: > 0 } path ? path : null;
}
