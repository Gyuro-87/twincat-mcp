using System.Text.RegularExpressions;

namespace TwinCatMcp.Plc;

/// <summary>
/// Only in the test build (-p:VisuFaults=true) for dev/smoke/smoke_restore.py. TWINCAT_MCP_VISU_FAULT selects the fault:
/// "import": the new content has a Line with another name after the trial, which XAE does not import (PROBES, M17).
/// "pause:file": after the delete the file is written, and the next step waits until the script has deleted it.
/// </summary>
internal sealed partial class VisuFaults(IVisuTarget target) : IVisuTarget
{
    private static readonly string Fault = Environment.GetEnvironmentVariable("TWINCAT_MCP_VISU_FAULT") ?? "";
    private bool _done;

    [GeneratedRegex("""(?<=<v n="VisualElementName">")Line(?="</v>)""")]
    private static partial Regex LineName();

    public bool Import(string name, byte[] content)
    {
        if (Fault == "import" && name != VisuReplacement.TrialName && !_done)
        {
            _done = true;
            var text = VisuReplacement.Decode(content);
            content = LineName().IsMatch(text)
                ? VisuReplacement.Encode(LineName().Replace(text, "Broken"))
                : throw new InvalidOperationException("The fault needs a visualization with a Line.");
        }

        return target.Import(name, content);
    }

    public void Remove(string name) => target.Remove(name);

    public void Delete()
    {
        target.Delete();
        if (Fault.StartsWith("pause:", StringComparison.Ordinal))
        {
            var marker = Fault["pause:".Length..];
            File.WriteAllText(marker, "");
            for (var i = 0; i < 600 && File.Exists(marker); i++)
            {
                Thread.Sleep(100);
            }
        }
    }

    public void Save() => target.Save();

    public byte[] Read() => target.Read();
}
