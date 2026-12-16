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
