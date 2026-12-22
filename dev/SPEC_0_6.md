# SPEC 0.6 - visualizations that can be trusted and used for several pages

Status: **approved** 2026-12-16; M19 (0.5.1), M20 and M21 (0.6.0) and the pilot A fixes (0.6.1) are done. Section 4 (0.6.2, text ids, M26) was added after pilot B2 on 2026-12-18 and was **approved** the same day; its probes ran on 2026-12-19, G10 failed and 4.2 follows the results (approved the same day); it moved pages to 0.6.3 and frames to 0.6.4. The review of 0.6.2 gave fixes, released as 0.6.3 (maintainer, 2026-12-19); pages move to 0.6.4, frames to 0.6.5. Section 5 (0.6.4, fixes from pilot B3) was added on 2026-12-21 and **approved** the same day with three additions; after probe H9-1 rules 1, 2 and 4 of 5.1 were changed (approved 2026-12-22); 0.6.4 was implemented, tested and released on 2026-12-22. The repeat of 3.9 with 0.6.4 found H11; section 6 (0.6.5) was added on 2026-12-22 from the maintainer's points and four additions and **approved** the same day; 0.6.5 was implemented and tested on 2026-12-22; pages move to 0.6.6, frames to 0.6.7. M22 ran on 2026-12-22: G6 opens, G7 stays closed (7.2, 7.3, approved with five additions the same day). 0.6.6 was released on 2026-12-22 with the fixes from its pilot (7.3, 10 - 12). Section 8 (0.6.7) was rewritten on 2026-12-22 from what is known, before M24, and **approved** the same day with eight additions (G11 closed, I6, `VAR_IN_OUT` only by variable, several references read only, `delete_object`, bytes after an edit by hand, I1 before the rules, all or nothing). M24 ran on 2026-12-22 (`dev/PROBES.md`, I1 - I6): G8 and G9 open, G11 stays closed; 8.3 was completed from the results and **approved** the same day with five additions and four more of the maintainer (missing types, values that disagree, non-ASCII literals, what XAE accepts). M25 was implemented and tested on 2026-12-22 (unit tests, `smoke_visu.py`, `smoke_all.py` twice, the maintainer's edit of a smoke frame in XAE) and passed its pilot on a new branch from the base: one changed value, one new frame with an FB instance, build 0/0, checked by the maintainer in XAE. M22 to M25 are decided after the pilot. Base: 0.5.0 (`f267952`), TwinCAT 3.1.4024.78. The rules of `SPEC_CORE.md` and the later specs stay.

Goal: 0.5 can write a visualization. 0.6 makes sure that other tools do not break one unnoticed, and adds what a panel with several pages needs.

| Release | Content | Needs probes |
|---|---|---|
| **0.5.1** | Backup and restore when a visualization is replaced | no |
| **0.6.0** | References, renames and a variable check that include visualizations | one (R1) |
| **0.6.1** | Fixes from pilot A: lexer after `..`, what `rename_object` leaves, notes on version changes | no |
| **0.6.2** | Unique text ids of visualizations, a complete text list, a repair of existing pages | done, gate G10 failed |
| **0.6.3** | Fixes from the review of 0.6.2: tooltip ids, runtime list with line breaks, checks that never fail a change, only files of the PLC project | done, by hand: tooltip and label of two lines |
| **0.6.4** | Fixes from pilot B3: what `rename_object` leaves in bounds (H9), graphical bodies named (H8), unexpected errors logged (H10) | yes, probe H9-1 |
| **0.6.5** | Fix from pilot B3: names in places of visualizations that the server cannot write, such as a table (H11) | no |
| **0.6.6** | Change of page by a button; a note when the start visualization is missing | done: G6 open, G7 closed |
| **0.6.7** | Interfaces, frames with parameters | yes, gate G8 and G9 |

Each release is complete on its own and is released before the next one starts. If a gate fails, its tools are dropped and the reason is written here.

## 1. Findings in 0.5.0

| # | Finding | Evidence |
|---|---|---|
| D7 | While a visualization is replaced, the old content is only in memory and in a temporary folder that is always deleted. If XAE ends between `DeleteChild` and the final save, or if both imports fail, uncommitted work is lost | `Visualizations.Replace`: `finally { Directory.Delete(folder, ...) }` |
| D8 | The old content is put back only when the import or the comparison reports failure. An exception from `SaveAll` or from reading the file after `DeleteChild` leaves the method without a restore | same method, no `catch` around it |
| D9 | The restore has never run live | README, "Not verified live" |
| D10 | `rename_symbol` and `find_references` ignore variables in visualizations; for `rename_object` it was not measured | README, "Known limitations" |
| D11 | Without a client a build gives 0 errors for a visualization with wrong variables. Together with D10 a rename can break pages without any message | `PROBES.md`, 0.5 V3 |

## 2. Release 0.5.1 - backup and restore (M19)

- Before the first `DeleteChild` the old file is written byte for byte to `%LOCALAPPDATA%\twincat-mcp\backup\<time>_<name>.TcVIS`, next to a small text file with the solution and the object path. Not in the project folder, so `git status` stays clean.
- It is deleted only after the new content is saved, read back and compared. In every other case it stays, and the error names its full path.
- An exception after `DeleteChild` goes through the same restore as a failed import. If XAE is gone, nothing more is tried: the reply is "outcome unknown" and names the backup.
- **Found in the live test of M19 (2026-12-16):** `DeleteChild` deletes the file at once, but the `.plcproj` keeps the entry until it is saved. If XAE ends in between, XAE crashes after the next opening as soon as the tree is read. Therefore the server checks the files on disk **before it starts XAE, opens a solution in a running XAE or adopts one**, and before any access to the tree:
  - It refuses if a `.plcproj` of the solution lists a `.TcVIS`, `.TcPOU`, `.TcGVL`, `.TcDUT`, `.TcIO`, `.TcTTO`, `.TcGTLO` or `.TcVMO` that is missing, empty or not readable XML, whether a backup exists or not. The kinds besides `.TcVIS` were added after the live probes of M19 (approved 2026-12-16): XAE crashes on them in the same way, and a failed git merge can leave it. Backups exist only for visualizations. Files of other kinds are not checked; a missing `.tmc` does no harm and must not be refused. This holds for `open_project`, `launch_xae` and the automatic connection, for a `.sln` and a `.tsproj`.
  - The reply lists every such file, with its backup if there is one and the command that copies it back; otherwise it points to git. It asks the user to close XAE **without saving** first if the solution is open.
  - A session that is already connected is not checked again.
- The text file next to a backup holds the full paths of the solution, the `.plcproj` and the `.TcVIS`, and the object path.
- The next change tool on the same solution reports a backup that was left behind, once. The server never restores it by itself and never deletes it.
- The import step gets an internal seam, so that unit tests can fail each step: trial, import, save, comparison, restore. No switch for this in the released exe.

Done when: unit tests cover every step; `smoke_visu.py` runs the restore once live against a test build that fails the real import, and once with the server's own XAE ended between delete and import (by process id). After both: the project opens (after the second one when the backup was copied back), and the backup has the same bytes as the committed file. The refusal is tested live with the solution closed, and with the solution opened by hand in XAE: that XAE must still run afterwards. Unit tests: `.sln` and `.tsproj`, missing, empty and cut file of every kind, two files at once, with and without a backup, names with spaces and `ő`.

## 3. Release 0.6.0 - references and checks

### 3.1 References and renames (M20)

| Tool | Change |
|---|---|
| `find_references` | Also reports hits in visualizations: path, element `uid` and name, property path, expression |
| `rename_symbol` | Also changes them. They count for `expectedCount` and are listed in the dry run |
| `rename_object` | Corrects what XAE leaves behind in visualizations, see R1 |
| `delete_object` | Lists uses with the property path, not only the element |

Rules:

- Only expressions are searched: variable properties, tap and toggle variables, frame parameters, the interface. Never labels, tooltips, element names or font names. The words are found with `StLexer`, as in code.
- `scope` accepts visualizations and folders. Without `scope` everything is searched.
- **A hit that cannot be written** (unverified property, existing frame parameter, unsupported element, a visualization with a renamed line) stops `rename_symbol` before anything is changed. The reply names each one. No partial rename.
- **Order:** check for unsaved documents, trial import of every changed visualization, then the code, then the visualizations. If a step fails, code and visualizations are put back. All backups of section 2 are kept until everything is saved.
- The reply says if the project has no client, because the build cannot confirm the result then.

Probe R1, first: rename an FB, a GVL, a program and a DUT that are used in visualizations, with the visualization closed and open, with and without a client. What does XAE change by itself, on disk and in the editor, and what happens to the visualization with the next build? The server corrects only the rest. If XAE changes the same file later, `rename_object` must wait for it or refuse.

R1 is done (2026-12-16), results in `PROBES.md`; accepted by the maintainer with the probes and rules below.

**Probe R1b, before any code of M20** (exception: the correction of point 3). On throwaway projects, with and without a client:

| # | Question |
|---|---|
| 1 | Frame with parameters: rename an FB, a DUT and a GVL when the interface of the shown visualization uses the FB or DUT and the parameter of the frame refers to the GVL. Are the parameters and their values kept? The maintainer makes the frames by hand, from an exact list |
| 2 | Rename of a method, a property and an interface (`.TcIO`) that are used in a visualization |
| 3 | `FontSizeObject`: change a visualization that has a variable for the font size with 0.5.1. Does `SameContent` take the good replacement for a wrong one? If so, that is a defect: correct it |
| 4 | Rename that was cut off: is it enough to give the file with the new name its old name back? Also with an XAE that was ended before the save and during the save |
| 5 | Can the interface be written through the import when no frame shows the visualization? |

R1b is done (2026-12-16), results in `PROBES.md`. Point 3 found no defect.

**Rules from R1 and R1b:**

1. **Frames:** if a rename would drop a parameter of a frame, `rename_object` refuses before anything is changed and lists the frames.
2. **Old name in an interface without a client:** corrected if R1b 5 succeeds and no frame shows the visualization. Otherwise the reply only lists the visualizations concerned.
3. **`FontSizeObject`:** both forms are read and searched. Writing keeps the form that is there.
4. **Rename that was cut off:** for a missing file, look for a file of the same type that is not listed in the `.plcproj` and has the name of the missing object inside. If there is one, the message gives the command that renames it back, but only if no other file of the PLC project contains the new name (R1b 4: otherwise 72 to 96 build errors). If there is no such file, or the new name is already used, the message suggests restoring the whole PLC project from git and warns that work that is not committed is lost.
5. **The reply of `rename_object`** also lists the changed visualizations, and says if the project has no client.
6. **Members:** XAE never renames a property in a visualization, and without a client no method that is called through the interface of the visualization. The reply lists these places with element and property path. They are not changed automatically, because another type can have a member with the same name; that needs the variable check of M21.
7. **Frames without a client:** the rename is allowed. The reply lists the frames that keep the old type name and warns that they can give build errors when a client is added later.

Two corrections to the file check of section 2 come with M20:

1. **`PlcFiles.Refuse` offers git next to the backup.** When a backup exists, the text names both ways, copying the backup back and restoring the file from git, and says that the backup can be older than the last commit. The user decides.
2. **`XaeSession.RequireFiles` checks again after a reopening.** If the user closes the same solution and opens it again in the connected XAE, the check runs again before the tree is read. Today it is skipped, because the path of the solution is the same.

Both get unit tests; the second one also a live test.

### 3.2 Variable check without a client (M21)

`get_visualization` gets `check` (default false); `add_visu_elements`, `update_visu_elements`, `rename_symbol` and `rename_object` run the check for what they have changed. No new tool.

Each expression is resolved against the declarations of the same PLC project:

| Result | Meaning |
|---|---|
| `found` | Every part was found in a declaration |
| `missing` | A part is certainly not there, for example `GVL_Main` exists but has no `bStrat`. The nearest names are given |
| `not checked` | Library types, inherited members that are not in the project, function calls, pointers, anything the parser does not know |

- `missing` only when it is certain; otherwise `not checked`. A false alarm is worse than a gap.
- Resolved are: programs, GVLs, interface variables of the visualization, members of FBs, structures and their base types in the project, array elements.
- The type of the variable is not checked.
- The result is a warning. It never blocks a write, because the variable may be created later.
- The reply keeps saying that only a build with a client is a proof.

Test: the 193 variable properties used for V6 in 0.5 with right and wrong names; the result must never contradict the compiler in a project with a client.

Done when (M20 and M21): unit tests; a new `smoke_visurefs.py` with two visualizations and a client: rename of a variable, an FB and a GVL, build with 0 errors before and after reopening; refusal with a hit that cannot be written leaves `git status` clean; the restore of a rename over two visualizations is tested with the seam of section 2.

## 4. Release 0.6.2 - text ids of visualizations (M26)

Found in pilot B2 (a made-up plant with two PLC projects and 14 pages written by the server). Level B: the server reports success, the build gives 0 errors, and the result can be wrong at runtime.

| # | Finding | Evidence |
|---|---|---|
| T-a | Every static text of an element has a text id (member `823443203`). `VisuTexts.IdOf` takes the lowest number that is not in the `GlobalTextList`, and assumes that XAE takes the text into the list at the import | `VisuEditor.cs`, `VisuTexts` |
| T-b | XAE does not always do so. In a throwaway project with one PLC it did, for every import and every server session. After a second PLC project got a visualization, the next text was taken into no list, also not after `save_project`. In the pilot project (two PLC projects) not one of about 80 texts of the first PLC project reached its list | offline probe 2026-12-18; the pilot's `GlobalTextList.TcGTLO` empty until the maintainer saved pages by hand |
| T-c | With an empty list every page numbers its texts from 1, so the ids collide between pages. When XAE later saves such a page itself, it gives a new id only to a text whose id the list already holds with another text (seen: 1 -> 125) | a page of the pilot after a save by hand |
| T-d | The build writes the runtime text list `_Boot/<target>/Plc/Port_<n>/Visu/port_<n>.globaltextlist.txt` from the list. It reports 0 errors when texts are missing there, and in the probe it left out texts that the list file already held | probe: list 1 - 9, runtime list 1 - 6; pilot: the runtime list holds 1 of about 80 texts |
| T-e | What a page shows for a missing or doubled id is not known without a target. Likely: the default text, or the text of another page with the same id; switching the language fails for these elements | not verified |

### 4.1 Probes

Throwaway projects, as in `smoke_visu.py`. Nothing is activated or downloaded.

| # | Question | Pass |
|---|---|---|
| T1 | When does XAE take the texts of an imported page into the list? One and two PLC projects, the order in which their pages were made, a page open in an editor, a list open in an editor | A rule that predicts the pilot and the probe of 2026-12-18 |
| T2 | Can the commands of the text list editor be run without a dialog, through COM or `DTE.ExecuteCommand`: "Update visualization text ids", "Check visualization text ids" and "Remove unused text list entries" (names as in CODESYS)? What do they change in the `.TcVIS` files and in the list, with ids that collide between pages? | List complete, ids unique, no dialog, the change of every file is known |
| T3 | When does the build renew the runtime text list? Build, build after a change of the list only, rebuild after Clean | A way that the server can run, after which the runtime list equals the list |
| T4 | Are the text ids of one PLC project independent of those of another one? | Known; the rule of 4.2 follows it |

| Gate | Condition | Otherwise |
|---|---|---|
| G10 repair by XAE | T2 passes | The server repairs the ids itself through the import, and if XAE still leaves texts out of the list, it says so and gives the maintainer the steps in XAE |

Results, 2026-12-19 (throwaway project, details in `dev/PROBES.md`):

| # | Result |
|---|---|
| T1 | In one XAE session only the PLC project whose visualization manager was added last takes the texts of an import into its list. The texts of an import into any other PLC project reach no list, also not after a save or a build. After the solution is closed and opened again, the next import takes its texts in. The rule predicts the probe of 2026-12-18 and the pilot |
| T2 | The commands exist only while a list is the active document. "Check" opens a "Save as" dialog for its report: not usable. "Update" runs without a dialog over every page of every PLC project, but it neither adds texts nor gives new ids: it empties the id of every text that the list does not hold with the same text, and rewrites every page. "Remove unused" was not needed. Opening the list twice leaves "object in use" dialogs until XAE is restarted. **Fails** |
| T3 | In a session where T1 does not apply, every build writes the runtime list equal to the list. No extra step is needed |
| T4 | Independent: two PLC projects can both use id 1 |

**G10 failed.** The server gives unique ids itself and repairs pages through the import. It never runs a command of the list editor.

### 4.2 Tools

- **Ids:** a new text gets the id of the same text in the list or on any page of the same PLC project, otherwise the lowest number that neither the list nor any `.TcVIS` of that PLC project uses. Only the PLC project of the page counts (T4).
- **Check after every write that sets a text:** after the save the server reads the list again. If a text of the page is missing there or its id holds another text, the reply starts with a warning that names the elements, says what may happen at runtime, and gives the step: close and open the solution in XAE (T1), then `check_visualizations` with `repair: true`.
- **`compile_project`:** after a build with a client, it compares the runtime text list with the ids of the pages that the build compiled, and names those that are missing as a warning. The build result itself stays as XAE gives it.
- **`check_visualizations`** (new, tool 49): one PLC project or all; it only reads unless `repair` is given. It lists collisions (one id, different texts), ids missing from the list or from the runtime list, and texts that are in the list twice. With `repair: true` (and `dryRun`) it gives every colliding text a free id and imports again every page with a colliding id or with a text missing from the list (backup of section 2), then reads the list again and names what is still missing, with the step of T1. Never writes the list or a page in place, and never runs a command of the list editor (T2).
- `get_visualization` shows the id next to a static text only with `includeAll`, as today.

Not in 0.6.2: languages, own text lists, the content of the list beyond the ids of static texts.

Done when: unit tests for the id rule over several pages and two PLC projects; `smoke_visutexts.py` builds pages in two PLC projects over several server sessions, and every id is unique, the list complete and the runtime list complete after the build; a page with a colliding id written on purpose is found and repaired; the pilot project repaired with the released exe: `check_visualizations` clean, build 0 errors, the runtime list of each PLC project holds every static text. The README says that the display at runtime was not verified on a target.

## 5. Release 0.6.4 - fixes from pilot B3

Pilot B3 (2026-12-21) found one defect of level B and two that make the reply less useful. 0.6.4 fixes only these; nothing else changes.

### 5.1 H9: `rename_object` doubles the new name in bounds (level B)

**Found:** `rename_object GVL_Const -> GVL_Constants` on a copy of a real project. The reply said success; the build gave 67 errors. 39 places in 15 objects read `GVL_Constants.GVL_Constants.x`: every array bound and every `STRING(...)` length. Subranges such as `INT(0..GVL_Constants.x)` were right. The diff is kept as evidence in the pilot repo (commit `0634ed7`, not in this repo).

**Cause, after probe H9-1** (`PROBES.md`, 2026-12-22): XAE doubles the name itself. On a copy of the pilot project, XAE's own rename through COM, without the server, gives the doubled form at the same 39 places; it happens only when the new name starts with the old one, and it could not be reproduced in a small project. XAE renames simple array bounds, `STRING` lengths, aliases and code; it leaves expression bounds and subranges. The 0.6.3 server corrected exactly the 9 subranges that XAE left, which was right; the defect is that it did not see the doubled result and reported success.

**Probe H9-1, first, on a throwaway project.** A GVL of constants and one object that uses them in: a simple array bound `ARRAY[1..G.n]`, an expression `ARRAY[0..G.n - 1]`, a `STRING(G.n)` length, a subrange `INT(0..G.n)`, in a variable, an input, a structure field and an alias. Rename the GVL with XAE's rename, through COM as the server does, and read the declaration text and the file after each step:

| Step | Read |
|---|---|
| 1 | Right after the rename, before any save: the text through COM, the file on disk |
| 2 | After the save of the object, after the save of everything |
| 3 | After a build (which consumes `.tmcRefac`, hard fact 8) |
| 4 | The same with the 0.6.3 server: where the doubling comes from |

The H4 case is part of the probe: a subrange bound that XAE leaves (pilot H4, 0.6.1) must still be corrected.

Pass: for each of the four forms it is known when XAE renames it, whether it does so at all, and what makes the name double. The result goes into `PROBES.md`; if it contradicts the rules below, this section is changed first.

**Rules:**

1. The correction runs **after** the save of everything that XAE changed, on the text read again after that save. It changes only an old name that is still there then, and the doubled form of rule 2.
2. Corrected are the forms that H9-1 shows XAE leaves (expression bounds and subranges, among them the subrange bound of pilot H4), and the doubled form `New.New.` that XAE makes, which becomes `New.`. The doubled form is corrected only if the renamed object has no member named `New`, so that `New.New.` cannot be a valid reference; otherwise it is only reported (rule 4). A form that XAE renamed correctly is never touched.
3. After the correction the file must not change any more: the server saves, reads the text again, and compares. If it still changes, the reply says so at the top.
4. **Check at the end**, over the code of the PLC project: neither the old name nor the doubled form `New.New.` may remain (comments excluded). If one does, the reply starts with a WARNING that lists the places. The rename is not undone; the user decides.
5. The reply lists the objects the server corrected, as today, and says separately how many doubled names of XAE it corrected.

**Tests:** unit tests for one declaration with an array bound, an expression bound, a `STRING` length and a subrange, in each state that H9-1 finds (renamed, not renamed, doubled); the doubled form is corrected, and only reported when the object has a member of the new name; comments are not touched; the subrange that XAE leaves (H4) is still corrected. `smoke_refs.py` gets the H9-1 project: rename, build 0 errors, no old and no doubled name. The doubling could not be reproduced in a small project, so only the unit tests cover it.

### 5.2 H8: name the graphical objects (level D)

Today `find_references`, `rename_symbol` and `rename_object` say only "3 graphical bodies were not searched". The bodies of FBD, LD and SFC objects cannot be read as code through COM.

- The server reads the saved `.TcPOU` file of each graphical object as text, **read only**, and looks for the name as a whole word (`StLexer`) in the body.
- The reply names the objects in which the name occurs as text, with the number of places: "found as text in graphical bodies, not changed: PRG_Batch (2), PRG_Interlock (1)". It says that this is a text match in the saved file, which can also be a comment or the title of a network.
- Every other graphical object is named in a list "not searched". An object with unsaved changes, or a file that cannot be read, is always in this list.
- `rename_symbol`: a hit as text in a graphical body is a hit that cannot be written, so the rule of section 3.1 applies: it refuses before anything is changed, names the objects, and suggests a `scope` without them or a rename by hand in XAE.
- `rename_object`: the hits go into the WARNING at the top, like other leftovers.
- The file is never written.

Tests: unit tests on a saved FBD, LD and SFC file with and without the name; `smoke_refs.py` with one graphical object.

### 5.3 H10: unexpected errors with their place (level C)

`check_visualizations` failed once with "Unexpected error: OverflowException: Value was either too large or too small for a UInt32", 0.0 s after a reopening; it could not be repeated. The stack went only to stderr of the client and was lost.

- An unexpected error (not a `ToolException`, not a COM error of XAE) is written with its full stack to `%LOCALAPPDATA%\twincat-mcp\logs\errors.log`: time, version, tool, arguments without code text, stack. The file is cut to its last 1 MB.
- The reply keeps "Unexpected error: Type: message" and adds the place: the first method of the server in the stack, with line if the `.pdb` is there. The stack stays in the local log only; the reply, the repo and the docs carry only the type and the place.
- Nothing else changes in the handling.

Test: a unit test that forces an exception through the gateway and checks the reply and the log line. The cause of H10 is looked for only when the log shows it.

### 5.4 Done when

Unit tests green, `smoke_refs.py` passes, `smoke_all.py` twice. Then the pilot B3 is finished with 0.6.4 on the pilot copy: a repeat of 3.9, then 3.10; 4.7 and part 5 are accepted from 0.6.3 (part 5 made no rename). Then the decision table, then M22.

## 6. Release 0.6.5 - names in places that the server cannot write (H11)

### 6.1 Finding (level B)

The repeat of 3.9 with 0.6.4 on the pilot copy: `rename_object GVL_Const -> GVL_Constants`. The server corrected 40 doubled names and the subranges; no old and no doubled name was left in the code; the reply had no warning. The build gave 1 error: "The type of array variable ... in the configuration of table ... is different to the current declaration of the variable". The saved page still had the old name in the configuration of a table element: in its data array type (`ARRAY [1..Old.n] OF ...`) and in an identifier (`Old.n`). XAE does not rename these places, and the server does not search them: it reads the expressions, frame parameters and inputs of an element, not the configuration of a table. The same error was among the 67 errors of the first 3.9 with 0.6.3, hidden by the doubled names. Evidence: pilot repo, branch `b3-rename3`, commit `e7b745e` (not in this repo).

### 6.2 Rules

1. **Text search in the saved page.** `find_references`, `rename_symbol` and `rename_object` search, besides the places they know, every text value of the saved `.TcVIS` for the name as a whole word (`StLexer`), read only. Static texts and tooltips are not searched: they are texts for the operator, and a name there is not a reference. A hit outside the known places is a place the server cannot write, such as the data array type or an identifier of a table.
2. **The reply says what it is:** it names the page, the element (uid, type and name) and the property, and says that this is a text match in the saved file.
3. **`find_references`** lists these places separately: "found as text in visualizations, at places the server cannot change".
4. **`rename_symbol`** refuses before anything is changed when the name is at such a place, names page and element, and suggests a rename by hand in XAE or a `scope` without these pages. As with graphical bodies (5.2).
5. **`rename_object`** gets `dryRun` (default false, so calls of 0.6.4 work as before). The dry run changes nothing and lists in advance the places of rule 1 that will keep the old name, with the other facts that are known before the rename (frames, uses in visualizations).
6. **After `rename_object`**, the saved pages are searched again. If the old name is still at such a place, the reply starts with a WARNING that names page, element and property, and says what to do by hand in XAE; for a table: open the configuration of the table and set the array variable again. The rename is not undone.
7. **No correction by the server.** A table is an element that the server does not support, and its configuration is not changed by text. The server only finds and reports.

### 6.3 Tests

- Unit tests with a saved `.TcVIS` that has a table: hits in the data array type and in an identifier are found; a static text and a tooltip with the same word are not; a known place is not reported twice.
- `smoke_visurefs.py`: a page with a table, made once by hand in XAE by the maintainer in a throwaway project (invented names, list below), kept as a fixture and imported by the test. `rename_object` of the variable list used in the bound of the table's array: the dry run names the table, the reply starts with the WARNING, the build reports the error of the table; `rename_symbol` of a name in the table is refused and `git status` is clean.
- For the fixture, the maintainer makes in a throwaway project that this server prepares: a constant list `GVL_TabSize` with `nRows`, a structure `ST_Row`, a list `GVL_TabData` with `aRows : ARRAY[1..GVL_TabSize.nRows] OF ST_Row`, a client, and on page `VIS_Table` one Table element with the data array `GVL_TabData.aRows` and two columns; save, build 0/0, close.

### 6.4 Done when

Unit tests green, `smoke_refs.py` and `smoke_visurefs.py` pass, `smoke_all.py` twice; the maintainer's live test. Then, on the pilot copy, on a new branch from `alapallapot`: 3.9 and 3.10 run with 0.6.5; at 3.9 the reply starts with a WARNING about the table of the alarm page. The maintainer corrects the table by hand in XAE, timed; then the build is 0/0. Then the end of B3: the summary in `naplo-plant.md`, the decision table with the real numbers, and the summary without names in `dev/pilot/B3.md` here. Then M22.

## 7. Release 0.6.6 - several pages

### 7.1 Probes (M22)

Throwaway project with a TargetVisualization added as in `smoke_visu.py`. Nothing is activated.

| # | Question | Pass |
|---|---|---|
| N1 | How does XAE 4024.78 store "change shown visualization" on a button and on a rectangle? The maintainer makes it by hand: fixed target, target by expression, two actions on one event. Compare with the file before | The form in `VisualElementInputActions` and every other changed place are known |
| N2 | Can it be added by script to an element without actions, through the import of 0.5? | XAE shows it in the dialog; 0 errors; kept after reopening and after an edit by hand; a wrong target gives an error |
| N3 | Is the action part of the generated code for **every** position of the element, also the last one? | Same generated parts as after the edit by hand |
| N4 | Where is the start visualization of a client, and can it be set: through a property of the tree item, or only through the file? | Set without a dialog, kept after reopening, the other settings unchanged |

N3 has a reason: in CODESYS an action on the last element was stored and shown but did nothing at runtime, because the generated input code was not renewed (`codesys-mcp`, CHANGELOG, "Input actions on the last element"). There it was found only at runtime. Without a target the comparison of N3 is the best evidence available; the README must say that it was not verified at runtime.

| Gate | Condition | Otherwise |
|---|---|---|
| G6 change of page | N1, N2 and N3 pass | No `actions`; existing ones are shown and kept |
| G7 start visualization | N4 passes without writing a file in place | No `set_start_visualization`; the reply of `list_visualizations` shows it as today |

### 7.2 Results of M22 and the gates

The probes ran on 2026-12-22 (`PROBES.md`, "Change of page and start visualization"). N1, N2 and N3 passed; N2 showed that a target that does not exist is only a warning of the build. N4 failed: the start visualization is only in `Visualization Manager.TcVMO`, and no tree item, `ConsumeXml` or PLCopen route sets it. Decided with the maintainer on 2026-12-22: **G6 opens** within the limits below, **G7 stays closed**.

### 7.3 Tools (M23)

Change of page:

1. `add_visu_elements` and `update_visu_elements` get `actions`, with the names of `codesys-mcp`: `{ "event": "OnMouseClick", "type": "ChangeShownVisualization", "visualization": "VIS_Page2" }` or `{ ..., "visualizationExpression": "GVL.sPage" }`. Only this type and this event, in the form of N1. One action per element. `update_visu_elements` can also remove it (`"actions": []`).
2. Only a change of page may be changed or removed. An element with an action of another kind, or with several actions, is refused with its name and the kinds, and its actions stay byte for byte.
3. The server checks the target itself, because XAE only warns: a fixed target must be a visualization of the same PLC project without an interface; an expression must name a STRING variable that the server can resolve. Names are compared without case; the server writes the exact name of the visualization.
4. `get_visualization` shows every action readably: change of page (fixed or expression), ST code with its text, writing of a variable, and each part of a mixed array. Kinds it does not know are named with their type.
5. `rename_object` of a visualization: XAE renames fixed targets itself (pilot B3, 3.15); the server checks afterwards that no fixed target keeps the old name and corrects it where one does. A target by expression gets a warning that at runtime it looks for the old name, with the variable.
6. `delete_object` of a visualization that is the fixed target of an action is refused, with the pages and the elements.
7. The README says that a change of page was not verified at runtime.

Start visualization (G7 closed):

8. No `set_start_visualization`. `list_visualizations` shows the start visualization of each client as today.
9. `create_visualization` and `compile_project` say when a client has no start visualization (`compile_project` with the warning of XAE), with the way in XAE: Visualization Manager > the client > Start Visualization.

From the pilot of 0.6.6 (maintainer's approval 2026-12-22, before the release):

10. The dry run of `rename_object` names the fixed targets of a visualization (page, element). A refusal (frames) no longer stops the dry run: it comes first, then what is known.
11. `delete_object` gets `dryRun` (default false): it says whether the object would be deleted, or why not, and where its name is used.
12. `shutdown_xae` also closes an XAE that an earlier instance of the server started, for example before a reconnect of the client. The server keeps the process id and the start time of each XAE it starts, and those of itself, in `%LOCALAPPDATA%\twincat-mcp\launched.txt`. Such an XAE counts only once the server that started it has ended: a second server that runs at the same time still never closes it (`smoke_read.py`). A reused process id does not count.

Not in 0.6.6: writing `WriteVariable` and `ExecuteST` actions. Tap and toggle variables cover the simple cases.

Tests: unit tests with the forms of N1 (the pilot's four kinds, made up names), refusals, checks of targets; `smoke_visu.py` builds three pages with buttons between them, 0 errors before and after reopening, and a rename and a delete of a target.

Done when: unit tests green, the smoke tests and `smoke_all.py` twice pass; then on a new branch of the pilot copy from `alapallapot` the buttons `btnNav4` to `btnNav6` get a change of page through the server, the build is 0/0, and the maintainer checks them in XAE.

## 8. Release 0.6.7 - frames with parameters

This is the hardest part. Written 2026-12-22 after the release of 0.6.6, before M24.

### 8.1 What is known

- **The form (0.5, `dev/PROBES.md`):** a frame keeps the reference by name in three places: `VisualElementFrameInformation` and two trees of type nodes (`363316305`, `2473092364`) that hold the parameters of the target, each with its type. The value of each parameter is a member of its own. A frame that shows a visualization without parameters can be written (0.5); with parameters the server only reads it.
- **The interface (R1b 5):** it can be written through the import when no frame shows the visualization: same bytes after the import, 0 errors, kept after reopening. Seen 2 of 2 times, with an FB type, on a visualization without elements.
- **A change of the interface of a framed visualization (R2):** the next build asks for an update of the frame references, which only the user can do in XAE. A rename of a type in the interface opens "Updating the frame parameters" and drops the value (R1b 1).
- **Unassigned parameter:** a `VAR_IN_OUT` without a value gives "The input <x> of the visualization is not assigned" (R1b 1). A `VAR_INPUT` without a value builds without an error or a warning (I5).
- **After M24** (`dev/PROBES.md`, I1 - I6): the form of a parameter, its ids (CRC-32 of the path), the build messages of wrong values, and what XAE changes on a save by hand are known; the rules below follow them.
- **Samples made by hand:** the pilot copy has frames that the maintainer made in XAE in manual block 2 (steps 3a - 3d), with 1, 2 and 5 parameters: `BOOL`; `INT`, `REAL`, `STRING`, an enumeration and a structure by `VAR_IN_OUT`; an FB by `VAR_IN_OUT` with an array element as value, four frames of one target. As in M22, their diffs are the samples; nothing of them goes into the repo except the form, with invented names.

### 8.2 Probes (M24)

On a throwaway project, by script, unless the table says otherwise. The pilot copy is not changed. A dialog stops the probe; nobody clicks.

| # | Question | Pass |
|---|---|---|
| I1 | Can the interface be written through the import for every kind: `VAR_INPUT` `BOOL`, `INT`, `REAL`, `STRING`, enumeration; `VAR_IN_OUT` structure and FB; with comments and initial values? | XAE shows it in the interface editor; 0 errors with a client; same bytes after reopening |
| I2 | What do the pilot samples write for 1, 2 and 5 parameters? What in the type nodes depends on the interface (type name, kind, order, ids) and what is fixed? | A rule that builds the nodes from the interface for every kind of I1, or a list of the kinds where it holds |
| I3 | A frame with parameters built by the server from the interface of the target, next to the same frame made by hand in XAE (the maintainer, one frame from an exact list, about 2 min) | Same as the hand-made one except ids; XAE shows reference and values; 0 errors; kept after reopening; a wrong value gives a build error; after an edit by hand in XAE and a save, the parameters stay byte for byte |
| I4 | A changed value of a parameter of an existing frame, only the value member | XAE shows the new value; 0 errors; kept after reopening; a wrong value gives an error |
| I5 | An unassigned `VAR_INPUT`; a frame whose target has a new parameter, written through the import of the target | Known: error or not; for I5b what XAE does, for the record (G11 stays closed) |
| I6 | A `STRING` parameter with a literal value with accents (`'Tank ő ű'`), in I3 and I4: does it get a text id, does it go into the GlobalTextList and the runtime list? | Known; the server writes it as XAE does |

If I1 shows other blocks of the interface than rule 1 of 8.3 says, this file is changed first.

| Gate | Condition | Otherwise |
|---|---|---|
| G8 values: **open** (maintainer, 2026-12-22) | I4 passes | Values of parameters stay read-only; `rename_symbol` keeps refusing them |
| G9 new frames: **open** (maintainer, 2026-12-22) | I1, I2 and I3 pass at least for `BOOL`, `INT`, `REAL`, `STRING` and an FB or a structure by `VAR_IN_OUT` | No new frames with parameters; the user makes them in XAE and, with G8, the server changes the values |
| G11 interface of a framed visualization | **closed** (maintainer, 2026-12-22): "OK" in the update dialog loses the value (R1b 1) | `set_visualization_interface` refuses while a frame shows the visualization and lists the frames |

G8 and G9 were decided together with the maintainer after M24, as G6 and G7 were: I1 - I4 passed for `BOOL`, `INT`, `REAL`, `STRING`, an enumeration, and an FB and a structure by `VAR_IN_OUT`, also after an edit by hand. Not probed in I1: comments, initial values and `VAR` blocks in the interface.

### 8.3 Tools (M25)

1. `set_visualization_interface` (new, tool 51): replaces the interface of a visualization, `dryRun`; `get_visualization` already reads it. The text is checked before writing: only `VAR_INPUT` and `VAR_IN_OUT` blocks, as probed in I1; comments, initial values and other blocks are refused until a probe shows them; a name per line that is not taken, and types that the variable check can find, or `not checked`. Refused while a frame shows the visualization (G11 closed), with the frames. Written through the import with the backup of section 2.
2. `add_visu_elements` (G9): a `Frame` may show a visualization with an interface; `parameters` gives the values by name. Every `VAR_IN_OUT` needs a value; a `VAR_INPUT` without one is written and gets a warning, since XAE says nothing (I5). Unknown names are refused.
3. `update_visu_elements` (G8): values of parameters of an existing frame, as `References.<visualization>.<parameter>`, the path of `codesys-mcp`. The reference itself is still not changed.
4. **Values are checked** like other variables, and the server accepts what XAE accepts (I4, `dev/PROBES.md`): the value of a `VAR_IN_OUT` must be a variable, also an array element with a variable index (`GVL.a[GVL.n]`); a literal or an arithmetic expression is refused (XAE: "must not be assigned with 0"). A `VAR_INPUT` takes any expression or literal. `find_references` and `rename_symbol` see every variable in a value, also in an index or an expression. `missing` refuses a `VAR_IN_OUT` value (XAE would not build) and is a warning for a `VAR_INPUT`. Where the variable check gives a type (since 0.6.6), it is compared with the type of the parameter: a different type is refused; anything that cannot be compared is `not checked`.
5. `rename_symbol` (G8): renames a variable in the value of a frame parameter; 0.6.0 refused that place. All or nothing, as for the other places: if one value cannot be written, nothing is changed.
6. **A frame with several references** is only read; a change of it is refused.
7. `delete_object` refuses a visualization that a frame with parameters shows, and names the frames. (0.6.6 refuses only targets of a change of page; a framed visualization is deleted and the frames are listed.)
8. `get_visualization` shows each parameter with its type and value, also an unassigned one.
9. The README states that frames with parameters were not verified at runtime.
10. **Writing a parameter** (I2, I3): a parameter stands in three places (the tree `363316305`, the member `2473092364`, a member of its own whose id is the CRC-32 of `m_References.pReferences.[0].<name>`). The server writes all three. It replaces an existing member `2473092364` in its place, or puts it before `2597686782`. Where the tree already holds values (after OK in the dialog), it writes them there too; reading accepts an empty tree and a tree with values.
11. **Values that disagree:** if the tree, the member `2473092364` or the member of a parameter hold different values for one parameter, the frame is only read, and a change of it is refused with the name of the frame and the parameter.
12. **Type names:** each type that the frame uses is looked up in the page's `TypeList` by its GUID, never by its name: XAE renames them (`CaseInsensitiveHashtable` and `CaseInsensitiveHashtable_1` swap on a save). A type that is missing is added in the form of the hand-made sample (its name, or the name with the next free suffix `_n` if another GUID holds the name, and the GUID of the sample); a unit test covers it. A type that the samples do not contain is not guessed: the write is refused.
13. **A new frame** is written as XAE saves it: `IsStatic` (`2597686782`) true and the template's member `1013868361` false, so that a later save by hand changes nothing in it.
14. **STRING literals** for a `VAR_INPUT` are written as given; the server gives them no text id and does not add them to the GlobalTextList, since XAE does neither (I6). A literal with a letter outside ASCII (ő, ű) is written, and the reply and the README say that a `STRING` holds a code page of one byte per letter and recommend `WSTRING` for such texts.

Not in 0.6.7: changing the reference of an existing frame, a parameter of a type from a library, `rename_object` of a type in an interface (still refused with a client).

Tests: unit tests with the forms of I2 (invented names), building a frame from an interface, refusals, the type comparison; `smoke_visu.py` gets a target with a `VAR_IN_OUT` FB and a `STRING` and shows it in three frames with different FB instances, 0 errors before and after reopening, a changed value, a refused wrong value, `rename_symbol` of a variable in a value.

Done when: unit tests green, the smoke tests and `smoke_all.py` twice pass, the maintainer edits a frame of the smoke project in XAE afterwards; then on a new branch of the pilot copy from its base tag the server changes one value of an existing frame and adds one new frame with an FB parameter, the build is 0/0, and the maintainer checks them in XAE.

Estimate: M24 about 2 h of scripts and 5 min by hand; M25 about 4 h of code and 1.5 h of smoke tests.

### 8.4 More types of parameters (0.6.8, probes I7 and I8, M27)

0.6.7 refuses a `VAR_INPUT` of a type that M24 did not see. Probe I7 (`dev/PROBES.md`) showed 14 more on a frame made by hand: the node is the same for every type, only `TypeClass`, `QualifiedName` and `Name` differ.

1. **Types written** (`TypeClass` as in I7 and I8): `BOOL`, `BYTE`, `WORD`, `DWORD`, `LWORD`, `SINT`, `USINT`, `INT`, `UINT`, `DINT`, `UDINT`, `LINT`, `ULINT`, `REAL`, `LREAL`, `STRING`, `WSTRING`, `TIME`, `LTIME`, `DATE`, `TOD` and `TIME_OF_DAY` (`TimeOfDay`, `QualifiedName` `TIME_OF_DAY`), `DT` and `DATE_AND_TIME` (`DateAndTime`, `QualifiedName` `DATE_AND_TIME`), and `Userdef` for an enumeration, a structure or an alias of the PLC project. Every `VAR_IN_OUT` stays `Reference`. The long spellings were not written in an interface in the probes; XAE wrote them for `TOD` and `DT`, and the smoke test builds one.
2. **`STRING(n)`** with a number or a constant (`STRING(GVL_Const.nLen)`): `TypeClass` `String`, `QualifiedName` and `Name` as written. `WSTRING(n)` was not probed and is refused for a frame.
3. **Still refused**, never guessed: `WSTRING(n)`, a union, a function block or an interface as `VAR_INPUT`, other types (`LDATE` and the like), and types of libraries. The reply names the possible types.
4. **`set_visualization_interface`** also takes `STRING(n)` and `WSTRING(n)` with a number; the rest of rule 8.3.1 stays. A type that a frame cannot take is written with a note.
5. **Type comparison of values** (8.3 rule 4, probe I8): where the variable check knows the type of a value (a single variable), the server refuses what the build of I8 refused: `STRING` and `WSTRING` into each other, a number into `TIME` (and the other time and date types), a number into a structure or an enumeration of another name, and an integer or bit string into one of fewer bits (`UDINT` into `UINT`; I8 saw three such cases). It accepts what I8 built: a wider or equal integer (`DINT` into `DWORD`, with the warning of XAE), an integer into `REAL` or `LREAL`, `STRING(n)` into any `STRING(m)` or alias of it. Other pairs are left to the build. A `WSTRING` parameter refuses a single-quoted literal (I8: error); a literal out of the range of its parameter (`300` into `SINT`) is left to the build.
6. **The note on a STRING literal with letters outside ASCII** (8.3 rule 14) is given only for a `STRING` parameter. A `WSTRING` parameter takes a literal in double quotes (`"Tank ő"`); the refusal of a single-quoted one says so. A `"` in a value or text is written without escaping, as XAE writes it (I8).
7. An interface whose blocks do not close (`END_VAR` twice) is refused as now; I7 showed that XAE builds it without a message until a frame shows it.

Tests: unit tests with the frame of I7 (`VIS_TypesHand`, invented names): every node of a server frame equals the hand-made one; the refusals of rule 3. `smoke_visu.py` gets a page with `WSTRING`, `STRING(80)`, `DINT`, `LREAL`, `TIME` and a structure in one frame, build 0/0 before and after reopening.

Done when: unit tests green, `smoke_visu.py` and `smoke_all.py` twice pass, the maintainer opens the parameter dialog of the smoke frame in XAE without a change; on a new branch of the pilot copy one frame with a type of rule 1 is added, build 0/0, checked by the maintainer.

Estimate: I8 about 30 min of scripts; M27 about 1.5 h of code and 1 h of smoke tests.

## 9. The maintainer's part

| When | What | Once |
|---|---|---|
| M22 and M24 together | Make the elements of N1, I1 and I2 by hand in XAE, from one exact list, and save after each step | yes |
| Before each release | Look at the pages in XAE and edit one by hand | per release |
| Pilot, from 0.5.1 on | Use the server on a **copy under git** of a real 4024 project: read, rename, change a page | parallel to 0.6 |

The pilot decides the order of 0.6.6, 0.6.7 and later work. The fixes it found are released first, as 0.6.1 (maintainer, 2026-12-17). Results are written down without names, code or data of the project: size, what failed, what was missing.

## 10. Safety

- The guards, the trial import and the hash check of 0.5 apply to every new way of writing.
- Visualization files and client files are never written in place. If N4 needs the import route for a client, the backup of section 2 covers it too.
- No tool creates a client, a task or a library reference, and nothing is activated.
- Unit tests for the exact tool list (50 after 0.6.6: G7 closed, no `set_start_visualization`; 51 with `set_visualization_interface` in 0.6.7) and the forbidden calls stay.
- A probe result that contradicts this file is written here first, then the code is changed.

## 11. Milestones

| M | Content | Release |
|---|---|---|
| M19 | Backup, restore, seam for tests | **0.5.1** |
| M20 | R1; references and renames in visualizations | |
| M21 | Variable check; docs; `smoke_all.py` twice | **0.6.0** |
| - | Pilot A fixes | **0.6.1** |
| M26 | Probes T1 - T4 done, G10 failed; ids, checks, `check_visualizations`; docs; `smoke_all.py` twice | **0.6.2** |
| - | Review of 0.6.2: fixes | **0.6.3** |
| - | Pilot B3 fixes: H9-1, H9, H8, H10; `smoke_all.py` twice | **0.6.4** |
| - | Pilot B3 fix H11: names in places of visualizations that the server cannot write; `smoke_all.py` twice | **0.6.5** |
| M22 | Probes N1 - N4 and I1 - I5 by hand; G6 and G7 decided with the maintainer | |
| M23 | Change of page (G6); a note on a missing start visualization (G7 closed); docs; `smoke_all.py` twice | **0.6.6** |
| M24 | Probes I1 - I6 by script, one frame by hand; G8 and G9 open, G11 closed (2026-12-22) | |
| M25 | Interface, frames with parameters; docs; `smoke_all.py` twice | **0.6.7** |
| M27 | Probes I7 and I8 (done 2026-12-22); more types of frame parameters (8.4); docs; `smoke_all.py` twice | **0.6.8** |

## 12. Not in 0.6

Text lists beyond the ids of section 4, image pools, further element types, `WriteVariable` and `ExecuteST` actions, visualization styles, creating clients, 4026, online access.

## 13. Risks

| Risk | Answer |
|---|---|
| A rename over code and many visualizations is slow: two imports for each visualization | Only changed ones are imported; measure with 50 visualizations in M20 and report the time in the dry run if it is above 30 s |
| XAE changes visualizations itself after a rename, and both write the same file | R1 before any code |
| The variable check reports wrong alarms in real projects | `not checked` is the default for everything unknown; the pilot shows it |
| An action or a frame looks right in XAE but does nothing at runtime | N3; stated in the README until it was seen on a target |
| A text looks right in XAE but another one is shown at runtime | Section 4: ids unique by the server, checked against the list and the runtime list; stated in the README until it was seen on a target |
