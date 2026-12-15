using System.ComponentModel;
using EnvDTE;
using ModelContextProtocol.Server;
using TwinCatMcp.Plc;
using TwinCatMcp.Session;

namespace TwinCatMcp.Tools;

[McpServerToolType]
public sealed class IoTools(XaeGateway gateway, ChangeRunner runner)
{
    private const string VariableHelp = "PLC variable as list_io_links shows it, e.g. GVL_IO.bStart or GVL_IO.aIn[1].";
    private const string ChannelHelp = "I/O path or a unique ending of it, e.g. Term 2 (EL1008)^Channel 1^Input.";
    private const string ProjectHelp = "TwinCAT project; needed only when the solution has several.";
    private const string Effect = "It reaches the target only when the user activates the configuration in XAE.";

    [McpServerTool(Name = "list_io_links", ReadOnly = true, OpenWorld = false)]
    [Description("Links between PLC variables and I/O channels. With unlinked: the variables and channels without a link, with type and size.")]
    public Task<string> ListIoLinks(
        [Description("Text in either side, case ignored. With unlinked, the name of a device or terminal lists only its channels, which is much faster.")] string? filter = null,
        [Description("List what has no link, also not in part. Diagnostic values such as WcState only with a filter.")] bool unlinked = false,
        [Description("Most lines per list.")] int maxResults = 200,
        [Description("With unlinked: plc or io lists only that side. plc is fast, all io takes seconds in a large project.")] string? side = null,
        CancellationToken cancellationToken = default)
        => gateway.CallAsync("list_io_links", s =>
        {
            s.EnsureProject();
            var (plc, channels) = Sides(side, unlinked);
            return string.Concat(s.TwinCatProjects().ToList().Select(p => new IoLinks(s, p))
                .Select(io => unlinked ? Unlinked(io, filter, maxResults, plc, channels) : Links(io, filter, maxResults)));
        }, cancellationToken, ProjectTools.ConnectTimeout);

    [McpServerTool(Name = "link_io", Destructive = false, OpenWorld = false)]
    [Description("Link one PLC variable to one I/O channel and save. Refused when direction or size differ or a side is already linked.")]
    public Task<string> LinkIo(
        [Description(VariableHelp)] string variable,
        [Description(ChannelHelp)] string channel,
        [Description("Only check.")] bool dryRun = false,
        [Description(ProjectHelp)] string? project = null,
        CancellationToken cancellationToken = default)
        => runner.RunAsync("link_io", s =>
        {
            var io = new IoLinks(s, FindProject(s, project));
            var plcSide = io.PlcVariable(variable);
            var ioSide = io.Channel(channel);
            var (plcType, ioType) = (plcSide.ReadType(), ioSide.ReadType());
            var text = $"{IoPath.Show(plcSide.Path)} ({plcType}) = {IoPath.Show(ioSide.Path)} ({ioType})";
            if (IoType.Conflict(plcType, ioType) is { } conflict)
            {
                throw new ToolException($"{conflict} {text}. Nothing was changed.");
            }

            // XAE accepts a second link and then blocks the next build with a dialog.
            var used = io.Read().Where(l => l.Touches(plcSide.Path) || l.Touches(ioSide.Path)).ToList();
            if (used.Count > 0)
            {
                throw new ToolException($"Already linked: {string.Join("; ", used)}. Use unlink_io first. Nothing was changed.");
            }

            if (dryRun)
            {
                return $"Dry run, nothing was changed. The link is possible: {text}";
            }

            new PlcWriter(s).ChangeStructure(_ => io.Link(plcSide, ioSide));
            return $"Linked and saved: {text}. {Effect}";
        }, cancellationToken, ProjectTools.ConnectTimeout);

    [McpServerTool(Name = "unlink_io", Destructive = true, OpenWorld = false)]
    [Description("Remove the link of one PLC variable or I/O channel and save. Do this before a linked variable is renamed or deleted.")]
    public Task<string> UnlinkIo(
        [Description(VariableHelp)] string? variable = null,
        [Description(ChannelHelp + " Give both when one side has several links.")] string? channel = null,
        [Description("Only show the link.")] bool dryRun = false,
        [Description(ProjectHelp)] string? project = null,
        CancellationToken cancellationToken = default)
        => runner.RunAsync("unlink_io", s =>
        {
            if (string.IsNullOrWhiteSpace(variable) && string.IsNullOrWhiteSpace(channel))
            {
                throw new ToolException("Give variable, channel or both.");
            }

            var io = new IoLinks(s, FindProject(s, project));
            var found = Select(io.Read(), variable, channel);
            var link = found.Count switch
            {
                1 => found[0],
                0 => throw new ToolException($"No link of {variable ?? "any variable"} with {channel ?? "any channel"}. Use list_io_links. Nothing was changed."),
                _ => throw new ToolException($"Several links match: {string.Join("; ", found.Take(20))}. Give variable and channel. Nothing was changed."),
            };
            if (dryRun)
            {
                return $"Dry run, nothing was changed. Would remove: {link}";
            }

            new PlcWriter(s).ChangeStructure(_ =>
            {
                io.Unlink(link);
                return 0;
            });
            var device = IoPath.DeviceOf(link.B);
            return $"Unlinked and saved: {link}. {Effect}"
                + (device is null || io.Read().Any(l => l.Touches(device)) ? ""
                    : $" {IoPath.Show(device)} has no link left: for an EtherCAT device the next build opens a dialog (\"needs sync master\") until something is linked.");
        }, cancellationToken, ProjectTools.ConnectTimeout);

    /// <summary>Links of PLC variables that match what is given. Works also when the variable is gone from the code.</summary>
    internal static List<IoLink> Select(IEnumerable<IoLink> links, string? variable, string? channel) => links
        .Where(l => l.IsPlc
            && (string.IsNullOrWhiteSpace(variable) || IoPath.Matches(l.A, variable))
            && (string.IsNullOrWhiteSpace(channel) || IoPath.Matches(l.B, channel)))
        .ToList();

    private static Project FindProject(XaeSession session, string? name)
    {
        var projects = session.TwinCatProjects().ToList();
        var found = string.IsNullOrWhiteSpace(name) ? projects : projects.Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        return found.Count == 1
            ? found[0]
            : throw new ToolException($"{(found.Count == 0 ? $"TwinCAT project '{name}' not found" : "Give project")}: {string.Join(", ", projects.Select(p => p.Name))}.");
    }

    internal static (bool Plc, bool Io) Sides(string? side, bool unlinked) => side?.Trim().ToLowerInvariant() switch
    {
        null or "" => (true, true),
        _ when !unlinked => throw new ToolException("side works only with unlinked; a link has both sides."),
        "plc" => (true, false),
        "io" => (false, true),
        _ => throw new ToolException($"side must be plc or io, got '{side}'."),
    };

    private static bool Contains(string path, string? filter) => string.IsNullOrWhiteSpace(filter)
        || path.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase)
        || IoPath.Show(path).Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string Links(IoLinks io, string? filter, int maxResults)
    {
        var links = io.Read().Where(l => Contains(l.A, filter) || Contains(l.B, filter)).ToList();
        var other = links.Where(l => !l.IsPlc).ToList();
        return Section($"{io.ProjectName}: links of PLC variables", links.Where(l => l.IsPlc).ToList(), maxResults, l => l.ToString())
            + (other.Count > 0 ? Section($"{io.ProjectName}: other links", other, maxResults, l => l.ToString()) : "");
    }

    private static string Unlinked(IoLinks io, string? filter, int maxResults, bool plc, bool channels)
    {
        var links = new LinkIndex(io.Read());
        var diagnostics = !string.IsNullOrWhiteSpace(filter);
        var missing = plc ? io.Missing(programs: false).Where(m => Contains(m.Name, filter)).ToList() : [];
        return (plc ? Free("PLC variables", io.PlcVariables()) : "")
            + (missing.Count == 0 ? "" : Section(
                $"{io.ProjectName}: PLC variables in the code but not in the process image. {MissingVariable.Remedy} Count", missing, maxResults, m => $"{m.Name} ({m.Object})"))
            + (channels ? Free("I/O channels", io.Channels(filter).Where(c => diagnostics || !IoPath.IsDiagnostic(c.Path))) : "");

        // Reading a type costs a call per variable, so Section does it only for the lines it shows.
        string Free(string title, IEnumerable<IoVariable> variables) => Section(
            $"{io.ProjectName}: {title} without a link",
            variables.Where(v => Contains(v.Path, filter) && !links.Touches(v.Path)).ToList(),
            maxResults,
            v => $"{IoPath.Show(v.Path)} ({v.ReadType()})");
    }

    private static string Section<T>(string title, List<T> items, int maxResults, Func<T, string> line)
    {
        var shown = Math.Clamp(maxResults, 0, items.Count);
        return $"{title}: {items.Count}\n" + string.Concat(items.Take(shown).Select(i => line(i) + "\n"))
            + (items.Count > shown ? $"... {items.Count - shown} more; use filter or maxResults\n" : "");
    }
}
