# Changelog

## 0.7.3 - unreleased

- PROBES and README: the rare case in which XAE stores another content than was written when a visualization is replaced (2026-12-19, 2026-12-23). The server puts the old content back and keeps a backup.
- Two tables, both named `Table`, on one page: a unit test and `smoke_visu.py` check that a change by uid reaches only that table, and that the name alone is refused, naming both uids.
- SMOKE_TEST: before a release, the smoke tests run from a worktree of the release tag, not from the work tree.

## 0.7.2 - 2026-12-24

Table, section 4 of `dev/SPEC_0_7.md` (probes E6 - E8 of M28 and the maintainer's fixture of M31, `dev/PROBES.md`). Gate G14 opened.

### Added

- `Table` in `add_visu_elements`, `update_visu_elements`, `get_visualization` and `list_visu_element_types`. A new table needs `Data array` in `props`: an array `ARRAY[<number>..<number or VAR_GLOBAL CONSTANT>] OF <structure>` with 1 to 10 fields of the types `BOOL`, `INT`, `DINT`, `UDINT`, `WORD`, `REAL`, `LREAL`, `STRING`, `TIME`, `BYTE`. The server writes one column per field and the copy of the array type that the build checks; any other array or field type is refused with the reason. A new table gets GUIDs of its own for its initialization. Its name is always `Table`: the build fails for a table with another name, so the server refuses one, as for a `Line`.
- `update_visu_elements` changes the data array of a table: the columns that stay keep their width and alignment, missing ones are added, extra ones deleted. The same array gives the file that XAE writes, byte for byte. A table with a hidden column or another setting that the server does not know is refused.
- The variable check reads the columns of a table (`[INDEX]`).

### Changed

- The data array of a table, the expressions of its columns and the names in the copy of its array type (array type, column names, identifier of the bound) are writable places: `rename_symbol` changes them and `find_references` lists them as such (0.6.5 refused the rename and found them as text). After `rename_object`, the server corrects what XAE leaves in them, for example the list of the constant of a bound (PROBES H11); 0.6.5 warned. A table of a type unknown to the server is handled as before.

## 0.7.1 - 2026-12-23

Bar display and meters, section 3 of `dev/SPEC_0_7.md` (probes E1 - E5 of M28, `dev/PROBES.md`). Gates G12 and G13 opened.

### Added

- `BarDisplay`, `Meter180` and `Meter` (360°) in `add_visu_elements`, `update_visu_elements`, `get_visualization` and `list_visu_element_types`. Writable: position, `Value` (a variable, needed for a new element and never removed), `Scale.Scale start`, `Scale.Scale end`, `Scale.Main scale`, `Scale.Subscale`, the first colour area (begin, end, colour; only on an element that has one, as every new element has) and, for a `Meter`, `Arrow.Arrow start` and `Arrow.Arrow end`. Every other property is read-only. New elements come from the elements of probe E1, made in XAE 4024.78; their properties come from the CODESYS map without the members that the TwinCAT library 3.5.13.0 lacks (second arrow, positioning of the bar display).
- A scale end that is not a multiple of the main step is written as given (probe E4). A main step or subscale of 0 or less is refused.
- The value of these elements is found by `find_references`, checked as a variable and changed by `rename_symbol` (0.7.0 refused the rename).

## 0.7.0 - 2026-12-23

Fixes to frames, section 2 of `dev/SPEC_0_7.md` (probes F1 and F2 of M28, `dev/PROBES.md`).

### Fixed

- A page whose interface has comments written in XAE (`//`, `(* *)`, `/* */`) can be shown in a frame and its frames changed: the server takes the comments out before it reads the interface (0.6.8 refused it as "not of the form"). The interface itself is not changed. `set_visualization_interface` still refuses comments, initial values and pragmas in what it is given.
- An alias of a structure is followed on the side of the parameter too: a `VAR_IN_OUT p : A_Pos` takes a variable of the structure or of another alias of it (0.6.8 refused it), and a number into a `VAR_INPUT` of such an alias is refused as for the structure. The refusal names the alias and its type. The frame keeps the type as the interface writes it.
- A frame that lacks a place of a parameter value (the copy of the reference node, or a node in its tree) gives a clear error that names the frame and the parameter, changes nothing and asks to press OK in the parameter dialog in XAE and save (0.6.8 ended with an internal exception).

## 0.6.8 - 2026-12-22

More types of frame parameters, section 8.4 of `dev/SPEC_0_6.md` (probes I7 and I8, `dev/PROBES.md`).

### Added

- A frame passes a `VAR_INPUT` of the types `WSTRING`, `STRING(n)` (also with a constant), `SINT`, `USINT`, `UINT`, `DINT`, `UDINT`, `LINT`, `ULINT`, `BYTE`, `WORD`, `DWORD`, `LWORD`, `LREAL`, `TIME`, `LTIME`, `DATE`, `TOD`, `DT`, and a structure or alias of the PLC project, in the form XAE writes (`TOD` and `DT` with their long names in the frame). The nodes equal those of frames made by hand. Not verified at runtime.
- `set_visualization_interface` takes `STRING(n)` and `WSTRING(n)`, refuses a parameter named like a type, and notes a type that a frame cannot pass.

### Changed

- Values of frame parameters are compared as the build of probe I8 compares them: `STRING` and `WSTRING` into each other, a number into a time or date, an integer into one of fewer bits, a number into a structure and a single-quoted literal into a `WSTRING` are refused; `STRING(n)` into another length or an alias, and other pairs are left to the build (0.6.7 refused every mismatch of a family, also a `STRING(80)` into an alias).
- The note on letters outside ASCII comes only for a `STRING` parameter.

## 0.6.7 - 2026-12-22

Frames with parameters, section 8 of `dev/SPEC_0_6.md` (probes I1 - I6 of M24, `dev/PROBES.md`). Gates G8 and G9 opened, G11 stayed closed.

### Added

- `add_visu_elements` makes a frame that passes values to the interface of the visualization it shows (`parameters`). The frame has the form XAE saves: the parameter nodes in the tree, the node of the reference with the values, a member per assigned parameter, and IsStatic set. Its parameter parts equal those of a frame made by hand in XAE 4024.78. Not verified at runtime.
- `update_visu_elements` changes a value with `References.<visualization>.<parameter>`, in every place where the frame holds it; `null` removes the value of a `VAR_INPUT`.
- Values are checked as XAE checks them at the build: a `VAR_IN_OUT` needs a variable (also with a variable index) of the same type, and cannot stay empty; a `VAR_INPUT` takes any expression, and one without a value gets a warning. A STRING literal with letters outside ASCII gets a note to use a WSTRING.
- `set_visualization_interface` (new tool) replaces the interface of a visualization that no frame shows.
- `get_visualization` shows type, kind and value of each frame parameter, and says when the places of a value disagree.
- `rename_symbol` and `find_references` reach the values of frame parameters, also inside an index or an expression.
- `delete_object` refuses a visualization that a frame shows with parameters, and names the frames.

### Changed

- A VAR_INPUT of a type that was not probed (`WSTRING`, `DINT`, `LREAL`, a structure) is refused for a new frame; until 0.6.6 every frame on a visualization with parameters was refused.

## 0.6.6 - 2026-12-22

Change of page by a button, sections 7.2 and 7.3 of `dev/SPEC_0_6.md` (probes N1 - N4 of M22, `dev/PROBES.md`). Gate G6 opened, G7 stayed closed. Frames with parameters follow in 0.6.7.

### Added

- `add_visu_elements` and `update_visu_elements` take `actions`: one change of page on `OnMouseClick`, to a fixed visualization or to the name in a STRING variable (`visualizationExpression`). `update_visu_elements` can change it or remove it (`[]`). The form is the one XAE 4024.78 writes; on the last element of a page a build in a fresh XAE gives the same code as an action set by hand. Not verified at runtime.
- The server checks the target itself, because XAE only warns at the build: a fixed target must be a visualization of the same PLC project without parameters (its exact name is written, case ignored), an expression must be a STRING variable that the server can resolve.
- An element with any other kind of action, or with several actions, is refused and keeps its actions byte for byte.
- `get_visualization` shows every action: change of page, ST code, and other kinds with their values. Before, it only said that there were input actions.
- `rename_object` of a visualization: XAE renames fixed targets itself; the server corrects one that XAE left. Elements whose target comes from a variable get a WARNING at the top, since at runtime they look for the name the variable gives.
- `delete_object` refuses a visualization that is the target of a change of page, and names the elements.
- `find_references` lists targets and expressions of a change of page; `rename_symbol` renames a variable in such an expression and refuses a target.
- `delete_object` has `dryRun`: it says whether the object would be deleted, or why not, and where its name is used.
- The dry run of `rename_object` names the fixed targets of a visualization, and still lists what it knows when the rename would be refused (a visualization shown in frames).
- `shutdown_xae` also closes an XAE that an earlier instance of the server started, for example before the client reconnected, once that instance has ended. A second server that runs at the same time still never closes it. The server keeps the process ids with the start times in `%LOCALAPPDATA%\twincat-mcp\launched.txt`.
- `create_visualization` and `compile_project` say when a client has no start visualization, with the way in XAE. The server does not set it: it is stored only in the file of the visualization manager, which no interface of XAE changes.

## 0.6.5 - 2026-12-22

Fix from pilot B3, section 6 of `dev/SPEC_0_6.md` (H11). The page changes move to 0.6.6, frames with parameters to 0.6.7.

### Fixed

- `rename_object` of a variable list reported success while the build failed: the configuration of a table on a page kept the old name in its data array type and in an array bound. XAE does not rename these places and the server did not search them. Now `find_references`, `rename_symbol` and `rename_object` also search every other value of an element of the saved page as text, read only; static texts, tooltips and other texts for the operator are not searched. Such a place is named with page, element and property, as a text match in the saved file.
  - `find_references` lists these places separately.
  - `rename_symbol` refuses before changing anything, and suggests a rename by hand in XAE or a scope without these pages.
  - `rename_object` starts its reply with a WARNING when the old name is still there after the rename, and says what to do by hand in XAE. The server never changes these places.

### Added

- `rename_object` has `dryRun`: it changes nothing and lists the uses in visualizations and the places that will keep the old name.

## 0.6.4 - 2026-12-22

Fixes from pilot B3, section 5 of `dev/SPEC_0_6.md`. The page changes move to 0.6.5, frames with parameters to 0.6.6.

### Fixed

- `rename_object` of a variable list reported success while the build failed with 67 errors: 39 places read `New.New.x`. Probe H9-1 showed that XAE makes the doubled name itself, on some projects and only when the new name starts with the old one (`dev/PROBES.md`). After the save of everything the server now corrects `New.New.` to `New.`, unless the renamed object has a member of its own new name; then the doubled form can be valid and is only reported. The old name in bounds of subrange types and array bounds, which XAE leaves (pilot H4), is still corrected. Then the server saves, reads the code again and puts at the top of the reply a warning for any old or doubled name left, and for a corrected object that changed again after the save.
- A range before a doubled name (`ARRAY[1..New.New.x]`) is not taken for a member access.

### Changed

- `find_references`, `rename_symbol` and `rename_object` read the saved file of each graphical object (FBD, LD, SFC, CFC) as text, read only, and name the objects in which the name occurs, with the number of places. It is a text match in the saved file: it can also be a comment or the title of a network. Objects with unsaved changes, or whose file cannot be read, are listed as not searched. `rename_symbol` refuses before changing anything when the name is in a graphical body, and suggests a scope without those objects or a rename by hand in XAE. `rename_object` puts such places in the warning at the top.
- An unexpected error (not an error of XAE) gives its type, message and the place in the server; the full stack, the time, the version, the tool and its arguments without code go to `%LOCALAPPDATA%\twincat-mcp\logs\errors.log`, which keeps its last 1 MB. Before, the stack went only to the stderr of the client.

## 0.6.3 - 2026-12-19

Fixes from the review of 0.6.2. The page changes of `dev/SPEC_0_6.md` move to 0.6.4, frames with parameters to 0.6.5.

### Fixed

- The check of text ids after a change of a visualization, after a repair and after `compile_project` runs when the change or build is done. A file it cannot read or understand made the successful call an error; now the reply gets a note.
- The ids of a PLC project counted every `.TcVIS` and `.TcGTLO` in its folder, also copies that the project does not list. Now only the files of the `.plcproj` count, and a file that cannot be read is named.
- Tooltips have text ids of their own, which XAE takes into the same GlobalTextList. They were not counted: a new text could get the id of a tooltip. They are now counted as used, and `check_visualizations` checks and repairs them.
- `compile_project` and `check_visualizations` reported a label of several lines as missing from the runtime text list, which writes a line break as `$R$N`. The escapes are now read.
- The replies, the README and the workflow guide said that a build checks only the visualizations that a client shows. In the pilot it compiled pages that nothing showed; they now say to expect that (`dev/PROBES.md`).

## 0.6.2 - 2026-12-19

Section 4 of `dev/SPEC_0_6.md` (M26): text ids of visualizations. Found in pilot B2; the server reported success and the build 0 errors, while the texts could be wrong at runtime. Pages move to 0.6.3, frames with parameters to 0.6.4.

### Added

- `check_visualizations`: compares the static texts of the visualizations of a PLC project with its GlobalTextList and with the runtime text list of the last build. It names ids with different texts, texts missing from the list or without an id, and texts that the list holds twice. With `repair` (and `dryRun`) it gives colliding texts free ids and imports again each page with a wrong id or a text missing from the list, then checks again. It never runs a command of the text list editor of XAE: "Check" opens a dialog and "Update" empties ids (`PROBES.md`, T2).
- `add_visu_elements` and `update_visu_elements` read the GlobalTextList after the save. A reply that starts with "Warning:" names the texts that XAE did not take into the list, with the step that helps: close and open the solution, then `check_visualizations` with `repair`.
- `compile_project` compares the runtime text list with the texts of the visualizations of each PLC project with a client and names the missing ones in its notes. The build result stays as XAE gives it.

### Changed

- When XAE stores another content of a visualization than the server wrote, the error names the elements and properties that differ. Seen once in a smoke run, not explained yet.

### Fixed

- A new text got the lowest id that was not in the GlobalTextList. In one XAE session, XAE takes the texts of an import into the list only for the PLC project whose visualization manager was added last (`PROBES.md`, T1). In a project with two PLC projects every page of the other one numbered its texts from 1, so the ids collided between pages and the runtime list held almost none of them. A new text now gets the id of the same text in the list or on any page of the PLC project, otherwise the lowest number that neither the list nor any page uses.

## 0.6.1 - 2026-12-18

Fixes found in pilot A on an open-source library project. The page changes of `dev/SPEC_0_6.md` move to 0.6.2, frames with parameters to 0.6.3.

- `find_references`, `rename_symbol` and the search in visualizations missed a name right after a range, as in `ARRAY[1..GVL_Par.nMax]` or `UINT(0..GVL_Par.nMax)`: the number before it swallowed it. Found in the pilot on an open-source library project (38 of 61 places).
- `rename_object` looks for the old name in the code of the PLC project after XAE has renamed. XAE leaves it in bounds of subrange types and in array bounds that are expressions; the server corrects these. Anything else is listed at the start of the reply as a warning, and graphical bodies that were not searched are named. Found in the pilot: renaming a parameter list left 38 places and the build failed while the reply said it was done.
- Every change tool notes when `TcVersion` or `TcVersionFixed` of a `.tsproj` changed during the call. `save_project` saves the TwinCAT projects also when XAE marks nothing as unsaved, and so writes the version of a project opened with `acceptVersionChange`, sometimes with `TcVersionFixed="true"`, where Save All in XAE writes nothing. Its reply now says so instead of "Nothing was unsaved".
- The workflow guide no longer says that the tools do not check variables of visualizations: since 0.6.0 they do, and a missing one is a warning.

## 0.6.0 - 2026-12-17

Second part of `dev/SPEC_0_6.md` (M20, M21): renames and references include visualizations, and their variables are checked without a client.

### Added

- `find_references` also lists the places in visualizations, with element, property and expression.
- `rename_symbol` also changes visualizations, together with the code as one change. If one place cannot be changed, nothing is. If a step fails, code and visualizations are put back.
- `rename_object` lists the visualizations that XAE has changed and the places that keep the old name, and corrects the interface of a visualization where XAE leaves the old type (project without a client).
- Variable check: `get_visualization` with `check`, `add_visu_elements`, `update_visu_elements`, `rename_symbol` and `rename_object` say which variables of a visualization are found, missing (with similar names) or not checked. Compared with the compiler for all 193 variable properties.
- A change waits up to 5 s when another program (backup, indexing, git) has a file of the solution open, and refuses with the name of the file after that. Before, XAE opened "Save File As" or ended in the middle of the change.
- The refusal of a damaged project recognizes a rename that was cut off and gives the command that gives the file its old name back, if no other file uses the new name.

### Changed

- `rename_object` is refused if XAE would drop the parameters of frames: the type is in the interface of a visualization that a frame shows, and the project has a client.
- `delete_object` lists the places in visualizations with element and property.
- The refusal of a damaged project offers git next to a backup, and says that the backup can be older than the last commit.

### Fixed

- `shutdown_xae` returned before XAE had ended, so `open_project` right after it could fail with "is running but does not answer". It now waits for the end, at most 15 s, and says so if XAE is still running.
- The files were not checked again when the same solution was closed and opened again in the connected XAE (0.5.1).
- The variable of `Font variables.Size` was shown as "not shown" after XAE had saved the visualization itself. It is now read, and keeps its form and unit when it is written.

## 0.5.1 - 2026-12-16

First part of `dev/SPEC_0_6.md` (M19): a visualization cannot get lost any more while it is replaced.

### Fixed

- If XAE ended between deleting and importing a visualization, or if an import failed, uncommitted content was lost (0.5.0). The old file is now kept in `%LOCALAPPDATA%\twincat-mcp\backup` until the new content is saved, read back and compared. After a failure it stays there and the error names it.
- An error while saving or reading back left the visualization without the old content. Now every failure after the delete puts it back.
- XAE crashes when it reads a project that lists a missing, empty or cut object file (visualization, POU, GVL, data type, interface, task, text list, visualization manager), for example after XAE ended in the middle of a change or after a failed git merge. The server now checks the files before it starts XAE or connects to one, refuses, and names every such file, for a visualization with its backup and the command that copies it back. An XAE that the user has opened with such a project keeps running.

### Added

- The next change tool on the same solution reports a backup that was left behind, once. The server never restores or deletes it by itself.
- Live test of both cases (`dev/smoke/smoke_restore.py`) with a test build; the released exe has no switch for it.

## 0.5.0 - 2026-12-16

PLC visualizations (`dev/SPEC_0_5.md`). Verified on TwinCAT 3.1.4024.78.

### Added

- `list_visualizations`, `get_visualization`, `list_visu_element_types` and `create_visualization`.
- `add_visu_elements`, `update_visu_elements` and `delete_visu_elements` for `Rectangle`, `RoundedRectangle`, `Ellipse`, `Line`, `Button`, `TextField`, `Lamp` and `Frame`, with `dryRun` and `expectedHash`.
- A section about visualizations in `twincat://guide/workflow`.

### Changed

- `rename_object` and `delete_object` accept visualizations. Renaming is refused while a frame shows the visualization, because XAE would drop the parameters of the frame.
- `delete_object` also lists the visualizations that mention the deleted object.

## 0.4.0 - 2026-12-15

Second part of `dev/SPEC_0_4.md` (M13, M14).

### Changed

- `link_io` and `list_io_links` with `unlinked` are faster in large projects. With 400 terminals: a link check 3 s -> 1 s, with the full path of the channel 0.1 s; the free channels of one terminal 8 s -> 2 s; everything 12 s -> 7 s.
- `list_io_links` with `unlinked`: the name of a device or terminal as `filter` lists only its channels.

### Added

- `side` (`plc` or `io`) for `list_io_links` with `unlinked`.
- `import_plcopen` warns in a dry run when a file has more than 100 POUs: XAE needs time with the square of their number, so several smaller files are much faster.

## 0.3.2 - 2026-12-15

First part of `dev/SPEC_0_4.md` (M11, M12), released early because of the first fix.

### Fixed

- `configure_task` with a new cycle time left the old one in the task file of the PLC project (0.2.0 to 0.3.1). All was well until the solution was opened again: then the PLC task had no system task and the build failed with "No Task below System->Tasks exists with Priority ... and CycleTime ...". To repair such a project: set the system task back to the cycle time in the `.TcTTO` file, reopen the solution, then set the new time with this version.
- `list_tasks` and `configure_task` in a solution with several PLC projects: a PLC task is matched with its system task by the link in XAE, not by name. Before, programs were shown in the wrong task, and adding a call could make XAE create another system task.
- `compile_project` with several PLC projects: errors and warnings are no longer counted twice, and the warnings of a PLC project that did not have to be compiled are repeated on their own.

### Added

- `list_tasks` reports PLC tasks without a system task.
- `maxErrors` (default 50) for `compile_project`, `check_all_objects` and `get_compile_messages`; `hiddenErrors` says how many were left out.
- Live test with two PLC projects (`dev/smoke/smoke_multi.py`) and a load test (`dev/load`).

## 0.3.1 - 2026-12-15

### Added

- `import_plcopen` warns, also in a dry run, when XAE will drop the attributes of a variable list. Found with files from CODESYS (`dev/PROBES.md`).

## 0.3.0 - 2026-12-15

Scope and probes: `dev/SPEC_0_3.md`.

### Added

- M9: `check_all_objects`: compiles unused objects and interfaces that a build skips, without saving. `export_plcopen` and `import_plcopen`: PLCopen XML with a target folder, all or nothing. Live test in `dev/smoke/smoke_checks.py`.
- M10: `list_io_links`, `link_io`, `unlink_io`. The server checks direction, size and existing links, because XAE accepts wrong ones and then blocks the next build with a dialog. Live test in `dev/smoke/smoke_io.py`.
- `link_io` and `list_io_links` with `unlinked` report variables that the code declares but the process image lacks, with the remedy: XAE leaves a new, unused GVL out of it even after a successful build.

### Not included

- Static analysis and the members of library blocks: the Automation Interface of 4024.78 gives no result for either (`dev/SPEC_0_3.md`, C2 and L6).

## 0.2.0 - 2026-12-15

Scope and probes: `dev/SPEC_0_2.md`.

### Added

- M5: `search_libraries`, `get_library_info`, `add_library`, `remove_library`. Library contents through `ProduceLibrarySignatures`; references are added as placeholders with the namespace the XAE dialog writes; removal lists code that still uses the library's names. Live test in `dev/smoke/smoke_library.py`.
- M6: `list_tasks`, `configure_task`: cycle time (checked against the base time), priority (unique), new tasks, program calls in order. Live test in `dev/smoke/smoke_tasks.py`.
- M7: `find_references` and `rename_symbol` on an ST lexer that skips comments, strings, pragmas and literals; dry run by default. Live test in `dev/smoke/smoke_refs.py`. Guides and docs updated; `smoke_all.py` runs all seven live tests.

## 0.1.0 - 2026-12-15

Scope and milestones: `dev/SPEC_CORE.md`.

### Fixed

- A compiler message whose quoted code ends with a line end (`'(n = 1);` + `' is no valid statement`) was cut after the first line.
- After a failed build and an undone change, XAE reports "up to date": the warnings of the last successful build are now repeated instead of a note. The build message field `rawLine` is now `xaeLine`, the number in the XAE error list.

### Added

- M4: guides as MCP resources `twincat://guide/workflow` and `twincat://guide/st-dialect` (ST facts checked by compiling on 4024.78). `README.md`, `ARCHITECTURE.md`, `CLAUDE.md` for the project, `dev/SMOKE_TEST.md` and `dev/smoke/smoke_all.py`, which runs every live test on fresh projects.
- M3: `compile_project` and `get_compile_messages`: errors and warnings with object, section, line and source line. The last result is kept and marked `stale` after a change. Live test in `dev/smoke/smoke_build.py`.
- M2: 14 tools that change projects: `create_project`, `save_project`, `replace_in_pou`, `set_pou_code`, `create_or_replace_pou`, `create_pou`, `create_method`, `create_property`, `create_action`, `create_dut`, `create_gvl`, `create_folder`, `rename_object`, `delete_object`. Every change needs a git work tree (or `--allow-no-git`) and is refused while XAE is logged in. Written text is read back. Live test in `dev/smoke/smoke_write.py`.
- M1: session, dialog detection and 11 read-only or session tools: `launch_xae`, `shutdown_xae`, `get_xae_status`, `open_project`, `close_project`, `get_project_info`, `list_project_libraries`, `browse_project`, `get_pou_code`, `get_all_pou_code`, `search_code`. Version guard when opening. Probe results in `dev/PROBES.md`, live test in `dev/smoke/smoke_read.py`.
- M0: project skeleton, command line, `--detect`, CI.
