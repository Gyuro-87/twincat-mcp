using System.Xml.Linq;
using TCatSysManagerLib;
using TwinCatMcp.Session;

namespace TwinCatMcp.Plc;

/// <summary>An object in the tree of a PLC project. Depth 0 is the PLC project itself.</summary>
public sealed record PlcNode(ITcSmTreeItem Item, string Path, int Kind, int Depth)
{
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];
}

/// <summary>Reads the object tree and the code. STA thread only.</summary>
public sealed class PlcReader(XaeSession session)
{
    private const int ProjectKind = 600;
    private const int MaxCandidates = 10;

    private readonly IReadOnlyList<PlcProject> _projects = session.PlcProjects();

    /// <summary>One object, or the PLC project itself for "Plc1".</summary>
    public PlcNode Resolve(string path)
    {
        var segments = PlcPath.Parse(path);
        var found = new List<PlcNode>();
        foreach (var (name, rest) in PlcPath.Candidates(segments, _projects.Select(p => p.Name).ToList()))
        {
            foreach (var project in _projects.Where(p => p.Name == name))
            {
                if (Descend(Root(project), rest) is { } node && found.All(f => f.Path != node.Path))
                {
                    found.Add(node);
                }
            }
        }

        if (found.Count == 0)
        {
            // "MAIN" means the program, not its call in a task.
            found = _projects.SelectMany(p => Walk(Root(p)))
                .Where(n => n.Kind != PlcKinds.ProgramCall && PlcPath.EndsWith(n.Path, segments))
                .ToList();
        }

        return found.Count switch
        {
            1 => found[0],
            0 => throw new ToolException($"Object '{path}' not found. PLC projects: {ProjectNames()}. Use browse_project to list the objects."),
            _ => throw new ToolException(
                $"'{path}' is ambiguous: {string.Join(", ", found.Take(MaxCandidates).Select(f => f.Path))}{(found.Count > MaxCandidates ? ", ..." : "")}. "
                + "Use the full path."),
        };
    }

    /// <summary>Start nodes: the given object, or all PLC projects.</summary>
    public IReadOnlyList<PlcNode> Roots(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            return [Resolve(path)];
        }

        return _projects.Count > 0 ? _projects.Select(Root).ToList() : throw new ToolException("The solution contains no PLC project.");
    }

    /// <summary>All nodes below the start node in tree order. Hidden nodes are left out.</summary>
    /// <param name="foldersOnly">Do not enter objects: their members are left out, which saves most of the time in a large project.</param>
    public IEnumerable<PlcNode> Walk(PlcNode start, int maxDepth = int.MaxValue, bool foldersOnly = false)
    {
        foreach (var child in XaeSession.Children(start.Item))
        {
            session.Abandoned.ThrowIfCancellationRequested();
            var node = new PlcNode(child, $"{start.Path}/{child.Name}", child.ItemType, start.Depth + 1);
            if (PlcKinds.IsHidden(node.Kind))
            {
                continue;
            }

            yield return node;
            if (node.Depth < maxDepth && (!foldersOnly || node.Kind == PlcKinds.Folder))
            {
                foreach (var descendant in Walk(node, maxDepth, foldersOnly))
                {
                    yield return descendant;
                }
            }
        }
    }

    /// <summary>All objects with code at and below the path, in tree order.</summary>
    public IEnumerable<PlcNode> CodeNodes(string? path) =>
        Roots(path).SelectMany(r => Walk(r).Prepend(r)).Where(n => PlcKinds.HasCode(n.Kind));

    /// <summary>The objects of a PLC project for the variable check. Their texts are read only when they are needed.</summary>
    /// <param name="folder">Folder of the .plcproj, which knows the objects that are excluded from the build.</param>
    public List<PlcSymbol> Symbols(string project, string folder)
    {
        var root = Resolve(project);
        var excluded = ExcludedFromBuild(folder);
        return Walk(root, foldersOnly: true).Where(n => PlcKinds.HasDeclaration(n.Kind)).Select(n => Symbol(n, excluded)).ToList();
    }

    private PlcSymbol Symbol(PlcNode node, HashSet<string> excluded) => new(
        node.Name, node.Kind,
        () => PlcKinds.HasDeclaration(node.Kind) && !PlcKinds.IsAccessor(node.Kind) ? PlcCode.Normalize(((ITcPlcDeclaration)node.Item).DeclarationText ?? "") : null,
        () => Walk(node, node.Depth + 1).SelectMany(n => n.Kind == PlcKinds.Folder ? Walk(n, n.Depth + 1) : [n]).Select(n => Symbol(n, excluded)).ToList(),
        excluded.Contains(node.Name));

    private static HashSet<string> ExcludedFromBuild(string folder) => Directory.EnumerateFiles(folder, "*.plcproj")
        .SelectMany(f => XDocument.Load(f).Descendants())
        .Where(e => e.Name.LocalName == "ExcludeFromBuild" && e.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase))
        .Select(e => Path.GetFileNameWithoutExtension(Uri.UnescapeDataString((string?)e.Parent!.Attribute("Include") ?? "")))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static PlcCode Read(PlcNode node)
    {
        if (!PlcKinds.HasCode(node.Kind))
        {
            throw new ToolException($"{node.Path} is a {(node.Kind == ProjectKind ? "PLC project" : PlcKinds.NameOf(node.Kind))} and has no code.");
        }

        string? declaration = null;
        string? implementation = null;
        string? graphical = null;
        if (PlcKinds.HasDeclaration(node.Kind))
        {
            declaration = PlcCode.Normalize(((ITcPlcDeclaration)node.Item).DeclarationText ?? "");
        }

        if (PlcKinds.HasImplementation(node.Kind))
        {
            var body = (ITcPlcImplementation)node.Item;
            var language = (int)body.Language;
            if (PlcKinds.IsTextual(language))
            {
                implementation = PlcCode.Normalize(body.ImplementationText ?? "");
            }
            else
            {
                graphical = PlcKinds.LanguageName(language);
            }
        }

        return new PlcCode(node.Path, node.Kind, declaration, implementation, graphical);
    }

    private string ProjectNames() => _projects.Count > 0 ? string.Join(", ", _projects.Select(p => p.Name)) : "none";

    public static PlcNode Root(PlcProject project) => new(project.Nested, project.Name, ProjectKind, 0);

    private static PlcNode? Descend(PlcNode start, string[] segments)
    {
        var node = start;
        foreach (var segment in segments)
        {
            var child = XaeSession.Children(node.Item).FirstOrDefault(c => c.Name.Equals(segment, StringComparison.OrdinalIgnoreCase));
            if (child is null)
            {
                return null;
            }

            node = new PlcNode(child, $"{node.Path}/{child.Name}", child.ItemType, node.Depth + 1);
        }

        return node;
    }
}
