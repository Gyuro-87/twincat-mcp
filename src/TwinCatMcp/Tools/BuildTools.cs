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
        => runner.RunAsync("compile_project", s => Report(builder.Build(s), null, maxWarnings, maxErrors, stale: null), cancellationToken, cli.BuildTimeout);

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

    internal static string Report(BuildResult result, string? scope, int maxWarnings, int maxErrors, bool? stale)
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
