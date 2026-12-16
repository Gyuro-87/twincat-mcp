using System.Globalization;
using System.Text;

namespace TwinCatMcp.Session;

/// <summary>
/// The old file of a visualization while it is replaced, outside of the project folder. A text file next to it names the
/// full paths of the solution, the .plcproj and the .TcVIS, and the object. It is deleted only when the new content is proven to be saved; nothing else deletes it.
/// </summary>
public sealed class VisuBackup
{
    private const string SolutionKey = "Solution: ";
    private const string ObjectKey = "Object: ";
    private const string PlcProjectKey = "PlcProject: ";
    private const string FileKey = "File: ";
    private const string TimeKey = "Saved: ";
    private const string ReportedKey = "Reported: ";

    private VisuBackup(string file, string solution, string path, string projectFile, string time, bool reported) =>
        (File, Solution, ObjectPath, ProjectFile, Time, Reported) = (file, solution, path, projectFile, time, reported);

    public static string DefaultFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "twincat-mcp", "backup");

    /// <summary>Full path of the .TcVIS.</summary>
    public string File { get; }
    public string Solution { get; }
    public string ObjectPath { get; }

    /// <summary>The .TcVIS of the project that the backup was made from.</summary>
    public string ProjectFile { get; }
    public string Time { get; }
    public bool Reported { get; }

    private string Note => NoteOf(File);

    public string Describe() =>
        $"a change of {ObjectPath} at {Time} did not finish. Its old content is still in {File}. Compare it with the project; the user decides whether to use or delete it.";

    /// <summary>Writes and flushes the copy. An error here is thrown before anything in the project was touched.</summary>
    public static VisuBackup Create(string solution, string path, string projectFile, byte[] content, string? folder = null)
    {
        folder ??= DefaultFolder;
        try
        {
            Directory.CreateDirectory(folder);
            var name = path[(path.LastIndexOf('/') + 1)..];
            for (var now = DateTime.Now; ; now = now.AddMilliseconds(1))
            {
                var file = Path.Combine(folder, $"{now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)}_{name}.TcVIS");
                if (System.IO.File.Exists(file))
                {
                    continue;
                }

                var time = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                {
                    stream.Write(content);
                    stream.Flush(flushToDisk: true);
                }

                System.IO.File.WriteAllText(NoteOf(file), $"{SolutionKey}{solution}\n{PlcProjectKey}{PlcFiles.PlcProjectOf(projectFile)}\n{FileKey}{projectFile}\n{ObjectKey}{path}\n{TimeKey}{time}\n", new UTF8Encoding(false));
                return new VisuBackup(file, solution, path, projectFile, time, reported: false);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ToolException($"The old content of {path} cannot be kept in {folder}: {e.Message} Nothing was changed.", e);
        }
    }

    /// <summary>Backups of this solution that were left behind and not reported yet, the oldest first.</summary>
    public static IReadOnlyList<VisuBackup> Left(string solution, string? folder = null) =>
        All(folder).Where(b => !b.Reported && SolutionFiles.SamePath(b.Solution, solution)).ToList();

    /// <summary>All backups, the oldest first.</summary>
    internal static IReadOnlyList<VisuBackup> All(string? folder)
    {
        folder ??= DefaultFolder;
        try
        {
            return !Directory.Exists(folder) ? [] : Directory.EnumerateFiles(folder, "*.TcVIS").Order(StringComparer.Ordinal)
                .Select(Read).OfType<VisuBackup>()
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return []; // the folder must not stop other changes
        }
    }

    /// <summary>The next change tools do not mention it again, also after a restart of the server.</summary>
    public void MarkReported() => Quietly(() =>
        System.IO.File.AppendAllText(Note, $"{ReportedKey}{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}\n"));

    /// <summary>Only after the new content was saved, read back and compared. What cannot be deleted is reported later.</summary>
    public void Delete() => Quietly(() =>
    {
        System.IO.File.Delete(File);
        System.IO.File.Delete(Note);
    });

    private static VisuBackup? Read(string file)
    {
        if (!System.IO.File.Exists(NoteOf(file)))
        {
            return null;
        }

        var lines = System.IO.File.ReadAllLines(NoteOf(file));
        return new VisuBackup(file, Value(SolutionKey), Value(ObjectKey), Value(FileKey), Value(TimeKey), lines.Any(l => l.StartsWith(ReportedKey, StringComparison.Ordinal)));

        string Value(string key) => lines.FirstOrDefault(l => l.StartsWith(key, StringComparison.Ordinal))?[key.Length..] ?? "";
    }

    private static string NoteOf(string file) => Path.ChangeExtension(file, ".txt");

    private static void Quietly(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The result of the change itself matters more.
        }
    }
}
