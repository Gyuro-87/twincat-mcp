# Probe results

Measured on 2026-12-14, TwinCAT 3.1.4024.78, TcXaeShell 15.0, throwaway project `testbed`. Probe numbers: `SPEC_CORE.md` section 10.

## P1 - saving one object: works

- A COM write does not reach the disk. The object appears as a document (`FB_Pump.TcPOU;FB_Pump.Reset`) with `Saved = false`, also when no editor was open.
- `Document.Save()` writes the file of that object only. `MAIN` stayed unsaved at the same time and its file was unchanged.
- Besides the text, only the `LineIds` block of the file changes. That is normal XAE behaviour.
- **A build saves every open document.** After `SolutionBuild.Build` nothing was unsaved any more. So `compile_project` also saves unrelated edits of the engineer, as a build in the IDE does.
- `Project.Save()` of the TwinCAT project saves everything too: all documents and the `.plcproj`.

## P2 - open editors: the same buffer

- After a COM write to an object with an open editor, the document is marked unsaved and a COM read returns the new text. There is no reload prompt.
- COM reads return `\n` line ends, whatever was written. The files on disk keep CRLF.
- Text typed by a person and not saved is returned as well (maintainer's live test of M1).
- A file changed **outside** XAE (for example by `git checkout`) makes XAE ask "File has been changed outside the environment. Reload the new file?", once per open document. Until a person answers, every COM call is rejected.

## P3 - line numbers of build messages: rule confirmed for all kinds

The number counts the declaration lines and then the implementation lines. The declaration counts as `text.Split('\n').Length`: **a final line end adds one empty line.**

| Object | Declaration lines | Message | Result |
|---|---|---|---|
| FB body | 7 + 1 empty | `FB_P.TcPOU(10)` | implementation 2 |
| FB `VAR CONSTANT` | 7 + 1 | `FB_P.TcPOU(6)` | declaration 6 |
| Function, no final line end | 4 | `F_P.TcPOU(6)` | implementation 2 |
| Property Get / Set body | 3 + 1 | `FB_P.TcPOU;FB_P.Prop.Get(6)` | implementation 2 |
| Property Set declaration | 3 + 1 | `FB_P.TcPOU;FB_P.Prop.Set(2)` | declaration 2 |
| Action | none | `FB_P.TcPOU;FB_P.Act(2)` | implementation 2 |
| Transition | none | `FB_P.TcPOU;FB_P.Trans(1)` | implementation 1 |
| GVL, both blocks | 8 + 1 | `GVL_P.TcGVL(4)`, `(7)` | declaration 4, 7 |
| Enumeration | 6 + 1 | `E_P.TcDUT(4)` | declaration 4 |

- A message may have **no number**: `FB_P.TcPOU;FB_P.Trans : error: Cannot convert type ...`.
- One mistake often gives two messages (`Identifier ... not defined` and `Cannot convert type 'Unknown type: ...'`).
- Errors in an interface that nothing implements are **not reported**. A clean build does not prove that unused interfaces are correct.

## P4 - login state: readable

`ITcPlcOnline.IsLoggedIn` of the nested project answers without side effects. Only the state "not logged in" was tested; a login needs the maintainer.

## P5 - rename: consistent, and it changes references

- `ITcSmTreeItem.Name` renames the file at once. The GUID stays the same.
- **XAE rewrites references by itself**: `fb : FB_P;` in `MAIN` became `fb : FB_Q;`. It also writes a `Plc1.tmcRefac` file.
- The new text, the changed references and the `.plcproj` entry stay unsaved. Everything has to be saved to get a consistent state on disk.
- Deleting behaves the same way: the file is gone at once, the `.plcproj` entry only after saving.

## P6 - rejected calls: reproduced

With a modal dialog open the shell rejects calls with `RPC_E_CALL_REJECTED` (0x80010001). The message filter repeated the call for the configured 60 s and then returned the error.

## P7 - pinned version: `TcVersionFixed`

`TwinCAT XAE Base.dll` contains the attribute name `TcVersionFixed` next to `TcVersion` of `TcSmProject`. Not yet confirmed with a project pinned in the IDE.

## Found on the way

- Starting `TcXaeShell.exe <solution>` gives an instance under user control that registers in the Running Object Table after about 20 s. It stays open when the server ends.
- Started as a child of an MCP server, XAE (a) ends with it when the client stops the process tree, and (b) inherits the few variables the client passes on and shows "A problem occurred when loading the TcXaeShell menu". So it is started with Explorer as parent and the environment of the user (`DesktopLauncher`).
- XAE has a hidden window "`<project>.tsproj - TwinCAT XAE`". Sending `WM_CLOSE` to it deletes the task file (`PlcTask.TcTTO`) from the project, 5 of 5 times. Only the visible main window may be closed this way. `shutdown_xae` uses `Solution.Close` and `DTE.Quit`; the project was unchanged 5 of 5 times.
- Writing to a GVL, data type or interface that is not open in an editor stores its file **at once**; no unsaved document appears. Programs and function blocks get an unsaved document that must be saved. The server checks the file in the first case.
- The first build of a new project changes the project files: `Plc1.tmc` is added to the `.plcproj`, the task assignment and `TmcHash` to the `.tsproj`. Commit after it.
- XAE renumbers `LineId` entries in a `.TcPOU` when code is written, also when the old text is put back. A git diff may contain these lines next to the intended change.
- `Plc1.tmcRefac` lists the renamed types (GUID, old and new name) for the next build. The build uses it and removes it, and updates the `.tsproj`. So build before committing a rename; do not delete the file or add it to `.gitignore`.
- Build pane: before the first build of a new XAE it cannot be read (`E_FAIL`).
- After a failed build the pane sometimes holds only the last line (`========== Build: 0 succeeded ...`) and the compiler messages are gone, about 1 of 6 builds in quick succession. Building again brings them back, so the server retries up to two times.
- An unchanged project is not compiled again: "The application is up to date" and **"0 warnings", even if there are some**. XAE compares with its last *successful* compile: an error that is undone after a failed build gives "up to date", which is right, while a change in another object made in between is compiled (smoke_build checks both). The server repeats the warnings of its last successful build if the code is the same, and otherwise says that they are unknown. `Clean` would force a full build, but it removes the compile information needed for an online change, so it is not used (not tested).
- The compiler stops after syntax errors: type errors in other objects appear only when the syntax is right.
- Libraries and tasks (0.2): see `SPEC_0_2.md` section 1. In addition: adding a library makes XAE copy it into `<plc>/_Libraries`; the build of a project with a changed task updates the context in the `.tsproj`, but the `CycleTime` comment in the `.TcTTO` file keeps its old value.
- `MOVE` and `S` are operators: a variable named `move` or `s` does not compile (`S=` / `R=` are set and reset assignments).
- `AddPlaceholder` writes no `<Namespace>` and always adds a `PlaceholderResolution` entry, unlike the XAE dialog. The namespace can be set afterwards through a `VSProperty`; the resolution entry stays (details in `SPEC_0_2.md` L4).

## 0.3 probes (2026-12-15, TwinCAT 3.1.4024.78)

Throwaway project with an offline EtherCAT master, EK1100, EL1008, EL2008 and EL3064, made with `CreateChild`. Results per question: `SPEC_0_3.md` section 1. In addition:

- The nested PLC project implements `ITcPlcIECProject` to `ITcPlcIECProject3` and `ITcPlcOpenImportExport(2)`; `ITcPlcIECProject4` and newer are missing in 4024.78.
- `CheckAllObjects` returns false when there are errors. It works on unsaved text, and it reports the errors in unused interfaces that a build does not (P3).
- `RunStaticAnalysis`: not verified is what happens with a TE1200 license or with Light rules switched on in the project.
- Names: `TIPC^Plc1^Plc1 Instance^PlcTask Inputs^GVL_IO.bStart`. An array element has its own node below the array (`...^GVL_IO.aIn^GVL_IO.aIn[1]`), but the mapping names it without the array (`PlcTask Inputs^GVL_IO.aIn[1]`).
- The tree shows a terminal below the coupler and a second time below the device; `PathName` is that of the coupler both times.
- A PLC `BOOL` has 8 bits, a digital channel is a `BIT` of 1 bit: XAE links them with size 1.
- `UnlinkVariables` with one argument removes every link of that variable or channel, and does not complain when there is none.
- Removing or renaming a linked PLC variable makes the next build ask "Unrestored variables links found - Keep link information for possibly later restore". Until a person answers, XAE is blocked.
- An EtherCAT device without any link makes a build open "Device ... needs sync master (at least one variable linked to a task variable)". So `unlink_io` warns when it removes the last link of a device. A build that compiles nothing new may skip the dialog.
- A GVL with `AT %I*` that is added after a build and that no code uses: the next build succeeds but does not write `Plc1.tmc` again, so the variable is not in the process image. Repeating the build does not help. `CheckAllObjects` and then a build does, and so does a build after any compiled change, e.g. using the variable in `MAIN`. Same with and without `qualified_only` and with other I/O variables in the project. In a project with an EtherCAT device and links, a plain build did take such a GVL in; why is not known. So the server compares the code with the process image and does not guess.
- `ITcSmTreeItem` has no dispatch interface: scripts with late binding (pywin32) cannot call `CreateChild`. `create_terminals.ps1` uses the interop package.
- PLCopen round trip of POUs with members, a GVL, struct, enum, union, alias and interface: code, comments and attributes are the same. Only ids and `LineId` entries change, and the accessor of an interface property loses its empty `VAR` block.
- `PlcOpenImport` merges a folder that exists already. A refused import leaves the new, empty folders behind.
- `ST` is an IL operator: a variable named `st` does not compile.

## PLCopen from CODESYS (2026-12-15, CODESYS V3.5 SP20 Patch 5 to TwinCAT 3.1.4024.78)

Throwaway CODESYS project, exported by script (`export_xml`) with and without `declarations_as_plaintext` and `export_folder_structure`, imported with `import_plcopen`. Enum, struct, union, alias, GVL, interface, function, and an FB with method, action and property.

- All four variants import and build without errors. With declarations as plain text the code, comments and attributes are the same.
- Without plain text XAE writes the declarations anew: `//` comments become `///` above the line, `T#1S500MS` becomes `TIME#1s500ms`, `{attribute 'x'}` becomes `{attribute 'x' := ''}`.
- Without plain text a GVL with different kinds of blocks (`VAR_GLOBAL` and `VAR_GLOBAL CONSTANT` or `RETAIN`) **loses its attributes**, e.g. `qualified_only`, without a message. The file has them, next to a `mixedattrsvarlist`. Other GVLs keep them. `import_plcopen` warns.
- Without a folder structure the objects go to the root of the PLC project; `folder` is refused.
- Not tested: graphical bodies, code that needs CODESYS libraries, other CODESYS versions, an export from the menu.

## 0.4 probes: several PLC projects (2026-12-15, TwinCAT 3.1.4024.78)

- A second PLC project from the standard template gets its own task reference `PlcTask`, linked to a new system task `PlcTask1`. `ProduceXml` of the reference says so: `<PlcTaskDef><LinkedTask>TIRT^PlcTask1</LinkedTask></PlcTaskDef>`.
- Two PLC projects can use one system task. But `CreateChild` of a second reference to a system task in the same PLC project makes XAE add a system task (`PlcTask11`, 1 ms) without a word.
- `ConsumeXml` with a new `CycleTime` changes the system task, not the `.TcTTO` file. A changed `Priority` writes both values to the file, as they are at that moment; the same priority again does nothing, and neither does the same `LinkedTask`. Another `LinkedTask` writes the values of that task.
- On opening a solution XAE finds the system task by priority and cycle time of the `.TcTTO` file. If none fits, `LinkedTask` is empty and the build fails with "No Task below System->Tasks exists with Priority 20 and CycleTime 10ms". Giving the system task these values and reopening restores the link.
- Build pane: the summary line of each PLC project has the running total of the build, also when the project is up to date. A `{warning}` pragma alone may not count as a change (seen when the body was otherwise empty).

## 0.4 probes: cost of I/O access (2026-12-15, 400 terminals, 2,356 PLC variables)

- `Var[direction, i]` costs 0.5 ms and `PathName` 0.2 ms. A device lists the variables of everything below it, a K-bus coupler too, an EtherCAT coupler only its own.
- `ProduceXml` of the PLC instance has all process variables in `DataAreas` (2 MB in 50 ms). The names of the `Input...` and `Output...` areas with their symbols are exactly the paths of the tree.
- `LookupTreeItem` of a full path takes 1 ms, also for an array element or a structure member. Below a terminal it is case-sensitive, in the process image it is not.
- `ProduceXml` of `TIID` itself takes 14 s and gives nothing of use.
