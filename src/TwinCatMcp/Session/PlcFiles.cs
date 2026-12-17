using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace TwinCatMcp.Session;

/// <summary>A file that the .plcproj lists and XAE cannot load.</summary>
public sealed record BrokenFile(string File, string Reason);

/// <summary>
/// Remembers which opening of a solution was checked. XAE gives the same project object until the solution is closed and a new
/// one after that, also when the same solution is opened again (PROBES, M20).
/// </summary>
public sealed class CheckedOpening
{
    private string? _paths;
    private object? _project;

    public bool Is(string paths, object? project) => paths == _paths && ReferenceEquals(project, _project);

    public void Set(string paths, object? project) => (_paths, _project) = (paths, project);

    public void Clear() => (_paths, _project) = (null, null);
}

/// <summary>
/// Checks the files of a solution on disk. XAE crashes with an access violation when it reads the tree of a PLC project with
/// an object that is missing, empty or cut (PROBES, M19), so this runs before XAE opens the solution or is adopted.
/// </summary>
public static class PlcFiles
{
    /// <summary>Each kind was proven to crash XAE. A .tmc is listed too, but may be missing: XAE makes it again.</summary>
    private static readonly string[] Checked = [".TcVIS", ".TcPOU", ".TcGVL", ".TcDUT", ".TcIO", ".TcTTO", ".TcGTLO", ".TcVMO"];
    private const string Missing = "missing";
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
                text.Append($"Backup from a change at {backup.Time} that did not finish: {backup.File}\n"
                    + $"  Either copy it back (PowerShell): Copy-Item -LiteralPath {Quote(backup.File)} -Destination {Quote(file)}\n"
                    + "  or restore the file from git. The backup can be older than the last commit: compare both, the user decides.\n");
            }
            else if (reason != Missing)
            {
                text.Append("No backup. Restore it from git.\n");
            }
            else if (RenamedTo(file) is { } renamed)
            {
                text.Append($"A rename was cut off: {renamed} still has the old name inside, and no other file uses the new name.\n"
                    + $"  Give it its old name back (PowerShell): Rename-Item -LiteralPath {Quote(renamed)} -NewName {Quote(Path.GetFileName(file))}\n");
            }
            else
            {
                text.Append("No backup. Restore the whole PLC project from git, because a change that was cut off can have touched several files: "
                    + $"git -C \"{Path.GetDirectoryName(PlcProjectOf(file)) ?? Path.GetDirectoryName(file)}\" checkout HEAD -- .\n"
                    + "  WARNING: this loses all work in that folder that is not committed. Show the user 'git status' first.\n");
            }
        }

        throw new ToolException(text
            .Append(isOpen ? "The solution is open in XAE: first ask the user to close XAE without saving. " : "")
            .Append("Ask the user before a file is replaced, then retry.").ToString());
    }

    /// <summary>
    /// The file that a missing object has after a rename that was cut off before anything was saved: not listed, of the same type,
    /// with the old name inside. Null when another file already uses the new name: renaming it back would leave build errors (PROBES, R1b).
    /// </summary>
    public static string? RenamedTo(string missing)
    {
        if (PlcProjectOf(missing) is not { } project)
        {
            return null;
        }

        var listed = Files(project).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = Directory.EnumerateFiles(Path.GetDirectoryName(project)!, "*", SearchOption.AllDirectories)
            .Where(f => Checked.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)).ToList();
        var name = Path.GetFileNameWithoutExtension(missing);
        var found = files.Where(f => !listed.Contains(f) && Path.GetExtension(f).Equals(Path.GetExtension(missing), StringComparison.OrdinalIgnoreCase)
            && name.Equals(ObjectName(f), StringComparison.OrdinalIgnoreCase)).ToList();
        if (found.Count != 1)
        {
            return null;
        }

        var word = new Regex($@"(?<!\w){Regex.Escape(Path.GetFileNameWithoutExtension(found[0]))}(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return files.Any(f => Text(f) is not { } text || word.IsMatch(text)) ? null : found[0];
    }

    /// <summary>Objects of all PLC projects whose file is missing, empty or not readable XML.</summary>
    public static IReadOnlyList<BrokenFile> Broken(string path) => PlcProjects(path)
        .SelectMany(Files)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Select(f => (File: f, Reason: Problem(f)))
        .Where(f => f.Reason is not null)
        .Select(f => new BrokenFile(f.File, f.Reason!))
        .ToList();

    /// <summary>
    /// Waits until no program has a file open that XAE may write. XAE does not wait itself: with an object it opens "Save File As",
    /// with a .plcproj it ends, also when the other program only reads (PROBES, M21).
    /// </summary>
    /// <returns>A file that was still open at the end, otherwise null.</returns>
    public static string? WaitUntilFree(string path, TimeSpan limit)
    {
        var files = SolutionFiles.Projects(path).Append(path).Concat(PlcProjects(path).SelectMany(p => Files(p).Prepend(p)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var waited = Stopwatch.StartNew();
        while (true)
        {
            files = files.Where(IsOpen).ToList();
            if (files.Count == 0 || waited.Elapsed > limit)
            {
                return files.FirstOrDefault();
            }

            Thread.Sleep(50);
        }
    }

    private static bool IsOpen(string file)
    {
        const int SharingViolation = unchecked((int)0x80070020);
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (IOException e)
        {
            return e.HResult == SharingViolation;
        }
        catch (UnauthorizedAccessException)
        {
            return false; // protected, but not in use
        }
    }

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

    /// <summary>Name of the object in a file, such as &lt;GVL Name="..."&gt; below the root.</summary>
    private static string? ObjectName(string file)
    {
        try
        {
            using var stream = OpenShared(file);
            using var reader = XmlReader.Create(stream, Lenient);
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.Depth == 1)
                {
                    return reader.GetAttribute("Name");
                }
            }
        }
        catch (Exception e) when (e is XmlException or IOException or UnauthorizedAccessException)
        {
            // Not a file that can be given back its name.
        }

        return null;
    }

    private static string? Text(string file)
    {
        try
        {
            using var reader = new StreamReader(OpenShared(file));
            return reader.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? Problem(string file)
    {
        try
        {
            if (!File.Exists(file))
            {
                return Missing;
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
