"""Live smoke test of milestone M10 over real MCP stdio: links between PLC variables and I/O.

Needs Windows, TwinCAT XAE with the EtherCAT device descriptions of Beckhoff, git, Python with `mcp` and `pywin32`.
Another XAE may stay open; it is not touched.

    python dev/smoke/smoke_io.py <twincat-mcp.exe> <empty folder>

Everything happens in a new project below the folder. The terminals are created offline by this script, because the server has
no tool for it. Nothing is scanned, activated or downloaded.
"""
import asyncio
import json
import pathlib
import subprocess
import sys

from smoke_common import Server, check, finish, git, shells

SERVER, FOLDER = sys.argv[1], pathlib.Path(sys.argv[2]).resolve()
TSPROJ = FOLDER / "Smoke" / "Smoke" / "Smoke.tsproj"
COUPLER = "Device 1 (EtherCAT)^Term 1 (EK1100)"
GVL = ("{attribute 'qualified_only'}\nVAR_GLOBAL\n\tbStart AT %I* : BOOL;\n\tbLamp AT %Q* : BOOL;\n\tnIn AT %I* : BYTE;\n"
       "\taIn AT %I* : ARRAY[0..3] OF BOOL;\n\tnWord AT %I* : INT;\n\tstIn AT %I* : ST_In;\nEND_VAR\n")


def commit(message):
    git(FOLDER, "add", "-A")
    git(FOLDER, "-c", "user.name=smoke", "-c", "user.email=smoke@localhost", "commit", "-q", "-m", message)


def create_terminals(pid):
    """EtherCAT master, coupler and three terminals without hardware, in the XAE of this test."""
    script = pathlib.Path(__file__).with_name("create_terminals.ps1")
    result = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(script), "-ProcessId", str(pid)],
                            capture_output=True, text=True)
    check("terminals created", result.returncode == 0, result.stderr)


async def main():
    if any(FOLDER.iterdir()):
        sys.exit("The folder must be empty.")
    others = shells()
    subprocess.run(["git", "init", "-q", str(FOLDER)], check=True)
    (FOLDER / ".gitignore").write_text(".vs/\n*.~u\n*.bak\n_Boot/\n_CompileInfo/\n")
    async with Server(SERVER) as a:
        created = await a.ok("create_project", "create_project", directory=str(FOLDER), name="Smoke")
        pid = json.loads(created[created.index("{"):])["connection"]["processId"]
        await a.ok("no I/O, no links", "list_io_links", ["links of PLC variables: 0"])
        await a.ok("no I/O, nothing free", "list_io_links", ["I/O channels without a link: 0"], unlinked=True)
        await a.ok("struct", "create_dut", path="Plc1/DUTs/ST_In", type="struct",
                   declaration="TYPE ST_In :\nSTRUCT\n\tbA : BOOL;\n\tnV : INT;\n\taB : ARRAY[0..1] OF INT;\nEND_STRUCT\nEND_TYPE\n")
        await a.ok("gvl", "create_gvl", path="Plc1/GVLs/GVL_IO", declaration=GVL)
        await a.refused("before the build", "link_io", ["GVL_IO.bStart is declared in Plc1/GVLs/GVL_IO", "check_all_objects, then compile_project"], variable="GVL_IO.bStart", channel="Term 2 (EL1008)^Channel 1^Input")
        await a.ok("build", "compile_project", ['"succeeded"', '"errors": 0'])
        # A variable list that no code uses, added after a build: the next build succeeds, but leaves the process image as it was.
        await a.ok("late gvl, not qualified", "create_gvl", path="Plc1/GVLs/GVL_Late", declaration="VAR_GLOBAL\n\tbLate AT %I* : BOOL;\nEND_VAR\n")
        await a.ok("build leaves it out", "compile_project", ['"succeeded"', '"errors": 0'])
        await a.ok("the list says so", "list_io_links", ["not in the process image", "check_all_objects, then compile_project", "GVL_Late.bLate (Plc1/GVLs/GVL_Late)"], unlinked=True)
        await a.refused("link_io says so", "link_io", ["GVL_Late.bLate is declared in Plc1/GVLs/GVL_Late", "check_all_objects, then compile_project", "Nothing was changed"], variable="GVL_Late.bLate", channel="Term 2 (EL1008)^Channel 2^Input")
        await a.ok("the remedy: check", "check_all_objects", ['"succeeded"', '"errors": 0'])
        await a.ok("the remedy: build", "compile_project", ['"succeeded"', '"errors": 0'])
        free = await a.ok("now it is free", "list_io_links", ["GVL_Late.bLate (BOOL, 8 bit, input)"], unlinked=True)
        check("and not reported any more", "not in the process image" not in free, free)
        create_terminals(pid)  # after the build: a device without any link makes the build open a dialog
        await a.ok("save", "save_project")
        commit("base")

        free = await a.ok("what is free", "list_io_links", [
            "PLC variables without a link: 7", "GVL_IO.bStart (BOOL, 8 bit, input)", "GVL_IO.bLamp (BOOL, 8 bit, output)", "I/O channels without a link: ",
            f"{COUPLER}^Term 2 (EL1008)^Channel 1^Input (BIT, 1 bit, input)", f"{COUPLER}^Term 4 (EL3064)^AI Standard Channel 1^Value (INT, 16 bit, input)"], unlinked=True)
        check("no diagnostics without a filter", "WcState" not in free and "InfoData" not in free and "DevState" not in free, free)
        check("every terminal once", free.count("Term 2 (EL1008)^Channel 1^Input") == 1, free)
        await a.ok("diagnostics with a filter", "list_io_links", ["Term 2 (EL1008)^WcState^WcState"], unlinked=True, filter="WcState")
        await a.ok("maxResults", "list_io_links", ["5 more"], unlinked=True, maxResults=2)
        one_terminal = await a.ok("channels of one terminal", "list_io_links", ["Term 3 (EL2008)^Channel 8^Output"], unlinked=True, filter="Term 3 (EL2008)")
        check("only that terminal", "Term 2" not in one_terminal and "Term 4" not in one_terminal, one_terminal)
        plc_side = await a.ok("only the PLC side", "list_io_links", ["PLC variables without a link", "GVL_IO.bStart"], unlinked=True, side="plc")
        check("no channels", "I/O channels" not in plc_side, plc_side)
        io_side = await a.ok("only the I/O side", "list_io_links", ["I/O channels without a link"], unlinked=True, side="io")
        check("no PLC variables", "PLC variables" not in io_side, io_side)
        await a.refused("side without unlinked", "list_io_links", ["only with unlinked"], side="plc")
        await a.ok("full path of a channel", "link_io", ["possible"], variable="GVL_IO.bStart", channel=f"{COUPLER}^Term 2 (EL1008)^Channel 1^Input", dryRun=True)

        one = dict(variable="GVL_IO.bStart", channel="Term 2 (EL1008)^Channel 1^Input")
        await a.ok("dry run", "link_io", ["Dry run", "possible"], **one, dryRun=True)
        await a.refused("wrong direction", "link_io", ["an output, the channel an input", "Nothing was changed"], variable="GVL_IO.bLamp", channel="Term 2 (EL1008)^Channel 1^Input")
        await a.refused("wrong size", "link_io", ["sizes differ", "Nothing was changed"], variable="GVL_IO.nIn", channel="Term 4 (EL3064)^AI Standard Channel 1^Value")
        await a.refused("ambiguous channel", "link_io", ["ambiguous"], variable="GVL_IO.bStart", channel="Input")
        await a.refused("unknown channel", "link_io", ["No I/O channel"], variable="GVL_IO.bStart", channel="Term 9^Channel 1^Input")
        await a.refused("unknown variable", "link_io", ["No PLC process variable"], variable="GVL_IO.nope", channel="Term 2 (EL1008)^Channel 1^Input")
        check("nothing changed so far", git(FOLDER, "status", "--short") == "", git(FOLDER, "status", "--short"))

        print(await a.ok("link", "link_io", ["Linked and saved: GVL_IO.bStart", "activates"], **one))
        added = [l for l in git(FOLDER, "diff", "-U0").splitlines() if l[:1] in "+-" and l[:3] not in ("+++", "---")]
        check("the .tsproj has only the new link", len(added) == 7 and all(l.startswith("+") for l in added) and "GVL_IO.bStart" in "".join(added), added)
        await a.refused("same link twice", "link_io", ["Already linked", "unlink_io"], **one)
        await a.refused("variable is used", "link_io", ["Already linked"], variable="GVL_IO.bStart", channel="Term 2 (EL1008)^Channel 2^Input")
        await a.refused("channel is used", "link_io", ["Already linked"], variable="GVL_IO.aIn[0]", channel="Term 2 (EL1008)^Channel 1^Input")
        await a.ok("output", "link_io", ["Linked and saved"], variable="gvl_io.blamp", channel="Term 3 (EL2008)^Channel 1^Output")
        await a.ok("array element", "link_io", ["GVL_IO.aIn[1]"], variable="GVL_IO.aIn[1]", channel=f"TIID^{COUPLER}^Term 2 (EL1008)^Channel 5^Input")
        await a.ok("structure member", "link_io", ["GVL_IO.stIn.nV"], variable="GVL_IO.stIn.nV", channel="Term 4 (EL3064)^AI Standard Channel 1^Value")
        await a.ok("array in a structure", "link_io", ["GVL_IO.stIn.aB[1]"], variable="GVL_IO.stIn.aB[1]", channel="Term 4 (EL3064)^AI Standard Channel 2^Value")
        await a.ok("status bit", "link_io", ["GVL_IO.stIn.bA"], variable="GVL_IO.stIn.bA", channel="AI Standard Channel 1^Status^Underrange")
        await a.refused("whole of a used part", "link_io", ["sizes differ"], variable="GVL_IO.stIn", channel="Term 4 (EL3064)^AI Standard Channel 3^Value")
        print(await a.ok("list", "list_io_links", ["links of PLC variables: 6", f"GVL_IO.bStart = {COUPLER}^Term 2 (EL1008)^Channel 1^Input",
                                                   f"GVL_IO.stIn.aB[1] = {COUPLER}^Term 4 (EL3064)^AI Standard Channel 2^Value"]))
        await a.ok("filter by channel", "list_io_links", ["links of PLC variables: 1", "bLamp"], filter="el2008")
        free = await a.ok("free after linking", "list_io_links", ["PLC variables without a link: 3", "GVL_IO.nIn", "GVL_IO.nWord"], unlinked=True)
        check("used channels are not free", "Channel 5^Input" not in free and "Channel 1^Status" not in free, free)
        await a.ok("build with links, no dialog", "compile_project", ['"succeeded"', '"errors": 0'])
        await a.ok("links are still there", "list_io_links", ["links of PLC variables: 6"])
        await a.ok("save", "save_project")
        commit("linked")

        await a.refused("unlink needs a side", "unlink_io", ["Give variable"])
        await a.refused("several links", "unlink_io", ["Several links"], channel="Value")
        await a.refused("no such link", "unlink_io", ["No link"], variable="GVL_IO.nWord")
        await a.ok("unlink dry run", "unlink_io", ["Dry run", "GVL_IO.bStart"], variable="GVL_IO.bStart", dryRun=True)
        check("still nothing changed", git(FOLDER, "status", "--short") == "", git(FOLDER, "status", "--short"))
        await a.ok("unlink by variable", "unlink_io", ["Unlinked and saved: GVL_IO.bStart"], variable="GVL_IO.bStart")
        await a.ok("unlink by channel", "unlink_io", ["GVL_IO.stIn.aB[1]"], channel="AI Standard Channel 2^Value")
        await a.ok("unlink by both", "unlink_io", ["GVL_IO.aIn[1]"], variable="GVL_IO.aIn[1]", channel="Channel 5^Input")
        await a.ok("three left", "list_io_links", ["links of PLC variables: 3", "GVL_IO.bLamp", "GVL_IO.stIn.nV", "GVL_IO.stIn.bA"])
        check("gone from the .tsproj", "GVL_IO.bStart\" VarB" not in TSPROJ.read_text(encoding="utf-8-sig"))

        await a.ok("rename an unlinked variable", "set_pou_code", path="GVL_IO", declaration=GVL.replace("bStart", "bBegin"))
        await a.ok("build without a dialog", "compile_project", ['"succeeded"', '"errors": 0'])
        await a.ok("link the new name", "link_io", ["GVL_IO.bBegin"], variable="GVL_IO.bBegin", channel="Term 2 (EL1008)^Channel 1^Input")

        for name in ("GVL_IO.bLamp", "GVL_IO.stIn.nV", "GVL_IO.stIn.bA"):
            text = await a.ok(f"unlink {name}", "unlink_io", [name], variable=name)
            check("no note while links are left", "sync master" not in text, text)
        await a.ok("note for the last link", "unlink_io", ["Device 1 (EtherCAT) has no link left", "sync master"], variable="GVL_IO.bBegin")
        await a.ok("link it again", "link_io", ["GVL_IO.bBegin"], variable="GVL_IO.bBegin", channel="Term 2 (EL1008)^Channel 1^Input")

        late = dict(variable="GVL_Late.bLate", channel="Term 2 (EL1008)^Channel 2^Input")
        await a.ok("and can be linked", "link_io", ["Linked and saved: GVL_Late.bLate"], **late)
        await a.ok("unlink the late one", "unlink_io", ["GVL_Late.bLate"], variable="GVL_Late.bLate")

        await a.ok("close", "close_project", save=True)
        await a.ok("open again", "open_project", solutionPath=str(FOLDER / "Smoke" / "Smoke.sln"))
        await a.ok("links after opening", "list_io_links", ["links of PLC variables: 1", "GVL_IO.bBegin"])
        await a.ok("shutdown_xae", "shutdown_xae", save=True)
        for _ in range(60):
            if shells() == others:
                break
            await asyncio.sleep(0.5)
    check("only the XAE of this test has ended", shells() == others, shells())
    finish()


asyncio.run(main())
