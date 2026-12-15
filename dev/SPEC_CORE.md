# SPEC_CORE - twincat-mcp 0.1.0

Status: **approved** 2026-12-14. Progress: `CHANGELOG.md`.

## 1. Goal

A standalone MCP server that lets a model edit and build TwinCAT 3 PLC projects in the engineer's own XAE session. It is the TwinCAT counterpart of `codesys-mcp`: same working method, same tool names where the meaning is the same, same documentation layout.

Primary loop: read code -> change code -> build -> read errors with object, section and line -> repeat.

### In scope for 0.1.0

- Session: adopt a running XAE or launch one, report state and modal dialogs.
- Solution: create, open, save, close, project facts (versions, libraries, target).
- PLC objects: browse, read, search, create, change, rename, delete.
- Build with precise error locations.

### Out of scope for 0.1.0

ADS, login, download, activation, restart, target change, I/O, EtherCAT, NC, licenses, TwinCAT HMI, adding or removing libraries, coding-guideline engine. Section 12 lists what comes later. These tools are **absent from the 0.1.0 binary**, not merely disabled.

## 2. Origin and independence

- New repository with its own history. Not a GitHub fork, no upstream remote, no merges from upstream.
- Selected code from [janwillner/TwincatMCP](https://github.com/janwillner/TwincatMCP) at commit `a720889` (MIT) is a starting point. It is copied file by file, reviewed, renamed to our namespace and then ours to change.
- MIT requires the original notice to stay with substantial copied portions. `LICENSE` therefore carries both lines, as in `codesys-mcp`:
  - `Copyright (c) 2026 Jan Willner`
  - `Copyright (c) 2026 László Gyurkovics`
- `README.md` names the origin in one sentence. `dev/ORIGIN.md` lists each adopted file with its source path, so the notice can be dropped once nothing of it remains.

### What is taken over

| Source file (lines) | Treatment |
|---|---|
| `Core/StaComThread` (140), `MessageFilter` (78), `RunningObjectTable` (59), `ComRegistration` (58), `TcException` (25), `Json` (19), `ComCapability` (19) | Adopt, light edits |
| `Core/TreeInfo` (106), `Core/ArgumentCheck` (158), `Plc/StCode` (323), `Plc/PlcObjects` (310), `Plc/PlcTree` (282) | Adopt after review |
| `Core/XaeSession` (1022) | Rewrite, reusing the attach / launch / solution parts; it mixes session, guideline and dialog code |
| `Plc/PlcBuildOutput` (133) | Keep the pane capture idea, rewrite the parser (section 8) |
| `Runtime/XaeWindows` (80) | Rewrite (section 7) |
| `Tools/*` (6578) | Not copied; our tool surface is different |
| Guidelines, Ads, Io, Motion, Libraries, Runtime | Not taken |

Unit tests of adopted files are adopted with them.

## 3. Stack

**C# on .NET 10, one process, official `ModelContextProtocol` SDK, stdio.** `codesys-mcp` is TypeScript because CODESYS only offers an in-IDE IronPython API and needs an IPC bridge. TwinCAT offers typed COM, so a second language and a bridge would add failure modes and no benefit. .NET 10 driving the 32-bit 4024 shell out of process was proven live in Phase 1.

- Interop: NuGet `Beckhoff.TwinCAT.TCatSysManager` with embedded types, `envdte`, `envdte80`. The build needs no TwinCAT, so CI can run on a plain Windows runner.
- The interop package describes the 4026 interfaces. Anything newer than `ITcSysManager15` / `ITcPlcIECProject3` must go through a capability check with a clear "needs TwinCAT x.y" error.
- Delivery: self-contained `win-x64` publish, so the engineering PC needs no .NET installation. The portable SDK stays a development tool.
- All logs go to stderr, stdout carries only the protocol, UTF-8 without BOM.

```text
src/TwinCatMcp/
  Program.cs  Cli.cs  ServerInfo.cs  DetectReport.cs
  Com/        STA thread, message filter, ROT, ProgID detection, capabilities
  Session/    XaeSession, DialogProbe, PendingCall, SolutionInfo
  Plc/        PathMapper, ObjectReader, ObjectWriter, TextEdit, BuildRunner, DiagnosticsParser
  Safety/     GitGuard, VersionGuard
  Tools/      one file per group
  Resources/  st-dialect.md, workflow.md
tests/TwinCatMcp.Tests/       unit tests, no TwinCAT needed
dev/                          SPEC_CORE.md, ORIGIN.md, PROBES.md, SMOKE_TEST.md, smoke/
README.md  ARCHITECTURE.md  CHANGELOG.md  CLAUDE.md  LICENSE
```

## 4. Command line

| Option | Meaning | Default |
|---|---|---|
| `--progid <id>` | DTE ProgID | `$TWINCAT_MCP_PROGID`, else the newest registered `TcXaeShell.DTE.*` |
| `--solution <path>` | Solution this server is bound to; every other solution is refused | none |
| `--no-launch` | Only adopt a running XAE, never start one | off |
| `--allow-no-git` | Allow changes to a solution outside a git work tree | off |
| `--timeout <ms>` | Default COM call timeout | `60000` |
| `--build-timeout <ms>` | Build timeout | `300000` |
| `--detect` | Print installed shells, TwinCAT versions and a ready-to-paste MCP config, then exit | - |
| `--verbose` / `--debug` | Logging | off |

- Version-independent `VisualStudio.DTE` is never used: on the maintainer's PC it can resolve to a VS 2010 shell. Full Visual Studio works only with an explicit versioned ProgID.
- Start is always lazy: nothing is launched or attached until a tool needs XAE.

## 5. Session rules

1. **Adopt first.** If the requested solution is open in a running XAE, use that instance. Otherwise start a new visible one, from the desktop and not as a child of the server (`PROBES.md`). Several matching instances: fail and list them with process ids.
2. **Ownership.** Only an instance this server launched may be closed by it. An adopted one is never quit, its solution is never closed, and its settings (`SuppressUI`, silent mode, visibility) are restored on release.
3. **Server exit** leaves every XAE running.
4. A dead instance (`RPC_E_DISCONNECTED`, server unavailable) resets the session with a clear message. There is no silent relaunch.
5. Adopting needs the same elevation level on both sides. If a shell process exists but is not in the Running Object Table, the error says so.
6. Logged-in XAE: change and build tools are refused with "logged in to PLC, log out in XAE first". The server never logs out by itself (the janwillner behaviour is dropped, it changes the engineer's session without asking).

## 6. Tools (27)

Descriptions are model-facing, about 150 characters. Names match `codesys-mcp` where the meaning matches.

### Management (3)

| Tool | Description |
|---|---|
| `launch_xae` | Adopt the running XAE that has the solution open, or launch one |
| `shutdown_xae` | Close an XAE launched by this server; refuses for an adopted one |
| `get_xae_status` | Server version, running instances, adopted one, solution, login state, pending call, open dialog. Works while XAE is blocked |

### Project (7)

| Tool | Description |
|---|---|
| `open_project` | Open a `.sln` or `.tsproj` after the version check of section 9 |
| `create_project` | New solution with one TwinCAT and one PLC project. Refuses an existing non-empty folder |
| `save_project` | Save all |
| `close_project` | Close the solution in an owned instance. Unsaved changes: refuse unless `save` is given |
| `get_project_info` | TwinCAT version of the project and XAE, pinned or not, PLC projects, library references with resolved versions, target, git state. No changes |
| `compile_project` | Build and return structured messages (section 8) |
| `get_compile_messages` | Messages of the last `compile_project`, optionally for one object. No build |

### Code (16)

| Tool | Description |
|---|---|
| `browse_project` | Object tree with kinds; `rootPath`, `maxDepth`, `includeMembers`, `glob` |
| `get_pou_code` | Declaration and implementation of one object with a content `hash`; `section`, line range, `includeChildren` |
| `get_all_pou_code` | Bulk read with paging |
| `search_code` | Literal or regex search over all textual code, hits as object, section, line |
| `replace_in_pou` | Ordered exact-text edits, all or nothing, each match unique unless `replaceAll`; `dryRun`, diff in the reply |
| `set_pou_code` | Replace declaration and/or implementation |
| `create_or_replace_pou` | One ST POU with its methods, properties and actions in one call; `dryRun` |
| `create_pou` | Program, Function Block, Function or Interface |
| `create_method` | Method on a Function Block, Program or Interface |
| `create_property` | Property with Get and / or Set |
| `create_action` | Action on a POU |
| `create_dut` | Structure, Enumeration, Union or Alias |
| `create_gvl` | Global Variable List |
| `create_folder` | Folder |
| `rename_object` | Rename one object. XAE rewrites the references itself (P5); the reply lists the changed objects |
| `delete_object` | Delete one object. Refuses the PLC project, references, tasks and non-empty folders; the reply lists textual uses |

### Libraries (1)

| Tool | Description |
|---|---|
| `list_project_libraries` | References with placeholder, requested and resolved version, company. Read only |

### Resources

`twincat://guide/st-dialect` (TwinCAT ST facts models get wrong, frequent compiler errors) and `twincat://guide/workflow` (which tool for which change).

### Common rules

- **Paths:** `Plc1/POUs/FB_Motor/Reset`. The server maps them to `TIPC^Plc1^Plc1 Project^POUs^FB_Motor^Reset`. Tree paths with `^` are accepted too. An ambiguous path is an error that lists the candidates. The PLC project name may be omitted when there is only one.
- **Omitted is not empty:** an omitted section stays unchanged, an empty string clears it. This differs from `codesys-mcp`, where empty is a no-op, and is stated in the tool descriptions.
- **Conflict check:** every change tool takes an optional `expectedHash` from `get_pou_code`. The engineer works in the same window, so a mismatch is refused with the current text.
- **Read back:** after each write the object is read again and compared. A difference is an error, never a success with a remark.
- **Graphical bodies** (FBD, LD, SFC, CFC, UML): the declaration is readable and writable, the implementation is reported as graphical and never written.
- **Line ends:** `\n` in the API, whatever XAE uses inside. A round trip must not create a diff on disk.
- **Saving:** a successful change is saved to disk, as in `codesys-mcp`. Text changes save only the file of that object (P1). Creating, renaming and deleting also change the `.plcproj`, which needs a save of everything: if other documents are unsaved, the tool refuses and names them. A build always saves everything, as in the IDE.
- **No escape hatch:** there is no tool for arbitrary IDE commands or raw tree XML.

## 7. Blocked XAE: dialogs, busy state, timeouts

All COM work runs on one STA thread. While a modal dialog is open, the running call does not return and everything behind it would hang. The handling is therefore outside that thread and central for **all** tools.

1. `IOleMessageFilter` retries `SERVERCALL_RETRYLATER` until the call timeout.
2. After 10 s, then every 5 s, the probe checks by plain Win32 whether the main window is disabled and a visible window owned by it exists. This covers WPF windows as well; a check for class `#32770` alone missed one in Phase 1.
3. A found dialog fails the call at once: `XAE dialog is open: <title> - <text> [<buttons>]`. **Nothing is ever clicked by the server.**
4. The original call is still pending. Until it ends, further COM tools fail immediately with `XAE is blocked by <tool>, started <n> s ago`, instead of queueing. `get_xae_status` keeps working.
5. A change tool that timed out reports `outcome unknown, read the object before retrying`, never "failed".

## 8. Build messages

Phase 1 output on 4024.78:

```text
...\POUs\MAIN.TcPOU(8) : error: Cannot convert type 'STRING(INT#6)' to type 'BOOL'
...\POUs\FB_Pump.TcPOU;FB_Pump.Reset(4) : error: Identifier 'nincsIlyen' not defined
```

- The part after `;` is the member. The object path is `Plc1/POUs/FB_Pump/Reset`.
- The number is **not** a line of the file. It counts the declaration lines and then the implementation lines: with `D` declaration lines, `n <= D` is declaration line `n`, otherwise implementation line `n - D`. `D` counts the empty line after a final line end. Confirmed for every kind with code (P3).
- A message may have no number. If the mapping is not certain (object changed since the build, number out of range), the raw number is returned and marked as such. No guessing.

```json
{
  "severity": "error",
  "code": null,
  "message": "Identifier 'nincsIlyen' not defined",
  "object": "Plc1/POUs/FB_Pump/Reset",
  "section": "implementation",
  "line": 2,
  "sourceLine": "n := nincsIlyen;",
  "xaeLine": 4
}
```

- Reply order: success, error and warning counts, then messages with errors first. Warnings are capped, the number of hidden ones is stated.
- `The operation could not be completed` is dropped when real errors exist. If it is the only message, it is kept together with the raw build output.
- Success comes from the failed-project count **and** the compiler summary. If they disagree or the summary is missing, the result is `unknown` with the raw output.
- XAE reports 0 warnings for an unchanged project. The warnings of the last build are repeated if the code is the same, otherwise the reply says that they are unknown.
- The last result is kept in the server with a source fingerprint. `get_compile_messages` marks it `stale` after a later change. (In Phase 1 the second read of the pane had lost the real errors.)
- 4026 adds codes such as `C0007`; the parser accepts both forms. German output is accepted for the summary line.

## 9. Safety

1. **No runtime effect in 0.1.0.** No tool can activate, restart, log in, download, write variables or change the target. A unit test checks the registered tool names against an exact list, and another checks that the source contains no call to `ActivateConfiguration`, `StartRestartTwinCAT` or `ITcPlcOnline.Login`.
2. **Git guard.** Change tools refuse a solution outside a git work tree unless `--allow-no-git` is set. `create_project` applies the same check to its target folder, so run `git init` there first. This enforces "work on copies under git". The reply also warns when the work tree was already dirty before the first change of the session. The server never commits; committing stays with the agent workflow.
3. **Version guard.** `open_project` reads `TcVersion` (and the pin flag) from the `.tsproj` **before** opening:
   - same version: open;
   - project pinned to a version that is not installed, or newer than the installed one: refuse;
   - older and not pinned: refuse with both versions shown, unless `acceptVersionChange: true` is passed, because saving could rewrite the version.

   For an adopted session the same facts are reported before the first change.
4. **Library versions** are never changed by this server in 0.1.0.
5. **Human control.** A model can set any tool argument, so a `confirm: true` argument is not a human confirmation. Real limits are the things only the maintainer sets: command line options and the MCP client's permission prompts. Read-only tools carry `readOnlyHint`, deleting ones `destructiveHint`.
6. No telemetry and no network access.

## 10. Open probes (first milestone, throwaway `testbed` only)

| # | Question | If the answer is bad |
|---|---|---|
| P1 | Can one changed object be saved without saving unrelated editor changes? | Save All, only if no other document is dirty; otherwise leave unsaved and say so |
| P2 | Does a COM read return unsaved text of an open editor, and does a COM write reach that editor without a reload prompt? | Refuse to write objects with a dirty editor |
| P3 | Line numbering for property accessors, actions, transitions, interfaces, GVLs, `VAR CONSTANT` blocks | Return `xaeLine` only for the affected kinds |
| P4 | Is "logged in" readable on 4024 without side effects? | Report unknown and warn |
| P5 | Does rename through the tree item keep the file name, GUID and `.plcproj` entry consistent? | Leave `rename_object` out of 0.1.0 |
| P6 | Real `RPC_E_CALL_REJECTED`: provoke it and confirm the retry. Phase 1 did not reproduce it | Keep the filter, list it as not live-verified |
| P7 | How does 4024 mark a pinned project in the `.tsproj`? | Treat every version difference as a refusal |

**Done 2026-12-14, results in `dev/PROBES.md`.** P1-P6 gave usable answers; P7 is read from the XAE binaries only. A rule in this spec that a probe contradicts is changed here first, then in code.

## 11. Milestones and acceptance

| M | Content | Done when |
|---|---|---|
| M0 | Repo skeleton, license, CI, CLI, `--detect` | CI builds and tests without TwinCAT; `--detect` finds 4024.78 and `TcXaeShell.DTE.15.0` |
| M1 | Probes, session, dialog handling, read tools | Adopts an open XAE and leaves it running on exit; two dialog types (`#32770`, WPF) reported within 15 s |
| M2 | Change tools, git and version guard | Round trip below passes; git diff contains only intended changes |
| M3 | Build and messages | Errors in a PROGRAM, FB body, method, accessor, DUT and GVL map to the right object, section and line |
| M4 | Docs, smoke script, 0.1.0 tag | Full smoke test passes twice in a row on a fresh `testbed` |

Each milestone ends with a live test by the maintainer before the next one starts.

**Smoke test** (`dev/SMOKE_TEST.md`, scripted over real stdio MCP): create the project; create struct, enum, GVL, FB with method and property, interface; build clean; write `// őrző űrlap árvíztűrő` and `// ŐRZŐ ŰRLAP ÁRVÍZTŰRŐ °µ€` and compare in the API and on disk; inject one error per object kind and check the location; fix and build clean; edit the same object in the IDE and check that `expectedHash` refuses; open a dialog and check the report; check that a solution outside git is refused.

**Unit tests** (no TwinCAT): diagnostics parser with captured 4024 output, line mapping, path mapper, exact-text edits, hash, CLI, ProgID selection with a fake registry, version guard, git guard, tool list, description length.

## 12. Later versions

| Version | Content |
|---|---|
| 0.2 | `add_library`, `remove_library`, library contents (`search_libraries`, `get_library_info`), tasks, `find_references`, rename with references |
| 0.3 | Read-only ADS: state, read and monitor variables. Registered only with `--enable-online` |
| 0.4 | Login, download, activation, variable writes. Registered only with `--enable-online-write`, and only for targets named with `--allow-target <AmsNetId>` on the command line, local or remote alike |
| 0.5 | 4026 (`TcXaeShell.DTE.17.0`) live-verified, User Mode Runtime tests |

This was the plan of 2026-12-14. What the versions became: 0.3 check of all objects, I/O links and PLCopen (`SPEC_0_3.md`); 0.4 several and large PLC projects (`SPEC_0_4.md`); 0.5 PLC visualizations (`SPEC_0_5.md`). Online access (ADS, login, download) and 4026 have no version yet.

A source mirror like the one in `codesys-mcp` is not planned: TwinCAT already stores each POU as its own text file.

## 13. Decisions (confirmed 2026-12-14)

| # | Decision |
|---|---|
| D1 | Name `twincat-mcp`, matching `codesys-mcp` |
| D2 | C# / .NET 10 in one process instead of TypeScript |
| D3 | Change tools refuse a solution outside git by default |
| D4 | An empty string clears a section, unlike in `codesys-mcp` |
