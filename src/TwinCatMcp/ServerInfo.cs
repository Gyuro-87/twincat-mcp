using System.Reflection;

namespace TwinCatMcp;

public static class ServerInfo
{
    public const string Name = "twincat-mcp";

    public static string Version { get; } =
        typeof(ServerInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    public const string Instructions =
        "Edits and builds TwinCAT 3 PLC projects in the engineer's XAE. "
        + "It has no tool to activate, restart, log in, download or write variables. "
        + "Development build: no tools are registered yet.";
}
