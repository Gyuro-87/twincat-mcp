using System.Diagnostics;
using System.Runtime.InteropServices;
using EnvDTE;
using EnvDTE80;
using Microsoft.Extensions.Logging;
using TCatSysManagerLib;
using TwinCatMcp.Com;
using TwinCatMcp.Safety;
using Process = System.Diagnostics.Process;
using Thread = System.Threading.Thread;

namespace TwinCatMcp.Session;

/// <summary>A PLC project of the open solution. Nested is the node that holds the objects ("Plc1 Project").</summary>
public sealed record PlcProject(string Name, string TwinCatProject, ITcSmTreeItem Nested);

/// <summary>
/// Connection to one XAE. A running instance with the solution is adopted; otherwise XAE is started the way the engineer
/// starts it, so it stays open when this server ends. STA thread only, except <see cref="ProcessId"/>.
/// </summary>
public sealed class XaeSession(Cli cli, ILogger<XaeSession> logger)
{
    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(180);
    private static readonly TimeSpan LoadLimit = TimeSpan.FromSeconds(180);
    private static readonly TimeSpan OtherShellLimit = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan SaveWait = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan QuitLimit = TimeSpan.FromSeconds(15);

    private readonly HashSet<int> _launched = [];
    private DTE2? _dte;
    private readonly CheckedOpening _checked = new();
    private volatile int _processId;
    private volatile string? _backupFile;

    /// <summary>Process to watch for dialogs. Set as soon as a start begins. Any thread.</summary>
    public int? ProcessId => _processId == 0 ? null : _processId;

    public string? ProgId { get; private set; }

    /// <summary>True when this server, or an earlier instance of it, started the XAE; only then may it be closed.</summary>
    public bool Owned => _launched.Contains(_processId) || LaunchedShells.Contains(_processId);

    public bool IsConnected => _dte is not null;

    /// <summary>Cancelled when nobody waits for the running call any more. Long loops check it.</summary>
    public CancellationToken Abandoned { get; private set; }

    public DTE2 Dte => _dte ?? throw new ToolException("Not connected to XAE. Call open_project first.");

    public string? SolutionPath => Dte.Solution.IsOpen ? Dte.Solution.FullName : null;

    /// <summary>Folder of the .sln; of the first project when XAE opened a .tsproj without a solution file.</summary>
    public string SolutionDirectory =>
        Path.GetDirectoryName(SolutionKey)!;

    /// <summary>The same name of the solution in every session; a .tsproj without a solution file counts as itself.</summary>
    public string SolutionKey => SolutionPath is { Length: > 0 } path ? path : TwinCatProjects().First().FullName;

    /// <summary>Old content of a visualization that is being replaced. The gateway names it when it stops waiting. Any thread.</summary>
    public string? BackupFile
    {
        get => _backupFile;
        set => _backupFile = value;
    }

    internal T Run<T>(Func<XaeSession, T> work, CancellationToken abandoned)
    {
        Abandoned = abandoned;
        return work(this);
    }

    public void Reset()
    {
        _dte = null;
        ProgId = null;
        _processId = 0;
        _checked.Clear();
    }

    // ---- connecting

    /// <summary>Connects for a tool that needs an open project: to the bound solution, else to the only XAE that has one open.</summary>
    public void EnsureProject()
    {
        if (cli.Solution is { } bound)
        {
            Open(bound, acceptVersionChange: false);
            return;
        }

        if (_dte is null)
        {
            var open = FindShells().Where(s => s.Solution is not null).ToList();
            if (open.Count != 1)
            {
                throw new ToolException(open.Count == 0
                    ? "No running XAE with an open solution was found. Call open_project with the full path of the .sln."
                    : $"Several XAE instances have a solution open: {List(open)}. Call open_project with one of them.");
            }

            Adopt(open[0]);
        }

        if (!Dte.Solution.IsOpen)
        {
            throw new ToolException("No solution is open in XAE. Call open_project first.");
        }

        RequireFiles(Dte);
    }

    /// <summary>
    /// Refuses a solution with files that make XAE crash, before anything reads its tree. Once for each opening: the user may
    /// open another one in the connected XAE, or close this one and open it again. XAE gives the same project object until the
    /// solution is closed, and a new one after that (PROBES, M20).
    /// </summary>
    public void RequireFiles(DTE2 dte)
    {
        // A .tsproj opened without a solution has no .sln on the disk.
        var paths = File.Exists(dte.Solution.FullName) ? [dte.Solution.FullName]
            : AllProjects(dte).Select(FileOf).OfType<string>().Where(f => SolutionFiles.IsProject(f) && File.Exists(f)).ToList();
        var key = string.Join('|', paths);
        object? project = AllProjects(dte).FirstOrDefault();
        if (_checked.Is(key, project))
        {
            return;
        }

        foreach (var path in paths)
        {
            PlcFiles.Refuse(path, isOpen: true);
        }

        _checked.Set(key, project);
    }

    /// <summary>Without a solution: adopts the only running XAE, or starts an empty one.</summary>
    public void Launch()
    {
        if (cli.Solution is { } bound)
        {
            Open(bound, acceptVersionChange: false);
            return;
        }

        if (_dte is not null)
        {
            _ = _dte.Version; // fails when the process is gone
            return;
        }

        var shells = FindShells();
        switch (shells.Count)
        {
            case 0:
                RefuseUnreachable(null);
                Start(null);
                break;
            case 1:
                Adopt(shells[0]);
                break;
            default:
                throw new ToolException($"Several XAE instances are running: {List(shells)}. Pass solutionPath.");
        }
    }

    public void Open(string path, bool acceptVersionChange)
    {
        path = SolutionFiles.Normalize(path);
        if (cli.Solution is { } bound && !SolutionFiles.SamePath(bound, path))
        {
            throw new ToolException($"This server is bound to {bound} (--solution); {path} is refused.");
        }

        if (_dte is not null && IsOpenIn(_dte, path))
        {
            RequireFiles(_dte);
            return;
        }

        var versions = SolutionFiles.ReadVersions(path);
        var matches = FindShells().Where(s => IsOpenIn(s.Shell.Dte, path)).ToList();
        if (matches.Count > 1)
        {
            throw new ToolException($"The solution is open in several XAE instances: {List(matches)}. Ask the user to close all but one.");
        }

        if (matches.Count == 1)
        {
            Adopt(matches[0]);
            return;
        }

        RefuseUnreachable(path);
        PlcFiles.Refuse(path, isOpen: false);
        var installation = TwinCatInstallation.Read();
        foreach (var version in versions)
        {
            if (VersionGuard.Check(version, installation, acceptVersionChange) is { } refusal)
            {
                throw new ToolException(refusal);
            }
        }

        // Our own instance is reused when it is empty. Any other one keeps what it has open.
        if (_dte is not null && Owned && !_dte.Solution.IsOpen && SolutionFiles.IsSolution(path))
        {
            _dte.Solution.Open(path);
            WaitUntilLoaded();
            return;
        }

        Start(path);
    }

    private void Adopt(FoundShell found)
    {
        if (found.Solution is not null)
        {
            RequireFiles(found.Shell.Dte);
        }

        _dte = found.Shell.Dte;
        ProgId = found.Shell.ProgId;
        _processId = found.Shell.ProcessId;
        logger.LogInformation("Adopted {ProgId} pid {Pid}", ProgId, _processId);
        if (found.Solution is not null)
        {
            WaitUntilLoaded();
        }
    }

    private void Start(string? path)
    {
        if (cli.NoLaunch)
        {
            throw new ToolException("No running XAE can be used and starting one is disabled (--no-launch). Ask the user to open the solution.");
        }

        var registrations = ComRegistration.FindShells();
        var progId = cli.ProgId ?? ProgIds.SelectDefault(registrations)
            ?? throw new ToolException("No TwinCAT XAE Shell is installed. For XAE in Visual Studio set --progid.");
        var executable = registrations.FirstOrDefault(r => r.ProgId.Equals(progId, StringComparison.OrdinalIgnoreCase))?.Executable
            ?? throw new ToolException($"{progId} is not usable on this PC. Run twincat-mcp --detect.");

        var processId = path is null ? DesktopLauncher.Start(executable) : DesktopLauncher.Start(executable, path);
        Reset();
        _processId = processId;
        _launched.Add(processId);
        LaunchedShells.Add(processId);
        logger.LogInformation("Started {Executable} pid {Pid}", executable, processId);
        using var process = FindProcess(processId);
        ConnectTo(process);
        if (path is not null)
        {
            WaitUntilLoaded();
        }
    }

    private static Process FindProcess(int processId)
    {
        try
        {
            return Process.GetProcessById(processId);
        }
        catch (ArgumentException e)
        {
            throw new ToolException("XAE ended right after its start.", e);
        }
    }

    private void ConnectTo(Process process)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            if (process.HasExited)
            {
                Reset();
                throw new ToolException($"XAE ended during its start.");
            }

            if (RunningObjectTable.FindShells().FirstOrDefault(s => s.ProcessId == process.Id) is { } shell)
            {
                _dte = shell.Dte;
                ProgId = shell.ProgId;
                return;
            }

            if (watch.Elapsed > StartLimit)
            {
                throw new ToolException($"XAE (pid {process.Id}) was started, but did not become reachable within {StartLimit.TotalSeconds} s.");
            }

            Thread.Sleep(250);
        }
    }

    /// <summary>Solution loading is asynchronous: wait until every TwinCAT project and its PLC projects answer.</summary>
    private void WaitUntilLoaded()
    {
        var watch = Stopwatch.StartNew();
        while (!IsLoaded())
        {
            if (watch.Elapsed > LoadLimit)
            {
                throw new ToolException(
                    $"The solution has no loaded TwinCAT project after {LoadLimit.TotalSeconds} s. Ask the user to check XAE, then call get_project_info.");
            }

            Thread.Sleep(300);
        }
    }

    private bool IsLoaded()
    {
        try
        {
            if (!Dte.Solution.IsOpen)
            {
                return false;
            }

            var projects = TwinCatProjects().ToList();
            return projects.Count > 0
                && projects.All(p => Children(SysManagerOf(p).LookupTreeItem("TIPC")).All(c => c is not ITcProjectRoot root || root.NestedProject is not null));
        }
        catch (Exception e) when (e is (COMException or NullReferenceException or InvalidCastException) && !XaeGateway.IsGone(e))
        {
            return false;
        }
    }

    // ---- running instances

    private sealed record FoundShell(RunningShell Shell, string? Solution);

    private List<FoundShell> FindShells()
    {
        var found = new List<FoundShell>();
        var retry = MessageFilter.RetryTimeout;
        MessageFilter.RetryTimeout = OtherShellLimit; // an unrelated busy instance must not use up the whole call
        try
        {
            foreach (var shell in RunningObjectTable.FindShells())
            {
                if (cli.ProgId is { } wanted ? !shell.ProgId.Equals(wanted, StringComparison.OrdinalIgnoreCase) : !ProgIds.IsTcXaeShell(shell.ProgId))
                {
                    continue;
                }

                try
                {
                    found.Add(new FoundShell(shell, shell.Dte.Solution.IsOpen ? shell.Dte.Solution.FullName : null));
                }
                catch (COMException e)
                {
                    logger.LogWarning("XAE pid {Pid} does not answer: {Message}", shell.ProcessId, e.Message);
                }
            }
        }
        finally
        {
            MessageFilter.RetryTimeout = retry;
        }

        return found;
    }

    /// <summary>A shell that does not answer may have the same solution open. Two editors on the same files would lose changes.</summary>
    private void RefuseUnreachable(string? path)
    {
        var reachable = FindShells().Select(s => s.Shell.ProcessId).ToHashSet();
        foreach (var process in Process.GetProcessesByName("TcXaeShell"))
        {
            using (process)
            {
                var title = process.MainWindowTitle;
                var mayHaveIt = path is null || title.Length == 0 || title.Contains(Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase);
                if (mayHaveIt && !reachable.Contains(process.Id))
                {
                    var dialog = DialogProbe.Find(process.Id) is { } d ? $" Open dialog: {d}." : "";
                    throw new ToolException(
                        $"TcXaeShell pid {process.Id} ('{title}') is running but does not answer. It is starting, shows a dialog, "
                        + $"or runs with other rights than this server (as administrator or not).{dialog}");
                }
            }
        }
    }

    private static string List(IEnumerable<FoundShell> shells) =>
        string.Join("; ", shells.Select(s => $"pid {s.Shell.ProcessId} {s.Solution ?? "(no solution)"}"));

    private static bool IsOpenIn(DTE2 dte, string path) => dte.Solution.IsOpen
        && (SolutionFiles.SamePath(dte.Solution.FullName, path)
            || (SolutionFiles.IsProject(path) && AllProjects(dte).Any(p => SolutionFiles.SamePath(FileOf(p), path))));

    // ---- creating and saving

    /// <summary>New solution with one TwinCAT project and one PLC project from the standard templates of XAE.</summary>
    public void Create(string directory, string name, string plcName)
    {
        var folder = Path.Combine(directory, name);
        var solution = Path.Combine(folder, name + ".sln");
        if (cli.Solution is { } bound && !SolutionFiles.SamePath(bound, solution))
        {
            throw new ToolException($"This server is bound to {bound} (--solution); {solution} is refused.");
        }

        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
        {
            throw new ToolException($"{folder} already exists and is not empty. Nothing was created.");
        }

        var template = Path.Combine(
            TwinCatInstallation.Read().InstallDir ?? throw new ToolException("TwinCAT is not installed on this PC."),
            "Components", "Base", "PrjTemplate", "TwinCAT Project.tsproj");
        if (!File.Exists(template))
        {
            throw new ToolException($"The project template of TwinCAT is missing: {template}");
        }

        // An XAE that has a solution open keeps it.
        if (_dte is null || !Owned || _dte.Solution.IsOpen)
        {
            RefuseUnreachable(null);
            Start(null);
        }

        Directory.CreateDirectory(folder);
        Dte.Solution.Create(folder, name);
        Dte.Solution.AddFromTemplate(template, Path.Combine(folder, name), name);
        Dte.Solution.SaveAs(solution);
        WaitUntilLoaded();
        SysManagerOf(TwinCatProjects().First()).LookupTreeItem("TIPC").CreateChild(plcName, 0, "", "Standard PLC Template");
        WaitUntilLoaded();
        SaveAll();
        Dte.Solution.SaveAs(solution);
    }

    /// <summary>
    /// Saves every document and project. Project.Save is needed for the .plcproj entry after creating, renaming or deleting.
    /// </summary>
    public void SaveAll()
    {
        WaitForFiles(SaveWait, "XAE has unsaved changes now. Ask the user to close that program, then use save_project.");
        foreach (var project in TwinCatProjects().ToList())
        {
            project.Save();
        }

        if (UnsavedItems().Count > 0)
        {
            Dte.ExecuteCommand("File.SaveAll");
        }
    }

    /// <summary>Refuses when another program keeps a file of the solution open, because XAE cannot save then.</summary>
    public void WaitForFiles(TimeSpan limit, string advice)
    {
        if (PlcFiles.WaitUntilFree(SolutionKey, limit) is { } file)
        {
            throw new ToolException($"Another program has {file} open, so XAE cannot save safely. {advice}");
        }
    }

    // ---- closing

    public IReadOnlyList<string> UnsavedItems()
    {
        var unsaved = Dte.Documents.Cast<Document>().Where(d => !d.Saved).Select(d => d.Name).ToList();
        unsaved.AddRange(TwinCatProjects().Where(p => !p.Saved).Select(p => p.Name));
        return unsaved;
    }

    /// <param name="save">True saves everything, false discards it, null refuses when something is unsaved.</param>
    /// <param name="quit">Also ends XAE.</param>
    /// <returns>The process id of an XAE that was still running QuitLimit after it was told to end, otherwise null.</returns>
    public int? Close(bool? save, bool quit)
    {
        var dte = Dte;
        if (!Owned)
        {
            throw new ToolException("This XAE was started by the user or by another server that is still running, so this server never closes it or its solution. Ask the user to do it.");
        }

        if (dte.Solution.IsOpen)
        {
            var unsaved = UnsavedItems();
            if (unsaved.Count > 0 && save is null)
            {
                throw new ToolException($"Unsaved changes: {string.Join(", ", unsaved)}. Pass save=true to save or save=false to discard them.");
            }

            if (save == true)
            {
                SaveAll();
            }

            dte.Solution.Close(false);
        }

        if (!quit)
        {
            return null;
        }

        // Quit returns before the process has ended, and such an XAE does not answer the next open_project.
        // The connection is dropped only after that, so that a dialog at the end is still noticed.
        var processId = _processId;
        using var process = OpenProcess(processId);
        dte.Quit();
        var ended = HasEnded(process, QuitLimit);
        if (ended)
        {
            LaunchedShells.Remove(processId);
        }

        Reset();
        return ended ? null : processId;
    }

    private static Process? OpenProcess(int processId)
    {
        try
        {
            return Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    internal static bool HasEnded(Process? process, TimeSpan limit) => process is null || process.WaitForExit((int)limit.TotalMilliseconds);

    // ---- projects

    public IEnumerable<Project> TwinCatProjects() => AllProjects(Dte).Where(p => p.Object is ITcSysManager);

    public static ITcSysManager12 SysManagerOf(Project project) => project.Object as ITcSysManager12
        ?? throw new ToolException($"The Automation Interface of project {project.Name} is too old; TwinCAT 3.1.4024 or newer is needed.");

    public IReadOnlyList<PlcProject> PlcProjects() => TwinCatProjects().SelectMany(PlcProjectsOf).ToList();

    public static IEnumerable<PlcProject> PlcProjectsOf(Project project)
    {
        foreach (var child in Children(SysManagerOf(project).LookupTreeItem("TIPC")))
        {
            if (child is ITcProjectRoot { NestedProject: { } nested })
            {
                yield return new PlcProject(child.Name, project.Name, nested);
            }
        }
    }

    public static IEnumerable<ITcSmTreeItem> Children(ITcSmTreeItem item)
    {
        var count = item.ChildCount;
        for (var i = 1; i <= count; i++)
        {
            yield return item.Child[i];
        }
    }

    private static string? FileOf(Project project)
    {
        try
        {
            return project.FullName;
        }
        catch (Exception e) when (e is NotImplementedException or COMException or ArgumentException)
        {
            return null; // solution folders and unloaded projects have no file
        }
    }

    private static IEnumerable<Project> AllProjects(DTE2 dte)
    {
        var stack = new Stack<Project>(dte.Solution.Projects.Cast<Project?>().OfType<Project>().Reverse());
        while (stack.Count > 0)
        {
            var project = stack.Pop();
            yield return project;
            if (project.Kind != ProjectKinds.vsProjectKindSolutionFolder || project.ProjectItems is null)
            {
                continue;
            }

            foreach (ProjectItem item in project.ProjectItems)
            {
                if (item.SubProject is { } sub)
                {
                    stack.Push(sub);
                }
            }
        }
    }
}
