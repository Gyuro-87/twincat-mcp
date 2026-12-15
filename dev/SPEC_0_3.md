# SPEC 0.3 - checks, I/O links, PLCopen exchange

Approved on 2026-12-15. Target: TwinCAT 3.1.4024.78. Rules from `SPEC_CORE.md` and `SPEC_0_2.md` stay.

The tools of 0.2 change code. 0.3 adds checks that a build does not give, links between PLC variables and I/O, and a way to move objects
between projects. The main gap of 0.2, no methods or interfaces of libraries, stays open (L6).

## 1. Probes

Done on 2026-12-15 with TwinCAT 3.1.4024.78 on a throwaway project. Details: `PROBES.md`, section 0.3.

| # | Question | Result |
|---|---|---|
| C1 | `CheckAllObjects` | **Passes.** Compiles unused objects and also interfaces that nothing implements. The messages reach the Build pane in the format of a build, ending with `Compile complete -- n errors, m warnings` (no `Build complete` line). Nothing is saved and no file changes; unsaved text is checked as it is. A message may appear twice |
| C2 | `RunStaticAnalysis` | **Dropped.** The call returns after 4 ms without an error and writes nothing, with clean and with faulty code. The XAE commands `Build.StaticAnalysis...` are disabled on this PC (no TE1200 license, no rules set in the project). `ExportToSarif` and the settings calls do not exist in 4024.78. A tool that reports nothing without saying why would look like a clean result |
| L6 | `GetLibraryIecDeclarationEx` | **Dropped.** 4024.78 has only `GetLibraryIecDeclaration`, on the object of `GetModuleManager()`, and it answered "not found" (`0x9811070C`) for every form of PLC library name tried. `get_library_info` stays as it is |
| I1 | Reading links | **Passes.** `ProduceMappingInfo` gives every link: owner paths, variable paths, offsets. `Var`/`VarCount` of the PLC instance and of the I/O items list the variables; `ProduceXml` of a variable gives type, bit size and direction |
| I2 | `LinkVariables`, `UnlinkVariables` | **Passes, but XAE checks almost nothing.** It refuses only a wrong direction and unknown names. It silently accepts a second link of the same variable and different sizes (`BYTE` to a 16 bit value). Two sources for one input open a **modal dialog at the next build** ("Mapping conflict!"). A new `AT` variable appears in the instance after a build. Links are stored in `<Mappings>` of the `.tsproj` when the project is saved |
| X1 | `PlcOpenExport`, `PlcOpenImport` | **Passes.** No dialog. Export refuses an existing file and unknown names; members and task references cannot be exported alone. Import without options refuses existing names ("Import conflict!") but **imports the rest**, and leaves empty folders. There is no target folder: objects go where `<ProjectStructure>` in the file says, else to the root. Wrapped in further `<Folder>` elements the structure goes into any folder, existing or new |

## 2. Tools (6 new, 41 in total)

### Checks

| Tool | Description |
|---|---|
| `check_all_objects` | Compile every object of a PLC project, also those no task uses and interfaces nothing implements. Reply like `compile_project`: outcome, errors and warnings with object, section and line. Read-only: saves nothing, so it needs no git. Does not replace the result of `get_compile_messages` |

### I/O

| Tool | Description |
|---|---|
| `list_io_links` | Links between PLC variables and I/O. `filter`: text in either side. `unlinked: true` lists the variables and channels without a link instead, with type and size; diagnostic values (`WcState`, `InfoData`, device state) only with a filter |
| `link_io` | Link one PLC variable to one I/O channel. Checks that both exist, direction and bit size match (a `BOOL` fits a `BIT`), and that neither side, nor a part of it, is linked already. `dryRun`. Saves |
| `unlink_io` | Remove the link of one PLC variable or one channel. Refuses when it has several links, unless the other side is given. `dryRun`. Saves |

Links take effect only after activation, which stays with the engineer. No tool scans hardware, creates or deletes I/O devices, or changes their settings.

### Exchange

| Tool | Description |
|---|---|
| `export_plcopen` | Export objects or folders (with members) to a new PLCopen XML file. A folder keeps its own name and what is below it. Refuses an existing file unless `overwrite`. Read-only for the project |
| `import_plcopen` | Import a PLCopen XML file, below `folder` if given. All or nothing: refuses before the import when a name exists, and removes what was added when XAE reports an error. `dryRun`. Lists what was added; build after it |

## 3. Safety

- Change tools (`link_io`, `unlink_io`, `import_plcopen`) go through `ChangeRunner`: git and login guard, commit before writing, outcome unknown on early end.
- No tool for activation, restart, login, download, variable writes, hardware scan or target settings. The unit test that keeps the tool list exact and forbids such calls (already `ActivateConfiguration`, `StartRestartTwinCAT`, `SetTargetNetId`, `GenerateBootProject`, login) also forbids `ScanDevices`, `AutoSaveProjectToTarget`, `ConsumeMappingInfo` and `ClearMappingInfo`.
- `ConsumeMappingInfo` and `ClearMappingInfo` are not used: one call replaces or removes every link. Links change one at a time.
- `import_plcopen` reads only a file the caller names (and passes XAE a temporary copy when `folder` is given); export writes only the named file.
- A linked variable that is renamed or removed makes the next build ask "Unrestored variables links found". The guide says: `unlink_io` first, link again after the build.

## 4. Milestones

| M | Content | Done when |
|---|---|---|
| M8 | Probes C1, C2, L6, I1, I2, X1; this spec updated with the results; tools that fail are dropped | Probe results in this file and `PROBES.md`, maintainer told what is dropped |
| M9 | `check_all_objects`, `export_plcopen`, `import_plcopen` | Unit tests; `smoke_checks.py` live |
| M10 | `list_io_links`, `link_io`, `unlink_io`; guides, README, CHANGELOG, ARCHITECTURE; `smoke_all.py` twice | `smoke_io.py` live; maintainer's live test; commit, push and tag `v0.3.0` on the maintainer's word |

## 5. Not in 0.3

- Semantic rename (a member of one block and its `instance.member` uses only): needs a type-aware index; a candidate for 0.4.
- Online access of any kind, also reading values: no runtime on the engineering PC and the hard rules.
- Creating or configuring I/O devices, NC axes, safety projects, HMI.
