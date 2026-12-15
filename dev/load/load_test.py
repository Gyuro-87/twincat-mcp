"""Load test: makes a large throwaway project with offline I/O and measures the tools on it.

    python dev/load/load_test.py <twincat-mcp.exe> <empty folder> <terminals>

No other XAE may run. Nothing is scanned, activated or downloaded. Results: <folder>/result.json and the printed table.
"""
import asyncio
import json
import pathlib
import re
import subprocess
import sys
import time

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / "smoke"))
import generate  # noqa: E402
from smoke_common import Server, check, failures, git, shells  # noqa: E402

SERVER, FOLDER, TERMINALS = sys.argv[1], pathlib.Path(sys.argv[2]).resolve(), int(sys.argv[3])
PROJECT = FOLDER / "Load" / "Load"
ALL = 1_000_000
rows = []


def helper(pid, action, *args, lines=None):
    """Runs xae.ps1; lines go through a file."""
    extra = list(args)
    if lines is not None:
        file = FOLDER / f"{action}.txt"
        file.write_text("\n".join(lines), encoding="ascii")
        extra += ["-File", str(file)]
    script = pathlib.Path(__file__).with_name("xae.ps1")
    result = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(script), "-ProcessId", str(pid), "-Action", action, *extra],
                            capture_output=True, text=True, encoding="utf-8", errors="replace")
    check(f"helper {action}", result.returncode == 0 and "FAILED" not in result.stdout, result.stdout + result.stderr)
    file = FOLDER / f"{action}.txt.out"
    return dict(line.split("\t") for line in file.read_text(encoding="utf-8").splitlines()) if file.exists() else {}


def commit(message):
    git(FOLDER, "add", "-A")
    git(FOLDER, "-c", "user.name=load", "-c", "user.email=load@localhost", "commit", "-q", "-m", message)


def changes():
    return git(FOLDER, "diff", "--stat", "HEAD").strip().splitlines() + [f"?? {f}" for f in git(FOLDER, "ls-files", "-o", "--exclude-standard").splitlines()]


async def wait_for_exit():
    for _ in range(240):
        if not shells():
            return
        await asyncio.sleep(0.5)
    sys.exit("XAE did not end.")


class Meter:
    def __init__(self, server):
        self.server = server

    async def __call__(self, name, tool, /, expect_error=False, **args):
        failed, text = await self.server.call(tool, **args)
        rows.append(dict(name=name, tool=tool, seconds=round(self.server.seconds, 2), chars=len(text), failed=failed))
        print(f"{'ERR ' if failed else '    '}{self.server.seconds:8.2f} s {len(text):9} chars  {name}", flush=True)
        if failed != expect_error:
            check(f"{name}: unexpected {'error' if failed else 'success'}", False, text)
        return text


def outcome(text, what):
    data = json.loads(text)
    check(f"{what}: {data['outcome']}, {data['errors']} errors, {data['warnings']} warnings", data["outcome"] == "succeeded", text[:1500])


async def build_project(plan):
    subprocess.run(["git", "init", "-q", str(FOLDER)], check=True)
    (FOLDER / ".gitignore").write_text(".vs/\n*.~u\n*.bak\n*.suo\n_Boot/\n_CompileInfo/\n_Libraries/\n/*.txt\n/*.txt.out\n/*.xml\n/result.json\n")
    async with Server(SERVER) as a:
        created = await a.ok("create_project", "create_project", directory=str(FOLDER), name="Load")
        pid = json.loads(created[created.index("{"):])["connection"]["processId"]
        helper(pid, "plc", "-Name", "Plc2")
        await a.ok("shutdown", "shutdown_xae", save=True)
    await wait_for_exit()
    objects = generate.plc1(PROJECT / "Plc1", plan) + generate.plc2(PROJECT / "Plc2", plan)
    commit("generated")
    return objects


def first_number(text, title):
    found = re.search(re.escape(title) + r": (\d+)", text)
    return int(found[1]) if found else None


async def measure(plan):
    async with Server(SERVER) as a:
        m = Meter(a)
        opened = await m("open_project", "open_project", solutionPath=str(FOLDER / "Load" / "Load.sln"))
        pid = json.loads(opened[opened.index("{"):])["connection"]["processId"]
        outcome(await m("check_all_objects Plc1, first", "check_all_objects", plcProject="Plc1"), "check Plc1")
        outcome(await m("check_all_objects Plc2", "check_all_objects", plcProject="Plc2"), "check Plc2")
        outcome(await m("compile_project, first", "compile_project"), "first build")
        await a.ok("save", "save_project")

        ecat = helper(pid, "terminals", lines=plan.terminal_lines())
        kbus = helper(pid, "kbus", lines=[f"KTerm {t + 1} ({'KL1408' if t % 2 == 0 else 'KL2408'})\t{1408 if t % 2 == 0 else 2408}" for t in range(plan.kbus)])
        free = await m("list_io_links unlinked, nothing linked", "list_io_links", unlinked=True, maxResults=ALL)
        expected = len(plan.variables) + len(plan.axis_variables) + 8 * plan.kbus + 16
        found = first_number(free, "PLC variables without a link")
        check(f"all {expected} I/O variables are in the process image", found == expected and "not in the process image" not in free, f"found {found}")
        links = [f"{plc}\t{ecat[plan.terminal_name(k)]}^{channel}" for plc, k, channel in plan.links]
        print("K-Bus channels:", [l for l in free.splitlines() if "KTerm" in l][:2])
        for t in range(plan.kbus):
            side, what = ("Inputs", "Input") if t % 2 == 0 else ("Outputs", "Output")
            links += [f"TIPC^Plc1^Plc1 Instance^PlcTask {side}^GVL_KBus.bK_{t:03}_{c}\t{kbus[f'KTerm {t + 1} ({chr(75)}L{1408 if t % 2 == 0 else 2408})']}^Channel {c + 1}^{what}" for c in range(4)]
        helper(pid, "links", lines=links)
        await a.ok("save", "save_project")
        outcome(await m("compile_project with I/O", "compile_project"), "build with I/O")
        await a.ok("save", "save_project")
        commit("with I/O")

        await m("get_xae_status", "get_xae_status")
        await m("get_project_info", "get_project_info")
        tree = await m("browse_project", "browse_project")
        await m("browse_project with members", "browse_project", includeMembers=True)
        await m("browse_project glob", "browse_project", glob="**/FB_Unit_001*")
        await m("get_pou_code, full path", "get_pou_code", path="Plc1/POUs/Units/Area_00/Group_000/FB_Unit_0005")
        await m("get_pou_code, name only", "get_pou_code", path=f"FB_Unit_{plan.units - 1:04}")
        await m("get_all_pou_code, first page", "get_all_pou_code")
        await m("search_code, one hit", "search_code", pattern=f"FUNCTION_BLOCK FB_Unit_{plan.units - 1:04}")
        await m("search_code, many hits", "search_code", pattern="nState")
        await m("search_code regex", "search_code", pattern=r"nState\s*:=\s*20", regex=True)
        await m("find_references, one block", "find_references", name="FB_Unit_0010")
        await m("find_references, many", "find_references", name="nState")
        await m("rename_symbol dry run, all", "rename_symbol", oldName="nState", newName="nStep", scope=["Plc1"])
        await m("list_tasks", "list_tasks")
        await m("list_project_libraries", "list_project_libraries")
        linked = await m("list_io_links, default", "list_io_links")
        total = len(links)
        check(f"{total} links", first_number(linked, "links of PLC variables") == total, linked[:200])
        await m("list_io_links, all", "list_io_links", maxResults=ALL)
        await m("list_io_links filter", "list_io_links", filter="Term 7 (")
        await m("list_io_links unlinked, default", "list_io_links", unlinked=True)
        await m("list_io_links unlinked filter", "list_io_links", unlinked=True, filter="GVL_IO_000")
        side = await m("list_io_links unlinked, plc", "list_io_links", unlinked=True, side="plc", maxResults=ALL)
        check("only the PLC side", "I/O channels" not in side and "PLC variables without a link" in side, side[:300])
        await m("list_io_links unlinked, one terminal", "list_io_links", unlinked=True, filter=plan.terminal_name(plan.terminals - 1))
        outcome(await m("compile_project, unchanged", "compile_project"), "unchanged build")
        await m("get_compile_messages", "get_compile_messages")

        # Writing. After each step only the intended files may differ.
        unit = "Plc1/POUs/Units/Area_00/Group_000/FB_Unit_0005"

        async def step(name, files, tool, /, **args):
            await m(name, tool, **args)
            diff = changes()
            print("\n".join("        " + d for d in diff[:12]) + (f"\n        ... {len(diff)} lines" if len(diff) > 12 else ""))
            names = [d for d in diff if "|" in d or d.startswith("??")]
            check(f"{name}: only the intended files", bool(names) and all(any(f in d for f in files) for d in names), diff)
            commit(name)

        await step("set_pou_code", ["FB_Unit_0005"], "set_pou_code", path=unit + "/Reset", implementation="nState := 0; // módosítva\nfSum := 1;\nReset := TRUE;\n")
        outcome(await m("compile_project, one change", "compile_project"), "build after one change")
        commit("build")
        await step("create_pou", ["FB_New", "Plc1.plcproj"], "create_pou", path="Plc1/POUs/Axes/FB_New", type="function_block", declaration="FUNCTION_BLOCK FB_New\nVAR\n\tn : INT;\nEND_VAR\n", implementation="n := n + 1;\n")
        await step("delete_object", ["FB_New", "Plc1.plcproj"], "delete_object", path="Plc1/POUs/Axes/FB_New")
        await step("rename_symbol in one block", ["FB_Unit_0005"], "rename_symbol", oldName="fSum", newName="fTotal", scope=[unit], dryRun=False, expectedCount=6)
        free_channel = next((k, c) for k in range(plan.terminals) for c in range(8) if plan.kind(k) == "EL1008" and (k + c) % 9 >= 5)
        channel = f"{plan.terminal_name(free_channel[0])}^Channel {free_channel[1] + 1}^Input"
        await m("link_io dry run", "link_io", variable="PRG_Axis.fbAxis_000.bSensor", channel=channel, dryRun=True)
        full = f"{ecat[plan.terminal_name(free_channel[0])].removeprefix('TIID^')}^Channel {free_channel[1] + 1}^Input"
        await m("link_io dry run, full path", "link_io", variable="PRG_Axis.fbAxis_000.bSensor", channel=full, dryRun=True)
        await m("link_io, ambiguous channel", "link_io", expect_error=True, variable="PRG_Axis.fbAxis_000.bSensor", channel="Channel 1^Input")
        await step("link_io", ["Load.tsproj"], "link_io", variable="PRG_Axis.fbAxis_000.bSensor", channel=channel)
        await step("unlink_io", ["Load.tsproj"], "unlink_io", variable="PRG_Axis.fbAxis_000.bSensor")
        await m("link_io, unknown variable", "link_io", expect_error=True, variable="GVL_IO_000.nope", channel=channel)
        await step("rename_object, a block used by others", ["FB_Unit_0010", "FB_Pump", "FB_Unit_001", "PRG_Area", "Plc1."], "rename_object", path="FB_Unit_0010", newName="FB_Pump")
        outcome(await m("compile_project after the rename", "compile_project"), "build after the rename")
        commit("rename built")
        xml = FOLDER / "units.xml"
        await m("export_plcopen, all units", "export_plcopen", paths=["Plc1/POUs/Units"], file=str(xml))
        await m("export_plcopen, config types", "export_plcopen", paths=["Plc1/DUTs/Config"], file=str(FOLDER / "config.xml"))
        await m("import_plcopen dry run", "import_plcopen", file=str(xml), folder="Plc2/POUs", dryRun=True)
        await m("import_plcopen, config types", "import_plcopen", file=str(FOLDER / "config.xml"), folder="Plc2/DUTs")
        await m("import_plcopen, all units", "import_plcopen", file=str(xml), folder="Plc2/POUs")
        await m("check_all_objects after the import", "check_all_objects", plcProject="Plc2")
        await m("save_project", "save_project")
        await m("shutdown_xae", "shutdown_xae", save=True)
        return tree


async def main():
    if any(FOLDER.iterdir()):
        sys.exit("The folder must be empty.")
    if shells():
        sys.exit("Close every TcXaeShell first.")
    plan = generate.Plan(TERMINALS)
    print(f"{TERMINALS} terminals, {len(plan.variables)} I/O variables in GVLs, {len(plan.links)} EtherCAT links")
    start = time.monotonic()
    objects = await build_project(plan)
    print(f"{objects} PLC objects\n")
    await measure(plan)
    await wait_for_exit()
    (FOLDER / "result.json").write_text(json.dumps(dict(terminals=TERMINALS, objects=objects, variables=len(plan.variables), links=len(plan.links), rows=rows, failures=failures), indent=1), encoding="utf-8")
    print(f"\n{time.monotonic() - start:.0f} s in all. {'ALL CHECKS PASSED' if not failures else 'FAILED: ' + '; '.join(failures)}")
    sys.exit(bool(failures))


asyncio.run(main())
