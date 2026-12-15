using System.ComponentModel;
using System.Globalization;
using System.Text;
using ModelContextProtocol.Server;
using TwinCatMcp.Plc;
using TwinCatMcp.Session;

namespace TwinCatMcp.Tools;

/// <summary>PLC visualizations (.TcVIS), SPEC_0_5 section 4.1.</summary>
[McpServerToolType]
public sealed class VisuTools(XaeGateway gateway, ChangeRunner runner)
{
    private const int MaxChars = 40_000;

    [McpServerTool(Name = "list_visualizations", ReadOnly = true, OpenWorld = false)]
    [Description("List the PLC visualizations with their used area, number of elements and the visualizations they show in frames.")]
    public Task<string> ListVisualizations(
        [Description("Folder to start from; default: all PLC projects.")] string? folder = null,
        CancellationToken cancellationToken = default)
        => gateway.CallAsync("list_visualizations", s =>
        {
            s.EnsureProject();
            var visualizations = new Visualizations(s);
            var text = new StringBuilder();
            foreach (var node in visualizations.Find(folder))
            {
                s.Abandoned.ThrowIfCancellationRequested();
                text.Append(node.Path);
                try
                {
                    var document = Visualizations.Read(node);
                    var frames = document.Elements.SelectMany(e => e.References).Select(r => r.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    text.Append($"  {document.Width} x {document.Height}, {document.Elements.Count} elements")
                        .Append(frames.Count > 0 ? $", frames: {string.Join(", ", frames)}" : "")
                        .Append(Visualizations.IsStart(node) ? ", start visualization" : "")
                        .Append(visualizations.IsUnsaved(node) ? ", has unsaved edits that are not counted" : "");
                }
                catch (ToolException e)
                {
                    text.Append($"  not readable: {e.Message}");
                }

                text.Append('\n');
            }

            return text.Length > 0 ? text.ToString() : "No visualizations.";
        }, cancellationToken, ProjectTools.ConnectTimeout);

    [McpServerTool(Name = "get_visualization", ReadOnly = true, OpenWorld = false)]
    [Description("Read a PLC visualization: interface, elements with position, properties, frame references and tap/toggle inputs, and a content hash.")]
    public Task<string> GetVisualization(
        [Description("Path, e.g. Plc1/VISUs/VIS_Main. A unique ending such as VIS_Main is enough.")] string path,
        [Description("Only this element: its uid (GenElemInst_2) or name.")] string? element = null,
        [Description("Also list properties with their default value and internal members.")] bool includeAll = false,
        CancellationToken cancellationToken = default)
        => gateway.CallAsync("get_visualization", s =>
        {
            s.EnsureProject();
            var visualizations = new Visualizations(s);
            var node = visualizations.Resolve(path);
            return visualizations.IsUnsaved(node)
                ? throw new ToolException($"{node.Path} has unsaved edits in XAE, and only the saved file can be read. Ask the user to save it, or use save_project.")
                : Visualizations.Read(node).Format(node.Path, string.IsNullOrWhiteSpace(element) ? null : element.Trim(), includeAll, MaxChars);
        }, cancellationToken, ProjectTools.ConnectTimeout);

    [McpServerTool(Name = "list_visu_element_types", ReadOnly = true, OpenWorld = false)]
    [Description("List the supported visualization element types, or the properties of one type with kind, values and default. Needs no XAE.")]
    public static string ListVisuElementTypes(
        [Description("Type, e.g. Rectangle; default: list the types.")] string? type = null)
    {
        if (string.IsNullOrWhiteSpace(type))
        {
            return string.Concat(VisuMap.Types.Select(t =>
                $"{t.Type}  {Shown(t).Count()} properties, {Shown(t).Count(p => p.Verified)} of them verified\n"))
                + "Verified for TwinCAT 3.1.4024.78. get_visualization shows elements of other types as far as their members are known.";
        }

        var found = VisuMap.Get(type);
        var text = new StringBuilder($"{found.Type} ({found.TypeName}). [r] = not verified, for reading only.\n");
        foreach (var p in Shown(found))
        {
            text.Append($"{p.Path}  {Kind(p)}{(string.IsNullOrEmpty(p.Default) ? "" : $", default {p.Default}")}{(p.Verified ? "" : "  [r]")}\n");
        }

        return text.ToString();
    }

    [McpServerTool(Name = "create_visualization", Destructive = false, OpenWorld = false)]
    [Description("Create an empty PLC visualization and save. The first one in a project also adds objects and libraries; the reply lists them.")]
    public Task<string> CreateVisualization(
        [Description("Full path of the new visualization, e.g. Plc1/VISUs/VIS_Main. The parent must exist.")] string path,
        CancellationToken cancellationToken = default)
        => runner.RunAsync("create_visualization", s =>
        {
            var writer = new PlcWriter(s);
            var (parent, name) = writer.ResolveNew(path);
            PlcWriter.RequireContainer(parent);
            var project = writer.Reader.Resolve(parent.Path.Split('/')[0]);
            var objects = Objects(writer.Reader, project);
            var files = LibraryFiles(s);
            var node = writer.ChangeStructure(created =>
            {
                var visualization = PlcWriter.Create(parent, name, PlcKinds.Visualization, null);
                created.Add(visualization);
                return visualization;
            });

            var document = Visualizations.Read(node); // proves that the file is there
            var text = new StringBuilder($"Created and saved {node.Path} (visualization). hash={document.Hash}\n");
            var added = Objects(writer.Reader, project).Except(objects, StringComparer.OrdinalIgnoreCase).Where(o => o != node.Path).ToList();
            if (added.Count > 0)
            {
                text.Append($"XAE also added: {string.Join(", ", added)}\n");
            }

            var libraries = LibraryFiles(s).Where(f => !files.ContainsKey(f.Key)).ToList();
            if (libraries.Count > 0)
            {
                text.Append(CultureInfo.InvariantCulture, $"and {libraries.Count} library files ({libraries.Sum(f => f.Value) / 1e6:F0} MB) in _Libraries.\n");
            }

            return text.Append("A build compiles a visualization only if a client (TargetVisualization, WebVisualization) shows it. The user adds a client in XAE.").ToString();
        }, cancellationToken, ProjectTools.ConnectTimeout);

    private static IEnumerable<VisuProperty> Shown(VisuType type) => type.Properties.Where(p => p is { Path: not null, Missing: false });

    private static string Kind(VisuProperty p) => p.Kind switch
    {
        "enum" => string.Join(" | ", p.EnumValues),
        "complex" when p.Path!.Contains("color", StringComparison.OrdinalIgnoreCase) => "color",
        "expression" => "variable",
        null or "unknown" or "complex" => "kind not known",
        _ => p.Kind,
    };

    /// <summary>Objects and library references of the PLC project. Walk hides the references.</summary>
    private static List<string> Objects(PlcReader reader, PlcNode project) =>
        XaeSession.Children(project.Item).Where(c => c.ItemType == PlcKinds.References)
            .SelectMany(XaeSession.Children).Select(r => $"library {r.Name}")
            .Concat(reader.Walk(project, foldersOnly: true).Select(n => n.Path))
            .ToList();

    private static Dictionary<string, long> LibraryFiles(XaeSession session) => session.TwinCatProjects()
        .SelectMany(p => new DirectoryInfo(Path.GetDirectoryName(p.FullName)!).EnumerateFiles("*", SearchOption.AllDirectories))
        .Where(f => f.FullName.Contains(@"\_Libraries\", StringComparison.OrdinalIgnoreCase))
        .DistinctBy(f => f.FullName, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(f => f.FullName, f => f.Length, StringComparer.OrdinalIgnoreCase);
}
