# Changelog

## Unreleased (0.1.0)

Scope and milestones: `dev/SPEC_CORE.md`.

### Added

- M3: `compile_project` and `get_compile_messages`: errors and warnings with object, section, line and source line. The last result is kept and marked `stale` after a change. Live test in `dev/smoke/smoke_build.py`.
- M2: 14 tools that change projects: `create_project`, `save_project`, `replace_in_pou`, `set_pou_code`, `create_or_replace_pou`, `create_pou`, `create_method`, `create_property`, `create_action`, `create_dut`, `create_gvl`, `create_folder`, `rename_object`, `delete_object`. Every change needs a git work tree (or `--allow-no-git`) and is refused while XAE is logged in. Written text is read back. Live test in `dev/smoke/smoke_write.py`.
- M1: session, dialog detection and 11 read-only or session tools: `launch_xae`, `shutdown_xae`, `get_xae_status`, `open_project`, `close_project`, `get_project_info`, `list_project_libraries`, `browse_project`, `get_pou_code`, `get_all_pou_code`, `search_code`. Version guard when opening. Probe results in `dev/PROBES.md`, live test in `dev/smoke/smoke_read.py`.
- M0: project skeleton, command line, `--detect`, CI.
