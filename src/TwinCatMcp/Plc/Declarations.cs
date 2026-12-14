using System.Text.RegularExpressions;

namespace TwinCatMcp.Plc;

/// <summary>Checks that keep an object and its declaration consistent. XAE stores a wrong header without any error.</summary>
public static partial class Declarations
{
    [GeneratedRegex(@"\A(?<keyword>[A-Z_]+)(?:\s+(?:PUBLIC|PRIVATE|PROTECTED|INTERNAL|ABSTRACT|FINAL)\b)*(?:\s+(?<name>\w+))?", RegexOptions.IgnoreCase)]
    private static partial Regex Header();

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9]*(?:_[A-Za-z0-9]+)*_?\z|\A_[A-Za-z0-9]+(?:_[A-Za-z0-9]+)*\z")]
    private static partial Regex Identifier();

    private static string? RequiredKeyword(int kind) => kind switch
    {
        PlcKinds.Program => "PROGRAM",
        PlcKinds.Function => "FUNCTION",
        PlcKinds.FunctionBlock => "FUNCTION_BLOCK",
        PlcKinds.Interface => "INTERFACE",
        PlcKinds.Method or PlcKinds.InterfaceMethod => "METHOD",
        PlcKinds.Property or PlcKinds.InterfaceProperty => "PROPERTY",
        PlcKinds.Struct or PlcKinds.Enum or PlcKinds.Union or PlcKinds.Alias => "TYPE",
        PlcKinds.Gvl or PlcKinds.ParameterList => "VAR_GLOBAL",
        _ => null, // property accessors only have VAR blocks
    };

    /// <summary>Reason why the text cannot be the declaration of this object, or null.</summary>
    public static string? Check(int kind, string name, string declaration)
    {
        if (RequiredKeyword(kind) is not { } keyword)
        {
            return null;
        }

        var isList = keyword == "VAR_GLOBAL";
        if (isList && string.IsNullOrWhiteSpace(declaration))
        {
            return null; // an empty variable list is valid
        }

        var header = Header().Match(SkipCommentsAndPragmas(declaration));
        var expected = isList ? keyword : $"{keyword} {name}";
        if (!header.Success || !header.Groups["keyword"].Value.Equals(keyword, StringComparison.OrdinalIgnoreCase))
        {
            return $"The declaration of {name} must start with '{expected}'; comments and pragmas may come first.";
        }

        return isList || header.Groups["name"].Value.Equals(name, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"The declaration names '{header.Groups["name"].Value}', but the object is '{name}'. Use rename_object to rename it.";
    }

    public static void CheckName(string name)
    {
        if (!Identifier().IsMatch(name))
        {
            throw new ToolException($"'{name}' is not a valid IEC identifier (letters, digits and single underscores, no leading digit).");
        }
    }

    /// <summary>Text from the first token that is neither comment nor pragma.</summary>
    internal static string SkipCommentsAndPragmas(string text)
    {
        var i = 0;
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                i++;
            }
            else if (At("//"))
            {
                i = IndexAfter("\n");
            }
            else if (text[i] == '{')
            {
                i = IndexAfter("}");
            }
            else if (At("(*"))
            {
                var depth = 0; // TwinCAT allows nested comments
                do
                {
                    if (At("(*"))
                    {
                        depth++;
                        i += 2;
                    }
                    else if (At("*)"))
                    {
                        depth--;
                        i += 2;
                    }
                    else
                    {
                        i++;
                    }
                }
                while (depth > 0 && i < text.Length);
            }
            else
            {
                return text[i..];
            }
        }

        return "";

        bool At(string token) => string.CompareOrdinal(text, i, token, 0, token.Length) == 0;

        int IndexAfter(string token) => text.IndexOf(token, i, StringComparison.Ordinal) is >= 0 and var found ? found + token.Length : text.Length;
    }
}
