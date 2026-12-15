# SPEC 0.5 - PLC visualizations

Status: **approved** 2026-12-15; M15 done, gates G1 - G5 accepted by the maintainer on 2026-12-15. M16 (reading and creating) and M17 (changing) done; M18 done: documents, two runs of `smoke_all.py` in a row, and the maintainer's live test (2026-12-15: look, edits by hand kept, reopening without a dialog). Base: 0.4.0, TwinCAT 3.1.4024.78. The rules of `SPEC_CORE.md` and the later specs stay.

Goal: read, create and change the visualizations of a PLC project (`.TcVIS`, the integrated visualization), with the tool names and property paths of `codesys-mcp`. Function before design.

This replaces 0.5 in the table of `SPEC_CORE.md` section 12. TwinCAT 4026 and online access move behind it.

**Probe first.** M15 decides how much of the rest is built. Nothing in section 4 is implemented before its gate in section 3 has passed.

## 1. What is known

"Seen" = read in a file or in the documentation, before M15. What 4024.78 really does is in section 2.1.

| # | Fact | Source |
|---|---|---|
| F1 | `CreateChild(name, 619, "", null)` creates a visualization | Beckhoff, [Accessing, creating and handling PLC POUs](https://infosys.beckhoff.com/content/1033/tc3_automationinterface/242732427.html) |
| F2 | `ITcPlcPou.DocumentXml` (inherited from `ITcXmlDocument`) reads **and writes** the whole object file. Documented for POUs; nothing is said about visualizations | Beckhoff, [ITcPlcPou](https://infosys.beckhoff.com/content/1033/tc3_automationinterface/21841383947.html) |
| F3 | `CreateChild(name, 58, null, path)` on the PLC project imports an object file. Documented for POU, DUT and GVL files | as F1 |
| F4 | A `.TcVIS` is XML: `TcPlcObject/Visu/XmlArchive/Data`, then a `TypeList`. Each element has `VisualElementTypeName` (`VisuFbElemSimple`, `VisuFbElemButton`, ...), `VisualElementIdentifier` (`GenElemInst_1`), `VisualElementIdentification` (GUID) and a `VisualElemMemberList` of `{Id, Value}` | public file written by TwinCAT 3.1 in 2015 |
| F5 | A member `Id` is the CRC-32 (UTF-8) of the internal type node path: `crc32("m_StaticPosition.iX") = 1649127785` | recomputed here |
| F6 | CODESYS uses the same ids. 19 element member ids of `codesys-mcp/dev/samples/VIS_Row.export` (SP20 P5, one rectangle) also occur in the file of F4, among them X, Y, width, height, both alignments, colours and the text | compared here |
| F7 | `codesys-mcp` reaches the type nodes of every element live, with name, `CRCIdNumber` and display path (`dev/visu-catalog-gen.py`, `_visu_utils.py`) | source |
| F8 | The file also stores generated data (`GeneratedLMMDescriptions`, `GeneratedVisuFbDescription`, `LMEntry`, ...). Whether XAE renews it after a change from outside is unknown | file of F4 |
| F9 | Text has two members: the text itself (`390574330`) and what looks like its id in the global text list (`823443203`) | samples of F4 and F6; the meaning of the second is an assumption |
| F10 | A file changed outside XAE opens a modal reload question if its document is open | `PROBES.md` P2 |

Do not copy code or data from Disectron/twincat-visuandhmi-generator: the repository has no licence file. The CRC fact is verified independently above.

## 2. Probes (M15)

Only on a new throwaway project under git. Commit before each probe, keep `git diff` as evidence, results to `PROBES.md`. Use a temporary probe program outside `src/`; no tool is registered in M15.

| # | Question | How | Pass |
|---|---|---|---|
| V1 | Does F1 work, and what else changes? | `CreateChild` 619 in the PLC project and in a folder; first and second visualization | Object in the tree and on disk, no dialog. Record: Visualization Manager, libraries, text list, tasks, `.plcproj` changes |
| V2 | Can a visualization be read through COM? | Cast the 619 item to `ITcXmlDocument` / `ITcPlcPou`, read `DocumentXml`; repeat with an unsaved edit in an open editor | Same content as the file, unsaved edit included |
| V3 | Which write route works? | Change X of one rectangle. Try in this order: **R1** set `DocumentXml`; **R2** delete the object, import the changed file with subtype 58; **R3** close the solution in an XAE the server owns, write the file, reopen | No dialog, the value is right in the tree object, on disk and in the XAE editor |
| V4 | Does the change survive? | After V3: build, save, close, reopen, build. Then move the element by hand in XAE and save | 0 errors each time; the object GUID is kept; no other element changes |
| V5 | Is the generated data (F8) renewed? | After V3 compare these nodes with those of the same change made by hand in XAE | Same after a build, or the difference has no effect in the integrated visualization |
| V6 | Does the CODESYS map fit? | Section 5. Put one element of each type of section 4.3 into XAE, type a unique value into each property, save, look the values up by id | Per type and property: same id and same value form. Only these become writable |
| V7 | How are texts stored? | Type a text in XAE; change it; use the same text twice. Compare `.TcVIS` and `.TcGTLO` | Rule for both members of F9 and for the text list is known |
| V8 | Can an element be added? | Clone a rectangle with the route of V3: new GUID, new identifier, counters raised | As V3 and V4, and the new element can be selected and edited in XAE |
| V9 | What happens with an open editor? | V3 with the visualization open, saved and unsaved | Known behaviour. Unsaved edits are never lost |

The maintainer is needed for V4 (last step), V6, V7 and for looking at the result in XAE. Collect these steps into one session with an exact list of values to type.

If R1 fails, do not change the XAE option that reloads files automatically: it is the user's setting.

### 2.1 Results (2026-12-15)

Details: `PROBES.md`, "0.5 probes". The first test elements came from a CODESYS export, the later ones were made by hand in XAE.

| # | Result | Open |
|---|---|---|
| V1 | Pass. The first visualization also adds the Visualization Manager, the global text list, 7 placeholders and 45 library files (16 MB); no task, no client | - |
| V2 | COM: not possible. The saved file is readable, unsaved edits are recognised by `Document.Saved` | - |
| V3 | R1 not possible. **R2 works**, R3 works. The maintainer saw the result in the editor | - |
| V4 | **Pass**, also after moving the element by hand | - |
| V5 | Generated data holds nothing of an element. R2 must change `Center` with the position; `Size` is renewed by the next edit | Effect of an old `Size` in a frame not tested |
| V6 | 115 entries confirmed in the XAE editor, 146 more by the compiler, 14 not in 4024.78 | 198 others stay read-only |
| V7 | **Pass:** XAE keeps the list; the tool writes the id of the same text or a free number | - |
| V8 | **Pass**, selected, edited and copied in XAE | - |
| V9 | Saved editor: works. Unsaved editor: the edit is lost | - |

Consequences for M16 and M17:

- Route R2 only. Before the delete: refuse if the document is unsaved, and import the new content once under a temporary name with a new GUID. If that object is not in the tree, remove it with `DeleteChild("<temporary name>.TcVIS")` and stop; the original is untouched.
- After the import look for the object in the tree: XAE reports no error. If it is missing: `DeleteChild("<name>.TcVIS")`, import the old file, report the error. Never save in between; a dead entry in the `.plcproj` crashes XAE at the next opening.
- Never write a `.TcVIS` file in place while XAE is open.
- `compile_project` checks a visualization only if a client reaches it. The change tools say so if the project has no client or the visualization is not reachable.
- `Texts.*`: write the text and its id: that of the same text in the global text list, or a free number. An empty id is lost on reopening. Never write the text list.
- A new variable member goes directly after member `2597686782`; elsewhere the compiler ignores it without a message. So after adding one, the reply asks for a build, and `smoke_visu.py` must check it with a wrong variable name.
- `Position.*` also changes `Center.*`. References of existing frames are read-only.
- M17 found more: member `2597686782` must be `false` as soon as the element has a variable, a new frame needs a reference, and a line must be named `Line` (`PROBES.md`, "Writing elements").

## 3. Gates

| Gate | Condition | Otherwise |
|---|---|---|
| G1 reading | V2 passes, or the saved file can be read | Read the file only, and refuse while the visualization is unsaved |
| G2 creating | V1 passes without a dialog | Drop `create_visualization`; the user creates the object in XAE |
| G3 changing | V3, V4 and V5 pass for one route | Release 0.5.0 with the read tools and what G2 allows; write the reason into this file |
| G4 adding | V8 passes | Drop `add_visu_elements`; changing stays |
| G5 texts | V7 gives a rule without writing the text list by hand | `Texts.*` is read-only |

State after the probes and two sessions of the maintainer. **All five gates accepted on 2026-12-15:**

| Gate | State |
|---|---|
| G1 reading | Condition met: the saved file, refusal while unsaved |
| G2 creating | Condition met |
| G3 changing | Condition met, route R2 |
| G4 adding | Condition met |
| G5 texts | Condition met: the rule is known, the list is never written by hand |

Choice of route: R1 before R2 before R3. R2 only if object GUID, folder and references from other visualizations stay. R3 is refused in an XAE the user started.

After M15: stop, show the results and the gates to the maintainer.

## 4. Tools (up to 7 new, 48 in total)

### 4.1 Reading and creating (M16)

| Tool | Description |
|---|---|
| `list_visualizations` | Visualizations with path, size and element count, optionally below a folder |
| `get_visualization` | Size, interface declaration and elements in z-order: `uid`, `type`, `name`, position, properties by editor path, frame references, input actions. `element` limits it to one. Gives a hash for `expectedHash` |
| `list_visu_element_types` | Supported types, or the properties of one type with kind, enum values and whether they can be written. Needs no XAE |
| `create_visualization` | An empty visualization in the PLC project or a folder. The reply lists everything XAE added besides it |

- Unknown types and members are never hidden: an unknown member is listed as `#<id>` with its raw value, and the reply counts them.
- By default only properties that differ from the default are listed, where the default is known. `includeAll` lists all.
- `uid` is the identifier of XAE (`GenElemInst_2`), or the GUID if that is not unique. The two points of a line are `Position.Points[0].X` to `Position.Points[1].Y`.
- The size is calculated from the elements; the one in the file can be old.
- `rename_object` and `delete_object` accept visualizations (M16). Renaming is refused while a frame shows the visualization: XAE would drop the parameters of the frame. `delete_object` lists the visualizations that mention a deleted object, for every kind of object.

### 4.2 Changing (M17)

| Tool | Description |
|---|---|
| `update_visu_elements` | Change given properties of elements, addressed by `uid` or name |
| `add_visu_elements` | Add elements on top of the z-order: `type`, `name`, `x`, `y`, `width`, `height`, `text`, `props` |
| `delete_visu_elements` | Delete elements by `uid` or name |

- Each takes `expectedHash` and `dryRun` (a diff by property path), works all or nothing, and saves.
- An empty variable removes it. Colours: `#RRGGBB`, `#AARRGGBB`, `Red`, `Green`, `Blue`, `Yellow`.
- A new `Frame` needs `Frame reference` in `props`, the name of a visualization without parameters. Frames with parameters and the references of existing frames stay with the user.
- A `Line` gets no name of its own. Its `width` and `height` are the distance to the second point.
- XAE refuses a visualization with a renamed line, so the tools cannot change it either.
- Deleting and renaming a whole visualization: `delete_object` and `rename_object`, see 4.1.

### 4.3 First element types

`Rectangle`, `RoundedRectangle`, `Ellipse`, `Line`, `Button`, `TextField`, `Lamp`, `Frame`.

Properties, as far as V6 proves them: position and size, colours (normal and alarm), line width, text and alignment, text variable, colour variables, `Invisible`, tap and toggle variable. A frame is read completely; its references are changed only if V6 covers them.

Names and paths are those of `codesys-mcp` (`Position.X`, `Texts.Text`, `Text variables.Text variable`, `Input configuration.Tap.Variable`), so one guide serves both servers.

## 5. Property map

One generated file, `src/TwinCatMcp/Resources/visu-map.json`:

```json
{ "type": "Rectangle", "typeName": "VisuFbElemSimple",
  "properties": [ { "path": "Position.X", "node": "m_StaticPosition.iX", "id": 1649127785,
                    "kind": "int", "verified": "4024.78" } ] }
```

1. **Generate** with a script run inside CODESYS on a throwaway project, next to `visu-catalog-gen.py` in `codesys-mcp`. It walks `ReadOnlyElement.DescriptionTree.TypeNodes` and stores the display path, the node names joined with `.` and `CRCIdNumber`.
2. **Check** in the generator: `crc32(node)` equals `CRCIdNumber`. Entries that differ (array members, for example) are listed and left out.
3. **Verify** each entry against XAE (V6). `verified` is set only by that step.

Rules:

- Entries without `verified` are used for reading only, and the reply marks them.
- The write tools accept only verified paths. An unknown path is an error with the closest known names. There is no way to write a raw id.
- Tap and toggle variables are not in the member list of the element but in `ConfiguredComplexInputs` (`Visu_TapInput`). They need their own code and probe.

## 6. Writing the file

`Plc/VisuDocument.cs` (parse and patch, no COM, unit-tested) and `Plc/Visualizations.cs` (session, route, checks).

- **Patch, never generate.** Only the named values change. Everything else stays byte for byte: BOM, line ends, order, unknown nodes.
- **Keep the value form** that is there: `308`, `1U`, `"HCENTER"`, `true`, a typed list, a named style colour. A form the map does not know is refused. A type that is missing from the `TypeList` is added only if V6 has shown its entry.
- **A missing member** means the default. It is added only in a form seen in V6.
- **New elements** come from templates saved by XAE 4024.78 in the throwaway project, compiled in as a resource. GUID, identifier and counters are new, following V8.
- **Names:** a new element gets a name that is unique within the visualization, except a line. Existing names can repeat; then the `uid` is needed.
- **After writing** the document is read back and compared: the planned changes and nothing else, apart from the generated nodes of F8. Otherwise the old document is put back and the tool reports an error.

## 7. Safety

- All change tools go through `ChangeRunner`: git guard, login guard, "outcome unknown" on early end.
- A visualization with unsaved edits is refused, with the request to save it in XAE.
- Variables in expressions are not checked by the server. The reply asks for `compile_project`.
- No tool creates `TargetVisualization` or `WebVisualization`: they add a task to the solution and need a licence. If V1 shows that XAE adds one by itself, `create_visualization` reports it.
- The unit tests for the exact tool list, the forbidden calls and the places of `ConsumeXml` stay. `DocumentXml` is not used: a visualization does not have it (V2).

## 8. Milestones

| M | Content | Done when |
|---|---|---|
| M15 | Probes V1 - V9, property map, results in `PROBES.md` and in this file | Gates decided **with the maintainer** |
| M16 | `list_visualizations`, `get_visualization`, `list_visu_element_types`, `create_visualization` | Unit tests; `smoke_visu.py` live: create, read, Hungarian text `árvíztűrő`, unknown members shown |
| M17 | `update_visu_elements`, `add_visu_elements`, `delete_visu_elements` | `smoke_visu.py`: one element of each type added, changed and deleted; stale hash, unknown path and unsaved editor refused; build with 0 errors before and after reopening |
| M18 | Guide `workflow.md`, README, CHANGELOG, ARCHITECTURE, `SPEC_CORE.md` section 12; `smoke_all.py` twice | Maintainer's live test: a page with 10 elements, opened and edited by hand in XAE. Then commit, push and tag `v0.5.0` on the maintainer's word |

Unit test fixtures are `.TcVIS` files from the throwaway project. No files from real projects or other repositories.

## 9. Not in 0.5

- Text lists (`.TcTLO`, `.TcGTLO`), image pools, Visualization Manager, start visualization. Candidates for 0.6.
- Changing the interface of a visualization, input actions other than tap and toggle, tables, trends, alarm elements.
- TwinCAT HMI (TE2000): another product with other files.
- Running the visualization on a target.

## 10. Risks

| Risk | Effect | Answer |
|---|---|---|
| No write route without a dialog or reopening | No write tools in the user's own XAE | G3; the read tools are useful alone |
| XAE ignores or rejects changed files because of generated data | Change is lost or the build fails | V4 and V5 before any tool |
| 4024.78 has older elements than CODESYS SP20 P5 | Ids or defaults are missing or differ | `verified` per property; unknown ones stay visible as `#<id>` |
| Beckhoff does not support merging `.TcVIS` ([Project Files](https://infosys.beckhoff.com/content/1033/tc3_sourcecontrol/406303499.html)) | Parallel edits cannot be merged | `expectedHash`, refusal on unsaved edits, the guide asks for a commit first |
