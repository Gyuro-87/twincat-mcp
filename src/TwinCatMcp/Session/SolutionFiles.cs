using System.Text.RegularExpressions;
using System.Xml;

namespace TwinCatMcp.Session;

/// <summary>TwinCAT version of a project as stored in its .tsproj.</summary>
public sealed record ProjectVersion(string File, string? Version, bool Pinned);

/// <summary>Facts read from the solution files, without XAE.</summary>
public static partial class SolutionFiles
{
    [GeneratedRegex("""^\s*Project\("[^"]*"\)\s*=\s*"[^"]*"\s*,\s*"(?<path>[^"]+\.tsproj)"\s*,""", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex ProjectLine();

    public static bool IsSolution(string path) => Path.GetExtension(path).Equals(".sln", StringComparison.OrdinalIgnoreCase);

    public static bool IsProject(string path) => Path.GetExtension(path).Equals(".tsproj", StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string path) => Path.IsPathFullyQualified(path) && (IsSolution(path) || IsProject(path))
        ? Path.GetFullPath(path)
        : throw new ToolException($"'{path}' is not the full path of a .sln or .tsproj file.");

    public static bool SamePath(string? a, string? b) =>
        !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b)
        && Path.GetFullPath(a).Equals(Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Versions of all TwinCAT projects of a solution, or of a single project file.</summary>
    public static IReadOnlyList<ProjectVersion> ReadVersions(string path)
    {
        if (!File.Exists(path))
        {
            throw new ToolException($"File not found: {path}");
        }

        return Projects(path).Select(ReadVersion).ToList();
    }

    /// <summary>Existing .tsproj files of a .sln, or the .tsproj itself.</summary>
    public static IReadOnlyList<string> Projects(string path)
    {
        if (!IsSolution(path))
        {
            return [path];
        }

        var directory = Path.GetDirectoryName(path)!;
        return ProjectLine().Matches(File.ReadAllText(path))
            .Select(m => Path.GetFullPath(Path.Combine(directory, m.Groups["path"].Value)))
            .Where(File.Exists)
            .ToList();
    }

    /// <summary>The TwinCAT version attributes of the projects of a solution (or of a .tsproj); empty when they cannot be read.</summary>
    public static IReadOnlyList<ProjectVersion> Versions(string path)
    {
        try
        {
            return Projects(path).Select(ReadVersion).ToList();
        }
        catch (Exception e) when (e is ToolException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// What a tool changed in TcVersion and TcVersionFixed. XAE writes both from memory when a project is saved, also one that was
    /// opened with a version change and not saved by the user (pilot H2); TcVersionFixed pins the project to that TwinCAT version.
    /// </summary>
    public static List<string> VersionChanges(IReadOnlyList<ProjectVersion> before, IReadOnlyList<ProjectVersion> after)
    {
        var changes = new List<string>();
        foreach (var now in after)
        {
            var was = before.FirstOrDefault(b => SamePath(b.File, now.File));
            if (was is null || (was.Version == now.Version && was.Pinned == now.Pinned))
            {
                continue;
            }

            var parts = new List<string>();
            if (was.Version != now.Version)
            {
                parts.Add($"TcVersion {was.Version ?? "(none)"} -> {now.Version ?? "(none)"}");
            }

            if (was.Pinned != now.Pinned)
            {
                parts.Add(now.Pinned ? "TcVersionFixed=\"true\" added: the project is now pinned to this TwinCAT version" : "TcVersionFixed removed");
            }

            changes.Add($"XAE wrote {string.Join(", ", parts)} into {Path.GetFileName(now.File)}. Check it with git before the commit; revert the file if the change is unwanted.");
        }

        return changes;
    }

    public static ProjectVersion ReadVersion(string projectFile)
    {
        try
        {
            using var reader = XmlReader.Create(projectFile);
            reader.MoveToContent();
            return new ProjectVersion(
                projectFile,
                reader.GetAttribute("TcVersion"),
                string.Equals(reader.GetAttribute("TcVersionFixed"), "true", StringComparison.OrdinalIgnoreCase));
        }
        catch (XmlException e)
        {
            throw new ToolException($"{projectFile} is not a readable TwinCAT project: {e.Message}", e);
        }
    }
}
