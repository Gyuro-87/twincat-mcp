using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Server;
using TwinCatMcp.Plc;
using TwinCatMcp.Session;

namespace TwinCatMcp.Tools;

public sealed record VisuChange(
    [property: Description("uid (GenElemInst_2) or unique name of the element.")] string Element,
    [property: Description("Values by property path, e.g. {\"Position.X\": 20, \"Texts.Text\": \"Start\", \"Colors.Normal state.Fill color\": \"#FFCC00\"}.")] Dictionary<string, JsonElement>? Props = null,
    [property: Description("One change of page, or [] to remove it. Other kinds of actions are kept and refused.")] VisuActionInput[]? Actions = null);

public sealed record VisuActionInput(
    [property: Description("ChangeShownVisualization, the only type.")] string Type,
    [property: Description("Target visualization of the same PLC project, without parameters.")] string? Visualization = null,
    [property: Description("Instead of a target: a STRING variable that holds the name of the visualization at runtime.")] string? VisualizationExpression = null,
    [property: Description("OnMouseClick, the only event.")] string Event = "OnMouseClick");

public sealed record VisuNew(
    [property: Description("Rectangle, RoundedRectangle, Ellipse, Line, Button, TextField, Lamp or Frame.")] string Type,
    int X,
    int Y,
    [property: Description("Line: distance to the end point, may be 0 or negative.")] int Width,
    int Height,
    [property: Description("Name in the element list; default: the type with a number. Not for a Line.")] string? Name = null,
    [property: Description("Label. Not for a Lamp.")] string? Text = null,
    [property: Description("More values by property path. A Frame needs {\"Frame reference\": \"VIS_Name\"}.")] Dictionary<string, JsonElement>? Props = null,
    [property: Description("One change of page: [{\"type\": \"ChangeShownVisualization\", \"visualization\": \"VIS_Page2\"}].")] VisuActionInput[]? Actions = null);

/// <summary>PLC visualizations (.TcVIS), SPEC_0_5 sections 4.1 and 4.2.</summary>
[McpServerToolType]
public sealed class VisuTools(XaeGateway gateway, ChangeRunner runner)
{
    private const int MaxChars = 40_000;
    private const string PathHelp = "Path, e.g. Plc1/VISUs/VIS_Main. A unique ending such as VIS_Main is enough.";
    private const string HashHelp = "hash from get_visualization. The change is refused if the visualization was edited since.";
    private const string DryRunHelp = "Only show the changes.";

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
        [Description(PathHelp)] string path,
        [Description("Only this element: its uid (GenElemInst_2) or name.")] string? element = null,
        [Description("Also list properties with their default value and internal members.")] bool includeAll = false,
        [Description("Also check whether the variables are declared in the PLC project.")] bool check = false,
        CancellationToken cancellationToken = default)
        => gateway.CallAsync("get_visualization", s =>
        {
            s.EnsureProject();
            var visualizations = new Visualizations(s);
            var node = visualizations.Resolve(path);
            if (visualizations.IsUnsaved(node))
            {
                throw new ToolException($"{node.Path} has unsaved edits in XAE, and only the saved file can be read. Ask the user to save it, or use save_project.");
            }

            var document = Visualizations.Read(node);
            var one = string.IsNullOrWhiteSpace(element) ? null : element.Trim();
            var text = document.Format(node.Path, one, includeAll, MaxChars);
            if (!check)
            {
                return text;
            }

            var uids = document.Elements.Where(e => one is null || e.Uid.Equals(one, StringComparison.OrdinalIgnoreCase) || e.Name.Equals(one, StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Uid).ToHashSet();
            var result = CheckedVariable.Format(visualizations.Check(node, document, e => uids.Contains(e.Uid)));
            return $"{text}--- check\n{(result.Length > 0 ? result : "No variables.\n")}";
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

        if (found.Type != "Lamp")
        {
            text.Append("Input configuration.Tap.Variable  variable\nInput configuration.Toggle.Variable  variable\n");
        }

        if (found.Type == "Frame")
        {
            text.Append($"{VisuEditor.FrameReference}  name of a visualization without parameters, only in add_visu_elements\n");
        }

        return text.Append("Colors: #RRGGBB, #AARRGGBB, Red, Green, Blue or Yellow. An empty variable removes it.").ToString();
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

            var start = AfterTheChange(() => writer.Visualizations.StartNote(project.Path), "the start visualization");
            return text.Append(start)
                .Append(writer.Visualizations.HasClient(project.Path) ? "" : "A build checks visualizations only if the PLC project has a client (TargetVisualization, WebVisualization). The user adds a client in XAE.")
                .ToString();
        }, cancellationToken, ProjectTools.ConnectTimeout);

    [McpServerTool(Name = "update_visu_elements", Destructive = true, OpenWorld = false)]
    [Description("Change properties of visualization elements and save. All changes apply or none. Only verified properties can be written.")]
    public Task<string> UpdateVisuElements(
        [Description(PathHelp)] string path,
        [Description("Elements with their new property values.")] VisuChange[] changes,
        [Description(HashHelp)] string? expectedHash = null,
        [Description(DryRunHelp)] bool dryRun = false,
        CancellationToken cancellationToken = default)
        => ChangeAsync("update_visu_elements", path, expectedHash, dryRun, changes.Length, (visualizations, node, editor) =>
        {
            foreach (var change in changes)
            {
                if (change.Props is null && change.Actions is null)
                {
                    throw new ToolException($"Give props or actions for '{change.Element}'. Nothing was changed.");
                }

                if (change.Props is not null)
                {
                    editor.Update(change.Element, Values(change.Props));
                }

                if (change.Actions is not null)
                {
                    editor.SetAction(change.Element, Action(visualizations, node, change.Actions));
                }
            }
        }, cancellationToken);

    [McpServerTool(Name = "add_visu_elements", Destructive = false, OpenWorld = false)]
    [Description("Add elements on top of a visualization, in the given order, and save. All or none. Types: list_visu_element_types.")]
    public Task<string> AddVisuElements(
        [Description(PathHelp)] string path,
        [Description("New elements, the lowest first.")] VisuNew[] elements,
        [Description(HashHelp)] string? expectedHash = null,
        [Description(DryRunHelp)] bool dryRun = false,
        CancellationToken cancellationToken = default)
        => ChangeAsync("add_visu_elements", path, expectedHash, dryRun, elements.Length, (visualizations, node, editor) =>
        {
            foreach (var e in elements)
            {
                var props = Values(e.Props);
                if (props.FirstOrDefault(p => p.Key.Equals(VisuEditor.FrameReference, StringComparison.OrdinalIgnoreCase)).Value is { Length: > 0 } reference)
                {
                    CheckReference(visualizations, node, reference);
                }

                editor.Add(new NewVisuElement(e.Type, e.X, e.Y, e.Width, e.Height, e.Name, e.Text, props, e.Actions is null ? null : Action(visualizations, node, e.Actions)));
            }
        }, cancellationToken);

    [McpServerTool(Name = "delete_visu_elements", Destructive = true, OpenWorld = false)]
    [Description("Delete elements of a visualization by uid or name and save. All or none.")]
    public Task<string> DeleteVisuElements(
        [Description(PathHelp)] string path,
        [Description("uid (GenElemInst_2) or unique name of each element.")] string[] elements,
        [Description(HashHelp)] string? expectedHash = null,
        [Description(DryRunHelp)] bool dryRun = false,
        CancellationToken cancellationToken = default)
        => ChangeAsync("delete_visu_elements", path, expectedHash, dryRun, elements.Length, (_, _, editor) => editor.Delete(elements), cancellationToken);

    private Task<string> ChangeAsync(
        string tool, string path, string? expectedHash, bool dryRun, int count, Action<Visualizations, PlcNode, VisuEditor> change, CancellationToken cancellationToken)
        => count == 0 ? throw new ToolException("No elements given. Nothing was changed.") : runner.RunAsync(tool, w =>
        {
            var node = w.Visualizations.Resolve(path);
            if (w.Visualizations.IsUnsaved(node))
            {
                throw new ToolException($"{node.Path} has unsaved edits in XAE, which this change would lose. Nothing was changed. Ask the user to save it, or use save_project.");
            }

            var before = Visualizations.ReadText(node);
            var hash = VisuDocument.Parse(before).Hash;
            if (expectedHash is not null && !expectedHash.Equals(hash, StringComparison.OrdinalIgnoreCase))
            {
                throw new ToolException($"{node.Path} has changed since it was read (hash {hash}, expected {expectedHash}). Nothing was changed. Read it again with get_visualization.");
            }

            var editor = new VisuEditor(before, Visualizations.Texts(node));
            change(w.Visualizations, node, editor);
            var after = editor.Result();
            var diff = VisuEditor.Diff(before, after);
            if (after.TrimStart('\uFEFF') == before.TrimStart('\uFEFF'))
            {
                return $"{node.Path} already had these values, nothing was changed. hash={hash}";
            }

            if (diff.Length == 0)
            {
                diff = "only internal members of the elements\n";
            }

            var known = VisuDocument.Parse(before).Expressions().ToHashSet();
            var check = CheckedVariable.Format(w.Visualizations.Check(node, VisuDocument.Parse(after), e => !known.Contains(e)));
            if (dryRun)
            {
                return $"Dry run, nothing was changed. {node.Path} hash={hash}\n{diff}{check}";
            }

            node = w.ChangeStructure(_ => w.Visualizations.Replace(node, after));
            return $"{TextWarning(node)}Changed and saved {node.Path}. hash={Visualizations.Read(node).Hash}\n{diff}{check}"
                + "Run compile_project. It checks visualizations only if the PLC project has a client (TargetVisualization, WebVisualization).";
        }, cancellationToken);

    [McpServerTool(Name = "check_visualizations", Destructive = true, OpenWorld = false)]
    [Description("Check the text ids of visualizations against the GlobalTextList and the runtime list. repair gives unique ids and imports pages again.")]
    public Task<string> CheckVisualizations(
        [Description("PLC project; default: all.")] string? plcProject = null,
        [Description("Give every colliding text a free id, import again each page with a wrong id or a text missing from the list, check again.")] bool repair = false,
        [Description(DryRunHelp)] bool dryRun = false,
        CancellationToken cancellationToken = default)
        => !repair
            ? gateway.CallAsync("check_visualizations", s =>
            {
                s.EnsureProject();
                var visualizations = new Visualizations(s);
                var text = new StringBuilder();
                foreach (var (project, nodes) in Projects(new PlcReader(s), visualizations, plcProject))
                {
                    s.Abandoned.ThrowIfCancellationRequested();
                    var unsaved = visualizations.Unsaved(nodes);
                    text.Append(Describe(visualizations, project, nodes, out _))
                        .Append(unsaved.Count > 0 ? $"Unsaved edits in XAE are not counted: {string.Join(", ", unsaved)}\n" : "");
                }

                return text.Length > 0 ? text.ToString() : "No visualizations.";
            }, cancellationToken, ProjectTools.ConnectTimeout)
            : runner.RunAsync("check_visualizations", s => Repair(s, plcProject, dryRun), cancellationToken, RepairTimeout);

    private static readonly TimeSpan RepairTimeout = TimeSpan.FromMinutes(20);

    /// <summary>What to do when XAE has left texts out of the list (PROBES T1).</summary>
    internal const string RepairStep = "XAE takes texts into the list again after the solution was closed and opened: close_project and open_project "
        + "in an XAE that this server started, otherwise ask the user to do it in XAE. Then run check_visualizations with repair: true.";

    /// <summary>The check after a write that can set a text (SPEC_0_6 section 4.2). Empty when every text is in the list.</summary>
    internal static string TextWarning(PlcNode node) => AfterTheChange(() =>
    {
        var wrong = VisuTextIds.AgainstList(Visualizations.TextList(node), VisuTextIds.PageTexts(node.Path, Visualizations.ReadText(node)));
        return wrong.Count == 0 ? "" :
            $"Warning: the GlobalTextList of {Visualizations.ProjectOf(node)} does not hold {wrong.Count} static texts of this page with their id: "
            + string.Join("; ", wrong.Take(10).Select(w => $"{w.Uid} (\"{w.Name}\") \"{w.Text}\" id {(w.Id.Length > 0 ? w.Id : "none")}"))
            + (wrong.Count > 10 ? $"; and {wrong.Count - 10} more" : "")
            + $". At runtime such an element may show no text or the text of another element. {RepairStep}\n";
    }, $"the text ids of {node.Path}");

    /// <summary>
    /// A check that runs after a change or build is done. Whatever it fails on, the change stays a success: the reply gets a
    /// note instead of an error. Only a lost XAE goes on, so that the gateway resets the session.
    /// </summary>
    internal static string AfterTheChange(Func<string> check, string what)
    {
        try
        {
            return check();
        }
        catch (Exception e) when (!XaeGateway.IsGone(e))
        {
            return $"Note: {what} were not checked: {e.Message.Trim()}\n";
        }
    }

    private string Repair(XaeSession s, string? plcProject, bool dryRun)
    {
        var writer = new PlcWriter(s);
        var visualizations = writer.Visualizations;
        var text = new StringBuilder(dryRun ? "Dry run, nothing was changed.\n" : "");
        var changes = new List<(PlcNode Node, string Content)>();
        var projects = Projects(writer.Reader, visualizations, plcProject);
        foreach (var (project, nodes) in projects)
        {
            var unsaved = visualizations.Unsaved(nodes);
            if (unsaved.Count > 0)
            {
                throw new ToolException($"Unsaved edits in XAE: {string.Join(", ", unsaved)}. Nothing was changed. Ask the user to save them, or use save_project.");
            }

            text.Append(Describe(visualizations, project, nodes, out var findings));
            if (findings.PagesToRepair.Count == 0)
            {
                continue;
            }

            var texts = VisuTexts.Of(Visualizations.TextList(nodes[0]), Visualizations.PageTexts(nodes));
            foreach (var node in nodes.Where(n => findings.PagesToRepair.Contains(n.Path)))
            {
                var before = Visualizations.ReadText(node);
                var editor = new VisuEditor(before, texts);
                editor.RenumberTexts();
                var after = editor.Result();
                var ids = VisuTextIds.PageTexts(node.Path, before).Zip(VisuTextIds.PageTexts(node.Path, after))
                    .Where(p => p.First.Id != p.Second.Id).Select(p => $"{p.First.Uid} \"{p.First.Text}\" id {(p.First.Id.Length > 0 ? p.First.Id : "none")} -> {p.Second.Id}").ToList();
                text.Append($"{(dryRun ? "Would import" : "Import")} {node.Path} again{(ids.Count > 0 ? $", new ids: {string.Join(", ", ids)}" : ", ids stay")}\n");
                changes.Add((node, after));
            }
        }

        if (dryRun || changes.Count == 0)
        {
            return text.Append(changes.Count == 0 ? "Nothing to repair.\n" : "").ToString();
        }

        writer.ChangeStructure(_ =>
        {
            visualizations.ReplaceAll(changes, null);
            return changes.Count;
        });

        text.Append($"Imported and saved {changes.Count} visualizations. Check after the repair:\n");
        return text.Append(AfterTheChange(() =>
        {
            var check = new StringBuilder();
            var left = false;
            foreach (var (project, nodes) in Projects(writer.Reader, visualizations, plcProject))
            {
                check.Append(Describe(visualizations, project, nodes, out var findings));
                left |= findings.NotInList.Count > 0;
            }

            return check.Append(left ? $"XAE did not take every text into the list. {RepairStep}\n" : "Run compile_project to renew the runtime text list.\n").ToString();
        }, "the text ids after the repair")).ToString();
    }

    /// <summary>The PLC projects with their visualizations, in tree order.</summary>
    private static List<(string Project, List<PlcNode> Nodes)> Projects(PlcReader reader, Visualizations visualizations, string? plcProject)
    {
        var roots = reader.Roots(string.IsNullOrWhiteSpace(plcProject) ? null : plcProject);
        if (roots.Any(r => r.Depth != 0))
        {
            throw new ToolException($"{roots[0].Path} is not a PLC project.");
        }

        return roots.Select(r => (r.Path, visualizations.Find(r.Path).ToList())).Where(p => p.Item2.Count > 0).ToList();
    }

    /// <summary>One PLC project: counts and findings.</summary>
    private static string Describe(Visualizations visualizations, string project, List<PlcNode> nodes, out TextFindings findings)
    {
        var list = Visualizations.TextList(nodes[0]);
        var pages = Visualizations.PageTexts(nodes);
        var client = visualizations.HasClient(project);
        var runtime = client ? visualizations.RuntimeTexts(nodes[0]) : null;
        findings = VisuTextIds.Check(list, pages, runtime?.Rows);
        var text = new StringBuilder($"=== {project}: {nodes.Count} visualizations, {pages.Count} static texts, {list.Count} rows in the GlobalTextList\n");
        text.Append(runtime is { } r ? $"Runtime text list: {r.File} ({r.Rows.Count} rows, {File.GetLastWriteTime(r.File):yyyy-MM-dd HH:mm})\n"
            : client ? "No runtime text list yet: run compile_project.\n"
            : "No client (TargetVisualization, WebVisualization): a build writes no runtime text list.\n");
        return text.Append(findings.Clean ? "Text ids are clean.\n" : findings.Format()).ToString();
    }

    /// <summary>The form of a frame reference is proven only for a visualization without parameters.</summary>
    private static void CheckReference(Visualizations visualizations, PlcNode node, string name)
    {
        var project = node.Path.Split('/')[0];
        var target = visualizations.Find(project).FirstOrDefault(n => n.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new ToolException($"{project} has no visualization '{name}' for the frame. Nothing was changed.");
        if (target.Path == node.Path)
        {
            throw new ToolException($"{node.Path} cannot show itself in a frame. Nothing was changed.");
        }

        if (Visualizations.Read(target).Interface.Contains(':'))
        {
            throw new ToolException($"{target.Path} has parameters. Only the user can set such a frame in XAE. Nothing was changed.");
        }
    }

    /// <summary>
    /// The change of page as given, checked against the PLC project, because XAE only warns about a wrong target (SPEC_0_6 7.3,
    /// PROBES M22 N2). The target gets the exact name of the visualization.
    /// </summary>
    private static NewVisuAction? Action(Visualizations visualizations, PlcNode node, VisuActionInput[] actions)
    {
        if (actions.Length > 1)
        {
            throw new ToolException("Only one action per element: a change of page on OnMouseClick. Nothing was changed.");
        }

        if (actions is not [var action])
        {
            return null;
        }

        var target = action.Visualization?.Trim();
        if (!string.IsNullOrEmpty(target))
        {
            var project = Visualizations.ProjectOf(node);
            var found = visualizations.Find(project).FirstOrDefault(n => n.Name.Equals(target, StringComparison.OrdinalIgnoreCase))
                ?? throw new ToolException($"{project} has no visualization '{target}' for the change of page. Nothing was changed.");
            if (Visualizations.Read(found).Interface.Contains(':'))
            {
                throw new ToolException($"{found.Path} has parameters, so it cannot be shown by a change of page. Nothing was changed.");
            }

            return new NewVisuAction(action.Event, action.Type, found.Name, action.VisualizationExpression);
        }

        if (action.VisualizationExpression?.Trim() is { Length: > 0 } expression)
        {
            var result = visualizations.CheckExpression(node, expression, Visualizations.Read(node).Interface);
            if (result.State != VariableState.Found || result.Type is null)
            {
                throw new ToolException($"visualizationExpression '{expression}' must be a STRING variable that the server can resolve: {result.Reason ?? "it is not a single variable"}. Nothing was changed.");
            }

            if (!result.Type.StartsWith("STRING", StringComparison.OrdinalIgnoreCase) && !result.Type.StartsWith("WSTRING", StringComparison.OrdinalIgnoreCase))
            {
                throw new ToolException($"visualizationExpression '{expression}' has the type {result.Type}; a STRING is needed. Nothing was changed.");
            }
        }

        return new NewVisuAction(action.Event, action.Type, action.Visualization, action.VisualizationExpression);
    }

    private static Dictionary<string, string?> Values(Dictionary<string, JsonElement>? props)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, value) in props ?? [])
        {
            var text = value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Null => null,
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
                _ => throw new ToolException($"{path}: give a text or a number. Nothing was changed."),
            };
            if (!values.TryAdd(path.Trim(), text))
            {
                throw new ToolException($"{path} is given twice. Nothing was changed.");
            }
        }

        return values;
    }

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
