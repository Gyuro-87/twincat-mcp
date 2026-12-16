using System.ComponentModel;
using System.Text;
using ModelContextProtocol.Server;
using TwinCatMcp.Plc;
using TwinCatMcp.Safety;
using TwinCatMcp.Session;

namespace TwinCatMcp.Tools;

/// <summary>Runs a change: connects, checks the guard and puts its facts in front of the reply.</summary>
public sealed class ChangeRunner(XaeGateway gateway, ChangeGuard guard)
{
    public Task<string> RunAsync(string tool, Func<PlcWriter, string> change, CancellationToken cancellationToken) =>
        RunAsync(tool, s => change(new PlcWriter(s)), cancellationToken, ProjectTools.ConnectTimeout);

    public Task<string> RunAsync(string tool, Func<XaeSession, string> change, CancellationToken cancellationToken, TimeSpan timeout) =>
        gateway.CallAsync(tool, s =>
        {
            s.EnsureProject();
            var facts = guard.Check(s);
            var left = VisuBackup.Left(s.SolutionKey);
            var reply = string.Concat(facts.Concat(left.Select(b => b.Describe())).Select(f => $"Note: {f}\n")) + change(s);
            foreach (var backup in left)
            {
                backup.MarkReported(); // not before: an error would have hidden the note
            }

            return reply;
        }, cancellationToken, timeout, changes: true);
}

[McpServerToolType]
public sealed class EditTools(ChangeRunner runner)
{
    private const string PathHelp = "Object path, e.g. Plc1/POUs/FB_Motor/Reset. A unique ending such as FB_Motor is enough.";
    private const string HashHelp = "hash from get_pou_code. The change is refused if the code was edited since.";

    [McpServerTool(Name = "replace_in_pou", Destructive = true, OpenWorld = false)]
    [Description("Change parts of an object by exact text replacement and save it. All edits apply or none. Preferred for small changes.")]
    public Task<string> ReplaceInPou(
        [Description(PathHelp)] string path,
        [Description("Edits, applied in order.")] TextEdit[] edits,
        [Description(HashHelp)] string? expectedHash = null,
        [Description("Only show the diff.")] bool dryRun = false,
        CancellationToken cancellationToken = default)
        => runner.RunAsync("replace_in_pou", w =>
        {
            var node = w.Reader.Resolve(path);
            var before = PlcReader.Read(node);
            var result = TextEdits.Apply(before, edits);
            if (dryRun)
            {
                return $"Dry run, nothing was changed. {node.Path} hash={before.Hash}\n{result.Diff}";
            }

            var after = w.SetText(node, result.Declaration, result.Implementation, expectedHash);
            return $"{Outcome(node, before, after)}\n{result.Diff}";
        }, cancellationToken);

    [McpServerTool(Name = "set_pou_code", Destructive = true, OpenWorld = false)]
    [Description("Replace the whole declaration and/or implementation of an object and save it. Omitted = unchanged, empty string = cleared.")]
    public Task<string> SetPouCode(
        [Description(PathHelp)] string path,
        [Description("New declaration including its header line.")] string? declaration = null,
        [Description("New implementation in ST.")] string? implementation = null,
        [Description(HashHelp)] string? expectedHash = null,
        CancellationToken cancellationToken = default)
    {
        if (declaration is null && implementation is null)
        {
            throw new ToolException("Give declaration and/or implementation.");
        }

        return runner.RunAsync("set_pou_code", w =>
        {
            var node = w.Reader.Resolve(path);
            var before = PlcReader.Read(node);
            return Outcome(node, before, w.SetText(node, declaration, implementation, expectedHash));
        }, cancellationToken);
    }

    [McpServerTool(Name = "rename_object", Destructive = true, OpenWorld = false)]
    [Description("Rename an object or folder and save. XAE also renames its uses in the code; the reply lists the changed objects.")]
    public Task<string> RenameObject(
        [Description(PathHelp)] string path,
        [Description("New name without path.")] string newName,
        CancellationToken cancellationToken = default)
        => runner.RunAsync("rename_object", w =>
        {
            var node = w.Reader.Resolve(path);
            if (node.Kind is not (PlcKinds.Folder or PlcKinds.Visualization) && (!PlcKinds.HasCode(node.Kind) || PlcKinds.IsAccessor(node.Kind)))
            {
                throw new ToolException($"{node.Path} ({PlcKinds.NameOf(node.Kind)}) cannot be renamed.");
            }

            Declarations.CheckName(newName);
            var siblings = XaeSession.Children(node.Item.Parent).Select(c => c.Name).ToList();
            if (siblings.Any(s => s.Equals(newName, StringComparison.OrdinalIgnoreCase)) && !newName.Equals(node.Name, StringComparison.OrdinalIgnoreCase))
            {
                throw new ToolException($"'{newName}' already exists next to {node.Path}. Nothing was changed.");
            }

            // XAE renames the reference in a frame but drops the variables passed to it, and the build fails (PROBES, 0.5).
            if (node.Kind == PlcKinds.Visualization && w.Visualizations.ShownIn(node) is { Count: > 0 } frames)
            {
                throw new ToolException($"{node.Path} is shown in frames of {string.Join(", ", frames)}. XAE would drop the parameters of these frames. "
                    + "Nothing was changed. Ask the user to rename it in XAE and to set the frames again.");
            }

            return w.ChangeStructure(_ =>
            {
                var before = Snapshot(w);
                node.Item.Name = newName;
                var newPath = node.Path[..(node.Path.LastIndexOf('/') + 1)] + newName;
                var changed = Snapshot(w).Where(a => !before.TryGetValue(a.Key, out var hash) || hash != a.Value).Select(a => a.Key)
                    .Where(p => p != newPath && !p.StartsWith(newPath + "/", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                return $"Renamed to {newPath} and saved. "
                    + (changed.Count > 0 ? $"XAE changed the uses in: {string.Join(", ", changed)}" : "No other object was changed.");
            });
        }, cancellationToken);

    [McpServerTool(Name = "delete_object", Destructive = true, OpenWorld = false)]
    [Description("Delete one object with its members, or an empty folder, and save. The reply lists where its name is still used.")]
    public Task<string> DeleteObject(
        [Description("Full object path, e.g. Plc1/POUs/FB_Old.")] string path,
        CancellationToken cancellationToken = default)
        => runner.RunAsync("delete_object", w =>
        {
            var node = w.Reader.Resolve(path);
            if (node.Kind == PlcKinds.Folder)
            {
                if (node.Item.ChildCount > 0)
                {
                    throw new ToolException($"{node.Path} is not empty. Delete its objects first.");
                }
            }
            else if (node.Kind != PlcKinds.Visualization && !PlcKinds.HasCode(node.Kind) && !PlcKinds.IsMember(node.Kind))
            {
                throw new ToolException($"{node.Path} ({(node.Depth == 0 ? "PLC project" : PlcKinds.NameOf(node.Kind))}) cannot be deleted with this tool.");
            }

            var uses = node.Kind == PlcKinds.Folder || PlcKinds.IsAccessor(node.Kind) ? "" : w.DescribeUses(node);
            if (node.Kind == PlcKinds.Visualization && Visualizations.IsStart(node))
            {
                uses = $"It was the start visualization; the user must choose another one in XAE. {uses}";
            }

            return w.ChangeStructure(_ =>
            {
                PlcWriter.Delete(node);
                return $"Deleted {node.Path} and saved. {uses}";
            });
        }, cancellationToken);

    internal static string Outcome(PlcNode node, PlcCode before, PlcCode after)
    {
        if (before.Hash == after.Hash)
        {
            return $"{node.Path} already had this code, nothing was changed. hash={after.Hash}";
        }

        var text = new StringBuilder($"Changed and saved {node.Path} (");
        text.AppendJoin(", ", new[]
        {
            before.Declaration != after.Declaration ? "declaration" : null,
            before.Implementation != after.Implementation ? "implementation" : null,
        }.OfType<string>());
        return text.Append($"). hash={after.Hash}").ToString();
    }

    private static Dictionary<string, string> Snapshot(PlcWriter writer) =>
        writer.Reader.CodeNodes(null).ToDictionary(n => n.Path, n => PlcReader.Read(n).Hash, StringComparer.OrdinalIgnoreCase);
}
