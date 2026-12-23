using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace TwinCatMcp.Plc;

/// <summary>A member with its value as shown to the model. Property is null for an id that no known type has.</summary>
public sealed record VisuMember(long Id, VisuProperty? Property, string Value, bool IsDefault);

/// <summary>An input action of an element, as XAE stores it in VisualElementInputActions (dev/PROBES.md, M22).</summary>
/// <param name="Event">Such as OnMouseClick.</param>
/// <param name="Kind">ChangeShownVisualization, ExecuteST, or the type name of the file for another kind.</param>
/// <param name="Target">Fixed target of a change of page.</param>
/// <param name="Expression">Target of a change of page given by an expression.</param>
/// <param name="Text">One line as get_visualization shows it.</param>
public sealed record VisuAction(string Event, string Kind, string? Target, string? Expression, string Text)
{
    public const string ChangePage = "ChangeShownVisualization";

    public bool IsChangePage => Kind == ChangePage;
}

/// <summary>A parameter of a frame (dev/PROBES.md, I2): its name, kind, type and value, which XAE keeps in up to three places.</summary>
/// <param name="Value">Null when it is not assigned.</param>
/// <param name="Disagree">Why the places hold different values, or null (SPEC_0_6 8.3 rule 11).</param>
public sealed record VisuFrameParameter(string Name, bool InOut, string Type, string? Value, string? Disagree)
{
    public override string ToString() => $"{Name} : {Type}{(InOut ? " (VAR_IN_OUT)" : "")} := {Value ?? "(not assigned)"}";
}

/// <summary>A visualization shown in a frame, with the variables passed to it.</summary>
/// <param name="Parameters">Each parameter as get_visualization shows it.</param>
public sealed record VisuReference(string Name, IReadOnlyList<string> Parameters)
{
    public IReadOnlyList<VisuFrameParameter> Details { get; init; } = [];
}

/// <param name="Uid">VisualElementIdentifier such as GenElemInst_2, or the GUID when that is not unique in the visualization.</param>
/// <param name="Type">Name in visu-map.json, or the type name of the file for an unknown element.</param>
/// <param name="Known">False for a type that visu-map.json does not have.</param>
/// <param name="Name">Name shown in the element list of XAE, not always unique.</param>
/// <param name="Members">Member list in file order, without the parameters of frames.</param>
/// <param name="References">Visualizations shown in a frame.</param>
/// <param name="Inputs">Configured input actions, e.g. "Input configuration.Tap.Variable = MAIN.bOn".</param>
/// <param name="Notes">Content that is in the file and not shown.</param>
/// <param name="Actions">Input actions in file order, such as a change of page on OnMouseClick.</param>
public sealed record VisuElement(
    string Uid, string Type, bool Known, string Name, IReadOnlyList<VisuMember> Members, IReadOnlyList<VisuReference> References,
    IReadOnlyList<string> Inputs, IReadOnlyList<string> Notes, IReadOnlyList<VisuAction> Actions)
{
    /// <summary>A single change of page, the only kind of action that the change tools may change or remove (SPEC_0_6 7.3).</summary>
    public bool HasOnlyChangePage => Actions is [{ IsChangePage: true }];

    /// <summary>Two members can have the same path, such as the line width of a line. The verified one is the one XAE shows.</summary>
    public string? Value(string path) => Members.Where(m => m.Property?.Path == path).OrderByDescending(m => m.Property!.Verified).FirstOrDefault()?.Value;
}

/// <summary>
/// Content of a .TcVIS file. XAE gives no access to a visualization over COM, only the saved file can be read (PROBES V2).
/// </summary>
public sealed partial class VisuDocument
{
    private const long StaticText = 390574330;
    private const long StaticTooltip = 571893170;
    private const long FrameReferences = 363316305;
    private const long FirstFrameReference = 2473092364;
    internal const long InputVariable = 1186196937;
    private const long TapFalse = 1329445385;
    private const string ReadOnlyMark = "  [r]";

    private static readonly string[] Box = ["Position.X", "Position.Y", "Position.Width", "Position.Height"];

    private readonly List<XElement> _elements;

    private VisuDocument(string text, XElement content)
    {
        Hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(PlcCode.Normalize(text))))[..12];
        Interface = string.Concat(Items(Member(Member(content, "TextDocument"), "TextLines")).Select(l => Unquote(Member(l, "Text")?.Value) + "\n"));

        _elements = Items(Member(Member(content, "VisualElemList"), "VisualElementList")).ToList();
        var identifiers = _elements.Select(e => Unquote(Member(e, "VisualElementIdentifier")?.Value)).ToList();
        Elements = _elements.Select((e, i) => Read(
            e,
            identifiers[i].Length > 0 && identifiers.Count(x => x == identifiers[i]) == 1
                ? identifiers[i]
                : Member(e, "VisualElementIdentification")?.Value ?? "?")).ToList();

        // Not from VisuSizeManager: XAE renews that only when the visualization is edited.
        Width = Elements.Max(e => (int?)Edge(e, Box[0], Box[2])) ?? 0;
        Height = Elements.Max(e => (int?)Edge(e, Box[1], Box[3])) ?? 0;
    }

    public string Hash { get; }

    /// <summary>Largest right edge of the elements.</summary>
    public int Width { get; }

    public int Height { get; }

    /// <summary>Declaration of the parameters, e.g. "VAR_IN_OUT\n\tiVal : INT;\nEND_VAR\n".</summary>
    public string Interface { get; }

    /// <summary>In z-order, the lowest first.</summary>
    public IReadOnlyList<VisuElement> Elements { get; }

    [GeneratedRegex(@"^(-?\d+)(U|L|UL)?$")]
    private static partial Regex Integer();

    public static VisuDocument Parse(string text)
    {
        XElement? root;
        try
        {
            root = XDocument.Parse(text.TrimStart('\uFEFF')).Root;
        }
        catch (XmlException e)
        {
            throw new ToolException($"The visualization file is not readable XML: {e.Message}", e);
        }

        var content = root?.Element("Visu")?.Element("XmlArchive")?.Element("Data")?.Element("o");
        return Member(content, "VisualElemList") is not null
            ? new VisuDocument(text, content!)
            : throw new ToolException("The file has no visualization of a known format.");
    }

    public string Format(string path, string? element = null, bool includeAll = false, int maxChars = int.MaxValue)
    {
        var selected = element is null
            ? Elements
            : Elements.Where(e => e.Uid.Equals(element, StringComparison.OrdinalIgnoreCase) || e.Name.Equals(element, StringComparison.OrdinalIgnoreCase)).ToList();
        if (element is not null && selected.Count == 0)
        {
            throw new ToolException($"{path} has no element '{element}'. Elements: {string.Join(", ", Elements.Select(e => $"{e.Uid} ({e.Name})"))}");
        }

        var text = new StringBuilder($"=== {path} (visualization) hash={Hash}\n{Elements.Count} elements, used area {Width} x {Height}\n");
        if (element is null)
        {
            text.Append("--- interface\n").Append(Interface);
        }

        text.Append("--- elements, the lowest first\n");
        var full = string.Concat(selected.Select(e => Format(e, includeAll)));
        if (full.Length > maxChars)
        {
            text.AppendJoin("", selected.Select(Title));
            return text.Append($"The properties are left out, they have {full.Length} characters. Read single elements with 'element'.\n").ToString();
        }

        text.Append(full);
        if (full.Contains(ReadOnlyMark + "\n", StringComparison.Ordinal))
        {
            text.Append("[r] = not verified for this TwinCAT version, for reading only.\n");
        }

        var unknown = selected.Sum(e => e.Members.Count(m => m.Property is null));
        if (unknown > 0)
        {
            text.Append($"{unknown} members have an id without a known name (#<id>).\n");
        }

        return text.Append(includeAll ? "" : "Defaults and internal members are left out; includeAll lists them.\n").ToString();
    }

    private static int Integer(VisuElement e, string path) => int.TryParse(e.Value(path), CultureInfo.InvariantCulture, out var number) ? number : 0;

    /// <summary>The size of a line can be negative.</summary>
    private static int Edge(VisuElement e, string position, string size) => Math.Max(Integer(e, position), Integer(e, position) + Integer(e, size));

    /// <summary>XAE stores the centre also when it is just the middle of the element.</summary>
    private static bool IsMiddle(VisuElement e, VisuMember m) => m.Property?.Path switch
    {
        "Center.X" => m.Value == $"{Integer(e, Box[0]) + (Integer(e, Box[2]) / 2)}",
        "Center.Y" => m.Value == $"{Integer(e, Box[1]) + (Integer(e, Box[3]) / 2)}",
        _ => false,
    };

    private static string Title(VisuElement e) =>
        $"{e.Uid}  {e.Type}{(e.Known ? "" : " (type not supported)")}  \"{e.Name}\"  x={e.Value(Box[0]) ?? "?"} y={e.Value(Box[1]) ?? "?"} "
        + $"width={e.Value(Box[2]) ?? "?"} height={e.Value(Box[3]) ?? "?"}\n";

    private static string Format(VisuElement e, bool includeAll)
    {
        var text = new StringBuilder(Title(e));
        foreach (var m in e.Members)
        {
            if (Box.Contains(m.Property?.Path) || (m.Id == VisuMap.ShapeId && e.Known) || m.Id is FrameReferences or FirstFrameReference
                || (!includeAll && (m.IsDefault || m.Property is { Path: null } || IsMiddle(e, m))))
            {
                continue;
            }

            text.Append("  ").Append(m.Property is null ? $"#{m.Id}" : m.Property.Path ?? $"#{m.Id} {m.Property.Node}").Append(" = ").Append(m.Value)
                .Append(m.Property is { Verified: false, Path: not null } ? ReadOnlyMark : "").Append('\n');
        }

        foreach (var line in e.References.Select(r => $"Frame reference: {r.Name}{(r.Parameters.Count > 0 ? $"({string.Join(", ", r.Parameters)})" : "")}")
                     .Concat(e.References.SelectMany(r => r.Details).Where(d => d.Disagree is not null).Select(d => $"(parameter {d.Name}: the places disagree, {d.Disagree})"))
                     .Concat(e.Inputs)
                     .Concat(e.Actions.Select(a => a.Text))
                     .Concat(e.Notes.Select(n => $"({n})")))
        {
            text.Append("  ").Append(line).Append('\n');
        }

        return text.ToString();
    }

    // ---- reading an element

    private static VisuElement Read(XElement e, string uid)
    {
        var typeName = Unquote(Member(e, "VisualElementTypeName")?.Value);
        var members = MembersOf(e).ToList();
        var byId = new Dictionary<long, XElement>();
        foreach (var member in members)
        {
            byId.TryAdd(Id(member), member);
        }

        var type = VisuMap.Find(typeName, byId.TryGetValue(VisuMap.ShapeId, out var shape) ? Unquote(Member(shape, "Value")?.Value) : null);
        var parameters = new HashSet<long>();
        var references = References(e, byId, parameters);
        var notes = new List<string>();
        if (Items(Member(e, "Elements")).Any() || Member(e, "SubElements")?.HasElements == true)
        {
            notes.Add("contains elements of its own, not shown");
        }

        return new VisuElement(
            uid,
            type?.Type ?? typeName,
            type is not null,
            Unquote(Member(e, "VisualElementName")?.Value),
            members.Where(m => !parameters.Contains(Id(m))).Select(m => ReadMember(m, type)).ToList(),
            references,
            Items(Member(e, "ConfiguredComplexInputs")).SelectMany(Inputs).ToList(),
            notes,
            ActionsOf(e));
    }

    /// <summary>
    /// The dictionary holds an event name, then an array of actions, and so on. An array of one kind names the kind in cet, a
    /// mixed one names it in t of each item (PROBES, M22 N1).
    /// </summary>
    internal static List<VisuAction> ActionsOf(XElement e)
    {
        var actions = new List<VisuAction>();
        var items = Member(e, "VisualElementInputActions")?.Elements().ToList() ?? [];
        for (var i = 0; i + 1 < items.Count; i += 2)
        {
            var name = Unquote(items[i].Value);
            var array = items[i + 1];
            foreach (var item in array.Elements())
            {
                actions.Add(Action(name, (string?)item.Attribute("t") ?? (string?)array.Attribute("cet") ?? "?", item));
            }
        }

        return actions;
    }

    private static VisuAction Action(string name, string type, XElement item)
    {
        var start = $"Action {name}: ";
        switch (type.Split('_')[0])
        {
            case "ChangeVisuInputAction":
                var how = Plain(Member(item, "Type")?.Value ?? "");
                var target = Unquote(Member(item, "Assign33")?.Value);
                var expression = Unquote(Member(item, "AssignExpr")?.Value);
                return how switch
                {
                    "Assignment" => new(name, VisuAction.ChangePage, target, null, $"{start}change shown visualization to {target}"),
                    "AssignExpression" => new(name, VisuAction.ChangePage, null, expression, $"{start}change shown visualization to the name in {expression}"),
                    _ => new(name, VisuAction.ChangePage, null, null, $"{start}change shown visualization, {how}"),
                };
            case "STSnippetInputAction":
                var code = Unquote(Member(item, "STSnippet")?.Value).ReplaceLineEndings("\\n");
                return new(name, "ExecuteST", null, null, $"{start}execute ST code: {code}");
            default:
                var values = item.Descendants("v").Where(v => v.Attribute("n") is not null).Select(v => $"{(string?)v.Attribute("n")}={Plain(v.Value)}");
                return new(name, type, null, null, $"{start}{type} ({string.Join(", ", values)})");
        }
    }

    private static VisuMember ReadMember(XElement member, VisuType? type)
    {
        var id = Id(member);
        var property = VisuMap.Property(type, id);
        var value = Member(member, "Value");
        var plain = Plain(Unquote(value?.Value));
        var isDefault = value?.Name.LocalName == "v" && property is not null
            && (property.Kind == "expression" ? plain is "" or VisuEditor.SameAsInput : plain == property.Default);
        // A colour of its own is stored as a plain number, one of the style with its name.
        var shown = property is { Kind: not "real", Path: { } path } && (path.StartsWith("Colors.", StringComparison.Ordinal) || path == "Text properties.Font.Color") && value?.Name.LocalName == "v"
            && long.TryParse(plain, CultureInfo.InvariantCulture, out var argb)
                ? $"#{unchecked((uint)argb):X8}"
                : Show(value);
        return new VisuMember(id, property, shown, isDefault);
    }

    /// <summary>The value as a person reads it: numbers without their type letter, texts in quotes, colours with their name.</summary>
    private static string Show(XElement? value)
    {
        switch (value?.Name.LocalName)
        {
            case null or "n":
                return "null";
            case "v":
                return Plain(value.Value);
            case "o" when Expression(value) is { } expression:
                // The size of a font is in pixels unless the user chose points.
                return Unquote(Member(value, "Unit")?.Value) is { Length: > 0 } unit and not "px" ? $"\"{expression}\" [{unit}]" : $"\"{expression}\"";
        }

        if (Items(value).ToList() is [var only])
        {
            switch ((string?)value.Attribute("cet"))
            {
                case "NamedStyleColor":
                    return Color(only);
                case "NamedStyleFont":
                    return $"{Unquote(Member(only, "FontName")?.Value)} {Member(only, "FontSize")?.Value} ({Unquote(Member(only, "CanonicalName")?.Value)}), "
                        + Color(Member(only, "NamedColor"));
            }
        }

        return $"({(string?)value.Attribute("cet") ?? (string?)value.Attribute("t")}, not shown)";
    }

    private static string Color(XElement? color) =>
        Member(color, "Color") is { } argb && int.TryParse(argb.Value, CultureInfo.InvariantCulture, out var number)
            ? $"#{number:X8}{(Unquote(Member(color, "CanonicalName")?.Value) is { Length: > 0 } name ? $" ({name})" : "")}"
            : "null";

    private static string Plain(string value) => Integer().Match(value) is { Success: true } m ? m.Groups[1].Value : value;

    /// <summary>
    /// The references are a tree of type nodes. A parameter stands in the tree, in the member of the first reference and in a
    /// member of its own whose id is the id of its node (dev/PROBES.md, I2). The tree holds the value only after OK in the dialog.
    /// </summary>
    private static List<VisuReference> References(XElement e, Dictionary<long, XElement> members, HashSet<long> parameterIds)
    {
        var references = new List<VisuReference>();
        var first = members.TryGetValue(FirstFrameReference, out var node0) ? Member(node0, "Value") : null;
        var nodes = FrameNodes(members).ToList();
        foreach (var node in nodes)
        {
            var details = new List<VisuFrameParameter>();
            foreach (var parameter in Items(Member(node, "TypeNodeChildren")))
            {
                var id = Number64(Member(parameter, "TypeNodeIdLong"));
                parameterIds.Add(id);
                var name = Unquote(Member(parameter, "TypeNodeName")?.Value);
                var tree = ValueOfNode(parameter);
                var own = members.TryGetValue(id, out var member) ? Unquote(Member(member, "Value")?.Value) : null;
                var copy = nodes.Count == 1 && first is not null
                    ? Items(Member(first, "TypeNodeChildren")).FirstOrDefault(p => Unquote(Member(p, "TypeNodeName")?.Value) == name)
                    : null;
                var inCopy = copy is null ? null : ValueOfNode(copy);
                var disagree = (copy is null && first is not null && nodes.Count == 1) ? "the member of the reference has no such parameter"
                    : copy is not null && inCopy != own ? $"'{inCopy ?? "(none)"}' in the member of the reference, '{own ?? "(none)"}' in its own member"
                    : tree is not null && tree != (own ?? inCopy) ? $"'{tree}' in the tree, '{own ?? inCopy ?? "(none)"}' in the members"
                    : null;
                details.Add(new VisuFrameParameter(name, Member(parameter, "Flags")?.Value == "2L", Unquote(Member(Member(parameter, "TypeNodeType"), "QualifiedName")?.Value),
                    own ?? inCopy ?? tree, disagree));
            }

            references.Add(new VisuReference(Unquote(Member(node, "VisNodeRefs33")!.Value), details.Select(d => d.ToString()).ToList()) { Details = details });
        }

        // Second place of the same names; kept in case the tree has another form.
        foreach (var name in Member(Member(e, "VisualElementFrameInformation"), "ContainedVisualizations33")?.Elements("v").Select(v => Unquote(v.Value)) ?? [])
        {
            if (!references.Any(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                references.Add(new VisuReference(name, []));
            }
        }

        return references;
    }

    /// <summary>The value of a parameter node, null for none.</summary>
    private static string? ValueOfNode(XElement parameter) =>
        Member(parameter, "BasicTypeNodeValue") is { Name.LocalName: "v" } v ? Unquote(v.Value) : null;

    private static IEnumerable<string> Inputs(XElement input)
    {
        var signature = Unquote(Member(input, "SignatureName")?.Value);
        var kind = InputKind(signature);
        foreach (var member in MembersOf(input))
        {
            var id = Id(member);
            var value = Member(member, "Value");
            yield return "Input configuration." + (kind, id) switch
            {
                (not null, InputVariable) => $"{kind}.Variable = {Show(value)}",
                (not null, TapFalse) => $"{kind}.Tap FALSE = {Show(value)}",
                _ => $"{kind ?? signature}.#{id} = {Show(value)}",
            };
        }
    }

    // ---- XML archive: <o> object, <l> or <a> list, <d> dictionary, <v> value, <n> null; the attribute n is the name

    private static XElement? Member(XElement? parent, string name) => parent?.Elements().FirstOrDefault(e => (string?)e.Attribute("n") == name);

    private static IEnumerable<XElement> Items(XElement? list) => list?.Elements("o") ?? [];

    private static IEnumerable<XElement> MembersOf(XElement owner) => Items(Member(Member(owner, "VisualElemMemberList"), "VisualElemMemberList"));

    private static long Id(XElement member) => Number64(Member(member, "Id"));

    private static long Number64(XElement? value) =>
        value is not null && long.TryParse(value.Value.TrimEnd('L', 'U'), CultureInfo.InvariantCulture, out var number) ? number : 0;

    private static string Unquote(string? value) => value is null ? "" : value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1] : value;
}
