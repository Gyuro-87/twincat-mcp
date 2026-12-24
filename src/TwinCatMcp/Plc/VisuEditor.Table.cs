using System.Text;
using System.Text.RegularExpressions;

namespace TwinCatMcp.Plc;

/// <summary>The table (SPEC_0_7 section 4): its data array, columns and the copy of the array type, as XAE 4024.78 writes them.</summary>
public sealed partial class VisuEditor
{
    internal const string TableType = "Table";
    internal const string DataArrayPath = "Data array";

    /// <summary>The data array (DataArray, PROBES E6).</summary>
    internal const long DataArray = 72808681;

    /// <summary>The copy of what XAE read from the array (DataVariableInformation, PROBES E6, E8).</summary>
    internal const long DataVariableInformation = 3234392039;

    /// <summary>The tree with the counter of the columns and iColumnCount (PROBES, M31).</summary>
    private const long ColumnTree = 1668544811;

    /// <summary>
    /// The ten members of column k, each id fixed by k (CRC-32 of "Columns.Column.[k].name"), with the value of a new column.
    /// Keep: a change of the data array keeps the value of a column that stays (SPEC_0_7 4.2 rule 4).
    /// </summary>
    private static readonly (string Name, bool Keep, long[] Ids, Func<VisuTableData, int, string> Value)[] ColumnMembers =
    [
        ("Variable", false, [2685023577, 3312258591, 1791247317, 262371475, 4008173056, 2340480326, 606709900, 1095668682, 1037165547, 1488378029], ColumnExpression),
        ("Copy 1", false, [3854506369, 1892666644, 338671338, 2170511999, 3723444502, 1218418051, 746581629, 3104783080, 2501879983, 7306298], ColumnExpression),
        ("Copy 2", false, [2232123230, 511219082, 1755163831, 4092479075, 2237128397, 505689113, 1757482276, 4088588272, 2243050616, 516019884], ColumnExpression),
        ("Width", true, [4036189354, 1010392116, 2998295511, 2115787593, 1960399440, 3094565582, 922506541, 4199962035, 594954015, 4024190849], (_, _) => "40"),
        ("Text alignment", true, [3669839856, 1960173153, 1562208915, 4084595458, 244056951, 2699334374, 2301371924, 658814853, 2846806207, 130433326], (_, _) => "\"HCENTER\""),
        ("Row count", false, [2318311169, 1268793537, 3527550656, 332200192, 989326467, 4219024195, 1654347074, 2736097922, 820870724, 4049838468], (d, _) => Invariant(d.Rows)),
        ("Array index", false, [3146216842, 368043035, 1009209577, 2454700408, 1874213133, 3252594844, 3893763182, 1182699007, 3365202629, 1727822676], (_, k) => Invariant(k)),
        ("Use template", true, [175837068, 2541022970, 3944074017, 1981426263, 332890263, 2396545505, 4072227898, 1874240844, 958534074, 2754474188], (_, _) => "false"),
        ("Format", true, [1636817830, 1467829077, 208337472, 983067315, 3125123178, 2360805529, 3617634700, 3780258175, 225073791, 999869068], (_, _) => "\"%s\""),
        ("Flag", true, [1882453005, 2981964749, 677334476, 3922825740, 3236595599, 23353423, 2558934606, 1493754254, 3404731720, 192858760], (_, _) => "true"),
    ];

    /// <summary>The members that hold a name of the data array: the place, and whether the compiler reads it as an expression.</summary>
    private static readonly Dictionary<long, (string Place, bool Expression)> ColumnPlaces = ColumnMembers.Take(3)
        .SelectMany(m => m.Ids.Select((id, k) => (id, Place: $"Columns.Column[{k}].{m.Name}", Expression: m.Name == "Variable")))
        .ToDictionary(p => p.id, p => (p.Place, p.Expression));

    private static readonly HashSet<long> ColumnIds = ColumnMembers.SelectMany(m => m.Ids).ToHashSet();

    /// <summary>Finds the data array in the declarations. Without it a table cannot be written.</summary>
    public Func<string, VisuTableData>? TableOf { get; set; }

    /// <summary>A member of a table column that holds a name of the data array, or null.</summary>
    internal static (string Place, bool Expression)? ColumnPlace(long id) => ColumnPlaces.TryGetValue(id, out var place) ? place : null;

    /// <summary>The texts with names in the copy of the array type: (place, value).</summary>
    internal static IEnumerable<(string Place, XmlSpan Value)> TablePlaces(XmlSpan information)
    {
        if (information.Child("DataArrayType") is { } type)
        {
            yield return ("Data array type", type);
        }

        foreach (var (name, i) in (information.Child("ColumnNames")?.Children ?? []).Select((n, i) => (n, i)))
        {
            yield return ($"Column names[{i}]", name);
        }

        foreach (var (bound, i) in (information.Child("Bounds")?.Children ?? []).Select((b, i) => (b, i)))
        {
            if (bound.Child("Identifier") is { } identifier)
            {
                yield return ($"Bounds[{i}].Identifier", identifier);
            }
        }
    }

    private static string ColumnExpression(VisuTableData data, int k) => Quote($"{data.DataArray}[INDEX].{data.Columns[k].Field}");

    /// <summary>Sets the data array with its columns, the counters and the copy of the array type.</summary>
    private string SetTable(string text, string? value)
    {
        var expression = SingleLine(DataArrayPath, value ?? "").Trim();
        if (expression.Length == 0)
        {
            throw new ToolException($"{DataArrayPath} cannot be removed: the table would show nothing. Give another array. Nothing was changed.");
        }

        var data = (TableOf ?? throw new InvalidOperationException("The declarations are needed to write a table.")).Invoke(expression);
        var known = TemplateMembers.Value;
        var unknown = Members(XmlSpan.Parse(text)).Select(m => Number(m.Child("Id"))).Where(id => !known.Contains(id) && !ColumnIds.Contains(id)).ToList();
        if (unknown.Count > 0)
        {
            // Such as a hidden column (PROBES E6): its member for another column is not known.
            throw new ToolException($"The table has settings that this server does not know (members {string.Join(", ", unknown)}), "
                + "such as a hidden column. Nothing was changed. Ask the user to set the array variable in XAE.");
        }

        foreach (var (_, keep, ids, make) in ColumnMembers)
        {
            var existing = Members(XmlSpan.Parse(text)).Where(m => ids.Contains(Number(m.Child("Id")))).ToList();
            var anchor = existing.FirstOrDefault() ?? Find(text, DataVariableInformation)
                ?? throw new ToolException("The table has no configuration of its columns yet. Nothing was changed. Ask the user to set the array variable once in XAE.");
            var block = new StringBuilder();
            for (var k = 0; k < data.Columns.Count; k++)
            {
                var old = keep ? existing.FirstOrDefault(m => Number(m.Child("Id")) == ids[k]) : null;
                block.Append(old is not null ? text[old.LineStart..old.LineEnd] : Member(anchor.Indent, ids[k], $"<v n=\"Value\">{make(data, k)}</v>"));
            }

            var at = existing.Count > 0 ? existing[0].LineStart : anchor.LineStart;
            foreach (var member in existing.OrderByDescending(m => m.Start))
            {
                text = text.Remove(member.LineStart, member.LineEnd - member.LineStart);
            }

            text = text.Insert(at, block.ToString());
        }

        // The counter of the dynamic array and iColumnCount (PROBES, M31).
        var tree = Find(text, ColumnTree) ?? throw new ToolException("The table has no column tree. Nothing was changed.");
        var counters = Regex.Matches(tree.Outer, "<v n=\"BasicTypeNodeValue\" t=\"([^\"]+)\">\\d+</v>");
        if (counters.Count != 2)
        {
            throw new ToolException("The column tree of the table has an unknown form. Nothing was changed.");
        }

        var counted = Regex.Replace(tree.Outer, "(<v n=\"BasicTypeNodeValue\" t=\"[^\"]+\">)\\d+(</v>)", m => m.Groups[1].Value + Invariant(data.Columns.Count) + m.Groups[2].Value);
        text = tree.Replace(counted);
        text = SetStatic(text, DataArray, $"<v n=\"Value\">{Quote(data.DataArray)}</v>");
        return SetStatic(text, DataVariableInformation, Information(data));
    }

    /// <summary>DataVariableInformation as XAE writes it for an array of a structure (PROBES E6, M31).</summary>
    private string Information(VisuTableData data)
    {
        string T(string name) => NameOf(TypesOf(Templates.Value.TrimStart('\uFEFF'))[name], name);
        var xml = new StringBuilder($"<o n=\"Value\" t=\"{T("DataVariableInformation")}\">\n")
            .Append($"  <v n=\"DataArrayType\">{Quote(data.ArrayType)}</v>\n")
            .Append($"  <v n=\"ColumnCount\">{data.Columns.Count}</v>\n")
            .Append($"  <v n=\"RowCount\">{data.Rows}</v>\n")
            .Append("  <v n=\"FirstColumnIndex\">0</v>\n")
            .Append($"  <v n=\"FirstRowIndex\">{data.First}</v>\n")
            .Append($"  <a n=\"ColumnTypes\" cet=\"{T("TypeClass")}\">\n")
            .AppendJoin("", data.Columns.Select(c => $"    <v>{c.TypeClass}</v>\n"))
            .Append("  </a>\n")
            .Append($"  <a n=\"ColumnNames\" cet=\"{T("String")}\">\n")
            .AppendJoin("", data.Columns.Select(c => $"    <v>{Escape($"{data.DataArray}[INDEX].{c.Field}")}</v>\n"))
            .Append("  </a>\n")
            .Append("  <v n=\"BaseType\">false</v>\n");

        // A number as the upper bound gives no entry (not probed, SPEC_0_7 4.2 rule 2).
        xml.Append(data.Bound is null
            ? $"  <a n=\"Bounds\" cet=\"{T("ArrayBound")}\" />\n"
            : $"  <a n=\"Bounds\" cet=\"{T("ArrayBound")}\">\n    <o>\n      <v n=\"Identifier\">{Quote(data.Bound)}</v>\n      <v n=\"Value\">{data.First + data.Rows - 1}</v>\n    </o>\n  </a>\n");
        return xml.Append($"  <v n=\"ArrayType\" t=\"{T("EArrayType")}\">ArrayOfStruct</v>\n</o>").ToString();
    }

    /// <summary>A new table gets GUIDs of its own for the complex initialization of its data array (PROBES E7).</summary>
    private static string NewGuids(string text)
    {
        var list = XmlSpan.Parse(text).Child("LMGuids") ?? throw new InvalidOperationException("The template of the table has no LMGuids.");
        var guids = Regex.Replace(list.Outer, "<v>[0-9a-fA-F-]{36}</v>", _ => $"<v>{Guid.NewGuid()}</v>");
        return list.Replace(guids);
    }

    /// <summary>
    /// Puts another name in the data array, the column members and the copy of the array type of every table, where XAE has
    /// left the old one after a rename (SPEC_0_7 4.2 rule 5). Returns the number of changed occurrences.
    /// </summary>
    public int RenameTables(string oldName, string newName)
    {
        var count = 0;
        for (var i = 0; i < _elements.Count; i++)
        {
            if (_before.Elements[i].Type != TableType)
            {
                continue;
            }

            if (ValueOf(_elements[i], DataArray) is { Tag: "v" } value && StLexer.Find(Plain(value), oldName).Count() is var found and > 0)
            {
                count += found;
                _elements[i] = value.Replace($"<v n=\"Value\">{Quote(StLexer.Replace(Plain(value), oldName, newName))}</v>");
            }

            count += RenameInTable(i, oldName, newName);
        }

        return count;
    }

    /// <summary>Puts another name in the column members and the copy of the array type of every table. Returns the count.</summary>
    private int RenameInTable(int index, string oldName, string newName)
    {
        var count = 0;
        var root = XmlSpan.Parse(_elements[index]);
        var values = Members(root).Where(m => ColumnPlaces.ContainsKey(Number(m.Child("Id")))).Select(m => m.Child("Value")).OfType<XmlSpan>()
            .Concat(Members(root).Where(m => Number(m.Child("Id")) == DataVariableInformation).Select(m => m.Child("Value")).OfType<XmlSpan>()
                .SelectMany(v => TablePlaces(v).Select(p => p.Value)))
            .Where(v => v.Tag == "v")
            .OrderByDescending(v => v.Start).ToList();
        foreach (var value in values)
        {
            var quoted = value.Content.StartsWith('"');
            var text = Plain(value);
            if (StLexer.Find(text, oldName).Count() is var found and > 0)
            {
                count += found;
                var renamed = StLexer.Replace(text, oldName, newName);
                _elements[index] = string.Concat(_elements[index].AsSpan(0, value.ContentStart), quoted ? Quote(renamed) : Escape(renamed), _elements[index].AsSpan(value.ContentEnd));
            }
        }

        return count;
    }

    private static string Escape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// <summary>The members of the table in the template, besides those of its columns.</summary>
    private static readonly Lazy<HashSet<long>> TemplateMembers = new(() =>
    {
        var element = ElementSpans(Templates.Value).Single(e => Plain(e.Child("VisualElementTypeName")) == "VisuFbElemTable");
        return Members(element).Select(m => Number(m.Child("Id"))).Where(id => !ColumnIds.Contains(id))
            .Concat(VisuMap.Get(TableType).Properties.Select(p => p.Id)).Append(IsStatic).ToHashSet();
    });
}
