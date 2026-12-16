namespace TwinCatMcp.Plc;

/// <summary>
/// Object kinds of a PLC project. The numbers are ITcSmTreeItem.ItemType, which is also the sub type for CreateChild.
/// </summary>
public static class PlcKinds
{
    public const int Folder = 601;
    public const int Program = 602;
    public const int Function = 603;
    public const int FunctionBlock = 604;
    public const int Enum = 605;
    public const int Struct = 606;
    public const int Union = 607;
    public const int Action = 608;
    public const int Method = 609;
    public const int InterfaceMethod = 610;
    public const int Property = 611;
    public const int InterfaceProperty = 612;
    public const int PropertyGet = 613;
    public const int PropertySet = 614;
    public const int Gvl = 615;
    public const int Transition = 616;
    public const int References = 617;
    public const int Interface = 618;
    public const int Visualization = 619;
    public const int VisualizationManager = 620;
    public const int Alias = 623;
    public const int ParameterList = 629;
    public const int ProgramCall = 650;
    public const int ExternalTypes = 652;
    public const int TypeDescription = 653;
    public const int InterfacePropertyGet = 654;
    public const int InterfacePropertySet = 655;

    private static readonly Dictionary<int, string> Names = new()
    {
        [Folder] = "folder",
        [Program] = "program",
        [Function] = "function",
        [FunctionBlock] = "function_block",
        [Enum] = "enum",
        [Struct] = "struct",
        [Union] = "union",
        [Alias] = "alias",
        [Action] = "action",
        [Method] = "method",
        [InterfaceMethod] = "method",
        [Property] = "property",
        [InterfaceProperty] = "property",
        [PropertyGet] = "property_get",
        [PropertySet] = "property_set",
        [InterfacePropertyGet] = "property_get",
        [InterfacePropertySet] = "property_set",
        [Gvl] = "gvl",
        [ParameterList] = "parameter_list",
        [Transition] = "transition",
        [Interface] = "interface",
        [Visualization] = "visualization",
        [621] = "task",
        [625] = "global_text_list",
        [626] = "text_list",
        [631] = "uml_class_diagram",
        [ProgramCall] = "program_call",
    };

    private static readonly Dictionary<int, string> Languages = new()
    {
        [1] = "ST", [2] = "IL", [3] = "SFC", [4] = "FBD", [5] = "CFC", [6] = "LD", [7] = "UML class diagram", [8] = "UML statechart",
        [9] = "UML activity",
    };

    public static string NameOf(int kind) => Names.TryGetValue(kind, out var name) ? name : $"type_{kind}";

    public static string LanguageName(int language) => Languages.TryGetValue(language, out var name) ? name : $"language {language}";

    public static bool IsTextual(int language) => language is 1 or 2;

    /// <summary>Part of a POU or interface rather than an object of its own.</summary>
    public static bool IsMember(int kind) => kind is Action or Method or InterfaceMethod or Property or InterfaceProperty
        or PropertyGet or PropertySet or InterfacePropertyGet or InterfacePropertySet or Transition;

    /// <summary>
    /// Accessors of interface properties have no text of their own. They must never be read: according to the janwillner
    /// project that ends the 4026 shell.
    /// </summary>
    public static bool HasDeclaration(int kind) => kind is Program or Function or FunctionBlock or Enum or Struct or Union or Alias
        or Method or InterfaceMethod or Property or InterfaceProperty or PropertyGet or PropertySet or Gvl or ParameterList or Interface;

    public static bool HasImplementation(int kind) => kind is Program or Function or FunctionBlock or Action or Method or PropertyGet
        or PropertySet or Transition;

    public static bool HasCode(int kind) => HasDeclaration(kind) || HasImplementation(kind);

    public static bool IsAccessor(int kind) => kind is PropertyGet or PropertySet or InterfacePropertyGet or InterfacePropertySet;

    /// <summary>Nodes with their own tool or without any use for a model.</summary>
    public static bool IsHidden(int kind) => kind is References or ExternalTypes or TypeDescription;
}
