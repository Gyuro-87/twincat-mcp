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

## 0.5 probes: visualizations (2026-12-15, TwinCAT 3.1.4024.78)

New throwaway project, every step committed. The elements used for V3, V4, V8 and V9 were **converted by script from a CODESYS export**, loaded by XAE and written again by XAE; elements made by hand in XAE by the maintainer followed (V4 last step, V6, V7, V8).

- **V1 creating:** `CreateChild(name, 619, "", null)` works in the PLC project and in a folder, without a dialog. The first visualization also adds `Visualization Manager.TcVMO`, `GlobalTextList.TcGTLO`, 7 library placeholders (`System_VisuElems`, ...) and 45 library files (16 MB) in `_Libraries`. No task, no TargetVisualization. A later one adds its file and 4 lines in the `.plcproj`.
- **V2 reading:** the 619 item has no `ITcXmlDocument`, `ITcPlcPou`, `ITcPlcDeclaration` or `ITcPlcImplementation` (E_NOINTERFACE). Only the saved file can be read. `ProduceXml` has the path, not the content. `Document.Saved` shows unsaved edits; a document that is not in `DTE.Documents` has none.
- **V3 R1:** not possible, see V2.
- **V3 R2 works:** `DeleteChild(name)`, then `CreateChild("", 58, null, file)` on the parent. No dialog, 0.4 s; GUID, folder and `.plcproj` entry stay, and the start visualization too. XAE writes the changed file back with 0 different lines.
- **V3 R3 works** (file changed while the solution was closed).
- **A file changed outside while XAE has the project open and the visualization is in no editor is ignored without a message, and the next save from XAE overwrites it.** Never write the file directly.
- **The build compiles a visualization only if a client (TargetVisualization, WebVisualization) reaches it from its start visualization.** Otherwise an unknown type in it gives 0 errors; `CheckAllObjects` does not find it either. "0 errors" proves nothing in a project without a client. **Contradicted in pilot B2 (2026-12-18), see below.**
- **Import fails without an error:** if XAE cannot load the content, `CreateChild` still returns the parent, but the object is missing in the tree. Seen for a text without the text id member, a wrong type name and the line element converted from CODESYS SP20 (that one can also open an "Assertion failed" window). Truncated XML gives an exception.
  - The failed object leaves an entry. After saving it is in the `.plcproj` without an object, and **XAE crashes (access violation in `TwinCAT System Manager.dll`) when the project is opened again and the tree is read**, 3 of 3 times.
  - `DeleteChild("<name>.TcVIS")`, the name with extension, removes this entry and the file. After it the old file can be imported again in the same XAE, with the same bytes. Without it the import of the old file fails too.
  - Importing while the file name is in the project opens the question "Do you want to overwrite it?".
- **V4:** 0 errors before and after reopening, the GUID is kept, no other element changes. The compiler sees the changed element: a wrong variable name is an error. After that the maintainer moved the element by hand in XAE and saved: 0 errors, also after reopening.
- **V5:** the `GeneratedLMMDescriptions` hold method GUIDs only, nothing of an element. Differences between R2 and the same change by hand: `Center` is a stored value and R2 must change it with the position (XAE only adds the movement to it, so a wrong centre stays wrong); `VisuSizeManager/Size` (largest right and bottom edge, the second entry with the line width) is renewed by the next edit in the editor; XAE adds the boolean member `2597686782` to each element (`true` for plain rectangles, `false` for all elements with variables; meaning not known).
- **V7:** XAE keeps the global text list itself, also for texts typed in the editor: the same text gets the same id, and texts no longer used stay in the list. On import it corrects the id member `823443203`: an id that belongs to another text is replaced, an unknown id is taken over into the list with the text. The member must exist if the text is not empty. **An empty id is not enough:** XAE assigns an id in memory, but the file keeps `""`, and after reopening it stays empty. So write the id: that of the same text in `GlobalTextList.TcGTLO`, or a free number. Checked with 7 new texts and 1 known text.
- **V8:** a cloned rectangle (new `VisualElementIdentification`, `VisualElementIdentifier`, `VisualElementId`, raised `LastUsedIdForIdentifier` and `UniqueIdGenerator`) loads, compiles and is written back with 0 different lines. The maintainer could select, move, edit and copy it in XAE. A copy made by XAE differs in the same fields. `VisualElementName` is not unique in files, also in those of XAE.
- **V9:** open and saved: the editor closes, the change is there. Open and unsaved: `DeleteChild` reports "The object GUID ... is not valid", and **the unsaved edit is lost**. So refuse before the delete.
- `BackgroundColor` is an old field: XAE takes it over into `BgUseColor` and writes the default back.
- **Property map:** `codesys-mcp/dev/visu-map-gen.py` runs without a window in CODESYS V3.5 SP20 P5. 8 types, 618 entries whose CRC-32 is right, 7 left out (6 with a display path that is not unique, 1 with another CRC: `m_pSwitchFrameVariable..pVarNumber`).
- **V6, typed in XAE:** every value the maintainer typed was found under the expected id: texts, text variable, `Invisible`, toggle colour, the static colours, line width, the two points of a line, the lamp variable. 60 entries. A colour picked from the list is stored with its name (`Red`, -65536), a line width typed by hand as `Int16` (the default is `1U`).
- **V6, by the compiler:** a wrong variable name written into a member gives a compile error if the element knows the member. 193 variable properties: 179 known, 14 not in 4024.78 (`Font variables.Alarm color` of 6 types, `Absolute movement.*` of `Lamp` and `TextField`). The colour variables exist, although they were not found in the property window.
- **The place of a member in the list matters.** A new variable member directly after `2597686782` works. At the start or at the end of the list (after `823443203`) XAE keeps it in the file but **the compiler ignores it without a message**. Replacing the value of a member that is there works anywhere.
- **Tap and toggle:** `ConfiguredComplexInputs` has an entry per input with `SignatureName` `Visu_TapInput` or `Visu_ToggleInput` and an own member list: `1186196937` is the variable, `1329445385` (`true`) the option of the tap input. The lamp has none.
- **Frame:** the reference is kept by name in three places: `VisualElementFrameInformation`, and two trees of type nodes (`363316305`, `2473092364`) that hold the parameters of the target. The value of a parameter is a member of its own, too. Too much to write; read it only.
- **Line:** the points are four simple members, and `Position.*` and `Center.*` hold the box around them (height can be negative).
- Type names in a `.TcVIS` are local: with two types of the same name one is called `CaseInsensitiveHashtable_1`. Read them through the `TypeList`.
- Copying a whole `.TcVIS` under a new name needs new GUIDs for all generated parts, otherwise the build fails with "Unknown type: 'VIS_...__inp__vis'". `CreateChild` 619 and R2 avoid that.
- **References (R2 on the target of a frame):** the visualization with the frame stays the same byte for byte and builds with 0 errors, also after reopening. The target is compiled through the frame. If its interface changes, the build asks for an update of the frame references, which only the user can do in XAE.
- **V6, second session:** a page written by script (`VIS_Look`: position, alignment, line style, fill attribute, text format, lamp image, scaling type, colour and other variables, one new element) showed the written values in XAE at all nine elements. With it 115 entries of the map are confirmed in the editor and 146 more by the compiler; 198 stay open. For an enumeration only the values used were seen.
- **File path (M16):** `ProduceXml` of a visualization has its file as `VSProperty` `FullPath`.
- **Renaming a visualization (M16):** XAE renames the file, the `StartVisu` of the clients and the references in frames. **But it drops the parameters of these frames** (the type nodes and the values), and the build fails with "The interface of the referenced visualization ... does not match". So `rename_object` refuses while a frame shows it. One without frames, also the start visualization, can be renamed; the build stays at 0 errors.
- **Deleting a visualization (M16):** works without a dialog. Frames and clients that use it keep the name; the build reports "Unknown type: 'VIS_...__vis'" and "Start visualization <...> does not exist". The project opens again.
- **`StartVisu33` of the Visualization Manager** is the first visualization that was created, also without any client, and stays at the old name after a rename. Only `StartVisu` belongs to a client.
- `3729828405` is `m_pStaticTextProperties..Font` (the CRC fits): the font as one value.

### Writing elements (M17)

- **Member `2597686782` marks an element as static.** With `true` the compiler ignores all its variables without a message, also wrong ones; with `false` it reports a wrong one. So write `false` with every variable.
- **Template page:** one element of each of the 8 types, without variables and inputs, default colours; saved by XAE 4024.78. It imports, opens again and builds with 0 errors. XAE changed one thing: it removes the text id member `823443203` of an empty text. So it must be added when a text is set.
- **A frame without a reference** can be imported, but at the next opening XAE shows "Internal error while object ... stVisuName null". A frame that shows a visualization without parameters works: the name in the two trees of type nodes and in `ContainedVisualizations33`.
- **Tap and toggle** can be added to the empty list of the 7 types that have inputs; a wrong variable is reported for each.
- **Colours:** an unsigned ARGB number (`4279383126U`) works and stays as it is. A named colour works with the names of the style (`Red`, `Green`, `Blue`, `Yellow`, `BasicElement-Frame-Color`); an unknown name gives a compiler warning, an empty or missing one an "Assertion failed" window.
- **Text:** `"` and `\` are stored as they are, only the XML characters are escaped.
- **XAE imports a Line only if its `VisualElementName` is `Line`.** Any other name (8 tried) fails without an error; every other difference to the template was tried alone and works. The other types take any name. When a project is opened, a renamed line loads and builds. Several lines named `Line` are fine. So `add_visu_elements` gives a line no other name, and a visualization with a renamed line cannot be changed by the tools: the trial import fails and the reply names the line.
- **A line has two members for the line width:** `3107618019` is the one XAE shows, `2678395525` (the line width of the other types) is unused. Found in the maintainer's live test: the diff showed only the unused one, so a change of the width alone was taken for no change.
- **The trial import is worth it:** the failure above left the original untouched.
- XAE keeps a lock file `<solution>.project.~u`. After a crash it stays. **Corrected in M19:** the earlier note said that the next opening reports projects that were not loaded correctly until it is deleted; that could not be reproduced, see "Replacing that fails".

### Replacing that fails (M19, 2026-12-16)

- **`DeleteChild` deletes the `.TcVIS` at once; the `.plcproj` keeps the entry until it is saved.** If XAE is ended in between, the file is missing and listed.
- **XAE crashes on such a project:** it opens without a dialog, and ends with an access violation (`0xc0000005` in `TwinCAT System Manager.dll`, always the same offset in the Windows event log) when the tree is read. Opening alone, also by hand, does not crash it. With the file copied back it opens and builds with 0 errors.
- **Not only visualizations, and not only missing files.** Each tried on a fresh copy, read with server 0.5.0, which has no check. All crashed:

| File listed in the `.plcproj` | missing | cut | empty |
|---|---|---|---|
| `.TcVIS` | crash (5 of 5) | crash (1 of 1) | crash (1 of 1) |
| `.TcPOU` of a function block | crash (1 of 1) | crash (1 of 1) | crash (1 of 1) |
| `.TcPOU` of `MAIN` | crash (1 of 1) | - | - |
| `.TcGVL`, `.TcDUT`, `.TcIO` | crash (1 of 1 each) | - | - |
| `.TcTTO` | crash (2 of 2) | crash (1 of 1) | - |
| `.TcGTLO`, `.TcVMO` | crash (1 of 1 each) | crash (1 of 1 each) | - |
| `.tmc` | no harm, XAE makes it again, 0 errors | - | - |

  The server checks all kinds of this table except `.tmc` (SPEC_0_6 section 2). Other kinds were not tried. The check of 3,000 POUs took 4.3 s the first time and 0.45 s when Windows had the files in its cache.
- **The lock file `<solution>.project.~u` does no harm.** It holds four lines: Windows user, computer, process id of the XAE, time. XAE deletes it when the solution is closed. With it left behind, the project opened without a dialog, the tree was complete and the build gave 0 errors in every case: XAE ended by process id, XAE crashed, a process id that is still alive, another user and computer. With the solution already open in one XAE, a second one opened it too, without any warning, and the lock kept the process id of the first. So it protects nothing, and the server need not delete it. The text in the output window of XAE could not be read in these probes; a message there, without a dialog, is possible.
- **A refused real import after a good trial import:** removing the entry and importing the old file works in the same XAE. The file has the same bytes as before, and no other project file differs except `<project>.tsproj.bak`: XAE copies the previous `.tsproj` there on every save.
- With the first save after reopening XAE adds `TmcPath` to the `Instance` in the `.tsproj`, also when nothing was changed.
- **`create_project` failed once in more than 50 live runs (2026-12-16):** while XAE made the PLC project from the standard template, it showed "Initialize PLC failed ! Object reference not set to an instance of an object." and waited for OK. Not reproduced and the cause is not known; the code of `create_project` is the same as in 0.5.0, memory and disk were free. The server reported the dialog and left it open, as intended.
- **Closing a project with a missing file can fail (2026-12-16):** `Solution.Close(false)` on an XAE opened by hand with a missing `MAIN.TcPOU` showed "Closing project failed! Visual Studio will restart now. Index was outside the bounds of the array." and waited for OK. Once in 20 closings of such projects. Nothing was saved: only the file that was missing before differed from the commit. XAE was gone afterwards and no new one was seen; who closed the dialog is not known. `smoke_restore.py` now ends that XAE by its process id.

### Renaming objects that visualizations use (R1 of SPEC_0_6, 2026-12-16)

A GVL, a program, an FB and an enumeration (DUT), each renamed with `ITcSmTreeItem.Name`, with the visualizations closed and open in the editor, with and without a TargetVisualization: 16 cases, each once on a fresh copy. Used in: variable properties, a tap and a toggle variable, an expression (`PRG.eMode = E_X.eOn`), and the interface (`VAR_IN_OUT`) of a visualization that no frame shows. Not tried: parameters of frames, methods, properties and interfaces (`.TcIO`).

| Place | With a client | Without a client |
|---|---|---|
| Variable properties, tap, toggle, expressions | changed by XAE | changed by XAE |
| **Interface of a visualization** (FB, DUT) | changed by XAE | **stays at the old name (4 of 4), and the build still reports 0 errors** |
| Labels with the same word, `GlobalTextList` | not changed, correct | not changed, correct |

- Open or closed in the editor makes no difference. All 16 builds: 0 errors, no dialog.
- **The build does not change a `.TcVIS` again**, and neither does a second save. So nothing has to be waited for after the save.
- **Side effect:** when XAE saves a visualization, it changes a variable in `Font variables.Size` from a plain text to an object `FontSizeObject` with `Expression` and `Unit` (`"px"`), also when the rename does not concern this variable. Server 0.5.1 then shows `(FontSizeObject, not shown)`: the variable can no longer be read, and a search would miss it.
- `Project.Save` on "Miscellaneous Files", which appears when files are opened with `ItemOperations.OpenFile`, throws `NotImplementedException`. The server saves only TwinCAT projects and is not affected.

**When the files change** (polled about every 5 ms; seconds from the start of the rename or of the save):

| Step | On disk |
|---|---|
| Rename, 0.4-2.5 s | The file has its new name, **with the old content**; about 0.1 s later `Plc1.tmcRefac` appears. The `.plcproj` and all references are unchanged |
| Until the save, however long | Nothing more. The `.plcproj` lists a file that no longer exists |
| Save, 0.05-0.17 s | First the code objects and visualizations, then the `.plcproj`, then the `.tsproj`, all within about 0.3 s |
| Build | `Plc1.tmcRefac` is removed, `.tmc` and `.tsproj` change |

**XAE ended in between** (by process id):

| State | Opening it |
|---|---|
| Renamed, not saved (GVL, FB, visualization) | 0.5.1 refuses and names the missing file; 0.5.0 without the check: XAE crashes when the tree is read (3 of 3) |
| References saved, `.plcproj` not (put together by hand for a GVL, the window is too short to hit) | The same |

| Way back, tried for a GVL and an FB | Result |
|---|---|
| `git checkout` and `git clean` | Opens, 0 errors, work tree clean |
| `git checkout` only | Opens, 0 errors; the file with the new name stays as an unlisted file. The build removes the left `.tmcRefac` |
| Only the `.plcproj` entry set to the new file | Opens, 0 errors, but the object keeps its **old** name in a file with the new name. Not a finished rename |

The file with the new name had the same content as the committed file with the old name (3 of 3). A left `.tmcRefac` was tried only without I/O links on the renamed type.

### Frames, members and cut-off renames (R1b of SPEC_0_6, 2026-12-16)

Every case once on a fresh copy, renamed with `ITcSmTreeItem.Name`. The frames were made by hand in XAE.

**1. Frames with parameters.** Two frames show visualizations with `fbX : FB` and with `stX : STRUCT; eX : ENUM` (`VAR_IN_OUT`); the values come from a GVL.

| Renamed | With a client | Without a client |
|---|---|---|
| FB, structure, enumeration of the interface (3 cases) | **Modal dialog "Updating the frame parameters"** during the rename. OK: the value of this parameter is lost, build error "The input <fbX> of the visualization is not assigned". Cancel (tried for the FB): the frame keeps the old type, build error "The interface of the referenced visualization ... does not match" | No dialog, 0 errors, but the interface **and the type names in the frame stay at the old name** |
| GVL of the values | All values changed, 0 errors, also after reopening | The same |

While the dialog is open, the rename does not return, and the file already has its new name on the disk. The other parameters of the same frame keep their values. `rename_object` of the server was not used here.

**2. Methods, properties and interfaces (`.TcIO`)**, used as `GVL.fb.M()`, `GVL.fb.P`, `GVL.itf.M()`, `GVL.itf.P`, and the same through the interface of the visualization (`fbC.M()`). All of these forms compile.

| Renamed | With a client | Without a client |
|---|---|---|
| Method, of an FB or of an interface | changed everywhere | `GVL.fb.M()` changed, **`fbC.M()` through the interface of the visualization stays old**, 0 errors |
| **Property**, of an FB or of an interface | **never changed in a visualization**, the code is; build error "'P_On' is no component of 'FB_CALC'" | never changed, 0 errors |
| Interface `.TcIO` used in the interface of a visualization | changed | stays old, 0 errors |

Renaming a member of an interface also renames it in the FB that implements it. Renaming a property writes no `.tmcRefac`.

**3. `FontSizeObject` and server 0.5.1: no defect.** Plain form, plain form open in the editor, object form in the same session and after reopening: every `update_visu_elements` was accepted by `SameContent`, 0 errors, no backup left. XAE keeps the form that was imported. Only setting `Font variables.Size` itself puts the plain form in place of the object; this compiles too.

**4. Rename that was cut off, and the file gets its old name back.** XAE ended by process id, during the save within milliseconds after the named file had changed.

| XAE ended | Other files already use the new name | Name inside the file | After renaming the file back |
|---|---|---|---|
| Before the save (GVL, FB, enumeration, visualization) | no | old | Opens, 0 errors, and no file differs from the commit except those that a build changes (4 of 4) |
| During the save of a GVL, three moments | **yes** | old | Opens, but **72 to 96 errors** (3 of 3) |
| During the save, after the GVL itself | yes | **new** | Opens, 0 errors: the renamed object in a file with the old name (1 of 1) |

So the old name inside the file does not prove that renaming it back is enough: no other file may contain the new name. The order of the files in a save is not fixed. No file was cut in these four cases.

**5. The interface can be written through the import** (`DeleteChild`, `CreateChild` 58) when no frame shows the visualization: with and without a client (2 of 2) the file had the same bytes as the imported one, 0 errors, and the same interface after reopening. Without a client the case was the real use: the old type name after the rename of an FB. The visualization had no elements.

## The same solution opened again (M20)

`DTE.Solution.Projects.Item(1)`, read through .NET (two runs):

- Two reads while the solution is open give the same object (`ReferenceEquals`).
- After closing and opening the same solution in the same XAE it is another object, and a call on the old one throws a `COMException`.

So the server compares the project object to notice that a solution was opened again, and checks its files again.

## Variable check against the compiler (M21)

`dev/smoke/smoke_visucheck.py`, two runs, project with a TargetVisualization:

- **193 of 193 variable properties** of the 8 element types: the wrong name was `missing` in the check and an error of the compiler, the right name was `found` and known to the compiler (127 errors, all about the type, because every variable was a BOOL).
- 26 expressions that the check finds compile with 0 errors: base types and base function blocks, properties, arrays with one and two dimensions, `REFERENCE TO`, an alias, `VAR` and `VAR_STAT` of a block, enumeration values with and without `qualified_only`, variable lists without `qualified_only`. 16 wrong ones are each an error.
- **`VAR_TEMP` from outside is an error** ("is no input of"). `VAR_IN_OUT` and a `PRIVATE` property gave no error in a visualization. The check judges none of the three.
- **`<ExcludeFromBuild>true</ExcludeFromBuild>` in the `<Compile>` entry of the `.plcproj` works:** "Identifier 'GVL_Out' not defined".
- **A visualization that was shown once stays in the build** of the same XAE, also when the frame that showed it is deleted.
- **Time with 50 visualizations** of 10 elements each, all using the name: `rename_symbol` 29 s, `rename_object` of the variable list 35 s, dry run 2 s, check of one visualization 0.2 s.

## Files that another program has open (M21)

Found because a run of `smoke_all.py` stopped at a "Save File As" dialog for `GlobalTextList.TcGTLO`. Which program had the file open in that run is not known. Probe: a second program opens one file for reading, then `update_visu_elements`.

| File | Result in XAE |
|---|---|
| `GlobalTextList.TcGTLO` | "Save File As", for every kind of sharing, also when the file is open for only 1.5 s. After Cancel the old content of the visualization is back |
| `.plcproj` | XAE ends (1 of 1). The project on the disk was unchanged |
| `.TcPOU` that is not changed | no effect |

- XAE itself keeps no file of the solution open, so opening each file without sharing shows whether another program uses it.
- With the wait: open for 3 s, the change succeeds after 4 s; open for 12 s, refused after 5 s and nothing changed (both files).
- The Git extension of XAE starts `git remote --verbose` for each XAE, and this process often stays after XAE has ended (86 in one evening of tests). It is not a process of this server.

## Pilot A: what XAE leaves when it renames an object (0.6.1)

Found on an open-source library project (renaming its parameter list left 38 places, the build failed with "Border ... of array is no constant value"). Then probed on a throwaway project: a variable list with constants, an enumeration, a structure, a function block and an alias, each renamed with `rename_object`, a fresh copy for each.

| Place of the name | Renamed by XAE |
|---|---|
| bound of a subrange type, `INT(0..GVL_A.nMax)`, `INT(E_Mode.Idle..E_Mode.Stop)`, in a variable, an input, a structure field and an alias | **no** |
| array bound that is an expression: `ARRAY[0..GVL_A.nMax - 1]`, `ARRAY[0..(GVL_A.nMax - 1)]`, `ARRAY[(GVL_A.nMax - 9)..20]`, `ARRAY[0..((GVL_A.nMax * 2) - 1)]` | **no** |
| array bound that is the name alone: `ARRAY[1..GVL_A.nMax]`, `ARRAY[0..(GVL_A.nMax)]` | yes |
| `STRING(GVL_A.nLen)`, `STRING(GVL_A.nLen + 1)`, `STRING((GVL_A.nLen))` | yes |
| initial values (`:= GVL_A.nMax`, `:= (GVL_A.nMax)`, `:= SEL(TRUE, 0, GVL_A.nMax)`), CASE labels and ranges, inputs of a call, code | yes |
| a structure, a function block or an alias as a type, `POINTER TO`, `ARRAY OF`, `EXTENDS`, `SIZEOF` | yes |

- **With a syntax error in the code, XAE renames even less:** array bounds and initial values of the object with the error kept the old name.
- A parameter list behaves like a variable list (the library project: array bounds renamed, subrange bounds not).
- Names that are operators or keywords cannot be variables: `S`, `R`, `ST`, `NE`. Test code with such names gives errors that look like errors of the declaration around them.

## Pilot A: who writes TcVersionFixed (0.6.1)

An open-source solution saved with 4022.14, opened on 4024.78 with the version change accepted. Three fresh copies each, the same steps.

| Run | `.tsproj` after open, Save All / `save_project` and two builds | `.xti` of the PLC project |
|---|---|---|
| by hand in XAE (no dialog, version selector shows 4024.78) | unchanged: `TcVersion="3.1.4022.14"`, no `TcVersionFixed` | `TcVersion="3.1.4024.78"`, written by the build |
| server 0.6.0 | `3.1.4024.78` written by `save_project`, in 1 of 3 runs with `TcVersionFixed="true"` (that run reported the project as unsaved) | the same |
| server with `save_project` only when something is marked unsaved (tried, not kept) | unchanged, as by hand | the same |

- XAE holds the new version in memory and sets `TcVersionFixed` there at some time after opening. `Project.Save` writes both, also when XAE does not count the project as unsaved; Save All in XAE does not save such a project.
- Saving only marked items is not enough: the `.tsproj` also holds the new `TmcHash` after a build without being marked, and a git work tree is then not clean after a commit (`smoke_write`, `smoke_restore`). So the server keeps saving the TwinCAT projects, and every change tool notes a change of `TcVersion` or `TcVersionFixed` (seen live: "XAE wrote TcVersion 3.1.4022.14 -> 3.1.4024.78 into ...tsproj").
- A project made with `create_project` never got `TcVersionFixed`.

## An internal assertion of XAE during a build (0.6.1 release tests)

- In `smoke_all.py`: `smoke_multi.py` (two PLC projects), the build right after reopening the solution opened "Assertion Failed: Abort=Quit, Retry=Debug, Ignore=Continue - System.DivideByZeroException" from `LDictionary.FindEntry` in `MessageStorage.RemoveMessages` of the compiler.
- The server did what it should: `compile_project` failed with the text of the dialog, and `shutdown_xae` refused while it was open. XAE had to be ended by its process id. Seen three times in the release tests, always at the same step. Then `smoke_multi.py` alone, alternately with 0.6.0 and 0.6.1, four times each: once with 0.6.0, never with 0.6.1. So it is XAE, not a change of 0.6.1.

## XAE crash while a variable list is written (0.6.3, pilot B3 step 0.2)

- In the second of two `smoke_all.py` runs in a row (2026-12-21 16:20), in `smoke_io.py`, step "rename an unlinked variable": `set_pou_code` on `GVL_IO` with the declaration in which `bStart` became `bBegin`. Before it: three `unlink_io` calls and their save, all passed. The I/O links of the other variables of that list were still in place.
- XAE ended during the call. Event log: .NET Runtime 1025, `Environment.FailFast` from `System.StubHelpers.MngdNativeArrayMarshaler.ConvertContentsToManaged` in `Microsoft.VisualStudio.Shell.Interop.IVsQueryEditQuerySave2.QueryEditFiles`; Application Error 1000, `VCRUNTIME140_CLR0400.dll`, exception 0xc0000005. So XAE crashed while it asked whether the file may be edited, before the text was written.
- The server did what it should: "XAE is no longer running (closed or crashed). The session was reset", and the later steps failed fast. The throwaway project was not damaged.
- Eleven minutes later, in `smoke_visutexts.py`, a new XAE did not answer in `create_project` (timeout after 360 s, "outcome unknown"), without a visible dialog; it still did not answer four hours later and was ended by its process id. Not known whether it is related to the crash.
- Not seen again: `smoke_io.py` three times and `smoke_visutexts.py` once alone, then `smoke_all.py` twice, all passed. Taken as a fault of XAE in a long series, like the assertion above; the cause is not known.

## Text ids of visualizations (M26, probes T1 - T4)

Throwaway project, XAE 4024.78, pages written by the server 0.6.1 over several sessions, then a second PLC project added over COM. Nothing activated. Found in pilot B2 (SPEC_0_6, section 4).

| # | Probe | Result |
|---|---|---|
| T1 | When does XAE take the texts of an imported page into the `GlobalTextList`? | With one PLC project: at every import, at once on disk. After a second PLC project got its first visualization in the same XAE session, texts imported into the first one reached **no list**, also not after a save or a build. After the solution was closed and opened again, the next import was taken in again. Rule that fits the pilot as well: in one session only the PLC project whose visualization manager was added last receives texts |
| T2 | Commands of the text list editor | They exist as `Textlist.CheckVisualizationTextIds`, `Textlist.UpdateVisualizationTextIds`, `Textlist.RemoveUnusedTextListRecords`, available only while a `GlobalTextList` is the active document (`ItemOperations.OpenFile` of the `.TcGTLO`). **Check** opens a "Save As" dialog for a `.txt` report: not usable. **Update** runs without a dialog over every page of **all** PLC projects, but it does not add a missing text to the list and gives no new id: a text whose id is not in the list with the same text gets the id `""`. It also rewrites type names in every page (`CaseInsensitiveHashtable_1`), so every page is changed and unsaved. Opening the list a second time leaves "This object is already in use" on every later command until XAE is restarted |
| T3 | When does the build renew the runtime list `_Boot/<target>/Plc/Port_<n>/Visu/port_<n>.globaltextlist.txt`? | In a normal session at every build, equal to the list (ANSI code page). In the session of T1 where texts were not taken in, the runtime list stayed behind even the list file (1 - 6 against 1 - 9). After reopening, the next build wrote it complete |
| T4 | Are the ids of two PLC projects independent? | Yes: each has its own list, both use id 1, `Update` left both alone; one runtime list per port |

Consequences:
- G10 fails: no XAE command repairs colliding or missing ids. `UpdateVisualizationTextIds` must not be used by the server, because it empties ids instead of fixing them.
- The server has to choose unique ids itself, from the list and from every page of the PLC project.
- That a text reached the list can be seen only on disk after the save. When it did not, the remedy is to close and open the solution, then import the page again.

## Which visualizations a build compiles with a client (pilot B2, 0.6.3-dev)

- **Pilot B2 (2026-12-18):** a project with two PLC projects, both with a TargetVisualization. The build compiled three visualizations that neither a client nor a frame showed (a page with `VAR_IN_OUT` parameters and two with `VAR_INPUT` parameters): 22 errors, all from these pages, until their parameters were completed by hand. This contradicts the finding of the V probes (0.5) above, where only the visualizations that a client reaches were compiled.
- The clients of the pilot were made by script and by hand; their `.TcVMO` files are the same except for the start visualization, so the way they were made is not the cause.
- Not explained. Likely: the list of used visualizations in the Visualization Manager, which marks every visualization as used by default; not verified. Until it is, the tools and docs say: with a client, assume that every visualization of the PLC project is compiled.

## Tooltips and labels of several lines (0.6.3-dev, 2026-12-19)

Throwaway project, one page made by the server, then changed by the maintainer in XAE: a tooltip on one element, a label of two lines on another; saved, built.

- **A tooltip has its own text id.** The text is in member 571893170 (`Texts.Tooltip`), its id in member 3438453433 (`_pstTooltipId`). XAE took it into the GlobalTextList (id 109) and into the runtime list. So tooltip ids belong to the same list as the ids of labels: the server counts them as used, and `check_visualizations` checks and repairs them.
- **Ids that XAE gives by hand are not consecutive:** 109, 308 and 540 in a list that had 1 and 2.
- **A label of two lines** is stored with the line break in the value of the `.TcVIS` and of the GlobalTextList. **The runtime list writes it as an IEC string: `Első sor$R$NMásodik sor`**, in the ANSI code page (`ő` as 0xF5 in 1250). 0.6.3-dev before the fix reported it as missing after the build; the server now reads the `$` escapes.
- While the maintainer typed, XAE kept the first line as a list entry of its own (`Első sor`, id 540) that no element uses. Unused entries stay in the list.
- XAE set member 2597686782 to `true` on both elements that were changed by hand.
- The Properties window of XAE shows `GenElemInst_2` as the name of the element, not the name that the server gave (`recTooltip`, stored as `VisualElementName`). Where XAE shows `VisualElementName` was not checked.


## Rename of a variable list: what XAE renames, and the doubled name (0.6.4, probe H9-1)

2026-12-21, 4024.78. Pilot B3 step 3.9: `rename_object` of a qualified variable list (`{attribute 'qualified_only'}`, constants) to a name that starts with the old one gave `New.New.nX` at 39 places and 67 build errors, while the reply said success. H9-1 renamed the list through COM without the server (`ITcSmTreeItem.Name`, as the server does), then with 0.6.3, and read the text through COM and the files after each step. Uses: simple array bound, expression bound `ARRAY[0..(L.n - 1)]`, `STRING(L.n)` length, subrange `INT(0..L.n)`, `AT %I*` array, `FOR` loop and function argument in code, in a variable list, a structure, an alias, an FB (input and local) and a program.

**What XAE does itself** (small throwaway project, with several pairs of names, also with objects edited and saved before the rename):

| Use | Text through COM right after the rename | File |
|---|---|---|
| Simple array bound, `STRING` length, alias `STRING(L.n)`, `AT` array, code | renamed | only after the save |
| Expression bound `ARRAY[0..(L.n - 1)]` | **left** | left |
| Subrange `INT(0..L.n)` (pilot H4) | **left** | left |

After the save and a build the leftovers stay: 11 errors. 0.6.3 corrects both kinds and builds with 0 errors. The file of a variable list or structure is not written at once here, unlike a text write (hard fact 5): the rename reaches the disk only with the save.

**The doubled name is made by XAE, not by the server.** On a throwaway copy of the pilot project, in the state before step 3.9, the same rename through COM alone gives `New.New.nX` in the text right after the rename (16 places in 4 objects read), and 39 places in 15 files after the save: every array bound, `STRING` length and use in code. Only the 9 subranges keep the old name; 0.6.3 renamed exactly these 9, and nothing else. So the server's correction was right; it did not see the doubled name.

| Copy of the pilot project | Doubled | Left |
|---|---|---|
| new name starts with the old one | 39 | 9 subranges |
| same, after deleting the only visualization element that named the list | 39 | 9 |
| new name does not start with the old one | 0 | 9 subranges |

Not reproduced in the small project with the same pair of names, nor with another pair where the new name starts with the old one: 0 doubled. What in the pilot project makes XAE double the name is **not known**: not the names, not objects edited before, not the visualization element. A build does not change the text further (`.tmcRefac` is written, the text stays).

Consequences for 0.6.4: the doubled form cannot be prevented by the server; it must be found after the save. `RenameLeftovers` takes every array bound, but after XAE's rename only the expression bounds still have the old name, so it changes nothing wrong. The check of SPEC_0_6 5.1 rule 4 is the defence.

## Rename of a variable list used in an FBD body (0.6.4, `smoke_refs.py`)

An FBD program imported as PLCopen XML, whose body reads `GVL_Limit.nMax` in an input variable. `rename_object GVL_Limit -> GVL_Top`: XAE renames the use in the FBD body itself; after the save the `.TcPOU` holds no `GVL_Limit`, and the build gives 0 errors. The saved body stores operands as quoted values of an XML archive (`<v n="Operand">"..."</v>`), so a whole-word search over these values finds them; comments and network titles are values of the same kind. The snapshot of `rename_object` compares only code read through COM, so an FBD object never appears in "XAE changed the uses in".

Not examined: LD, SFC and CFC bodies after a rename; a graphical body that XAE leaves unrenamed.

## Rename of a variable list used by a table (0.6.5, pilot H11)

A Table element made by hand in XAE 4024.78, with the data array `GVL_TabData.aRows : ARRAY[1..GVL_TabSize.nRows] OF ST_Row`. The saved page keeps in the member `3234392039` an object `DataVariableInformation` with `DataArrayType` (`"ARRAY [1..GVL_TabSize.nRows] OF ST_Row"`), `ColumnNames` (unquoted, `GVL_TabData.aRows[INDEX].nId`) and `Bounds` with `Identifier` (`"GVL_TabSize.nRows"`) and the value of the bound.

`rename_object GVL_TabSize -> GVL_TabLen`: XAE renames the declaration of the array, but not the page; the build then fails with "The type of array variable GVL_TabData.aRows in the configuration of table GenElemInst_2 is different to the current declaration of the variable. Please update the array variable in the configuration of table." The same in the pilot project. The server cannot write a table; since 0.6.5 it finds such places as text and warns.

Not examined: a rename of the array variable itself or of its structure, and what XAE does with `ColumnNames` then.

## Change of page and start visualization (M22, probes N1 - N4, 2026-12-22)

Throwaway project with a TargetVisualization, pages `VIS_A` (rectangle, button, lamp, button as the last element), `VIS_B`, `VIS_C`; and the pilot copy's four buttons made by hand in manual block 2. Nothing activated.

**N1, the form.** XAE 4024.78 writes the actions of an element into its `VisualElementInputActions`, until then `<d n="VisualElementInputActions" t="Hashtable" />`:

```xml
<d n="VisualElementInputActions" t="Hashtable" ckt="String" cvt="IInputAction[]">
  <v>OnMouseClick</v>
  <a cet="ChangeVisuInputAction">
    <o>
      <v n="AssignExpr">""</v>
      <n n="Assign" />
      <v n="Assign33">"VIS_Target"</v>
      <v n="Type" t="ChangeVisuType">Assignment</v>
    </o>
  </a>
</d>
```

- Target by expression: `AssignExpr` holds the expression (a STRING variable), `Assign33` is `""`, `Type` is `AssignExpression`.
- Two actions on one event: `<a et="IInputAction">` with one `<o t="ChangeVisuInputAction">` and one `<o t="STSnippetInputAction"><v n="STSnippet">"..."</v></o>`.
- A rectangle has the same form as a button.
- The TypeList gets `ChangeVisuInputAction`, `ChangeVisuType`, `IInputAction[]` (and `IInputAction`, `STSnippetInputAction` for the mixed array). When XAE saves the page again it writes `cvt="ChangeVisuInputAction[]"` for an array of one type and lists `ChangeVisuInputAction[]` (`VisualElem.plugin, Version=3.5.13.32`) instead; both forms are read.
- Otherwise: the member `2597686782` of the element may change (seen before on saves by hand), and the page-level `GeneratedLMMDescriptions` gets the methods `HasInputAccessIntern` and `HasVisibilityAccessIntern` on the first save by hand. The saved page holds no generated code.

**N2, by import.** The form above, written into a page that is imported as in 0.5 (`DeleteChild`, `CreateChild` 58), on a button (fixed target) and a rectangle (expression): the import succeeds, the saved file is the imported one byte for byte, the GUID stays; build 0 errors; kept after reopening; the maintainer sees all three actions in the dialog and an edit by hand keeps them. **A target that does not exist is only a warning:** "The visualization <VIS_Nope> does not exist." The build succeeds.

**N3, the last element.** With the action on the last element, by import and by hand on the same state, a build in a fresh XAE gives `Port_851.app` of the same size (1 028 476 bytes; +128 bytes for the action, also in the build of the session that imported it). Two fresh builds of one state are equal in size and equal in the first 925 KB; the rest differs from build to build. Between the import and the hand-made one the first 925 KB differ only in the two copies of a header id, in one byte that is the page width (301 after the import, 300 after the save by hand) and in one 32-bit constant that is the same in two builds of one state. A build in the same session after earlier imports gave a larger file: only builds in a fresh XAE are comparable. Not verified at runtime.

**N4, start visualization.** It is stored only in `Visualization Manager.TcVMO`: `StartVisu33` in the manager and `StartVisu` in each client object, both in that one file. The client's tree item shows no such property (`ProduceXml`), `ConsumeXml` refuses ("The XML content has no meaning for the tree item"), and the server's PLCopen export does not take the manager or the client. Without a start visualization a build warns "No start visualization is configured. An arbitrary one will be displayed." Not probed: an import of the whole manager file, since the pages depend on the manager in the `.plcproj`.

## Frames with parameters: the form (M24, probe I2, 2026-12-22)

Read from the pilot copy's history, not from a probe run: manual block 2, steps 2a - 2c (interfaces) and 3a - 3d (frames made by hand in XAE 4024.78, and a fix of 3c - 3d where two values had been swapped). Pages `VIS_ParOne` (`bValue : BOOL`), `VIS_ParFive` (`nValue : INT; fValue : REAL; sText : STRING; eState : <enum>` in `VAR_INPUT`, `stData : <struct>` in `VAR_IN_OUT`) and a page with `sTitle : STRING` in `VAR_INPUT` and `fbTank : <FB>` in `VAR_IN_OUT`, shown by four frames with different array elements.

**The interface** is the page's `TextDocument`: one `TextLine` per line (`"VAR_INPUT"`, `"    bValue : BOOL;"`, `"END_VAR"`, `"VAR_IN_OUT"`, ...), each with a new `Id` from the page's `UniqueIdGenerator`, which XAE raises by the number of new lines. The lines of an empty interface (`"VAR_IN_OUT"`, a tab, `END_VAR`) are replaced, not kept.

**A frame** keeps every parameter in three places, in the order of the declaration (`VAR_INPUT` before `VAR_IN_OUT` as declared):

1. In the member `363316305` (`m_References`), node `pReferences`, node `[0]` (`VisNodeRefs33` = the page): `TypeNodeChildren cet="BasicTypeNode"` with one `BasicTypeNode` per parameter and an empty value (`<n n="BasicTypeNodeValue" />`).
2. In the member `2473092364`: a copy of the node `[0]` whose `BasicTypeNodeValue` holds the value as a quoted string (`"GVL_Hmi.bRun"`). XAE writes this member on every save, also for a frame without parameters; the server's frame template has no such member and the saved frames of the pilot have it.
3. One member per parameter: `Id` = the parameter's `TypeNodeIdLong`, `Value` = the same quoted string.

Per parameter node:

- `Flags`: `1L` for `VAR_INPUT`, `2L` for `VAR_IN_OUT`.
- `BasicTypeNodeAcceptsExpression` `true`; `TypeNodeAttributes` with `AttrFlags 0UL` and an empty hashtable.
- `TypeNodeType`: `TypeClass` `Bool`, `Int`, `Real`, `String` for the elementary types (`STRING` written as `"STRING"`), `Userdef` for an enumeration, `Reference` for a `VAR_IN_OUT` of a structure or a function block; `QualifiedName` and `Name` the type's name.
- `TypeNodeName`: the parameter's name.
- `TypeNodeId` (Int16): 255, 256, ... in the order of the parameters, starting at 255 in each frame.
- `TypeNodeIdLong` = CRC-32 (UTF-8, as `zlib.crc32`) of `m_References.pReferences.[0].<name>`: 3295163800 for `bValue`, 983811321 for `sTitle`. It does not depend on the page, so the same name has the same id in every frame. The fixed ids follow the same rule: `363316305` = `m_References`, `1547928903` = `m_References.pReferences`, `87295452` = `m_References.iCount`, `2473092364` = `m_References.pReferences.[0]`, `3861935604` = `m_References.pReferences.` (the child template).

The swapped values of step 3c - 3d were corrected by hand: XAE changed all three places at once, in the same order. Whether a frame made by hand differs from a frame built from the server's template in more than its ids is probe I3.

Not seen in these samples: an `ARRAY` or `POINTER` parameter, a `VAR_INPUT` of a structure, a frame with several references (`[1]`).

## Frames with parameters: probes I1, I3 - I6 (M24, 2026-12-22)

Throwaway project with a client (TargetVisualization): `E_Lvl` (enum), `ST_Box` (struct), `FB_Box`, `GVL_Par`; target page `VIS_Face`, host page `VIS_Host`, and `VIS_Hand` with one frame made by hand by the maintainer. Pages written by import (`DeleteChild`, `CreateChild` 58) by a probe script; nothing activated.

**I1, the interface by import.** The `TextLines` of `VIS_Face` replaced by `VAR_INPUT bValue : BOOL; nValue : INT; fValue : REAL; sText : STRING; eLevel : E_Lvl; END_VAR VAR_IN_OUT fbBox : FB_Box; stBox : ST_Box;` and the kept last line (`Id 1L`, `END_VAR`), new ids from `UniqueIdGenerator`, which is raised to the last id: the import succeeds, the saved file is the imported one byte for byte, the GUID stays, build 0 errors, kept after reopening. A new page holds `VAR_IN_OUT`, a tab and `END_VAR` (ids 2, 3, 1). `get_visualization` of 0.6.6 already shows the interface.

**I3, a frame built from the server's template.** 0.6.6 refuses `add_visu_elements` with a frame of a page that has parameters, so the frames were made for a page without them and the probe set the reference and the parameters (rule of I2) by import.

- **The first try failed:** the build gave, once per frame, "The interface of the referenced visualization <VIS_Face> does not match the current configuration. Please do an update of the frame references in the current visualization." Cause: once XAE has saved a frame of the server, it holds the member `2473092364` with an empty node `[0]`; the probe added a second one with the values. With that member replaced in place: build 0 errors, three frames with `afbBox[1..3]` and `astBox[1..3]`, kept byte for byte after reopening.
- The parameter parts of the frame (the three places) are equal byte for byte to the frame made by hand, but for the name of the hashtable type of `TypeNodeAttributesData`, which is `CaseInsensitiveHashtable` in one file and `CaseInsensitiveHashtable_1` in the other: both name the same GUID `{02a85e84-ef2d-46fc-93f2-acb0bbff3eda}` in their file's `TypeList`, so the writer must take the name from the GUID.
- The other differences come from the template and the place, not from the parameters: the frame colour (`Element-Frame-Color` by hand, `BasicElement-Frame-Color` from the template), `IsStatic` (`2597686782`, true by hand), a member `1013868361 = true` that only the template has, the members `550940142` and `1473355128` (573 and 293 by hand, 296 and 156 from the template), position, size, name and ids.
- `get_visualization` of 0.6.6 shows the parameters: `Frame reference: VIS_Face(bValue := GVL_Par.bRun, ...)`.

**I4, a value changed:** `nValue` of one frame to another `INT` variable, in the member `2473092364` and in the flat member: build 0 errors.

**Wrong values (build messages, one error each):**

| Value | Build |
|---|---|
| `VAR_IN_OUT` FB := an `INT` variable | "Cannot convert type 'REFERENCE TO FB_Box' to type 'INT'" |
| `INT` := an unknown variable | "Cannot convert type 'Unknown type: 'GVL_Par.nNope'' to type 'INT'" |
| `REAL` := a `STRING` variable | "Cannot convert type 'STRING' to type 'REAL'" |
| `VAR_IN_OUT` := `0` | "The VAR_IN_OUT input <fbBox> of the visualization must not be assigned with 0." |
| `VAR_IN_OUT` := `GVL_Par.astBox[GVL_Par.nSpeed]` | 0 errors (a variable with a variable index) |
| `VAR_INPUT` := `GVL_Par.nSpeed + 1` | 0 errors |

**I5, unassigned and a new parameter.**

- An unassigned `VAR_INPUT` (empty value, no flat member): build 0 errors, **no warning**.
- An unassigned `VAR_IN_OUT`: "The input <fbBox> of the visualization is not assigned." (1 error).
- A new `VAR_INPUT` on the target while it is framed, frames unchanged: "The interface of the referenced visualization <VIS_Face> does not match ..." for every frame of it (4: three of the server, one made by hand).

**I6, literals** for `VAR_INPUT`: `TRUE`, `42`, `1.5`, `'Tank ő ű'` (a STRING literal with accents, written as `"'Tank ő ű'"`), `E_Lvl.High`: build 0 errors. The STRING literal gets **no text id**; the `GlobalTextList` does not change, and the page keeps the literal only in the member `2473092364` and its flat member. The literal was not found in the files of `_Boot` (UTF-8, UTF-16, cp1252); what the runtime shows is not verified.

**I3, edited by hand.** The maintainer moved one server frame and the hand-made frame by 5 px, opened the parameter dialog of another server frame and closed it with OK without a change, and saved. XAE renamed types in the `TypeList` (`CaseInsensitiveHashtable` and `CaseInsensitiveHashtable_1` swapped), so the files were compared with each type name replaced by its GUID:

- Moved frames and an untouched one: the parameters are unchanged byte for byte in all three places. On every server frame XAE set `IsStatic` (`2597686782`) to true and the template's member `1013868361` to false.
- The frame whose dialog was closed with OK: XAE also wrote the values into the nodes of `m_References` (`<v n="BasicTypeNodeValue">"GVL_Par.bRun"</v>` in place of the empty `<n n="BasicTypeNodeValue" />`), the same values as in the other two places. So the tree may be empty or hold the values.
- Build 0 errors afterwards; `get_visualization` of 0.6.6 reads every frame.
- `IsStatic` true on a frame (as XAE saves it) does not hide its parameters from the compiler: with a `VAR_IN_OUT` FB set to an `INT` variable the build gives "Cannot convert type 'REFERENCE TO FB_Box' to type 'INT'", as with `IsStatic` false. (For other elements, true makes the compiler ignore their variables.)

## Frames with parameters: types of `VAR_INPUT` (probe I7, 2026-12-22)

Throwaway project, XAE 4024.78. A page with 14 `VAR_INPUT` parameters, written by import; the maintainer put a frame on it by hand, gave each parameter the variable of the same type and saved.

- `TypeClass` of an elementary type is its name in the casing of the CODESYS type classes:

  | Type | `TypeClass` | Type | `TypeClass` |
  |---|---|---|---|
  | `WSTRING` | `WString` | `BYTE` | `Byte` |
  | `STRING(80)` | `String` | `WORD` | `Word` |
  | `DINT` | `DInt` | `DWORD` | `DWord` |
  | `UDINT` | `UDInt` | `LINT` | `LInt` |
  | `UINT` | `UInt` | `LREAL` | `LReal` |
  | `SINT` | `SInt` | `TIME` | `Time` |

  With M24: `BOOL` `Bool`, `INT` `Int`, `REAL` `Real`, `STRING` `String`. Not seen: `USINT`, `ULINT`, `LWORD`, `LTIME`, `DATE`, `TOD`, `DT`, `WSTRING(n)`.
- `STRING(80)`: `QualifiedName` and `Name` are `"STRING(80)"`, as written in the interface; no other field holds the length.
- A structure (`ST_Box`) and an alias (`T_Name`, `STRING(20)`) are `Userdef`, like an enumeration. The node of a structure has no children: its members are not listed.
- All 14 nodes have the same structure; only `Flags`, the texts of the type and the name differ. Ids follow the CRC-32 rule of I2; the flat members stand after IsStatic, which XAE sets to true.
- The interface of the probe had `END_VAR` twice (an error of the probe script, which added one to the kept last line). The build without a frame gave 0 errors; with the frame it gave 1 error, which the maintainer corrected in the interface. A visualization that no frame shows is not compiled through its interface.

## Frames with parameters: more types, conversions and quotes (probe I8, 2026-12-22)

Same throwaway project as I7. Values of other types were put into the frame of I7 by import and built; a second page got the types that I7 did not have, and the maintainer put a frame on it by hand, with a `WSTRING` literal and a text with quotes.

- **Types** (`TypeClass`, `QualifiedName`): `USINT` `USInt`, `ULINT` `ULInt`, `LWORD` `LWord`, `LTIME` `LTime`, `DATE` `Date`; `TOD` is `TimeOfDay` with `QualifiedName` and `Name` `TIME_OF_DAY`, `DT` is `DateAndTime` with `DATE_AND_TIME`: XAE writes the long name, while the interface keeps `TOD` and `DT`. `STRING(GVL_Const.nLen)` is `String` with the text as written. Same node structure as I7. Not seen: `WSTRING(n)`.
- **Conversions** at the build (the frame of I7, one value changed at a time):

  | Value into parameter | Build |
  |---|---|
  | `STRING(80)` into `WSTRING`, and back | error "Cannot convert type 'STRING(80)' to type 'WSTRING'" |
  | `'Tank ő'` into `WSTRING` | error "Cannot convert type 'STRING(INT#6)' to type 'WSTRING'" |
  | `"Tank ő"` into `WSTRING` | 0 errors (frame by hand) |
  | `'Tank ő'` into `STRING(80)` | 0 errors |
  | `STRING(80)` into an alias of `STRING(20)` | 0 errors, no warning |
  | `DINT` into `TIME` | error |
  | `T#5S` into `TIME` | 0 errors |
  | `INT` into `LREAL` | 0 errors |
  | `DINT` into `DWORD` | 0 errors, warning "Implicit conversion from signed Type 'DINT' to unsigned Type 'DWORD' : possible change of sign" |
  | `UDINT` into `UINT`, `LINT` into `DINT`, `WORD` into `BYTE` | error "Cannot convert type …" |
  | `300` into `SINT` | error "Cannot convert type 'INT' to type 'SINT'" |
  | `INT` into a structure | error |

- **Quotes:** XAE writes a `"` inside a value without escaping it: `<v n="Value">""Tank ő""</v>`, and a static text `say "hi"` as `"say "hi""`. The server's quoting does the same.
- A variable named like a type (`uSint`, which is `USINT` without case) gives parse errors at the line of its declaration, without a source in the build messages (an error of the probe script).

## Frames: an interface with comments (probe F1, M28, 2026-12-23)

Throwaway project made by the server: `ST_Pos`, `GVL_F1`, four pages, a TargetVisualization. The maintainer wrote the interface of `VIS_ComFace` in XAE, with `//` after `VAR_INPUT`, `//` on a line of its own, `//` after a declaration, `(* *)` after a declaration, `(* *)` over two lines, and `// position ; : END_VAR` after a `VAR_IN_OUT`; then a frame on `VIS_ComHost` with `nSpeed`, `fLevel` (`GVL_F1`), `sName := 'Tank 1'` and `stPos` (`VAR_IN_OUT`). Build 0 errors.

- XAE keeps the interface line for line, comments included, in `TextLines`.
- The frame holds no trace of the comments: the nodes of the tree (`363316305`), the copy of the reference node (`2473092364`) and the flat value members have only names, types and values.
- The server's frame (0.6.8) on `VIS_PlainHost`, from the same interface without comments that `set_visualization_interface` wrote on `VIS_PlainFace`, equals the hand-made one once the page names are swapped, except as in I3 and I7: GUIDs, ids, element name, size, the default colours, the local type name (`CaseInsensitiveHashtable_1`) and the member `1013868361 = false` of a new frame. Build 0 errors.
- 0.6.8 refuses a frame on `VIS_ComFace`: "'VAR_INPUT // inputs of the face' is not VAR_INPUT or VAR_IN_OUT" (SPEC_0_7 K5).

Seen once while the project was prepared, not again: right after `save_project` and a `git commit` of the project, `set_visualization_interface` got the XAE dialog "Saving project failed! The process cannot access the file '...\Plc1.plcproj' because it is being used by another process." The server reported the dialog and "outcome unknown"; XAE was stopped by its process id, the repository reset, and the same order of steps ran without the dialog. Some other process of Windows held the file for a moment; which one is not known.

## Frames: an alias of a structure as a value (probe F2, M28, 2026-12-23)

`A_Pos : ST_Pos` and `AA_Pos : A_Pos`, made with `create_dut`. Four pages with one parameter `p`: `VAR_INPUT` `ST_Pos`, `VAR_INPUT` `A_Pos`, `VAR_IN_OUT` `ST_Pos`, `VAR_IN_OUT` `A_Pos`; on each of four host pages a frame with a variable of `GVL_F2` of the exact type. Then the server changed the types of the variables and the build decided.

| Value into parameter | Build |
|---|---|
| `A_Pos` into `VAR_INPUT ST_Pos` | 0 errors, no warning |
| `ST_Pos` into `VAR_INPUT A_Pos` | 0 errors |
| `A_Pos` into `VAR_IN_OUT ST_Pos` | 0 errors |
| `AA_Pos` into `VAR_INPUT ST_Pos`, `VAR_INPUT A_Pos`, `VAR_IN_OUT ST_Pos` | 0 errors |
| `INT` into `VAR_INPUT ST_Pos` and `VAR_IN_OUT ST_Pos` (control) | 2 errors: "Cannot convert type 'INT' to type 'ST_Pos'", "Cannot convert type 'REFERENCE TO ST_Pos' to type 'INT'" |

- For the build an alias is its structure, also by `VAR_IN_OUT` and over two aliases.
- **Defect of 0.6.8 (level C):** a frame of a page with `VAR_IN_OUT p : A_Pos` cannot be made by the server, whatever the variable: the variable check follows aliases and gives `ST_Pos` as the type of the value, and the comparison of a `VAR_IN_OUT` takes the type of the parameter as written (`A_Pos`). "the VAR_IN_OUT p has the type A_Pos, 'GVL_F2.vAIO' has the type ST_Pos". So the case `VAR_IN_OUT A_Pos` was not built. The other direction (`A_Pos` into `ST_Pos`) is not refused, since both sides end at `ST_Pos`.

## Bar display and meters: the form (probe E1, M28, 2026-12-23)

Same throwaway project as F1. The maintainer put on one page a bar display (value `REAL`, scale 0 - 100, main 20, sub 5, one colour area 80 - 100 red), a meter 180° (`INT`, 0 - 3000, 500, 100, area 2500 - 3000) and a meter (`LREAL`, 0 - 150, 25, 5, area 120 - 150), saved after each. Build 0 errors. XAE did not change any value of the list. The third type is called "Meter" in XAE; its scaled arc is set by two angles, here 0 and -350.

- **Types:** `VisuFbElemBarDisplayImage` ("BarDisplayImage"), `VisuFbElemMeter180` ("Meter180"), `VisuFbElemMeter360` ("Meter360"). About 740 lines each in the file; 49 top-level members for the bar display, 63 for a meter 180°, 64 for a meter.
- **Common members** as in the other types: position, angle, colours of the normal and the alarm state, line width, text alignment, text, tooltip, `m_nIsotropicType` (`FIXED`), `m_Background.m_stBitmapID` (`Element-BarDisplayImage-Gray`, `Element-Meter-Meter180-Gray`, `Element-Meter-Meter360-Gray`), `2597686782 = false`.
- **Value variable:** member `2216112` in all three types, the variable as text (`"GVL_E1.fLevel"`). Its node path is not known yet (E2).
- **Scale** (names from CRC-32, all three types): `m_Scale.rScaleStart` `1404881523`, `m_Scale.rScaleEnd` `3837067714`, `m_Scale.rMainScale` `2867424708`, `m_Scale.rSubScale` `440407611`, all `Single`; `m_Scale.iLineWidth`, `m_Scale.dwColor`; for the meters also `m_Scale.ScaleType` (`LINES`), `m_Scale.bShowScale`, `m_Scale.bFrameInside`.
- **Meters:** `m_Arrow.ArrowType` (`THIN_3D_ARROW`), `m_Arrow.dwArrowColor`; only the meter (360) has `m_Arrow.iArrowStart` `3176031255` and `m_Arrow.iArrowEnd` `2457173913` (`Int16`, 0 and -350). `m_Labels.LabelPosition` (`INSIDE`), `m_Labels.Font`. A label text `"Zeigerinstrument"` (member `2511968087`) and a format `"%.1f"` (`1500670465`) are set by XAE; whether the label gets a text id in the GlobalTextList is open (E3).
- **Bar display:** a structured member `m_Bar` (`2233288781`) with `DiagramType` (`SCALE_BESIDE_BAR`, `SCALE_INSIDE_BAR`, `BAR_INSIDE_SCALE`, `NO_SCALE`), `BarOrientation`, `RunningDirectionHorizontal`, `RunningDirectionVertical`, `xBarOptimumSize`, with the values also as flat members (`m_Bar.BarOrientation` `VERTICAL`, ...).
- **Colour areas:** a structured member (`3368668114` in the bar display, `3915244541` in the meters) with a dynamic array `Areas` of `rBegin`, `rEnd`, `dwColor` and a counter `iAreasCount` (1). The first area is also held in flat members (`3725317929`/`2200264072` and `2197070093`/`4128618665`, `Single`, 80/100 and 2500/3000); their paths are not known yet (E2). The library of the nodes is `visuelemmeter, 3.5.13.0 (system)`.
- XAE wrote `Position.X` of the meter without `t="Int16"` (`<v n="Value">360</v>`), unlike the other two.
- 34 of the 88 distinct member ids of the page were named by CRC-32 of a guessed path; the rest needs the generator (E2).

## Bar display and meters: the map (probe E2, M28, 2026-12-23)

`codesys-mcp/dev/visu-map-gen.py`, changed in a copy outside the repositories: it opens a throwaway CODESYS project (CODESYS V3.5 SP20 Patch 5, `D:`) in which the maintainer put a bar display, a meter 180°, a meter and a table, with default values, on `VIS_Templates`, and adds a copy of each next to the seven built-in types. The script enumeration `VisualElementType` of CODESYS has no measurement elements and no table, so templates are the only way.

- **The seven built-in types** give the same entries as `visu-map.json` of 0.5, node for node and id for id.
- **New entries** (CRC-32 right): bar display 59 (`BarDisplay`), meter 180° 72 (`Meter180`), meter 73 (`Meter`), table 273 (`VisuFbElemTable`, with 106 display paths that are not unique: the columns).
- **Value:** `Value` = `m_pVariable..RealValue` (`2216112`), an expression, the same in all three types. The meters also have a second arrow (`m_SecondArrow.m_pVariable..RealValue` and others), which TwinCAT's element does not have.
- **Scale:** `Scale.Scale start`, `Scale.Scale end`, `Scale.Main scale`, `Scale.Subscale` (`m_Scale.r...`), kind "complex" in the generator (a `REAL`).
- **Meter:** `Arrow.Arrow start`, `Arrow.Arrow end` (`m_Arrow.iArrowStart`/`iArrowEnd`, the "scaled area" of the maintainer); CODESYS defaults 220 and -40.
- **Colour areas:** the array node `m_Colors.ColorAreas` (bar display) and `m_Colors.m_ColorAreasConf.ColorAreas` (meters); the flat members of TwinCAT are `<array node>.Areas.[0].rBegin`, `.rEnd`, `.dwColor`, by CRC-32, as the parameters of frames (I2). The color of the area is a flat member too (`3929625133`, `3597027722`); E1 listed only begin and end because the member list of E1 was read at the top level.
- **Library versions differ:** TwinCAT 4024.78 uses `visuelemmeter, 3.5.13.0`, CODESYS SP20 a newer one. TwinCAT's elements have members that the CODESYS tree of these types lacks (colours of the normal and the alarm state, line width, text alignment, text, tooltip); their ids are those of the other types. CODESYS has members that TwinCAT's elements lack (second arrow, the positioning of the bar display). The server writes only members that the TwinCAT element of E1 has.
- **Unnamed** in the elements of E1: `2597686782` (as in frames, set to false here) and `2511968087`, the label text `"Zeigerinstrument"` of the meters, which the newer library does not have.

## Bar display and meters: import, build, reopening (probes E3, E4, M28, 2026-12-23)

Same throwaway project as E1. A script built pages from the elements of E1 and imported them with `CreateChild` 58, as the server does: the page id and `VisualElementIdentification` new, every other GUID kept.

- A first try that gave every GUID of the file a new value (also those of the type list) was not taken: no exception, no object, an entry `VIS_E3.TcVIS` of item type 506 left in the tree, as in V3. It was removed with `DeleteChild` before any save; the file went with it.
- `VIS_E3` (all three elements, other variables, scales, colour areas and arrow angles), `VIS_E4` (bar display 0 - 95 with a main step of 20, meter 180° 0 - 1100 with a main step of 200) and a page with an unknown variable: imported, saved, built with the client. The unknown variable gives "Cannot convert type 'Unknown type: 'GVL_E3.nope'' to type 'ANY_NUM'"; without it 0 errors. After closing, reopening and a build the files are the same byte for byte: XAE keeps a scale end that is not a multiple of the main step in the file; the maintainer looked at both elements in the editor and found what was expected.
- **Pages that share the GUIDs of their generated language model.** After reopening, the build reported "Unknown type: '<page>__inp__vis'" (line 0, the `.TcVIS` as file) for some of these pages, also for `VIS_E1`, made by hand, and also in an XAE started by the maintainer; it stayed for every later build of the session, and neither an edit by hand with a save, the editor, nor `Clean` removed it. Which pages failed changed between sessions. Cause: the probe script had copied the object `GeneratedLMMDescriptions` of `VIS_E1` (54 GUIDs: `FbMethods` and the other generated parts of the page) unchanged into each copy, so five pages had the same GUIDs; XAE then makes the generated types for only some of them. Found by elimination: not the type of the value (a fresh project with meters 180° of `INT`, `REAL`, `LREAL`, `DINT`: 0 errors after three reopenings), not the element types (bar display, meter, bar display with meter 180°, made by hand in that project: 0 errors after three reopenings), not the colour areas, not the pages with frames or aliases (deleted on throwaway branches: the error stayed); `VIS_E1` alone, as it was right after it was made, builds after reopening. Proof: the copies deleted, `VIS_E3` imported again with new GUIDs in `GeneratedLMMDescriptions` (the type list kept): 0 errors in that session and after two reopenings.
- So a page built from another one needs its own GUIDs in `GeneratedLMMDescriptions`, besides its id and the ids of its elements. The server never copies a page; elements copied into a page keep the page's own language model. The trial import of `Visualizations` puts a copy with the same GUIDs into the tree for a moment and removes it before any save; no such error was seen in the smoke tests.

## Bar display and meters: references and renames (probe E5, M28, 2026-12-23)

`VIS_E3` of E3 (imported again with its own generated GUIDs), values `GVL_E3.fA` (bar display), `nB` (meter 180°), `fC` (meter); server 0.6.8.

- `find_references` finds the value of each type: `Plc1/VISUs/VIS_E3 | GenElemInst_2 (VisuFbElemBarDisplayImage "BarDisplayImage") | #2216112 | GVL_E3.fA`, and so for the meters. The member has no name, since 0.6.8 has no map of these types.
- `rename_symbol` refuses each of the three and changes nothing: "the element type VisuFbElemBarDisplayImage is not supported".
- `rename_object GVL_E3 -> GVL_Meters`: XAE changes the three values itself (`"GVL_Meters.fA"` ...); the server reports "XAE changed the visualizations: Plc1/VISUs/VIS_E3" and nothing that keeps the old name. Build 0 errors, also after reopening.
- So the value is an expression like that of a lamp: with a map of the types, `rename_symbol` can change member `2216112` as it changes the variables of the supported types.

## Table: the form (probe E6, M28, 2026-12-23)

Throwaway project of E1 - E5. `ST_Row` (`nId : INT`, `sName : STRING`, `fValue : REAL`), `GVL_Tab.aRows : ARRAY[1..nRows] OF ST_Row` with the constant `nRows := 5`. The maintainer put one table with the data array `GVL_Tab.aRows` on `VIS_T1` and one on `VIS_T2`; XAE made the three columns by itself. A column cannot be removed in the editor: on `VIS_T2` the maintainer hid `fValue` with its check box. Build 0 errors.

- Type `VisuFbElemTable`, element name "Table", 87 members on `VIS_T1`. Data array: member `72808681` (`DataArray`), the expression as text, `"GVL_Tab.aRows"`.
- Per column `k` (field order), node `Columns.Column.[k]`, under the tree member `1668544811` (`Columns`, which also holds `iColumnCount`). Named by CRC-32 of `Columns.Column.[k].<name>`: `Width` (40), `TextAlignment` ("HCENTER"), `RowCount` (5, the length of the array), `m_iArrayIndex` (k), `UseTemplate` (false), `m_sColumnVariable` (`"GVL_Tab.aRows[INDEX].nId"`). Four members per column could not be named: two more with the same expression `"GVL_Tab.aRows[INDEX].<field>"`, one with `"%s"` (the text format) and one `true` that the check box of `VIS_T2` set to `false`. So a column `k` beyond those of a fixture has no known id for these four.
- Member `3234392039` holds a copy of what XAE read from the array (`DataVariableInformation`): `DataArrayType` `"ARRAY [1..nRows] OF ST_Row"`, `ColumnCount` 3, `RowCount` 5, `FirstRowIndex` 1, `ColumnTypes` (`Int`, `String`, `Real`), `ColumnNames` (the three expressions), `Bounds` with `Identifier` `"GVL_Tab.nRows"` and `Value` 5, `ArrayType` `ArrayOfStruct`. It carries names of the array, the structure's fields and the constant of the bound: a rename has to change it too, or XAE corrects it only in its editor (E7, E8).
- The hidden column adds the member `3829854167` (`Columns.Column.[2]`, `false`). Other differences between the two pages are positions, sizes and one column width.

## Table: built from a fixture and imported (probe E7, M28, 2026-12-23)

`ST_Item` (`nCode : DINT`, `bOn : BOOL`, `fTemp : LREAL`), `GVL_Tab2.aItems : ARRAY[1..nItems] OF ST_Item`, `nItems := 4`. A script built `VIS_T7` from `VIS_T1` of E6 as the server builds a page (new page id, element id and GUIDs of `GeneratedLMMDescriptions`), with every name of the array, the structure, the fields, the bound and the column types (`DInt`, `Bool`, `LReal`) changed, and the row counts set to 4, then imported it with `CreateChild` 58.

- First try: imported and saved, but the build reported "Unknown type: '__Visu_ComplexInitialization_<page id of VIS_T1>_<element id>_72808681'", also after reopening. The table element has a list `LMGuids` with two GUIDs of its own (the complex initialization of the data array), which the copy kept: as with the shared `GeneratedLMMDescriptions` of E3, XAE then makes the generated type for one of the two pages only. In every other element seen so far (the templates of the server, frames, bar display, meters) `LMGuids` is empty (`<a n="LMGuids" et="Guid" />`), so the server has no element that shares such GUIDs today.
- With new GUIDs in `LMGuids` too: build 0 errors with the client in the session of the import and after two reopenings, the members of the element the same byte for byte after each reopening, no dialog.
- A one-time "Saving project failed! ... `Plc1.plcproj` ... being used by another process" before the first try (save right after the import, XAE 4024): the second time today, after F1. The server waits until no program has a file of the solution open before it saves (M21); some program opened the `.plcproj` between the wait and XAE's save. Not reproduced in the rerun.
- The maintainer opened `VIS_T7` in XAE: the three columns are there.

## Table: another data array (probe E8, M28, 2026-12-23)

`VIS_T7` of E7, replaced as the server replaces a page (`delete_object`, import of the changed file with the same page and element ids, save).

- Another variable of the same type (`GVL_Tab2.aItems2`): the data array, the three expressions of each column and `ColumnNames` of `DataVariableInformation` changed. Build 0 errors.
- An array of another structure (`GVL_Tab.aRows`, `ST_Row`, 5 rows): besides those, `DataArrayType`, `ColumnTypes`, `RowCount`, the `Identifier` and `Value` of the bound and `RowCount` of each column. Build 0 errors, also after reopening.
- Control: only the data array changed to an array of another structure, the rest kept. The build refuses it: "The type of array variable GVL_Tab2.aItems in the configuration of table GenElemInst_2 is different to the current declaration of the variable. Please update the array variable in the configuration of table." So the compiler checks `DataVariableInformation` against the declaration; a rename of the array, its structure or the constant of the bound that leaves it as it was is caught by the build.

## Table: the fixture with ten columns (M31, 2026-12-23)

Throwaway project of its own (`C:\Temp\m31work\t10`, client, build 0 errors before). `ST_Ten` with ten fields of the types `BOOL`, `INT`, `DINT`, `UDINT`, `WORD`, `REAL`, `LREAL`, `STRING`, `TIME`, `BYTE`; `GVL_Ten.aRows : ARRAY[1..nRows] OF ST_Ten`, `nRows := 6` (`VAR_GLOBAL CONSTANT`). The maintainer put one table on `VIS_T10` (20, 20, 1000 x 300), set the data array and saved; nothing else changed. XAE made the ten columns by itself.

- Ten members per column `k`, each id fixed by `k`: the six named in E6 and the four that E6 could not name (two copies of the expression, the format `"%s"`, a `true`). The ids of the columns 0 - 2 are those of `VIS_T1` of E6 byte for byte, so the ids belong to the column index, not to the table or the type. The fixture gives them for `k` = 0 - 9.
- The tree member `1668544811` (`Columns`) holds no node per column: only the counter of its dynamic array and `iColumnCount`, both `Int16` 10.
- `DataVariableInformation`: `DataArrayType` `"ARRAY [1..nRows] OF ST_Ten"` (the bound as written, with spaces), `ColumnCount` 10, `RowCount` 6, `FirstRowIndex` 1, `ColumnTypes` `Bool`, `Int`, `DInt`, `UDInt`, `Word`, `Real`, `LReal`, `String`, `Time`, `Byte`, `ColumnNames` the ten expressions, `Bounds` one entry `Identifier` `"GVL_Ten.nRows"` (qualified, though the declaration writes `nRows`) with `Value` 6, `ArrayType` `ArrayOfStruct`.
- `LMGuids` with two GUIDs, as in E7.
- For comparison, the hand-made table of the pilot (manual block 5c): a bound `GVL_Const.nMaxAlarms` written qualified, column types `Userdef` (an enumeration and a `STRING(80)`) and `DateAndTime`, and `ArrayType` `Invalid`. These forms were not built by a script.

## Table: the name of the element (M31, 2026-12-24)

Found by `smoke_visu.py` with the 0.7.2-dev server, confirmed on a clone of the fixture project of M31 (each step: solution closed, page file changed, opened, build with the client).

- A table built by the server from the fixture, with the name `tblRows` (or `tblTwo`, `tblNew`), on a new page or next to the maintainer's table: the build reports "At least one statement is expected" for the page, once per such table. The element is the fixture's byte for byte except name, identifier, identification, `LMGuids` and element id.
- The element id set to 0 (as in the fixture): the same error. The name set to `Table`: build 0 errors. Two tables named `Table` on one page: build 0 errors. So, as with a `Line` (M17), XAE accepts a table only with the name `Table`, and several tables may have it.
- XAE gave the maintainer's table the identifier `GenElemInst_2` and moved `UniqueIdGenerator` by 3; the server's ids (one identifier and one id per element) build without error.

## Replacing a visualization: XAE stores another content (smoke runs of 2026-12-19 and 2026-12-23)

Seen twice, not reproduced on purpose. Both times in `smoke_visu.py` inside `smoke_all.py`, never in `smoke_visu.py` alone.

- **Where:** the step that writes a wrong variable into a property of an element and then empties it again. Both times it happened at the second wrong variable on the same element (2026-12-23: `State variables.Invisible`). Each time it was 2 failed checks: the change, and the build that expects the compiler message.
- **What:** the server imports the new page, saves, and reads the saved file back. The content differed from what was written, so the server deleted the page, imported the old content, saved and compared again. That worked both times: the old content was in the project, and a copy stayed in `%LOCALAPPDATA%\twincat-mcp\backup`. Since 0.6.2 the error names the elements that differ.
- **Releases:** 0.6.2-dev (2026-12-19) and 0.7.1 as released (2026-12-23). The code that replaces a page did not change in between.
- **Not known:** the cause. A timing effect of the long XAE session in `smoke_all.py` is likely, since the step never failed alone, but this is not proven.
- **What the server does:** it does not retry. It reports the error, puts the old content back and keeps the backup. The next step may simply repeat the change.
