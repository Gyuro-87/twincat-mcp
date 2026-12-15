using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using EnvDTE;
using TCatSysManagerLib;
using TwinCatMcp.Session;
using Thread = System.Threading.Thread;

namespace TwinCatMcp.Plc;

/// <param name="Outcome">succeeded, failed, or unknown when XAE and the compiler do not agree.</param>
/// <param name="Saved">Items that were unsaved before: a build saves everything.</param>
/// <param name="NotCompiled">PLC projects that XAE did not compile because their code is that of its last compile, whose warnings are not known here.</param>
/// <param name="Output">End of the raw output, only when the messages do not explain the outcome.</param>
public sealed record BuildResult(
    string Solution, DateTime Time, string Configuration, string Outcome, int? Errors, int? Warnings,
    IReadOnlyList<BuildMessage> Messages, IReadOnlyList<string> Saved, string Fingerprint, bool HasInterfaces, IReadOnlyList<string> NotCompiled, string? Output);

/// <summary>Builds the solution and keeps the last result, because the Build pane of XAE is not a reliable store. STA thread only.</summary>
public sealed class Builder
{
    private const int MaxOutput = 4000;
    private const int Attempts = 3;
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);

    public BuildResult? Last { get; private set; }

    private readonly CompiledWarnings _compiled = new();

    public BuildResult Build(XaeSession session)
    {
        Last = null;
        var saved = session.UnsavedItems();
        var solutionBuild = session.Dte.Solution.SolutionBuild;
        var output = "";
        for (var attempt = 0; attempt < Attempts && !BuildOutputParser.HasSummary(output); attempt++)
        {
            // XAE sometimes drops the text of the compiler and shows only its own last line. Building again brings it back.
            session.Abandoned.ThrowIfCancellationRequested();
            output = RunOnce(session, solutionBuild);
        }

        var parsed = BuildOutputParser.Parse(output);
        var codes = ReadAll(session);
        var outcome = Judge(solutionBuild.LastBuildInfo, parsed);
        var solution = session.SolutionPath ?? "";
        var (repeated, notCompiled) = _compiled.Update(parsed.Sections, project => $"{solution}\n{Fingerprint(OfProject(codes, project))}");
        var messages = Locate(parsed.Messages.Concat(repeated), codes);
        Last = new BuildResult(
            solution, DateTime.Now, ConfigurationOf(solutionBuild), outcome, parsed.Errors, parsed.Warnings + repeated.Count, messages, saved, Fingerprint(codes),
            codes.Values.Any(c => c.Kind == PlcKinds.Interface),
            notCompiled,
            outcome == "unknown" || (outcome == "failed" && messages.All(m => m.Object is null)) ? Tail(output) : null);
        return Last;
    }

    /// <summary>
    /// Compiles every object of a PLC project, also unused ones and interfaces that nothing implements. Saves nothing and
    /// leaves <see cref="Last"/> alone.
    /// </summary>
    public static BuildResult CheckAllObjects(XaeSession session, PlcProject project)
    {
        var compiler = project.Nested as ITcPlcIECProject2
            ?? throw new ToolException("This XAE cannot check all objects (ITcPlcIECProject2 is missing).");
        var (output, passed) = ("", false);
        for (var attempt = 0; attempt < Attempts && !BuildOutputParser.HasSummary(output); attempt++)
        {
            session.Abandoned.ThrowIfCancellationRequested();
            output = Capture(session, () => passed = compiler.CheckAllObjects());
        }

        var parsed = WithoutRepeats(BuildOutputParser.Parse(output));
        var codes = ReadAll(session);
        var messages = Locate(parsed.Messages, codes);
        var outcome = Judge(passed ? 0 : 1, parsed);
        return new BuildResult(
            session.SolutionPath ?? "", DateTime.Now, ConfigurationOf(session.Dte.Solution.SolutionBuild), outcome, parsed.Errors, parsed.Warnings,
            messages, [], Fingerprint(codes), HasInterfaces: false, NotCompiled: [],
            outcome == "unknown" || (outcome == "failed" && messages.All(m => m.Object is null)) ? Tail(output) : null);
    }

    /// <summary>The check visits some objects twice and prints and counts their messages twice.</summary>
    internal static BuildOutput WithoutRepeats(BuildOutput output)
    {
        var messages = output.Messages.Distinct().ToList();
        return new BuildOutput(messages, output.Errors - Repeats("error"), output.Warnings - Repeats("warning"));

        int Repeats(string severity) => output.Messages.Count(m => m.Severity == severity) - messages.Count(m => m.Severity == severity);
    }

    /// <summary>Code of one PLC project; everything when the project is not known by that name.</summary>
    private static Dictionary<string, PlcCode> OfProject(Dictionary<string, PlcCode> codes, string? project)
    {
        var own = codes.Where(c => c.Key.StartsWith(project + "/", StringComparison.OrdinalIgnoreCase)).ToDictionary();
        return own.Count > 0 ? own : codes;
    }

    private static List<BuildMessage> Locate(IEnumerable<RawMessage> messages, Dictionary<string, PlcCode> codes)
    {
        var paths = codes.Keys.ToList();
        return messages
            .Select(m => BuildMessage.Locate(m, BuildMessage.FindObject(m, paths) is { } path ? codes[path] : null))
            .OrderBy(m => m.Severity == "error" ? 0 : 1)
            .ToList();
    }

    private static string ConfigurationOf(SolutionBuild solutionBuild)
    {
        var configuration = solutionBuild.ActiveConfiguration;
        return configuration is SolutionConfiguration and EnvDTE80.SolutionConfiguration2 full ? $"{full.Name}|{full.PlatformName}" : configuration.Name;
    }

    private static string RunOnce(XaeSession session, SolutionBuild solutionBuild) =>
        Capture(session, () => solutionBuild.Build(WaitForBuildToFinish: true));

    /// <summary>Text that the action adds to the Build pane.</summary>
    private static string Capture(XaeSession session, Action action)
    {
        var before = ReadPane(session);
        action();
        var output = ReadPane(session);

        // The text may arrive a moment after the call has returned.
        for (var watch = Stopwatch.StartNew(); watch.Elapsed < Settle && !BuildOutputParser.HasSummary(New(before, output));)
        {
            Thread.Sleep(200);
            output = ReadPane(session);
        }

        return New(before, output);
    }

    /// <summary>Success needs both: no failed project and a compiler summary without errors.</summary>
    internal static string Judge(int failedProjects, BuildOutput output) => (failedProjects, output.Errors) switch
    {
        (0, 0) => "succeeded",
        ( > 0, > 0) => "failed",
        _ => "unknown",
    };

    /// <summary>Content of all code. Equal means that the positions of the last build are still right.</summary>
    public static string Fingerprint(XaeSession session) => Fingerprint(ReadAll(session));

    private static string Fingerprint(Dictionary<string, PlcCode> codes) => Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', codes.Select(c => $"{c.Key} {c.Value.Hash}")))));

    private static Dictionary<string, PlcCode> ReadAll(XaeSession session)
    {
        var codes = new Dictionary<string, PlcCode>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in new PlcReader(session).CodeNodes(null))
        {
            codes.TryAdd(node.Path, PlcReader.Read(node));
        }

        return codes;
    }

    internal static string New(string before, string after) =>
        before.Length > 0 && after.Length > before.Length && after.StartsWith(before, StringComparison.Ordinal) ? after[before.Length..] : after;

    private static string Tail(string output) => output.Length <= MaxOutput ? output : "..." + output[^MaxOutput..];

    private static string ReadPane(XaeSession session)
    {
        foreach (OutputWindowPane pane in session.Dte.ToolWindows.OutputWindow.OutputWindowPanes)
        {
            if (pane.Guid.Equals(Constants.BuildPane, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    return Text(pane);
                }
                catch (COMException e) when (!XaeGateway.IsGone(e))
                {
                    // A new XAE has no text document for the pane (E_FAIL) before the first build.
                    return "";
                }
            }
        }

        return "";
    }

    private static string Text(OutputWindowPane pane)
    {
        var document = pane.TextDocument;
        return document.StartPoint.CreateEditPoint().GetText(document.EndPoint) ?? "";
    }

    private static class Constants
    {
        /// <summary>GUID_BuildOutputWindowPane. The name of the pane is translated.</summary>
        public const string BuildPane = "{1BD8A850-02D1-11D1-BEE7-00A0C913D1F8}";
    }
}

/// <summary>
/// XAE prints no warnings for a PLC project that it does not compile because nothing has changed. This keeps those of the last
/// compile of each project, together with the code they belong to.
/// </summary>
internal sealed class CompiledWarnings
{
    private readonly Dictionary<string, (string Code, IReadOnlyList<RawMessage> Warnings)> _last = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="codeOf">Identifies the present code of a project.</param>
    /// <returns>Warnings to add, and the projects whose warnings are not known.</returns>
    public (IReadOnlyList<RawMessage> Repeated, IReadOnlyList<string> Unknown) Update(IReadOnlyList<BuildSection> sections, Func<string?, string> codeOf)
    {
        var repeated = new List<RawMessage>();
        var unknown = new List<string>();
        foreach (var section in sections)
        {
            var (name, code) = (section.Project ?? "", codeOf(section.Project));
            if (!section.UpToDate)
            {
                if (section.Messages.All(m => m.Severity != "error"))
                {
                    _last[name] = (code, section.Messages);
                }
            }
            else if (_last.TryGetValue(name, out var last) && last.Code == code)
            {
                repeated.AddRange(last.Warnings);
            }
            else
            {
                unknown.Add(section.Project ?? "the PLC project");
            }
        }

        return (repeated, unknown);
    }
}
