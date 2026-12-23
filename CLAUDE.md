# CLAUDE.md - twincat-mcp

Orientation for a Claude Code session working on this repo on the maintainer's Windows engineering PC. Read first.

## What this is

`twincat-mcp` is a stdio MCP server, C# on .NET 10, that lets a model read, change and build TwinCAT 3 PLC projects in the engineer's own XAE (TcXaeShell) over out-of-process COM. It is the TwinCAT counterpart of [Gyuro-87/codesys-mcp](https://github.com/Gyuro-87/codesys-mcp): same working method, same tool names where the meaning is the same. Repo: [Gyuro-87/twincat-mcp](https://github.com/Gyuro-87/twincat-mcp), remote `origin`, branch `main`.

- **Target:** TwinCAT 3.1.4024.78, `TcXaeShell.DTE.15.0` (VS 2017 based, 32-bit shell). 4026 (`DTE.17.0`) is planned, not verified; the ProgID is never hard-coded.
- **Scope:** `dev/SPEC_CORE.md` (0.1, approved), `dev/SPEC_0_2.md` (0.2: libraries, tasks, references) `dev/SPEC_0_3.md` (0.3: check of all objects, I/O links, PLCopen), `dev/SPEC_0_4.md` (0.4: several and large PLC projects) `dev/SPEC_0_5.md` (0.5: PLC visualizations), `dev/SPEC_0_6.md` (0.6: backup, renames and variable check of visualizations) and `dev/SPEC_0_7.md` (0.7: bar display, meters and table; fixes to frames). A rule that a live probe contradicts is changed there first, then in code. Probe results: `dev/PROBES.md`.
- **Origin:** parts come from MIT-licensed janwillner/TwincatMCP; `dev/ORIGIN.md` lists them and the notice in `LICENSE` must stay.
- **Docs:** `README.md` (users), `ARCHITECTURE.md` (how it works), `CHANGELOG.md`, `dev/SMOKE_TEST.md` (live tests).

## Build and test

```bash
export DOTNET_ROOT=C:/tools/TwinCAT-MCP/.dotnet DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
.dotnet/dotnet.exe test -c Release
.dotnet/dotnet.exe publish src/TwinCatMcp -c Release --self-contained -p:PublishSingleFile=true -o <folder>
```

- `.dotnet/` is a portable SDK, `.venv/` the Python for the smoke tests (`mcp`, `pywin32`). Both are ignored by git.
- Unit tests need no TwinCAT and run in CI. Live tests: `dev/SMOKE_TEST.md`. They make their own throwaway projects in an empty folder.
- `publish/` holds the exe the maintainer's MCP client runs. A running exe is locked: rename it, copy the new one in, and ask the maintainer to reconnect (`/mcp`).
- `testbed/` is the maintainer's throwaway solution with its own git repo. Do not change it unless asked.
- Warnings are errors (`Directory.Build.props`).

## Hard architectural facts (don't fight these)

1. **One STA thread** owns every COM object (`Com/StaThread`, `IOleMessageFilter`). Tools go through `XaeGateway.CallAsync`; change tools through `ChangeRunner.RunAsync` (git guard, login guard, "outcome unknown" on early end).
2. **A modal XAE dialog blocks the shell.** The gateway detects it by Win32 (`DialogProbe`) and fails fast. The server never clicks a dialog.
3. **XAE is started from the desktop** (Explorer as parent, `DesktopLauncher`), never as a child of the server: as a child it dies with the client and loses its environment.
4. **Never send `WM_CLOSE` to the hidden "TwinCAT XAE" window**: it deletes `PlcTask.TcTTO`. Close with `Solution.Close` and `DTE.Quit`.
5. **Saving:** POU text writes give an unsaved document that is saved per object; GVL, DUT and interface text reaches the disk at once. Structure changes need a save of everything and refuse when other items are unsaved. A build saves everything.
6. **Build pane quirks:** unreadable before the first build of a new XAE; sometimes loses the compiler text (retry); "up to date" reports 0 warnings (repeat those of the last compile of that PLC project); counts are running totals over the PLC projects. Message numbers count declaration lines, then implementation lines (`dev/PROBES.md` P3).
7. **I/O links:** XAE accepts double links and wrong sizes silently; a second source for an input, a linked variable that disappears, and an EtherCAT device without any link each open a dialog at the next build.
8. **Rename** writes `Plc1.tmcRefac`, which the next build consumes: build before committing a rename.
9. **Tasks:** a PLC task belongs to the system task in its `LinkedTask`, whatever its name. XAE copies a new cycle time into the `.TcTTO` file only when the priority changes; with a stale file the link is gone after reopening.
10. **Visualizations:** only the saved `.TcVIS` can be read; it is replaced by `DeleteChild` and an import (`CreateChild` 58), never written in place. A failed import reports nothing and leaves an entry that crashes XAE at the next opening once it is saved. A listed object file (`.TcVIS`, `.TcPOU`, `.TcGVL`, `.TcDUT`, `.TcIO`, `.TcTTO`, `.TcGTLO`, `.TcVMO`) that is missing, empty or cut crashes it too when the tree is read (`PlcFiles` checks them before connecting), so the old file is kept in `%LOCALAPPDATA%\twincat-mcp\backup` while it is replaced. The compiler checks visualizations only through a client; with one, assume it checks every visualization of the PLC project (`dev/PROBES.md`, pilot B2).
11. **Texts of visualizations:** every static text has an id in the GlobalTextList (`.TcGTLO`) of its PLC project. In one XAE session, XAE takes the texts of an imported page into the list only for the PLC project whose visualization manager was added last; after the solution is closed and opened, the next import takes them in again (`dev/PROBES.md`, T1). So the server gives unique ids itself, over the list and every page of the PLC project. Never run the XAE commands of the text list editor: "Check visualization text ids" opens a dialog, and `Textlist.UpdateVisualizationTextIds` empties the id of every text that the list does not hold and rewrites every page of every PLC project (T2).

## Hard rules

- Never modify an original customer / production project. Work on copies under git; commit before every MCP write.
- Never upgrade project TwinCAT version, library versions or pinned versions unless explicitly asked. Report the project's TwinCAT version and pinned libraries first.
- No activate configuration, TwinCAT restart, PLC download / login or variable writes without explicit confirmation from the maintainer. The server has no tool for them; a unit test keeps the tool list exact and the source free of such calls.
- Don't change system settings (Hyper-V, VBS, BIOS, services) - report and ask. Ask before installing software.
- Live tests only on throwaway projects. Close or stop only XAE instances you started, by process id.
- Never put names or data of a real PLC project into code, tests or docs.

## Working method

- Each change of scope: short spec, maintainer approval, implement, unit tests, live smoke test, maintainer's live test, then commit and push only when the maintainer says so.
- Converse in Hungarian; code, comments, commits and docs in English.
- Honest engineering review over papering over rough edges. Report what is not verified.
- Audit-then-implement; live tests catch what static analysis can't. Put each new XAE fact into `dev/PROBES.md`.
- Tool descriptions are model-facing: keep them ~150 chars (a unit test allows 30-160).
- Ready-to-use outputs (complete files, scripts) over abstract guidance.
