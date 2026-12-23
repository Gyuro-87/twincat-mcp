using System.Text.RegularExpressions;

namespace TwinCatMcp.Plc;

/// <summary>A parameter of a visualization, as its interface declares it.</summary>
public sealed record VisuParameter(string Name, bool InOut, string Type);

/// <summary>
/// The interface of a visualization and the values of frame parameters (SPEC_0_6 8.3 and 8.4, dev/PROBES.md I1 - I8). Only the
/// forms that the probes showed are written: VAR_INPUT and VAR_IN_OUT blocks with one "name : TYPE;" per line.
/// </summary>
public static partial class VisuFrames
{
    /// <summary>
    /// TypeClass and QualifiedName of a VAR_INPUT of an elementary type, as XAE 4024.78 writes them (I2, I7, I8). Every VAR_IN_OUT
    /// is "Reference". XAE writes TOD and DT with their long names.
    /// </summary>
    private static readonly Dictionary<string, (string TypeClass, string Name)> Elementary = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BOOL"] = ("Bool", "BOOL"), ["BYTE"] = ("Byte", "BYTE"), ["WORD"] = ("Word", "WORD"), ["DWORD"] = ("DWord", "DWORD"), ["LWORD"] = ("LWord", "LWORD"),
        ["SINT"] = ("SInt", "SINT"), ["USINT"] = ("USInt", "USINT"), ["INT"] = ("Int", "INT"), ["UINT"] = ("UInt", "UINT"),
        ["DINT"] = ("DInt", "DINT"), ["UDINT"] = ("UDInt", "UDINT"), ["LINT"] = ("LInt", "LINT"), ["ULINT"] = ("ULInt", "ULINT"),
        ["REAL"] = ("Real", "REAL"), ["LREAL"] = ("LReal", "LREAL"), ["STRING"] = ("String", "STRING"), ["WSTRING"] = ("WString", "WSTRING"),
        ["TIME"] = ("Time", "TIME"), ["LTIME"] = ("LTime", "LTIME"), ["DATE"] = ("Date", "DATE"),
        ["TOD"] = ("TimeOfDay", "TIME_OF_DAY"), ["TIME_OF_DAY"] = ("TimeOfDay", "TIME_OF_DAY"),
        ["DT"] = ("DateAndTime", "DATE_AND_TIME"), ["DATE_AND_TIME"] = ("DateAndTime", "DATE_AND_TIME"),
    };

    /// <summary>Bits of the integers and bit strings, for the refusal of a narrowing (I8).</summary>
    private static readonly Dictionary<string, int> Bits = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SINT"] = 8, ["USINT"] = 8, ["BYTE"] = 8, ["INT"] = 16, ["UINT"] = 16, ["WORD"] = 16, ["DINT"] = 32, ["UDINT"] = 32, ["DWORD"] = 32,
        ["LINT"] = 64, ["ULINT"] = 64, ["LWORD"] = 64,
    };

    private const string Possible = "possible for a VAR_INPUT are BOOL, the integers and bit strings, REAL, LREAL, STRING, STRING(n), WSTRING, TIME, LTIME, DATE, TOD, DT, "
        + "and an enumeration, structure or alias of the PLC project; any type by VAR_IN_OUT";

    [GeneratedRegex(@"^([A-Za-z_][A-Za-z0-9_]*)\s*:\s*([A-Za-z_][A-Za-z0-9_.]*(?:\(\s*[A-Za-z0-9_.]+\s*\))?)\s*;$")]
    private static partial Regex Declaration();

    /// <summary>STRING or WSTRING with a length, as STRING(80) or STRING(GVL_Const.nLen); the base and the length.</summary>
    [GeneratedRegex(@"^(W?STRING)\s*\(\s*([A-Za-z0-9_.]+)\s*\)$", RegexOptions.IgnoreCase)]
    private static partial Regex Sized();

    /// <summary>The type as XAE names it in the node of a parameter (I7, I8): long names of TOD and DT, a length without spaces.</summary>
    public static string QualifiedName(string type)
    {
        var text = type.Trim();
        return Elementary.TryGetValue(text, out var e) ? e.Name
            : Sized().Match(text) is { Success: true } m ? $"{m.Groups[1].Value.ToUpperInvariant()}({m.Groups[2].Value})"
            : text;
    }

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

            if (Declaration().Match(line) is not { Success: true } m || (m.Groups[2].Value.Contains('(') && !Sized().IsMatch(m.Groups[2].Value)))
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

    /// <summary>
    /// The parameters of an interface that a page already has, which may hold comments written in XAE: they are taken out first
    /// (SPEC_0_7 2.2 rule 1, probe F1). Initial values and pragmas stay refused.
    /// </summary>
    public static IReadOnlyList<VisuParameter> ParseExisting(string text, out string? problem) => Parse(StLexer.StripComments(text), out problem);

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
            return elementary.TypeClass;
        }

        if (Sized().Match(parameter.Type) is { Success: true } sized)
        {
            if (sized.Groups[1].Value.Equals("STRING", StringComparison.OrdinalIgnoreCase))
            {
                return "String";
            }

            problem = $"a VAR_INPUT of the type {parameter.Type} was not probed (WSTRING with a length); {Possible}";
            return null;
        }

        if (kindOf(parameter.Type) is PlcKinds.Enum or PlcKinds.Struct or PlcKinds.Alias)
        {
            return "Userdef";
        }

        problem = $"a VAR_INPUT of the type {parameter.Type} was not probed, or the type is not in the PLC project; {Possible}";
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
    public static bool IsString(string type) => Family(type) == "STRING";

    public static bool HasNonAsciiString(string expression) =>
        PlcDeclaration.Tokenize(expression).Any(t => t.Kind == StKind.Literal && t.Text.StartsWith('\'') && t.Text.Any(c => c > 127));

    /// <summary>
    /// Why the value cannot be given to the parameter, or null. type is the declared type of the value when the variable check
    /// knows it (a single variable), otherwise null. Only certain differences are refused; the rest the build decides.
    /// </summary>
    /// <param name="follow">Follows the aliases of a type of the project; the type of the value is already followed (SPEC_0_7 2.2 rule 3).</param>
    public static string? Refusal(VisuParameter parameter, string value, string? type, Func<string, int?>? kindOf = null, Func<string, string>? follow = null)
    {
        var target = follow?.Invoke(parameter.Type) ?? parameter.Type;
        if (parameter.InOut && !IsVariable(value))
        {
            return $"the VAR_IN_OUT {parameter.Name} needs a variable, also an array element; '{value}' is a literal or an expression (XAE: \"must not be assigned\")";
        }

        var wanted = Family(target);
        if (!parameter.InOut && wanted == "WSTRING" && PlcDeclaration.Tokenize(value) is [{ Kind: StKind.Literal } literal] && literal.Text.StartsWith('\''))
        {
            return $"{parameter.Name} is a WSTRING; give the literal in double quotes (\"{literal.Text[1..^1]}\"), XAE does not convert a STRING literal";
        }

        if (type is null)
        {
            return null;
        }

        var written = target.Equals(parameter.Type, StringComparison.OrdinalIgnoreCase) ? parameter.Type : $"{parameter.Type} (an alias of {target})";
        var differ = $"{parameter.Name} has the type {written}, '{value}' has the type {type}";
        if (parameter.InOut)
        {
            return Base(type).Equals(Base(target), StringComparison.OrdinalIgnoreCase) ? null : $"the VAR_IN_OUT {differ}";
        }

        // Only what the build of probe I8 refused; other pairs are left to the build.
        var given = Family(type);
        return (wanted, given) switch
        {
            ("STRING", "WSTRING") or ("WSTRING", "STRING") => differ,
            ("integer", "integer") => Bits[Base(type)] > Bits[Base(target)] ? $"{differ}, which has more bits" : null,
            ("time", "integer" or "real") => differ,
            ("named", "integer" or "real" or "bool" or "STRING" or "WSTRING" or "time") when kindOf?.Invoke(target) == PlcKinds.Struct => differ,
            ("named", "named") when kindOf?.Invoke(target) is PlcKinds.Struct or PlcKinds.Enum
                && !Base(type).Equals(target, StringComparison.OrdinalIgnoreCase) => differ,
            _ => null,
        };
    }

    /// <summary>Families of types for the comparison of values (I8).</summary>
    private static string Family(string type) => Base(type).ToUpperInvariant() switch
    {
        "BOOL" => "bool",
        "STRING" or "WSTRING" => Base(type).ToUpperInvariant(),
        var b when Bits.ContainsKey(b) => "integer",
        "REAL" or "LREAL" => "real",
        "TIME" or "LTIME" or "DATE" or "TOD" or "DT" or "TIME_OF_DAY" or "DATE_AND_TIME" => "time",
        _ => "named",
    };

    private static string Base(string type) => type.Split('(', '[')[0].Trim();
}
