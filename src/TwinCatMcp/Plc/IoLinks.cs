using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using EnvDTE;
using TCatSysManagerLib;
using TwinCatMcp.Session;

namespace TwinCatMcp.Plc;

/// <summary>One link of the mapping with full XAE paths. The PLC side is A when there is one. Part: offsets and size of a partial link.</summary>
public sealed record IoLink(string A, string B, string? Part)
{
    public bool IsPlc => IoPath.IsPlc(A);

    public bool Touches(string path) => IoPath.Overlaps(A, path) || IoPath.Overlaps(B, path);

    public override string ToString() => $"{IoPath.Show(A)} = {IoPath.Show(B)}{(Part is null ? "" : $" ({Part})")}";

    /// <summary>Reads the XML of ProduceMappingInfo.</summary>
    public static List<IoLink> Parse(string xml)
    {
        var links = new List<IoLink>();
        foreach (var ownerA in XElement.Parse(xml).Descendants("OwnerA"))
        {
            foreach (var ownerB in ownerA.Elements("OwnerB"))
            {
                foreach (var link in ownerB.Elements("Link"))
                {
                    var a = $"{(string?)ownerA.Attribute("Name")}^{(string?)link.Attribute("VarA")}";
                    var b = $"{(string?)ownerB.Attribute("Name")}^{(string?)link.Attribute("VarB")}";
                    var details = link.Attributes().Where(x => x.Name.LocalName is not ("VarA" or "VarB")).Select(x => $"{x.Name.LocalName} {x.Value}").ToList();
                    var part = details.Count > 0 ? string.Join(", ", details) : null;
                    links.Add(!IoPath.IsPlc(a) && IoPath.IsPlc(b) ? new IoLink(b, a, part) : new IoLink(a, b, part));
                }
            }
        }

        return links;
    }
}

/// <summary>
/// Paths of process data. PLC: "TIPC^Plc1^Plc1 Instance^PlcTask Inputs^GVL_IO.stIn^aB[1]", shown as "GVL_IO.stIn.aB[1]".
/// I/O: "TIID^Device 1 (EtherCAT)^Term 2 (EL1008)^Channel 1^Input", shown without TIID.
/// </summary>
public static class IoPath
{
    private const string PlcRoot = "TIPC^";
    private const string IoRoot = "TIID^";

    /// <summary>TIPC, PLC project, instance, process image.</summary>
    private const int PlcSegments = 4;

    public static bool IsPlc(string path) => path.StartsWith(PlcRoot, StringComparison.OrdinalIgnoreCase);

    public static bool IsIo(string path) => path.StartsWith(IoRoot, StringComparison.OrdinalIgnoreCase);

    public static string Show(string path) => IsIo(path) ? path[IoRoot.Length..] : IsPlc(path) ? VariableOf(path) : path;

    /// <summary>The variable as it is written in the code, for example "GVL_IO.stIn.aB[1]".</summary>
    public static string VariableOf(string plcPath) => string.Join('.', plcPath.Split('^').Skip(PlcSegments));

    /// <summary>"TIID^Device 1 (EtherCAT)" of an I/O path.</summary>
    public static string? DeviceOf(string path) => IsIo(path) ? string.Join('^', path.Split('^').Take(2)) : null;

    /// <summary>The text names this variable or channel: the full path, the PLC variable, or an ending of the I/O path.</summary>
    public static bool Matches(string path, string text)
    {
        text = text.Trim();
        return path.Equals(text, StringComparison.OrdinalIgnoreCase)
            || (IsPlc(path)
                ? VariableOf(path).Equals(text, StringComparison.OrdinalIgnoreCase)
                : path.EndsWith("^" + text.TrimStart('^'), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Same variable, or one is a part (array element, structure member, bit) of the other.</summary>
    public static bool Overlaps(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase) || IsPart(a, b) || IsPart(b, a);

    /// <summary>The wholes a path is a part of: "a^b.c[1]" gives "a", "a^b" and "a^b.c".</summary>
    public static IEnumerable<string> Wholes(string path)
    {
        for (var i = 1; i < path.Length; i++)
        {
            if (path[i] is '^' or '.' or '[')
            {
                yield return path[..i];
            }
        }
    }

    /// <summary>
    /// The text names this device or terminal, or something below it: "Term 2 (EL1008)" and "Term 2 (EL1008)^Channel 1^Input"
    /// both name "TIID^Device 1 (EtherCAT)^Term 2 (EL1008)".
    /// </summary>
    public static bool NamesItem(string itemPath, string text)
    {
        text = text.Trim().Trim('^');
        if (text.Length == 0 || itemPath.Contains(text, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        for (var i = text.IndexOf('^'); i > 0; i = text.IndexOf('^', i + 1))
        {
            if (itemPath.EndsWith(text[..i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPart(string whole, string part) =>
        part.Length > whole.Length && part[whole.Length] is '^' or '.' or '[' && part.StartsWith(whole, StringComparison.OrdinalIgnoreCase);

    /// <summary>State of the fieldbus rather than process data.</summary>
    public static bool IsDiagnostic(string path)
    {
        // "TIID^Device 1 (EtherCAT)^Inputs^DevState" belongs to the device itself.
        var segments = path.Split('^');
        return segments.Any(s => s is "WcState" or "InfoData" or "SyncUnits") || (segments.Length == 4 && segments[2] is "Inputs" or "Outputs");
    }
}

/// <summary>Answers <see cref="IoLink.Touches"/> for all links at once. A large project has thousands of variables and links.</summary>
public sealed class LinkIndex
{
    private readonly HashSet<string> _ends = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _wholes = new(StringComparer.OrdinalIgnoreCase);

    public LinkIndex(IEnumerable<IoLink> links)
    {
        foreach (var end in links.SelectMany(l => new[] { l.A, l.B }).Where(_ends.Add))
        {
            _wholes.UnionWith(IoPath.Wholes(end));
        }
    }

    /// <summary>The variable, a part of it or the whole it belongs to is linked.</summary>
    public bool Touches(string path) => _ends.Contains(path) || _wholes.Contains(path) || IoPath.Wholes(path).Any(_ends.Contains);
}

/// <summary>Type data of a process variable, from its ProduceXml.</summary>
public sealed record IoType(string Type, int Bits, bool Output)
{
    public static IoType Parse(string xml)
    {
        var definition = XElement.Parse(xml).Element("VarDef") ?? throw new ToolException("XAE gives no type for this variable.");
        return new IoType(
            (string?)definition.Element("VarType") ?? "?",
            int.Parse((string?)definition.Element("VarBitSize") ?? "0", CultureInfo.InvariantCulture),
            (string?)definition.Element("VarInOut") == "1");
    }

    public override string ToString() => $"{Type}, {Bits} bit, {(Output ? "output" : "input")}";

    /// <summary>Reason why the two do not fit, or null. XAE itself accepts different sizes (SPEC_0_3 I2).</summary>
    public static string? Conflict(IoType plc, IoType io)
    {
        if (plc.Output != io.Output)
        {
            return $"The variable is an {(plc.Output ? "output" : "input")}, the channel an {(io.Output ? "output" : "input")}.";
        }

        // A BOOL has 8 bits in the PLC and one in the terminal.
        return plc.Bits == io.Bits || (plc.Type == "BOOL" && io.Bits == 1)
            ? null
            : $"The sizes differ: {plc.Bits} bit ({plc.Type}) and {io.Bits} bit ({io.Type}).";
    }
}

/// <summary>Variables that get their address from the process image.</summary>
public static partial class AtVariables
{
    [GeneratedRegex(@"\G\s*%[IQ]\*", RegexOptions.IgnoreCase)]
    private static partial Regex OpenAddress();

    /// <summary>Names declared with AT %I* or AT %Q*, outside comments and pragmas.</summary>
    public static List<string> Parse(string declaration)
    {
        var names = new List<string>();
        var words = StLexer.Words(declaration).ToList();
        for (var i = 1; i < words.Count; i++)
        {
            if (!words[i].Text.Equals("AT", StringComparison.OrdinalIgnoreCase) || !OpenAddress().IsMatch(declaration, words[i].Index + words[i].Text.Length))
            {
                continue;
            }

            // "a, b AT %I* : BOOL;" declares both.
            var first = i - 1;
            while (first > 0 && declaration[(words[first - 1].Index + words[first - 1].Text.Length)..words[first].Index].Trim() == ",")
            {
                first--;
            }

            names.AddRange(words[first..i].Select(w => w.Text));
        }

        return names;
    }

    /// <summary>The text names this variable or a part of it: "GVL_IO.aIn" for "GVL_IO.aIn[1]".</summary>
    public static bool IsNamedBy(string variable, string text)
    {
        text = text.Trim();
        return IoPath.Overlaps(variable, IoPath.IsPlc(text) ? IoPath.VariableOf(text) : text);
    }
}

/// <summary>A variable with an open address that the code declares and the process image does not have.</summary>
public sealed record MissingVariable(string Name, string Object, bool InProgram)
{
    /// <summary>A build alone is not enough: XAE does not compile a new variable list that no code uses (PROBES, 0.3).</summary>
    public const string Remedy = "Run check_all_objects, then compile_project.";

    public override string ToString() => $"{Name} is declared in {Object}, but it is not in the process image of the last build. {Remedy}"
        + (InProgram ? " The program must also be called by a task or by other code." : "");
}

/// <summary>A process variable. Path is the XAE path, the same as in the mapping. The tree item is only looked up when it is needed.</summary>
public sealed class IoVariable(string path, Func<ITcSmTreeItem> find)
{
    private ITcSmTreeItem? _item;

    public string Path => path;

    public ITcSmTreeItem Item => _item ??= find();

    /// <summary>Paths of the input and output variables in the ProduceXml of a PLC instance. Other areas are not process data.</summary>
    internal static List<string> PathsOf(string instancePath, string xml) => XElement.Parse(xml).Descendants("DataArea")
        .Where(a => (string?)a.Element("AreaNo")?.Attribute("AreaType") is { } type
            && (type.StartsWith("Input", StringComparison.Ordinal) || type.StartsWith("Output", StringComparison.Ordinal)))
        .SelectMany(a => a.Elements("Symbol").Select(s => $"{instancePath}^{(string?)a.Element("Name")}^{(string?)s.Element("Name")}"))
        .ToList();

    public IoType ReadType() => IoType.Parse(Item.ProduceXml(false));
}

/// <summary>Links between PLC variables and I/O of one TwinCAT project. STA thread only.</summary>
public sealed class IoLinks(XaeSession session, Project project)
{
    private const int InstanceKind = 57;
    private const int VariableKind = 7;
    private const int MaxCandidates = 10;

    private readonly ITcSysManager12 _system = XaeSession.SysManagerOf(project);

    public string ProjectName { get; } = project.Name;

    public List<IoLink> Read() => IoLink.Parse(_system.ProduceMappingInfo());

    /// <summary>Process variables of the PLC instances. Parts of arrays and structures are not listed.</summary>
    public IEnumerable<IoVariable> PlcVariables() =>
        XaeSession.Children(_system.LookupTreeItem("TIPC"))
            .SelectMany(XaeSession.Children)
            .Where(i => i.ItemType == InstanceKind)
            .SelectMany(OfInstance);

    /// <summary>One XML instead of two calls per variable: 50 ms instead of 2 s for 2,400 variables (SPEC_0_4 M13).</summary>
    private IEnumerable<IoVariable> OfInstance(ITcSmTreeItem instance)
    {
        var paths = IoVariable.PathsOf(instance.PathName, instance.ProduceXml(false));
        return paths.Count == instance.VarCount[0] + instance.VarCount[1]
            ? paths.Select(p => new IoVariable(p, () => _system.LookupTreeItem(p)))
            : VariablesOf(instance);
    }

    /// <summary>
    /// Process variables of the I/O devices and terminals. Every variable costs two calls, so a text that names devices or
    /// terminals gives only theirs.
    /// </summary>
    public IEnumerable<IoVariable> Channels(string? text = null)
    {
        var items = Items();
        var named = string.IsNullOrWhiteSpace(text) ? [] : items.Where(i => IoPath.NamesItem(i.Path, text)).ToList();
        return VariablesOf(named.Count > 0 ? named : items, items);
    }

    /// <summary>
    /// Variables of these items, each once. A device also lists the variables of everything below it, some boxes do too, so
    /// what lies below a device is skipped if the device has at least as many variables.
    /// </summary>
    private IEnumerable<IoVariable> VariablesOf(List<(ITcSmTreeItem Item, string Path)> items, List<(ITcSmTreeItem Item, string Path)> all)
    {
        var devices = items.Where(i => IoPath.DeviceOf(i.Path) == i.Path).Where(d =>
            Count(d.Item) >= all.Where(i => i.Item.ChildCount == 0 && i.Path.StartsWith(d.Path + "^", StringComparison.OrdinalIgnoreCase)).Sum(i => Count(i.Item))).ToList();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return items.Where(i => !devices.Any(d => i.Path.StartsWith(d.Path + "^", StringComparison.OrdinalIgnoreCase)))
            .SelectMany(i => VariablesOf(i.Item))
            .Where(v => seen.Add(v.Path));

        static int Count(ITcSmTreeItem item) => item.VarCount[0] + item.VarCount[1];
    }

    /// <summary>Devices, boxes and terminals.</summary>
    private List<(ITcSmTreeItem Item, string Path)> Items()
    {
        var items = new List<(ITcSmTreeItem, string)>();

        // XAE lists a terminal below its coupler and again below the device.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Walk(_system.LookupTreeItem("TIID"));
        return items;

        void Walk(ITcSmTreeItem parent)
        {
            foreach (var item in XaeSession.Children(parent))
            {
                session.Abandoned.ThrowIfCancellationRequested();
                if (item.ItemType != VariableKind && item.PathName is var path && seen.Add(path))
                {
                    items.Add((item, path));
                    Walk(item);
                }
            }
        }
    }

    public IoVariable PlcVariable(string name)
    {
        var found = Find(
            PlcVariables(),
            name,
            v => IoPath.Overlaps(IoPath.IsPlc(name) ? v.Path : IoPath.VariableOf(v.Path), name.Trim()));
        if (found.Count == 0 && Missing(programs: true).FirstOrDefault(m => AtVariables.IsNamedBy(m.Name, name)) is { } missing)
        {
            throw new ToolException($"{missing} Nothing was changed.");
        }

        return One(
            found,
            name,
            "PLC process variable",
            $"Only AT %I* and AT %Q* variables can be linked. If it is new: {MissingVariable.Remedy}");
    }

    /// <summary>
    /// Variables of GVLs, and of programs if wanted, that the process image lacks. Function blocks are left out, because the
    /// names of their instances are not in their own code; programs are optional, because one that nothing calls never gets in.
    /// </summary>
    public List<MissingVariable> Missing(bool programs)
    {
        var known = PlcVariables().Select(v => IoPath.VariableOf(v.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var reader = new PlcReader(session);
        return XaeSession.PlcProjectsOf(project)
            .SelectMany(p => reader.Walk(PlcReader.Root(p), foldersOnly: true))
            .Where(n => n.Kind == PlcKinds.Gvl || (programs && n.Kind == PlcKinds.Program))
            .SelectMany(n => AtVariables.Parse(((ITcPlcDeclaration)n.Item).DeclarationText ?? "")
                .Select(v => new MissingVariable($"{n.Name}.{v}", n.Path, n.Kind == PlcKinds.Program)))
            .Where(m => !known.Contains(m.Name))
            .ToList();
    }

    public IoVariable Channel(string path)
    {
        path = path.Trim().Trim('^');

        // The full path, with or without TIID as list_io_links shows it.
        if (Lookup(IoPath.IsIo(path) ? path : $"TIID^{path}") is { } exact && exact.ItemType == VariableKind)
        {
            return new IoVariable(exact.PathName, () => exact);
        }

        var items = Items();
        var named = items.Where(i => IoPath.NamesItem(i.Path, path)).ToList();
        var found = In(named);
        if (found.Count == 1)
        {
            // The name of a terminal may also be that of a group of channels in another one.
            found.AddRange(items.Except(named).Select(i => Lookup($"{i.Path}^{path}")).OfType<ITcSmTreeItem>()
                .Where(i => i.ItemType == VariableKind).Select(i => new IoVariable(i.PathName, () => i))
                .Where(v => !v.Path.Equals(found[0].Path, StringComparison.OrdinalIgnoreCase)).ToList());
        }

        return One(
            found.Count > 0 || named.Count == items.Count ? found : In(items),
            path,
            "I/O channel",
            "Give the path down to the channel value, e.g. ...^Channel 1^Input.");

        List<IoVariable> In(List<(ITcSmTreeItem Item, string Path)> where) => Find(
            VariablesOf(where, items),
            path,
            v => path.Contains(v.Path[(v.Path.LastIndexOf('^') + 1)..], StringComparison.OrdinalIgnoreCase));
    }

    private ITcSmTreeItem? Lookup(string path)
    {
        try
        {
            return _system.LookupTreeItem(path);
        }
        catch (Exception e) when (e is (COMException or ArgumentException) && !XaeGateway.IsGone(e))
        {
            return null;
        }
    }

    /// <summary>Links and checks with the mapping of XAE that exactly this link was added.</summary>
    public IoLink Link(IoVariable plc, IoVariable io)
    {
        var before = Read();
        _system.LinkVariables(plc.Path, io.Path);
        var added = Read().Except(before).ToList();
        if (added.Count == 1 && Same(added[0].A, plc.Path) && Same(added[0].B, io.Path))
        {
            return added[0];
        }

        _system.UnlinkVariables(plc.Path, io.Path);
        throw new ToolException($"XAE did not make the expected link, but: {(added.Count == 0 ? "nothing" : string.Join("; ", added))}. It was taken back.");
    }

    public void Unlink(IoLink link)
    {
        var before = Read();
        _system.UnlinkVariables(link.A, link.B);
        var removed = before.Except(Read()).ToList();
        if (removed.Count != 1 || removed[0] != link)
        {
            throw new ToolException($"XAE did not remove exactly this link. Removed: {(removed.Count == 0 ? "nothing" : string.Join("; ", removed))}. Check the links in XAE.");
        }
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Matches among the variables, else among the parts of those that may contain the named one.</summary>
    private List<IoVariable> Find(IEnumerable<IoVariable> variables, string text, Func<IoVariable, bool> mayContain)
    {
        var all = variables.ToList();
        var found = all.Where(v => IoPath.Matches(v.Path, text)).ToList();
        return found.Count > 0 ? found : all.Where(mayContain).SelectMany(Parts).Where(v => IoPath.Matches(v.Path, text)).ToList();
    }

    private IEnumerable<IoVariable> Parts(IoVariable variable)
    {
        foreach (var child in XaeSession.Children(variable.Item))
        {
            session.Abandoned.ThrowIfCancellationRequested();
            var part = new IoVariable(child.PathName, () => child);
            yield return part;
            foreach (var below in Parts(part))
            {
                yield return below;
            }
        }
    }

    private IEnumerable<IoVariable> VariablesOf(ITcSmTreeItem item)
    {
        for (var direction = 0; direction <= 1; direction++)
        {
            var count = item.VarCount[direction];
            for (var i = 1; i <= count; i++)
            {
                session.Abandoned.ThrowIfCancellationRequested();
                var variable = item.Var[direction, i];
                yield return new IoVariable(variable.PathName, () => variable);
            }
        }
    }

    private static IoVariable One(List<IoVariable> found, string text, string what, string hint) => found.Count switch
    {
        1 => found[0],
        0 => throw new ToolException($"No {what} '{text}'. {hint} list_io_links with unlinked shows what is free. Nothing was changed."),
        _ => throw new ToolException(
            $"'{text}' is ambiguous: {string.Join("; ", found.Take(MaxCandidates).Select(f => f.Path))}{(found.Count > MaxCandidates ? "; ..." : "")}. "
            + "Give more of the path. Nothing was changed."),
    };
}
