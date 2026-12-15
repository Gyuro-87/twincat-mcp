# Creates an EtherCAT master with EK1100, EL1008, EL2008 and EL3064 offline in the XAE with this process id.
# Only for smoke_io.py and its throwaway project. Python cannot do it: ITcSmTreeItem is no dispatch interface.
param([Parameter(Mandatory)][int]$ProcessId)
$ErrorActionPreference = 'Stop'

$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$interop = Get-ChildItem (Join-Path $packages 'beckhoff.twincat.tcatsysmanager\*\lib\net40\TCatSysManagerLib.dll') | Select-Object -Last 1
if (-not $interop) { throw 'Build the server first: the interop package is missing.' }
[void][Reflection.Assembly]::LoadFrom($interop.FullName)

Add-Type -ReferencedAssemblies $interop.FullName, 'Microsoft.CSharp', 'System.Core' -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using TCatSysManagerLib;

public static class Terminals
{
    [DllImport("ole32.dll", PreserveSig = false)]
    private static extern void CreateBindCtx(int reserved, out IBindCtx context);

    public static void Create(int processId)
    {
        dynamic dte = Find(processId);
        var system = (ITcSysManager)dte.Solution.Projects.Item(1).Object;
        Add(system, "TIID", "Device 1 (EtherCAT)", 111, null);
        Add(system, "TIID^Device 1 (EtherCAT)", "Term 1 (EK1100)", 9099, "EK1100-0000-0017");
        var coupler = "TIID^Device 1 (EtherCAT)^Term 1 (EK1100)";
        Add(system, coupler, "Term 2 (EL1008)", 9099, "EL1008-0000-0017");
        Add(system, coupler, "Term 3 (EL2008)", 9099, "EL2008-0000-0017");
        Add(system, coupler, "Term 4 (EL3064)", 9099, "EL3064-0000-0018");
    }

    private static void Add(ITcSysManager system, string parent, string name, int kind, object product)
    {
        system.LookupTreeItem(parent).CreateChild(name, kind, "", product);
    }

    private static object Find(int processId)
    {
        IBindCtx context;
        CreateBindCtx(0, out context);
        IRunningObjectTable table;
        context.GetRunningObjectTable(out table);
        IEnumMoniker monikers;
        table.EnumRunning(out monikers);
        var moniker = new IMoniker[1];
        while (monikers.Next(1, moniker, IntPtr.Zero) == 0)
        {
            string name;
            moniker[0].GetDisplayName(context, null, out name);
            if (name.StartsWith("!TcXaeShell.DTE") && name.EndsWith(":" + processId))
            {
                object shell;
                table.GetObject(moniker[0], out shell);
                return shell;
            }
        }

        throw new InvalidOperationException("No XAE with process id " + processId);
    }
}
'@
[Terminals]::Create($ProcessId)
