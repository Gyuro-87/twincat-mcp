# Live smoke test

Scripted over real MCP stdio against TwinCAT XAE. Every script makes its own throwaway project in an empty folder; nothing is activated, downloaded or logged in.

## Setup

- Windows, TwinCAT 3.1.4024 XAE, git.
- Python 3 with `mcp` and `pywin32` (`.venv` in the repo root).
- A published exe: `dotnet publish src/TwinCatMcp -c Release --self-contained -p:PublishSingleFile=true -o <folder>`.

## Run

**Before a release, run the smoke tests from a copy of the release tag, not from the work tree.** `smoke_all.py` runs the scripts that sit next to it. From the work tree, a run therefore uses the scripts of the next milestone (2026-12-23: the second run of 0.7.1 ran the table block of M31). Use a worktree of the tag and the exe built from it:

```powershell
git worktree add <temp folder>\twincat-mcp-v0.7.2 v0.7.2
.venv\Scripts\python.exe <temp folder>\twincat-mcp-v0.7.2\dev\smoke\smoke_all.py <exe of that tag> <empty folder>
git worktree remove <temp folder>\twincat-mcp-v0.7.2
```

A run of a milestone under work may use the work tree; its row then says `-dev`.

```powershell
$env:PYTHONIOENCODING = "utf-8"
.venv\Scripts\python.exe dev/smoke/smoke_all.py <twincat-mcp.exe> <empty folder>
```

**No XAE may run** for `smoke_all.py`, because the read test checks that the server starts XAE and that it ends. It runs, in this order:

1. a fixture: a new project `read/Testbed` with `FB_Pump` (method `Reset`, property `Level`, Hungarian text) and `FB_Motor` (method `Reset`), built and committed;
2. `smoke_read.py` on that fixture;
3. `smoke_write.py` in `write/`;
4. `smoke_build.py` in `build/`;
5. `smoke_library.py`, `smoke_tasks.py` and `smoke_refs.py` (0.2) in their own folders;
6. `smoke_checks.py` and `smoke_io.py` (0.3) in their own folders. The I/O test makes an EtherCAT master with three terminals offline (`create_terminals.ps1`, needs the interop package that a build of the server downloads).
7. `smoke_multi.py` (0.4): a solution with two PLC projects, the second made with `dev/load/xae.ps1`.
8. `smoke_visu.py` (0.5): create, list, read, rename and delete visualizations; the elements to read come from the unit test fixtures. One element of each type is added, changed and partly deleted; wrong variables are reported by the compiler; build with 0 errors before and after reopening. The client is added over COM (`dev/load/xae.ps1 -Action client`). Since 0.6.6 three pages with buttons between them: a change of page by target and by variable, changed and removed, the refusals, the note on a missing start visualization, a refused delete and a rename of a target. Since 0.6.7 frames with parameters: an interface written and refused, three frames with different FB instances of a `VAR_IN_OUT` and a `STRING` input, the refusals of wrong values, a changed value, `rename_symbol` in values, a refused delete, and a build before and after reopening. Since 0.6.8 a page with `WSTRING`, `STRING(80)`, `DINT`, `LREAL`, `TIME_OF_DAY`, `TIME` and a structure in one frame, its refusals, and a build before and after reopening. Since 0.7.1 a bar display, a meter 180° and a meter: added with scale, colour area and arc, the refusals (no value, a step of 0, a tap, a label), changed, checked, found, renamed by `rename_symbol`, a build before and after reopening.
9. `smoke_visurefs.py` (0.6): names in visualizations, with and without a client: find, rename a variable, a variable list and a function block, refusals with frame parameters, correction of an interface, build with 0 errors before and after reopening. With the test build of `smoke_restore.py` as a third argument, a rename over two visualizations also fails at the second one and everything must come back; `smoke_all.py` does not do that part.
10. `smoke_visucheck.py` (0.6): the variable check against the compiler, in a project with a client: expressions of every supported form, right and wrong, and a right and a wrong name in all 196 variable properties (193 before 0.7.1).
11. `smoke_visutexts.py` (0.6.2): text ids in two PLC projects over three server sessions and two XAE sessions. Pages of the first PLC project made after the second one got a visualization: unique ids, the warning, `check_visualizations`. A colliding and an empty id written into a page between the sessions: found, dry run, repair, the list complete, build 0 errors, the runtime lists complete, a new text after that.

`smoke_restore.py` (0.5.1) is not part of `smoke_all.py`, because it needs a second exe, a test build in which replacing a visualization fails (`dev/smoke/VisuFaults.cs`). Never release that build; its version ends with `-faults`.

Its number of checks depends on the machine: when another XAE runs at the start, it leaves out the 16 checks of the automatic connection to an XAE in which the project was opened by hand (4 tools, each with the status call, for the `.sln` and the `.tsproj`), because that connection would be ambiguous. 141 checks without another XAE, 125 with one.

```powershell
dotnet publish src/TwinCatMcp -c Release --self-contained -p:PublishSingleFile=true -p:VisuFaults=true --artifacts-path <temp folder> -o <faults folder>
.venv\Scripts\python.exe dev/smoke/smoke_restore.py <twincat-mcp.exe> <faults folder>\twincat-mcp.exe <empty folder>
```

Exit code 0 and `ALL PASSED` only if every check passes. The scripts can also be run alone; `smoke_write.py` and `smoke_build.py` tolerate another open XAE and leave it alone.

Release condition (`SPEC_CORE.md` M4): `smoke_all.py` passes **twice in a row**, each time in a new empty folder.

## What is checked

| Requirement (`SPEC_CORE.md` section 11) | Script |
|---|---|
| Tool list, guides as resources | read |
| Start XAE from the desktop, adopt it from a second server, leave it running when the server ends, close only an own instance | read |
| Version guard: older, pinned and newer project refused before XAE starts | read |
| Read: browse, glob, members, line ranges, ambiguous and unknown paths, paging, search | read |
| `// őrző űrlap árvíztűrő` and `// ŐRZŐ ŰRLAP ÁRVÍZTŰRŐ °µ€`: in the API and on disk, CRLF kept | read, write |
| Dialogs (`#32770` and WPF) reported within 15 s, nothing clicked, works again after closing | read |
| `--solution` and `--no-launch` | read |
| Create project; struct, enum, GVL, FB with method and property, interface | write, build |
| `expectedHash` refuses after an edit made like by the engineer | write |
| Saving: one object only; structure changes refuse while others are unsaved; a build saves everything and says so | write |
| Rename with references, delete, rollback of a failed change | write |
| Solution outside git refused | write |
| Build clean; one error per object kind at the right object, section and line | build |
| Repeated builds never lose the messages; `get_compile_messages`, scope, `stale` | build |
| Libraries: search installed and referenced, add as placeholder, refuse twice / unknown / missing version, contents, use, remove with uses | library |
| Tasks: list, cycle time against base time, unique priority, dry run, create, call order also on disk, reopen | tasks |
| `check_all_objects`: errors in an unused block and interface at the right place, each once, nothing saved, last build kept, warnings | checks |
| PLCopen: export, overwrite rules, refusals, round trip of every object kind with the same code, target folder, failed import taken back | checks |
| I/O links: what is free, refusals (direction, size, used side, ambiguous, unknown), variables, array elements, structure members and bits, exact `.tsproj` diff, build without a dialog, unlink, reopen | io |
| `find_references` outside comments and strings, scope, task calls; `rename_symbol` refusals, dry run, `expectedCount`, rename and build | refs |
| Visualizations: create, read, rename, delete; all 8 element types added, changed, deleted; refusals (stale hash, unknown path, unsaved editor, empty frame); wrong variables reported; build before and after reopening | visu |
| Replacing a visualization: XAE refuses the real import, XAE ended by process id between delete and import; backup with the committed bytes, reported once; refusal without the file for `.sln` and `.tsproj`, closed and opened by hand (that XAE still runs), and for an empty and a cut file; the same for a POU, missing also for a GVL, data type, interface, task, text list and the visualization manager, but not for the `.tmc`; build after both | restore |
| Warnings with place, `hiddenWarnings`; "up to date" keeps warnings; an undone error after a failed build; a change elsewhere is compiled | build |

## Results

| Date | Exe | Result |
|---|---|---|
| 2026-12-15 | 0.1.0 (M4), TwinCAT 3.1.4024.78 | 204 checks, ALL PASSED |
| 2026-12-15 | same, new folder | 204 checks, ALL PASSED |
| 2026-12-15 | 0.2.0 (M7), TwinCAT 3.1.4024.78 | 305 checks, ALL PASSED |
| 2026-12-15 | same, new folder | 305 checks, ALL PASSED |
| 2026-12-15 | 0.3.0 (M10), TwinCAT 3.1.4024.78 | 449 checks, ALL PASSED |
| 2026-12-15 | same, new folder | 449 checks, ALL PASSED |
| 2026-12-15 | 0.3.0 with the process image check, TwinCAT 3.1.4024.78 | 459 checks, ALL PASSED |
| 2026-12-15 | same, new folder | 459 checks, ALL PASSED |
| 2026-12-15 | 0.3.1, TwinCAT 3.1.4024.78 | 459 checks, ALL PASSED |
| 2026-12-15 | same, new folder | 459 checks, ALL PASSED |
| 2026-12-15 | 0.3.2, TwinCAT 3.1.4024.78 | 535 checks, ALL PASSED |
| 2026-12-15 | 0.4.0, TwinCAT 3.1.4024.78 | 543 checks, ALL PASSED |
| 2026-12-15 | same, new folder | 543 checks, ALL PASSED |
| 2026-12-15 | 0.5.0, TwinCAT 3.1.4024.78 | 651 checks, ALL PASSED |
| 2026-12-15 | same, new folder | 651 checks, ALL PASSED |
| 2026-12-15 | 0.5.0 with the line width fix | 653 checks, ALL PASSED |
| 2026-12-15 | same, new folder | 1 failed: the new fixture project was saved with a pinned TwinCAT version, probably by a stray click in the XAE window; the server never writes that setting |
| 2026-12-16 | same, new folder | 653 checks, ALL PASSED |
| 2026-12-16 | same, new folder | 653 checks, ALL PASSED |
| 2026-12-16 | 0.5.1 (M19), `smoke_restore.py` | 85 checks, ALL PASSED |
| 2026-12-16 | same, new folder | 85 checks, ALL PASSED |
| 2026-12-16 | 0.5.1 (M19), `smoke_all.py` | 653 checks, ALL PASSED |
| 2026-12-16 | same, new folder | 653 checks, ALL PASSED |
| 2026-12-16 | 0.5.1 (M19) with the file check, `smoke_restore.py` | 134 checks, ALL PASSED |
| 2026-12-16 | same, new folder | 134 checks, ALL PASSED |
| 2026-12-16 | 0.5.1 (M19) with the file check, `smoke_all.py` | 653 checks, ALL PASSED |
| 2026-12-16 | same, new folder | 653 checks, ALL PASSED |
| 2026-12-16 | 0.5.1 (M19) with GVL, data type and interface, `smoke_restore.py` | 139 checks, ALL PASSED |
| 2026-12-16 | same, new folder | 139 checks, ALL PASSED |
| 2026-12-16 | same, `smoke_all.py` | failed from `smoke_tasks.py` on: XAE showed "Initialize PLC failed !" in `create_project` (`PROBES.md`, M19) |
| 2026-12-16 | same, new folder, repeated | 653 checks, ALL PASSED |
| 2026-12-16 | same, new folder | 653 checks, ALL PASSED |
| 2026-12-16 | 0.5.1, all object files checked, `smoke_restore.py` | 141 checks, ALL PASSED |
| 2026-12-16 | same, new folder | stopped: XAE showed "Closing project failed!" when the script closed a damaged project (`PROBES.md`, M19); the script now ends that XAE by process id |
| 2026-12-16 | same, new folder, changed script | 141 checks, ALL PASSED |
| 2026-12-16 | 0.5.1, all object files checked, `smoke_all.py` | 653 checks, ALL PASSED |
| 2026-12-16 | same, new folder | 653 checks, ALL PASSED |
| 2026-12-16 | 0.6.0-dev (M20), `smoke_restore.py` | 141 checks, ALL PASSED |
| 2026-12-16 | 0.6.0-dev (M20), `smoke_visurefs.py` with the test build | 103 checks, ALL PASSED |
| 2026-12-16 | same, new folder | 103 checks, ALL PASSED |
| 2026-12-16 | 0.6.0-dev (M20), `smoke_all.py` | 747 checks, ALL PASSED |
| 2026-12-16 | same, new folder | 28 FAILED in `smoke_tasks.py` and `smoke_refs.py`: the XAE of `shutdown_xae` had not ended yet when the project was opened again; both scripts with that sequence then waited for the end |
| 2026-12-16 | same, new folder, changed scripts | 747 checks, ALL PASSED |
| 2026-12-16 | 0.6.0-dev with the wait in `shutdown_xae`, `smoke_tasks.py` three times, `smoke_multi.py` once | 51 checks each and 66 checks, ALL PASSED; the call takes 2 to 5 s |
| 2026-12-16 | 0.6.0, `smoke_visucheck.py` | 1 of 80 FAILED: the script also counted errors of visualizations shown earlier; corrected, then 80 checks, ALL PASSED |
| 2026-12-16 | 0.6.0, `smoke_all.py` | stopped in `smoke_read.py`: XAE reported the project as unsaved after reading only, files on the disk unchanged. Cause not proven; someone was at the PC and may have clicked in XAE. Not seen again in 6 later runs of the script |
| 2026-12-17 | same, new folder | stopped in `smoke_visu.py`: "Save File As", because another program had the text list open (`PROBES.md`, M21); changes now wait for open files |
| 2026-12-17 | 0.6.0 with that wait, `smoke_all.py` | 831 checks, ALL PASSED |
| 2026-12-17 | same, new folder | 831 checks, ALL PASSED |
| 2026-12-17 | same, `smoke_restore.py` and `smoke_visurefs.py` with the test build | 141 and 103 checks, ALL PASSED |
| 2026-12-17 | same, `smoke_read.py` four times | ALL PASSED |
| 2026-12-17 | 0.6.1-dev (lexer fix), `smoke_refs.py` | 28 checks, ALL PASSED |
| 2026-12-17 | 0.6.1-dev with the rename_object check, `smoke_refs.py` extended by the rename cases | 3 runs stopped by names in the new test code that are keywords (`nE`, `sT`); then 43 checks, ALL PASSED; with array bounds 43 checks, ALL PASSED |
| 2026-12-17 | 0.6.1-dev with `save_project` only for marked items, `smoke_all.py` twice, `smoke_restore.py`, `smoke_visurefs.py` | 8 FAILED in `smoke_write.py` in both runs and 3 in `smoke_restore.py`: the `.tsproj` kept the `TmcHash` of the build unsaved; that change was taken back (`PROBES.md`, pilot A); `smoke_visurefs.py` 103 checks, ALL PASSED |
| 2026-12-17 | 0.6.1-dev, final save, `smoke_all.py` | 846 checks, ALL PASSED |
| 2026-12-17 | same, new folder | stopped in `smoke_write.py`: the script's own COM call, made while XAE was busy after a build, came back as a missing attribute and was not repeated; the script now repeats it |
| 2026-12-17 | same, `smoke_restore.py` and `smoke_visurefs.py` with the test build | 125 and 103 checks, ALL PASSED |
| 2026-12-17 | same, `smoke_all.py` twice | first run stopped in `smoke_multi.py`: XAE "Assertion Failed ... DivideByZeroException" at the build after reopening (`PROBES.md`); the second did not start, because that XAE was still open |
| 2026-12-17 | same, `smoke_all.py` twice | 846 checks, ALL PASSED; then the same XAE assertion in `smoke_multi.py` |
| 2026-12-18 | `smoke_multi.py` alone, 0.6.0 and 0.6.1-dev alternately, four times each | the assertion once with 0.6.0, never with 0.6.1-dev; all other runs ALL PASSED |
| 2026-12-19 | 0.6.2-dev, `smoke_visutexts.py` | 50 checks, ALL PASSED; XAE left the texts of the first PLC project out of its list as in `PROBES.md` T1, the repair after reopening took them in |
| 2026-12-19 | 0.6.2-dev, `smoke_all.py` | 2 of 896 FAILED in `smoke_visu.py`: at the second wrong variable on one element, XAE stored another content than was written; the server put the old content back. Not seen before; `smoke_visu.py` alone then 109 checks, ALL PASSED. The error now names the elements that differ |
| 2026-12-19 | 0.6.2 with that message, `smoke_all.py` twice | 897 checks each, ALL PASSED |
| 2026-12-19 | 0.6.2, `smoke_restore.py` with the test build, no other XAE | 141 checks, ALL PASSED. The 125 checks of 2026-12-17 (0.6.1-dev) came from an XAE of the pilot that was open: the script then leaves out 16 checks on purpose; the PASS lines of both runs differ only there |
| 2026-12-19 | 0.6.3-dev (review of 0.6.2), `smoke_visutexts.py` | 50 checks, ALL PASSED |
| 2026-12-19 | 0.6.3-dev with tooltips and IEC escapes, `smoke_visutexts.py`; the hand-made probe page checked and built | 50 checks, ALL PASSED; the probe page clean, build 0 errors, no warning |
| 2026-12-21 | 0.6.3, `smoke_all.py` twice (pilot B3, step 0.2) | first run 897 checks, ALL PASSED; the second stopped: XAE crashed in `smoke_io.py` during `set_pou_code` (.NET FailFast in `IVsQueryEditQuerySave2.QueryEditFiles`, access violation in `VCRUNTIME140_CLR0400.dll`; the server reported "XAE is no longer running"), then in `smoke_visutexts.py` `create_project` timed out after 360 s with a new XAE that did not answer, and the script waited for hours (no overall time limit) |
| 2026-12-21 | same, `smoke_io.py` three times, `smoke_visutexts.py` once | 83 checks each and 50 checks, ALL PASSED; neither fault came back |
| 2026-12-21 | same, `smoke_all.py` twice | 897 checks each, ALL PASSED |
| 2026-12-22 | 0.6.4-dev (pilot B3 fixes), `smoke_refs.py` extended by the forms of H9-1 (structure field, alias, input) and an FBD program | first run 12 FAILED by the test itself: a `STRING(GVL.n)` input of a PROGRAM did not compile, and the PLCopen file without project structure was refused with a folder; then 61 checks, ALL PASSED |
| 2026-12-22 | same, `smoke_all.py` twice, no other XAE | 915 checks each, ALL PASSED (06:46-07:40) |
| 2026-12-22 | 0.6.5-dev (H11), `smoke_visurefs.py` with a table made by the maintainer in XAE (fixture `VIS_Table`), `smoke_refs.py` | 117 and 61 checks, ALL PASSED |
| 2026-12-22 | same, `smoke_all.py` twice, no other XAE | 939 checks each, ALL PASSED (08:31-09:13) |
| 2026-12-22 | 0.6.6-dev (M23, change of page), `smoke_visu.py` | 145 checks, ALL PASSED; XAE renamed the fixed target itself, so the correction of the server did not run |
| 2026-12-22 | same, `smoke_all.py` twice | 975 checks each, ALL PASSED (11:26 - 12:10) |
| 2026-12-22 | 0.6.6-dev with the fixes from its pilot (dry runs, `shutdown_xae` after a restart), `smoke_visu.py` and `smoke_all.py` twice | 152 checks, ALL PASSED; `smoke_all.py` 4 FAILED in `smoke_read.py` in both runs: a second server that ran at the same time closed the XAE of the first; changed so that such an XAE counts only once its server has ended |
| 2026-12-22 | same, changed, `smoke_visu.py` and `smoke_all.py` twice | 152 checks and 982 checks each, ALL PASSED (13:30 - 14:16) |
| 2026-12-22 | 0.6.7-dev (M25, frames with parameters), `smoke_visu.py` | 187 checks, ALL PASSED, after three outdated expectations were changed (frame display with type, refusal of a frame without its VAR_IN_OUT, a missing commit in the script) |
| 2026-12-22 | same, `smoke_all.py` twice | 1015 checks passed each; 1 FAILED in both: `smoke_visurefs.py` still expected `rename_symbol` to refuse a frame parameter. Changed to a dry run; `smoke_visurefs.py` alone 117 checks, ALL PASSED |
| 2026-12-22 | same, maintainer's edit in XAE of the smoke frames (one moved, OK in the parameter dialog of another, saved) | XAE swapped the type names and filled the tree of the frame of the dialog, as in I3. The server read all values with agreeing places, changed two values of that frame in all three places, build 0 errors 0 warnings once the variable list that the smoke test deletes was back |
| 2026-12-22 | 0.6.7, pilot on a new branch of the pilot copy from its base tag | build 0/0 before; the server changed the `VAR_IN_OUT` of one frame to an index with a constant (two places, the tree held no value) and added a frame with an FB instance and a `STRING` input; build 0/0, no dialog; the maintainer checked both parameter dialogs in XAE without saving |
| 2026-12-22 | 0.6.8-dev (M27, more types of parameters), `smoke_visu.py` | 205 checks, ALL PASSED |
| 2026-12-22 | same, `smoke_all.py` twice | 1049 checks each, ALL PASSED (22:29 - 23:21) |
| 2026-12-23 | 0.7.0-dev (M29, fixes to frames), `smoke_visu.py` | 225 checks, ALL PASSED |
| 2026-12-23 | same, `smoke_all.py` twice | 1055 checks each, ALL PASSED (11:33 - 12:19) |
| 2026-12-23 | same, the maintainer's look at `VIS_ComFace` and `VIS_ComHost` in the project of `smoke_visu.py` | Comments and values as written. A build of that project gives 79 errors: its last step deletes `GVL_Visu` on purpose and builds no more, so its end state never builds; the pages of the look have no error |
| 2026-12-23 | 0.7.1-dev (M30, bar display and meters), `smoke_visu.py` | 245 checks, ALL PASSED (20:38 - 20:45) |
| 2026-12-23 | same, `smoke_visucheck.py` with the three new types | 83 checks, ALL PASSED; 196 variable properties, the compiler reports each wrong name |
| 2026-12-23 | same, `smoke_all.py` twice | 1078 checks each, ALL PASSED (20:48 - 21:40) |
| 2026-12-23 | same, with the guard for a missing colour area (from the pilot), `smoke_visu.py` | 245 checks, ALL PASSED (22:16 - 22:21) |
| 2026-12-23 | same, the maintainer's look at `VIS_Meters` in the project of `smoke_visu.py` | OK: the three elements with the written values |
| 2026-12-23 | 0.7.1-dev with the guard, pilot on the pilot copy (branch `b7-meters` from `alapallapot`, 22:13 - 22:15) | The two hand-made meters of the heating page read (check 12 found, 0 missing) and found by `find_references`; a colour area on them refused, git clean; scale of the first 120 -> 110 (not a multiple of the main step 20), of the second 0 - 100 with subscale 10; build 0 errors, 0 warnings before and after reopening, the page byte for byte the same after reopening, no dialog. 1 FAIL of the script, not of the server: it expected a value that `get_visualization` leaves out because it equals the default |
| 2026-12-23 | same, the maintainer's look at the heating page of the pilot | OK: the first meter 0 - 110 with main step 20 |
| 2026-12-23 | Note on the two `smoke_all.py` runs above (20:48 - 21:40) | They ran before the guard; after it only `smoke_visu.py` ran (22:16 - 22:21) |
| 2026-12-23 | 0.7.1 as released, `smoke_all.py` (23:11 - 23:36) | 1076 of 1078 PASSED. 2 FAILED in `smoke_visu.py`: at the second wrong variable on one element (State variables.Invisible) XAE stored another content than was written; the server put the old content back and kept a copy in the backup folder. The same intermittent case as on 2026-12-19, in code unchanged since 0.6.2 |
| 2026-12-23 | same, `smoke_all.py` a second time (23:36 - 00:00) | Not a clean run of 0.7.1: `smoke_all.py` takes the scripts of the work tree, which already held the table block of M31; its checks failed on 0.7.1 as expected (no `Table` type). Every other check PASSED |
| 2026-12-24 | 0.7.2-dev (M31, table), `smoke_visu.py` (00:00 - 00:10) | 271 PASSED, 8 FAILED: every build with a table of the server failed with "At least one statement is expected". Cause found on a clone of the fixture project: XAE builds a table only with the name `Table` (PROBES, "Table: the name of the element"); the server now gives every table this name and refuses another one |
| 2026-12-24 | same, with the name rule, `smoke_visu.py` (00:13 - 00:19) | 280 checks, ALL PASSED: tables with a constant and with numbers as bounds, refusals, other arrays (3 -> 10 and 10 -> 3 columns), renames of the list of the bound, the structure, the constant and a field, build 0 errors after each step and after reopening, no dialog |
| 2026-12-24 | same, pilot on the pilot copy (branch `b8-table` from `alapallapot`, 00:19 - 00:22 and a rerun of one step) | The hand-made alarm table read (check 19 found, 0 missing), its bound found as a writable place; `rename_symbol` of the bound constant and `rename_object` of its list (the case of H11, the server corrected the table) each built with 0 errors, also after reopening, no dialog; another data array on it refused (a field of an enumeration type). 2 FAILs of the script (a wrong uid, an expected text in another form), not of the server |
| 2026-12-24 | same, `smoke_all.py` twice (00:23 - 01:12) | 1105 PASSED and 7 FAILED in each run, all in the table block of `smoke_visurefs.py`, which still expected the behaviour of 0.6.5 (found as text, refusal, warning, a failing build); the server now writes these places and the build passes |
| 2026-12-24 | same, `smoke_visurefs.py` with the table block for 0.7.2 (01:13 - 01:20) | 120 checks, ALL PASSED: the hand-made table's places found as writable, `rename_symbol` of the bound constant and `rename_object` of its list (the server corrected the table), build 0 errors after each |
| 2026-12-24 | same, `smoke_all.py` twice with the final scripts | 1116 checks each, ALL PASSED (01:20 - 02:10) |
| 2026-12-24 | 0.7.3-dev, `smoke_visu.py` (07:47 - 07:54) | 286 checks, ALL PASSED, among them the new ones: two tables named `Table` on one page; a change by the name alone refused with both uids, git clean; a change by uid reached only that table, the other kept its data array |
| 2026-12-24 | 0.7.2 from a worktree of the tag `v0.7.2` (scripts and exe of the tag), `smoke_all.py` (08:57 - 09:31), preparation of the demo | 1116 checks, ALL PASSED |
| 2026-12-22 | 0.6.8-dev, pilot on a new branch of the pilot copy from its base tag | build 0/0 before; the server made a page whose interface has `WSTRING`, `STRING(GVL_Const.nTextLen)`, `LREAL`, `DINT`, `TIME_OF_DAY` and `TIME`, refused a `STRING` into the `WSTRING`, and added a frame of it with a `WSTRING(80)` variable, a string with a constant length, an `INT` into the `DINT` and `TOD#`/`T#` literals; build 0/0, no dialog; the maintainer checked it and released |
