using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using EnvDTE80;

namespace TwinCatMcp.Com;

/// <summary>A DTE registered in the Running Object Table, for example "!TcXaeShell.DTE.15.0:1234".</summary>
public sealed record RunningShell(string ProgId, int ProcessId, DTE2 Dte);

/// <summary>Finds running DTE instances. STA thread only.</summary>
public static class RunningObjectTable
{
    public static List<RunningShell> FindShells()
    {
        var result = new List<RunningShell>();
        Marshal.ThrowExceptionForHR(GetRunningObjectTable(0, out var table));
        Marshal.ThrowExceptionForHR(CreateBindCtx(0, out var context));
        table.EnumRunning(out var monikers);
        var moniker = new IMoniker[1];
        while (monikers.Next(1, moniker, IntPtr.Zero) == 0)
        {
            try
            {
                moniker[0].GetDisplayName(context, null, out var name);
                if (TryParse(name, out var progId, out var processId)
                    && table.GetObject(moniker[0], out var instance) == 0
                    && instance is DTE2 dte)
                {
                    result.Add(new RunningShell(progId, processId, dte));
                }
            }
            catch (COMException)
            {
                // Stale entry of a process that has ended.
            }
        }

        return result;
    }

    public static bool TryParse(string? displayName, out string progId, out int processId)
    {
        progId = "";
        processId = 0;
        if (displayName is null || !displayName.StartsWith('!'))
        {
            return false;
        }

        var colon = displayName.LastIndexOf(':');
        if (colon < 0 || !int.TryParse(displayName.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out processId))
        {
            return false;
        }

        progId = displayName[1..colon];
        return ProgIds.IsVersioned(progId);
    }

    [DllImport("ole32.dll")]
    private static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable table);

    [DllImport("ole32.dll")]
    private static extern int CreateBindCtx(int reserved, out IBindCtx context);
}
