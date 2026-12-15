# SPEC 0.2 - libraries, tasks, references

Status: **approved** 2026-12-15: the maintainer accepted the proposals in advance. Base: `SPEC_CORE.md`; its rules (git guard, login guard, read back, saving, no runtime effect) apply to every new tool. Probe results below are from TwinCAT 3.1.4024.78 on a throwaway project.

## 1. Probes

| # | Question | Result |
|---|---|---|
| L1 | Library references | `ITcPlcLibraryManager.References` of `TIPC^<plc>^<plc> Project^References`: placeholders (`ITcPlcPlaceholderRef`, default and effective resolution) and fixed libraries (`ITcPlcLibrary`) |
| L2 | Installed libraries | `ScanLibraries()`: one entry per library, its newest installed version and company (189 on the maintainer's PC, under 1 s) |
| L3 | Library contents | `ITcPlcLibraryManager2.ProduceLibrarySignatures(ref)`: XML with functions, function blocks, GVLs, inputs, outputs, constants and comments. **Only for referenced libraries** (a scanned, unreferenced one gives an empty list). **No methods, properties, interfaces, struct fields or enum values**: types appear by name only. `ITcLibraryManager.GetLibraryIecDeclaration` is not available (`E_NOINTERFACE`) |
| L4 | Add | `AddLibrary(name, "*", company)` adds a **fixed** reference to the newest version. `AddPlaceholder(name, name, "*", company)` adds a placeholder like those of the template; it also writes a `PlaceholderResolution` with the same `*`. No unsaved document appears: saving the project writes the `.plcproj` Unlike the XAE dialog it writes no `<Namespace>` (the effective one is the same); `ConsumeXml` of a `VSProperty` `Namespace` on the placeholder item adds it. The `PlaceholderResolution` entry (`*`, so no change of version) cannot be avoided: `AddPlaceholder` with null resolution, `SetEffectiveResolution` with nulls and a `Resolution` property `[Default]` all keep it |
| L5 | Remove | `RemoveReference(name)` removes a placeholder by its name |
| T1 | Task settings | `ProduceXml` of `TIRT^<task>`: `TaskDef` with `CycleTime` (100 ns units), `Priority`, `AmsPort`, `AutoStart`. Base time per CPU in `TIRS` (`BaseTime`, 100 ns) |
| T2 | Change | `ConsumeXml("<TreeItem><TaskDef><CycleTime>..</CycleTime><Priority>..</Priority></TaskDef></TreeItem>")` on `TIRT^<task>` changes the `.tsproj`; the build updates the context of the PLC instance. The `CycleTime` comment in the `.TcTTO` file is not updated by XAE (informational only) |
| T3 | Program calls | Children of the PLC task reference `TIPC^<plc>^<plc> Project^<task>` (item type 621) in call order. `CreateChild(program, 650)` appends a call; **`bstrBefore` is ignored** (also with a full path or an index), so an insertion takes the later calls off and appends them again. `DeleteChild(program)` removes a call |
| T4 | New task | `TIRT.CreateChild(name, 1)` (AMS port and priority are assigned), then `<plc> Project.CreateChild(name, 621)` links the PLC task reference by name. Build succeeded |

## 2. Tools (8 new, 35 in total)

### Libraries

| Tool | Description |
|---|---|
| `search_libraries` | `query` (text, case ignored). `scope: installed` (default): installed libraries by name, newest version and company. `scope: referenced`: elements of the referenced libraries by name or comment, with library and kind |
| `get_library_info` | A referenced library: its elements by kind with the first comment line. With `element`: inputs, outputs, in-outs and constants with types and comments. States what the API does not give (L3) |
| `add_library` | Add a library as a placeholder resolved to `*` (newest installed), like the template. `version` fixes a version instead; `company` when the name is not unique. Refuses when the library is already referenced or not installed. Saves; the reply gives the resolved version |
| `remove_library` | Remove a library reference by the name `list_project_libraries` shows. Saves; the reply lists objects whose code uses names of the library (from its signatures) and asks for a build |

`add_library` and `remove_library` never change the version of another reference.

### Tasks

| Tool | Description |
|---|---|
| `list_tasks` | Every task: cycle time, priority, AMS port, auto start, and per PLC project the programs it calls in order |
| `configure_task` | One task: `create`, `cycleTime` (IEC literal, e.g. `T#10MS`), `priority`, `addPrograms` (optional `before`), `removePrograms`, `dryRun`. Saves |

Checks before any change: the cycle time is a positive multiple of the base time of the task's CPU; no other task has the same priority; added programs exist and are programs; a program is not called twice by one task. Deleting a task stays in XAE.

### Code

| Tool | Description |
|---|---|
| `find_references` | Where an identifier occurs as a whole word outside comments and strings, case ignored (IEC). Object, section, line, text; plus task calls of a program. `scope`: paths to limit the search |
| `rename_symbol` | Rename an identifier at every place `find_references` finds, within `scope`. `dryRun` is **true by default** and lists every change. Refuses an object name (use `rename_object`), an invalid or reserved new name, and a new name that already occurs. All objects change or none; written text is read back |

`rename_symbol` is textual, not semantic: a local variable `n` in two blocks is two symbols to the compiler but one word to the tool. `scope` limits it; the reply says so, and the instructions ask for a build after it.

## 3. Safety

- All change tools go through `ChangeRunner` (git and login guard, outcome unknown on early end).
- `ConsumeXml` is used only in the task code, with XML built from checked numbers, and for the namespace of a new placeholder, with the value XAE reports. The unit test that forbids it elsewhere stays.
- Task settings take effect only on the target after activation, which the server cannot do.

## 4. Milestones

| M | Content | Done when |
|---|---|---|
| M5 | Library tools | Unit tests; live: add, info, search, remove with uses, build |
| M6 | Task tools | Unit tests; live: list, change, create, add and remove calls, build |
| M7 | `find_references`, `rename_symbol`, guides, docs, `smoke_all` | Full smoke passes twice; the maintainer's live test |

The maintainer's live test and the approval for commit, push and tag `v0.2.0` come after M7.
