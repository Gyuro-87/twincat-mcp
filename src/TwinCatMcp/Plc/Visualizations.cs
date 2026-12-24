using System.Text.RegularExpressions;
using System.Xml.Linq;
using EnvDTE;
using TwinCatMcp.Session;

namespace TwinCatMcp.Plc;

/// <summary>A place in a visualization that uses a name.</summary>
public sealed record VisuUse(PlcNode Node, VisuHit Hit)
{
    public override string ToString() => $"{Node.Path} | {Hit}";
}

/// <summary>Visualizations of the open PLC projects, read from their saved files. STA thread only.</summary>
public sealed partial class Visualizations(XaeSession session)
{
    /// <summary>Sub type of CreateChild: import a file of XAE.</summary>
    private const int ImportFile = 58;

    private readonly PlcReader _reader = new(session);
    private readonly Dictionary<string, VariableCheck> _checks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<PlcSymbol>> _symbols = new(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex("""n="StartVisu">"([^"]+)"<""")]
    private static partial Regex StartVisu();

    /// <summary>The start visualization of each client; the manager's own one is followed by StartVisu33 and does not count.</summary>
    [GeneratedRegex("""<(?:n n="StartVisu" />|v n="StartVisu">"([^"]*)"</v>)(?!\s*<[nv] n="StartVisu33")""")]
    private static partial Regex ClientStart();

    /// <summary>The way in XAE to the start visualization of a client (SPEC_0_6 7.3, G7 closed).</summary>
    public const string StartWay = "The user sets it in XAE: Visualization Manager > double-click the client (e.g. TargetVisualization) > Start visualization.";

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

    /// <summary>Visualizations at and below the paths, each once; null or empty for all.</summary>
    public List<PlcNode> FindAll(IReadOnlyList<string>? scope) => (scope is null or { Count: 0 } ? Find(null) : scope.SelectMany(Find))
        .DistinctBy(n => n.Path, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Every place with the name in the saved files of the visualizations.</summary>
    public static List<VisuUse> Uses(IEnumerable<PlcNode> visualizations, string name) =>
        visualizations.SelectMany(n => Read(n).Find(name).Select(h => new VisuUse(n, h))).ToList();

    /// <summary>Frames of the same PLC project that show the visualization, as "path | uid (Frame "name")".</summary>
    public List<string> FramesOf(PlcNode node) => Find(ProjectOf(node))
        .Where(n => n.Path != node.Path)
        .SelectMany(n => Read(n).Elements.Where(e => e.References.Any(r => r.Name.Equals(node.Name, StringComparison.OrdinalIgnoreCase)))
            .Select(e => $"{n.Path} | {e.Uid} ({e.Type} \"{e.Name}\")"))
        .ToList();

    /// <summary>Frames of the same PLC project that show the visualization and pass parameters to it (SPEC_0_6 8.3 rule 7).</summary>
    public List<string> ParameterFramesOf(PlcNode node) => Find(ProjectOf(node))
        .Where(n => n.Path != node.Path)
        .SelectMany(n => Read(n).Elements.Where(e => e.References.Any(r => r.Name.Equals(node.Name, StringComparison.OrdinalIgnoreCase) && r.Details.Count > 0))
            .Select(e => $"{n.Path} | {e.Uid} ({e.Type} \"{e.Name}\")"))
        .ToList();

    /// <summary>The kind (PlcKinds) of a type of the PLC project, or null when it is not there or not unique.</summary>
    public int? KindOf(PlcNode node, string type)
    {
        var project = ProjectOf(node);
        if (!_symbols.TryGetValue(project, out var symbols))
        {
            _symbols[project] = symbols = _reader.Symbols(project, ProjectFolder(node));
        }

        return symbols.Where(s => s.Name.Equals(type, StringComparison.OrdinalIgnoreCase)).ToList() is [var one] ? one.Kind : null;
    }

    /// <summary>True when a TargetVisualization or WebVisualization exists. Only then the compiler looks at visualizations.</summary>
    public bool HasClient(string project) => XaeSession.Children(_reader.Resolve(project).Item)
        .Any(c => c.ItemType == PlcKinds.VisualizationManager && c.ChildCount > 0);

    public static string ProjectOf(PlcNode node) => node.Path.Split('/')[0];

    public List<string> Unsaved(IEnumerable<PlcNode> nodes) => nodes.Where(IsUnsaved).Select(n => n.Path).ToList();

    /// <summary>Why a place cannot be changed, also for reasons outside of the element. Null when it can.</summary>
    public string? BlockedBy(VisuUse use) => use.Hit.Blocked
        ?? (VisuEditor.NamedLines(ReadText(use.Node)) is { Count: > 0 } lines ? $"XAE does not import the visualization, because {string.Join(", ", lines)} is a line with a name of its own" : null)
        ?? (use.Hit.Uid is null && FramesOf(use.Node) is { Count: > 0 } frames ? $"a frame would lose its parameter: {string.Join(", ", frames)}" : null);

    /// <summary>Visualizations that show the given one in a frame.</summary>
    public IReadOnlyList<string> ShownIn(PlcNode node) => Find(null)
        .Where(n => n.Path != node.Path && Read(n).Elements.Any(e => e.References.Any(r => r.Name.Equals(node.Name, StringComparison.OrdinalIgnoreCase))))
        .Select(n => n.Path)
        .ToList();

    /// <summary>Checks expressions of the visualization against the declarations as they are in XAE now.</summary>
    /// <param name="document">Its content, which need not be saved yet.</param>
    public List<CheckedVariable> Check(PlcNode node, VisuDocument document, Func<VisuExpression, bool>? selected = null)
    {
        var expressions = document.Expressions().Where(e => selected?.Invoke(e) != false).ToList();
        if (expressions.Count == 0)
        {
            return [];
        }

        var check = Checker(node);
        return expressions.Select(e => new CheckedVariable(
            node.Path, e, e.Ignored is { } reason ? new VariableResult(VariableState.NotChecked, reason) : check.Check(TableIndex(e.Text), document.Interface))).ToList();
    }

    /// <summary>A column of a table names its row with INDEX, which only the table declares (PROBES E6).</summary>
    private static string TableIndex(string expression) => expression.Replace("[INDEX]", "[0]", StringComparison.Ordinal);

    /// <summary>The data array of a table as the table must copy it (SPEC_0_7 4.2).</summary>
    public VisuTableData Table(PlcNode node, string expression, string visuInterface) => VisuTable.Resolve(Checker(node), expression, visuInterface);

    /// <summary>One expression as the visualization sees it, with the type of a single variable.</summary>
    public VariableResult CheckExpression(PlcNode node, string expression, string visuInterface) => Checker(node).Check(expression, visuInterface);

    /// <summary>A type of the PLC project with its aliases followed (SPEC_0_7 2.2 rule 3).</summary>
    public string FollowAliases(PlcNode node, string type) => Checker(node).FollowAliases(type);

    private VariableCheck Checker(PlcNode node)
    {
        var project = ProjectOf(node);
        if (!_checks.TryGetValue(project, out var check))
        {
            _checks[project] = check = new VariableCheck(_reader.Symbols(project, ProjectFolder(node)));
        }

        return check;
    }

    /// <summary>
    /// A note when a client of the PLC project has no start visualization, or one that is not a visualization of the project;
    /// empty otherwise. XAE then shows any visualization at runtime (PROBES, M22 N4).
    /// </summary>
    public string StartNote(string project)
    {
        var nodes = Find(project).ToList();
        if (nodes.Count == 0 || !HasClient(project) || ProjectFolder(nodes[0]) is not { } folder || !Directory.Exists(folder))
        {
            return "";
        }

        var starts = Directory.EnumerateFiles(folder, "*.TcVMO").SelectMany(f => ClientStart().Matches(File.ReadAllText(f))).Select(m => m.Groups[1].Value).ToList();
        if (starts.Any(s => s.Length == 0))
        {
            return $"Note: a client of {project} has no start visualization; at runtime XAE shows any visualization. {StartWay}\n";
        }

        var unknown = starts.Where(s => !nodes.Any(n => n.Name.Equals(s, StringComparison.OrdinalIgnoreCase))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return unknown.Count > 0 ? $"Note: a client of {project} starts with {string.Join(", ", unknown)}, which is not a visualization of the project. {StartWay}\n" : "";
    }

    /// <summary>Elements in the visualizations of the PLC project whose change of page has this fixed target, case ignored.</summary>
    public List<string> TargetsOf(string project, string name, string? except = null) => Find(project)
        .Where(n => except is null || !n.Path.Equals(except, StringComparison.OrdinalIgnoreCase))
        .SelectMany(n => Read(n).Elements.Where(e => e.Actions.Any(a => a.Target?.Equals(name, StringComparison.OrdinalIgnoreCase) == true))
            .Select(e => $"{n.Path} | {e.Uid} ({e.Type} \"{e.Name}\")"))
        .ToList();

    /// <summary>Elements whose change of page takes its target from an expression.</summary>
    public List<string> ExpressionTargets(string project) => Find(project)
        .SelectMany(n => Read(n).Elements.SelectMany(e => e.Actions.Where(a => a.Expression is { Length: > 0 })
            .Select(a => $"{n.Path} | {e.Uid} ({e.Type} \"{e.Name}\") | {a.Expression}")))
        .ToList();

    /// <summary>The declarations have changed since the last check.</summary>
    public void ForgetDeclarations()
    {
        _checks.Clear();
        _symbols.Clear();
    }

    /// <summary>
    /// True when a client starts with it. StartVisu33 does not count: XAE puts the first visualization there without any client
    /// and leaves it unchanged when that is renamed.
    /// </summary>
    public static bool IsStart(PlcNode node) => ProjectFolder(node) is var folder && Directory.Exists(folder)
        && Directory.EnumerateFiles(folder, "*.TcVMO")
            .SelectMany(f => StartVisu().Matches(File.ReadAllText(f)))
            .Any(m => m.Groups[1].Value.Equals(node.Name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Text ids of the PLC project of the visualization: its list and its pages (SPEC_0_6 section 4.2).</summary>
    public static VisuTexts Texts(PlcNode node) => TextsIn(ProjectFolder(node));

    /// <summary>Rows of the GlobalTextList of the PLC project of the visualization.</summary>
    public static List<TextRow> TextList(PlcNode node) => TextListIn(ProjectFolder(node));

    /// <summary>
    /// Text ids of the PLC project in the folder. Only files that its .plcproj lists count: a copy left in the folder is not
    /// part of the project. A file that cannot be read is named.
    /// </summary>
    internal static VisuTexts TextsIn(string folder) => VisuTexts.Of(
        TextListIn(folder),
        ProjectFiles(folder, ".TcVIS").SelectMany(f => ReadFile(f, text => VisuTextIds.PageTexts(Path.GetFileNameWithoutExtension(f), text).ToList())));

    internal static List<TextRow> TextListIn(string folder) =>
        ProjectFiles(folder, ".TcGTLO").SelectMany(f => ReadFile(f, text => VisuTextIds.ListRows(text).ToList())).ToList();

    /// <summary>Files of one kind that the .plcproj in the folder lists, in its order.</summary>
    internal static List<string> ProjectFiles(string folder, string extension)
    {
        var project = Directory.EnumerateFiles(folder, "*.plcproj").FirstOrDefault()
            ?? throw new ToolException($"{folder} has no .plcproj, so the text ids of its visualizations cannot be read.");
        return ReadFile(project, text => VisuTextIds.Listed(text, extension)).Select(f => Path.GetFullPath(Path.Combine(folder, f))).ToList();
    }

    private static T ReadFile<T>(string file, Func<string, T> read)
    {
        try
        {
            return read(File.ReadAllText(file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ToolException or InvalidOperationException or System.Xml.XmlException)
        {
            throw new ToolException($"{file} cannot be read for the text ids: {e.Message.Trim()}", e);
        }
    }

    /// <summary>The static texts of the saved visualizations, in tree order.</summary>
    public static List<PageText> PageTexts(IEnumerable<PlcNode> nodes) => nodes.SelectMany(n => VisuTextIds.PageTexts(n.Path, ReadText(n))).ToList();

    /// <summary>
    /// The runtime text list that the last build wrote for the PLC project of the visualization (PROBES T3), or null when there
    /// is none. Where: _Boot/&lt;target&gt;/Plc/Port_&lt;AMS port&gt;/Visu next to the TwinCAT project.
    /// </summary>
    public (string File, Dictionary<string, string> Rows)? RuntimeTexts(PlcNode node)
    {
        var folder = ProjectFolder(node);
        var plcProjects = Directory.EnumerateFiles(folder, "*.plcproj").Select(Path.GetFileName).OfType<string>().ToList();
        foreach (var system in session.TwinCatProjects().Select(p => Path.GetDirectoryName(p.FullName)!).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var files = Directory.EnumerateFiles(system, "*.tsproj").Concat(Directory.EnumerateFiles(system, "*.xti", SearchOption.AllDirectories));
            var port = files.SelectMany(f => plcProjects.Select(p => VisuTextIds.AmsPort(File.ReadAllText(f), p))).FirstOrDefault(p => p is not null);
            var boot = Path.Combine(system, "_Boot");
            if (port is null || !Directory.Exists(boot))
            {
                continue;
            }

            var name = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"port_{port}.globaltextlist.txt");
            var list = Directory.EnumerateDirectories(boot)
                .Select(t => new FileInfo(Path.Combine(t, "Plc", $"Port_{port}", "Visu", name)))
                .Where(f => f.Exists).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (list is not null)
            {
                return (list.FullName, VisuTextIds.RuntimeRows(File.ReadAllBytes(list.FullName)));
            }
        }

        return null;
    }


    public static string ReadText(PlcNode node) => File.ReadAllText(FileOf(node));

    /// <summary>
    /// Replaces the content: DeleteChild and import of a file, the only way XAE offers (PROBES V3, route R2). The caller has
    /// checked that nothing is unsaved. Saves everything. On failure the old content is imported again, see VisuReplacement.
    /// </summary>
    public PlcNode Replace(PlcNode node, string content)
    {
        ReplaceAll([(node, content)], null);
        return _reader.Resolve(node.Path);
    }

    /// <summary>Several visualizations and other work as one change, see VisuReplacement.RunAll.</summary>
    internal void ReplaceAll(IReadOnlyList<(PlcNode Node, string Content)> changes, VisuSideWork? work)
    {
        var targets = new List<XaeTarget>();
        try
        {
            var jobs = new List<VisuJob>();
            foreach (var (node, content) in changes)
            {
                var xae = new XaeTarget(session, _reader.Resolve(node.Path[..node.Path.LastIndexOf('/')]), node);
                targets.Add(xae);
                IVisuTarget target = xae;
#if VISU_FAULTS
                target = new VisuFaults(target); // only in the test build of dev/smoke, see the project file
#endif
                var file = FileOf(node);
                jobs.Add(new VisuJob(target, node.Path, content, Trial(content, node.Name), old =>
                {
                    var backup = VisuBackup.Create(session.SolutionKey, node.Path, file, old);
                    session.BackupFile = session.BackupFile is { } others ? $"{others}, {backup.File}" : backup.File;
                    return backup;
                }));
            }

            VisuReplacement.RunAll(jobs, work);
        }
        finally
        {
            session.BackupFile = null;
            targets.ForEach(t => t.Dispose());
        }
    }

    private sealed class XaeTarget(XaeSession session, PlcNode parent, PlcNode node) : IVisuTarget, IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("twincat-mcp").FullName;

        public bool Import(string name, byte[] content) => Visualizations.Import(parent, _folder, name, content);

        public void Remove(string name) => Visualizations.Remove(parent, name);

        public void Delete() => PlcWriter.Delete(node);

        public void Save() => session.SaveAll();

        public byte[] Read() => File.ReadAllBytes(FileOf(PlcWriter.Child(parent, node.Name) ?? throw new ToolException($"{node.Path} is missing in XAE.")));

        public void Dispose()
        {
            try
            {
                Directory.Delete(_folder, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A temporary folder that is still in use must not hide the result.
            }
        }
    }

    /// <summary>A failed import leaves an entry without an object, which crashes XAE at the next opening once it is saved. So it is always removed.</summary>
    private static bool Import(PlcNode parent, string folder, string name, byte[] content)
    {
        var file = Path.Combine(folder, name + ".TcVIS");
        File.WriteAllBytes(file, content);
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
        return content.Replace(id, Guid.NewGuid().ToString()).Replace($"<Visu Name=\"{name}\"", $"<Visu Name=\"{VisuReplacement.TrialName}\"");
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
