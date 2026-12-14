using System.ComponentModel;
using System.Text;
using ModelContextProtocol.Server;
using TwinCatMcp.Plc;

namespace TwinCatMcp.Tools;

public sealed record PouMember(
    [property: Description("method, property or action.")] string Kind,
    string Name,
    [property: Description("Declaration with header, e.g. 'METHOD PUBLIC Reset : BOOL' or 'PROPERTY PUBLIC Level : INT'. Not for actions.")] string? Declaration = null,
    [property: Description("Body of a method or action.")] string? Implementation = null,
    [property: Description("Body of the Get accessor of a property.")] string? GetImplementation = null,
    [property: Description("Body of the Set accessor of a property.")] string? SetImplementation = null);

[McpServerToolType]
public sealed class CreateTools(ChangeRunner runner)
{
    private const string NewPathHelp = "Full path of the new object, e.g. Plc1/POUs/FB_New. The parent must exist.";
    private const string MemberPathHelp = "Full path of the new member, e.g. Plc1/POUs/FB_Motor/Reset.";
    private const string AccessHelp = "PUBLIC (default), PRIVATE, PROTECTED or INTERNAL. Not for interfaces.";
    private const string DeclarationHelp = "Complete declaration with header; default: the skeleton of XAE.";

    [McpServerTool(Name = "create_pou", Destructive = false, OpenWorld = false)]
    [Description("Create a program, function block, function or interface in ST and save it. With members: use create_or_replace_pou.")]
    public Task<string> CreatePou(
        [Description(NewPathHelp)] string path,
        [Description("program, function_block, function or interface.")] string type,
        [Description("Return type; needed for a function without declaration.")] string? returnType = null,
        [Description(DeclarationHelp)] string? declaration = null,
        [Description("Implementation in ST.")] string? implementation = null,
        CancellationToken cancellationToken = default)
    {
        var kind = PouKind(type);
        if (kind == PlcKinds.Function && string.IsNullOrWhiteSpace(returnType) && declaration is null)
        {
            throw new ToolException("A function needs returnType or a declaration.");
        }

        return CreateAsync("create_pou", path, container: true, (parent, name) =>
            [PlcWriter.Create(parent, name, kind, PouInfo(kind, returnType), declaration, implementation)], cancellationToken);
    }

    [McpServerTool(Name = "create_method", Destructive = false, OpenWorld = false)]
    [Description("Create a method on a function block, program or interface and save it.")]
    public Task<string> CreateMethod(
        [Description(MemberPathHelp)] string path,
        [Description("Return type; default: none.")] string? returnType = null,
        [Description(AccessHelp)] string? access = null,
        [Description(DeclarationHelp)] string? declaration = null,
        [Description("Implementation in ST. Not for interfaces.")] string? implementation = null,
        CancellationToken cancellationToken = default)
    {
        var modifier = Access(access);
        return CreateAsync("create_method", path, container: false, (parent, name) =>
        {
            PlcWriter.RequireOwner(parent, interfaceAllowed: true);
            return [CreateMethod(parent, name, returnType, modifier, declaration, implementation)];
        }, cancellationToken);
    }

    [McpServerTool(Name = "create_property", Destructive = false, OpenWorld = false)]
    [Description("Create a property with Get and/or Set on a function block, program or interface and save it.")]
    public Task<string> CreateProperty(
        [Description(MemberPathHelp)] string path,
        [Description("Data type, e.g. LREAL.")] string type,
        [Description(AccessHelp)] string? access = null,
        [Description("Create the Get accessor.")] bool get = true,
        [Description("Create the Set accessor.")] bool set = false,
        [Description("Body of Get, e.g. 'Level := fLevel;'. Not for interfaces.")] string? getImplementation = null,
        [Description("Body of Set, e.g. 'fLevel := Level;'. Not for interfaces.")] string? setImplementation = null,
        CancellationToken cancellationToken = default)
    {
        var modifier = Access(access);
        get |= getImplementation is not null;
        set |= setImplementation is not null;
        if (!get && !set)
        {
            throw new ToolException("A property needs get and/or set.");
        }

        return CreateAsync("create_property", path, container: false, (parent, name) =>
        {
            PlcWriter.RequireOwner(parent, interfaceAllowed: true);
            return CreateProperty(parent, name, type, modifier, null, get, set, getImplementation, setImplementation);
        }, cancellationToken);
    }

    [McpServerTool(Name = "create_action", Destructive = false, OpenWorld = false)]
    [Description("Create an action in ST on a function block or program and save it.")]
    public Task<string> CreateAction(
        [Description(MemberPathHelp)] string path,
        [Description("Implementation in ST.")] string? implementation = null,
        CancellationToken cancellationToken = default)
        => CreateAsync("create_action", path, container: false, (parent, name) =>
        {
            PlcWriter.RequireOwner(parent, interfaceAllowed: false);
            return [PlcWriter.Create(parent, name, PlcKinds.Action, new[] { "1" }, null, implementation)];
        }, cancellationToken);

    [McpServerTool(Name = "create_dut", Destructive = false, OpenWorld = false)]
    [Description("Create a data type (struct, enum, union or alias) and save it.")]
    public Task<string> CreateDut(
        [Description("Full path of the new object, e.g. Plc1/DUTs/ST_Data. The parent must exist.")] string path,
        [Description("struct, enum, union or alias.")] string type,
        [Description("Complete declaration from TYPE to END_TYPE; default: the skeleton of XAE.")] string? declaration = null,
        [Description("Base type of an alias without declaration, e.g. STRING(80).")] string? baseType = null,
        CancellationToken cancellationToken = default)
    {
        var kind = type.Trim().ToLowerInvariant() switch
        {
            "struct" or "structure" => PlcKinds.Struct,
            "enum" or "enumeration" => PlcKinds.Enum,
            "union" => PlcKinds.Union,
            "alias" => PlcKinds.Alias,
            _ => throw new ToolException($"Unknown type '{type}'. Use struct, enum, union or alias."),
        };
        if (kind == PlcKinds.Alias && declaration is null && string.IsNullOrWhiteSpace(baseType))
        {
            throw new ToolException("An alias needs baseType or a declaration.");
        }

        return CreateAsync("create_dut", path, container: true, (parent, name) =>
        {
            var text = declaration ?? (kind == PlcKinds.Alias ? $"TYPE {name} : {baseType!.Trim()};\nEND_TYPE\n" : null);

            // An alias cannot be created without its text ("Base class not specified").
            return [PlcWriter.Create(parent, name, kind, kind == PlcKinds.Alias ? PlcCode.Normalize(text!).Replace("\n", "\r\n") : null, text)];
        }, cancellationToken);
    }

    [McpServerTool(Name = "create_gvl", Destructive = false, OpenWorld = false)]
    [Description("Create a global variable list and save it.")]
    public Task<string> CreateGvl(
        [Description("Full path of the new object, e.g. Plc1/GVLs/GVL_Io. The parent must exist.")] string path,
        [Description("Complete declaration, e.g. {attribute 'qualified_only'} VAR_GLOBAL ... END_VAR; default: the skeleton of XAE.")] string? declaration = null,
        CancellationToken cancellationToken = default)
        => CreateAsync("create_gvl", path, container: true, (parent, name) =>
            [PlcWriter.Create(parent, name, PlcKinds.Gvl, null, declaration)], cancellationToken);

    [McpServerTool(Name = "create_folder", Destructive = false, OpenWorld = false)]
    [Description("Create a folder in the PLC project and save.")]
    public Task<string> CreateFolder(
        [Description("Full path of the new folder, e.g. Plc1/POUs/Drives. The parent must exist.")] string path,
        CancellationToken cancellationToken = default)
        => CreateAsync("create_folder", path, container: true, (parent, name) =>
            [PlcWriter.Create(parent, name, PlcKinds.Folder, null)], cancellationToken);

    [McpServerTool(Name = "create_or_replace_pou", Destructive = true, OpenWorld = false)]
    [Description("Write a whole ST POU or interface with its methods, properties and actions in one call. Members that are not listed stay unchanged.")]
    public Task<string> CreateOrReplacePou(
        [Description("Full path, e.g. Plc1/POUs/FB_Motor. The parent must exist.")] string path,
        [Description("program, function_block, function or interface.")] string type,
        [Description("Complete declaration with header.")] string declaration,
        [Description("Implementation in ST; omitted = unchanged.")] string? implementation = null,
        [Description("Methods, properties and actions to create or replace.")] PouMember[]? members = null,
        [Description("Only report what would be done.")] bool dryRun = false,
        CancellationToken cancellationToken = default)
    {
        var kind = PouKind(type);
        members ??= [];
        CheckMembers(kind, members);
        return runner.RunAsync("create_or_replace_pou", w =>
        {
            var segments = PlcPath.Parse(path);
            var name = segments[^1];
            Declarations.CheckName(name);
            if (Declarations.Check(kind, name, declaration) is { } error)
            {
                throw new ToolException($"{error} Nothing was changed.");
            }

            var parent = segments.Length > 1
                ? w.Reader.Resolve(string.Join('/', segments[..^1]))
                : throw new ToolException("Give the full path, for example Plc1/POUs/FB_New.");
            PlcWriter.RequireContainer(parent);
            var existing = PlcWriter.Child(parent, name);
            if (existing is not null && existing.Kind != kind)
            {
                throw new ToolException($"{existing.Path} exists as {PlcKinds.NameOf(existing.Kind)}. Nothing was changed.");
            }

            var plan = new StringBuilder($"{(existing is null ? "create" : "replace")} {parent.Path}/{name}\n");
            foreach (var member in members)
            {
                var there = existing is null ? null : PlcWriter.Child(existing, member.Name);
                if (there is not null && there.Kind != MemberKind(member, kind))
                {
                    throw new ToolException($"{there.Path} exists as {PlcKinds.NameOf(there.Kind)}. Nothing was changed.");
                }

                plan.Append($"{(there is null ? "create" : "replace")} {member.Kind.ToLowerInvariant()} {member.Name}\n");
            }

            var kept = existing is null
                ? []
                : w.Reader.Walk(existing, existing.Depth + 1).Select(n => n.Name)
                    .Where(n => !members.Any(m => m.Name.Equals(n, StringComparison.OrdinalIgnoreCase))).ToList();
            if (kept.Count > 0)
            {
                plan.Append($"not listed, unchanged: {string.Join(", ", kept)}\n");
            }

            if (dryRun)
            {
                return $"Dry run, nothing was changed.\n{plan}";
            }

            var originals = existing is null
                ? []
                : w.Reader.Walk(existing).Prepend(existing).Where(n => PlcKinds.HasCode(n.Kind)).Select(n => (Node: n, Code: PlcReader.Read(n))).ToList();
            return w.ChangeStructure(created =>
            {
                try
                {
                    Apply(created, parent, existing, name, kind, declaration, implementation, members);
                }
                catch
                {
                    foreach (var (node, code) in originals)
                    {
                        PlcWriter.Restore(node, code);
                    }

                    throw;
                }

                return $"Done and saved.\n{plan}";
            });
        }, cancellationToken);
    }

    private static void Apply(
        List<PlcNode> created, PlcNode parent, PlcNode? pou, string name, int kind, string declaration, string? implementation, PouMember[] members)
    {
        if (pou is null)
        {
            pou = PlcWriter.Create(parent, name, kind, PouInfo(kind, "BOOL"));
            created.Add(pou);
        }

        PlcWriter.WriteUnsaved(pou, declaration, implementation);
        foreach (var member in members)
        {
            var node = PlcWriter.Child(pou, member.Name);
            if (node is null)
            {
                switch (member.Kind.ToLowerInvariant())
                {
                    case "method":
                        created.Add(node = CreateMethod(pou, member.Name, null, "PUBLIC", null, null));
                        break;
                    case "action":
                        created.Add(node = PlcWriter.Create(pou, member.Name, PlcKinds.Action, new[] { "1" }));
                        break;
                    default:
                        node = CreateProperty(
                            pou, member.Name, "BOOL", "PUBLIC", null, get: false, set: false, null, null)[0];
                        created.Add(node);
                        break;
                }
            }

            PlcWriter.WriteUnsaved(node, member.Declaration, member.Implementation);
            foreach (var (accessor, body) in new[] { ("Set", member.SetImplementation), ("Get", member.GetImplementation) })
            {
                if (body is null)
                {
                    continue;
                }

                var target = PlcWriter.Child(node, accessor);
                if (target is null)
                {
                    target = CreateAccessor(node, accessor);
                    created.Add(target);
                }

                if (node.Kind != PlcKinds.InterfaceProperty)
                {
                    PlcWriter.WriteUnsaved(target, null, body);
                }
            }
        }
    }

    /// <summary>Everything that can be checked without XAE is checked before the first change.</summary>
    private static void CheckMembers(int pouKind, PouMember[] members)
    {
        if (members.Length > 0 && pouKind == PlcKinds.Function)
        {
            throw new ToolException("A function has no members.");
        }

        if (members.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            throw new ToolException($"Member '{twice.Key}' is listed twice.");
        }

        foreach (var member in members)
        {
            Declarations.CheckName(member.Name);
            var kind = MemberKind(member, pouKind);
            if (kind == PlcKinds.Action ? member.Declaration is not null : member.Declaration is null)
            {
                throw new ToolException(kind == PlcKinds.Action ? $"Action {member.Name} cannot have a declaration." : $"Member {member.Name} needs a declaration.");
            }

            if (member.Declaration is not null && Declarations.Check(kind, member.Name, member.Declaration) is { } error)
            {
                throw new ToolException($"{error} Nothing was changed.");
            }

            var isProperty = kind is PlcKinds.Property or PlcKinds.InterfaceProperty;
            if (isProperty ? member.Implementation is not null : member.GetImplementation is not null || member.SetImplementation is not null)
            {
                throw new ToolException($"{member.Name}: properties use getImplementation and setImplementation, methods and actions use implementation.");
            }

            if (pouKind == PlcKinds.Interface && !string.IsNullOrEmpty(member.Implementation ?? member.GetImplementation ?? member.SetImplementation))
            {
                throw new ToolException($"{member.Name}: members of an interface have no implementation. Use an empty getImplementation to declare Get.");
            }
        }
    }

    private static int MemberKind(PouMember member, int pouKind) => (member.Kind.ToLowerInvariant(), pouKind == PlcKinds.Interface) switch
    {
        ("method", false) => PlcKinds.Method,
        ("method", true) => PlcKinds.InterfaceMethod,
        ("property", false) => PlcKinds.Property,
        ("property", true) => PlcKinds.InterfaceProperty,
        ("action", false) => PlcKinds.Action,
        ("action", true) => throw new ToolException("An interface has no actions."),
        _ => throw new ToolException($"Unknown member kind '{member.Kind}'. Use method, property or action."),
    };

    private Task<string> CreateAsync(
        string tool, string path, bool container, Func<PlcNode, string, IReadOnlyList<PlcNode>> create, CancellationToken cancellationToken)
        => runner.RunAsync(tool, w =>
        {
            var (parent, name) = w.ResolveNew(path);
            if (container)
            {
                PlcWriter.RequireContainer(parent);
            }

            return w.ChangeStructure(created =>
            {
                try
                {
                    var node = create(parent, name)[0];
                    return $"Created and saved {node.Path} ({PlcKinds.NameOf(node.Kind)})."
                        + (PlcKinds.HasCode(node.Kind) ? $"\n{PlcReader.Read(node).Format()}" : "");
                }
                catch
                {
                    // It may exist although writing its text failed.
                    if (PlcWriter.Child(parent, name) is { } half)
                    {
                        created.Add(half);
                    }

                    throw;
                }
            });
        }, cancellationToken);

    private static PlcNode CreateMethod(PlcNode parent, string name, string? returnType, string access, string? declaration, string? implementation)
    {
        var type = returnType?.Trim() ?? "";
        return parent.Kind == PlcKinds.Interface
            ? PlcWriter.Create(parent, name, PlcKinds.InterfaceMethod, type.Length > 0 ? type : null, declaration, implementation)
            : PlcWriter.Create(parent, name, PlcKinds.Method, new[] { "1", type, access }, declaration, implementation);
    }

    private static List<PlcNode> CreateProperty(
        PlcNode parent, string name, string type, string access, string? declaration, bool get, bool set, string? getBody, string? setBody)
    {
        var isInterface = parent.Kind == PlcKinds.Interface;
        if (isInterface && !string.IsNullOrEmpty(getBody ?? setBody))
        {
            throw new ToolException("A property of an interface has no implementation.");
        }

        var property = isInterface
            ? PlcWriter.Create(parent, name, PlcKinds.InterfaceProperty, type.Trim(), declaration)
            : PlcWriter.Create(parent, name, PlcKinds.Property, new[] { "1", type.Trim(), access }, declaration);
        var nodes = new List<PlcNode> { property };
        foreach (var (wanted, accessor, body) in new[] { (set, "Set", setBody), (get, "Get", getBody) })
        {
            if (!wanted)
            {
                continue;
            }

            var node = PlcWriter.Child(property, accessor) ?? CreateAccessor(property, accessor);
            if (!isInterface)
            {
                PlcWriter.WriteUnsaved(node, null, body);
            }

            nodes.Add(node);
        }

        return nodes;
    }

    /// <summary>Set must be created before Get: the other order ends the 4026 shell on interfaces (janwillner project).</summary>
    private static PlcNode CreateAccessor(PlcNode property, string accessor) => PlcWriter.Create(
        property,
        accessor,
        (property.Kind == PlcKinds.InterfaceProperty, accessor) switch
        {
            (false, "Get") => PlcKinds.PropertyGet,
            (false, _) => PlcKinds.PropertySet,
            (true, "Get") => PlcKinds.InterfacePropertyGet,
            _ => PlcKinds.InterfacePropertySet,
        },
        null);

    private static int PouKind(string type) => type.Trim().ToLowerInvariant() switch
    {
        "program" => PlcKinds.Program,
        "function_block" or "functionblock" or "fb" => PlcKinds.FunctionBlock,
        "function" => PlcKinds.Function,
        "interface" => PlcKinds.Interface,
        _ => throw new ToolException($"Unknown type '{type}'. Use program, function_block, function or interface."),
    };

    private static object? PouInfo(int kind, string? returnType) => kind switch
    {
        PlcKinds.Interface => null,
        PlcKinds.Function => new[] { "1", returnType?.Trim() is { Length: > 0 } type ? type : "BOOL" },
        _ => new[] { "1" },
    };

    private static string Access(string? access) => access?.Trim().ToUpperInvariant() switch
    {
        null or "" => "PUBLIC",
        "PUBLIC" or "PRIVATE" or "PROTECTED" or "INTERNAL" => access.Trim().ToUpperInvariant(),
        _ => throw new ToolException($"Unknown access '{access}'. Use PUBLIC, PRIVATE, PROTECTED or INTERNAL."),
    };
}
