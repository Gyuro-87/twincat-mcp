# SPEC 0.7 - more element types; fixes to frames

Status: **approved** 2026-12-23 (maintainer), M28 done on 2026-12-23: F1, F2, E1 - E8 (`dev/PROBES.md`); rule 3 of 2.2 changed from F2, and the gates G12 - G14 decided from E1 - E8 (section 3.3 and 4.3), each approved the same day. Base: 0.6.8 (`3edbf95`, tag `v0.6.8`), TwinCAT 3.1.4024.78. The rules of `SPEC_CORE.md` and the later specs stay; `SPEC_0_6.md` sections 8.3 and 8.4 stay in force except where section 2 of this file changes them.

Goal: the server can add and change the three element types that pages of a plant use most and that it still cannot write: bar display, meter (180° and 360°) and table. Before that, three fixes to frames, from the review of 0.6.7 and 0.6.8 (maintainer, 2026-12-23).

| Release | Content | Needs probes |
|---|---|---|
| **0.7.0** | Frames: an interface with comments, an alias of a structure as a value, a clear error for a missing node | yes, F1 and F2 (M28) |
| **0.7.1** | Bar display and meters (180°, 360°): add, change, read, references | yes, E1 - E5, gates G12 and G13 (M28) |
| **0.7.2** | Table: what gate G14 opens | yes, E6 - E8, gate G14 (M28) |

Each release is complete on its own and is released before the next one starts. If a gate fails, its part is dropped and the reason is written here.

## 1. What is known

| # | Fact | Source |
|---|---|---|
| K1 | The server writes eight element types: Rectangle, RoundedRectangle, Ellipse, Line, Button, Lamp, Frame, TextField. Every other type is read as members with ids, and the write tools refuse it | `Resources/visu-map.json`, `VisuMap.Get` |
| K2 | The member ids are CRC-32 of the node path, the same in CODESYS and TwinCAT; the map was generated in CODESYS and every writable entry was checked in XAE (V6) | `SPEC_0_5.md` section 5, `PROBES.md` V6 |
| K3 | A meter made by hand: XAE moves the scale end to a multiple of the main step (scale 0 - 120 with a main step of 20 in the pilot, after 0 - 110 was rejected) | pilot, manual block 5b |
| K4 | A table keeps its data array in member `3234392039` as `DataVariableInformation` (`DataArrayType`, `ColumnNames`, `Bounds` with `Identifier` and value). XAE does not rename it, the build fails after a rename, and since 0.6.5 the server finds it as text and warns | `PROBES.md` H11 |
| K5 | `VisuFrames.Parse` refuses every line that is not `name : TYPE;`. It reads both what `set_visualization_interface` gets and the interface of an existing page that a new frame shows, so an interface written by hand with a comment blocks every frame of it | `VisuFrames.cs`, `VisuTools.TargetInterface` |
| K6 | `Refusal` compares a value whose type is an alias with a structure parameter. F2 showed the real defect (level C): the variable check follows aliases, the type of a `VAR_IN_OUT` parameter is taken as written, so a page with `VAR_IN_OUT p : A_Pos` gets no frame from the server, whatever the variable | `VisuFrames.Refusal`, `PROBES.md` F2 |
| K7 | `SetParameter` finds the node of a parameter in the tree of member `363316305` with `First(...)` and then `Child(...)!`: a frame whose tree lacks the node ends with an `InvalidOperationException` or a `NullReferenceException` and its stack, not with a reason. The other lookups of the method throw a `ToolException` | `VisuEditor.Frames.cs` |

## 2. Release 0.7.0 - fixes to frames

### 2.1 Probes (M28, part F)

On a throwaway project, by script, except where noted. A dialog stops the probe; nobody clicks.

| # | Question | Pass |
|---|---|---|
| F1 | An interface written by hand in XAE (the maintainer, one page from an exact list, about 2 min) with `//` at the end of a line, `//` on a line of its own, `(* *)` at the end of a line, `(* *)` over two lines, and a comment between `VAR_INPUT` and the first line. A frame on it made by hand, saved; then the same frame made by the server from the interface with the comments taken out | XAE keeps the comments in the interface; the nodes of the frame hold no trace of them; the server's frame equals the hand-made one except ids; 0 errors with a client; same after reopening |
| F2 | `ST_Pos` and `A_Pos : ST_Pos` (alias). Values into a `VAR_INPUT stPos : ST_Pos`: a variable of type `A_Pos`; into `VAR_INPUT aPos : A_Pos`: a variable of type `ST_Pos`; the same pair by `VAR_IN_OUT`; an alias of an alias | Known for each case: 0 errors, a warning or an error, and its text |

### 2.2 Rules

1. **Comments in an existing interface** (F1 passed: XAE keeps the comments in the interface only). When the server reads the interface of a page that a frame shows (`add_visu_elements`, `update_visu_elements`, `rename_symbol`), it takes out `//` and `(* *)` comments with the ST lexer before `Parse`, also a comment that holds `;`, `:` or `END_VAR`. The interface itself is never written. F1: the frame holds nothing of a comment, and the server's frame from the interface without comments equals the hand-made one.
2. `set_visualization_interface` still refuses comments, initial values and pragmas in what it is given: I1 did not probe them in a written interface. Pragmas (`{attribute ...}`) and initial values in an existing interface stay refused as now, with the reason.
3. **Alias as a value** (from F2). Before any comparison of a value with a parameter, aliases are followed on both sides, as the variable check already does for the value: the parameter type too (`A_Pos` to `ST_Pos`, also over several aliases). Then the rules of 8.4 apply unchanged: a `VAR_IN_OUT` needs the same type at the end, a `VAR_INPUT` is refused only for the pairs of I8. An alias and its structure are never refused against each other, by `VAR_INPUT` or `VAR_IN_OUT`. The nodes of the frame keep the type as written in the interface (`A_Pos`), as the server writes it now (F2: 0 errors; a frame of an alias made by hand was not compared). The case `VAR_IN_OUT A_Pos` that F2 could not build is part of the smoke test of 0.7.0, with a build.
4. **Missing node.** Every lookup of `SetParameter` and of the methods it calls throws a `ToolException` that names the frame and the parameter, says "Nothing was changed" and asks the user to open the frame in XAE, press OK in its parameter dialog and save. No other exception leaves it.
5. Unit tests: a fixture with the comments of F1 (invented names); the pairs of F2; a frame fixture with the node of one parameter taken out of the tree, and one with the value member taken out of the copy of the reference node.

### 2.3 Done when

Unit tests green; `smoke_visu.py` adds a page with a commented interface (written by the smoke test through the import, as F1 shows XAE writes it) and a frame of it; `smoke_all.py` twice; the maintainer's look in XAE at the frame of F1.

## 3. Release 0.7.1 - bar display and meters

### 3.1 Probes (M28, part E)

| # | Question | Pass |
|---|---|---|
| E1 | The form: the maintainer makes one bar display, one meter 180° and one meter 360° in XAE on a throwaway page, from one exact list (value variable, scale start and end, main and sub step, one colour range), and saves after each (about 5 min). Type names, members, ids, where the variable and the scale are kept | A list of the members of each type that depend on the list, and those that are fixed |
| E2 | The map: the generator of `SPEC_0_5.md` section 5 for the three types, `crc32(node) == CRCIdNumber` | Entries for the three types in `visu-map.json`; the differences are listed |
| E3 | The server builds each element from the fixture of E1 with other values and imports it | XAE shows it with the values; 0 errors with a client; same after reopening; a wrong variable gives a build error |
| E4 | A scale end that is not a multiple of the main step (K3), written by the import | Known: what XAE shows, builds and saves |
| E5 | `rename_symbol` and `find_references` on the value variable of each type; `rename_object` of its variable list | The places are found and changed as for a lamp; or listed as places that the server cannot write (H11) |

| Gate | Condition | Otherwise |
|---|---|---|
| G12 bar display | E1 - E3 and E5 pass | Bar display stays read-only |
| G13 meters | E1 - E3 and E5 pass for both meters | The meter that failed stays read-only; the other one is released |

### 3.3 Decision (2026-12-23, maintainer)

G12 and G13 open: E1 - E5 passed for the bar display and both meters. The value is member `2216112`, an expression like the variable of a lamp; E5 showed that `find_references` finds it and that `rename_object` of its variable list is done by XAE. A new page built from another one gets its own GUIDs in `GeneratedLMMDescriptions` (E3); the server never copies a page, and elements added to a page keep that page's language model.

### 3.2 Tools (M30)

No new tools; the tool list stays at 51.

- `list_visu_element_types` lists the new types with their verified properties; `add_visu_elements` and `update_visu_elements` take them; `get_visualization` names their properties.
- The writable properties are those that E1 and E3 verify (position, value variable, scale start, end and steps, colours and colour ranges as far as verified); every other one is read-only, as now.
- A scale end that is not a multiple of the main step is written as given, without a refusal or a note: XAE keeps it in the file and after reopening, and the editor shows what was expected (E4).
- The variable check, `find_references` and the renames include the value variable and every other variable member of the new types.
- Details decided in M30 (2026-12-23): the colour area is written only as the first area of the template (`Areas[0]` begin, end and colour, flat members as in E1 and E3); more areas, or none, need a change of the tree in the member of the array and stay for the user; an element without a colour area (a meter made by hand, as in the pilot) gets none from the server, the change is refused with the reason. A new element needs `Value`, and `Value` cannot be removed: the template keeps the member where XAE has it (E1, E3), before the flag. A main step or subscale of 0 or less is refused. No tap or toggle input for the three types. The label text `"Zeigerinstrument"` of the meters (member `2511968087`) is no static text with an id; the server leaves it as XAE writes it.

## 4. Release 0.7.2 - table

### 4.1 Probes (M28, part E)

| # | Question | Pass |
|---|---|---|
| E6 | The form: the maintainer makes a table in XAE with a data array of a structure with three fields (the array variable set in the configuration), saves; then removes one column and saves again | The members of the table and of each column; what XAE adds by itself when the array is set |
| E7 | The server builds a table from the fixture of E6 with another array of another structure, with all columns, and imports it | XAE shows the columns; 0 errors with a client; same after reopening; no dialog |
| E8 | The server changes the data array of an existing table (another variable of the same type; then another type) | Known: which members change; 0 errors or the build's reason |

| Gate | Condition | Otherwise |
|---|---|---|
| G14 table | E6 and E7 pass | The table stays read-only and H11 stays as it is; the reason is written here |

### 4.3 Decision (2026-12-23, maintainer)

G14 opens, with two limits from E6 and E7; E8 passed, so `update_visu_elements` changes the data array and the places of H11 become writable.

1. Columns. Four of the ten members of a column could not be named (E6), so their ids exist only for the columns of a fixture. In M31 the maintainer makes once a table on a structure with ten fields; the server writes a table with at most ten columns from it, and refuses a structure with more fields, naming the limit. The columns of the fixture that a structure does not need are left out.
2. `LMGuids`. The table element has two GUIDs of its own in `LMGuids` (the complex initialization of the data array). Every table that the server adds gets new ones; a copy that keeps them makes the build fail with "Unknown type: '__Visu_ComplexInitialization_...'" (E7).
3. A change of the data array changes every member that names it: the data array, the three expressions of each column, `DataVariableInformation` (array type, column types and names, row count, bound) and the row count of each column (E8). The build refuses a table whose `DataVariableInformation` does not fit the declaration (E8, control), so `rename_symbol` and `rename_object` change it with the names.

### 4.2 Tools (M31)

`add_visu_elements` adds a table with a data array (`ARRAY[...] OF <structure>`) and one column per field, in field order. `update_visu_elements` changes the data array, and the places of H11 become writable: `rename_symbol` and `rename_object` change them instead of warning. The columns themselves (width, header, format) are changed in XAE.

Rules, from the fixture of M31 (`dev/PROBES.md`, "Table: the fixture with ten columns") and the maintainer's decision of 2026-12-23 (points 1 - 5):

1. Field types. Only the ten types of the fixture are written: `BOOL`, `INT`, `DINT`, `UDINT`, `WORD`, `REAL`, `LREAL`, `STRING` (without a length), `TIME`, `BYTE`, as `Bool`, `Int`, `DInt`, `UDInt`, `Word`, `Real`, `LReal`, `String`, `Time`, `Byte` in `ColumnTypes`. Any other field type (an enumeration, `STRING(80)`, `DT`, a structure) is refused with the field and its type: XAE writes `Userdef` or other classes for them (the pilot's alarm table), which no fixture shows. A structure that extends another one is refused too.
2. Bounds. One dimension; the lower bound a whole number, the upper bound a whole number or a `VAR_GLOBAL CONSTANT` with a whole number as its value, written plain (`nRows`, found in the list of the array first, then in every list) or qualified (`GVL_Size.nMax`). The server reads the value from the declaration. `DataArrayType` keeps the bounds as written (`ARRAY [1..nRows] OF ST_Ten`); `Bounds` has one entry, the qualified constant and its value. A number as the upper bound gives an empty `Bounds`: no table of XAE shows this form, so a live test decides (section 4.4); if the build or a reopening refuses it, numbers are refused.
3. A new table. Built from the table of the fixture: one column per field, at most ten (more fields are refused, naming the limit), the column members of the other columns left out, the counter of the columns and `iColumnCount` set to the number of fields, new GUIDs in `LMGuids` (4.3 point 2). A Table needs `Data array` in `props`; it has no tap or toggle input and no label. Its name is always `Table`, as with a `Line`: XAE builds a table with another name to "At least one statement is expected" (PROBES, "Table: the name of the element"); another name is refused, and several tables may have it.
4. Another data array. `update_visu_elements` with `Data array` keeps width, alignment, template, format and the flag of each column that stays; writes the three expressions, the row count and the index of each column, the counters and `DataVariableInformation` again; deletes the members of the columns that go; adds the missing ones from the fixture. The same array gives the file of XAE byte for byte. A table with a member that the server does not know (such as a hidden column, E6, whose member is known for column 2 only) is refused: the user sets the array in XAE.
5. Renames. The data array, the three expressions of each column and in `DataVariableInformation` the array type, the column names and the identifier of the bound are places that `rename_symbol` changes and `find_references` lists, as writable. After `rename_object`, the server corrects what XAE has left in these places of every table (H11). A table of a type that the server does not know stays as in 0.6.5: found as text, with the warning.
6. The variable check reads `[INDEX]` of a column as an index of the array.

### 4.4 Done when

Unit tests on the fixture (the same array gives the same bytes; another structure and back; refusals; every place found and renamed). Live (`smoke_visu.py`): a table added with a constant and with numbers as bounds, refusals, another data array, a rename of the list, the structure and the constant; build 0 errors with a client, also after reopening, no dialog. Pilot: the hand-made alarm table read, a rename that touches a table, build and reopening. The maintainer opens a table made by the server in XAE.

## 5. The maintainer's part

| When | What | Once |
|---|---|---|
| M28 | F1: one page with comments and a frame; E1: three elements; E6: one table; each from one exact list, save after each step | yes |
| M31 | A table on a structure with ten fields, the fixture of 4.3 rule 1 | yes |
| Before each release | Look at the pages in XAE and edit one by hand | per release |
| After 0.7.1 and 0.7.2 | Pilot on a new branch of the pilot copy from its base tag: the meters and the table that are already there (pilot, manual blocks 5b and 5c), read, changed by the server, build 0/0 | per release |

## 6. Safety

- The guards, the trial import, the hash check and the backup of 0.5 and 0.6 apply to the new types.
- A new type is written only from a template that a probe verified; there is no way to write a raw id.
- Nothing is activated; no client, task or library reference is created.
- The unit test of the exact tool list (51) and of the forbidden calls stays.
- A probe result that contradicts this file is written here first, then the code is changed.

## 7. Milestones

| M | Content | Release |
|---|---|---|
| M28 | Probes F1, F2, E1 - E8 on a throwaway project; gates G12 - G14 decided with the maintainer | |
| M29 | Section 2: comments, alias, missing node; docs; `smoke_all.py` twice | **0.7.0** |
| M30 | Bar display and meters; docs; `smoke_all.py` twice; pilot | **0.7.1** |
| M31 | Table, as G14 decides; docs; `smoke_all.py` twice; pilot | **0.7.2** |

## 8. Not in 0.7

Other element types (trend, histogram, potentiometer, slider, image, alarm table), text lists beyond the ids, image pools, styles, `WriteVariable` and `ExecuteST` actions, writing comments or initial values with `set_visualization_interface`, `WSTRING(n)` parameters, 4026, online access.

## 9. Risks

| Risk | Answer |
|---|---|
| A meter or table has members that depend on each other (scale and steps, columns and array) and XAE corrects them only in its editor | E3, E4, E7 compare after reopening; what XAE would correct is refused |
| The import of a table without the editor gives no columns, or a page that crashes XAE at the next opening | E7 on a throwaway project, the reopening is part of the pass; G14 closes otherwise |
| Comments taken out change the meaning of a line (a comment inside a type) | The lexer takes out whole comments only; F1 has such cases; a line that is still not `name : TYPE;` is refused as now |
