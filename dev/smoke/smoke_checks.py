"""Live smoke test of milestone M9 over real MCP stdio: check all objects, PLCopen export and import.

Needs Windows, TwinCAT XAE, git, Python with `mcp` and `pywin32`. Another XAE may stay open; it is not touched.

    python dev/smoke/smoke_checks.py <twincat-mcp.exe> <empty folder>

Everything happens in a new project below the folder. Nothing is activated or downloaded.
"""
import asyncio
import json
import pathlib
import subprocess
import sys

from smoke_common import Server, check, finish, git, shells

SERVER, FOLDER = sys.argv[1], pathlib.Path(sys.argv[2]).resolve()
PLC = FOLDER / "Smoke" / "Smoke" / "Plc1"
XML = FOLDER / "export.xml"

UNUSED = "FUNCTION_BLOCK FB_Unused\nVAR\n\tn : INT;\n\tb : BOOL;\nEND_VAR\n"
LEVER = dict(
    path="Plc1/POUs/Drives/FB_Lever", type="function_block",
    declaration="// őrző űrlap árvíztűrő\nFUNCTION_BLOCK FB_Lever IMPLEMENTS I_Lever\nVAR_INPUT\n\tmode : E_Mode; // <a> & \"b\"\nEND_VAR\nVAR\n\tdata : ST_Data;\nEND_VAR\n",
    implementation="(* ŐRZŐ °µ€ *)\nIF data.n < 5 AND mode = E_Mode.Run THEN\n\tdata.n := data.n + 1;\nEND_IF\n",
    members=[dict(kind="method", name="Pull", declaration="METHOD PUBLIC Pull : BOOL\n", implementation="Pull := data.n > 3;\n"),
             dict(kind="action", name="Clear", implementation="data.n := 0;\n"),
             dict(kind="property", name="Level", declaration="PROPERTY PUBLIC Level : INT\n", getImplementation="Level := data.n;\n", setImplementation="data.n := Level;\n")])


def commit(message):
    git(FOLDER, "add", "-A")
    git(FOLDER, "-c", "user.name=smoke", "-c", "user.email=smoke@localhost", "commit", "-q", "-m", message)


async def check_all(a):
    await a.ok("check before the first build", "check_all_objects", ['"succeeded"', '"errors": 0'])
    await a.ok("unused FB", "create_pou", path="Plc1/POUs/FB_Unused", type="function_block", declaration=UNUSED, implementation="n := b;\n")
    await a.ok("unused interface", "create_or_replace_pou", path="Plc1/POUs/I_Lever", type="interface", declaration="INTERFACE I_Lever\n",
               members=[dict(kind="method", name="Pull", declaration="METHOD Pull : NoSuchType\n")])
    await a.ok("a build does not see them", "compile_project", ['"succeeded"', '"errors": 0', "check_all_objects does"])
    await a.ok("save", "save_project")
    commit("base")
    result = json.loads(await a.ok("check finds them", "check_all_objects", ['"failed"', "Cannot convert type 'BOOL' to type 'INT'", "NoSuchType"]))
    errors = result["messages"]
    places = {(m.get("object"), m.get("section"), m.get("line")) for m in errors}
    check("with the right places", {("Plc1/POUs/FB_Unused", "implementation", 1), ("Plc1/POUs/I_Lever/Pull", "declaration", 1)} <= places, places)
    check("each error once, count fits", len(errors) == result["errors"] == len({json.dumps(m) for m in errors}), result)
    await a.ok("last build is kept", "get_compile_messages", ['"succeeded"', '"errors": 0'])
    check("nothing was written", git(FOLDER, "status", "--short") == "", git(FOLDER, "status", "--short"))
    await a.ok("fix the FB", "set_pou_code", path="FB_Unused", implementation="n := 1;\n")
    await a.ok("fix the interface", "set_pou_code", path="I_Lever/Pull", declaration="METHOD Pull : BOOL\n")
    for i in range(3):
        await a.ok(f"clean check {i + 1}", "check_all_objects", ['"succeeded"', '"errors": 0'])
    await a.ok("a warning", "set_pou_code", path="FB_Unused", implementation="{warning 'smoke warning'}\nn := 1;\n")
    for i in range(2):
        await a.ok(f"warning shown {i + 1}", "check_all_objects", ['"succeeded"', "smoke warning", '"warnings": 1'])
    await a.ok("without it", "set_pou_code", path="FB_Unused", implementation="n := 1;\n")
    await a.refused("unknown PLC project", "check_all_objects", ["Plc9"], plcProject="Plc9")


async def exchange(a):
    await a.ok("folder", "create_folder", path="Plc1/POUs/Drives")
    await a.ok("enum", "create_dut", path="Plc1/DUTs/E_Mode", type="enum",
               declaration="{attribute 'qualified_only'}\nTYPE E_Mode :\n(\n\tOff := 0, // első\n\tRun\n) BYTE;\nEND_TYPE\n")
    await a.ok("struct", "create_dut", path="Plc1/DUTs/ST_Data", type="struct", declaration="TYPE ST_Data :\nSTRUCT\n\tn : INT := 2; // darab\nEND_STRUCT\nEND_TYPE\n")
    await a.ok("alias", "create_dut", path="Plc1/DUTs/T_Name", type="alias", baseType="STRING(80)")
    await a.ok("gvl", "create_gvl", path="Plc1/GVLs/GVL_Lever", declaration="{attribute 'qualified_only'}\nVAR_GLOBAL\n\tgLever : FB_Lever;\nEND_VAR\n")
    await a.ok("block", "create_or_replace_pou", **LEVER)
    await a.ok("call", "set_pou_code", path="MAIN", implementation="GVL_Lever.gLever(mode := E_Mode.Run);\n")
    await a.ok("builds", "compile_project", ['"succeeded"', '"errors": 0'])
    await a.ok("save", "save_project")
    commit("exchange")

    objects = ["Plc1/DUTs", "Plc1/GVLs", "Plc1/POUs/Drives", "Plc1/POUs/I_Lever"]
    names = "E_Mode, FB_Lever, GVL_Lever, I_Lever, ST_Data, T_Name"
    _, before = await a.call("get_all_pou_code")
    await a.refused("relative path", "export_plcopen", ["full path"], paths=objects, file="export.xml")
    await a.refused("a member alone", "export_plcopen", ["cannot be exported alone"], paths=["FB_Lever/Pull"], file=str(XML))
    check("no file after a refusal", not XML.exists())
    await a.ok("export", "export_plcopen", ["Exported 6 objects", names], paths=objects + ["FB_Lever"], file=str(XML))
    await a.refused("export again", "export_plcopen", ["exists", "overwrite"], paths=objects, file=str(XML))
    await a.ok("overwrite", "export_plcopen", ["Exported 6 objects"], paths=objects, file=str(XML), overwrite=True)
    other = FOLDER / "other.xml"
    other.write_text("<notes>mine</notes>")
    await a.refused("foreign file is kept", "export_plcopen", ["not a PLCopen file"], paths=objects, file=str(other), overwrite=True)
    check("foreign file is unchanged", other.read_text() == "<notes>mine</notes>")
    whole = FOLDER / "whole.xml"
    await a.ok("whole PLC project", "export_plcopen", ["Exported 8 objects", "FB_Unused", "MAIN"], paths=["Plc1"], file=str(whole))
    check("export does not touch the project", git(FOLDER, "status", "--short", "Smoke") == "", git(FOLDER, "status", "--short"))

    await a.refused("names exist", "import_plcopen", ["exist already", "Plc1/DUTs/E_Mode", "Nothing was changed"], file=str(XML))
    await a.refused("not PLCopen", "import_plcopen", ["not PLCopen"], file=str(other))
    check("a refused import changes nothing", git(FOLDER, "status", "--short", "Smoke") == "", git(FOLDER, "status", "--short"))

    await a.ok("MAIN without the call", "set_pou_code", path="MAIN", implementation="")
    for name in ("GVL_Lever", "FB_Lever", "E_Mode", "ST_Data", "T_Name", "I_Lever"):
        await a.ok(f"delete {name}", "delete_object", path=name)
    await a.refused("no such folder", "import_plcopen", ["not found"], file=str(XML), folder="Plc1/Nowhere")
    await a.ok("dry run", "import_plcopen", ["Dry run", names], file=str(XML), dryRun=True)
    await a.ok("import to the old places", "import_plcopen", ["Imported and saved 6 objects", "Plc1/DUTs/E_Mode (enum)", "Plc1/GVLs/GVL_Lever (gvl)",
                                                               "Plc1/Drives/FB_Lever (function_block)"], file=str(XML))
    await a.ok("call again", "set_pou_code", path="MAIN", implementation="GVL_Lever.gLever(mode := E_Mode.Run);\n")
    await a.ok("builds after the import", "compile_project", ['"succeeded"', '"errors": 0'])
    _, after = await a.call("get_all_pou_code")
    moved = after.replace("Plc1/Drives/", "Plc1/POUs/Drives/").replace("=== Plc1/I_Lever", "=== Plc1/POUs/I_Lever")
    check("all code is as before", sorted(before.split("=== ")) == sorted(moved.split("=== ")), "\n".join(set(after.splitlines()) ^ set(before.splitlines())))

    await a.ok("MAIN without the call again", "set_pou_code", path="MAIN", implementation="")
    for name in ("GVL_Lever", "FB_Lever", "E_Mode", "ST_Data", "T_Name", "I_Lever"):
        await a.ok(f"delete {name} again", "delete_object", path=name)
    await a.ok("save all", "save_project")
    await a.ok("new folder", "create_folder", path="Plc1/POUs/Imported")
    await a.ok("import into a folder", "import_plcopen", ["Plc1/POUs/Imported/DUTs/E_Mode (enum)", "Plc1/POUs/Imported/Drives/FB_Lever (function_block)",
                                                           "Plc1/POUs/Imported/I_Lever (interface)"], file=str(XML), folder="Plc1/POUs/Imported")
    check("file on disk", (PLC / "POUs" / "Imported" / "Drives" / "FB_Lever.TcPOU").exists())
    check("Hungarian text on disk", "őrző űrlap árvíztűrő" in (PLC / "POUs" / "Imported" / "Drives" / "FB_Lever.TcPOU").read_text(encoding="utf-8-sig"))
    await a.ok("builds in the folder", "compile_project", ['"succeeded"', '"errors": 0'])
    await a.ok("check in the folder", "check_all_objects", ['"succeeded"', '"errors": 0'])
    await a.ok("save after it", "save_project")
    commit("imported")

    # A name that only XAE refuses, in the middle of a file with other names.
    text = XML.read_text(encoding="utf-8-sig").replace("FB_Lever", "FB_Second").replace("ST_Data", "ST_Second").replace("E_Mode", "E_Second") \
        .replace("T_Name", "T_Second").replace("GVL_Lever", "GVL_Second").replace("I_Lever", "I_Second")
    broken = FOLDER / "broken.xml"
    broken.write_text(text.replace('<dataType name="ST_Second">', '<dataType name="1 wrong">'), encoding="utf-8-sig")
    failed, reply = await a.call("import_plcopen", file=str(broken), folder="Plc1/POUs/Imported")
    check("broken file is refused and taken back", failed and "taken back" in reply, reply)
    _, tree = await a.call("browse_project")
    check("nothing of it is left", "Second" not in tree and "wrong" not in tree, tree)
    left = git(FOLDER, "status", "--short", "Smoke")
    check("nothing of it is on disk", "Second" not in left and "??" not in left, left)


async def main():
    if any(FOLDER.iterdir()):
        sys.exit("The folder must be empty.")
    others = shells()
    subprocess.run(["git", "init", "-q", str(FOLDER)], check=True)
    (FOLDER / ".gitignore").write_text(".vs/\n*.~u\n*.bak\n_Boot/\n_CompileInfo/\n*.xml\n")
    async with Server(SERVER) as a:
        await a.ok("create_project", "create_project", directory=str(FOLDER), name="Smoke")
        await check_all(a)
        await exchange(a)
        await a.ok("shutdown_xae", "shutdown_xae", save=True)
        for _ in range(60):
            if shells() == others:
                break
            await asyncio.sleep(0.5)
    check("only the XAE of this test has ended", shells() == others, shells())
    finish()


asyncio.run(main())
