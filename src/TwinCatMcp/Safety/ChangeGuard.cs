using TCatSysManagerLib;
using TwinCatMcp.Com;
using TwinCatMcp.Session;

namespace TwinCatMcp.Safety;

/// <summary>Conditions for every tool that changes a project. Runs before each change; STA thread only.</summary>
public sealed class ChangeGuard(Cli cli)
{
    private readonly HashSet<string> _checked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Throws when changes are not allowed. Returns facts the model should know, once per solution.</summary>
    public IReadOnlyList<string> Check(XaeSession session)
    {
        var loggedIn = session.PlcProjects().Where(p => p.Nested is ITcPlcOnline { IsLoggedIn: true }).Select(p => p.Name).ToList();
        if (loggedIn.Count > 0)
        {
            throw new ToolException($"XAE is logged in to {string.Join(", ", loggedIn)}. Ask the user to log out in XAE first. Nothing was changed.");
        }

        var directory = session.SolutionDirectory;
        if (_checked.Contains(directory))
        {
            return [];
        }

        var facts = CheckGit(directory) is { } git ? new List<string> { git } : [];
        var installation = TwinCatInstallation.Read();
        facts.AddRange(session.TwinCatProjects()
            .Select(p => SolutionFiles.ReadVersion(p.FullName))
            .Where(v => VersionGuard.Check(v, installation, acceptVersionChange: false) is not null)
            .Select(v => $"{Path.GetFileName(v.File)} was saved with TwinCAT {v.Version}, not with the installed version. Saving may rewrite that."));
        _checked.Add(directory);
        return facts;
    }

    /// <summary>Throws outside a git work tree, unless the maintainer allowed it on the command line.</summary>
    public string? CheckGit(string directory)
    {
        var state = GitState.Read(directory);
        if (state.WorkTree is null)
        {
            return cli.AllowNoGit
                ? "The folder is not under git (--allow-no-git): changes cannot be reviewed or undone."
                : throw new ToolException(
                    $"{directory} is not in a git work tree{(state.Error is { } e ? $" ({e})" : "")}. Changes are only made to projects under git. "
                    + "Ask the user to work on a copy under git. Nothing was changed.");
        }

        return state.ChangedFiles > 0
            ? $"The work tree already had {state.ChangedFiles} changed files before the first change of this session. Consider a commit."
            : null;
    }
}
