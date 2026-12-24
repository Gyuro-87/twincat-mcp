namespace TwinCatMcp.Plc;

public enum VariableState
{
    Found,
    NotChecked,
    Missing,
}

/// <param name="Reason">Why it is not found. Null for Found.</param>
public sealed record VariableResult(VariableState State, string? Reason = null)
{
    public static readonly VariableResult Found = new(VariableState.Found);

    /// <summary>The declared type, such as "STRING(80)", when the expression is a single variable whose type is known; aliases are followed.</summary>
    public string? Type { get; init; }

    /// <summary>The declared type as tokens, aliases followed, when Type is set.</summary>
    internal IReadOnlyList<StToken>? TypeTokens { get; init; }
}

/// <summary>An object of a PLC project. The text and the members are read only when an expression needs them.</summary>
/// <param name="Excluded">Excluded from the build, so the compiler does not know it.</param>
public sealed record PlcSymbol(string Name, int Kind, Func<string?> Declaration, Func<IReadOnlyList<PlcSymbol>> Members, bool Excluded = false);

/// <summary>
/// Resolves the variables of an expression against the declarations of one PLC project (SPEC_0_6 3.2). Missing only when that
/// is certain: everything unknown, such as library types, calls and pointers, is NotChecked. Types are not compared.
/// </summary>
public sealed class VariableCheck(IReadOnlyList<PlcSymbol> objects)
{
    private const int MaxSimilar = 3;

    private static readonly HashSet<string> Signs =
        ["(", ")", "[", "]", ",", "+", "-", "*", "/", "=", "<>", "<", ">", "<=", ">=", "&"];

    private readonly ILookup<string, PlcSymbol> _byName = objects.ToLookup(o => o.Name, StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<PlcSymbol, PlcDeclaration?> _declarations = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PlcSymbol, IReadOnlyList<PlcSymbol>> _members = new(ReferenceEqualityComparer.Instance);

    private sealed record Step(char Kind, string Name = "", int Count = 0); // '.' member, '[' index, '^' pointer, '(' call

    /// <summary>The type with aliases followed, as Check does for the type of a variable (A_Pos : ST_Pos gives ST_Pos); otherwise as given.</summary>
    public string FollowAliases(string type)
    {
        var tokens = PlcDeclaration.Tokenize(type).ToList();
        var aliases = 0;
        while (NamedType(tokens) is { } alias && Declared(alias) is { Alias: { } target } && Usable(alias) is null && ++aliases <= 20)
        {
            tokens = target.ToList();
        }

        return aliases == 0 ? type.Trim() : string.Concat(tokens.Select(t => t.Text));
    }

    /// <param name="local">Declarations that only this expression sees: the interface of the visualization.</param>
    public VariableResult Check(string expression, string? local = null)
    {
        var tokens = PlcDeclaration.Tokenize(expression);
        var locals = PlcDeclaration.OfVariables(local ?? "");
        var results = new List<VariableResult>();
        var whole = false; // the expression is one variable and nothing else
        var i = 0;
        while (i < tokens.Count)
        {
            Next(ref i);
        }

        return whole ? results[0] : (results.MaxBy(r => r.State) ?? VariableResult.Found) with { Type = null, TypeTokens = null };

        void Next(ref int at)
        {
            var token = tokens[at];
            if (token.Kind == StKind.Literal || (token.Kind == StKind.Sign && Signs.Contains(token.Text)))
            {
                at++;
            }
            else if (token.Kind == StKind.Sign)
            {
                results.Add(Unknown($"'{token.Text}' is not understood here"));
                at = tokens.Count; // what follows can mean anything
            }
            else if (at + 1 < tokens.Count && (tokens[at + 1].Is(":=") || tokens[at + 1].Is("=>")))
            {
                results.Add(Unknown($"{token.Text} {tokens[at + 1].Text} is an argument or an assignment"));
                at += 2;
            }
            else if (token.Is("THIS") || token.Is("SUPER") || (at + 1 < tokens.Count && tokens[at + 1].Is("#")))
            {
                results.Add(Unknown($"{token.Text} is not understood here"));
                at = tokens.Count;
            }
            else if (StLexer.Reserved.Contains(token.Text) && !(at + 1 < tokens.Count && tokens[at + 1].Is("(") && !Operators.Contains(token.Text)))
            {
                at++;
            }
            else
            {
                var first = at == 0;
                at++;
                var steps = Steps(ref at);
                results.Add(Resolve(token.Text, steps, locals));
                whole = first && at == tokens.Count && results.Count == 1;
            }
        }

        List<Step> Steps(ref int at)
        {
            var steps = new List<Step>();
            while (at < tokens.Count)
            {
                if (tokens[at].Is(".") && at + 1 < tokens.Count && tokens[at + 1].Kind != StKind.Sign)
                {
                    steps.Add(new Step('.', tokens[at + 1].Text));
                    at += 2;
                }
                else if (tokens[at].Is("^"))
                {
                    steps.Add(new Step('^'));
                    at++;
                }
                else if (tokens[at].Is("[") || tokens[at].Is("("))
                {
                    var (open, close) = (tokens[at].Text, tokens[at].Is("[") ? "]" : ")");
                    var count = 1;
                    at++;
                    while (at < tokens.Count && !tokens[at].Is(close))
                    {
                        if (tokens[at].Is(","))
                        {
                            count++;
                            at++;
                        }
                        else if (tokens[at].Is("("))
                        {
                            Group(ref at);
                        }
                        else
                        {
                            Next(ref at);
                        }
                    }

                    at++;
                    steps.Add(new Step(open[0], Count: count));
                }
                else
                {
                    break;
                }
            }

            return steps;
        }

        void Group(ref int at)
        {
            at++;
            while (at < tokens.Count && !tokens[at].Is(")"))
            {
                if (tokens[at].Is("("))
                {
                    Group(ref at);
                }
                else
                {
                    Next(ref at);
                }
            }

            at++;
        }
    }

    /// <summary>The one object of the PLC project with this name, or null.</summary>
    internal PlcSymbol? Named(string name) => _byName[name].ToList() is [{ } one] ? one : null;

    /// <summary>The declaration of an object, or null when it cannot be read or has compiler directives.</summary>
    internal PlcDeclaration? DeclarationOf(PlcSymbol symbol) => Usable(symbol) is null ? Declared(symbol) : null;

    /// <summary>The variable lists of the PLC project.</summary>
    internal IEnumerable<PlcSymbol> Lists => objects.Where(o => o.Kind == PlcKinds.Gvl);

    private static readonly HashSet<string> Operators = new(StringComparer.OrdinalIgnoreCase) { "AND", "OR", "XOR", "NOT", "MOD", "AND_THEN", "OR_ELSE" };

    private static VariableResult Unknown(string reason) => new(VariableState.NotChecked, reason);

    private VariableResult Resolve(string root, List<Step> steps, PlcDeclaration locals)
    {
        if (steps.Count > 0 && steps[0].Kind == '(')
        {
            return Unknown($"{root}() is a call");
        }

        if (!locals.Complete || locals.Conditional)
        {
            return Unknown("the interface of the visualization was not fully understood");
        }

        if (locals.Fields.TryGetValue(root, out var parameter))
        {
            return Walk(root, parameter.Type, steps, 0);
        }

        if (_byName[root].ToList() is { Count: > 0 } found)
        {
            if (found.Count > 1)
            {
                return Unknown($"{root} exists more than once");
            }

            var owner = found[0];
            if (owner.Kind is not (PlcKinds.Gvl or PlcKinds.ParameterList or PlcKinds.Program or PlcKinds.Enum))
            {
                return Unknown($"{owner.Name} is a {PlcKinds.NameOf(owner.Kind)}, not a variable");
            }

            return steps.Count == 0 || steps[0].Kind != '.' ? Unknown($"{owner.Name} is a {PlcKinds.NameOf(owner.Kind)}, not a variable") : Member(owner.Name, owner, steps, 0);
        }

        var lists = objects.Where(o => o.Kind is PlcKinds.Gvl or PlcKinds.ParameterList).ToList();
        var owners = lists.Where(o => Declared(o)?.Fields.ContainsKey(root) == true).ToList();
        var direct = owners.Where(o => Declared(o) is { QualifiedOnly: false }).ToList();
        if (direct.Count == 1)
        {
            return Usable(direct[0]) is { } problem ? Unknown(problem) : Walk(root, Declared(direct[0])!.Fields[root].Type, steps, 0);
        }

        if (direct.Count > 1)
        {
            return Unknown($"{root} is declared in {string.Join(" and ", direct.Select(o => o.Name))}");
        }

        var values = objects.Where(o => o.Kind == PlcKinds.Enum && Declared(o) is { } d && d.EnumValues.Contains(root)).ToList();
        if (steps.Count == 0 && values.Any(o => !Declared(o)!.QualifiedOnly && Usable(o) is null))
        {
            return VariableResult.Found;
        }

        var qualified = owners.Concat(values).Select(o => $"{o.Name}.{root}").ToList();
        return Unknown($"{root} is not in this PLC project, it can come from a library"
            + Similar(root, qualified.Count > 0 ? qualified : Near(root, objects.Select(o => o.Name)
                .Concat(lists.Where(o => Declared(o) is { QualifiedOnly: false }).SelectMany(o => Declared(o)!.Fields.Keys)).Concat(locals.Fields.Keys))));
    }

    /// <summary>Follows the steps from a value of this type.</summary>
    private VariableResult Walk(string path, IReadOnlyList<StToken> type, List<Step> steps, int at)
    {
        var aliases = 0;
        while (at < steps.Count)
        {
            var step = steps[at];
            if (type.Count > 2 && type[0].Is("REFERENCE") && type[1].Is("TO"))
            {
                type = type.Skip(2).ToList();
                continue;
            }

            if (NamedType(type) is { } owner)
            {
                if (Declared(owner) is { Alias: { } target })
                {
                    if (Usable(owner) is { } problem || ++aliases > 20)
                    {
                        return Unknown($"{owner.Name} cannot be followed");
                    }

                    type = target;
                    continue;
                }

                return step.Kind == '.' ? Member(path, owner, steps, at) : Unknown($"{path}: {owner.Name} with '{step.Kind}'");
            }

            if (step.Kind == '[' && type.Count > 0 && type[0].Is("ARRAY") && ArrayOf(type) is var (dimensions, element) && dimensions == step.Count)
            {
                (path, type) = ($"{path}[]", element);
                at++;
                continue;
            }

            return Unknown(step.Kind switch
            {
                '(' => $"{path}() is a call",
                '^' => $"{path}^ is a pointer",
                _ => $"{path} has the type {string.Join(" ", type.Take(4).Select(t => t.Text))}, which is not followed",
            });
        }

        while (NamedType(type) is { } alias && Declared(alias) is { Alias: { } target } && Usable(alias) is null && ++aliases <= 20)
        {
            type = target;
        }

        return VariableResult.Found with { Type = string.Concat(type.Select(t => t.Text)), TypeTokens = type };
    }

    /// <summary>steps[at] is a member of the owner.</summary>
    private VariableResult Member(string path, PlcSymbol owner, List<Step> steps, int at)
    {
        var name = steps[at].Name;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var doubt = (string?)null;
        var queue = new Queue<PlcSymbol>([owner]);
        var seen = new HashSet<PlcSymbol>(ReferenceEqualityComparer.Instance);
        while (queue.TryDequeue(out var current))
        {
            if (!seen.Add(current))
            {
                continue;
            }

            if (Usable(current) is { } problem)
            {
                return Unknown(problem);
            }

            var declared = Declared(current)!;
            if (declared.EnumValues.Contains(name))
            {
                return at + 1 == steps.Count ? VariableResult.Found : Unknown($"{path}.{name} is an enumeration value");
            }

            if (declared.Fields.TryGetValue(name, out var field))
            {
                return field.Reachable ? Walk($"{path}.{field.Name}", field.Type, steps, at + 1) : Unknown($"{path}.{field.Name} cannot be used from outside");
            }

            foreach (var member in MembersOf(current))
            {
                if (member.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return member.Kind is PlcKinds.Property or PlcKinds.InterfaceProperty && PlcDeclaration.OfProperty(member.Declaration() ?? "") is { } type
                        ? Walk($"{path}.{member.Name}", type, steps, at + 1)
                        : Unknown($"{path}.{member.Name} is a {PlcKinds.NameOf(member.Kind)}");
                }

                names.Add(member.Name);
            }

            names.UnionWith(declared.Fields.Keys);
            names.UnionWith(declared.EnumValues);
            doubt ??= declared.Complete ? null : $"the declaration of {current.Name} was not fully understood";
            foreach (var parent in declared.Bases)
            {
                if (_byName[parent].ToList() is [{ } one])
                {
                    queue.Enqueue(one);
                }
                else
                {
                    doubt ??= $"{current.Name} extends {parent}, which is not in this PLC project";
                }
            }
        }

        // Names that start with two underscores come from the compiler.
        return doubt is not null || name.StartsWith("__", StringComparison.Ordinal) || !(char.IsAsciiLetter(name[0]) || name[0] == '_')
            ? Unknown($"{path} has no {name} in this PLC project{(doubt is null ? "" : $", but {doubt}")}")
            : new VariableResult(VariableState.Missing, $"{path} has no {name}{Similar(name, Near(name, names))}");
    }

    /// <summary>Why nothing can be said about the content of the object, or null.</summary>
    private string? Usable(PlcSymbol symbol) =>
        symbol.Excluded ? $"{symbol.Name} is excluded from the build"
        : Declared(symbol) is not { } declared ? $"{symbol.Name} has no declaration that can be read"
        : declared.Conditional ? $"{symbol.Name} has compiler directives such as {{IF}}"
        : null;

    private PlcDeclaration? Declared(PlcSymbol symbol)
    {
        if (!_declarations.TryGetValue(symbol, out var declared))
        {
            declared = symbol.Declaration() is not { } text ? null
                : symbol.Kind is PlcKinds.Struct or PlcKinds.Union or PlcKinds.Enum or PlcKinds.Alias ? PlcDeclaration.OfType(text)
                : PlcDeclaration.OfVariables(text);
            _declarations[symbol] = declared;
        }

        return declared;
    }

    private IReadOnlyList<PlcSymbol> MembersOf(PlcSymbol symbol) =>
        _members.TryGetValue(symbol, out var members) ? members : _members[symbol] = symbol.Members();

    /// <summary>FB_Motor, also with arguments or FB_Init values. Null for elementary types, types of a library and everything else.</summary>
    private PlcSymbol? NamedType(IReadOnlyList<StToken> type) =>
        type.Count > 0 && type[0].Kind == StKind.Name && (type.Count == 1 || type[1].Is("(") || type[1].Is("[")) && _byName[type[0].Text].ToList() is [{ } one]
        && one.Kind is PlcKinds.Struct or PlcKinds.Union or PlcKinds.Enum or PlcKinds.Alias or PlcKinds.FunctionBlock or PlcKinds.Interface ? one : null;

    private static (int Dimensions, IReadOnlyList<StToken> Element) ArrayOf(IReadOnlyList<StToken> type)
    {
        var (depth, dimensions) = (0, 1);
        for (var i = 1; i < type.Count; i++)
        {
            depth += type[i].Is("[") || type[i].Is("(") ? 1 : type[i].Is("]") || type[i].Is(")") ? -1 : 0;
            dimensions += depth == 1 && type[i].Is(",") ? 1 : 0;
            if (depth == 0)
            {
                return i + 1 < type.Count && type[i + 1].Is("OF") ? (dimensions, type.Skip(i + 2).ToList()) : (0, type);
            }
        }

        return (0, type);
    }

    private static string Similar(string name, IReadOnlyCollection<string> names) =>
        names.Count == 0 ? "" : $"; similar: {string.Join(", ", names.Take(MaxSimilar))}";

    private static List<string> Near(string name, IEnumerable<string> names) => names.Distinct(StringComparer.OrdinalIgnoreCase)
        .Select(n => (Name: n, Distance: Distance(name.ToUpperInvariant(), n.ToUpperInvariant())))
        .Where(n => n.Distance <= Math.Max(1, name.Length / 3)).OrderBy(n => n.Distance).Take(MaxSimilar).Select(n => n.Name).ToList();

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var corner = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                (corner, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1)));
            }
        }

        return row[^1];
    }
}
