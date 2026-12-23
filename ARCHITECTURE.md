# Architecture

## Problem

TwinCAT 3 has no scripting host of its own. Automation goes through the Visual Studio DTE of the XAE shell (`TcXaeShell.DTE.15.0` on 4024) and the TwinCAT Automation Interface (`ITcSysManager`, `ITcSmTreeItem`, `ITcPlcDeclaration`, `ITcPlcImplementation`). Both are out-of-process COM servers in a 32-bit shell that a person uses at the same time. The server has to:

1. work in the engineer's own XAE window, not in a hidden copy that locks the project;
2. never hang when a person opens a dialog, and never answer one;
3. tell exactly what it changed on disk, and where a compiler message belongs in the code.

## Overview

```
+---------------------------+
|  MCP client (Claude Code) |
+-------------+-------------+
              | MCP over stdio (JSON-RPC)
+-------------v-------------------------------------------+
|  twincat-mcp.exe (.NET 10, x64)                          |
|                                                          |
|  Tools/     MCP tools and guide resources                |
|  Safety/    ChangeGuard (git, login), VersionGuard       |
|  Plc/       PlcReader, PlcWriter, TextEdits, Builder,    |
|             BuildOutputParser, Declarations, IoLinks,    |
|             PlcOpenXml, Visualizations, VisuDocument,    |
|             VisuEditor, VisuMap, XmlSpan                 |
|  Session/   XaeGateway, XaeSession, DialogProbe,         |
|             DesktopLauncher, SolutionFiles               |
|  Com/       StaThread, MessageFilter, RunningObjectTable,|
|             ProgIds, TwinCatInstallation                 |
+-------------+-------------------------------------------+
              | out-of-process COM (DTE + Automation Interface)
+-------------v-------------+
|  TcXaeShell.exe (32-bit)  |  the engineer's window
+---------------------------+
```

## Calls

- **One STA thread** (`StaThread`) owns every COM object and has an `IOleMessageFilter` that retries calls the shell rejects while busy (`RPC_E_CALL_REJECTED`) until the timeout.
- **`XaeGateway.CallAsync`** runs one tool at a time on that thread. While it waits it asks `DialogProbe` every few seconds whether the main window is disabled by a visible window of its own process (this covers `#32770` and WPF dialogs). Then the tool fails at once with the title, text and buttons of the dialog. The COM call itself stays pending; until it returns, other tools fail fast with "XAE is blocked by ...". `get_xae_status` keeps working.
- **`ChangeRunner.RunAsync`** wraps every tool that changes a project: open project, `ChangeGuard` (git work tree unless `--allow-no-git`, not logged in to a PLC), facts for the model once per solution (a work tree with uncommitted changes, a project saved with another TwinCAT version). A change tool that ends early reports "outcome unknown".
- **Unexpected errors** (not a `ToolException`, not a COM error) are answered with type, message and the first method of the server in the stack; `ErrorLog` writes the full stack with time, version, tool and the arguments without code to `%LOCALAPPDATA%\twincat-mcp\logs\errors.log`. The arguments come from a call-tool filter through an `AsyncLocal`.

## Session

- **Adopt first:** `RunningObjectTable` finds a shell (`!TcXaeShell.DTE.15.0:<pid>`) that has the solution open. Otherwise `DesktopLauncher` starts `TcXaeShell.exe <solution>` with Explorer as parent and the user's environment, so the window belongs to the user and survives the server. `LaunchedShells` notes the process id and start time of each started shell in `%LOCALAPPDATA%\twincat-mcp\launched.txt`, with those of the server, so that `shutdown_xae` of a later server instance may close it once the first has ended; any other shell is never closed.
- **Ownership:** only an instance this server started may be closed (`shutdown_xae`: `Solution.Close`, `DTE.Quit`, then up to 15 s until the process has ended). An adopted one is left as it was.
- **Version guard:** `SolutionFiles` reads `TcVersion` and `TcVersionFixed` from the `.tsproj` before opening, so XAE never silently moves a project to another TwinCAT version.

## Code

- **Paths** (`PlcPath`): `Plc1/POUs/FB_Motor/Reset` maps to the tree item `TIPC^Plc1^Plc1 Project^POUs^FB_Motor^Reset`. An ambiguous short path is an error with the candidates.
- **Read** (`PlcReader`): declaration and implementation through the Automation Interface, line ends normalised to `\n`, a content hash per object for `expectedHash`.
- **Write** (`PlcWriter`): checks the header and name (`Declarations`), writes, reads back, compares, and saves. A POU gets an unsaved document that is saved per object; GVL, DUT and interface text reaches the disk at once and is checked there. Creating, renaming and deleting change the `.plcproj` and need a save of everything: refused while other items are unsaved, created nodes are removed again on failure.
- **Edits** (`TextEdits`): ordered exact-text replacements, all or nothing, with a diff in the reply.

## Libraries, tasks, references

- `Libraries` wraps the library manager of a PLC project (`ITcPlcLibraryManager2`): references, `ScanLibraries` for installed ones, `ProduceLibrarySignatures` for contents, `AddPlaceholder` and `RemoveReference`.
- `Tasks` reads `TIRT` task definitions and the PLC task references with their program calls. Settings change through `ConsumeXml` with XML built from checked numbers; besides the namespace of a new library placeholder this is the only use of `ConsumeXml`, and a unit test keeps it so. XAE ignores the insert position of a program call, so later calls are taken off and appended again.
- `StLexer` finds identifiers outside comments, strings, pragmas and typed literals. `SymbolSearch`, `find_references`, `rename_symbol`, the search in visualizations and the use list of `remove_library` build on it. It is not a parser: it does not know which declaration a word belongs to. `StLexer.StripComments` takes the comments out of the interface of a visualization before `VisuFrames.ParseExisting` reads it.

## I/O links and PLCopen

- `IoLinks` reads every link from `ProduceMappingInfo` and the variables from `Var` of the PLC instances and I/O items. The path of a variable is the same in the tree and in the mapping. `link_io` compares direction and bit size and refuses a side that is linked, also in part: XAE accepts such links silently. After linking and unlinking the mapping is read again, and it must differ by exactly the one link.
- A build can leave new `AT %I*` variables out of the process image (`dev/PROBES.md`, 0.3). `IoLinks.Missing` compares the GVLs with the process image, for `link_io` also the programs, and names the remedy. It does not cover variables inside function blocks.
- `ConsumeMappingInfo` and `ClearMappingInfo` would replace or remove every link at once; a unit test keeps them out.
- `PlcOpenXml` reads the names and the folder structure of a PLCopen file. XAE has no parameter for a target folder, so the structure is wrapped into the folder in a temporary copy. XAE imports what it can and reports the rest: names are checked before, and after an error everything that was added is deleted again. Files with tasks or library references are refused.

## Visualizations

XAE has no interface for the content of a visualization: only the saved `.TcVIS` file can be read (`dev/PROBES.md`, 0.5).

- `VisuDocument` reads the file. A property is a member with a number, the CRC-32 of its node path; `VisuMap` (`Resources/visu-map.json`) translates it to the path shown in the editor. What the map does not know is shown as `#<id>`.
- `VisuEditor` changes the text by position (`XmlSpan`), so everything that is not named in the call stays byte for byte. It writes only properties marked as verified. New elements come from `Resources/visu-templates.TcVIS`, a page saved by XAE, with new GUIDs, identifiers and counters.
- `Visualizations.Replace` puts the new content into XAE: import under a temporary name as a trial, backup of the old file, `DeleteChild`, import of the file under its own name, save, read back and compare. XAE does not report a failed import, so the object is looked up in the tree. A failed one leaves an entry that would crash XAE at the next opening; it is always removed before anything is saved.
- `VisuReplacement` holds the order of these steps and the restore, behind the interface `IVisuTarget`, so that unit tests can fail each step. `VisuBackup` keeps the old file outside of the project and deletes it only after the comparison. If XAE is gone, nothing more is tried; the error names the backup and resets the session.
- `VisuDocument.Find` (`VisuHits.cs`) lists every expression with a name, and says for each place whether the server can write it. `VisuEditor.Rename` changes the writable ones. The two counts must agree, otherwise nothing is changed.
- Text ids (`VisuTextIds.cs`): every static text has an id in the GlobalTextList (`.TcGTLO`) of its PLC project. XAE takes the texts of an import into the list only in some sessions (`dev/PROBES.md`, T1), so `VisuTexts` gives a new text the id of the same text in the list or on any page of the PLC project, otherwise a number that neither uses. After a write the list is read again; `check_visualizations` compares pages, list and the runtime list `_Boot/<target>/Plc/Port_<AMS port>/Visu/port_<n>.globaltextlist.txt` (port from the `<Project>` tag of the `.tsproj` or `.xti`), and repairs through the import, never with a command of the text list editor.
- `VisuReplacement.RunAll` makes one change of several visualizations and code: try all, back up all, change the code, replace each visualization. If a step fails, the finished ones and the code are put back. The backups are deleted only when everything is saved.
- `rename_object` leaves the references to XAE, then reads the saved visualizations again: what changed, which interface has to be corrected (only without a client), and what keeps the old name.
- Frames with parameters (`VisuFrames.cs`, `VisuEditor.Frames.cs`): a value stands in three places, the parameter node in the tree of the references, the node of the first reference with the values (member 2473092364), and a member of its own whose id is the CRC-32 of `m_References.pReferences.[0].<name>` (`dev/PROBES.md`, I2). A new frame is written in the form XAE saves, and a change writes every place; places that disagree make the frame read only. `VisuFrames` parses the interface of the shown visualization, gives the type class and qualified name of each parameter (`dev/PROBES.md`, I7 and I8) and refuses what XAE would not build; the interface itself is written as the text lines of the page.
- `VariableCheck` resolves the expressions of `VisuDocument.Expressions` against the declarations of the PLC project, read by `PlcDeclaration` (a small parser for variable blocks and data types). Anything it does not know with certainty is `not checked`. Objects are read only when an expression needs them.
- `PlcFiles.WaitUntilFree` looks for files of the solution that another program has open: before every change (`ChangeRunner`, 5 s, then refused) and before every save of everything (`XaeSession.SaveAll`, 20 s, then an error with unsaved changes left in XAE).
- `DeleteChild` deletes the file at once, the `.plcproj` is saved later. XAE crashes when it reads a project in that state. So `PlcFiles` follows `.sln`, `.tsproj` (also a PLC project in its own `.xti`) and `.plcproj` on the disk and refuses a missing, empty or unreadable `.TcVIS`, `.TcPOU`, `.TcGVL`, `.TcDUT`, `.TcIO`, `.TcTTO`, `.TcGTLO` or `.TcVMO` before XAE is started, opens a solution or is adopted. A connected session is checked again only when another solution is open in it.
- The file is never written in place: XAE ignores that and overwrites it later. Unsaved edits in the editor would be lost, so they are refused.

## Build

`Builder` runs `SolutionBuild.Build` and reads the Build pane by its GUID, because the pane name is translated.

- The pane is unreadable before the first build of a new XAE, and sometimes loses the compiler text after a build: the server builds again, up to three times, until a compiler summary is there.
- `BuildOutputParser` reads messages (4024 form, 4026 codes, German levels), joins a message whose quoted code continues on the next line, and sums the summary lines per PLC project.
- Success needs both a zero failed-project count and a compiler summary without errors; otherwise the outcome is `unknown` and the raw output is returned.
- A message number counts the declaration lines, then the implementation lines. `BuildMessage.Locate` maps it to section and line only when the object is certain.
- "The application is up to date" reports 0 warnings. The warnings of the last compile are kept for each PLC project and repeated if its code fingerprint is the same; otherwise the reply says that they are unknown.
- With several PLC projects the counts in the summary lines are running totals over the build, so they are not added up.
- `check_all_objects` calls `CheckAllObjects` of the PLC project and reads its messages from the same pane. Some appear twice and are counted once. It saves nothing and does not touch the kept result.
- The last result is kept with a fingerprint of all code, so `get_compile_messages` can say `stale`.

## Safety

- No tool can activate, restart, log in, download, write variables or change the target. Unit tests keep the tool list exact and the source free of such calls.
- Command-line options (`--solution`, `--no-launch`, `--allow-no-git`) are the limits a model cannot change.
- No telemetry, no network access.
