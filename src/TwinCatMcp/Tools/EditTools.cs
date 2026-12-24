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
    private static readonly TimeSpan FileWait = TimeSpan.FromSeconds(5);

    public Task<string> RunAsync(string tool, Func<PlcWriter, string> change, CancellationToken cancellationToken) =>
        RunAsync(tool, s => change(new PlcWriter(s)), cancellationToken, ProjectTools.ConnectTimeout);

    public Task<string> RunAsync(string tool, Func<XaeSession, string> change, CancellationToken cancellationToken, TimeSpan timeout) =>
        gateway.CallAsync(tool, s =>
        {
            s.EnsureProject();
            var facts = guard.Check(s);
            s.WaitForFiles(FileWait, "Nothing was changed. Try again, or ask the user to close that program.");
            var left = VisuBackup.Left(s.SolutionKey);
            var versions = SolutionFiles.Versions(s.SolutionKey);
            var result = change(s);
            var written = SolutionFiles.VersionChanges(versions, SolutionFiles.Versions(s.SolutionKey));
            var reply = string.Concat(facts.Concat(left.Select(b => b.Describe())).Concat(written).Select(f => $"Note: {f}\n")) + result;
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
    private const int MaxUses = 30;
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
        [Description("Only list what is known before: uses in visualizations and places there that keep the old name.")] bool dryRun = false,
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
            // A dry run still lists what it knows, with the refusal first (pilot 0.6.6).
            var refusals = new List<string>();
            if (node.Kind == PlcKinds.Visualization && w.Visualizations.ShownIn(node) is { Count: > 0 } frames)
            {
                refusals.Add($"{node.Path} is shown in frames of {string.Join(", ", frames)}. XAE would drop the parameters of these frames. "
                    + "Nothing was changed. Ask the user to rename it in XAE and to set the frames again.");
                if (!dryRun)
                {
                    throw new ToolException(refusals[0]);
                }
            }

            var oldName = node.Name;
            var project = Visualizations.ProjectOf(node);
            var client = w.Visualizations.HasClient(project);
            var pages = node.Kind == PlcKinds.Folder || newName.Equals(oldName, StringComparison.OrdinalIgnoreCase) ? [] : w.Visualizations.Find(project);
            var usesBefore = Visualizations.Uses(pages, oldName);
            if (client)
            {
                // XAE opens "Updating the frame parameters" and drops the value; the rename hangs until then (PROBES, R1b).
                var lost = usesBefore.Where(u => u.Hit.Uid is null).DistinctBy(u => u.Node.Path)
                    .SelectMany(u => w.Visualizations.FramesOf(u.Node).Select(f => $"{f} shows {u.Node.Path} with '{u.Hit.Text}'")).ToList();
                if (lost.Count > 0)
                {
                    refusals.Add($"{oldName} is used in the interface of visualizations that are shown in frames. XAE would open a dialog and drop the parameters of these frames. "
                        + $"Nothing was changed. Ask the user to rename it in XAE and to set the frames again:\n{string.Join('\n', lost)}");
                    if (!dryRun)
                    {
                        throw new ToolException(refusals[^1]);
                    }
                }
            }

            // Places that XAE does not rename and this server cannot change, such as the configuration of a table (SPEC_0_6 6.2).
            var asText = usesBefore.Where(u => u.Hit.IsText).ToList();

            // A change of page by an expression finds the visualization by name at runtime (SPEC_0_6 7.3).
            var byExpression = node.Kind == PlcKinds.Visualization && !newName.Equals(oldName, StringComparison.OrdinalIgnoreCase)
                ? w.Visualizations.ExpressionTargets(project)
                : [];
            var expressionWarning = byExpression.Count > 0
                ? $"WARNING: these elements change the page to the name that a variable gives at runtime. Where it gives '{oldName}', it must give '{newName}' after the rename; "
                    + $"the server cannot see the values:\n{string.Join('\n', byExpression)}"
                : null;
            var targets = node.Kind == PlcKinds.Visualization && !newName.Equals(oldName, StringComparison.OrdinalIgnoreCase)
                ? w.Visualizations.TargetsOf(project, oldName, except: node.Path)
                : [];
            if (dryRun)
            {
                var known = usesBefore.Count - asText.Count;
                return (refusals.Count > 0 ? $"Dry run: the rename would be refused.\n{string.Join('\n', refusals)}\nWhat is known about the uses:\n" : "")
                    + $"Dry run, nothing was changed. {node.Path} would become {newName}. XAE renames the uses in the code itself; the server then corrects what it leaves in bounds. "
                    + (known > 0 ? $"{known} places in {usesBefore.Where(u => !u.Hit.IsText).Select(u => u.Node.Path).Distinct().Count()} visualizations use {oldName}. " : "")
                    + (asText.Count > 0
                        ? $"\nThese places in visualizations will keep {oldName}: XAE does not rename them and this server cannot change them (a text match in the saved file). "
                            + $"After the rename the user must change them by hand in XAE; for a table: open its configuration and set the array variable again.\n{Places(asText)}"
                        : "No place in visualizations that would keep the old name.")
                    + (targets.Count > 0 ? $"\nFixed targets of a change of page; XAE renames them and the server corrects one that it leaves:\n{string.Join('\n', targets)}" : "")
                    + (expressionWarning is null ? "" : $"\n{expressionWarning}");
            }

            var top = expressionWarning is null ? new List<string>() : [expressionWarning];
            var reply = w.ChangeStructure(_ =>
            {
                var before = Snapshot(w);
                node.Item.Name = newName;
                var newPath = node.Path[..(node.Path.LastIndexOf('/') + 1)] + newName;
                var changed = Snapshot(w).Where(a => !before.TryGetValue(a.Key, out var hash) || hash != a.Value).Select(a => a.Key)
                    .Where(p => p != newPath && !p.StartsWith(newPath + "/", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                return $"Renamed to {newPath} and saved. "
                    + (changed.Count > 0 ? $"XAE changed the uses in: {string.Join(", ", changed)}" : "No other object with code was changed.")
                    + (usesBefore.Count > 0 ? InVisualizations(w, project, usesBefore, oldName, newName, client, PlcKinds.IsMember(node.Kind), node.Kind == PlcKinds.Visualization, top) : "");
            });
            var result = node.Kind == PlcKinds.Folder || newName.Equals(oldName, StringComparison.OrdinalIgnoreCase) ? reply : InCode(w, node, project, oldName, newName, reply);
            return string.Concat(top.Select(t => $"{t}\n\n")) + result;
        }, cancellationToken);

    [McpServerTool(Name = "delete_object", Destructive = true, OpenWorld = false)]
    [Description("Delete one object with its members, or an empty folder, and save. The reply lists where its name is still used.")]
    public Task<string> DeleteObject(
        [Description("Full object path, e.g. Plc1/POUs/FB_Old.")] string path,
        [Description("Only check: say whether it would be deleted and where its name is used.")] bool dryRun = false,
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

            // XAE only warns at the next build about a change of page to a visualization that is gone (PROBES, M22 N2).
            if (node.Kind == PlcKinds.Visualization && w.Visualizations.TargetsOf(Visualizations.ProjectOf(node), node.Name, except: node.Path) is { Count: > 0 } targets)
            {
                var refusal = $"{node.Path} is the target of a change of page in: {string.Join("; ", targets)}. Nothing was deleted. "
                    + "Change or remove these actions first, with update_visu_elements and actions.";
                return dryRun ? $"Dry run: the deletion would be refused. {refusal}" : throw new ToolException(refusal);
            }

            // A frame without its target would keep parameters that nothing declares (SPEC_0_6 8.3 rule 7).
            if (node.Kind == PlcKinds.Visualization && w.Visualizations.ParameterFramesOf(node) is { Count: > 0 } frames)
            {
                var refusal = $"{node.Path} is shown with parameters in the frames {string.Join("; ", frames)}. Nothing was deleted. "
                    + "Delete these frames first, with delete_visu_elements.";
                return dryRun ? $"Dry run: the deletion would be refused. {refusal}" : throw new ToolException(refusal);
            }

            var uses = node.Kind == PlcKinds.Folder || PlcKinds.IsAccessor(node.Kind) ? "" : w.DescribeUses(node);
            if (node.Kind == PlcKinds.Visualization && Visualizations.IsStart(node))
            {
                uses = $"It was the start visualization; the user must choose another one in XAE. {uses}";
            }

            if (dryRun)
            {
                return $"Dry run, nothing was deleted. {node.Path} can be deleted. {uses.Replace("It was the start", "It is the start", StringComparison.Ordinal)}";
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

    /// <summary>What XAE changed in visualizations, what is corrected here, and what keeps the old name (SPEC_0_6 3.1, rules 2 and 5 to 7).</summary>
    private static string InVisualizations(
        PlcWriter w, string project, List<VisuUse> before, string oldName, string newName, bool client, bool member, bool visualization, List<string> top)
    {
        // Visualizations can be read only from their files.
        w.SaveProject();
        var left = Visualizations.Uses(w.Visualizations.Find(project), oldName);
        var text = new StringBuilder();
        var changed = before.GroupBy(u => u.Node.Path).Where(g => left.Count(u => u.Node.Path == g.Key) < g.Count()).Select(g => g.Key).ToList();
        if (changed.Count > 0)
        {
            text.Append($"\nXAE changed the visualizations: {string.Join(", ", changed)}");
        }

        if (!client && !member)
        {
            foreach (var node in left.Where(u => u.Hit.Uid is null && w.Visualizations.BlockedBy(u) is null).Select(u => u.Node).DistinctBy(n => n.Path).ToList())
            {
                var editor = new VisuEditor(Visualizations.ReadText(node), Visualizations.Texts(node));
                editor.Rename(oldName, newName, interfaceOnly: true);
                try
                {
                    w.Visualizations.Replace(node, editor.Result());
                    text.Append($"\nCorrected the interface of {node.Path}: without a client XAE leaves the old name there.");
                }
                catch (ToolException e) when (!XaeGateway.IsGone(e))
                {
                    text.Append($"\nThe interface of {node.Path} could not be corrected: {e.Message}");
                }
            }

            left = Visualizations.Uses(w.Visualizations.Find(project), oldName);
        }

        // XAE renames the fixed targets of a change of page itself (pilot B3, 3.15); one that it left is corrected (SPEC_0_6 7.3).
        if (visualization && left.Any(u => u.Hit.IsTarget))
        {
            foreach (var node in left.Where(u => u.Hit.IsTarget).Select(u => u.Node).DistinctBy(n => n.Path).ToList())
            {
                var content = Visualizations.ReadText(node);
                var editor = new VisuEditor(content, Visualizations.Texts(node));
                if (VisuEditor.NamedLines(content).Count > 0 || editor.Retarget(oldName, newName) == 0)
                {
                    continue;
                }

                try
                {
                    w.Visualizations.Replace(node, editor.Result());
                    text.Append($"\nCorrected the target of a change of page in {node.Path}: XAE had left {oldName}.");
                }
                catch (ToolException e) when (!XaeGateway.IsGone(e))
                {
                    text.Append($"\nThe target of a change of page in {node.Path} could not be corrected: {e.Message}");
                }
            }

            left = Visualizations.Uses(w.Visualizations.Find(project), oldName);
        }

        // XAE leaves the old name in a table (PROBES H11); the server writes the data array and its copies (SPEC_0_7 4.2 rule 5).
        if (!member && left.Any(u => u.Hit.IsTable))
        {
            foreach (var node in left.Where(u => u.Hit.IsTable).Select(u => u.Node).DistinctBy(n => n.Path).ToList())
            {
                var content = Visualizations.ReadText(node);
                var editor = new VisuEditor(content, Visualizations.Texts(node));
                if (VisuEditor.NamedLines(content).Count > 0 || editor.RenameTables(oldName, newName) == 0)
                {
                    continue;
                }

                try
                {
                    w.Visualizations.Replace(node, editor.Result());
                    text.Append($"\nCorrected the tables of {node.Path}: XAE had left {oldName} in the data array or in the copy of its type.");
                }
                catch (ToolException e) when (!XaeGateway.IsGone(e))
                {
                    text.Append($"\nThe tables of {node.Path} could not be corrected: {e.Message}");
                }
            }

            left = Visualizations.Uses(w.Visualizations.Find(project), oldName);
        }

        if (left.Where(u => u.Hit.IsText).ToList() is { Count: > 0 } asText)
        {
            top.Add($"WARNING: {oldName} is still in visualizations, at places that XAE did not rename and this server cannot change (a text match in the saved file). "
                + $"If it is a reference, the build fails. Change them by hand in XAE; for a table: open its configuration and set the array variable again.\n{Places(asText)}");
            left = left.Where(u => !u.Hit.IsText).ToList();
        }

        if (left.Count > 0)
        {
            text.Append(member
                ? $"\nStill {oldName} in visualizations. XAE does not change all uses of a member there; a place can also mean a member of another type with the same name. Check each one:"
                : $"\nStill the old name {oldName} in visualizations:");
            text.Append($"\n{string.Join('\n', left.Take(MaxUses))}{(left.Count > MaxUses ? "\n..." : "")}");
            if (left.Any(u => u.Hit.IsFrameType))
            {
                text.Append("\nWARNING: these frames keep the old type. The build reports errors as soon as a client is added; the user must set the frames again in XAE.");
            }
        }

        var paths = before.Select(u => u.Node.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        w.Visualizations.ForgetDeclarations();
        var check = CheckedVariable.Format(w.Visualizations.Find(project).Where(n => paths.Contains(n.Path))
            .SelectMany(n => w.Visualizations.Check(n, Visualizations.Read(n), e => StLexer.Find(e.Text, newName).Concat(StLexer.Find(e.Text, oldName)).Any())).ToList(), withPath: true);
        text.Append(check.Length > 0 ? $"\n{check.TrimEnd()}" : "");
        return text.Append(client ? "" : $"\n{ReferenceTools.NoClient([project])}").ToString();
    }

    /// <summary>
    /// What XAE left in the code of the PLC project after renaming the object (SPEC_0_6 5.1, PROBES H9-1). Runs after the save of
    /// everything. Corrected are the old name in bounds of subrange types and in array bounds, which XAE leaves, and the doubled
    /// "New.New." that XAE makes on some projects. Then everything is read again: an object that changed after its save, an old
    /// or doubled name, or a hit in a graphical body is put in front of the reply, because a build fails on it or it is another symbol.
    /// </summary>
    private static string InCode(PlcWriter w, PlcNode renamed, string project, string oldName, string newName, string reply)
    {
        // "New.New." is a valid reference if the object has a member of its own name; then it is only reported.
        var member = RenameLeftovers.HasMember(
            PlcKinds.HasDeclaration(renamed.Kind) ? PlcReader.Read(renamed).Declaration : null,
            XaeSession.Children(renamed.Item).Select(c => c.Name),
            newName);
        var corrected = new List<string>();
        var written = new List<PlcCode>();
        var doubled = 0;
        foreach (var node in w.Reader.CodeNodes(project).ToList())
        {
            var code = PlcReader.Read(node);
            var declaration = code.Declaration is { } d ? RenameLeftovers.FixBounds(d, oldName, newName) : null;
            var implementation = code.Implementation;
            if (!member)
            {
                doubled += (declaration is null ? 0 : RenameLeftovers.Doubled(declaration, newName).Count)
                    + (implementation is null ? 0 : RenameLeftovers.Doubled(implementation, newName).Count);
                declaration = declaration is null ? null : RenameLeftovers.FixDoubled(declaration, newName);
                implementation = implementation is null ? null : RenameLeftovers.FixDoubled(implementation, newName);
            }

            if (declaration != code.Declaration || implementation != code.Implementation)
            {
                written.Add(w.SetText(node, declaration != code.Declaration ? declaration : null, implementation != code.Implementation ? implementation : null, code.Hash));
                corrected.Add(code.Path);
            }
        }

        // Rule 3: after a save of everything, the corrected text must still be there.
        var moved = new List<string>();
        if (written.Count > 0)
        {
            w.SaveProject();
            moved = written.Where(c => PlcReader.Read(w.Reader.Resolve(c.Path)).Hash != c.Hash).Select(c => c.Path).ToList();
        }

        // Rule 4: the check at the end, on the code read again.
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { oldName };
        var codes = w.Reader.CodeNodes(project).Select(PlcReader.Read).ToList();
        var left = codes.SelectMany(c => SymbolSearch.Find(c, names)).ToList();
        var twice = codes.SelectMany(c => SymbolSearch.Sections(c).SelectMany(x =>
        {
            var lines = PlcCode.Lines(x.Text);
            return RenameLeftovers.Doubled(x.Text, newName).Select(h => h.Line).Distinct().Select(l => new CodeHit(c.Path, x.Section, l, lines[l - 1].Trim()));
        })).ToList();
        var graphical = GraphicalBodies.Search(w.Session, w.Reader, codes,
            t => StLexer.Find(t, oldName).Count() + (member ? 0 : RenameLeftovers.Doubled(t, newName).Count));

        var text = new StringBuilder();
        if (moved.Count > 0)
        {
            text.Append($"WARNING: the corrected text changed again after saving everything: {string.Join(", ", moved)}. Read these objects and build.\n\n");
        }

        if (twice.Count > 0)
        {
            text.Append($"WARNING: the doubled name {newName}.{newName}. is in the code at {twice.Count} places. "
                + (member ? $"{newName} has a member {newName}, so it can be a valid reference and was not corrected. " : "")
                + $"If it means the renamed object, the build fails: check each one and change it with replace_in_pou.\n"
                + $"{string.Join('\n', twice.Take(MaxUses))}{(twice.Count > MaxUses ? "\n..." : "")}\n\n");
        }

        if (left.Count > 0)
        {
            text.Append($"WARNING: {oldName} is still in the code at {left.Count} places. If they mean the renamed object, the build fails. "
                + $"A place can also be another symbol with the same name: check each one, then change it with rename_symbol (with scope) or replace_in_pou.\n"
                + $"{string.Join('\n', left.Take(MaxUses))}{(left.Count > MaxUses ? "\n..." : "")}\n\n");
        }

        if (graphical.Found.Count > 0)
        {
            text.Append($"WARNING: {graphical.FoundText(member ? oldName : $"{oldName} or {newName}.{newName}.", MaxUses)} Change them by hand in XAE.\n\n");
        }

        text.Append(reply);
        if (corrected.Count > 0)
        {
            text.Append($"\nAlso corrected, after saving everything: {string.Join(", ", corrected)}");
            text.Append($"\n- {oldName} in bounds of arrays and subrange types such as ARRAY[0..({oldName}.x - 1)] or INT(0..{oldName}.x), which XAE leaves");
            text.Append(doubled > 0 ? $"\n- {doubled} doubled names {newName}.{newName}. that XAE made, now {newName}." : "");
        }

        if (graphical.NotSearched.Count > 0)
        {
            text.Append($"\nGraphical bodies not searched for {oldName} (unsaved or unreadable): {graphical.NotSearchedList(MaxUses)}");
        }
        else if (graphical.Searched > 0 && graphical.Found.Count == 0)
        {
            text.Append($"\n{oldName} is not in the {graphical.Searched} graphical bodies (searched as text in their saved files).");
        }

        return text.ToString();
    }

    private static string Places(List<VisuUse> uses) =>
        string.Join('\n', uses.Take(MaxUses)) + (uses.Count > MaxUses ? "\n..." : "");

    private static Dictionary<string, string> Snapshot(PlcWriter writer) =>
        writer.Reader.CodeNodes(null).ToDictionary(n => n.Path, n => PlcReader.Read(n).Hash, StringComparer.OrdinalIgnoreCase);
}
