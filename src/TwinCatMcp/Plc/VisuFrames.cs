using System.Text.RegularExpressions;

namespace TwinCatMcp.Plc;

/// <summary>A parameter of a visualization, as its interface declares it.</summary>
public sealed record VisuParameter(string Name, bool InOut, string Type);

/// <summary>
/// The interface of a visualization and the values of frame parameters (SPEC_0_6 8.3, dev/PROBES.md I1 - I6). Only the forms
/// that the probes showed are written: VAR_INPUT and VAR_IN_OUT blocks with one "name : TYPE;" per line.
/// </summary>
public static partial class VisuFrames
{
    /// <summary>TypeClass of a VAR_INPUT of an elementary type, as XAE 4024.78 writes it (I2). Every VAR_IN_OUT is "Reference".</summary>
    private static readonly Dictionary<string, string> Elementary = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BOOL"] = "Bool", ["INT"] = "Int", ["REAL"] = "Real", ["STRING"] = "String",
    };

    [GeneratedRegex(@"^([A-Za-z_][A-Za-z0-9_]*)\s*:\s*([A-Za-z_][A-Za-z0-9_.]*)\s*;$")]
    private static partial Regex Declaration();

    /// <summary>
    /// The parameters, or a reason why the interface has a form that the server does not write: comments, initial values,
    /// other blocks, several names on a line (I1 probed none of them).
    /// </summary>
    public static IReadOnlyList<VisuParameter> Parse(string text, out string? problem)
    {
        var parameters = new List<VisuParameter>();
        problem = null;
        bool? inOut = null;
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (inOut is null)
            {
                inOut = line.ToUpperInvariant() switch
                {
                    "VAR_INPUT" => false,
                    "VAR_IN_OUT" => true,
                    _ => null,
                };
                if (inOut is null)
                {
                    problem = $"'{line}' is not VAR_INPUT or VAR_IN_OUT";
                    return [];
                }

                continue;
            }

            if (line.Equals("END_VAR", StringComparison.OrdinalIgnoreCase))
            {
                inOut = null;
                continue;
            }

            if (Declaration().Match(line) is not { Success: true } m)
            {
                problem = $"'{line}' is not of the form 'name : TYPE;' (comments, initial values, arrays and several names on a line are not supported)";
                return [];
            }

            if (parameters.Any(p => p.Name.Equals(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase)))
            {
                problem = $"{m.Groups[1].Value} is declared twice";
                return [];
            }

            parameters.Add(new VisuParameter(m.Groups[1].Value, inOut.Value, m.Groups[2].Value));
        }

        if (inOut is not null)
        {
            problem = "END_VAR is missing";
            return [];
        }

        return parameters;
    }

    /// <summary>The text of an interface with the lines as XAE writes them: blocks unindented, declarations with four spaces.</summary>
    public static IReadOnlyList<string> Lines(IReadOnlyList<VisuParameter> parameters)
    {
        var lines = new List<string>();
        foreach (var group in new[] { false, true }.Select(inOut => parameters.Where(p => p.InOut == inOut).ToList()).Where(g => g.Count > 0))
        {
            lines.Add(group[0].InOut ? "VAR_IN_OUT" : "VAR_INPUT");
            lines.AddRange(group.Select(p => $"    {p.Name} : {p.Type};"));
            lines.Add("END_VAR");
        }

        return lines;
    }

    /// <summary>
    /// The TypeClass of a frame node for the parameter, or null with the reason. kindOf gives the PlcKinds value of a type of the
    /// PLC project, null for a type that is not there.
    /// </summary>
    public static string? TypeClass(VisuParameter parameter, Func<string, int?> kindOf, out string? problem)
    {
        problem = null;
        if (parameter.InOut)
        {
            return "Reference"; // seen for INT, an enumeration, a structure and an FB (PROBES R1b, I2)
        }

        if (Elementary.TryGetValue(parameter.Type, out var elementary))
        {
            return elementary;
        }

        if (kindOf(parameter.Type) == PlcKinds.Enum)
        {
            return "Userdef";
        }

        problem = $"a VAR_INPUT of the type {parameter.Type} was not probed; possible are BOOL, INT, REAL, STRING, an enumeration of the PLC project, and any type by VAR_IN_OUT";
        return null;
    }

    /// <summary>
    /// True when the expression is one variable: a name with members and indexes, also a variable index (GVL.a[GVL.n]), as XAE
    /// accepts it for a VAR_IN_OUT (I4). Literals, calls, pointers and operators are not.
    /// </summary>
    public static bool IsVariable(string expression)
    {
        var tokens = PlcDeclaration.Tokenize(expression);
        if (tokens.Count == 0 || tokens[0].Kind != StKind.Name || StLexer.Reserved.Contains(tokens[0].Text))
        {
            return false;
        }

        var i = 1;
        while (i < tokens.Count)
        {
            if (tokens[i].Is(".") && i + 1 < tokens.Count && tokens[i + 1].Kind == StKind.Name)
            {
                i += 2;
            }
            else if (tokens[i].Is("["))
            {
                var depth = 0;
                do
                {
                    depth += tokens[i].Is("[") ? 1 : tokens[i].Is("]") ? -1 : 0;
                    i++;
                }
                while (depth > 0 && i < tokens.Count);
                if (depth > 0)
                {
                    return false;
                }
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>True for a STRING literal with a letter outside ASCII, which a STRING keeps in a code page of one byte per letter.</summary>
    public static bool HasNonAsciiString(string expression) =>
        PlcDeclaration.Tokenize(expression).Any(t => t.Kind == StKind.Literal && t.Text.StartsWith('\'') && t.Text.Any(c => c > 127));

    /// <summary>
    /// Why the value cannot be given to the parameter, or null. type is the declared type of the value when the variable check
    /// knows it (a single variable), otherwise null. Only certain differences are refused; the rest the build decides.
    /// </summary>
    public static string? Refusal(VisuParameter parameter, string value, string? type)
    {
        if (parameter.InOut && !IsVariable(value))
        {
            return $"the VAR_IN_OUT {parameter.Name} needs a variable, also an array element; '{value}' is a literal or an expression (XAE: \"must not be assigned\")";
        }

        if (type is null)
        {
            return null;
        }

        var wanted = Family(parameter.Type);
        var given = Family(type);
        if (parameter.InOut)
        {
            return Base(type).Equals(Base(parameter.Type), StringComparison.OrdinalIgnoreCase) ? null
                : $"the VAR_IN_OUT {parameter.Name} has the type {parameter.Type}, '{value}' has the type {type}";
        }

        // An enumeration and a number may convert into each other; that the build decides.
        var open = (wanted, given) is ("number", "number") or ("named", "number") or ("number", "named");
        return open || (wanted == given && (wanted != "named" || Base(type).Equals(parameter.Type, StringComparison.OrdinalIgnoreCase))) ? null
            : $"{parameter.Name} has the type {parameter.Type}, '{value}' has the type {type}";
    }

    /// <summary>STRING(80) and STRING are one family; so are the numbers, which the compiler may convert.</summary>
    private static string Family(string type) => Base(type).ToUpperInvariant() switch
    {
        "BOOL" => "bool",
        "STRING" or "WSTRING" => Base(type).ToUpperInvariant(),
        "SINT" or "INT" or "DINT" or "LINT" or "USINT" or "UINT" or "UDINT" or "ULINT" or "BYTE" or "WORD" or "DWORD" or "LWORD" or "REAL" or "LREAL" => "number",
        "TIME" or "LTIME" or "DATE" or "TOD" or "DT" or "TIME_OF_DAY" or "DATE_AND_TIME" => Base(type).ToUpperInvariant(),
        _ => "named",
    };

    private static string Base(string type) => type.Split('(', '[')[0].Trim();
}
