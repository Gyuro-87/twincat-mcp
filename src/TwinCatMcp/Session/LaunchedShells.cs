using System.Diagnostics;
using System.Globalization;

namespace TwinCatMcp.Session;

/// <summary>
/// XAE instances that a server started, kept over a restart of the server (pilot 0.6.6): after a reconnect of the client,
/// shutdown_xae may still close the XAE it started. %LOCALAPPDATA%\twincat-mcp\launched.txt holds one line per instance:
/// process id and start time of the XAE, then of the server that started it. A reused process id never counts, and an XAE
/// counts only once its server has ended: a second server that runs at the same time never closes it.
/// </summary>
public static class LaunchedShells
{
    private static readonly Lock Gate = new();

    /// <summary>For tests; null means the default folder.</summary>
    internal static string? FolderOverride { get; set; }

    public static string File => Path.Combine(
        FolderOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "twincat-mcp"), "launched.txt");

    /// <summary>Notes a process started by this server. Entries of ended processes are dropped. Never throws.</summary>
    public static void Add(int processId)
    {
        if (StartOf(processId) is not { } start || StartOf(Environment.ProcessId) is not { } server)
        {
            return;
        }

        Change(entries => entries.Add(new(processId, start, Environment.ProcessId, server)));
    }

    /// <summary>True when a server that has ended since started this running process.</summary>
    public static bool Contains(int processId) =>
        processId != 0 && StartOf(processId) is { } start
        && Read().Any(e => e.Id == processId && e.Start == start && StartOf(e.Server) != e.ServerStart);

    /// <summary>Removes the entry of a process that was closed. Never throws.</summary>
    public static void Remove(int processId) => Change(entries => entries.RemoveWhere(e => e.Id == processId));

    internal sealed record Entry(int Id, long Start, int Server, long ServerStart);

    internal static HashSet<Entry> Read()
    {
        try
        {
            lock (Gate)
            {
                return System.IO.File.Exists(File) ? Parse(System.IO.File.ReadAllLines(File)) : [];
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    internal static HashSet<Entry> Parse(IEnumerable<string> lines)
    {
        var entries = new HashSet<Entry>();
        foreach (var line in lines)
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 4 && int.TryParse(parts[0], CultureInfo.InvariantCulture, out var id) && long.TryParse(parts[1], CultureInfo.InvariantCulture, out var start)
                && int.TryParse(parts[2], CultureInfo.InvariantCulture, out var server) && long.TryParse(parts[3], CultureInfo.InvariantCulture, out var serverStart))
            {
                entries.Add(new(id, start, server, serverStart));
            }
        }

        return entries;
    }

    private static void Change(Action<HashSet<Entry>> change)
    {
        try
        {
            lock (Gate)
            {
                var entries = Read();
                change(entries);
                entries.RemoveWhere(e => StartOf(e.Id) != e.Start);
                Directory.CreateDirectory(Path.GetDirectoryName(File)!);
                System.IO.File.WriteAllLines(File, entries.Select(e => string.Create(CultureInfo.InvariantCulture, $"{e.Id} {e.Start} {e.Server} {e.ServerStart}")));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Only the convenience of a later shutdown_xae is lost.
        }
    }

    /// <summary>Start time of a running process in UTC ticks, or null when it does not run or cannot be read.</summary>
    internal static long? StartOf(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.HasExited ? null : process.StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
