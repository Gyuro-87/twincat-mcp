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
| Rename | `rename_object`: XAE rewrites the references; build before the commit |
| Delete | `delete_object`: read the uses it lists first |

- Paths look like `Plc1/POUs/FB_Motor/Reset`; the PLC project name may be left out when there is only one.
- An omitted section stays unchanged; an empty string clears it.
- A refused `expectedHash` means that the engineer has changed the object: read it again and merge, do not overwrite.

## Build

- Run `compile_project` after changes. Fix errors by `object`, `section` and `line`; `sourceLine` shows the text. `xaeLine` is the number in the XAE error list.
- `get_compile_messages` repeats the last result, optionally for one object; `stale` means the code has changed since.
- A build saves everything in XAE, also unsaved edits of the engineer; the reply lists them in `saved`.

## When something blocks

- "XAE dialog is open": ask the user to answer the dialog in XAE. The server never clicks.
- "XAE is logged in": changes and builds are refused until the user logs out in XAE.
- "The outcome of ... is unknown": read the object before trying again.
- There is no tool to activate, restart, log in, download or write variables. Ask the user to do it in XAE.
