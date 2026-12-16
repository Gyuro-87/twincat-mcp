using System.Text;
using System.Xml;

namespace TwinCatMcp.Session;

/// <summary>A file that the .plcproj lists and XAE cannot load.</summary>
public sealed record BrokenFile(string File, string Reason);

/// <summary>
/// Checks the files of a solution on disk. XAE crashes with an access violation when it reads the tree of a PLC project with
/// an object that is missing, empty or cut (PROBES, M19), so this runs before XAE opens the solution or is adopted.
/// </summary>
public static class PlcFiles
{
    /// <summary>Each kind was proven to crash XAE. A .tmc is listed too, but may be missing: XAE makes it again.</summary>
    private static readonly string[] Checked = [".TcVIS", ".TcPOU", ".TcGVL", ".TcDUT", ".TcIO", ".TcTTO", ".TcGTLO", ".TcVMO"];
    private static readonly XmlReaderSettings Lenient = new() { CheckCharacters = false }; // only what is certainly broken counts

    /// <param name="path">Full path of the .sln or .tsproj.</param>
    /// <param name="isOpen">The solution is open in an XAE that was not touched yet.</param>
    public static void Refuse(string path, bool isOpen, string? backupFolder = null)
    {
        var broken = Broken(path);
        if (broken.Count == 0)
        {
            return;
        }

        var backups = VisuBackup.All(backupFolder);
        var text = new StringBuilder($"XAE would crash when it reads this project, so {(isOpen ? "it was not connected to" : "it was not opened")}. Files listed in a .plcproj that XAE cannot load:\n");
        foreach (var (file, reason) in broken)
        {
            text.Append($"- {file} is {reason}. ");
            if (backups.LastOrDefault(b => SolutionFiles.SamePath(b.ProjectFile, file)) is { } backup)
            {
                text.Append($"Backup from a change at {backup.Time} that did not finish: {backup.File}\n  Copy it back (PowerShell): Copy-Item -LiteralPath {Quote(backup.File)} -Destination {Quote(file)}\n");
            }
            else
            {
                text.Append("No backup. Restore it from git.\n");
            }
        }

        throw new ToolException(text
            .Append(isOpen ? "The solution is open in XAE: first ask the user to close XAE without saving. " : "")
            .Append("Ask the user before a file is replaced, then retry.").ToString());
    }

    /// <summary>Objects of all PLC projects whose file is missing, empty or not readable XML.</summary>
    public static IReadOnlyList<BrokenFile> Broken(string path) => PlcProjects(path)
        .SelectMany(Files)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Select(f => (File: f, Reason: Problem(f)))
        .Where(f => f.Reason is not null)
        .Select(f => new BrokenFile(f.File, f.Reason!))
        .ToList();

    /// <summary>The .plcproj that the file belongs to: the next one above it.</summary>
    public static string? PlcProjectOf(string file)
    {
        for (var folder = Path.GetDirectoryName(file); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            if (Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.plcproj").Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault() is { } project)
            {
                return project;
            }
        }

        return null;
    }

    private static IEnumerable<string> PlcProjects(string path) => SolutionFiles.Projects(path).SelectMany(project =>
    {
        var folder = Path.GetDirectoryName(project)!;
        return Attributes(project).SelectMany(a => a.Name switch
        {
            "PrjFilePath" => [Path.GetFullPath(Path.Combine(folder, a.Value))],
            // A PLC project in a file of its own (independent project file).
            "File" when a.Value.EndsWith(".xti", StringComparison.OrdinalIgnoreCase) => Independent(folder, Path.Combine(folder, "_Config", "PLC", a.Value)),
            _ => Enumerable.Empty<string>(),
        });
    }).Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> Independent(string folder, string file) => Attributes(file)
        .Where(a => a.Name == "PrjFilePath")
        .SelectMany(a => new[] { Path.GetDirectoryName(file)!, folder }.Select(f => Path.GetFullPath(Path.Combine(f, a.Value))));

    private static IEnumerable<string> Files(string plcProject) => Attributes(plcProject)
        .Where(a => a.Name == "Include" && Checked.Contains(Path.GetExtension(a.Value), StringComparer.OrdinalIgnoreCase))
        .Select(a => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(plcProject)!, Uri.UnescapeDataString(a.Value)))); // MSBuild writes %28 for (

    private static string? Problem(string file)
    {
        try
        {
            if (!File.Exists(file))
            {
                return "missing";
            }

            using var stream = OpenShared(file);
            if (stream.Length == 0)
            {
                return "empty";
            }

            using var reader = XmlReader.Create(stream, Lenient);
            while (reader.Read())
            {
            }

            return null;
        }
        catch (XmlException)
        {
            return "not readable XML";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null; // in use or protected: not proven to be broken
        }
    }

    /// <summary>All attributes of a project file. What cannot be read is left to XAE, which reports it.</summary>
    private static List<(string Name, string Value)> Attributes(string file)
    {
        var found = new List<(string, string)>();
        try
        {
            using var stream = OpenShared(file);
            using var reader = XmlReader.Create(stream);
            while (reader.Read())
            {
                while (reader.MoveToNextAttribute())
                {
                    found.Add((reader.LocalName, reader.Value));
                }
            }
        }
        catch (Exception e) when (e is XmlException or IOException or UnauthorizedAccessException)
        {
            // The part that was read is still checked.
        }

        return found;
    }

    private static FileStream OpenShared(string file) => new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static string Quote(string path) => $"'{path.Replace("'", "''", StringComparison.Ordinal)}'";
}
