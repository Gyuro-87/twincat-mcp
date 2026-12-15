# Builds the parts of a load test project that the server has no tool for: a second PLC project, offline terminals, bulk links.
# Only for throwaway projects of dev/load. Nothing is scanned, activated or downloaded.
#   xae.ps1 -ProcessId <TcXaeShell pid> -Action plc|client|terminals|kbus|devices|links|children|xml -File <json or text file>
param([Parameter(Mandatory)][int]$ProcessId, [Parameter(Mandatory)][string]$Action, [string]$File, [string]$Name)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$interop = Get-ChildItem (Join-Path $packages 'beckhoff.twincat.tcatsysmanager\*\lib\net40\TCatSysManagerLib.dll') | Select-Object -Last 1
if (-not $interop) { throw 'Build the server first: the interop package is missing.' }
[void][Reflection.Assembly]::LoadFrom($interop.FullName)

Add-Type -ReferencedAssemblies $interop.FullName, 'Microsoft.CSharp', 'System.Core' -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using TCatSysManagerLib;

[ComImport, Guid("00000016-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOleMessageFilter
{
    [PreserveSig] int HandleInComingCall(int callType, IntPtr task, int ticks, IntPtr info);
    [PreserveSig] int RetryRejectedCall(IntPtr task, int ticks, int reject);
    [PreserveSig] int MessagePending(IntPtr task, int ticks, int pending);
}

/// <summary>A busy XAE rejects calls; they are repeated for up to 30 s.</summary>
public sealed class RetryFilter : IOleMessageFilter
{
    public int HandleInComingCall(int callType, IntPtr task, int ticks, IntPtr info) { return 0; }
    public int RetryRejectedCall(IntPtr task, int ticks, int reject) { return ticks < 30000 ? 150 : -1; }
    public int MessagePending(IntPtr task, int ticks, int pending) { return 2; }
}

public static class Xae
{
    [DllImport("ole32.dll", PreserveSig = false)]
    private static extern void CreateBindCtx(int reserved, out IBindCtx context);

    [DllImport("ole32.dll")]
    private static extern int CoRegisterMessageFilter(IOleMessageFilter filter, out IOleMessageFilter old);

    // PowerShell cannot pass a COM object on as ITcSysManager, so everything happens in here.
    public static void Run(int processId, string action, string file, string name)
    {
        IOleMessageFilter old;
        Marshal.ThrowExceptionForHR(CoRegisterMessageFilter(new RetryFilter(), out old)); // needs STA, the default of powershell.exe
        dynamic dte = Find(processId);
        var system = (ITcSysManager)dte.Solution.Projects.Item(1).Object;
        switch (action)
        {
            case "plc": AddPlc(system, name); break;
            case "terminals": Terminals(system, file); break;
            case "links": Links(system, file); break;
            case "devices": Devices(system, file); break;
            case "kbus": KBus(system, file); break;
            case "client": system.LookupTreeItem(name).CreateChild("TargetVisualization", 624, "", null); break;
            case "children": Children(system.LookupTreeItem(name), 0, 3); break;
            case "xml": Console.WriteLine(system.LookupTreeItem(name).ProduceXml(false)); break;
            default: throw new ArgumentException("Unknown action " + action);
        }
    }

    public static void AddPlc(ITcSysManager system, string name)
    {
        system.LookupTreeItem("TIPC").CreateChild(name, 0, "", "Standard PLC Template");
    }

    /// <summary>One line per terminal: name TAB product. A line with EK1100 starts a new coupler. Writes name TAB path.</summary>
    public static void Terminals(ITcSysManager system, string file)
    {
        var device = system.LookupTreeItem("TIID").CreateChild("Device 1 (EtherCAT)", 111, "", null);
        ITcSmTreeItem coupler = null;
        var result = new StringBuilder();
        foreach (var line in File.ReadAllLines(file))
        {
            var parts = line.Split('\t');
            var isCoupler = parts[1].StartsWith("EK1100");
            var item = (isCoupler ? device : coupler).CreateChild(parts[0], 9099, "", parts[1]);
            if (isCoupler) { coupler = item; }
            result.Append(parts[0]).Append('\t').Append(item.PathName).Append('\n');
        }
        File.WriteAllText(file + ".out", result.ToString());
    }

    /// <summary>A CX terminal device, which is not EtherCAT, with one line per KL terminal: name TAB number.</summary>
    public static void KBus(ITcSysManager system, string file)
    {
        var box = system.LookupTreeItem("TIID").CreateChild("Device 2 (K-Bus)", 120, "", null).get_Child(1);
        var result = new StringBuilder();
        foreach (var line in File.ReadAllLines(file))
        {
            var parts = line.Split('\t');
            var item = box.CreateChild(parts[0], int.Parse(parts[1]), "End Term (KL9010)", null);
            result.Append(parts[0]).Append('\t').Append(item.PathName).Append('\n');
        }
        File.WriteAllText(file + ".out", result.ToString());
    }

    /// <summary>One line per link: PLC path TAB I/O path.</summary>
    public static void Links(ITcSysManager system, string file)
    {
        var failed = 0;
        var count = 0;
        foreach (var line in File.ReadAllLines(file))
        {
            var parts = line.Split('\t');
            try { system.LinkVariables(parts[0], parts[1], 0, 0, 0); count++; }
            catch (Exception e) { if (failed++ < 10) { Console.WriteLine("FAILED " + line + " : " + e.Message.Trim()); } }
        }
        Console.WriteLine("linked " + count + ", failed " + failed);
    }

    /// <summary>Tries device sub types, one per line as number TAB name, and keeps those that work.</summary>
    public static void Devices(ITcSysManager system, string file)
    {
        foreach (var line in File.ReadAllLines(file))
        {
            var parts = line.Split('\t');
            try
            {
                var item = system.LookupTreeItem("TIID").CreateChild(parts[1], int.Parse(parts[0]), "", null);
                Console.WriteLine("ok " + line + " : " + item.ItemSubTypeName + " (" + item.ItemSubType + "), children " + item.ChildCount);
            }
            catch (Exception e) { Console.WriteLine("no " + line + " : " + e.Message.Trim()); }
        }
    }

    public static void Children(ITcSmTreeItem item, int depth, int max)
    {
        Console.WriteLine(new string(' ', depth * 2) + item.PathName + "  [" + item.ItemType + "/" + item.ItemSubType + "]");
        if (depth >= max) { return; }
        for (var i = 1; i <= item.ChildCount; i++) { Children(item.get_Child(i), depth + 1, max); }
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
$watch = [Diagnostics.Stopwatch]::StartNew()
[Xae]::Run($ProcessId, $Action, $File, $Name)
"{0}: {1:n1} s" -f $Action, $watch.Elapsed.TotalSeconds
