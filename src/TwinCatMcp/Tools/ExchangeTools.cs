using System.ComponentModel;
using ModelContextProtocol.Server;
using TCatSysManagerLib;
using TwinCatMcp.Plc;
using TwinCatMcp.Session;

namespace TwinCatMcp.Tools;

[McpServerToolType]
public sealed class ExchangeTools(XaeGateway gateway, ChangeRunner runner)
{
    /// <summary>PLCIMPORTOPTIONS_NONE: existing names are refused, never replaced, renamed or skipped.</summary>
    private const int RefuseExisting = 0;

    [McpServerTool(Name = "export_plcopen", Destructive = true, OpenWorld = false)]
    [Description("Export objects or folders with their members to a PLCopen XML file. The project is not changed.")]
    public Task<string> ExportPlcOpen(
        [Description("Objects or folders, e.g. Plc1/POUs/Drives. A folder is exported with its name; a single object without its folders.")] string[] paths,
        [Description("Full path of the .xml file to write.")] string file,
        [Description("Replace an existing PLCopen file.")] bool overwrite = false,
        CancellationToken cancellationToken = default)
        => gateway.CallAsync("export_plcopen", s =>
        {
            s.EnsureProject();
            file = XmlPath(file);
            if (!Directory.Exists(Path.GetDirectoryName(file)))
            {
                throw new ToolException($"Folder {Path.GetDirectoryName(file)} does not exist. Nothing was written.");
            }

            if (File.Exists(file) && !(overwrite && PlcOpenXml.IsPlcOpenFile(file)))
            {
                throw new ToolException($"{file} exists{(overwrite ? " and is not a PLCopen file" : "; pass overwrite to replace it")}. Nothing was written.");
            }

            var nodes = Selected(new PlcReader(s), paths);
            var project = ProjectOf(s, nodes[0]);
            var temporary = TemporaryFile();
            try
            {
                // XAE never replaces a file, and a failed export must not cost the old one.
                Api(project).PlcOpenExport(temporary, Selection(nodes.Select(n => n.Path)));
                var content = PlcOpenXml.Load(temporary);
                File.Move(temporary, file, overwrite);
                return $"Exported {content.Objects.Count} objects of {project.Name} to {file}: {string.Join(", ", content.Objects)}";
            }
            catch (Exception e) when (e is not (ToolException or OperationCanceledException) && !XaeGateway.IsGone(e))
            {
                throw new ToolException($"The export failed, {file} was not written: {e.Message.Trim()}", e);
            }
            finally
            {
                File.Delete(temporary);
            }
        }, cancellationToken, ProjectTools.ConnectTimeout);

    [McpServerTool(Name = "import_plcopen", Destructive = false, OpenWorld = false)]
    [Description("Import a PLCopen XML file and save. All or nothing: refused when an object with one of its names exists. Build afterwards.")]
    public Task<string> ImportPlcOpen(
        [Description("Full path of the .xml file.")] string file,
        [Description("Existing folder for the content, e.g. Plc1/POUs; default: the folders of the file, from the project root.")] string? folder = null,
        [Description("Only list what would be imported.")] bool dryRun = false,
        [Description("PLC project; needed only without folder when the solution has several.")] string? plcProject = null,
        CancellationToken cancellationToken = default)
        => runner.RunAsync("import_plcopen", s =>
        {
            file = XmlPath(file);
            if (!File.Exists(file))
            {
                throw new ToolException($"{file} does not exist. Nothing was changed.");
            }

            var content = PlcOpenXml.Load(file);
            var writer = new PlcWriter(s);
            var target = writer.Reader.Resolve(string.IsNullOrWhiteSpace(folder) ? Libraries.Project(s, plcProject).Name : folder);
            PlcWriter.RequireContainer(target);
            var project = ProjectOf(s, target);
            var root = writer.Reader.Resolve(project.Name);
            var before = writer.Reader.Walk(root).ToList();
            var clashes = before.Where(n => IsObject(n) && content.Objects.Contains(n.Name, StringComparer.OrdinalIgnoreCase)).Select(n => n.Path).ToList();
            if (clashes.Count > 0)
            {
                throw new ToolException($"These names exist already: {string.Join(", ", clashes)}. Nothing was changed.");
            }

            content.MoveBelow(target.Path.Split('/')[1..]);
            var warning = Warning(content.LostAttributes);
            if (dryRun)
            {
                return $"Dry run, nothing was changed. Would import into {target.Path}: {string.Join(", ", content.Objects)}{warning}{Duration(content.PouCount)}";
            }

            var known = before.Select(n => n.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var temporary = TemporaryFile();
            try
            {
                content.Save(temporary);
                return writer.ChangeStructure(created =>
                {
                    Exception? failure = null;
                    try
                    {
                        Api(project).PlcOpenImport(temporary, RefuseExisting, "", true);
                    }
                    catch (Exception e) when (!XaeGateway.IsGone(e))
                    {
                        failure = e;
                    }

                    // XAE imports what it can. After a failure ChangeStructure deletes what is there.
                    created.AddRange(writer.Reader.Walk(root).Where(n => !known.Contains(n.Path) && !PlcKinds.IsMember(n.Kind)).ToList());
                    var objects = created.Where(IsObject).ToList();
                    var missing = content.Objects.Except(objects.Select(n => n.Name), StringComparer.OrdinalIgnoreCase).ToList();
                    if (failure is not null || missing.Count > 0)
                    {
                        var reason = failure?.Message.Trim() ?? $"XAE did not create {string.Join(", ", missing)}.";
                        throw new ToolException($"The import failed and was taken back: {reason}", failure);
                    }

                    return $"Imported and saved {objects.Count} objects. Build to check them.\n"
                        + string.Concat(objects.Select(n => $"{n.Path} ({PlcKinds.NameOf(n.Kind)})\n"))
                        + warning;
                });
            }
            finally
            {
                File.Delete(temporary);
            }
        }, cancellationToken, ProjectTools.ConnectTimeout);

    internal static string Warning(IReadOnlyList<string> lostAttributes) => lostAttributes.Count == 0
        ? ""
        : $"\nWarning: XAE drops the attributes of these variable lists: {string.Join(", ", lostAttributes)}. "
            + "Export them again with declarations as plain text, or add the attributes with set_pou_code after the import.";

    /// <summary>
    /// XAE needs time with the square of the number of POUs in one file: 5 s for 50, 50 s for 200, 190 s for 400, but 24 s for
    /// 200 in five files (SPEC_0_4 M14).
    /// </summary>
    internal static string Duration(int pous)
    {
        const int Many = 100;
        if (pous <= Many)
        {
            return "";
        }

        var seconds = pous * pous / 800;
        return $"\nWarning: {pous} POUs in one file. XAE needs roughly {(seconds < 120 ? $"{seconds} s" : $"{seconds / 60} min")} and is blocked meanwhile"
            + (seconds > ProjectTools.ConnectTimeout.TotalSeconds * 0.8 ? $"; this server gives up after {ProjectTools.ConnectTimeout.TotalMinutes} min" : "")
            + $". The time grows with the square: files with at most {Many / 2} POUs, for example one per folder, are much faster.";
    }

    /// <summary>The nodes to export; for a whole PLC project its folders and objects. What lies in a selected folder is not named again.</summary>
    private static List<PlcNode> Selected(PlcReader reader, string[] paths)
    {
        var nodes = paths.Select(reader.Resolve)
            .SelectMany(n => n.Depth == 0 ? reader.Walk(n, 1).Where(c => IsExportable(c.Kind)) : [n])
            .DistinctBy(n => n.Path)
            .ToList();
        if (nodes.FirstOrDefault(n => !IsExportable(n.Kind)) is { } wrong)
        {
            throw new ToolException($"{wrong.Path} is a {PlcKinds.NameOf(wrong.Kind)} and cannot be exported alone. Use POUs, data types, GVLs, interfaces or folders.");
        }

        nodes = nodes.Where(n => !nodes.Any(o => n.Path.StartsWith(o.Path + "/", StringComparison.OrdinalIgnoreCase))).ToList();
        return nodes.Select(n => n.Path.Split('/')[0]).Distinct().Count() switch
        {
            0 => throw new ToolException("Give at least one object or folder."),
            1 => nodes,
            _ => throw new ToolException("All paths must belong to the same PLC project."),
        };
    }

    private static bool IsExportable(int kind) => kind == PlcKinds.Folder || (PlcKinds.HasDeclaration(kind) && !PlcKinds.IsMember(kind));

    private static bool IsObject(PlcNode node) => node.Kind is not (PlcKinds.Folder or PlcKinds.ProgramCall) && !PlcKinds.IsMember(node.Kind);

    /// <summary>"Plc1/POUs/FB_A" and "Plc1/DUTs" as "POUs.FB_A;DUTs".</summary>
    internal static string Selection(IEnumerable<string> paths) => string.Join(';', paths.Select(p => string.Join('.', p.Split('/').Skip(1))));

    private static PlcProject ProjectOf(XaeSession session, PlcNode node) => session.PlcProjects().First(p => p.Name == node.Path.Split('/')[0]);

    private static ITcPlcOpenImportExport Api(PlcProject project) => project.Nested as ITcPlcOpenImportExport
        ?? throw new ToolException("This XAE has no PLCopen import and export (ITcPlcOpenImportExport is missing).");

    private static string XmlPath(string file) =>
        Path.IsPathFullyQualified(file) && Path.GetExtension(file).Equals(".xml", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFullPath(file)
            : throw new ToolException($"file must be the full path of an .xml file, got '{file}'.");

    private static string TemporaryFile() => Path.Combine(Path.GetTempPath(), $"twincat-mcp-{Guid.NewGuid():N}.xml");
}
