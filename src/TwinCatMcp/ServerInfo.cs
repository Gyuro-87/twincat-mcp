using System.Reflection;

namespace TwinCatMcp;

public static class ServerInfo
{
    public const string Name = "twincat-mcp";

    public static string Version { get; } =
        typeof(ServerInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    public const string Instructions =
        "Reads and changes TwinCAT 3 PLC projects in the engineer's XAE. "
        + "Start with open_project (or use an already open solution), then browse_project, search_code and get_pou_code. "
        + "Object paths look like Plc1/POUs/FB_Motor/Reset. "
        + "The engineer may work in the same window: an XAE dialog blocks every call until a person closes it. "
        + "Pass the hash of get_pou_code as expectedHash when changing code, and let the user commit between larger changes. "
        + "After changes run compile_project and fix its errors; after rename_object and rename_symbol build before the commit. "
        + "Read twincat://guide/workflow and twincat://guide/st-dialect before larger changes. "
        + "There is no tool to activate, restart, log in, download or write variables.";
}
