using System.ComponentModel;
using ModelContextProtocol.Server;
using TwinCatMcp.Plc;
using TwinCatMcp.Session;

namespace TwinCatMcp.Tools;

[McpServerToolType]
public sealed class TaskTools(XaeGateway gateway, ChangeRunner runner)
{
    [McpServerTool(Name = "list_tasks", ReadOnly = true, OpenWorld = false)]
    [Description("Tasks with cycle time, priority, AMS port and auto start, and the programs each PLC project calls in them, in call order.")]
    public Task<string> ListTasks(CancellationToken cancellationToken = default)
        => gateway.CallAsync("list_tasks", s =>
        {
            s.EnsureProject();
            return ProjectTools.Serialize(Tasks.List(s).Select(Describe).Concat(Tasks.Unlinked(s).Select(c => (object)new
            {
                Problem = "This PLC task has no system task and a build fails. Its cycle time or priority in the .TcTTO file fits no task: give the system task these values with configure_task and reopen the solution, or link it in XAE.",
                c.PlcProject,
                c.Reference,
                c.Programs,
            })));
        }, cancellationToken, ProjectTools.ConnectTimeout);

    [McpServerTool(Name = "configure_task", Destructive = true, OpenWorld = false)]
    [Description("Create a task or change its cycle time and priority, and add or remove program calls; saves. Takes effect on the target only after activation.")]
    public Task<string> ConfigureTask(
        [Description("Task name, e.g. PlcTask.")] string task,
        [Description("Create a new task with this name.")] bool create = false,
        [Description("IEC time literal, e.g. T#10MS; a multiple of the base time.")] string? cycleTime = null,
        [Description("Priority; no other task may have it.")] int? priority = null,
        [Description("Programs to call, e.g. [\"PRG_Slow\"].")] string[]? addPrograms = null,
        [Description("Insert the added calls before this program; default: last.")] string? before = null,
        [Description("Programs to stop calling.")] string[]? removePrograms = null,
        [Description("PLC project of the programs; needed only when the solution has several.")] string? plcProject = null,
        [Description("Only check and list the changes.")] bool dryRun = false,
        CancellationToken cancellationToken = default)
    {
        var change = new TaskChange(
            create, cycleTime is null ? null : Tasks.ParseTime(cycleTime), priority, addPrograms ?? [], before, removePrograms ?? []);
        return runner.RunAsync("configure_task", s =>
        {
            var plc = Libraries.Project(s, plcProject);
            var done = dryRun
                ? Tasks.Apply(s, plc, task, change, dryRun: true)
                : new PlcWriter(s).ChangeStructure(_ => Tasks.Apply(s, plc, task, change, dryRun: false));
            if (done.Count == 0)
            {
                return "Nothing to change. Give cycleTime, priority, addPrograms or removePrograms.";
            }

            var head = dryRun ? "Dry run, nothing was changed. Would" : "Done and saved:";
            var state = dryRun ? "" : $"\n{ProjectTools.Serialize(Describe(Tasks.Find(s, task)))}\nBuild to check; activation is up to the user.";
            return $"{head} {string.Join("; ", done)}.{state}";
        }, cancellationToken, ProjectTools.ConnectTimeout);
    }

    private static object Describe(TaskInfo t) => new
    {
        t.Name,
        CycleTime = t.Cycle,
        t.Priority,
        t.AmsPort,
        t.AutoStart,
        Calls = t.Calls.Count > 0 ? t.Calls : null,
    };
}
