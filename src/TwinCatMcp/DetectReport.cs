using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TwinCatMcp.Com;

namespace TwinCatMcp;

/// <summary>Output of --detect.</summary>
public static class DetectReport
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Create(
        TwinCatInstallation installation, IReadOnlyList<ShellRegistration> shells, string? requestedProgId, string serverExecutable)
    {
        var selected = requestedProgId ?? ProgIds.SelectDefault(shells);
        var text = new StringBuilder();
        text.AppendLine($"TwinCAT:    {installation.Version ?? "not found"}{(installation.InstallDir is { } dir ? $" ({dir})" : "")}");
        text.AppendLine($"XAE builds: {(installation.XaeBuilds.Count > 0 ? string.Join(", ", installation.XaeBuilds) : "none found")}");
        text.AppendLine("Shells:");
        foreach (var shell in shells)
        {
            var mark = shell.ProgId.Equals(selected, StringComparison.OrdinalIgnoreCase) ? "*" : " ";
            text.AppendLine($"  {mark} {shell.ProgId}  {shell.Executable ?? "(executable missing)"}");
        }

        if (shells.Count == 0)
        {
            text.AppendLine("    none registered");
        }

        if (selected is null)
        {
            text.AppendLine().AppendLine("No usable TwinCAT XAE Shell found. For XAE in Visual Studio set --progid explicitly.");
            return text.ToString();
        }

        if (!shells.Any(s => s.Executable is not null && s.ProgId.Equals(selected, StringComparison.OrdinalIgnoreCase)))
        {
            text.AppendLine().AppendLine($"The requested ProgID {selected} is not usable on this PC.");
            return text.ToString();
        }

        var config = new
        {
            mcpServers = new Dictionary<string, object>
            {
                ["twincat"] = new { command = serverExecutable, args = new[] { "--progid", selected } },
            },
        };
        text.AppendLine().AppendLine("MCP configuration (* = selected shell):").AppendLine(JsonSerializer.Serialize(config, Json));
        return text.ToString();
    }
}
