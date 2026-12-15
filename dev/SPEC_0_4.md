# SPEC 0.4 - several PLC projects, large projects (approved 2026-12-15; M11 and M12 released in 0.3.2, M13 and M14 in 0.4.0)

Based on a load test on 2026-12-15 with 0.3.1 and TwinCAT 3.1.4024.78 (`dev/load/load_test.py`). The project is generated: two PLC projects, EtherCAT terminals and a K-bus device offline. All functional checks passed at every size: expected numbers of variables and links, builds, and only the intended files in `git diff`.

## 1. Measurements

Seconds, one run per size, so single values may be off by a few seconds.

| | 50 terminals | 200 | 400 |
|---|---|---|---|
| PLC objects / links | 101 / 208 | 358 / 836 | 708 / 1670 |
| `open_project` | 13 | 13 | 14 |
| `compile_project`, one change | 2.3 | 4.3 | 7.2 |
| `search_code`, `find_references` | 0.1 - 1 | 0.3 - 2.3 | 4.7 - 7.9 |
| `list_io_links` | < 0.1 | < 0.1 | < 0.1 |
| `list_io_links` with `unlinked` | 0.8 - 3.1 | 5.8 - 12.6 | 13.8 - 29.2 |
| `link_io` | 1.0 | 0.8 | 4.5 (dry run 9.3) |
| `rename_object`, used by others | 1.5 | 3.9 | 11 |
| `import_plcopen`, all units (50 / 200 / 400 blocks) | 4.6 | 51 | 193 |

## 2. Defects (measured)

| | Defect | Evidence |
|---|---|---|
| D1 | With several PLC projects `compile_project` counts errors and warnings twice. XAE prints a running total after each PLC project; the server adds them up | 2 warnings reported as 3, 2 errors as 4 with "4 errors, 2 could be read" |
| D2 | "XAE did not compile" is reported when only one of the PLC projects was up to date, although the changed one was compiled | `IsUpToDate` is true for any such line |
| D3 | `list_tasks` assigns a PLC project to the wrong task. A second PLC project has its own reference named `PlcTask`, but the system task is `PlcTask1`; the server matches by name | `.tsproj`: the context of `Plc2` has OTCID `#x02010040`, priority 21, that is `PlcTask1` |
| D4 | The error list of a build has no limit | 736 errors gave a reply of 137,000 characters |

Found while fixing D3 (details in `PROBES.md`):

| | Defect | Evidence |
|---|---|---|
| D5 | Also from D3: `configure_task` that adds a call to the task of the second PLC project makes a second reference, and XAE adds an unwanted system task | `PlcTask11` with 1 ms in the `.tsproj` |
| D6 | `configure_task` with a new cycle time leaves the old one in the `.TcTTO` file. After reopening the PLC task has no system task and the build fails, also with one PLC project | since 0.2.0; `smoke_tasks.py` did not build after reopening |

## 3. Proposed changes

| | Change |
|---|---|
| M11 | D1, D2: parse the Build pane per PLC project, totals from the last summary, warnings kept per PLC project. D4: `maxErrors`, default 50, with the number left out |
| M12 | D3: first a probe how to read the link between PLC task reference and system task; then `list_tasks` and `configure_task` use it. Probe: `LinkedTask` in the XML of the reference. D5: refuse a reference whose name is taken. D6: the priority is changed and set back, which makes XAE write the file |
| M13 | `list_io_links` with `unlinked`, `link_io`: first measure where the time goes, then read only what the filter or the named channel needs. Goal: `link_io` and a filtered list below 2 s at 400 terminals. Reached for `link_io` checks, for the name of a terminal and with the new `side=plc`; a filter that names no device or terminal still reads all channels (6 s) |
| M14 | `import_plcopen`: XAE itself needs most of the time (43 of 51 s for 200 blocks) and it grows with the square. The limit is 6 minutes, reached at about 550 blocks (extrapolated). Warn in the dry run and advise importing in parts: 200 blocks in five files took 24 s instead of 51 s |

Smoke tests get a solution with two PLC projects. `dev/load` stays as a tool and is not part of `smoke_all.py`.

## 4. Not in 0.4

- Faster `search_code` and `find_references`: they read all code from XAE, so that edits of the engineer are seen. 5 to 8 s at 700 objects is acceptable.
- TwinCAT 4026.

## 5. Not covered by the load test

Hand-written code, graphical bodies, many libraries and pinned versions, real hardware, fieldbuses other than EtherCAT and K-bus.
