# CLAUDE.md - twincat-mcp (kickoff brief)

Orientation for a Claude Code session running on the maintainer's Windows engineering PC. Read first.

## Goal

Build a standalone MCP server that speeds up TwinCAT 3 PLC project development on the engineering PC, modelled on the maintainer's CODESYS MCP: [Gyuro-87/codesys-mcp](https://github.com/Gyuro-87/codesys-mcp) (read its `CLAUDE.md`, `README.md` "Known limitations" and `CHANGELOG.md` 0.7.0-0.9.0 for the lessons learned).

Primary use: edit existing and new TwinCAT projects faster (read / create / modify POUs, GVLs, DUTs, methods, properties; build; read the error list with object + line). Runtime features (ADS, activation, download) come later.

## Target environment (first round)

- **TwinCAT 3.1.4024.78** (XAE). Existing 4024 projects are expected to be the first real work, so 4024 is the first target.
- **TcXaeShell 15.0** (Visual Studio 2017 based, 32-bit shell). COM ProgID expected: `TcXaeShell.DTE.15.0`. Out-of-process COM, so a 64-bit client can drive it.
- Later: 4026 (`TcXaeShell.DTE.17.0`, 64-bit shell, User Mode Runtime). Keep the ProgID and version handling configurable from day one; do not hard-code 15.0.
- No spare Beckhoff hardware. Hyper-V / Docker believed to be off - verify, don't assume.

## Phase 0 - environment check (report only, change nothing)

Collect and report:

1. Windows version, CPU cores.
2. Virtualization state: `Get-CimInstance -ClassName Win32_DeviceGuard -Namespace root\Microsoft\Windows\DeviceGuard` (VBS / HVCI), `bcdedit /enum | findstr /i hypervisorlaunchtype`, `Get-WindowsOptionalFeature -Online -FeatureName Microsoft-Hyper-V-All`, WSL2 presence. (The 4024 real-time runtime does not coexist with Hyper-V / VBS / memory integrity.)
3. TwinCAT: install path, version, registered ProgIDs (`reg query HKCR\TcXaeShell.DTE.15.0`, also check `.DTE.17.0` and `VisualStudio.DTE.*`), whether `TCatSysManagerLib` type library is registered, TwinCAT system service state (Config / Run / Stop).
4. Toolchain: git, Node (version), Python (version, 32/64-bit), .NET Framework 4.8 dev pack, MSBuild / VS Build Tools, PowerShell `TcXaeMgmt` module.

Do NOT enable/disable Hyper-V, VBS, BIOS settings or install the TwinCAT runtime. Report what is missing and ask before installing anything.

## Phase 1 - evaluate existing servers on 4024.78

Candidates that claim 4024 support:

- [Disectron/twincat-mcp-server](https://github.com/Disectron/twincat-mcp-server) - Python + pywin32 + pyads, tries `TcXaeShell.DTE.15.0`; author states XAE paths were mostly tested against fake COM objects.
- [idomp/twincat-mcp-public](https://github.com/idomp/twincat-mcp-public) - fork of [eponce00/twincat-mcp](https://github.com/eponce00/twincat-mcp) (Python + C# worker), states 4024+.

Reference only (4026, `DTE.17.0`): Edge-JB/TwinCAT-XAE-MCP, Pneutronic/ptc-xae-mcp, janwillner/TwincatMCP, georgeturneruk/tckit.

Test each on a **throwaway test solution** (new, or a copy under git - never an original project). Checklist:

1. Attach to an already running TcXaeShell / open the solution.
2. Read a POU (declaration + implementation); create FB, GVL, DUT; write code back.
3. Non-ASCII round trip: a comment `// őrző űrlap árvíztűrő` comes back unchanged.
4. Build: errors come back with object name + line number.
5. Behaviour when a modal dialog appears (hang vs. clear error).
6. Activate / restart / download are blocked without explicit confirmation.
7. COM robustness: busy XAE (`RPC_E_CALL_REJECTED`) handled (IOleMessageFilter)?

Report a pass/fail table per candidate with evidence (actual output). Result: a standalone server of our own.

## Phase 2 - own server (current)

Standalone project in [Gyuro-87/twincat-mcp](https://github.com/Gyuro-87/twincat-mcp), C# on .NET 10. `dev/SPEC_CORE.md` is the approved specification: follow its milestones, each ends with a live test by the maintainer. `dev/ORIGIN.md` lists code adopted from an MIT project; its copyright notice in `LICENSE` must stay. Progress is in `CHANGELOG.md`.

Build and test: `dotnet test` (portable SDK: `.dotnet/dotnet.exe`). Live tests only on the throwaway solution in `testbed/`.

## Hard rules

- Never modify an original customer / production project. Work on copies under git; commit before every MCP write.
- Never upgrade project TwinCAT version, library versions or pinned versions unless explicitly asked. Report the project's TwinCAT version and pinned libraries first.
- No activate configuration, TwinCAT restart, PLC download / login or variable writes without explicit confirmation from the maintainer.
- Don't change system settings (Hyper-V, VBS, BIOS, services) - report and ask.
- Ask before installing software.

## Working preferences

- Converse in Hungarian; code, comments, commits and docs in English.
- Honest engineering review over papering over rough edges.
- Audit-then-implement; live tests catch what static analysis can't.
- Tool descriptions are model-facing: keep them ~150 chars.
- Ready-to-use outputs (complete files, scripts) over abstract guidance.
