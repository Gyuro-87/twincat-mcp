# Working with twincat-mcp

The engineer works in the same XAE window. Every change is saved to disk at once; there is no undo through the server.

## Before the first change

1. `open_project` (or use the open solution) and `get_project_info`. Tell the user the TwinCAT version, whether it is pinned, and the libraries. Never change versions.
2. The solution must be in a git work tree. Ask the user to commit before larger changes; the server never commits.
3. Find code with `browse_project` (`glob`, `includeMembers`) and `search_code`; read it with `get_pou_code`.

## Which tool for which change

| Change | Tool |
|---|---|
| A few lines in existing code | `replace_in_pou` with `expectedHash` from `get_pou_code` |
| A whole declaration or implementation | `set_pou_code` with `expectedHash` |
| A new block with methods, properties and actions | `create_or_replace_pou` (try `dryRun` first) |
| One new member | `create_method`, `create_property`, `create_action` |
| Types, globals, folders | `create_dut`, `create_gvl`, `create_folder` |
| Rename an object | `rename_object`: XAE rewrites the references. A reply that starts with WARNING lists code that still has the old name: decide for each place, it can be another symbol. Read what it says about visualizations and graphical objects; build before the commit. `dryRun` lists in advance the places in visualizations that keep the old name, such as a table of an unknown type; the server corrects the names in its tables |
| Rename a variable or other identifier | `rename_symbol`: dry run first, limit `scope` to the objects that use that one symbol, build after |
| Where is X used | `find_references`: code and visualizations (textual: also finds other symbols with the same name) |
| Libraries | `search_libraries`, `get_library_info` (inputs and outputs of an FB), `add_library`, `remove_library` |
| Tasks | `list_tasks`, `configure_task` (cycle time, priority, program calls) |
| I/O links | `list_io_links` (`unlinked` shows what is free; in a large project with `side` or a terminal name as `filter`), `link_io`, `unlink_io` |
| Move objects between projects | `export_plcopen`, then `import_plcopen` in the other project |
| Visualizations | `list_visualizations`, `get_visualization`, `create_visualization`, `add_visu_elements`, `update_visu_elements`, `delete_visu_elements`, `check_visualizations`; see below |
| Delete | `delete_object`: read the uses it lists first |

- Paths look like `Plc1/POUs/FB_Motor/Reset`; the PLC project name may be left out when there is only one.
- An omitted section stays unchanged; an empty string clears it.
- A refused `expectedHash` means that the engineer has changed the object: read it again and merge, do not overwrite.

## Build

- Run `compile_project` after changes. Fix errors by `object`, `section` and `line`; `sourceLine` shows the text. `xaeLine` is the number in the XAE error list.
- `get_compile_messages` repeats the last result, optionally for one object; `stale` means the code has changed since.
- `check_all_objects` also compiles what no task uses and interfaces that nothing implements. Run it after changes to such objects and after an import; it saves nothing.
- A build saves everything in XAE, also unsaved edits of the engineer; the reply lists them in `saved`.

## I/O links

- A new `AT %I*` or `AT %Q*` variable can be linked only after a build. If no code uses its variable list yet, a build alone leaves it out: run `check_all_objects`, then `compile_project`.
- Before a linked variable is renamed, moved or deleted: `unlink_io`, change and build, then `link_io` with the new name. Otherwise the next build opens a dialog in XAE.
- Never guess which channel belongs to a signal: ask the user, or use their I/O list.

## Visualizations

1. Read first: `get_visualization` gives the elements with `uid`, name, position and properties, and the hash for `expectedHash`. `list_visu_element_types` with a `type` lists the property paths, their values and which can be written.
2. Plan the page before adding: positions and sizes in pixels from the top left corner; later elements are on top. Try `dryRun`, then send all elements of a page in one call: it is all or nothing.
3. Create the variables before the elements that use them. `add_visu_elements`, `update_visu_elements`, `rename_symbol` and `rename_object` check the variables they touch; a `missing` one is only a warning, and the change is made and saved anyway.
4. `compile_project` checks visualizations only if the PLC project has a TargetVisualization or WebVisualization. Without one, 0 errors prove nothing: say so. With one, expect errors also from visualizations that no client or frame shows, for example a page whose parameters are not set yet. Only the user can add a client in XAE.
   The reply of a change lists variables that are `missing` in the declarations: correct them, or tell the user if they are to be created later. `not checked` is no error. `get_visualization` with `check` does it for a whole visualization, for example in a project without a client.
5. Pages that call each other: create every page first, then add the buttons with `actions` (`ChangeShownVisualization` with `visualization`, or `visualizationExpression` with a STRING variable). A target must exist and have no parameters. Do not rename or delete a target without reading the reply: a deletion is refused, and a target that comes from a variable must be changed by the user.
6. Ask the user to look at the page in XAE. The server cannot see it. If a reply says that a client has no start visualization, tell the user where to set it.

- A reply that starts with "Warning: the GlobalTextList" means that XAE left texts out of its list: they may show wrong at runtime. Follow the step it gives: close and open the solution (or ask the user), then `check_visualizations` with `repair: true`, first with `dryRun`. Run `check_visualizations` also on a project from elsewhere before relying on its texts.

- Address an element by `uid` when names repeat, and always for a `Line`: lines cannot have a name of their own.
- Only the saved file can be read and changed. If the user has unsaved edits in the editor, ask them to save; a change closes the open editor of the visualization.
- If a change of a visualization fails, the reply names a backup of the old content. Tell the user; never delete it yourself. If a tool refuses to connect because a file of the PLC project is missing, empty or not readable, do not try to open the project another way: XAE would crash. Show the user the files, and ask before you copy a backup back or restore from git. If XAE has the solution open, the user must close it without saving first.
- A `Table` needs `Data array` in `props`, an array of a structure (`GVL_Data.aRows`); the server makes one column per field. Every table is named `Table` (leave `name` out); address it by its uid. `list_visu_element_types` with `Table` gives the array forms and field types it writes; it refuses others with the reason. Another array goes through `update_visu_elements`; column widths, headers and formats are for the user.
- A `BarDisplay`, `Meter180` or `Meter` needs `Value` in `props`, a numeric variable. Only the scale, the first colour area (`...Areas[0].Begin`, `.End`, `.Color`) and, for a `Meter`, `Arrow.Arrow start` and `end` can be written; more colour areas, labels and styles are for the user.
- A `Frame` needs `Frame reference`, a visualization without parameters. Frames with parameters, and changes to existing references, are for the user.
- A visualization shown in a frame cannot be renamed: XAE would lose the parameters of the frame.
- `rename_symbol` also changes visualizations, or nothing at all: if it names places that it cannot change, show them to the user, who can change them in XAE.
- `rename_object` lists the places in visualizations that keep the old name. After renaming a property or method, check each one and correct it with `update_visu_elements`; it can mean a member of another type. Frames that keep an old type are for the user.

## When something blocks

- "XAE dialog is open": ask the user to answer the dialog in XAE. The server never clicks.
- "XAE is logged in": changes and builds are refused until the user logs out in XAE.
- "The outcome of ... is unknown": read the object before trying again.
- "Unexpected error: ... (at ...)": an error of the server. Tell the user; the stack is in the local `errors.log` of the server.
- There is no tool to activate, restart, log in, download or write variables. Ask the user to do it in XAE. Task settings and I/O links reach the target only after activation.
- Never change library versions or add libraries unless the user asked; `add_library` without `version` uses the newest installed (`*`), like the template.
