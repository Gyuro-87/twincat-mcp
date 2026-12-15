using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TCatSysManagerLib;
using TwinCatMcp.Session;

namespace TwinCatMcp.Plc;

/// <summary>Programs a PLC project calls in one task, in call order.</summary>
/// <param name="Reference">Name of the task inside the PLC project, only when it differs from that of the system task.</param>
public sealed record TaskCalls(string PlcProject, string? Reference, IReadOnlyList<string> Programs);

/// <param name="CycleTime">In units of 100 ns, as XAE stores it.</param>
public sealed record TaskInfo(string Name, long CycleTime, int Priority, int AmsPort, bool AutoStart, IReadOnlyList<TaskCalls> Calls)
{
    public string Cycle => Tasks.Format(CycleTime);
}

/// <summary>Changes to one task. Null and empty mean unchanged.</summary>
public sealed record TaskChange(bool Create, long? CycleTime, int? Priority, IReadOnlyList<string> Add, string? Before, IReadOnlyList<string> Remove);

/// <summary>Real-time tasks (TIRT) and the PLC task references that call programs. STA thread only.</summary>
public static partial class Tasks
{
    private const int TaskType = 1;
    private const int PlcTaskType = 621;
    private const long TicksPerMs = 10_000;

    public static List<TaskInfo> List(XaeSession session)
    {
        var references = session.PlcProjects()
            .SelectMany(p => References(p).Select(r => (p.TwinCatProject, p.Name, r, LinkedTask(r.ProduceXml(false)))))
            .ToList();
        var tasks = new List<TaskInfo>();
        foreach (var project in session.TwinCatProjects())
        {
            foreach (var task in XaeSession.Children(XaeSession.SysManagerOf(project).LookupTreeItem("TIRT")))
            {
                tasks.Add(Info(task, project.Name, references));
            }
        }

        return tasks;
    }

    /// <summary>PLC tasks that run in no system task, so that their programs are never called.</summary>
    public static List<TaskCalls> Unlinked(XaeSession session) => session.PlcProjects()
        .SelectMany(p => References(p).Where(r => LinkedTask(r.ProduceXml(false)) is null).Select(r => new TaskCalls(p.Name, r.Name, Programs(r))))
        .ToList();

    public static TaskInfo Find(XaeSession session, string name) =>
        List(session).FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
        ?? throw new ToolException($"Task '{name}' not found. Tasks: {string.Join(", ", List(session).Select(t => t.Name))}.");

    /// <summary>Checks everything first; changes nothing when a check fails. Returns what was done.</summary>
    public static List<string> Apply(XaeSession session, PlcProject plc, string name, TaskChange change, bool dryRun)
    {
        var tasks = List(session);
        var existing = tasks.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (change.Create && existing is not null)
        {
            throw new ToolException($"Task {existing.Name} already exists. Nothing was changed.");
        }

        if (!change.Create && existing is null)
        {
            throw new ToolException($"Task '{name}' not found; pass create=true to create it. Tasks: {string.Join(", ", tasks.Select(t => t.Name))}.");
        }

        if (change.Create)
        {
            Declarations.CheckName(name);
        }

        var sysManager = SysManager(session, plc);
        if (change.CycleTime is { } cycle)
        {
            var baseTime = BaseTime(sysManager);
            if (cycle <= 0 || (baseTime is > 0 && cycle % baseTime.Value != 0))
            {
                throw new ToolException($"Cycle time {Format(cycle)} must be a positive multiple of the base time {(baseTime is { } b ? Format(b) : "?")}. Nothing was changed.");
            }
        }

        if (change.Priority is { } priority)
        {
            if (priority < 0)
            {
                throw new ToolException("Priority must not be negative. Nothing was changed.");
            }

            if (tasks.FirstOrDefault(t => t.Priority == priority && !t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } other)
            {
                throw new ToolException($"Task {other.Name} already has priority {priority}. Nothing was changed.");
            }
        }

        var reference = existing is null ? null : LinkedReference(plc, existing.Name);
        IReadOnlyList<string> calls = reference is null ? [] : Programs(reference);
        var reader = new PlcReader(session);
        var add = change.Add.Select(p => ProgramName(reader, plc, p)).ToList();
        foreach (var program in add)
        {
            if (calls.Contains(program, StringComparer.OrdinalIgnoreCase) || add.Count(a => a.Equals(program, StringComparison.OrdinalIgnoreCase)) > 1)
            {
                throw new ToolException($"{name} already calls {program}. Nothing was changed.");
            }
        }

        var before = change.Before is null ? null : calls.FirstOrDefault(c => c.Equals(change.Before, StringComparison.OrdinalIgnoreCase))
            ?? throw new ToolException($"before: {name} does not call {change.Before}. Calls: {string.Join(", ", calls)}. Nothing was changed.");
        var remove = change.Remove.Select(r => calls.FirstOrDefault(c => c.Equals(r, StringComparison.OrdinalIgnoreCase))
            ?? throw new ToolException($"{name} does not call {r}. Calls: {string.Join(", ", calls)}. Nothing was changed.")).ToList();
        if (before is not null && remove.Contains(before))
        {
            throw new ToolException($"before: {before} is removed by the same call. Nothing was changed.");
        }

        // A second reference to a task that the PLC project already has under another name makes XAE add a system task of its own.
        if (add.Count > 0 && reference is null && References(plc).FirstOrDefault(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } taken)
        {
            throw new ToolException(
                $"{plc.Name} has a task reference {taken.Name} of its own, which runs in {LinkedTask(taken.ProduceXml(false)) ?? "no task"}, so it cannot call programs in the system task {name}. "
                + "See list_tasks. Nothing was changed.");
        }

        var done = new List<string>();
        if (change.Create)
        {
            done.Add($"create task {name}");
        }

        if (change.CycleTime is { } c)
        {
            done.Add($"cycle time {existing?.Cycle ?? "new"} -> {Format(c)}");
        }

        if (change.Priority is { } p)
        {
            done.Add($"priority {(existing is null ? "new" : existing.Priority.ToString(CultureInfo.InvariantCulture))} -> {p}");
        }

        done.AddRange(add.Select(a => $"call {a}{(before is null ? " last" : $" before {before}")} in {plc.Name}"));
        done.AddRange(remove.Select(r => $"stop calling {r} in {plc.Name}"));
        if (dryRun || done.Count == 0)
        {
            return done;
        }

        var root = sysManager.LookupTreeItem("TIRT");
        ITcSmTreeItem? createdTask = null;
        ITcSmTreeItem? createdReference = null;

        // XAE ignores bstrBefore for program calls and always appends (SPEC_0_2 T3): the calls from the insertion point on are
        // taken off and appended again after the new ones.
        var tail = before is null ? [] : calls.SkipWhile(c => !c.Equals(before, StringComparison.OrdinalIgnoreCase)).Where(c => !remove.Contains(c)).ToList();
        try
        {
            if (change.Create)
            {
                createdTask = root.CreateChild(name, TaskType, null, null);
            }

            foreach (var (setting, value) in Settings(change, existing, tasks.Select(t => t.Priority).ToList()))
            {
                // One of two uses of ConsumeXml in this server (the other: Libraries.StoreNamespace): numbers that were checked above.
                var definition = new XElement("TaskDef", new XElement(setting, value.ToString(CultureInfo.InvariantCulture)));
                sysManager.LookupTreeItem($"TIRT^{Existing(root, name)}").ConsumeXml(new XElement("TreeItem", definition).ToString(SaveOptions.DisableFormatting));
            }

            if (add.Count > 0 && reference is null)
            {
                var target = Existing(root, name);
                reference = createdReference = plc.Nested.CreateChild(target, PlcTaskType, null, null);
                if (LinkedTask(reference.ProduceXml(false)) is var linked && !target.Equals(linked, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"The new reference runs in {linked ?? "no task"} instead of {target}.");
                }
            }

            foreach (var program in remove.Concat(tail))
            {
                reference!.DeleteChild(program);
            }

            foreach (var program in add.Concat(tail))
            {
                reference!.CreateChild(program, PlcKinds.ProgramCall, null, null);
            }
        }
        catch (Exception e) when (!XaeGateway.IsGone(e))
        {
            if (createdReference is not null)
            {
                plc.Nested.DeleteChild(createdReference.Name);
            }
            else if (reference is not null)
            {
                Restore(reference, calls);
            }

            if (createdTask is not null)
            {
                root.DeleteChild(createdTask.Name);
            }

            throw new ToolException($"XAE refused the change: {e.Message} The program calls are restored; settings of an existing task may have changed.", e);
        }

        return done;
    }

    /// <summary>
    /// The settings to write, in order. XAE copies the cycle time into the task file of the PLC projects only when the priority
    /// changes. With the old time in that file the PLC task has lost its system task after reopening, and the build fails.
    /// So a new cycle time is followed by another priority and then the right one.
    /// </summary>
    internal static List<(string Setting, long Value)> Settings(TaskChange change, TaskInfo? existing, IReadOnlyCollection<int> priorities)
    {
        var settings = new List<(string, long)>();
        if (change.CycleTime is { } cycle)
        {
            settings.Add(("CycleTime", cycle));
        }

        var priority = change.Priority ?? existing?.Priority;
        if (change.CycleTime is not null && existing is { Calls.Count: > 0 } && priority == existing.Priority)
        {
            settings.Add(("Priority", Enumerable.Range(1, priorities.Count + 1).First(p => !priorities.Contains(p))));
            settings.Add(("Priority", existing.Priority));
        }
        else if (change.Priority is { } value)
        {
            settings.Add(("Priority", value));
        }

        return settings;
    }

    /// <summary>Puts the calls back in their old order.</summary>
    private static void Restore(ITcSmTreeItem reference, IReadOnlyList<string> calls)
    {
        foreach (var call in XaeSession.Children(reference).Where(c => c.ItemType == PlcKinds.ProgramCall).Select(c => c.Name).ToList())
        {
            reference.DeleteChild(call);
        }

        foreach (var call in calls)
        {
            reference.CreateChild(call, PlcKinds.ProgramCall, null, null);
        }
    }

    /// <summary>"T#10MS", "T#1S500MS", "10ms", "LTIME#250US" in units of 100 ns.</summary>
    public static long ParseTime(string text)
    {
        var match = Time().Match(text.Trim().Replace("_", ""));
        if (!match.Success || match.Groups["value"].Captures.Count == 0)
        {
            throw new ToolException($"'{text}' is not a time literal such as T#10MS or T#1S500MS.");
        }

        decimal ns = 0;
        for (var i = 0; i < match.Groups["value"].Captures.Count; i++)
        {
            var value = decimal.Parse(match.Groups["value"].Captures[i].Value, CultureInfo.InvariantCulture);
            ns += value * match.Groups["unit"].Captures[i].Value.ToUpperInvariant() switch
            {
                "D" => 86_400_000_000_000m,
                "H" => 3_600_000_000_000m,
                "M" => 60_000_000_000m,
                "S" => 1_000_000_000m,
                "MS" => 1_000_000m,
                "US" => 1_000m,
                _ => 1m,
            };
        }

        return ns % 100 == 0
            ? (long)(ns / 100)
            : throw new ToolException($"'{text}' is not a multiple of 100 ns.");
    }

    public static string Format(long ticks) =>
        ticks % TicksPerMs == 0 ? $"T#{ticks / TicksPerMs}MS"
        : ticks % 10 == 0 ? $"T#{ticks / 10}US"
        : $"T#{ticks * 100}NS";

    private static TaskInfo Info(ITcSmTreeItem task, string project, IReadOnlyList<(string Project, string Plc, ITcSmTreeItem Item, string? Task)> references)
    {
        var definition = XElement.Parse(task.ProduceXml(false)).Element("TaskDef");
        var calls = references.Where(r => r.Project == project && task.Name.Equals(r.Task, StringComparison.OrdinalIgnoreCase))
            .Select(r => new TaskCalls(r.Plc, r.Item.Name.Equals(task.Name, StringComparison.OrdinalIgnoreCase) ? null : r.Item.Name, Programs(r.Item)))
            .ToList();
        return new TaskInfo(
            task.Name,
            (long?)definition?.Element("CycleTime") ?? 0,
            (int?)definition?.Element("Priority") ?? 0,
            (int?)definition?.Element("AmsPort") ?? 0,
            (bool?)definition?.Element("AutoStart") ?? false,
            calls);
    }

    private static IEnumerable<ITcSmTreeItem> References(PlcProject plc) => XaeSession.Children(plc.Nested).Where(c => c.ItemType == PlcTaskType);

    /// <summary>The task reference of the PLC project that runs in the system task. Its name may differ: the second PLC project has a PlcTask in PlcTask1.</summary>
    private static ITcSmTreeItem? LinkedReference(PlcProject plc, string task) =>
        References(plc).FirstOrDefault(r => task.Equals(LinkedTask(r.ProduceXml(false)), StringComparison.OrdinalIgnoreCase));

    private static List<string> Programs(ITcSmTreeItem reference) =>
        XaeSession.Children(reference).Where(c => c.ItemType == PlcKinds.ProgramCall).Select(c => c.Name).ToList();

    /// <summary>Name of the system task in the XML of a PLC task reference; null when it is not linked.</summary>
    internal static string? LinkedTask(string xml)
    {
        const string Root = "TIRT^";
        var path = XElement.Parse(xml).Element("PlcTaskDef")?.Element("LinkedTask")?.Value.Trim();
        return path is not null && path.StartsWith(Root, StringComparison.Ordinal) && path.Length > Root.Length ? path[Root.Length..] : null;
    }

    private static string Existing(ITcSmTreeItem root, string name) =>
        XaeSession.Children(root).First(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Name;

    private static ITcSysManager12 SysManager(XaeSession session, PlcProject plc) =>
        XaeSession.SysManagerOf(session.TwinCatProjects().First(p => p.Name == plc.TwinCatProject));

    /// <summary>Base time of the first real-time CPU, in 100 ns. Null when XAE does not say.</summary>
    private static long? BaseTime(ITcSysManager12 sysManager)
    {
        try
        {
            var settings = XElement.Parse(sysManager.LookupTreeItem("TIRS").ProduceXml(false));
            return (long?)settings.Descendants("CPU").FirstOrDefault()?.Element("BaseTime");
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or System.Xml.XmlException or FormatException)
        {
            return null;
        }
    }

    private static string ProgramName(PlcReader reader, PlcProject plc, string program)
    {
        var node = reader.Resolve(program);
        return node.Kind == PlcKinds.Program && node.Path.StartsWith(plc.Name + "/", StringComparison.OrdinalIgnoreCase)
            ? node.Name
            : throw new ToolException($"{node.Path} is not a program of {plc.Name}; a task calls programs only. Nothing was changed.");
    }

    [GeneratedRegex(@"^(?:L?T(?:IME)?#)?(?:(?<value>\d+(?:\.\d+)?)(?<unit>ms|us|ns|d|h|m|s))+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Time();
}
