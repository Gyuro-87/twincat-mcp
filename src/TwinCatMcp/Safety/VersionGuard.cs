using TwinCatMcp.Com;
using TwinCatMcp.Session;

namespace TwinCatMcp.Safety;

/// <summary>Prevents that opening and saving silently moves a project to another TwinCAT version.</summary>
public static class VersionGuard
{
    /// <summary>Reason to refuse opening the project, or null.</summary>
    public static string? Check(ProjectVersion project, TwinCatInstallation installed, bool acceptVersionChange)
    {
        var name = Path.GetFileName(project.File);
        if (!Version.TryParse(project.Version, out var wanted))
        {
            return acceptVersionChange
                ? null
                : $"{name} has no readable TcVersion and was not opened. Pass acceptVersionChange only if the user agrees.";
        }

        var available = installed.XaeBuilds.Append(installed.Version)
            .Select(v => Version.TryParse(v, out var parsed) ? parsed : null)
            .OfType<Version>()
            .Distinct()
            .Order()
            .ToList();
        if (available.Contains(wanted))
        {
            return null;
        }

        var list = available.Count > 0 ? string.Join(", ", available) : "none";
        if (project.Pinned)
        {
            return $"{name} is pinned to TwinCAT {wanted}, which is not installed (installed: {list}). It was not opened.";
        }

        if (available.Count == 0 || wanted > available[^1])
        {
            return $"{name} was saved with TwinCAT {wanted}, newer than the installed one ({list}). It was not opened.";
        }

        return acceptVersionChange
            ? null
            : $"{name} was saved with TwinCAT {wanted}, installed: {list}. Saving it here may rewrite the version, so it was not opened. "
              + "Pass acceptVersionChange only if the user agrees.";
    }
}
