"""Live smoke test of milestone M21 over real MCP stdio: the variable check never contradicts the compiler.

Needs Windows, TwinCAT XAE, git, Python with `mcp` and `pywin32`. Another XAE may stay open; it is not touched.

    python dev/smoke/smoke_visucheck.py <twincat-mcp.exe> <empty folder>

Everything happens in a new project below the folder. Nothing is activated or downloaded. The project has a client, so the
compiler looks at the same expressions: what the check calls found must compile, and what it calls missing must be an error.
Every variable property that the server can write is tried with a wrong and with a right name.
"""
import asyncio
import json
import pathlib
import re
import subprocess
import sys

from smoke_common import Server, add_client, check, finish, git, modal_windows, shells, start_with

SERVER, FOLDER = sys.argv[1], pathlib.Path(sys.argv[2]).resolve()
PLC = FOLDER / "Smoke" / "Smoke" / "Plc1"
SOLUTION = FOLDER / "Smoke" / "Smoke.sln"
TYPES = ["Rectangle", "RoundedRectangle", "Ellipse", "Line", "Button", "TextField", "Lamp", "Frame", "BarDisplay", "Meter180", "Meter"]

OBJECTS = [
    ("create_dut", dict(path="Plc1/DUTs/ST_Base", type="struct", declaration="TYPE ST_Base :\nSTRUCT\n\tbBase : BOOL;\nEND_STRUCT\nEND_TYPE\n")),
    ("create_dut", dict(path="Plc1/DUTs/ST_Axis", type="struct", declaration="TYPE ST_Axis EXTENDS ST_Base :\nSTRUCT\n\tbReady : BOOL;\n\taPos : ARRAY[0..2] OF BOOL;\nEND_STRUCT\nEND_TYPE\n")),
    ("create_dut", dict(path="Plc1/DUTs/T_Axis", type="alias", declaration="TYPE T_Axis : ST_Axis;\nEND_TYPE\n")),
    ("create_dut", dict(path="Plc1/DUTs/E_Mode", type="enum", declaration="{attribute 'qualified_only'}\nTYPE E_Mode :\n(\n\teOff := 0,\n\teAuto := 1\n);\nEND_TYPE\n")),
    ("create_dut", dict(path="Plc1/DUTs/E_Old", type="enum", declaration="TYPE E_Old :\n(\n\teOldOne := 0,\n\teOldTwo\n);\nEND_TYPE\n")),
    ("create_or_replace_pou", dict(path="Plc1/POUs/FB_Motor", type="function_block", implementation="",
                                   declaration="FUNCTION_BLOCK FB_Motor\nVAR_INPUT\n\tbEnable : BOOL;\nEND_VAR\nVAR_OUTPUT\n\tstAxis : ST_Axis;\nEND_VAR\nVAR_IN_OUT\n\tbInOut : BOOL;\nEND_VAR\n"
                                               "VAR\n\tbInner : BOOL;\nEND_VAR\nVAR_STAT\n\tbStatic : BOOL;\nEND_VAR\nVAR_TEMP\n\tbTemp : BOOL;\nEND_VAR\n",
                                   members=[dict(kind="property", name="Running", declaration="PROPERTY PUBLIC Running : BOOL\n", getImplementation="Running := bInner;\n"),
                                            dict(kind="property", name="Hidden", declaration="PROPERTY PRIVATE Hidden : BOOL\n", getImplementation="Hidden := bInner;\n"),
                                            dict(kind="method", name="IsOn", declaration="METHOD PUBLIC IsOn : BOOL\n", implementation="IsOn := bInner;\n")])),
    ("create_or_replace_pou", dict(path="Plc1/POUs/FB_Child", type="function_block", implementation="", declaration="FUNCTION_BLOCK FB_Child EXTENDS FB_Motor\nVAR\n\tbOwn : BOOL;\nEND_VAR\n")),
    ("create_gvl", dict(path="Plc1/GVLs/GVL_Main", declaration="{attribute 'qualified_only'}\nVAR_GLOBAL CONSTANT\n\tcMax : INT := 3;\nEND_VAR\nVAR_GLOBAL\n"
                                                               "\tbStart, bStop : BOOL; // bComment : BOOL;\n\tnSpeed : INT := LIMIT(0, 5, 10);\n\tfbMotor : FB_Motor;\n\tfbChild : FB_Child;\n"
                                                               "\taAxis : ARRAY[0..3, 1..GVL_Main.cMax] OF ST_Axis;\n\taList : ARRAY[0..1] OF ARRAY[0..1] OF ST_Axis;\n\tpAxis : POINTER TO ST_Axis;\n"
                                                               "\trAxis : REFERENCE TO ST_Axis;\n\tstAlias : T_Axis;\n\tfbTimer : TON;\n\teMode : E_Mode;\n\tsText : STRING(20) := 'a;b';\n\ttRun : TIME := T#1S500MS;\n\twBits : WORD;\nEND_VAR\n")),
    ("create_gvl", dict(path="Plc1/GVLs/GVL_Open", declaration="VAR_GLOBAL\n\tbGlobal : BOOL;\n\tstOpen : ST_Axis;\nEND_VAR\n")),
    ("create_gvl", dict(path="Plc1/GVLs/GVL_Out", declaration="{attribute 'qualified_only'}\nVAR_GLOBAL\n\tbOutside : BOOL;\nEND_VAR\n")),
    ("create_or_replace_pou", dict(path="Plc1/POUs/MAIN", type="program", declaration="PROGRAM MAIN\nVAR\n\tbLocal : BOOL;\nEND_VAR\nVAR_TEMP\n\tbShort : BOOL;\nEND_VAR\n", implementation="bLocal := TRUE;\n")),
]

FOUND = [
    "GVL_Main.bStart", "gvl_main.BSTOP AND NOT (GVL_Main.nSpeed > 5)", "GVL_Main.nSpeed * 2 + 16#FF > GVL_Main.cMax", "GVL_Main.fbMotor.bEnable", "GVL_Main.fbMotor.bInner",
    "GVL_Main.fbMotor.bStatic", "GVL_Main.fbMotor.stAxis.bReady", "GVL_Main.fbMotor.stAxis.bBase", "GVL_Main.fbMotor.stAxis.aPos[2]", "GVL_Main.fbMotor.Running", "GVL_Main.fbChild.bOwn",
    "GVL_Main.fbChild.bEnable", "GVL_Main.fbChild.Running", "GVL_Main.aAxis[1, 2].bReady", "GVL_Main.aAxis[GVL_Main.nSpeed, (1 + 1)].bBase", "GVL_Main.aList[0][1].bReady",
    "GVL_Main.rAxis.bReady", "GVL_Main.stAlias.bReady", "GVL_Main.eMode = E_Mode.eAuto", "GVL_Main.sText = 'GVL_Main.nothing'", "GVL_Main.tRun > T#1S500MS", "bGlobal OR stOpen.bReady",
    "GVL_Open.bGlobal", "GVL_Main.nSpeed = eOldTwo", "MAIN.bLocal", "TRUE"]

# expression, the word that the compiler must name
MISSING = [
    ("GVL_Main.bStrat", "bStrat"), ("GVL_Main.bStart AND GVL_Main.bNoneA", "bNoneA"), ("GVL_Main.bComment", "bComment"), ("GVL_Main.fbMotor.bEnabel", "bEnabel"),
    ("GVL_Main.fbMotor.stAxis.bRedy", "bRedy"), ("GVL_Main.aAxis[1, 2].bNoneB", "bNoneB"), ("GVL_Main.aAxis[GVL_Main.nNoneC, 2].bReady", "nNoneC"), ("GVL_Main.aList[0][1].bNoneD", "bNoneD"),
    ("GVL_Main.rAxis.bNoneE", "bNoneE"), ("GVL_Main.stAlias.bNoneF", "bNoneF"), ("GVL_Main.fbChild.bNoneG", "bNoneG"), ("GVL_Main.eMode = E_Mode.eNoneH", "eNoneH"),
    ("MAIN.bNoneI", "bNoneI"), ("stOpen.bNoneJ", "bNoneJ"), ("GVL_Open.bNoneK", "bNoneK"), ("BOOL_TO_INT(GVL_Main.bNoneL) > 0", "bNoneL")]

# The check says nothing about these. What the compiler says is only printed.
UNKNOWN = [
    "bStart", "GVL_Mian.bStart", "GVL_Main.fbTimer.Q", "GVL_Main.fbTimer.bNoneM", "GVL_Main.pAxis^.bReady", "GVL_Main.fbMotor.IsOn()", "GVL_Main.fbMotor.Hidden", "GVL_Main.fbMotor.bInOut",
    "GVL_Main.fbMotor.bTemp", "GVL_Main.wBits.3", "INT_TO_BOOL(GVL_Main.nSpeed)", "MAIN.bShort", "GVL_Out.bOutside"]


def commit(message):
    git(FOLDER, "add", "-A")
    git(FOLDER, "-c", "user.name=smoke", "-c", "user.email=smoke@localhost", "commit", "-q", "-m", message)


async def closed(pid):
    for _ in range(60):
        if pid not in shells():
            return
        await asyncio.sleep(0.5)
    check("XAE ended", False, pid)


def counts(text):
    found = re.search(r"Variables: (\d+) found, (\d+) missing, (\d+) not checked", text)
    return tuple(map(int, found.groups())) if found else text[-300:]


def rows(expressions):
    return [dict(type="Rectangle", x=20 + 60 * (i % 10), y=20 + 60 * (i // 10), width=50, height=50, props={"State variables.Invisible": e}) for i, e in enumerate(expressions)]


async def errors(a, name):
    """What the compiler says about this visualization. It goes on compiling those that were shown before."""
    failed, text = await a.call("compile_project", maxErrors=2000, maxWarnings=0)
    result = json.loads(text[text.index("{"):])
    check("all errors are listed", not failed and len([m for m in result["messages"] if m["severity"] == "error"]) == result["errors"], text[:300])
    return [m["message"] for m in result["messages"] if m["severity"] == "error" and f"{name}.TcVIS" in str(m.get("source"))]


async def show(a, name):
    """The start visualization shows only this one."""
    failed, text = await a.call("get_visualization", path="VIS_Start")
    old = re.findall(r"(GenElemInst_\d+)", text)
    if old:
        await a.ok("take the last one out", "delete_visu_elements", path="VIS_Start", elements=sorted(set(old)))
    await a.ok(f"show {name}", "add_visu_elements", ["Changed and saved"], path="VIS_Start", elements=[dict(type="Frame", x=0, y=0, width=900, height=600, props={"Frame reference": name})])


async def properties(a):
    """Elements of all types with every variable property that can be written."""
    elements, number = [], 0
    for i, kind in enumerate(TYPES):
        text = await a.ok(f"properties of {kind}", "list_visu_element_types", type=kind)
        props = {}
        for path in re.findall(r"^(\S.*?)  variable$", text, re.M):
            number += 1
            props[path] = f"GVL_Names.NAME{number}x"
        if kind == "Frame":
            props["Frame reference"] = "VIS_Empty"
        elements.append(dict(type=kind, x=20 + 110 * i, y=20, width=100, height=50, props=props))
    return elements, number


def named(elements, prefix):
    return json.loads(json.dumps(elements).replace("NAME", prefix))


async def main():
    if not FOLDER.is_dir() or any(FOLDER.iterdir()):
        sys.exit("The folder must exist and be empty.")
    subprocess.run(["git", "init", "-q", str(FOLDER)], check=True)
    (FOLDER / ".gitignore").write_text(".vs/\n*.suo\n_Boot/\n_CompileInfo/\n*.tsproj.bak\n*.~u\n")
    before = set(shells())
    async with Server(SERVER) as a:
        await a.ok("create_project", "create_project", directory=str(FOLDER), name="Smoke")
        pid = next(iter(set(shells()) - before))
        for tool, args in OBJECTS:
            await a.ok(args["path"], tool, **args)
        commit("code")
        for name in ("VIS_Start", "VIS_Empty", "VIS_Found", "VIS_Missing", "VIS_Unknown", "VIS_Wrong", "VIS_Right"):
            await a.ok(name, "create_visualization", path=f"Plc1/VISUs/{name}")
        add_client(pid)
        await a.ok("save the client", "save_project")
        await a.ok("shutdown_xae", "shutdown_xae")
        await closed(pid)
    start_with(PLC, "VIS_Start")
    project = PLC / "Plc1.plcproj"
    text = project.read_bytes().decode("utf-8-sig")
    new, count = re.subn(r'(<Compile Include="GVLs\\GVL_Out\.TcGVL">)', r"\1\n      <ExcludeFromBuild>true</ExcludeFromBuild>", text)
    check("one variable list excluded from the build", count == 1, count)
    project.write_bytes(b"\xef\xbb\xbf" + new.encode("utf-8"))
    commit("start visualization, one list excluded")
    before = set(shells())
    async with Server(SERVER) as a:
        await a.ok("open_project", "open_project", solutionPath=str(SOLUTION))
        pid = next(iter(set(shells()) - before))
        await a.ok("save what opening has added", "save_project")

        dry = await a.ok("dry run", "add_visu_elements", ["Dry run"], path="VIS_Found", elements=rows(FOUND), dryRun=True)
        check("the dry run checks too", counts(dry) == (len(FOUND), 0, 0), counts(dry) if isinstance(counts(dry), str) else dry[-1500:])
        text = await a.ok("right names", "add_visu_elements", path="VIS_Found", elements=rows(FOUND))
        check("all found", counts(text) == (len(FOUND), 0, 0), text[-1500:])
        await show(a, "VIS_Found")
        found = await errors(a, "VIS_Found")
        check("the compiler agrees: 0 errors", not found, found)

        text = await a.ok("wrong names", "add_visu_elements", ["similar: bStart", "similar: bEnable"], path="VIS_Missing", elements=rows(e for e, _ in MISSING))
        check("all missing", counts(text) == (0, len(MISSING), 0), text[-3000:])
        await show(a, "VIS_Missing")
        found = await errors(a, "VIS_Missing")
        silent = [word for _, word in MISSING if not any(word.upper() in m.upper() for m in found)]
        check("the compiler agrees with each", not silent, f"{silent} {found}")
        text = await a.ok("get_visualization without the check", "get_visualization", path="VIS_Missing")
        check("no check by default", "Variables:" not in text)
        text = await a.ok("get_visualization with the check", "get_visualization", ["--- check", "GVL_Main has no bStrat; similar: bStart"], path="VIS_Missing", check=True)
        check("same result", counts(text) == (0, len(MISSING), 0), text[-600:])
        text = await a.ok("one element", "get_visualization", path="VIS_Missing", element="GenElemInst_1", check=True)
        check("only that one", counts(text) == (0, 1, 0), text[-600:])
        text = await a.ok("correct it", "update_visu_elements", ["Variables: 1 found, 0 missing"], path="VIS_Missing", changes=[dict(element="GenElemInst_1", props={"State variables.Invisible": "GVL_Main.bStart"})])
        text = await a.ok("a change without variables", "update_visu_elements", path="VIS_Missing", changes=[dict(element="GenElemInst_1", props={"Position.X": 5})])
        check("has no check", "Variables:" not in text, text)

        text = await a.ok("unknown names", "add_visu_elements", ["excluded from the build", "similar: GVL_Main"], path="VIS_Unknown", elements=rows(UNKNOWN))
        check("none is judged", counts(text) == (0, 0, len(UNKNOWN)), text[-3000:])
        await show(a, "VIS_Unknown")
        print("the compiler about what was not checked:", *await errors(a, "VIS_Unknown"), sep="\n  ", flush=True)

        elements, number = await properties(a)
        names = "".join(f"\tok{i}x : BOOL;\n" for i in range(1, number + 1))
        await a.ok("GVL_Names", "create_gvl", path="Plc1/GVLs/GVL_Names", declaration=f"{{attribute 'qualified_only'}}\nVAR_GLOBAL\n{names}END_VAR\n")
        text = await a.ok(f"wrong name in all {number} variable properties", "add_visu_elements", path="VIS_Wrong", elements=named(elements, "bad"))
        check("all missing", counts(text) == (0, number, 0), counts(text))
        await show(a, "VIS_Wrong")
        found = await errors(a, "VIS_Wrong")
        silent = [i for i in range(1, number + 1) if not any(f"BAD{i}X" in m.upper() for m in found)]
        check("the compiler reports each", not silent, f"{silent} of {found[:5]}")
        text = await a.ok("right name in all of them", "add_visu_elements", path="VIS_Right", elements=named(elements, "ok"))
        check("all found", counts(text) == (number, 0, 0), counts(text))
        await show(a, "VIS_Right")
        found = await errors(a, "VIS_Right")
        unknown = [m for m in found if re.search(r"not defined|no component|unknown", m, re.I)]
        check("the compiler knows every name", not unknown, unknown[:5])
        print(f"{len(found)} errors because of the types, for example:", *found[:3], sep="\n  ", flush=True)
        commit("all properties")

        text = await a.ok("rename of a property: the rest is missing", "rename_object", ["Still Running", "missing: Plc1/VISUs/VIS_Found", "has no Running"], path="FB_Motor/Running", newName="IsRunning")
        print(text)
        text = await a.ok("rename with the declaration", "rename_symbol", oldName="bStop", newName="bHalt", dryRun=False, expectedCount=2)
        check("the new name is found", counts(text) == (1, 0, 0), text[-600:])
        text = await a.ok("rename in the visualization only", "rename_symbol", ["has no bStopp"], oldName="bHalt", newName="bStopp", scope=["Plc1/VISUs/VIS_Found"], dryRun=False, expectedCount=1)
        check("no dialog", not modal_windows(pid))
        await a.ok("shutdown_xae", "shutdown_xae", save=True)
        await closed(pid)
    finish()


asyncio.run(main())
