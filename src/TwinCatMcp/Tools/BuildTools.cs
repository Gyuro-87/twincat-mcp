using System.ComponentModel;
using ModelContextProtocol.Server;
using TwinCatMcp.Plc;
using TwinCatMcp.Session;

namespace TwinCatMcp.Tools;

[McpServerToolType]
public sealed class BuildTools(ChangeRunner runner, XaeGateway gateway, Builder builder, Cli cli)
{
    private const string ErrorsHelp = "Most errors to list.";
    private const string WarningsHelp = "Most warnings to list.";

    [McpServerTool(Name = "compile_project", Destructive = false, OpenWorld = false)]
    [Description("Build the solution and return errors and warnings with object, section and line. Saves everything in XAE. Nothing is downloaded.")]
    public Task<string> CompileProject(
        [Description(WarningsHelp)] int maxWarnings = 20,
        [Description(ErrorsHelp)] int maxErrors = 50,
        CancellationToken cancellationToken = default)
        => runner.RunAsync("compile_project", s =>
        {
            var result = builder.Build(s);
            return Report(result, null, maxWarnings, maxErrors, stale: null, result.Errors == 0 ? RuntimeTexts(s) : []);
        }, cancellationToken, cli.BuildTimeout);

    [McpServerTool(Name = "get_compile_messages", ReadOnly = true, OpenWorld = false)]
    [Description("Messages of the last compile_project without a new build, optionally for one object. stale: the code has changed since.")]
    public Task<string> GetCompileMessages(
        [Description("Object path; its members are included.")] string? path = null,
        [Description(WarningsHelp)] int maxWarnings = 100,
        [Description(ErrorsHelp)] int maxErrors = 50,
        CancellationToken cancellationToken = default)
        => gateway.CallAsync("get_compile_messages", s =>
        {
            s.EnsureProject();
            if (builder.Last is not { } last || !last.Solution.Equals(s.SolutionPath ?? "", StringComparison.OrdinalIgnoreCase))
            {
                throw new ToolException("This server has not built the open solution yet. Use compile_project.");
            }

            var scope = string.IsNullOrWhiteSpace(path) ? null : new PlcReader(s).Resolve(path).Path;
            return Report(last, scope, maxWarnings, maxErrors, Builder.Fingerprint(s) != last.Fingerprint);
        }, cancellationToken);

    [McpServerTool(Name = "check_all_objects", ReadOnly = true, OpenWorld = false)]
    [Description("Compile every object of a PLC project, also unused ones and interfaces that a build skips. Errors as in compile_project. Saves nothing.")]
    public Task<string> CheckAllObjects(
        [Description("PLC project; needed only when the solution has several.")] string? plcProject = null,
        [Description(WarningsHelp)] int maxWarnings = 20,
        [Description(ErrorsHelp)] int maxErrors = 50,
        CancellationToken cancellationToken = default)
        => gateway.CallAsync("check_all_objects", s =>
        {
            s.EnsureProject();
            return Report(Builder.CheckAllObjects(s, Libraries.Project(s, plcProject)), null, maxWarnings, maxErrors, stale: null);
        }, cancellationToken, cli.BuildTimeout);

    /// <summary>
    /// Compares the runtime text lists that the build wrote with the static texts of the visualizations (SPEC_0_6 section 4.2).
    /// The build compiles every visualization of a PLC project with a client.
    /// </summary>
    internal static List<string> RuntimeTexts(XaeSession session)
    {
        var visualizations = new Visualizations(session);
        var projects = new List<string>();
        var note = VisuTools.AfterTheChange(() =>
        {
            projects.AddRange(new PlcReader(session).Roots(null).Select(r => r.Path));
            return "";
        }, "the runtime text lists");
        return note.Length > 0
            ? [note.TrimEnd()]
            : projects.Select(p => VisuTools.AfterTheChange(() => RuntimeTexts(visualizations, p), $"the static texts of {p} against its runtime text list").TrimEnd())
                .Where(n => n.Length > 0).ToList();
    }

    private static string RuntimeTexts(Visualizations visualizations, string project)
    {
        var nodes = visualizations.Find(project).ToList();
        if (nodes.Count == 0 || !visualizations.HasClient(project) || Visualizations.PageTexts(nodes) is not { Count: > 0 } pages)
        {
            return "";
        }

        var missing = VisuTextIds.Check(Visualizations.TextList(nodes[0]), pages, visualizations.RuntimeTexts(nodes[0])?.Rows ?? new Dictionary<string, string>()).NotInRuntime!;
        return missing.Count == 0 ? "" :
            $"Warning: the runtime text list of {project} lacks {missing.Count} of the {pages.Count} static texts of its visualizations, "
            + $"or has another text for them, e.g. {string.Join("; ", missing.Take(5))}. At runtime these elements may show no text or another one. "
            + "The build result does not show this. Run check_visualizations.";
    }

    internal static string Report(BuildResult result, string? scope, int maxWarnings, int maxErrors, bool? stale, IReadOnlyList<string>? texts = null)
    {
        var messages = scope is null
            ? result.Messages
            : result.Messages.Where(m => m.Object is { } o
                && (o.Equals(scope, StringComparison.OrdinalIgnoreCase) || o.StartsWith(scope + "/", StringComparison.OrdinalIgnoreCase))).ToList();
        var errors = messages.Where(m => m.Severity == "error").ToList();
        var warnings = messages.Where(m => m.Severity != "error").ToList();
        var shownErrors = errors.Take(Math.Max(maxErrors, 0)).ToList();
        var shownWarnings = warnings.Take(Math.Max(maxWarnings, 0)).ToList();
        var notes = new List<string>();
        if (stale == true)
        {
            notes.Add("The code has changed since this build: lines may have moved and errors may be fixed.");
        }

        if (result.Outcome == "unknown")
        {
            notes.Add("XAE and the compiler summary do not agree, or there is no summary. Read output.");
        }
        else if (result is { Outcome: "succeeded", HasInterfaces: true })
        {
            notes.Add("A build does not check interfaces that nothing implements; check_all_objects does.");
        }

        if (result.NotCompiled.Count > 0)
        {
            notes.Add($"XAE did not compile {string.Join(", ", result.NotCompiled)}: the code is that of its last successful compile, which is still valid. XAE does not repeat the warnings of that compile.");
        }

        if (scope is null && result.Errors is { } count && count != errors.Count)
        {
            notes.Add($"The compiler counted {count} errors, {errors.Count} could be read.");
        }

        if (warnings.Any(m => m.Message.Contains("No start visualization is configured", StringComparison.Ordinal)))
        {
            notes.Add($"A client has no start visualization, so at runtime XAE shows any visualization. {Visualizations.StartWay}");
        }

        notes.AddRange(texts ?? []);

        return ProjectTools.Serialize(new
        {
            result.Outcome,
            Stale = stale,
            Scope = scope,
            result.Configuration,
            Built = result.Time.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
            result.Errors,
            result.Warnings,
            Saved = stale is null && result.Saved.Count > 0 ? result.Saved : null,
            Messages = shownErrors.Concat(shownWarnings),
            HiddenErrors = errors.Count > shownErrors.Count ? errors.Count - shownErrors.Count : (int?)null,
            HiddenWarnings = warnings.Count > shownWarnings.Count ? warnings.Count - shownWarnings.Count : (int?)null,
            Notes = notes.Count > 0 ? notes : null,
            result.Output,
        });
    }
}
