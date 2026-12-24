using System.Xml.Linq;

namespace TwinCatMcp.Plc;

/// <summary>An expression of an element. Ignored is the reason why the compiler does not look at it, or why it cannot be judged.</summary>
public sealed record VisuExpression(string Uid, string Element, string Place, string Text, string? Ignored)
{
    public override string ToString() => $"{Uid} ({Element}) | {Place} | {Text}";
}

/// <summary>A place in a visualization where a name occurs as a whole word. Labels, tooltips, element names and fonts do not count.</summary>
/// <param name="Uid">Null for the interface.</param>
/// <param name="Place">Property path, "interface", or the parameter of a frame.</param>
/// <param name="Text">The whole expression or line.</param>
/// <param name="Count">Occurrences in the text.</param>
/// <param name="Blocked">Why this server cannot change the place, null when it can.</param>
public sealed record VisuHit(string? Uid, string Element, string Place, string Text, int Count, string? Blocked)
{
    public const string Interface = "interface";

    /// <summary>The type of a frame parameter. XAE keeps it in the frame, apart from the interface of the visualization.</summary>
    public bool IsFrameType { get; init; }

    /// <summary>
    /// Found only as text in the saved file, in a value that the server does not understand, such as the configuration of a table
    /// (SPEC_0_6 6.2). XAE does not rename it and the server cannot change it.
    /// </summary>
    public bool IsText { get; init; }

    public const string TextBlocked = "a text match in the saved file, at a place this server cannot change";

    /// <summary>The fixed target of a change of page: the name of a visualization, which rename_object corrects (SPEC_0_6 7.3).</summary>
    public bool IsTarget { get; init; }

    /// <summary>The data array of a table or a place that repeats it, which the server corrects after a rename (SPEC_0_7 4.2 rule 5).</summary>
    public bool IsTable { get; init; }

    public const string TargetBlocked = "the target of a change of page; rename the visualization with rename_object";

    public override string ToString() => Uid is null ? $"{Place} | {Text}" : $"{Uid} ({Element}) | {Place} | {Text}";
}

public sealed partial class VisuDocument
{
    private static readonly string[] ValueNames = ["Value", "BasicTypeNodeValue", "VisNodeRefs33"];

    /// <summary>All places with the name, case ignored, as in ST.</summary>
    public IReadOnlyList<VisuHit> Find(string name)
    {
        var lines = PlcCode.Lines(Interface);
        var hits = StLexer.Find(Interface, name).GroupBy(w => w.Line)
            .Select(g => new VisuHit(null, "", VisuHit.Interface, lines[g.Key - 1].Trim(), g.Count(), null)).ToList();
        for (var i = 0; i < _elements.Count; i++)
        {
            var element = Elements[i];
            foreach (var (place, text, blocked, kind) in Places(_elements[i], element))
            {
                if (StLexer.Find(text, name).Count() is var count and > 0)
                {
                    hits.Add(new VisuHit(element.Uid, $"{element.Type} \"{element.Name}\"", place, text, count, blocked)
                    {
                        IsFrameType = kind == PlaceKind.FrameType,
                        IsText = kind == PlaceKind.Text,
                        IsTarget = kind == PlaceKind.Target,
                        IsTable = element.Type == VisuEditor.TableType && (place == VisuEditor.DataArrayPath
                            || place.StartsWith("Columns.Column[", StringComparison.Ordinal) || place.StartsWith("Data variable information.", StringComparison.Ordinal)),
                    });
                }
            }
        }

        return hits;
    }

    /// <summary>The expressions whose meaning is known, for the variable check.</summary>
    public IEnumerable<VisuExpression> Expressions()
    {
        for (var i = 0; i < _elements.Count; i++)
        {
            var element = Elements[i];
            var isStatic = MembersOf(_elements[i]).Any(m => Id(m) == VisuEditor.IsStatic && Member(m, "Value")?.Value == "true");
            foreach (var (place, text, _, kind) in Places(_elements[i], element).Where(p => p.Kind is PlaceKind.Expression or PlaceKind.Statement))
            {
                // XAE marks every saved frame as static and still compiles its parameters (dev/PROBES.md, I3).
                yield return new VisuExpression(element.Uid, $"{element.Type} \"{element.Name}\"", place, text,
                    kind == PlaceKind.Statement ? "actions and contained elements are not checked"
                    : isStatic && !place.StartsWith("Frame ", StringComparison.Ordinal) ? "the element is marked as static, so the compiler ignores its variables" : null);
            }
        }
    }

    private enum PlaceKind
    {
        Other,
        Expression,
        Statement,
        FrameType,
        Text,
        Target,
    }

    /// <summary>A value of a change of page, which the places of its target and expression cover.</summary>
    private static bool InChangePage(XElement v) => v.Ancestors("o").Any(o =>
        ((string?)o.Attribute("t") ?? (string?)o.Parent?.Attribute("cet"))?.StartsWith("ChangeVisuInputAction", StringComparison.Ordinal) == true);

    private static string ActionPlace(VisuAction action) => $"Action {action.Event}: change shown visualization,";

    /// <summary>The member is an expression that the change tools may write.</summary>
    internal static bool IsWritable(VisuType? type, long id) =>
        type?.Properties.FirstOrDefault(p => p.Id == id) is { Verified: true, Missing: false, Kind: "expression" };

    private static IEnumerable<(string Place, string Text, string? Blocked, PlaceKind Kind)> Places(XElement e, VisuElement element)
    {
        var type = element.Known ? VisuMap.Get(element.Type) : null;
        var members = MembersOf(e).ToList();
        var byId = new Dictionary<long, XElement>();
        foreach (var member in members)
        {
            byId.TryAdd(Id(member), member);
        }

        var parameters = new HashSet<long>();
        References(e, byId, parameters);
        var table = type?.Type == VisuEditor.TableType;
        foreach (var member in members.Where(m => !parameters.Contains(Id(m))))
        {
            var id = Id(member);
            if (table && VisuEditor.ColumnPlace(id) is var (column, compiled))
            {
                // The column expressions of a table: the server writes them with the data array (SPEC_0_7 4.2 rule 5).
                if (Expression(Member(member, "Value")) is { } expression)
                {
                    yield return (column, expression, null, compiled ? PlaceKind.Expression : PlaceKind.Other);
                }

                continue;
            }

            var property = VisuMap.Property(type, id);
            if (property?.Kind is "string" or "enum" or "int" || Expression(Member(member, "Value")) is not { } text || text == VisuEditor.SameAsInput)
            {
                continue;
            }

            yield return (property?.Path ?? $"#{id}", text,
                IsWritable(type, id) ? null : type is null ? $"the element type {element.Type} is not supported" : "this property is not verified for writing",
                property?.Kind == "expression" ? PlaceKind.Expression : PlaceKind.Other);
        }

        foreach (var input in Items(Member(e, "ConfiguredComplexInputs")))
        {
            var signature = Unquote(Member(input, "SignatureName")?.Value);
            var kind = InputKind(signature);
            foreach (var member in MembersOf(input))
            {
                if (Expression(Member(member, "Value")) is { } text)
                {
                    var known = kind is not null && Id(member) == InputVariable;
                    yield return ($"Input configuration.{kind ?? signature}.{(known ? "Variable" : $"#{Id(member)}")}", text,
                        known && type is not null ? null : "this input is not supported", known ? PlaceKind.Expression : PlaceKind.Statement);
                }
            }
        }

        foreach (var node in FrameNodes(byId))
        {
            var shown = Unquote(Member(node, "VisNodeRefs33")!.Value);
            yield return (VisuEditor.FrameReference, shown, "the reference of an existing frame", PlaceKind.Other);
            foreach (var parameter in Items(Member(node, "TypeNodeChildren")))
            {
                var place = $"Frame {shown}, parameter {Unquote(Member(parameter, "TypeNodeName")?.Value)}";
                var value = (byId.TryGetValue(Number64(Member(parameter, "TypeNodeIdLong")), out var member) ? Member(member, "Value") : null)
                    ?? Member(parameter, "BasicTypeNodeValue");
                if (Expression(value) is { } text)
                {
                    yield return (place, text, VisuEditor.FrameBlocked(element), PlaceKind.Expression);
                }

                if (Expression(Member(Member(parameter, "TypeNodeType"), "QualifiedName")) is { } typeName)
                {
                    yield return ($"{place}, type", typeName, "the type of a frame parameter", PlaceKind.FrameType);
                }
            }
        }

        // A change of page alone can be written (SPEC_0_6 7.3); in any other action a name must not be missed either.
        var actions = ActionsOf(e);
        var writable = element.HasOnlyChangePage;
        foreach (var action in actions.Where(a => a.Target is { Length: > 0 }))
        {
            yield return ($"{ActionPlace(action)} target", action.Target!,
                writable ? VisuHit.TargetBlocked : "the element has other input actions", PlaceKind.Target);
        }

        foreach (var action in actions.Where(a => a.Expression is { Length: > 0 }))
        {
            yield return ($"{ActionPlace(action)} expression", action.Expression!, writable ? null : "the element has other input actions", PlaceKind.Expression);
        }

        foreach (var v in Member(e, "VisualElementInputActions")?.Descendants("v").Where(v => !InChangePage(v)) ?? [])
        {
            if (Expression(v) is { } text)
            {
                yield return ("input action such as OnMouseClick", text, "only a change of page is supported among the input actions", PlaceKind.Statement);
            }
        }

        foreach (var v in new[] { "Elements", "SubElements" }.SelectMany(n => Member(e, n)?.Descendants("v") ?? []))
        {
            if ((v.Attribute("n") is null || ValueNames.Contains((string?)v.Attribute("n"))) && Id(v.Parent!) is not (StaticText or StaticTooltip) && Expression(v) is { } text)
            {
                yield return ("element inside of this element", text, "contained elements are not supported", PlaceKind.Statement);
            }
        }

        // Every other value of a member that is an object or a list, such as the configuration of a table: searched as text only.
        // Static texts, tooltips and other texts for the operator (labels, names, fonts) are not references.
        foreach (var member in members.Where(m => !parameters.Contains(Id(m)) && Id(m) is not (StaticText or StaticTooltip or FrameReferences or FirstFrameReference)))
        {
            var id = Id(member);
            if (table && VisuEditor.ColumnPlace(id) is not null)
            {
                continue;
            }

            var property = VisuMap.Property(type, id);
            if (property?.Kind is "string" or "enum" or "int" || Member(member, "Value") is not { Name.LocalName: "o" or "a" or "l" or "d" } value || Expression(value) is not null)
            {
                continue;
            }

            if (table && id == VisuEditor.DataVariableInformation)
            {
                // The copy of the array type, which the build checks against the declaration (PROBES E8): written with the data array.
                foreach (var (place, span) in VisuEditor.TablePlaces(XmlSpan.Parse(value.ToString(SaveOptions.DisableFormatting))))
                {
                    yield return ($"Data variable information.{place}", VisuEditor.Plain(span), null, PlaceKind.Other);
                }

                continue;
            }

            foreach (var v in value.Descendants("v").Where(v => (string?)v.Attribute("n") != "Id"))
            {
                yield return ($"{property?.Path ?? $"#{id}"}{((string?)value.Attribute("t") is { } t ? $" {t}" : "")}.{PathIn(value, v)}", Unquote(v.Value), VisuHit.TextBlocked, PlaceKind.Text);
            }
        }
    }

    /// <summary>The names from the value down to the item, e.g. "Bounds.Identifier"; unnamed list items are left out.</summary>
    private static string PathIn(XElement root, XElement item) =>
        string.Join('.', item.AncestorsAndSelf().TakeWhile(a => a != root).Reverse().Select(a => (string?)a.Attribute("n")).OfType<string>()) is { Length: > 0 } path ? path : "value";

    private static IEnumerable<XElement> FrameNodes(Dictionary<long, XElement> members) =>
        (members.TryGetValue(FrameReferences, out var root) ? root.Descendants("v") : []).Where(v => (string?)v.Attribute("n") == "VisNodeRefs33").Select(v => v.Parent!);

    private static string? InputKind(string signature) => signature switch
    {
        "Visu_TapInput" => "Tap",
        "Visu_ToggleInput" => "Toggle",
        _ => null,
    };

    /// <summary>
    /// A text in quotes, or the variable of the font size, which XAE turns into an object with expression and unit when it saves
    /// the visualization itself (PROBES, R1). Null for every other value.
    /// </summary>
    private static string? Expression(XElement? value) =>
        value?.Name.LocalName == "o" ? Expression(Member(value, "Expression"))
        : value?.Name.LocalName == "v" && value.Value is ['"', .., '"'] text ? text[1..^1]
        : null;
}
