using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using EnvDTE;
using TwinCatMcp.Session;
using Thread = System.Threading.Thread;

namespace TwinCatMcp.Plc;

/// <param name="Outcome">succeeded, failed, or unknown when XAE and the compiler do not agree.</param>
/// <param name="Saved">Items that were unsaved before: a build saves everything.</param>
/// <param name="WarningsUnknown">XAE did not compile because the code is that of its last successful compile, whose warnings are not known here.</param>
/// <param name="Output">End of the raw output, only when the messages do not explain the outcome.</param>
public sealed record BuildResult(
    string Solution, DateTime Time, string Configuration, string Outcome, int? Errors, int? Warnings,
    IReadOnlyList<BuildMessage> Messages, IReadOnlyList<string> Saved, string Fingerprint, bool HasInterfaces, bool WarningsUnknown, string? Output);

/// <summary>Builds the solution and keeps the last result, because the Build pane of XAE is not a reliable store. STA thread only.</summary>
public sealed class Builder
{
    private const int MaxOutput = 4000;
    private const int Attempts = 3;
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);

    public BuildResult? Last { get; private set; }

    /// <summary>The last successful build: XAE compares with it when it decides that nothing has to be compiled.</summary>
    private BuildResult? lastSucceeded;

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
        var paths = codes.Keys.ToList();
        var messages = parsed.Messages
            .Select(m => BuildMessage.Locate(m, BuildMessage.FindObject(m, paths) is { } path ? codes[path] : null))
            .OrderBy(m => m.Severity == "error" ? 0 : 1)
            .ToList();
        var outcome = Judge(solutionBuild.LastBuildInfo, parsed);
        var fingerprint = Fingerprint(codes);
        var warnings = parsed.Warnings;
        var warningsUnknown = false;
        if (outcome == "succeeded" && warnings == 0 && BuildOutputParser.IsUpToDate(output))
        {
            // Nothing was compiled, so XAE reports 0 warnings even if there are some. The code is that of the last
            // successful compile, also when a failed build came in between and the change was undone.
            if (lastSucceeded is { } known && known.Solution == session.SolutionPath && known.Fingerprint == fingerprint)
            {
                (messages, warnings, warningsUnknown) = (known.Messages.ToList(), known.Warnings, known.WarningsUnknown);
            }
            else
            {
                warningsUnknown = true;
            }
        }

        var configuration = solutionBuild.ActiveConfiguration;
        var name = configuration is SolutionConfiguration and EnvDTE80.SolutionConfiguration2 full ? $"{full.Name}|{full.PlatformName}" : configuration.Name;
        Last = new BuildResult(
            session.SolutionPath ?? "", DateTime.Now, name, outcome, parsed.Errors, warnings, messages, saved, fingerprint,
            codes.Values.Any(c => c.Kind == PlcKinds.Interface),
            warningsUnknown,
            outcome == "unknown" || (outcome == "failed" && messages.All(m => m.Object is null)) ? Tail(output) : null);
        if (outcome == "succeeded")
        {
            lastSucceeded = Last;
        }

        return Last;
    }

    private static string RunOnce(XaeSession session, SolutionBuild solutionBuild)
    {
        var before = ReadPane(session);
        solutionBuild.Build(WaitForBuildToFinish: true);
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
