using System.Text;

namespace TwinCatMcp.Plc;

/// <summary>The parameters of a new frame: the interface of the target with the TypeClass of each parameter, and the values by name.</summary>
public sealed record NewFrameParameters(IReadOnlyList<(VisuParameter Parameter, string TypeClass)> Interface, IReadOnlyDictionary<string, string?> Values);

/// <summary>
/// Frames with parameters (SPEC_0_6 8.3 rules 10 - 13, dev/PROBES.md I2 - I4). A parameter stands in three places: a node in the
/// tree of member 363316305, the same node with its value in member 2473092364, and a member of its own whose id is the CRC-32
/// of "m_References.pReferences.[0].name".
/// </summary>
public sealed partial class VisuEditor
{
    internal const long FrameReferences = 363316305;
    internal const long FirstReference = 2473092364;

    /// <summary>A member of the frame template that XAE sets to false on every save (I3).</summary>
    private const long FrameFlag = 1013868361;

    private const string NoValue = "<n n=\"BasicTypeNodeValue\" />";

    /// <summary>The id of the node of a parameter of the first reference, which is also the id of its own member.</summary>
    public static long ParameterId(string name) => Crc32(Encoding.UTF8.GetBytes($"m_References.pReferences.[0].{name}"));

    /// <summary>CRC-32 as zlib computes it (polynomial 0xEDB88320).</summary>
    internal static uint Crc32(byte[] bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }

    /// <summary>
    /// Sets values of parameters of an existing frame. targetInterface is the interface of the visualization it shows; the frame
    /// must have the same parameters, otherwise the user has to update the frame references in XAE first.
    /// </summary>
    public void SetParameters(string element, IReadOnlyDictionary<string, string?> values, IReadOnlyList<VisuParameter> targetInterface, string target)
    {
        var index = Find(element);
        var frame = _before.Elements[index];
        var reference = WritableReference(frame);
        if (!reference.Name.Equals(target, StringComparison.OrdinalIgnoreCase))
        {
            throw new ToolException($"The frame '{frame.Name}' shows {reference.Name}, not {target}; the reference of a frame is not changed. Nothing was changed.");
        }

        var parameters = reference.Details;
        if (parameters.Count != targetInterface.Count
            || parameters.Zip(targetInterface).Any(p => !p.First.Name.Equals(p.Second.Name, StringComparison.OrdinalIgnoreCase) || p.First.InOut != p.Second.InOut
                || !VisuFrames.QualifiedName(p.First.Type).Equals(VisuFrames.QualifiedName(p.Second.Type), StringComparison.OrdinalIgnoreCase)))
        {
            throw new ToolException($"The parameters of '{frame.Name}' ({string.Join(", ", parameters.Select(p => $"{p.Name} : {p.Type}"))}) do not match the interface of "
                + $"{reference.Name} ({string.Join(", ", targetInterface.Select(p => $"{p.Name} : {p.Type}"))}). The user updates the frame references in XAE first. Nothing was changed.");
        }

        var treeHasValues = TreeNodes(XmlSpan.Parse(_elements[index])).Any(n => n.Child("BasicTypeNodeValue")?.Tag == "v");
        foreach (var (name, value) in values)
        {
            var parameter = parameters.FirstOrDefault(p => p.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new ToolException($"{reference.Name} has no parameter '{name}'. Parameters: {string.Join(", ", parameters.Select(p => p.Name))}. Nothing was changed.");
            var text = value is null ? null : SingleLine(parameter.Name, value).Trim();
            if (string.IsNullOrEmpty(text) && parameter.InOut)
            {
                throw new ToolException($"The VAR_IN_OUT {parameter.Name} must have a value: XAE does not build a frame without it. Nothing was changed.");
            }

            _elements[index] = SetParameter(_elements[index], frame.Name, parameter.Name, string.IsNullOrEmpty(text) ? null : text, treeHasValues, parameters.Select(p => p.Name).ToList());
        }
    }

    /// <summary>The only reference of a frame whose places agree, or a refusal (rules 6 and 11).</summary>
    private static VisuReference WritableReference(VisuElement frame)
    {
        if (frame.Type != "Frame")
        {
            throw new ToolException($"'{frame.Name}' is a {frame.Type}, not a Frame. Nothing was changed.");
        }

        if (frame.References is not [var reference])
        {
            throw new ToolException(frame.References.Count == 0
                ? $"The frame '{frame.Name}' shows no visualization. Nothing was changed."
                : $"The frame '{frame.Name}' shows several visualizations ({string.Join(", ", frame.References.Select(r => r.Name))}); this server only reads such a frame. Nothing was changed.");
        }

        if (reference.Details.FirstOrDefault(d => d.Disagree is not null) is { } wrong)
        {
            throw new ToolException($"The frame '{frame.Name}' holds different values for the parameter {wrong.Name}: {wrong.Disagree}. This server only reads it; the user corrects it in XAE. Nothing was changed.");
        }

        return reference;
    }

    /// <summary>Why rename_symbol cannot change a value of the frame, or null.</summary>
    internal static string? FrameBlocked(VisuElement frame) =>
        frame.References.Count > 1 ? "a frame with several references, which this server only reads"
        : frame.References.SelectMany(r => r.Details).FirstOrDefault(d => d.Disagree is not null) is { } wrong ? $"the places of the parameter {wrong.Name} disagree: {wrong.Disagree}"
        : null;

    /// <summary>A name in the values of the parameters of a frame, in all their places (rule 5). Counted once per value.</summary>
    private int RenameInFrame(int index, string oldName, string newName)
    {
        var frame = _before.Elements[index];
        if (frame.Type != "Frame" || FrameBlocked(frame) is not null || frame.References is not [var reference])
        {
            return 0;
        }

        var count = 0;
        var tree = TreeNodes(XmlSpan.Parse(_elements[index])).Any(n => n.Child("BasicTypeNodeValue")?.Tag == "v");
        var order = reference.Details.Select(p => p.Name).ToList();
        foreach (var parameter in reference.Details.Where(p => p.Value is not null))
        {
            if (StLexer.Find(parameter.Value!, oldName).Count() is var found and > 0)
            {
                count += found;
                _elements[index] = SetParameter(_elements[index], frame.Name, parameter.Name, StLexer.Replace(parameter.Value!, oldName, newName), tree, order);
            }
        }

        return count;
    }

    /// <summary>
    /// One value in all its places. order is the order of the parameters, for the place of a new member. A place that is missing
    /// is refused with a ToolException before anything is changed (SPEC_0_7 2.2 rule 4).
    /// </summary>
    private string SetParameter(string text, string frame, string name, string? value, bool tree, IReadOnlyList<string> order)
    {
        var xml = value is null ? NoValue : $"<v n=\"BasicTypeNodeValue\">{Quote(value)}</v>";
        var copy = Members(XmlSpan.Parse(text)).FirstOrDefault(m => Number(m.Child("Id")) == FirstReference)?.Child("Value")
            ?? throw Missing(frame, name, $"the member {FirstReference} (the copy of the reference node)");
        var copied = copy.Child("TypeNodeChildren")?.Children.FirstOrDefault(n => Plain(n.Child("TypeNodeName")) == name)?.Child("BasicTypeNodeValue")
            ?? throw Missing(frame, name, $"the node of {name} in the member {FirstReference}");
        text = copied.Replace(xml);
        if (tree)
        {
            var node = TreeNodes(XmlSpan.Parse(text)).FirstOrDefault(n => Plain(n.Child("TypeNodeName")) == name)?.Child("BasicTypeNodeValue")
                ?? throw Missing(frame, name, $"the node of {name} in the tree of the member {FrameReferences}");
            text = node.Replace(xml);
        }

        var id = ParameterId(name);
        if (Find(text, id) is { } own)
        {
            return value is null ? own.Remove()
                : (own.Child("Value") ?? throw Missing(frame, name, $"the value of the member {id}")).Replace($"<v n=\"Value\">{Quote(value)}</v>");
        }

        if (value is null)
        {
            return text;
        }

        // After the members of the parameters before it, or after the flag, where XAE has them (I2).
        var members = Members(XmlSpan.Parse(text));
        var before = order.TakeWhile(n => n != name).Select(ParameterId).ToHashSet();
        var after = members.LastOrDefault(m => before.Contains(Number(m.Child("Id")))) ?? members.FirstOrDefault(m => Number(m.Child("Id")) == IsStatic) ?? members[^1];
        return text.Insert(after.LineEnd, Member(after.Indent, id, $"<v n=\"Value\">{Quote(value)}</v>"));
    }

    private static ToolException Missing(string frame, string parameter, string place) =>
        new($"The frame '{frame}' lacks {place}, a place of the parameter {parameter} that XAE writes when it saves a frame. Nothing was changed. "
            + "Ask the user to open the frame in XAE, press OK in its parameter dialog (Frame configuration) and save once.");

    /// <summary>The parameter nodes of the first reference in the tree of member 363316305.</summary>
    private static List<XmlSpan> TreeNodes(XmlSpan element) => FirstTreeReference(element)?.Child("TypeNodeChildren")?.Children ?? [];

    private static XmlSpan? FirstTreeReference(XmlSpan element) =>
        Members(element).FirstOrDefault(m => Number(m.Child("Id")) == FrameReferences)?.Child("Value")?.Child("TypeNodeChildren")?.Children
            .FirstOrDefault(c => c.Child("ChildTemplate") is not null)?.Child("TypeNodeChildren")?.Children.FirstOrDefault();

    /// <summary>
    /// A frame of the template with its parameters, as XAE saves it (rule 13): the nodes in the tree without values, the member
    /// 2473092364 with them, a member per assigned parameter after the flag, IsStatic true and the template's flag false. Works on
    /// the template text, whose type names UseTypes turns into those of the file.
    /// </summary>
    private string NewFrame(string text, NewFrameParameters? parameters)
    {
        var list = FirstTreeReference(XmlSpan.Parse(text))?.Child("TypeNodeChildren")
            ?? throw new InvalidOperationException("The frame template has no reference node.");
        var items = parameters?.Interface ?? [];
        var values = parameters?.Values ?? new Dictionary<string, string?>();
        if (items.Count > 0)
        {
            var inner = list.Indent + "  ";
            var nodes = string.Concat(items.Select((p, i) => ParameterNode(i, p.Parameter, p.TypeClass, null, inner)));
            text = list.Replace($"<l n=\"TypeNodeChildren\" t=\"ArrayList\" cet=\"BasicTypeNode\">{_newLine}{nodes}{list.Indent}</l>");
        }

        // The member 2473092364: the node of the reference with the values.
        var node = FirstTreeReference(XmlSpan.Parse(text))!;
        var flag = Find(text, IsStatic) ?? throw new InvalidOperationException("The frame template has no IsStatic member.");
        var indent = flag.Indent + "  ";
        var lines = text[node.LineStart..node.LineEnd].Split(_newLine)[..^1];
        var shift = indent.Length - node.Indent.Length;
        var copy = lines.Select((l, i) => i == 0 ? $"{indent}<o n=\"Value\" t=\"VisualizationNode\">" : shift >= 0 ? new string(' ', shift) + l : l[-shift..]).ToList();
        var copyText = string.Concat(copy.Select(l => l + _newLine));
        foreach (var (parameter, _) in items)
        {
            if (values.TryGetValue(parameter.Name, out var value) && value is not null)
            {
                var at = copyText.IndexOf($"<v n=\"TypeNodeName\">\"{parameter.Name}\"</v>", StringComparison.Ordinal);
                var empty = copyText.LastIndexOf(NoValue, at, StringComparison.Ordinal);
                copyText = string.Concat(copyText.AsSpan(0, empty), $"<v n=\"BasicTypeNodeValue\">{Quote(value)}</v>", copyText.AsSpan(empty + NoValue.Length));
            }
        }

        // The template holds the member empty, as XAE saves a frame: a second one breaks the build (dev/PROBES.md I3).
        var member = $"{flag.Indent}<o>{_newLine}{indent}<v n=\"Id\">{FirstReference}L</v>{_newLine}{copyText}{flag.Indent}</o>{_newLine}";
        text = Find(text, FirstReference) is { } template
            ? string.Concat(text.AsSpan(0, template.LineStart), member, text.AsSpan(template.LineEnd))
            : text.Insert(flag.LineStart, member);
        text = SetStatic(text, IsStatic, "<v n=\"Value\">true</v>");
        flag = Find(text, IsStatic)!;
        var own = string.Concat(items.Where(p => values.GetValueOrDefault(p.Parameter.Name) is not null)
            .Select(p => Member(flag.Indent, ParameterId(p.Parameter.Name), $"<v n=\"Value\">{Quote(values[p.Parameter.Name]!)}</v>")));
        text = text.Insert(flag.LineEnd, own);
        return ValueOf(text, FrameFlag) is null ? text : SetStatic(text, FrameFlag, "<v n=\"Value\">false</v>");
    }

    /// <summary>A parameter node as XAE writes it (I2). Type names are those of the template.</summary>
    private string ParameterNode(int index, VisuParameter parameter, string typeClass, string? value, string indent)
    {
        string[] rows =
        [
            "<o>", $"  <v n=\"Flags\">{(parameter.InOut ? 2 : 1)}L</v>", "  " + (value is null ? NoValue : $"<v n=\"BasicTypeNodeValue\">{Quote(value)}</v>"),
            "  <v n=\"BasicTypeNodeAcceptsExpression\">true</v>", "  <n n=\"BasicTypeNodeFastAccess\" />", "  <a n=\"BasicTypeNodeEnumValues\" et=\"String\" />",
            "  <n n=\"EnumValueDisplayTextIds\" />", "  <n n=\"EnumValueVisibilityAttributeValues\" />", "  <n n=\"EnumValueLibraryId\" />",
            "  <n n=\"DynamicEnumMemberVisibilityCheckerTypeGuid\" />", "  <l n=\"TypeNodeChildren\" t=\"ArrayList\" />",
            "  <o n=\"TypeNodeType\" t=\"TypeNodeType\">", $"    <v n=\"TypeClass\" t=\"TypeClass\">{typeClass}</v>", $"    <v n=\"QualifiedName\">{Quote(VisuFrames.QualifiedName(parameter.Type))}</v>",
            $"    <v n=\"Name\">{Quote(VisuFrames.QualifiedName(parameter.Type))}</v>", "  </o>", $"  <v n=\"TypeNodeName\">{Quote(parameter.Name)}</v>",
            "  <o n=\"TypeNodeAttributes\" t=\"TypeNodeAttributes2\">", "    <v n=\"AttrFlags\">0UL</v>", "    <d n=\"TypeNodeAttributesData\" t=\"CaseInsensitiveHashtable\" />",
            "    <v n=\"ConvDone\">true</v>", "  </o>", $"  <v n=\"TypeNodeId\" t=\"Int16\">{255 + index}</v>", $"  <v n=\"TypeNodeIdLong\">{ParameterId(parameter.Name)}L</v>",
            "  <n n=\"LibraryId\" />", "  <n n=\"DisplayTextId\" />", "  <n n=\"DescriptionTextID\" />", "  <v n=\"DescriptionUseParent\">false</v>", "</o>",
        ];
        return string.Concat(rows.Select(r => indent + r + _newLine));
    }

    /// <summary>Replaces the interface of the visualization (rule 1). The last line, END_VAR with id 1, stays; new lines get ids from UniqueIdGenerator (I1).</summary>
    public void SetInterface(IReadOnlyList<string> lines)
    {
        var textLines = Content(_text).Child("TextDocument")?.Child("TextLines")
            ?? throw new ToolException("The visualization has no interface of a known form. Nothing was changed.");
        var last = textLines.Children.LastOrDefault();
        var keepLast = last is not null && Plain(last.Child("Text")) == "END_VAR" && lines.Count > 0 && lines[^1] == "END_VAR";
        var body = keepLast ? lines.Take(lines.Count - 1).ToList() : lines.ToList();
        var id = Counter("UniqueIdGenerator");
        var indent = textLines.Indent + "  ";
        var xml = new StringBuilder($"<a n=\"TextLines\" cet=\"TextLine\">{_newLine}");
        foreach (var line in body)
        {
            id++;
            xml.Append($"{indent}<o>{_newLine}{indent}  <v n=\"Id\">{id}L</v>{_newLine}{indent}  <n n=\"Tag\" />{_newLine}{indent}  <v n=\"Text\">{Quote(line)}</v>{_newLine}{indent}</o>{_newLine}");
        }

        if (keepLast)
        {
            xml.Append(_text[last!.LineStart..last.LineEnd]);
        }

        _text = textLines.Replace(xml.Append($"{textLines.Indent}</a>").ToString());
        SetCounter("UniqueIdGenerator", id);
    }
}
