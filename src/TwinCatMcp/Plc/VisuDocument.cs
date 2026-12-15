using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace TwinCatMcp.Plc;

/// <summary>A member with its value as shown to the model. Property is null for an id that no known type has.</summary>
public sealed record VisuMember(long Id, VisuProperty? Property, string Value, bool IsDefault);

/// <summary>A visualization shown in a frame, with the variables passed to it.</summary>
public sealed record VisuReference(string Name, IReadOnlyList<string> Parameters);

/// <param name="Uid">VisualElementIdentifier such as GenElemInst_2, or the GUID when that is not unique in the visualization.</param>
/// <param name="Type">Name in visu-map.json, or the type name of the file for an unknown element.</param>
/// <param name="Known">False for a type that visu-map.json does not have.</param>
/// <param name="Name">Name shown in the element list of XAE, not always unique.</param>
/// <param name="Members">Member list in file order, without the parameters of frames.</param>
/// <param name="References">Visualizations shown in a frame.</param>
/// <param name="Inputs">Configured input actions, e.g. "Input configuration.Tap.Variable = MAIN.bOn".</param>
/// <param name="Notes">Content that is in the file and not shown.</param>
public sealed record VisuElement(
    string Uid, string Type, bool Known, string Name, IReadOnlyList<VisuMember> Members, IReadOnlyList<VisuReference> References,
    IReadOnlyList<string> Inputs, IReadOnlyList<string> Notes)
{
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

    /// <summary>Places that contain the word in a variable, reference or the interface. Labels and element names do not count.</summary>
    public IEnumerable<string> Mentions(Regex word)
    {
        if (word.IsMatch(Interface))
        {
            yield return "interface";
        }

        for (var i = 0; i < _elements.Count; i++)
        {
            var labels = MembersOf(_elements[i]).Where(m => Id(m) is StaticText or StaticTooltip).ToHashSet();
            if (_elements[i].Descendants("v").Any(v =>
                    (string?)v.Attribute("n") is null or "Value" or "BasicTypeNodeValue" or "VisNodeRefs33" && !labels.Contains(v.Parent!) && word.IsMatch(v.Value)))
            {
                yield return $"{Elements[i].Uid} ({Elements[i].Type})";
            }
        }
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
                     .Concat(e.Inputs)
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

        if (Member(e, "VisualElementInputActions")?.HasElements == true)
        {
            notes.Add("has input actions such as OnMouseClick, not shown");
        }

        return new VisuElement(
            uid,
            type?.Type ?? typeName,
            type is not null,
            Unquote(Member(e, "VisualElementName")?.Value),
            members.Where(m => !parameters.Contains(Id(m))).Select(m => ReadMember(m, type)).ToList(),
            references,
            Items(Member(e, "ConfiguredComplexInputs")).SelectMany(Inputs).ToList(),
            notes);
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
        var shown = property?.Path is { } path && (path.StartsWith("Colors.", StringComparison.Ordinal) || path == "Text properties.Font.Color") && value?.Name.LocalName == "v"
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

    /// <summary>The references are a tree of type nodes. The value of a parameter is a member with the id of its node.</summary>
    private static List<VisuReference> References(XElement e, Dictionary<long, XElement> members, HashSet<long> parameterIds)
    {
        var references = new List<VisuReference>();
        var tree = members.TryGetValue(FrameReferences, out var root) ? root.Descendants("v") : [];
        foreach (var node in tree.Where(v => (string?)v.Attribute("n") == "VisNodeRefs33").Select(v => v.Parent!))
        {
            var parameters = new List<string>();
            foreach (var parameter in Items(Member(node, "TypeNodeChildren")))
            {
                var id = Number64(Member(parameter, "TypeNodeIdLong"));
                parameterIds.Add(id);
                var value = (members.TryGetValue(id, out var member) ? Member(member, "Value") : null) ?? Member(parameter, "BasicTypeNodeValue");
                parameters.Add($"{Unquote(Member(parameter, "TypeNodeName")?.Value)} := {(value is null || value.Name.LocalName == "n" ? "?" : Unquote(value.Value))}");
            }

            references.Add(new VisuReference(Unquote(Member(node, "VisNodeRefs33")!.Value), parameters));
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

    private static IEnumerable<string> Inputs(XElement input)
    {
        var signature = Unquote(Member(input, "SignatureName")?.Value);
        var kind = signature switch
        {
            "Visu_TapInput" => "Tap",
            "Visu_ToggleInput" => "Toggle",
            _ => null,
        };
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
