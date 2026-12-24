using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace TwinCatMcp.Plc;

/// <summary>New element as the tool gets it.</summary>
public sealed record NewVisuElement(
    string Type, int X, int Y, int Width, int Height, string? Name = null, string? Text = null, IReadOnlyDictionary<string, string?>? Props = null,
    NewVisuAction? Action = null, NewFrameParameters? Parameters = null);

/// <summary>A change of page as the tool gets it: a fixed target or an expression, which the tool has checked against the project.</summary>
public sealed record NewVisuAction(string Event, string Type, string? Visualization, string? VisualizationExpression);

/// <summary>
/// Changes the text of a .TcVIS file. Only the named values change, everything else stays byte for byte. The forms of the
/// values and the places of new members are those seen in files of XAE 4024.78 (dev/PROBES.md, V6 and M17).
/// </summary>
public sealed partial class VisuEditor
{
    /// <summary>Path that only a new frame takes: the visualization it shows.</summary>
    public const string FrameReference = "Frame reference";

    /// <summary>Default of a toggle variable: the element uses the variable of its tap or toggle input.</summary>
    internal const string SameAsInput = "<toggle/tap variable>";

    private const string LineType = "Line";
    private const string Tap = "Input configuration.Tap.Variable";
    private const string Toggle = "Input configuration.Toggle.Variable";
    private const string ReferencePlaceholder = "VIS_Reference";

    private const string ClickEvent = "OnMouseClick";
    private const string NoActions = "<d n=\"VisualElementInputActions\" t=\"Hashtable\" />";

    /// <summary>Types of the form that XAE 4024.78 writes for a change of page (PROBES, M22 N1).</summary>
    private static readonly (string Name, string Definition)[] ActionTypes =
    [
        ("ChangeVisuInputAction", "{b4c3a27b-74e5-4a67-bfa9-12f8c8cda31f}"),
        ("ChangeVisuType", "{a418300c-fdec-47d4-86a4-53b5a5f941fa}"),
        ("IInputAction[]", "_3S.CoDeSys.VisualElem.IInputAction[], VisualElem, Version=3.5.13.0, Culture=neutral, PublicKeyToken=null"),
    ];

    private const long TextId = VisuTextIds.TextId;
    private const long ToggleColor = 1999528970;

    /// <summary>The value of a bar display or meter (m_pVariable..RealValue, PROBES E1, E2).</summary>
    private const long MeasuredValue = 2216112;

    /// <summary>The value in the templates of bar display and meters, where XAE has the member (PROBES E3).</summary>
    private const string ValuePlaceholder = "<value>";

    /// <summary>Types without a tap or toggle input: none was probed for them.</summary>
    private static readonly HashSet<string> WithoutInputs = new(StringComparer.OrdinalIgnoreCase) { "Lamp", "BarDisplay", "Meter180", "Meter", TableType };

    /// <summary>When true, the compiler ignores every variable of the element without a message.</summary>
    internal const long IsStatic = 2597686782;

    /// <summary>Colours with a name in the style of XAE. Any other name gives a compiler warning.</summary>
    private static readonly Dictionary<string, int> Colors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Red"] = -65536, ["Green"] = -16711936, ["Blue"] = -16776961, ["Yellow"] = -256,
    };

    /// <summary>Types of values without a type attribute, by their form.</summary>
    private static readonly (Regex Form, string Definition)[] PlainTypes =
    [
        (new(@">-?\d+<"), "System.Int32"), (new(@">\d+U<"), "System.UInt32"), (new(@">-?\d+L<"), "System.Int64"), (new(@">\d+UL<"), "System.UInt64"),
        (new(">(true|false)<"), "System.Boolean"), (new(">\""), "System.String"), (new(@">\{"), "System.Guid"),
    ];

    private static readonly Lazy<string> Templates = new(() =>
    {
        using var stream = typeof(VisuEditor).Assembly.GetManifestResourceStream("TwinCatMcp.Resources.visu-templates.TcVIS")
            ?? throw new InvalidOperationException("Resource visu-templates.TcVIS is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    private readonly VisuTexts _texts;
    private readonly string _newLine;
    private readonly VisuDocument _before;
    private readonly List<string> _elements;
    private readonly Dictionary<string, string> _types;
    private string _text;

    public VisuEditor(string text, VisuTexts texts)
    {
        _before = VisuDocument.Parse(text);
        _texts = texts;
        _text = text.TrimStart('\uFEFF');
        _newLine = _text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        _elements = ElementsOf(_text);
        _types = TypesOf(_text);
    }

    [GeneratedRegex(@"^#(?:[0-9A-Fa-f]{2})?[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColor();

    [GeneratedRegex(@"(?<= (?:t|cet|et|ckt|cvt)="")[^""]+(?="")")]
    private static partial Regex TypeAttribute();

    /// <summary>Lines with a name of their own. XAE opens them in a project but does not import them, so it refuses the whole visualization.</summary>
    public static IReadOnlyList<string> NamedLines(string text) =>
        VisuDocument.Parse(text).Elements.Where(e => e.Type == LineType && e.Name != LineType).Select(e => $"{e.Uid} ({e.Name})").ToList();

    /// <summary>The whole new text with byte order mark.</summary>
    public string Result()
    {
        WriteElements();
        WriteSize();
        WriteTypes();
        return "\uFEFF" + _text;
    }

    // ---- changes

    public void Update(string element, IReadOnlyDictionary<string, string?> props)
    {
        var index = Find(element);
        if (props.Count == 0)
        {
            throw new ToolException($"No properties given for '{element}'. Nothing was changed.");
        }

        _elements[index] = Apply(_elements[index], TypeOf(_before.Elements[index]), props);
    }

    /// <summary>
    /// Puts another name in every place that can be written, see VisuDocument.Find. Returns the number of changed occurrences.
    /// </summary>
    public int Rename(string oldName, string newName, bool interfaceOnly = false)
    {
        var count = 0;
        var lines = Content(_text).Child("TextDocument")?.Child("TextLines")?.Children ?? [];
        var words = StLexer.Find(_before.Interface, oldName).ToList();
        if (words.Count > 0 && string.Concat(lines.Select(l => Plain(l.Child("Text")) + "\n")) != _before.Interface)
        {
            throw new ToolException("The interface of the visualization has an unknown form. Nothing was changed.");
        }

        // From the end, so that the places before stay valid.
        foreach (var line in words.GroupBy(w => w.Line).OrderByDescending(g => g.Key))
        {
            var field = lines[line.Key - 1].Child("Text")!;
            var text = Plain(field);
            foreach (var word in line.OrderByDescending(w => w.Column))
            {
                text = string.Concat(text.AsSpan(0, word.Column - 1), newName, text.AsSpan(word.Column - 1 + word.Text.Length));
                count++;
            }

            _text = string.Concat(_text.AsSpan(0, field.ContentStart), Quote(text), _text.AsSpan(field.ContentEnd));
        }

        for (var i = 0; i < _elements.Count && !interfaceOnly; i++)
        {
            if (!_before.Elements[i].Known)
            {
                continue;
            }

            var type = VisuMap.Get(_before.Elements[i].Type);
            var root = XmlSpan.Parse(_elements[i]);
            var values = Members(root).Where(m => VisuDocument.IsWritable(type, Number(m.Child("Id")))).Select(m => m.Child("Value"))
                .Concat((root.Child("ConfiguredComplexInputs")?.Children ?? [])
                    .Where(c => Plain(c.Child("SignatureName")) is "Visu_TapInput" or "Visu_ToggleInput")
                    .SelectMany(Members).Where(m => Number(m.Child("Id")) == VisuDocument.InputVariable).Select(m => m.Child("Value")))
                .Select(v => v?.Tag == "o" ? v.Child("Expression") : v)
                .OfType<XmlSpan>().Where(v => v.Tag == "v" && Plain(v) != SameAsInput)
                .OrderByDescending(v => v.Start).ToList();
            if (_before.Elements[i].HasOnlyChangePage && ActionItem(root)?.Child("AssignExpr") is { } expression)
            {
                values = values.Append(expression).OrderByDescending(v => v.Start).ToList();
            }

            foreach (var value in values)
            {
                var text = Plain(value);
                if (StLexer.Find(text, oldName).Count() is var found and > 0)
                {
                    count += found;
                    _elements[i] = string.Concat(_elements[i].AsSpan(0, value.ContentStart), Quote(StLexer.Replace(text, oldName, newName)), _elements[i].AsSpan(value.ContentEnd));
                }
            }

            count += RenameInFrame(i, oldName, newName);
            count += type.Type == TableType ? RenameInTable(i, oldName, newName) : 0;
        }

        return count;
    }

    /// <summary>
    /// Gives every static text the id that the texts decide (SPEC_0_6 section 4.2), also in elements of types that this
    /// server cannot change otherwise. Returns the number of changed elements.
    /// </summary>
    public int RenumberTexts()
    {
        var count = 0;
        for (var i = 0; i < _elements.Count; i++)
        {
            var changed = false;
            foreach (var (textMember, idMember, _) in VisuTextIds.TextMembers)
            {
                var members = Members(XmlSpan.Parse(_elements[i]));
                var text = Plain(members.FirstOrDefault(m => Number(m.Child("Id")) == textMember)?.Child("Value"));
                var id = Plain(members.FirstOrDefault(m => Number(m.Child("Id")) == idMember)?.Child("Value"));
                if (text.Length > 0 && id != _texts.IdOf(text))
                {
                    _elements[i] = SetTextId(_elements[i], text, idMember);
                    changed = true;
                }
            }

            count += changed ? 1 : 0;
        }

        return count;
    }

    /// <summary>Sets the change of page of an element, or removes it with null (SPEC_0_6 7.3).</summary>
    public void SetAction(string element, NewVisuAction? action)
    {
        var index = Find(element);
        var before = _before.Elements[index];
        TypeOf(before);
        _elements[index] = WithAction(_elements[index], before.Name, before.Actions, action);
    }

    /// <summary>Puts the new name in fixed targets of a change of page that still name the old one. Returns the number of changed elements.</summary>
    public int Retarget(string oldName, string newName)
    {
        var count = 0;
        for (var i = 0; i < _elements.Count; i++)
        {
            if (_before.Elements[i].HasOnlyChangePage && ActionItem(XmlSpan.Parse(_elements[i]))?.Child("Assign33") is { } target
                && Plain(target).Equals(oldName, StringComparison.OrdinalIgnoreCase))
            {
                _elements[i] = target.Replace($"<v n=\"Assign33\">{Quote(newName)}</v>");
                count++;
            }
        }

        return count;
    }

    public void Delete(IReadOnlyCollection<string> elements)
    {
        foreach (var index in elements.Select(e => Find(e)).Distinct().OrderDescending().ToList())
        {
            _elements.RemoveAt(index);
        }
    }

    /// <returns>The uid of the new element, which is on top of all others.</returns>
    public string Add(NewVisuElement element)
    {
        var type = VisuMap.Get(element.Type);
        if (type.Type != LineType && (element.Width < 1 || element.Height < 1))
        {
            throw new ToolException($"{type.Type}: width and height must be at least 1. Nothing was changed.");
        }

        var names = _elements.Select(e => Plain(XmlSpan.Parse(e).Child("VisualElementName"))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = element.Name?.Trim();
        if (type.Type == LineType)
        {
            // XAE does not import a line with any other name (PROBES M17). Several lines may have the same one.
            if (!string.IsNullOrEmpty(name) && name != LineType)
            {
                throw new ToolException("A Line cannot have a name of its own: XAE would not load it. Leave the name out and use the uid. Nothing was changed.");
            }

            name = LineType;
        }
        else if (type.Type == TableType)
        {
            // XAE builds a table with any other name to "At least one statement is expected" (PROBES, M31). Several may have it.
            if (!string.IsNullOrEmpty(name) && name != TableType)
            {
                throw new ToolException("A Table cannot have a name of its own: the build would fail. Leave the name out and use the uid. Nothing was changed.");
            }

            name = TableType;
        }
        else if (string.IsNullOrEmpty(name))
        {
            name = Enumerable.Range(0, int.MaxValue).Select(i => i == 0 ? type.Type : $"{type.Type}_{i}").First(n => !names.Contains(n));
        }
        else
        {
            Declarations.CheckName(name);
            if (names.Contains(name))
            {
                throw new ToolException($"An element with the name '{name}' already exists. Nothing was changed.");
            }
        }

        var template = VisuDocument.Parse(Templates.Value).Elements.Select((e, i) => (e.Type, i)).Single(e => e.Type == type.Type).i;
        var text = ElementsOf(Templates.Value.TrimStart('\uFEFF'))[template].Replace("\r\n", _newLine);
        var props = new Dictionary<string, string?>(element.Props ?? new Dictionary<string, string?>(), StringComparer.OrdinalIgnoreCase);
        if (element.Parameters is not null && type.Type != "Frame")
        {
            throw new ToolException("Parameters are only for a Frame. Nothing was changed.");
        }

        // A new frame is written as XAE saves it, with the parameters of its target (SPEC_0_6 8.3 rules 10 and 13).
        text = SetReference(UseTypes(type.Type == "Frame" ? NewFrame(text, element.Parameters) : text), type, props);
        if (type.Type == TableType)
        {
            // The template shows the array of the fixture until the data array of the new table is set (SPEC_0_7 4.2 rule 3).
            if (!props.ContainsKey(DataArrayPath))
            {
                throw new ToolException($"A Table needs '{DataArrayPath}' in props: an array of a structure, e.g. GVL_Data.aRows. Nothing was changed.");
            }

            text = NewGuids(text);
        }


        var visu = Visu(_text);
        var identifier = Counter("LastUsedIdForIdentifier") + 1;
        var id = Counter("UniqueIdGenerator");
        var uid = $"GenElemInst_{identifier}";
        text = SetField(text, "VisualElementName", Quote(name));
        text = SetField(text, "VisualElementIdentifier", Quote(uid));
        text = SetField(text, "VisualElementIdentification", $"{{{Guid.NewGuid()}}}");
        text = SetField(text, "VisualElementOwningObjectGuid", Regex.Match(_text[visu.Start..visu.ContentStart], "Id=\"([^\"]+)\"").Groups[1].Value);
        text = SetField(text, "VisualElementId", id.ToString(CultureInfo.InvariantCulture));
        SetCounter("LastUsedIdForIdentifier", identifier);
        SetCounter("UniqueIdGenerator", id + 1);

        var place = type.Type == LineType
            ? new Dictionary<string, string?>
            {
                ["Position.Points[0].X"] = Invariant(element.X), ["Position.Points[0].Y"] = Invariant(element.Y),
                ["Position.Points[1].X"] = Invariant(element.X + element.Width), ["Position.Points[1].Y"] = Invariant(element.Y + element.Height),
            }
            : new Dictionary<string, string?>
            {
                ["Position.X"] = Invariant(element.X), ["Position.Y"] = Invariant(element.Y),
                ["Position.Width"] = Invariant(element.Width), ["Position.Height"] = Invariant(element.Height),
            };
        if (!string.IsNullOrEmpty(element.Text))
        {
            place["Texts.Text"] = element.Text;
        }

        foreach (var (path, value) in place)
        {
            if (!props.TryAdd(path, value))
            {
                throw new ToolException($"{path} is given twice for '{name}'. Nothing was changed.");
            }
        }

        text = Apply(text, type, props);
        if (Plain(ValueOf(text, MeasuredValue)) == ValuePlaceholder)
        {
            throw new ToolException($"A {type.Type} needs 'Value' in props: the variable it shows. Nothing was changed.");
        }

        _elements.Add(element.Action is null ? text : WithAction(text, name, [], element.Action));
        return uid;
    }

    // ---- one element

    private int Find(string element)
    {
        var found = _before.Elements.Select((e, i) => (e, i))
            .Where(x => x.e.Uid.Equals(element.Trim(), StringComparison.OrdinalIgnoreCase) || x.e.Name.Equals(element.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        return found.Count switch
        {
            1 => found[0].i,
            0 => throw new ToolException($"No element '{element}'. Nothing was changed. Elements: {string.Join(", ", _before.Elements.Select(e => $"{e.Uid} ({e.Name})"))}"),
            _ => throw new ToolException($"Several elements have the name '{element}': {string.Join(", ", found.Select(x => x.e.Uid))}. Use the uid. Nothing was changed."),
        };
    }

    private static VisuType TypeOf(VisuElement element) => element.Known
        ? VisuMap.Get(element.Type)
        : throw new ToolException($"{element.Uid} has the type {element.Type}, which this server cannot change. Nothing was changed.");

    private string Apply(string text, VisuType type, IReadOnlyDictionary<string, string?> props)
    {
        var box = Box(text);
        var points = false;
        foreach (var (path, value) in props)
        {
            if (path.Equals(Tap, StringComparison.OrdinalIgnoreCase) || path.Equals(Toggle, StringComparison.OrdinalIgnoreCase))
            {
                text = SetInput(text, type, path.Equals(Tap, StringComparison.OrdinalIgnoreCase) ? "Tap" : "Toggle", value);
                continue;
            }

            if (type.Type == TableType && path.Equals(DataArrayPath, StringComparison.OrdinalIgnoreCase))
            {
                text = SetTable(text, value);
                continue;
            }

            var property = VisuMap.Writable(type, path);
            points |= property.Path!.StartsWith("Position.Points", StringComparison.Ordinal);
            text = SetProperty(text, property, value);
        }

        if (points)
        {
            var (x0, y0) = (Integer(text, "Position.Points[0].X"), Integer(text, "Position.Points[0].Y"));
            var (x1, y1) = (Integer(text, "Position.Points[1].X"), Integer(text, "Position.Points[1].Y"));
            text = SetIfThere(text, "Position.X", x0);
            text = SetIfThere(text, "Position.Y", y1);
            text = SetIfThere(text, "Position.Width", x1 - x0);
            text = SetIfThere(text, "Position.Height", y0 - y1);
        }

        return MoveCenter(text, box);
    }

    private string SetProperty(string text, VisuProperty property, string? value)
    {
        var path = property.Path!;
        switch (property.Kind)
        {
            case "expression":
                return SetVariable(text, property, value);
            case "int":
                return SetInteger(text, property, value);
            case "enum":
                var choice = property.EnumValues.FirstOrDefault(v => v.Equals(value?.Trim().Trim('"'), StringComparison.OrdinalIgnoreCase))
                    ?? throw Invalid(path, value, $"one of {string.Join(", ", property.EnumValues)}");
                return SetStatic(text, property.Id, $"<v n=\"Value\">{Quote(choice)}</v>");
            case "complex":
                return SetStatic(text, Area(text, property), Color(path, value));
            case "real":
                return SetStatic(text, Area(text, property), $"<v n=\"Value\" t=\"Single\">{Real(property, value)}</v>");
            case "string":
                var plain = SingleLine(path, value ?? "");
                text = SetStatic(text, property.Id, $"<v n=\"Value\">{Quote(plain)}</v>");
                return path == "Texts.Text" ? SetTextId(text, plain, TextId) : text;
            default:
                throw new ToolException($"{path} cannot be written. Nothing was changed.");
        }
    }

    private string SetInteger(string text, VisuProperty property, string? value)
    {
        if (!short.TryParse(value?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
        {
            throw Invalid(property.Path!, value, "a whole number from -32768 to 32767");
        }

        var size = property.Path is "Position.Width" or "Position.Height";
        if (number < (size ? 1 : 0) && (size || property.Path!.EndsWith("Line width", StringComparison.Ordinal)))
        {
            throw Invalid(property.Path!, value, size ? "at least 1" : "not negative");
        }

        // Keep the form that is there: 20, 1U or t="Int16".
        var current = ValueOf(text, property.Id);
        var type = current is null
            ? property.Path!.StartsWith("Position.", StringComparison.Ordinal) ? "" : " t=\"Int16\""
            : Regex.Match(current.Text[current.Start..current.ContentStart], " t=\"[^\"]+\"").Value;
        var suffix = current?.Content.EndsWith('U') == true ? "U" : "";
        return SetStatic(text, property.Id, $"<v n=\"Value\"{type}>{Invariant(number)}{suffix}</v>");
    }

    private string SetVariable(string text, VisuProperty property, string? value)
    {
        var expression = SingleLine(property.Path!, value ?? "").Trim();
        if (expression.Length == 0 && property.Id == MeasuredValue)
        {
            throw new ToolException($"{property.Path} cannot be removed: the element would show nothing. Give another variable. Nothing was changed.");
        }

        if (expression.Length == 0)
        {
            return property.Id == ToggleColor
                ? SetStatic(text, property.Id, $"<v n=\"Value\">{Quote(SameAsInput)}</v>")
                : Find(text, property.Id)?.Remove() ?? text;
        }

        var xml = $"<v n=\"Value\">{Quote(expression)}</v>";
        text = SetStatic(text, IsStatic, "<v n=\"Value\">false</v>");
        if (ValueOf(text, property.Id) is { } current)
        {
            // The variable of the font size keeps its unit when XAE has stored one (PROBES, R1).
            return current.Tag == "o" && current.Child("Expression") is { } inner
                ? inner.Replace($"<v n=\"Expression\">{Quote(expression)}</v>")
                : current.Replace(xml);
        }

        // The compiler reads a variable only behind this member.
        var flag = Find(text, IsStatic)!;
        return text.Insert(flag.LineEnd, Member(flag.Indent, property.Id, xml));
    }

    /// <summary>Replaces the value or adds the member before the flag, where XAE has the static values.</summary>
    private string SetStatic(string text, long id, string xml)
    {
        if (ValueOf(text, id) is { } current)
        {
            return current.Replace(xml.Replace("\n", _newLine + current.Indent));
        }

        var flag = Find(text, IsStatic)
            ?? throw new ToolException("The element was last saved by an older XAE and lacks a member that this change needs. Nothing was changed. "
                + "Ask the user to move the element in XAE and save once.");
        return text.Insert(flag.LineStart, Member(flag.Indent, id, xml));
    }

    private string SetTextId(string text, string plain, long idMember)
    {
        if (plain.Length == 0)
        {
            return Find(text, idMember)?.Remove() ?? text; // like XAE
        }

        var xml = $"<v n=\"Value\">{Quote(_texts.IdOf(plain))}</v>";
        if (ValueOf(text, idMember) is { } current)
        {
            return current.Replace(xml);
        }

        var last = Members(XmlSpan.Parse(text))[^1];
        return text.Insert(last.LineEnd, Member(last.Indent, idMember, xml));
    }

    private string Member(string indent, long id, string value)
    {
        var inner = $"{indent}  ";
        return $"{indent}<o>{_newLine}{inner}<v n=\"Id\">{id}L</v>{_newLine}{inner}{value.Replace("\n", _newLine + inner)}{_newLine}{indent}</o>{_newLine}";
    }

    private string SetInput(string text, VisuType type, string kind, string? value)
    {
        if (WithoutInputs.Contains(type.Type))
        {
            throw new ToolException($"A {type.Type} has no tap or toggle input here. Nothing was changed.");
        }

        var variable = SingleLine($"Input configuration.{kind}.Variable", value ?? "").Trim();
        var list = XmlSpan.Parse(text).Child("ConfiguredComplexInputs") ?? throw new ToolException("The element has no list of inputs. Nothing was changed.");
        var entry = list.Children.FirstOrDefault(c => Plain(c.Child("SignatureName")) == $"Visu_{kind}Input");
        if (variable.Length == 0)
        {
            return entry is null ? text
                : list.Children.Count > 1 ? entry.Remove()
                : list.Replace("<a n=\"ConfiguredComplexInputs\" et=\"ComplexInput\" />");
        }

        if (entry is not null)
        {
            var current = Members(entry).FirstOrDefault(m => Number(m.Child("Id")) == VisuDocument.InputVariable)?.Child("Value")
                ?? throw new ToolException($"The {kind} input of the element has an unknown form. Nothing was changed.");
            text = current.Replace($"<v n=\"Value\">{Quote(variable)}</v>");
        }
        else
        {
            var indent = list.Indent + "  ";
            var xml = string.Concat(InputEntry(kind, variable).Split('\n').Select(l => indent + l + _newLine));
            text = list.Children.Count > 0
                ? text.Insert(kind == "Tap" ? list.Children[0].LineStart : list.Children[^1].LineEnd, xml)
                : list.Replace($"<a n=\"ConfiguredComplexInputs\" cet=\"ComplexInput\">{_newLine}{xml}{list.Indent}</a>");
        }

        return SetStatic(text, IsStatic, "<v n=\"Value\">false</v>");
    }

    private static string InputEntry(string kind, string variable) => $"""
        <o>
          <n n="DescriptionTree" />
          <o n="VisualElemMemberList" t="VisualElemMemberList">
            <l n="VisualElemMemberList" t="VisualElemMemberCollection" cet="VisualElemMember">
              <o>
                <v n="Id">{VisuDocument.InputVariable}L</v>
                <v n="Value">{Quote(variable)}</v>
              </o>
            </l>
          </o>
          <v n="SignatureName">"Visu_{kind}Input"</v>
          <v n="Name">"{kind}"</v>
          <v n="Description">"Configure the {(kind == "Tap" ? "tapping" : "toggling")} of a Boolean variable"</v>
        </o>
        """.Replace("\r\n", "\n");

    private static string SetReference(string text, VisuType type, Dictionary<string, string?> props)
    {
        props.Remove(FrameReference, out var reference);
        if (type.Type != "Frame")
        {
            return reference is null ? text : throw new ToolException($"{FrameReference} is only for a Frame. Nothing was changed.");
        }

        if (string.IsNullOrWhiteSpace(reference))
        {
            throw new ToolException($"A Frame needs '{FrameReference}' with the name of a visualization: XAE cannot open a project with an empty frame. Nothing was changed.");
        }

        Declarations.CheckName(reference);
        return text.Replace(ReferencePlaceholder, reference);
    }

    // ---- input actions

    /// <summary>The single change of page of an element, or null.</summary>
    private static XmlSpan? ActionItem(XmlSpan element) =>
        element.Child("VisualElementInputActions") is { Children: [{ Tag: "v" }, { Children: [var item] }] } ? item : null;

    private string WithAction(string text, string name, IReadOnlyList<VisuAction> existing, NewVisuAction? action)
    {
        if (existing.Count > 0 && existing is not [{ IsChangePage: true }])
        {
            throw new ToolException($"'{name}' has input actions that this server does not change: {string.Join("; ", existing.Select(a => a.Text))}. "
                + "Only a single change of page can be changed or removed. Nothing was changed.");
        }

        var field = XmlSpan.Parse(text).Child("VisualElementInputActions")
            ?? throw new ToolException($"'{name}' has no list of input actions. Nothing was changed.");
        if (action is null)
        {
            return field.Replace(NoActions);
        }

        if (!action.Event.Trim().Equals(ClickEvent, StringComparison.OrdinalIgnoreCase))
        {
            throw new ToolException($"Event '{action.Event}' is not possible, only {ClickEvent}. Nothing was changed.");
        }

        if (!action.Type.Trim().Equals(VisuAction.ChangePage, StringComparison.OrdinalIgnoreCase))
        {
            throw new ToolException($"Action type '{action.Type}' is not possible, only {VisuAction.ChangePage}. Nothing was changed.");
        }

        var target = action.Visualization?.Trim() ?? "";
        var expression = SingleLine("visualizationExpression", action.VisualizationExpression ?? "").Trim();
        if ((target.Length > 0) == (expression.Length > 0))
        {
            throw new ToolException($"Give either 'visualization' or 'visualizationExpression' for '{name}'. Nothing was changed.");
        }

        if (target.Length > 0)
        {
            Declarations.CheckName(target);
        }

        var names = ActionTypes.ToDictionary(t => t.Name, t => NameOf(t.Definition, t.Name));
        var xml = $"""
            <d n="VisualElementInputActions" t="Hashtable" ckt="String" cvt="{names["IInputAction[]"]}">
              <v>{ClickEvent}</v>
              <a cet="{names["ChangeVisuInputAction"]}">
                <o>
                  <v n="AssignExpr">{Quote(expression)}</v>
                  <n n="Assign" />
                  <v n="Assign33">{Quote(target)}</v>
                  <v n="Type" t="{names["ChangeVisuType"]}">{(expression.Length > 0 ? "AssignExpression" : "Assignment")}</v>
                </o>
              </a>
            </d>
            """.Replace("\r\n", "\n");
        text = field.Replace(xml.Replace("\n", _newLine + field.Indent));

        // XAE clears the flag when an action is configured, as for a variable (PROBES, M22 N1).
        return SetStatic(text, IsStatic, "<v n=\"Value\">false</v>");
    }

    // ---- position

    private static (int X, int Y, int Width, int Height) Box(string text) =>
        (Integer(text, "Position.X"), Integer(text, "Position.Y"), Integer(text, "Position.Width"), Integer(text, "Position.Height"));

    /// <summary>The centre follows the element. One that was not the middle keeps its distance to the corner, as in XAE.</summary>
    private string MoveCenter(string text, (int X, int Y, int Width, int Height) old)
    {
        var box = Box(text);
        if (box == old)
        {
            return text;
        }

        text = Move(text, "Center.X", old.X, old.Width, box.X, box.Width);
        return Move(text, "Center.Y", old.Y, old.Height, box.Y, box.Height);

        string Move(string t, string path, int oldStart, int oldSize, int start, int size)
        {
            var center = Integer(t, path);
            return SetIfThere(t, path, center == oldStart + (oldSize / 2) ? start + (size / 2) : center + start - oldStart);
        }
    }

    private string SetIfThere(string text, string path, int value) =>
        ValueOf(text, VisuMap.IdOf(path)) is null ? text : SetStatic(text, VisuMap.IdOf(path), $"<v n=\"Value\">{Invariant(value)}</v>");

    private static int Integer(string text, string path) => (int)Number(ValueOf(text, VisuMap.IdOf(path)));

    // ---- the document

    private void WriteElements()
    {
        var list = List(_text);
        if (!list.Outer.StartsWith("<l n=\"VisualElementList\" t=\"VisualElemCollection\"", StringComparison.Ordinal))
        {
            throw new ToolException("The element list of the visualization has an unknown form. Nothing was changed.");
        }

        _text = list.Replace(_elements.Count == 0
            ? "<l n=\"VisualElementList\" t=\"VisualElemCollection\" />"
            : $"<l n=\"VisualElementList\" t=\"VisualElemCollection\" cet=\"GenericVisualElem\">{_newLine}{string.Concat(_elements)}{list.Indent}</l>");
    }

    /// <summary>Used area, also with the line widths. XAE renews it only when somebody edits the visualization.</summary>
    private void WriteSize()
    {
        var elements = VisuDocument.Parse(_text);
        if (elements.Width == _before.Width && elements.Height == _before.Height)
        {
            return;
        }

        if (Content(_text).Child("VisuSizeManager")?.Child("Size") is not { } size)
        {
            return;
        }

        if (_elements.Count == 0)
        {
            _text = size.Replace("<n n=\"Size\" />");
            return;
        }

        var line = elements.Elements.Max(e => int.TryParse(e.Value("Appearance.Line width") ?? e.Value("Element look.Line width"), out var w) ? w : 0);
        var border = (line + 1) / 2;
        var xml = new StringBuilder("<d2 n=\"Size\" ckt=\"Int32\" cvt=\"VisualObjectSize\">");
        for (var i = 0; i < 2; i++)
        {
            xml.Append($"\n  <v>{i}</v>\n  <o>\n    <v n=\"Width\">{elements.Width + (i * border)}</v>\n    <v n=\"Height\">{elements.Height + (i * border)}</v>\n  </o>");
        }

        _text = size.Replace(xml.Append("\n</d2>").ToString().Replace("\n", _newLine + size.Indent));
    }

    /// <summary>Type names are local to a file, two types can have the same one: the template gets the names of this file.</summary>
    private string UseTypes(string template)
    {
        var known = TypesOf(Templates.Value.TrimStart('\uFEFF'));
        return TypeAttribute().Replace(template, m => NameOf(known[m.Value], m.Value));
    }

    private string NameOf(string definition, string wanted)
    {
        if (_types.FirstOrDefault(t => t.Value == definition).Key is { } there)
        {
            return there;
        }

        var name = wanted;
        for (var i = 1; _types.ContainsKey(name); i++)
        {
            name = $"{wanted}_{i}";
        }

        _types.Add(name, definition);
        return name;
    }

    private void WriteTypes()
    {
        var content = Content(_text).Outer;
        foreach (var name in new[] { "ArrayList", "NamedStyleColor", "ComplexInput", "VisualElemMember", "VisualElemMemberList", "VisualElemMemberCollection", "GenericVisualElem", "VisualObjectSize", "Int16", "Single" })
        {
            // Names that SetStatic, SetInput and WriteSize use.
            if (content.Contains($"=\"{name}\"", StringComparison.Ordinal) && !_types.ContainsKey(name))
            {
                _types.Add(name, TypesOf(Templates.Value.TrimStart('\uFEFF'))[name]);
            }
        }

        foreach (var (_, definition) in PlainTypes.Where(t => t.Form.IsMatch(content)))
        {
            NameOf(definition, definition["System.".Length..]);
        }

        if (_types.Count != TypesOf(_text).Count)
        {
            var list = Archive(_text).Children.Single(c => c.Tag == "TypeList");
            var lines = _types.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => $"{list.Indent}  <Type n=\"{t.Key}\">{t.Value}</Type>{_newLine}");
            _text = list.Replace($"<TypeList>{_newLine}{string.Concat(lines)}{list.Indent}</TypeList>");
        }
    }

    private static Dictionary<string, string> TypesOf(string text) =>
        Archive(text).Children.Single(c => c.Tag == "TypeList").Children.ToDictionary(t => t.Name!, t => t.Content, StringComparer.Ordinal);

    /// <summary>Each element of the file on its own, in z-order.</summary>
    internal static List<XmlSpan> ElementSpans(string text) => ElementsOf(text.TrimStart('\uFEFF')).Select(XmlSpan.Parse).ToList();

    internal static List<XmlSpan> MembersOf(XmlSpan element) => Members(element);

    internal static long IdOfMember(XmlSpan member) => Number(member.Child("Id"));

    private static List<string> ElementsOf(string text) => List(text).Children.Select(e => text[e.LineStart..e.LineEnd]).ToList();

    private static XmlSpan Visu(string text) => XmlSpan.Parse(text).Children.Single(c => c.Tag == "Visu");

    private static XmlSpan Archive(string text) => Visu(text).Children.Single(c => c.Tag == "XmlArchive");

    private static XmlSpan Content(string text) => Archive(text).Children.Single(c => c.Tag == "Data").Children[0];

    private static XmlSpan List(string text) => Content(text).Child("VisualElemList")!.Child("VisualElementList")!;

    private int Counter(string name) => Content(_text).Child(name) is { } counter && int.TryParse(Plain(counter), CultureInfo.InvariantCulture, out var number)
        ? number
        : throw new ToolException($"The visualization has no counter {name}. Nothing was changed.");

    private void SetCounter(string name, int value)
    {
        var counter = Content(_text).Child(name)!;
        var quote = counter.Content.StartsWith('"') ? "\"" : "";
        _text = string.Concat(_text.AsSpan(0, counter.ContentStart), $"{quote}{Invariant(value)}{quote}", _text.AsSpan(counter.ContentEnd));
    }

    // ---- values

    private static List<XmlSpan> Members(XmlSpan owner) => owner.Child("VisualElemMemberList")?.Child("VisualElemMemberList")?.Children ?? [];

    private static XmlSpan? Find(string text, long id) => Members(XmlSpan.Parse(text)).FirstOrDefault(m => Number(m.Child("Id")) == id);

    private static XmlSpan? ValueOf(string text, long id) => Find(text, id)?.Child("Value");

    private static string SetField(string text, string name, string content)
    {
        var field = XmlSpan.Parse(text).Child(name)!;
        return string.Concat(text.AsSpan(0, field.ContentStart), content, text.AsSpan(field.ContentEnd));
    }

    private static long Number(XmlSpan? value) =>
        value is not null && long.TryParse(value.Content.TrimEnd('L', 'U'), CultureInfo.InvariantCulture, out var number) ? number : 0;

    /// <summary>The value without entities and without its outer quotes.</summary>
    internal static string Plain(XmlSpan? value)
    {
        var text = value is null ? "" : WebUtility.HtmlDecode(value.Content);
        return text.Length >= 2 && text[0] == '"' && text[^1] == '"' ? text[1..^1] : text;
    }

    /// <summary>XAE stores quotes inside a text as they are.</summary>
    private static string Quote(string text) => $"\"{text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")}\"";

    private static string Invariant(int number) => number.ToString(CultureInfo.InvariantCulture);

    private static string SingleLine(string path, string value) => value.Any(char.IsControl)
        ? throw new ToolException($"{path}: line breaks and control characters are not possible. Nothing was changed.")
        : value;

    private static string Color(string path, string? value)
    {
        var text = value?.Trim() ?? "";
        if (Colors.TryGetValue(text, out var number))
        {
            var name = Colors.Keys.Single(k => k.Equals(text, StringComparison.OrdinalIgnoreCase));
            return $"<l n=\"Value\" t=\"ArrayList\" cet=\"NamedStyleColor\">\n  <o>\n    <v n=\"Color\">{Invariant(number)}</v>\n    <v n=\"CanonicalName\">\"{name}\"</v>\n  </o>\n</l>";
        }

        return HexColor().IsMatch(text)
            ? $"<v n=\"Value\">{uint.Parse(text.Length == 7 ? "FF" + text[1..] : text[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)}U</v>"
            : throw Invalid(path, value, $"#RRGGBB, #AARRGGBB, {string.Join(", ", Colors.Keys)}");
    }

    /// <summary>
    /// The first colour area is written only where it is: its node in the tree of the areas comes with it, and an area that
    /// XAE has not made was never probed (SPEC_0_7 3.2).
    /// </summary>
    private static long Area(string text, VisuProperty property) =>
        property.Path!.Contains(".Areas[0].", StringComparison.Ordinal) && ValueOf(text, property.Id) is null
            ? throw new ToolException($"{property.Path}: the element has no colour area. Nothing was changed. Ask the user to add the first one in XAE, or add a new element.")
            : property.Id;

    /// <summary>A REAL as XAE writes it (t="Single"). A scale end that is not a multiple of the main step is kept (SPEC_0_7 3.2, PROBES E4).</summary>
    private static string Real(VisuProperty property, string? value)
    {
        if (!float.TryParse(value?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !float.IsFinite(number))
        {
            throw Invalid(property.Path!, value, "a number such as 100 or 12.5");
        }

        // A step of 0 or less would draw no scale.
        if (number <= 0 && property.Path is "Scale.Main scale" or "Scale.Subscale")
        {
            throw Invalid(property.Path, value, "more than 0");
        }

        return number.ToString("R", CultureInfo.InvariantCulture);
    }

    private static ToolException Invalid(string path, string? value, string expected) =>
        new($"{path}: '{value}' is not possible, expected {expected}. Nothing was changed.");

    // ---- comparing

    /// <summary>The changes as lines "uid (Type "Name")" and "  path: old -> new".</summary>
    public static string Diff(string before, string after)
    {
        var old = VisuDocument.Parse(before).Elements.ToDictionary(e => e.Uid);
        var current = VisuDocument.Parse(after).Elements;
        var text = new StringBuilder();
        foreach (var e in current)
        {
            var now = Lines(e);
            if (!old.Remove(e.Uid, out var was))
            {
                text.Append($"+ {e.Uid} ({e.Type} \"{e.Name}\") {string.Join(", ", now.Where(l => l.Key.StartsWith("Position.", StringComparison.Ordinal) && l.Key != "Position.Angle").Select(l => $"{l.Key}={l.Value}"))}\n");
                continue;
            }

            var lines = Lines(was);
            var changes = lines.Keys.Union(now.Keys).Where(k => lines.GetValueOrDefault(k) != now.GetValueOrDefault(k)).ToList();
            if (changes.Count > 0)
            {
                text.Append($"~ {e.Uid} ({e.Type} \"{e.Name}\")\n");
                text.AppendJoin("", changes.Select(k => $"    {k}: {lines.GetValueOrDefault(k) ?? "(none)"} -> {now.GetValueOrDefault(k) ?? "(none)"}\n"));
            }
        }

        text.AppendJoin("", old.Values.Select(e => $"- {e.Uid} ({e.Type} \"{e.Name}\")\n"));
        return text.ToString();
    }

    private static Dictionary<string, string> Lines(VisuElement e)
    {
        var lines = new Dictionary<string, string>();
        foreach (var m in e.Members.Where(m => m.Id is not (TextId or VisuTextIds.TooltipId or IsStatic)).OrderByDescending(m => m.Property?.Verified == true))
        {
            // The second member with the same path keeps its number, so that no change is lost.
            if (!lines.TryAdd(m.Property?.Path ?? $"#{m.Id}", m.Value))
            {
                lines.TryAdd($"#{m.Id}", m.Value);
            }
        }

        foreach (var input in e.Inputs.Select(i => i.Split(" = ", 2)))
        {
            lines.TryAdd(input[0], input[1]);
        }

        foreach (var reference in e.References)
        {
            lines.TryAdd($"{FrameReference} {reference.Name}", string.Join(", ", reference.Parameters));
        }

        foreach (var group in e.Actions.GroupBy(a => a.Event))
        {
            lines.TryAdd($"Action {group.Key}", string.Join("; ", group.Select(a => a.Text[(a.Text.IndexOf(": ", StringComparison.Ordinal) + 2)..])));
        }

        return lines;
    }

    /// <summary>
    /// What must be the same in the file XAE has written: the elements and the interface. Text ids, generated parts, sizes
    /// and the type list belong to XAE.
    /// </summary>
    public static bool SameContent(string planned, string written)
    {
        return Comparable(planned.TrimStart('\uFEFF')) == Comparable(written.TrimStart('\uFEFF'));

        static string Comparable(string text)
        {
            var types = TypesOf(text);
            var parts = new[] { "VisualElemList", "TextDocument" }.Select(p => Content(text).Child(p)?.Outer);
            return TypeAttribute().Replace(TextIdMember().Replace(PlcCode.Normalize(string.Concat(parts)), ""), m => types.GetValueOrDefault(m.Value, m.Value));
        }
    }

    [GeneratedRegex("""<v n="Id">(?:823443203|3438453433)L</v>\s*<v n="Value">[^<]*</v>""")]
    private static partial Regex TextIdMember();
}
