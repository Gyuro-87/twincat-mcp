# twincat-mcp

MCP server that lets an AI model read, change and build TwinCAT 3 PLC projects in the engineer's own XAE window. Counterpart of [codesys-mcp](https://github.com/Gyuro-87/codesys-mcp). Parts of the code come from [janwillner/TwincatMCP](https://github.com/janwillner/TwincatMCP); see [dev/ORIGIN.md](dev/ORIGIN.md).

The server works only in the engineering environment: it cannot activate a configuration, restart TwinCAT, log in, download or write variables. It also links PLC variables to I/O, exchanges PLCopen XML, and since version 0.5 creates and edits PLC visualizations.

## Requirements

- Windows x64.
- TwinCAT 3.1.4024 XAE with TcXaeShell 15.0. Verified on 4024.78. 4026 (`TcXaeShell.DTE.17.0`) is planned, not verified.
- git: changes are only made to projects in a git work tree.
- .NET 10 SDK, for building only. The published exe is self-contained.

Development is done with an AI assistant (Claude Code). The 0.x versions are verified on test projects in XAE (unit tests, live smoke tests and a pilot copy), not at runtime on a PLC.

## Install

```powershell
dotnet publish src/TwinCatMcp -c Release --self-contained -p:PublishSingleFile=true -o publish
.\publish\twincat-mcp.exe --detect
```

`--detect` lists the installed shells and TwinCAT versions and prints a ready-to-paste MCP configuration.

## Configure

Claude Code, `.mcp.json` of the project or `claude mcp add`:

```json
{
  "mcpServers": {
    "twincat": {
      "command": "C:\\tools\\TwinCAT-MCP\\publish\\twincat-mcp.exe",
      "args": ["--progid", "TcXaeShell.DTE.15.0"]
    }
  }
}
```

## Command line

| Option | Meaning | Default |
|---|---|---|
| `--progid <id>` | DTE ProgID | `$TWINCAT_MCP_PROGID`, else the newest registered `TcXaeShell.DTE.*` |
| `--solution <path>` | Bind the server to this `.sln` or `.tsproj`; every other solution is refused | none |
| `--no-launch` | Only adopt a running XAE, never start one | off |
| `--allow-no-git` | Allow changes to a solution outside a git work tree | off |
| `--timeout <ms>` | COM call timeout | `60000` |
| `--build-timeout <ms>` | Build timeout | `300000` |
| `--detect` | Print installed shells, TwinCAT version and an MCP configuration, then exit | |
| `--verbose`, `--debug` | More logging on stderr | off |

An unexpected error of the server (not an error of XAE) is answered with its type and place; the full stack is written only to `%LOCALAPPDATA%\twincat-mcp\logs\errors.log` (last 1 MB kept, arguments without code). Attach the lines of that file to a report if you are willing to share them.
| `--version`, `--help` | | |

These options are the limits a model cannot change.

## How it works with the engineer

- The server **adopts** the XAE that has the solution open, or starts one from the desktop. That window belongs to the user: it stays open when the server ends, and the server closes only an XAE it started itself.
- The engineer may keep working in the same window. A change tool takes `expectedHash` from `get_pou_code` and refuses when the object was changed in between.
- **A modal dialog in XAE** (save prompt, reload prompt, error box) blocks every COM call. The server notices it within about 15 s and returns its title, text and buttons. It never clicks: answer the dialog in XAE.
- Every change is **saved at once** and read back. There is no undo through the server; the git work tree is the safety net. Commit between larger changes; the server never commits.
- Changes and builds are refused while XAE is **logged in** to a PLC.
- `open_project` refuses a project saved with another TwinCAT version, so XAE cannot silently move it to the installed version (`acceptVersionChange` for an older, unpinned project).
- **A version change is written by the first real save.** After opening with `acceptVersionChange`, XAE keeps the new `TcVersion` in memory, often with `TcVersionFixed="true"`, which pins the project to the installed version. Save All in XAE does not write it while XAE does not mark the project unsaved; the server saves the TwinCAT projects at every save (they also hold unmarked changes such as the `TmcHash` after a build), so its first save writes both. Every change tool says in a note when `TcVersion` or `TcVersionFixed` changed. The build itself rewrites the PLC `.xti` files.

## Tools

### Session

| Tool | Description |
|---|---|
| `launch_xae` | Adopt the running XAE that has the solution open, or start one |
| `shutdown_xae` | Close an XAE that this server started, also before its restart; refused for one started by the user or by another running server |
| `get_xae_status` | Connection, solution, login state, unsaved items, pending call, open dialog. Works while XAE is blocked |

### Project

| Tool | Description |
|---|---|
| `open_project` | Open a `.sln` or `.tsproj` after the version check |
| `create_project` | New solution with one TwinCAT and one PLC project; the folder must be in a git work tree |
| `save_project` | Save everything, including unsaved edits of the user |
| `close_project` | Close the solution in an XAE that this server started |
| `get_project_info` | TwinCAT version of project and XAE, pinned or not, target, PLC projects, libraries, git state |
| `list_project_libraries` | Library references with placeholder, requested and resolved version |

### Code

| Tool | Description |
|---|---|
| `browse_project` | Object tree with kinds; `glob` for a flat list |
| `get_pou_code` | Declaration and implementation with a content hash; line ranges, members |
| `get_all_pou_code` | All code below a path, in pages |
| `search_code` | Text or regex search; hits as object, section, line |
| `replace_in_pou` | Exact-text edits, all or nothing, with a diff. Preferred for small changes |
| `set_pou_code` | Replace a whole declaration and/or implementation |
| `create_or_replace_pou` | One ST POU or interface with its methods, properties and actions in one call |
| `create_pou`, `create_method`, `create_property`, `create_action` | One new object or member |
| `create_dut`, `create_gvl`, `create_folder` | Data type, global variable list, folder |
| `rename_object` | Rename; XAE rewrites the references, the reply lists the changed objects and visualizations, and the places that keep the old name; `dryRun` lists them first |
| `delete_object` | Delete; the reply lists where the name is still used, in visualizations with element and property; `dryRun` |

### References

| Tool | Description |
|---|---|
| `find_references` | Whole-word occurrences outside comments and strings, in code and in visualizations, plus task calls of a program |
| `rename_symbol` | Rename an identifier in code and visualizations within a `scope`; dry run by default, `expectedCount` guards the apply |

### Libraries

| Tool | Description |
|---|---|
| `search_libraries` | Installed libraries by name, or elements of the referenced ones by name or comment |
| `get_library_info` | Elements of a referenced library, or one function or function block as a declaration with inputs, outputs and comments |
| `add_library` | Reference an installed library as a placeholder (`*` = newest installed, like the template) or with a fixed version |
| `remove_library` | Remove a reference; the reply lists code that still uses its names |

### Tasks

| Tool | Description |
|---|---|
| `list_tasks` | Cycle time, priority, AMS port, auto start and program calls in order; PLC tasks without a system task |
| `configure_task` | Create a task, change cycle time and priority, add (also before another) or remove program calls; `dryRun` |

### Build

| Tool | Description |
|---|---|
| `compile_project` | Build; errors and warnings with object, section, line and source line. Saves everything, downloads nothing |
| `get_compile_messages` | Messages of the last build, optionally for one object; `stale` after a change |
| `check_all_objects` | Compile every object, also unused ones and interfaces that a build skips. Saves nothing |

### I/O links

| Tool | Description |
|---|---|
| `list_io_links` | Links between PLC variables and I/O channels, or with `unlinked` what has no link, with type and size. In a large project give `side` (`plc`, `io`) or the name of a terminal as `filter` |
| `link_io` | Link one PLC variable to one channel. Refused when direction or size differ or a side is already linked; `dryRun` |
| `unlink_io` | Remove one link; `dryRun` |

A PLC variable is written as in the code (`GVL_IO.stIn.aB[1]`), a channel as the end of its XAE path (`Term 2 (EL1008)^Channel 1^Input`). A new `AT %I*` variable can be linked after a build; if no code uses its variable list yet, run `check_all_objects` before that build. `link_io` and `list_io_links` with `unlinked` say when this is needed. Links reach the target only when you activate the configuration in XAE. The server does not scan hardware or create devices.

### Visualizations

| Tool | Description |
|---|---|
| `list_visualizations` | Visualizations with size, element count, frames and start visualization |
| `get_visualization` | Interface and elements from bottom to top: `uid`, type, name, position, properties, variables, inputs, with a hash; `check` looks for the variables in the declarations |
| `list_visu_element_types` | Supported types, or the properties of one type with their values. Needs no XAE |
| `create_visualization` | New empty visualization; the reply lists what XAE added, such as libraries with the first one |
| `add_visu_elements` | Add elements on top, also with a change of page (`actions`) and frames with `parameters`; `dryRun` |
| `update_visu_elements` | Change properties: position, text, colours, variables, tap and toggle, frame parameters (`References.<visualization>.<parameter>`); set, change or remove a change of page; `dryRun` |
| `set_visualization_interface` | Replace the interface (`VAR_INPUT`, `VAR_IN_OUT`) of a visualization that no frame shows; `dryRun` |
| `delete_visu_elements` | Delete elements by `uid` or name; `dryRun` |
| `check_visualizations` | Text ids of the static texts against the GlobalTextList and the runtime text list; `repair` gives unique ids and imports pages again; `dryRun` |

Supported are `Rectangle`, `RoundedRectangle`, `Ellipse`, `Line`, `Button`, `TextField`, `Lamp`, `Frame`, `BarDisplay`, `Meter180`, `Meter` (360°) and `Table`. For the bar display and the meters the server writes the position, the value (`Value`, a variable), the scale (start, end, main and sub step) and the first colour area; the meter also the angles of its arc. For a table it writes the position and the data array (`Data array`), with one column per field of the structure. Other elements are listed and stay unchanged. A change of page is `{"type": "ChangeShownVisualization", "visualization": "VIS_Page2"}` or, with the name in a STRING variable, `"visualizationExpression": "GVL_Hmi.sPage"`, on `OnMouseClick`. Each change is all or nothing and is first imported under a temporary name, so content that XAE cannot load does not touch the original.

### PLCopen XML

| Tool | Description |
|---|---|
| `export_plcopen` | Export objects or folders with their members to an `.xml` file; the project is not changed |
| `import_plcopen` | Import such a file, optionally below a folder. All or nothing: refused when one of its names exists; `dryRun` |

Paths look like `Plc1/POUs/FB_Motor/Reset`; the PLC project name may be left out when there is only one. An omitted section stays unchanged, an empty string clears it.

A build message:

```json
{
  "severity": "error",
  "message": "Cannot convert type 'DINT' to type 'INT'",
  "object": "Plc1/POUs/FB_Valve/Open",
  "section": "implementation",
  "line": 2,
  "sourceLine": "nSmall := nBig;",
  "xaeLine": 4
}
```

`line` counts within the section; `xaeLine` is the number in the XAE error list, which counts the declaration lines first.

## Resources

- `twincat://guide/workflow`: which tool for which change, the build loop, what to do when XAE blocks.
- `twincat://guide/st-dialect`: TwinCAT ST facts that models often get wrong, frequent compiler messages.

## Known limitations

- **4024 only.** 4026 is not verified.
- **Structured Text only.** Graphical bodies (FBD, LD, SFC, CFC) are reported, never written. `find_references`, `rename_symbol` and `rename_object` read their saved files as text: a hit there can also be a comment or the title of a network, and an object with unsaved changes is listed as not searched. `rename_symbol` refuses a name that is in a graphical body.
- **Tables:** the data array must be `ARRAY[<number>..<number or VAR_GLOBAL CONSTANT>] OF <structure>`, with 1 to 10 fields of the types `BOOL`, `INT`, `DINT`, `UDINT`, `WORD`, `REAL`, `LREAL`, `STRING` (no length), `TIME`, `BYTE`: only these were probed. Width, header and format of the columns, hidden columns and selection are set in XAE; a table with a hidden column cannot get another array from the server. A number as the upper bound was verified by a build, but no table of XAE shows its form. The server corrects the names in a table after a rename.
- **Places in visualizations that the server cannot write**, such as the data array type and the bounds of a table of a type the server does not know: XAE does not rename them either. They are found as text in the saved page (not in static texts or tooltips) and reported; `rename_symbol` refuses them, `rename_object` warns at the top (its `dryRun` lists them before), and the user changes them in XAE.
- **A build saves everything** in XAE, also unsaved edits of the engineer, as a build in the IDE does. The reply lists them.
- **"Up to date":** when the code is that of XAE's last successful compile, XAE does not compile and reports 0 warnings. The server repeats the warnings of its own last compile of the same code, for each PLC project, or says that they are unknown.
- **The compiler stops after syntax errors.** Type errors elsewhere appear only in the next build.
- **Interfaces that nothing implements are not checked** by the compiler.
- **Rename** leaves `Plc1.tmcRefac`, which the next build consumes and which updates the `.tsproj`: build before committing a rename. Do not ignore or delete that file.
- **The first build of a new project** changes `.plcproj` and `.tsproj`, and XAE renumbers `LineId` entries when code is written. A git diff may show these next to the intended change.
- **Reserved words** (`Do`, `ST`, ...) cannot be object names; XAE answers "Name mismatch".
- **Library contents** come from the Automation Interface, which gives functions, function blocks and GVLs with their inputs, outputs and comments, but no methods, properties, interfaces, struct fields or enum values, and only for referenced libraries.
- **`rename_symbol` and `find_references` are textual**: two variables with the same name in different blocks are one word to them. Limit `scope`, read the dry run, build after. A named argument `F(nSpeed := 1)` of another function is renamed too if it is in scope.
- **`rename_object` checks what XAE left:** XAE does not rename a qualified name in a bound of a subrange type (`INT(0..GVL_Par.nMax)`) or in an array bound that is an expression (`ARRAY[0..(GVL_Par.nMax - 1)]`); the server corrects these. On some projects XAE itself writes the new name twice (`New.New.x`, `dev/PROBES.md` H9-1); the server corrects that too, unless the object has a member of its own new name. Any other place that still has the old or the doubled name is listed at the start of the reply, because it can also be another symbol.
- **Task settings** reach the target only after activation, which stays with the engineer. Deleting a task stays in XAE.
- `add_library` makes XAE copy the library into `<plc>/_Libraries`, which is usually ignored by git. It also writes a `PlaceholderResolution` entry with the same `*`, which the XAE dialog does not; the Automation Interface leaves no way around it, and it changes no version.
- **PLCopen files from CODESYS**: export with declarations as plain text. Otherwise XAE reformats the declarations and drops the attributes of a GVL that mixes `VAR_GLOBAL` with `CONSTANT` or `RETAIN` blocks; `import_plcopen` warns about those.
- **Visualizations:** these are the PLC visualizations (`.TcVIS`), not TwinCAT HMI (TE2000). Only properties that were verified on 4024.78 can be written.
- **A build checks visualizations only if the PLC project has a client** (TargetVisualization, WebVisualization). Without one, 0 errors prove nothing for them. With one, assume that it checks every visualization of the PLC project: in a pilot it compiled pages that no client and no frame showed, while an earlier probe saw only those that a client reaches (`dev/PROBES.md`). The server does not create these clients.
- **The variable check is no build:** `get_visualization` with `check`, and the tools that change elements or names, compare names with the declarations of the PLC project. `missing` means that the name is certainly not there. Library types, calls, pointers, bit access and lists with `{IF}` are `not checked`, and types are never compared. A missing variable does not stop a change.
- **Text ids:** every static text has an id in the GlobalTextList of its PLC project, and the runtime shows the text of that id. XAE takes the texts of an imported page into the list only in some sessions: with two PLC projects, only for the one whose visualization manager was added last. The server gives unique ids itself and warns when a text is missing from the list; closing and opening the solution and `check_visualizations` with `repair` correct it. `compile_project` warns when the runtime text list lacks a text. What a page shows on a target for a missing or doubled id was not verified.
- **Renames over many visualizations take time:** 50 visualizations took 29 s with `rename_symbol` and 35 s with `rename_object`. The dry run gives an estimate above 50.
- **Other programs must not keep project files open:** XAE cannot save then. Changes wait 5 s and then refuse with the name of the file. A build is not protected by this, and neither is a file that is opened in the moment of saving.
- **Frames:** a new frame passes values to the interface of the visualization it shows (`parameters`), and `update_visu_elements` changes them. A `VAR_IN_OUT` needs a variable, also an array element with a variable index; a `VAR_INPUT` takes any expression, and one without a value is written with a warning, since XAE builds it without a message. Possible types: any type by `VAR_IN_OUT`; by `VAR_INPUT` `BOOL`, the integers and bit strings, `REAL`, `LREAL`, `STRING`, `STRING(n)` (also with a constant), `WSTRING`, `TIME`, `LTIME`, `DATE`, `TOD`, `DT`, and an enumeration, structure or alias of the PLC project. `WSTRING(n)`, unions, function blocks, interfaces and library types as `VAR_INPUT` were not probed and are refused. Values of another type are refused where the build refuses them (`STRING` and `WSTRING` into each other, a number into `TIME`, an integer into one of fewer bits); other pairs are left to the build. An alias is followed on both sides, so a structure and its alias pass into each other also by `VAR_IN_OUT`. Comments that the interface of the shown visualization got in XAE are no obstacle. The reference of an existing frame cannot be changed; a frame with several references, or whose places for one value disagree, is only read. Whether the values arrive on a target was not verified.
- **Interface of a visualization:** `set_visualization_interface` writes only `VAR_INPUT` and `VAR_IN_OUT` blocks with one `name : TYPE;` per line (also `STRING(n)` and `WSTRING(n)`), no comments or initial values (comments written in XAE stay and are ignored when a frame is written), no parameter named like a type, and only while no frame shows the visualization: XAE asks the user to update every frame and drops their values. A visualization shown with parameters cannot be deleted.
- **STRING literals in frames** get no text id, as in XAE. A `STRING` keeps one byte per letter in the code page of the PLC, so letters such as ő or ű may show wrong; the reply says so. Use a `WSTRING` parameter for such texts; it takes a literal in double quotes (`"Tank ő"`), and the server refuses one in single quotes, as the build does.
- **Change of page:** one action per element, `ChangeShownVisualization` on `OnMouseClick`. Other kinds (ST code, writing a variable) and several actions on one element are shown and kept, but not changed: the server refuses them. Whether the page really changes on a target was not verified; on the last element of a page a build gives the same code as an action set by hand. A visualization that is a target cannot be deleted. A target taken from a variable is not checked against the values of the variable.
- **Start visualization:** the server shows it and says when a client has none, but cannot set it; the user sets it in XAE (Visualization Manager > the client > Start visualization).
- **Lines and tables:** a table must be named `Table`, or the build fails; the server gives every new table this name and refuses another one. XAE does not import a `Line` with a name other than `Line`. The server cannot change a visualization that has a renamed line, and says which one it is.
- **Renames and visualizations:** `find_references` and `rename_symbol` look at the expressions of a visualization (variables, inputs, frame parameters, interface), not at labels, tooltips or element names. `rename_symbol` changes frame parameters in every place where the frame holds them, and changes nothing at all if one place cannot be changed, for example a frame with several references; it names the places. It needs a project without unsaved changes as soon as a visualization is affected.
- **`rename_object` and frames:** with a client, renaming a type that a framed visualization has in its interface is refused: XAE would open a dialog and drop the parameters of the frames. Without a client it is allowed, but the frames keep the old type name, and the build reports errors once a client is added. The reply lists them.
- **Members in visualizations:** XAE does not change the uses of a property in a visualization, nor those of a method through the interface of a visualization without a client. The reply lists the places; the server does not correct them by itself.
- **XAE may store another content than was written** when a visualization is replaced. This is rare: it was seen twice in full smoke test runs (2026-12-19, 2026-12-23), never in the visualization test alone. The server compares the saved page with what it wrote. If they differ, it puts the old content back, reports the change as failed, and keeps a copy in the backup folder (next point). Repeat the change (`dev/PROBES.md`).
- **Backups of visualizations:** when changing a visualization fails, its old file stays in `%LOCALAPPDATA%\twincat-mcp\backup` with a text file that names the solution, the files and the object. The server reports it but never deletes it: delete it yourself when you do not need it.
- **Damaged projects:** XAE crashes when a file listed in the `.plcproj` is missing, empty or cut. The server checks this before it connects, for visualizations, POUs, GVLs, data types, interfaces, tasks, the global text list and the visualization manager, but not for other kinds of files.
- Not verified live: a PLC project in its own `.xti` file for that check, a visualization running on a target, a logged-in XAE (the refusal is tested only in the "not logged in" state), German XAE output, `RPC_E_CALL_REJECTED` retries under real load.

## Development

```powershell
dotnet test                      # unit tests, no TwinCAT needed (CI)
python dev/smoke/smoke_all.py publish\twincat-mcp.exe <empty folder>   # live tests, see dev/SMOKE_TEST.md
```

`ARCHITECTURE.md` explains the design, `dev/SPEC_CORE.md` is the specification, `dev/PROBES.md` lists what was measured on XAE, `CHANGELOG.md` the history.

## License

MIT, see [LICENSE](LICENSE).

Not affiliated with Beckhoff Automation. TwinCAT is a trademark of Beckhoff Automation GmbH. CODESYS is a trademark of CODESYS GmbH.
