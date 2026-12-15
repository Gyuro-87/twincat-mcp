using System.ComponentModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using EnvDTE;
using ModelContextProtocol.Server;
using TCatSysManagerLib;
using TwinCatMcp.Com;
using TwinCatMcp.Plc;
using TwinCatMcp.Safety;
using TwinCatMcp.Session;
using Process = System.Diagnostics.Process;

namespace TwinCatMcp.Tools;

[McpServerToolType]
public sealed class ProjectTools(XaeGateway gateway, XaeSession session, ChangeRunner runner, ChangeGuard guard, Cli cli)
{
    /// <summary>For every tool that may have to start XAE and load a solution first.</summary>
    internal static readonly TimeSpan ConnectTimeout = TimeSpan.FromMinutes(6);

    private static readonly TimeSpan StatusTimeout = TimeSpan.FromSeconds(5);

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [McpServerTool(Name = "launch_xae", Destructive = false, OpenWorld = false)]
    [Description("Connect to the running XAE that has the solution open, or start XAE. Without solutionPath: the only running one, or an empty one.")]
    public Task<string> LaunchXae(
        [Description("Full path of the .sln or .tsproj.")] string? solutionPath = null,
        CancellationToken cancellationToken = default)
        => gateway.CallAsync("launch_xae", s =>
        {
            if (string.IsNullOrWhiteSpace(solutionPath))
            {
                s.Launch();
            }
            else
            {
                s.Open(solutionPath, acceptVersionChange: false);
            }

            return Serialize(Connection(s));
        }, cancellationToken, ConnectTimeout);

    [McpServerTool(Name = "shutdown_xae", Destructive = true, OpenWorld = false)]
    [Description("Close an XAE that this server started. Refused for one started by the user, and for unsaved changes unless save is given.")]
    public Task<string> ShutdownXae(
        [Description("true: save all changes, false: discard them.")] bool? save = null,
        CancellationToken cancellationToken = default)
        => gateway.CallAsync("shutdown_xae", s =>
        {
            s.Close(save, quit: true);
            return "XAE was closed.";
        }, cancellationToken);

    [McpServerTool(Name = "get_xae_status", ReadOnly = true, OpenWorld = false)]
    [Description("Connection, open solution, login state, unsaved items, pending call and open dialog. Works while XAE is blocked.")]
    public async Task<string> GetXaeStatus(CancellationToken cancellationToken = default)
    {
        var pending = gateway.Pending;
        object? connection = null;
        string? problem = null;
        if (pending is null && session.ProcessId is not null)
        {
            try
            {
                connection = await gateway.CallAsync(
                    "get_xae_status", s => s.IsConnected ? Connection(s) : null, cancellationToken, StatusTimeout).ConfigureAwait(false);
            }
            catch (ToolException e)
            {
                problem = e.Message;
            }
        }

        return Serialize(new
        {
            Server = $"{ServerInfo.Name} {ServerInfo.Version}",
            BoundTo = cli.Solution,
            Connected = connection is not null,
            Connection = connection,
            ProcessId = connection is null ? session.ProcessId : null,
            Problem = problem,
            PendingCall = pending is null ? null : new { pending.Tool, pending.Seconds },
            OpenDialog = session.ProcessId is { } processId ? DialogProbe.Find(processId)?.ToString() : null,
            RunningShells = RunningShells(),
        });
    }

    [McpServerTool(Name = "open_project", Destructive = false, OpenWorld = false)]
    [Description("Open a .sln or .tsproj, or connect to the XAE that already has it open. Refuses a project of another TwinCAT version.")]
    public Task<string> OpenProject(
        [Description("Full path of the .sln or .tsproj.")] string solutionPath,
        [Description("Open a project saved with an older TwinCAT version. Only after the user has agreed.")] bool acceptVersionChange = false,
        CancellationToken cancellationToken = default)
        => gateway.CallAsync("open_project", s =>
        {
            s.Open(solutionPath, acceptVersionChange);
            return Serialize(new { Connection = Connection(s), Project = Project(s) });
        }, cancellationToken, ConnectTimeout);

    [McpServerTool(Name = "create_project", Destructive = false, OpenWorld = false)]
    [Description("Create a solution with one TwinCAT and one PLC project in directory/name. The directory must be in a git work tree.")]
    public Task<string> CreateProject(
        [Description("Full path of an existing folder under git.")] string directory,
        [Description("Name of the solution and of the TwinCAT project.")] string name,
        [Description("Name of the PLC project.")] string plcName = "Plc1",
        CancellationToken cancellationToken = default)
    {
        Declarations.CheckName(name);
        Declarations.CheckName(plcName);
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
        {
            throw new ToolException($"'{directory}' is not the full path of an existing folder.");
        }

        var note = guard.CheckGit(directory);
        return gateway.CallAsync("create_project", s =>
        {
            s.Create(Path.GetFullPath(directory), name, plcName);
            return (note is null ? "" : $"Note: {note}\n") + Serialize(new { Connection = Connection(s), Project = Project(s) });
        }, cancellationToken, ConnectTimeout, changes: true);
    }

    [McpServerTool(Name = "save_project", Destructive = false, OpenWorld = false)]
    [Description("Save everything in XAE, including unsaved edits of the user. The tools that change code save by themselves.")]
    public Task<string> SaveProject(CancellationToken cancellationToken = default)
        => runner.RunAsync("save_project", w => w.SaveProject(), cancellationToken);

    [McpServerTool(Name = "close_project", Destructive = true, OpenWorld = false)]
    [Description("Close the solution in an XAE that this server started. Refused for unsaved changes unless save is given.")]
    public Task<string> CloseProject(
        [Description("true: save all changes, false: discard them.")] bool? save = null,
        CancellationToken cancellationToken = default)
        => gateway.CallAsync("close_project", s =>
        {
            s.Close(save, quit: false);
            return "The solution was closed. XAE is still running.";
        }, cancellationToken);

    [McpServerTool(Name = "get_project_info", ReadOnly = true, OpenWorld = false)]
    [Description("TwinCAT version of the project and of XAE, pinned or not, target, PLC projects with libraries, and git state.")]
    public Task<string> GetProjectInfo(CancellationToken cancellationToken = default)
        => gateway.CallAsync("get_project_info", s =>
        {
            s.EnsureProject();
            return Serialize(Project(s));
        }, cancellationToken, ConnectTimeout);

    [McpServerTool(Name = "list_project_libraries", ReadOnly = true, OpenWorld = false)]
    [Description("Library references of the PLC projects with placeholder, requested and resolved version, and company.")]
    public Task<string> ListProjectLibraries(CancellationToken cancellationToken = default)
        => gateway.CallAsync("list_project_libraries", s =>
        {
            s.EnsureProject();
            return Serialize(s.PlcProjects().Select(p => new { PlcProject = p.Name, Libraries = Libraries(p) }));
        }, cancellationToken, ConnectTimeout);

    internal static string Serialize(object value) => JsonSerializer.Serialize(value, Json);

    private static object Connection(XaeSession s)
    {
        var solution = s.SolutionPath;
        var unsaved = solution is null ? [] : s.UnsavedItems();
        return new
        {
            s.ProcessId,
            s.ProgId,
            StartedByServer = s.Owned,
            Solution = solution ?? "(none)",
            LoggedIn = solution is null ? null : LoggedIn(s),
            Unsaved = unsaved.Count > 0 ? unsaved : null,
        };
    }

    /// <summary>Names of the PLC projects XAE is logged in to. Reading this has no effect on the PLC.</summary>
    private static IReadOnlyList<string> LoggedIn(XaeSession s) =>
        s.PlcProjects().Where(p => p.Nested is ITcPlcOnline { IsLoggedIn: true }).Select(p => p.Name).ToList();

    private static object Project(XaeSession s)
    {
        var installation = TwinCatInstallation.Read();
        var projects = s.TwinCatProjects().Select(p => TwinCatProject(p, installation)).ToList();
        var git = GitState.Read(s.SolutionDirectory);
        return new
        {
            Solution = s.SolutionPath,
            InstalledTwinCat = installation.Version,
            TwinCatProjects = projects,
            Git = git.Error is { } error ? new { State = error, ChangedFiles = (int?)null }
                : git.WorkTree is null ? new { State = "not under git", ChangedFiles = (int?)null }
                : new { State = git.WorkTree, ChangedFiles = (int?)git.ChangedFiles },
        };
    }

    private static object TwinCatProject(Project project, TwinCatInstallation installation)
    {
        var version = SolutionFiles.ReadVersion(project.FullName);
        return new
        {
            project.Name,
            File = project.FullName,
            TwinCatVersion = version.Version,
            version.Pinned,
            VersionWarning = VersionGuard.Check(version, installation, acceptVersionChange: false) is null
                ? null
                : "The project was saved with another TwinCAT version than the installed one. Saving may rewrite it.",
            TargetNetId = XaeSession.SysManagerOf(project).GetTargetNetId(),
            PlcProjects = XaeSession.PlcProjectsOf(project).Select(p => new { p.Name, Libraries = Libraries(p).Select(l => l.ToString()) }).ToList(),
        };
    }

    private sealed record Library(string? Placeholder, string? Requested, string? Resolved)
    {
        public override string ToString() => Requested is null || Requested == Resolved ? Resolved ?? "unresolved" : $"{Requested} -> {Resolved ?? "unresolved"}";
    }

    private static List<Library> Libraries(PlcProject project)
    {
        var node = XaeSession.Children(project.Nested).FirstOrDefault(c => c.ItemType == PlcKinds.References);
        if (node is not ITcPlcLibraryManager manager)
        {
            return [];
        }

        var libraries = new List<Library>();
        foreach (ITcPlcLibRef reference in manager.References)
        {
            libraries.Add(reference switch
            {
                ITcPlcPlaceholderRef placeholder => new Library(
                    placeholder.PlaceholderName,
                    (placeholder as ITcPlcPlaceholderRef2)?.DefaultResolution?.DisplayName,
                    placeholder.EffectiveResolution?.DisplayName),
                ITcPlcLibrary library => new Library(null, null, library.DisplayName),
                _ => new Library(null, reference.Name, null),
            });
        }

        return libraries;
    }

    private static List<object> RunningShells()
    {
        var shells = new List<object>();
        foreach (var process in Process.GetProcessesByName("TcXaeShell"))
        {
            using (process)
            {
                shells.Add(new { ProcessId = process.Id, Window = process.MainWindowTitle });
            }
        }

        return shells;
    }
}
