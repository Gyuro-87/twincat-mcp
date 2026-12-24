using System.Globalization;

namespace TwinCatMcp.Plc;

/// <summary>A column of a table: a field of the structure and the class of its type, as XAE writes it (Bool, Int, ...).</summary>
public sealed record VisuTableColumn(string Field, string TypeClass);

/// <summary>
/// The data array of a table as XAE copies it into the element (SPEC_0_7 section 4, PROBES E6 - E8 and M31): the expression,
/// the type as written ("ARRAY [1..nRows] OF ST_Row"), the first index, the number of rows, the qualified constant of the
/// upper bound (null for a number) and one column per field.
/// </summary>
public sealed record VisuTableData(string DataArray, string ArrayType, int First, int Rows, string? Bound, IReadOnlyList<VisuTableColumn> Columns);

/// <summary>What a table can show, and how the server finds it in the declarations (SPEC_0_7 4.2).</summary>
public static class VisuTable
{
    /// <summary>XAE 4024.78 shows at most ten columns in a table made by this server: the fixture has ten (PROBES, M31).</summary>
    public const int MaxColumns = 10;

    /// <summary>The field types of the fixture and the TypeClass that XAE writes for them (PROBES, M31). No other type is written.</summary>
    public static readonly IReadOnlyDictionary<string, string> TypeClasses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["BOOL"] = "Bool", ["INT"] = "Int", ["DINT"] = "DInt", ["UDINT"] = "UDInt", ["WORD"] = "Word",
        ["REAL"] = "Real", ["LREAL"] = "LReal", ["STRING"] = "String", ["TIME"] = "Time", ["BYTE"] = "Byte",
    };

    private const string Form = "Only ARRAY[<number>..<number or VAR_GLOBAL CONSTANT>] OF <structure> is supported";

    /// <summary>The data array as the table must copy it. Throws with the reason when the server cannot write it.</summary>
    /// <param name="local">The interface of the visualization.</param>
    internal static VisuTableData Resolve(VariableCheck check, string expression, string? local)
    {
        var data = expression.Trim();
        if (data.Length == 0 || data.Any(char.IsControl))
        {
            throw Refused(expression, "give the array variable, e.g. GVL_Data.aRows");
        }

        var tokens = PlcDeclaration.Tokenize(data);
        if (tokens.Any(t => t.Kind != StKind.Name && !t.Is(".")) || tokens[0].Kind != StKind.Name || tokens[^1].Kind != StKind.Name)
        {
            throw Refused(data, "it must be a plain variable path such as GVL_Data.aRows, without index or operator");
        }

        var result = check.Check(data, local);
        if (result.State != VariableState.Found || result.TypeTokens is not { } type)
        {
            throw Refused(data, result.State == VariableState.Found ? "its type is not known" : result.Reason ?? "it is not declared");
        }

        // ARRAY [ lo .. hi ] OF Name, with hi a number, a name or a qualified name.
        var text = string.Join(" ", type.Select(t => t.Text));
        if (type.Count < 8 || !type[0].Is("ARRAY") || !type[1].Is("[") || type[2].Kind != StKind.Literal || !type[3].Is(".."))
        {
            throw Refused(data, $"its type is {text}. {Form}");
        }

        var close = Enumerable.Range(4, type.Count - 4).FirstOrDefault(i => type[i].Is("]"));
        if (close == 0 || close + 3 != type.Count || !type[close + 1].Is("OF") || type[close + 2].Kind != StKind.Name)
        {
            throw Refused(data, $"its type is {text}. {Form}, with one dimension");
        }

        var upper = type.Skip(4).Take(close - 4).ToList();
        var first = Number(type[2].Text) ?? throw Refused(data, $"the lower bound {type[2].Text} is not a whole number. {Form}");
        var (last, bound) = upper switch
        {
            [{ Kind: StKind.Literal } literal] => (Number(literal.Text) ?? throw Refused(data, $"the upper bound {literal.Text} is not a whole number. {Form}"), null),
            [{ Kind: StKind.Name } name] => Constant(check, data, null, name.Text),
            [{ Kind: StKind.Name } list, var dot, { Kind: StKind.Name } name] when dot.Is(".") => Constant(check, data, list.Text, name.Text),
            _ => throw Refused(data, $"its type is {text}. {Form}{(upper.Any(t => t.Is(",")) ? ", with one dimension" : "")}"),
        };

        if (last < first || last - first >= short.MaxValue)
        {
            throw Refused(data, $"the bounds {first}..{last} give no rows");
        }

        var structure = type[close + 2].Text;
        var symbol = check.Named(structure);
        if (symbol is null || symbol.Kind != PlcKinds.Struct)
        {
            throw Refused(data, $"its elements are of the type {structure}, which is not a structure of this PLC project. {Form}");
        }

        var declaration = check.DeclarationOf(symbol);
        if (declaration is not { Complete: true } || declaration.Bases.Count > 0)
        {
            throw Refused(data, declaration is null ? $"the declaration of {structure} cannot be read"
                : declaration.Bases.Count > 0 ? $"{structure} extends another structure, which was not probed" : $"the declaration of {structure} was not fully understood");
        }

        var columns = new List<VisuTableColumn>();
        foreach (var field in declaration.Fields.Values)
        {
            var typeClass = field.Type is [{ Kind: StKind.Name } single] && TypeClasses.TryGetValue(single.Text, out var found) ? found : null;
            columns.Add(new VisuTableColumn(field.Name, typeClass
                ?? throw Refused(data, $"the field {structure}.{field.Name} has the type {string.Concat(field.Type.Select(t => t.Text))}. "
                    + $"A table made by this server shows only the types {string.Join(", ", TypeClasses.Keys)}")));
        }

        if (columns.Count is 0 or > MaxColumns)
        {
            throw Refused(data, $"{structure} has {columns.Count} fields; a table made by this server has 1 to {MaxColumns} columns, one per field");
        }

        var written = string.Concat(upper.Select(t => t.Text));
        return new VisuTableData(data, $"ARRAY [{type[2].Text}..{written}] OF {structure}", first, last - first + 1, bound, columns);
    }

    /// <summary>The value and the qualified name of a VAR_GLOBAL CONSTANT with a whole number as its value.</summary>
    private static (int Value, string Qualified) Constant(VariableCheck check, string data, string? list, string name)
    {
        // An unqualified name: first the variable list of the array, then all lists.
        var root = PlcDeclaration.Tokenize(data)[0].Text;
        var lists = list is not null
            ? check.Named(list) is { Kind: PlcKinds.Gvl } named ? [named] : []
            : check.Lists.OrderBy(l => l.Name.Equals(root, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();
        var found = lists.Select(l => (List: l, Value: ConstantIn(l, name))).Where(f => f.Value is not null).ToList();
        if (list is null && found.Count > 1 && found[0].List.Name.Equals(root, StringComparison.OrdinalIgnoreCase))
        {
            found = [found[0]];
        }

        return found switch
        {
            [var one] => (one.Value!.Value, $"{one.List.Name}.{name}"),
            [] => throw Refused(data, $"the upper bound {(list is null ? name : $"{list}.{name}")} is not a VAR_GLOBAL CONSTANT with a whole number as its value. {Form}"),
            _ => throw Refused(data, $"the upper bound {name} is a constant in {string.Join(" and ", found.Select(f => f.List.Name))}"),
        };
    }

    /// <summary>The value of "name : TYPE := number;" in a VAR_GLOBAL CONSTANT block of the list, or null.</summary>
    internal static int? ConstantIn(PlcSymbol list, string name)
    {
        if (list.Declaration() is not { } text)
        {
            return null;
        }

        var tokens = PlcDeclaration.Tokenize(text);
        var constant = false;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Is("VAR_GLOBAL"))
            {
                constant = i + 1 < tokens.Count && tokens[i + 1].Is("CONSTANT");
            }
            else if (tokens[i].Is("END_VAR"))
            {
                constant = false;
            }
            else if (constant && tokens[i].Kind == StKind.Name && tokens[i].Text.Equals(name, StringComparison.OrdinalIgnoreCase)
                && i + 5 < tokens.Count && tokens[i + 1].Is(":") && tokens[i + 2].Kind == StKind.Name && tokens[i + 3].Is(":=")
                && tokens[i + 4].Kind == StKind.Literal && tokens[i + 5].Is(";") && (i == 0 || tokens[i - 1].Is(";") || tokens[i - 1].Is("CONSTANT")))
            {
                return Number(tokens[i + 4].Text);
            }
        }

        return null;
    }

    private static int? Number(string text) =>
        int.TryParse(text.Replace("_", "", StringComparison.Ordinal), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static ToolException Refused(string data, string reason) =>
        new($"A table cannot show '{data}': {reason}. Nothing was changed.");
}
