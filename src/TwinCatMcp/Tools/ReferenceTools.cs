using System.ComponentModel;
using System.Text;
using ModelContextProtocol.Server;
using TwinCatMcp.Plc;
using TwinCatMcp.Session;

namespace TwinCatMcp.Tools;

[McpServerToolType]
public sealed class ReferenceTools(XaeGateway gateway, ChangeRunner runner)
{
    private const string ScopeHelp = "Object paths to search, with their members, e.g. [\"FB_Motor\"]; default: the whole project.";
    private const int MaxHits = 200;

    [McpServerTool(Name = "find_references", ReadOnly = true, OpenWorld = false)]
    [Description("Where an identifier occurs as a whole word outside comments and strings, case ignored, plus task calls of a program. Textual, not semantic.")]
    public Task<string> FindReferences(
        [Description("Identifier, e.g. nSpeed or FB_Motor.")] string name,
        [Description(ScopeHelp)] string[]? scope = null,
        CancellationToken cancellationToken = default)
        => gateway.CallAsync("find_references", s =>
        {
            s.EnsureProject();
            Declarations.CheckName(name);
            var reader = new PlcReader(s);
            var codes = SymbolSearch.Codes(reader, scope);
            var hits = codes.SelectMany(c => SymbolSearch.Find(c, Set(name))).ToList();
            var visualizations = new Visualizations(s);
            var pages = visualizations.FindAll(scope);
            var uses = Visualizations.Uses(pages, name);
            var text = new StringBuilder();
            foreach (var node in Objects(reader, name))
            {
                text.Append(node.Kind == PlcKinds.ProgramCall ? $"called by task {Parent(node.Path)}\n" : $"object {node.Path} ({PlcKinds.NameOf(node.Kind)})\n");
            }

            text.Append(hits.Count == 0 ? $"No occurrence of {name} in {codes.Count} objects" : $"{hits.Count} lines in {hits.Select(h => h.Path).Distinct().Count()} objects");
            var graphical = GraphicalBodies.Search(s, reader, codes, t => StLexer.Find(t, name).Count());
            text.Append(Graphical(graphical)).Append('\n');
            if (graphical.Found.Count > 0)
            {
                text.Append(graphical.FoundText(name, MaxHits)).Append('\n');
            }

            foreach (var hit in hits.Take(MaxHits))
            {
                text.Append(hit).Append('\n');
            }

            text.Append(hits.Count > MaxHits ? "...\n" : "");
            var known = uses.Where(u => !u.Hit.IsText).ToList();
            var asText = uses.Where(u => u.Hit.IsText).ToList();
            if (known.Count > 0)
            {
                text.Append($"{known.Count} places in {known.Select(u => u.Node.Path).Distinct().Count()} visualizations\n")
                    .AppendJoin("", known.Take(MaxHits).Select(u => $"{u}\n")).Append(known.Count > MaxHits ? "...\n" : "");
            }
            else if (pages.Count > 0)
            {
                text.Append($"No place in {pages.Count} visualizations\n");
            }

            if (asText.Count > 0)
            {
                text.Append($"{name} found as text in visualizations, at places the server cannot change (a text match in the saved file; static texts and tooltips are not searched):\n")
                    .AppendJoin("", asText.Take(MaxHits).Select(u => $"{u}\n")).Append(asText.Count > MaxHits ? "...\n" : "");
            }

            if (visualizations.Unsaved(pages) is { Count: > 0 } unsaved)
            {
                text.Append($"Searched as last saved, with unsaved edits in XAE: {string.Join(", ", unsaved)}\n");
            }

            return text.ToString();
        }, cancellationToken, ProjectTools.ConnectTimeout);

    [McpServerTool(Name = "rename_symbol", Destructive = true, OpenWorld = false)]
    [Description("Rename an identifier at every whole-word occurrence within scope. dryRun (default true) lists the changes. Textual: limit scope to one symbol's users.")]
    public Task<string> RenameSymbol(
        [Description("Current identifier, e.g. nSpeed.")] string oldName,
        [Description("New identifier.")] string newName,
        [Description(ScopeHelp)] string[]? scope = null,
        [Description("Only list the changes. Default true.")] bool dryRun = true,
        [Description("Occurrences the dry run reported; the rename is refused if the count has changed.")] int? expectedCount = null,
        CancellationToken cancellationToken = default)
        => runner.RunAsync("rename_symbol", s =>
        {
            Declarations.CheckName(oldName);
            Declarations.CheckName(newName);
            if (StLexer.Reserved.Contains(newName))
            {
                throw new ToolException($"{newName} is a keyword or operator of ST. Nothing was changed.");
            }

            var writer = new PlcWriter(s);
            var reader = writer.Reader;
            if (Objects(reader, oldName).FirstOrDefault(n => n.Kind != PlcKinds.ProgramCall) is { } named)
            {
                throw new ToolException($"{oldName} is the name of {named.Path}. Use rename_object: XAE then rewrites the references itself. Nothing was changed.");
            }

            if (Objects(reader, newName).FirstOrDefault() is { } taken)
            {
                throw new ToolException($"{newName} is already the name of {taken.Path}. Nothing was changed.");
            }

            var codes = SymbolSearch.Codes(reader, scope);
            var caseOnly = oldName.Equals(newName, StringComparison.OrdinalIgnoreCase);
            if (!caseOnly && codes.SelectMany(c => SymbolSearch.Find(c, Set(newName))).FirstOrDefault() is { } clash)
            {
                throw new ToolException($"{newName} already occurs in scope: {clash}. Nothing was changed.");
            }

            var pages = writer.Visualizations.FindAll(scope);
            if (!caseOnly && Visualizations.Uses(pages, newName).FirstOrDefault() is { } visuClash)
            {
                throw new ToolException($"{newName} already occurs in scope: {visuClash}. Nothing was changed.");
            }

            var risky = codes.Where(c => c.GraphicalLanguage is not null && c.Declaration is { } d && StLexer.Find(d, oldName).Any()).ToList();
            if (risky.Count > 0)
            {
                throw new ToolException($"{string.Join(", ", risky.Select(c => c.Path))} declare {oldName} and have a graphical body, which cannot be changed. "
                    + "Rename there in XAE. Nothing was changed.");
            }

            // Bodies of graphical objects cannot be written: a place there is refused before anything is changed (SPEC_0_6 5.2).
            var graphical = GraphicalBodies.Search(s, reader, codes, t => StLexer.Find(t, oldName).Count());
            if (graphical.Found.Count > 0)
            {
                throw new ToolException($"{graphical.FoundText(oldName, MaxHits)} This server cannot change a graphical body, so nothing was changed. "
                    + "Call again with a scope without these objects and rename there by hand in XAE, or rename everything by hand in XAE.");
            }

            var changes = codes.Select(c => (Code: c, Hits: SymbolSearch.Find(c, Set(oldName)).ToList(),
                    Count: SymbolSearch.Sections(c).Sum(x => StLexer.Find(x.Text, oldName).Count())))
                .Where(x => x.Count > 0).ToList();
            var uses = Visualizations.Uses(pages, oldName);
            var count = changes.Sum(x => x.Count) + uses.Sum(u => u.Hit.Count);
            if (count == 0)
            {
                return $"No occurrence of {oldName} in {codes.Count} objects and {pages.Count} visualizations. Nothing was changed.";
            }

            var blocked = uses.Select(u => (Use: u, Reason: writer.Visualizations.BlockedBy(u))).Where(b => b.Reason is not null).ToList();
            if (blocked.Count > 0)
            {
                throw new ToolException($"{oldName} is used in visualizations at places that this server cannot change, so nothing was changed. The user can rename it by hand in XAE, "
                    + $"or call again with a scope without these visualizations.\n{string.Join('\n', blocked.Take(MaxHits).Select(b => $"{b.Use} ({b.Reason})"))}");
            }

            var usedIn = uses.Select(u => u.Node).DistinctBy(n => n.Path).ToList();
            if (writer.Visualizations.Unsaved(usedIn) is { Count: > 0 } unsaved)
            {
                throw new ToolException($"Unsaved edits in XAE, which this change would lose: {string.Join(", ", unsaved)}. Nothing was changed. Ask the user to save them, or use save_project.");
            }

            var list = string.Join('\n', changes.SelectMany(x => x.Hits).Take(MaxHits)) + (changes.Sum(x => x.Hits.Count) > MaxHits ? "\n..." : "");
            if (uses.Count > 0)
            {
                list = $"{list}\n{string.Join('\n', uses.Take(MaxHits))}{(uses.Count > MaxHits ? "\n..." : "")}".TrimStart('\n');
                if (usedIn.Select(Visualizations.ProjectOf).Distinct().Where(p => !writer.Visualizations.HasClient(p)).ToList() is { Count: > 0 } without)
                {
                    list += $"\n{NoClient(without)}";
                }
            }

            var where = $"{changes.Count} objects{(usedIn.Count > 0 ? $" and {usedIn.Count} visualizations" : "")}";
            if (dryRun)
            {
                return $"Dry run, nothing was changed. {count} occurrences in {where} would become {newName}"
                    + $"{Graphical(graphical)}. {Duration(usedIn.Count)}Check that they are one symbol; then call again with dryRun=false and expectedCount={count}.\n{list}";
            }

            if (expectedCount is { } expected && expected != count)
            {
                throw new ToolException($"The dry run found {expected} occurrences, now there are {count}. Run the dry run again. Nothing was changed.");
            }

            var done = new List<PlcCode>();
            if (usedIn.Count == 0)
            {
                ChangeCode();
            }
            else
            {
                var contents = usedIn.Select(node =>
                {
                    var editor = new VisuEditor(Visualizations.ReadText(node), Visualizations.Texts(node));
                    var expectedHere = uses.Where(u => u.Node.Path == node.Path).Sum(u => u.Hit.Count);
                    return editor.Rename(oldName, newName) == expectedHere
                        ? (node, editor.Result())
                        : throw new ToolException($"Not every place in {node.Path} can be changed. Nothing was changed. Please report this as an error of the server.");
                }).ToList();
                writer.ChangeStructure(_ =>
                {
                    writer.Visualizations.ReplaceAll(contents, new VisuSideWork(ChangeCode, RestoreCode));
                    return true;
                });
            }

            writer.Visualizations.ForgetDeclarations();
            var check = CheckedVariable.Format(usedIn.Select(n => reader.Resolve(n.Path))
                .SelectMany(n => writer.Visualizations.Check(n, Visualizations.Read(n), e => StLexer.Find(e.Text, newName).Any())).ToList(), withPath: true);
            return $"Renamed and saved: {count} occurrences of {oldName} in {where} are now {newName}. Build to check.\n{list}\n{check}";

            void ChangeCode()
            {
                try
                {
                    foreach (var (code, _, _) in changes)
                    {
                        var node = reader.Resolve(code.Path);
                        writer.SetText(node,
                            code.Declaration is { } d && StLexer.Find(d, oldName).Any() ? StLexer.Replace(d, oldName, newName) : null,
                            code.Implementation is { } i && StLexer.Find(i, oldName).Any() ? StLexer.Replace(i, oldName, newName) : null,
                            code.Hash);
                        done.Add(code);
                    }
                }
                catch (Exception e) when (!XaeGateway.IsGone(e))
                {
                    RestoreCode();
                    throw new ToolException($"Renaming failed at an object; the {done.Count} objects already changed were restored. {e.Message}", e);
                }
            }

            void RestoreCode()
            {
                foreach (var code in Enumerable.Reverse(done))
                {
                    writer.SetText(reader.Resolve(code.Path), code.Declaration, code.Implementation);
                }
            }
        }, cancellationToken, ProjectTools.ConnectTimeout);

    /// <summary>Measured: 29 s for 50 visualizations (PROBES, M21). Said only when it is worth waiting for.</summary>
    internal static string Duration(int visualizations) =>
        visualizations > 50 ? $"The change will take about {visualizations * 6 / 10} s. " : "";

    internal static string NoClient(IEnumerable<string> projects) =>
        $"{string.Join(", ", projects)} has no client (TargetVisualization, WebVisualization): a build does not check the visualizations, so 0 errors prove nothing for them.";

    private static HashSet<string> Set(string name) => new(StringComparer.OrdinalIgnoreCase) { name };

    /// <summary>Objects, members and task calls with this name.</summary>
    private static List<PlcNode> Objects(PlcReader reader, string name) =>
        reader.Roots(null).SelectMany(r => reader.Walk(r)).Where(n => n.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && n.Kind != PlcKinds.Folder).ToList();

    private static string Parent(string path) => path[..path.LastIndexOf('/')];

    /// <summary>Which graphical bodies were searched as text and which were not.</summary>
    internal static string Graphical(GraphicalSearch graphical) =>
        (graphical.Searched > graphical.NotSearched.Count ? $"; {graphical.Searched - graphical.NotSearched.Count} graphical bodies searched as text in their saved files" : "")
        + (graphical.NotSearched.Count > 0 ? $"; graphical bodies not searched (unsaved or unreadable): {graphical.NotSearchedList(MaxHits)}" : "");
}
