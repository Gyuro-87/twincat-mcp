using System.ComponentModel;
using System.Text;
using ModelContextProtocol.Server;
using TwinCatMcp.Plc;
using TwinCatMcp.Session;

namespace TwinCatMcp.Tools;

[McpServerToolType]
public sealed class LibraryTools(XaeGateway gateway, ChangeRunner runner)
{
    private const string ProjectHelp = "PLC project; needed only when the solution has several.";
    private const string LibraryHelp = "Name as list_project_libraries shows it, e.g. Tc2_MC2.";
    private const int MaxHits = 50;
    private const int MaxUses = 30;

    /// <summary>What ProduceLibrarySignatures leaves out (SPEC_0_2 L3).</summary>
    private const string Limits = "Methods, properties, interfaces, struct fields and enum values are not available through the Automation Interface.";

    [McpServerTool(Name = "search_libraries", ReadOnly = true, OpenWorld = false)]
    [Description("Find libraries by name (scope installed, default) or elements of the referenced libraries by name or comment (scope referenced).")]
    public Task<string> SearchLibraries(
        [Description("Text to find, case ignored.")] string query,
        [Description("installed (default) or referenced.")] string scope = "installed",
        [Description(ProjectHelp)] string? plcProject = null,
        CancellationToken cancellationToken = default)
        => gateway.CallAsync("search_libraries", s =>
        {
            s.EnsureProject();
            var project = Libraries.Project(s, plcProject);
            return scope.ToLowerInvariant() switch
            {
                "installed" => SearchInstalled(project, query),
                "referenced" => SearchReferenced(project, query),
                _ => throw new ToolException("scope must be installed or referenced."),
            };
        }, cancellationToken, ProjectTools.ConnectTimeout);

    [McpServerTool(Name = "get_library_info", ReadOnly = true, OpenWorld = false)]
    [Description("Elements of a referenced library by kind, or one element written as a declaration with inputs, outputs and comments.")]
    public Task<string> GetLibraryInfo(
        [Description(LibraryHelp)] string library,
        [Description("Function, function block or GVL of the library, e.g. MC_MoveAbsolute.")] string? element = null,
        [Description(ProjectHelp)] string? plcProject = null,
        CancellationToken cancellationToken = default)
        => gateway.CallAsync("get_library_info", s =>
        {
            s.EnsureProject();
            var project = Libraries.Project(s, plcProject);
            var reference = Libraries.Find(project, library) ?? throw new ToolException(
                $"'{library}' is not referenced by {project.Name}. Contents are only available for referenced libraries; search_libraries finds installed ones.");
            var signatures = Libraries.Signatures(project, reference);
            var header = $"{reference} in {project.Name}";
            if (element is not null)
            {
                var found = signatures.Elements.FirstOrDefault(e => e.Name.Equals(element, StringComparison.OrdinalIgnoreCase))
                    ?? throw new ToolException($"{signatures.Name} has no function, function block, type or GVL '{element}'. Call without element to list them.");
                return $"=== {found.Name} ({Kind(found.Kind)}) of {header}\n{found.Declaration()}{(found.Kind is "FunctionBlock" or "Type" ? Limits + "\n" : "")}";
            }

            var text = new StringBuilder($"=== {header}: {signatures.Elements.Count} elements\n");
            foreach (var group in signatures.Elements.GroupBy(e => Kind(e.Kind)).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                text.Append($"--- {group.Key} ({group.Count()})\n");
                foreach (var e in group.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
                {
                    text.Append(e.Name).Append(e.Summary is { } summary ? "  // " + summary : "").Append('\n');
                }
            }

            return text.Append(Limits).Append('\n').ToString();
        }, cancellationToken, ProjectTools.ConnectTimeout);

    [McpServerTool(Name = "add_library", Destructive = false, OpenWorld = false)]
    [Description("Reference an installed library as a placeholder (default version *: newest installed, like the template) and save. Never changes other references.")]
    public Task<string> AddLibrary(
        [Description("Library name, e.g. Tc2_MC2.")] string library,
        [Description("Version to fix, e.g. 3.3.74.0; default * (always the newest installed). Only on the user's request.")] string? version = null,
        [Description("Company; needed only when several install a library of that name.")] string? company = null,
        [Description(ProjectHelp)] string? plcProject = null,
        CancellationToken cancellationToken = default)
        => runner.RunAsync("add_library", s =>
        {
            var project = Libraries.Project(s, plcProject);
            var added = new PlcWriter(s).ChangeStructure(_ => Libraries.Add(project, library, version, company));
            return $"Added and saved in {project.Name}: {added}. Build to use it.";
        }, cancellationToken, ProjectTools.ConnectTimeout);

    [McpServerTool(Name = "remove_library", Destructive = true, OpenWorld = false)]
    [Description("Remove a library reference and save. The reply lists code that still uses names of the library; build afterwards.")]
    public Task<string> RemoveLibrary(
        [Description(LibraryHelp)] string library,
        [Description(ProjectHelp)] string? plcProject = null,
        CancellationToken cancellationToken = default)
        => runner.RunAsync("remove_library", s =>
        {
            var project = Libraries.Project(s, plcProject);
            var reference = Libraries.Require(project, library);

            // Read the names before the library is gone.
            var names = Libraries.Signatures(project, reference).Elements.Where(e => e.Kind != "VarGlobal" || e.Name != "Global_Version")
                .SelectMany(e => e.Kind == "VarGlobal" ? e.Constants.Select(c => c.Name).Prepend(e.Name) : [e.Name])
                .Append(reference.Name)
                .ToList();
            new PlcWriter(s).ChangeStructure(_ =>
            {
                Libraries.Remove(project, reference);
                return 0;
            });

            var uses = SymbolSearch.Find(new PlcReader(s), names, [project.Name]);
            var text = $"Removed and saved in {project.Name}: {reference}.";
            return uses.Count == 0
                ? text + " No code uses its names (other libraries may still need it; build to check)."
                : $"{text} Names of the library still occur {uses.Count} times; build and fix:\n{string.Join('\n', uses.Take(MaxUses))}{(uses.Count > MaxUses ? "\n..." : "")}";
        }, cancellationToken, ProjectTools.ConnectTimeout);

    private static string SearchInstalled(PlcProject project, string query)
    {
        var referenced = Libraries.References(project).Select(r => r.Resolved is { } d ? Libraries.NameOf(d) ?? r.Name : r.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hits = Libraries.Installed(project).Where(l => l.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (hits.Count == 0)
        {
            return $"No installed library name contains '{query}'. Try scope referenced to search the elements of referenced libraries.";
        }

        return $"{hits.Count} installed libraries (newest version):\n"
            + string.Join('\n', hits.Take(MaxHits).Select(l => l + (referenced.Contains(l.Name) ? "  [referenced]" : "")))
            + (hits.Count > MaxHits ? "\n..." : "");
    }

    private static string SearchReferenced(PlcProject project, string query)
    {
        var hits = new List<string>();
        foreach (var reference in Libraries.References(project).Where(r => r.Resolved is not null))
        {
            foreach (var e in Libraries.Signatures(project, reference).Elements)
            {
                if (e.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || e.Comment?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                {
                    hits.Add($"{reference.Name} | {Kind(e.Kind)} | {e.Name}{(e.Summary is { } summary ? " | " + summary : "")}");
                }
            }
        }

        return hits.Count == 0
            ? $"No element of the referenced libraries matches '{query}'. Methods and interfaces are not searched. scope installed finds other libraries."
            : $"{hits.Count} elements:\n{string.Join('\n', hits.Take(MaxHits))}{(hits.Count > MaxHits ? "\n..." : "")}";
    }

    private static string Kind(string kind) => kind switch
    {
        "Function" => "function",
        "FunctionBlock" => "function_block",
        "VarGlobal" => "gvl",
        "Type" => "type",
        _ => kind,
    };
}
