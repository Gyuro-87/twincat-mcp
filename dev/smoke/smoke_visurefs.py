"""Live smoke test of milestone M20 over real MCP stdio: names in PLC visualizations are found, renamed, refused and put back.

Needs Windows, TwinCAT XAE, git, Python with `mcp` and `pywin32`. Another XAE may stay open; it is not touched.

    python dev/smoke/smoke_visurefs.py <twincat-mcp.exe> <empty folder> [<test build exe>]

Everything happens in new projects below the folder. Nothing is activated or downloaded. With the test build (see
smoke_restore.py) a rename over two visualizations fails at the second one, and everything must come back; its backup is
deleted at the end, if every check has passed.
The frames with parameters come from the test fixtures, because only a person can set them in XAE.
"""
import asyncio
import os
import pathlib
import re
import shutil
import subprocess
import sys

from smoke_common import Server, add_client, check, failures, finish, git, modal_windows, shells, start_with

SERVER, FOLDER = sys.argv[1], pathlib.Path(sys.argv[2]).resolve()
FAULTS = sys.argv[3] if len(sys.argv) > 3 else None
FIXTURES = pathlib.Path(__file__).resolve().parents[2] / "tests" / "TwinCatMcp.Tests" / "Fixtures"
BACKUPS = pathlib.Path(os.environ["LOCALAPPDATA"]) / "twincat-mcp" / "backup"
CLEAN = ['"succeeded"', '"errors": 0']
NO_CLIENT = "no client"


class Home:
    """A project in a git repository of its own."""

    def __init__(self, name):
        self.root = FOLDER / name
        self.solution = self.root / "Smoke" / "Smoke.sln"
        self.plc = self.root / "Smoke" / "Smoke" / "Plc1"

    def init(self):
        subprocess.run(["git", "init", "-q", str(self.root)], check=True)
        git(self.root, "config", "core.autocrlf", "false")
        (self.root / ".gitignore").write_text(".vs/\n*.suo\n_Boot/\n_CompileInfo/\n*.tsproj.bak\n*.~u\n")

    def commit(self, message):
        git(self.root, "add", "-A")
        git(self.root, "-c", "user.name=smoke", "-c", "user.email=smoke@localhost", "commit", "-q", "-m", message)

    def status(self):
        return git(self.root, "status", "--short")

    def changed_lines(self):
        """Without the line numbers for breakpoints, which XAE gives anew with every write of code."""
        return [line for line in git(self.root, "diff", "-U0").splitlines() if re.match(r"[+-](?![+-])", line) and "<LineId " not in line]

    def visu(self, name):
        return (self.plc / "VISUs" / f"{name}.TcVIS").read_text(encoding="utf-8-sig")


async def closed(pid):
    for _ in range(60):
        if pid not in shells():
            return
        await asyncio.sleep(0.5)
    check("XAE ended", False, pid)


async def opened(a, home, name):
    before = set(shells())
    await a.ok(name, "open_project", solutionPath=str(home.solution))
    return next(iter(set(shells()) - before))


async def shutdown(a, pid):
    check("no dialog", not modal_windows(pid))
    await a.ok("shutdown_xae", "shutdown_xae")
    await closed(pid)


def object_id(text):
    return re.search(r'<Visu Name="[^"]+" Id="\{([^}]+)\}"', text)[1]


def fill(home, name):
    """The content of the fixture in the file XAE has made; the object keeps its GUID."""
    fixture = (FIXTURES / f"{name}.TcVIS").read_bytes().decode("utf-8")
    new = fixture.replace(object_id(fixture), object_id(home.visu(name)))
    (home.plc / "VISUs" / f"{name}.TcVIS").write_bytes(new.encode("utf-8"))


async def rename_symbol(a, name, old, new, places, visualizations):
    """Dry run, then the change with the number the dry run gave."""
    text = await a.ok(f"{name}: dry run", "rename_symbol", ["Dry run", f"{visualizations} visualizations", *places], oldName=old, newName=new)
    count = int(re.search(r"(\d+) occurrences", text)[1])
    await a.refused(f"{name}: wrong count", "rename_symbol", [str(count)], oldName=old, newName=new, dryRun=False, expectedCount=count - 1)
    await a.ok(name, "rename_symbol", ["Renamed and saved", f"{count} occurrences", f"{visualizations} visualizations"], oldName=old, newName=new, dryRun=False, expectedCount=count)
    await a.ok(f"{name}: nothing is left", "find_references", ["No occurrence", "No place in"], name=old)


GLOBALS = """{attribute 'qualified_only'}
VAR_GLOBAL
\tbRun : BOOL;
\tbHide : BOOL;
\tnSize : INT := 20;
\tfbPump : FB_Pump;
END_VAR
"""


async def base(a, home, client):
    """Two visualizations that use a variable, a function block and a variable list."""
    before = set(shells())
    home.root.mkdir()
    home.init()
    await a.ok("create_project", "create_project", directory=str(home.root), name="Smoke")
    pid = next(iter(set(shells()) - before))
    await a.ok("FB_Pump", "create_or_replace_pou", path="Plc1/POUs/FB_Pump", type="function_block",
               declaration="FUNCTION_BLOCK FB_Pump\nVAR_OUTPUT\n\tbOn : BOOL;\nEND_VAR\n", implementation="bOn := NOT bOn;\n")
    await a.ok("GVL_Plant", "create_gvl", path="Plc1/GVLs/GVL_Plant", declaration=GLOBALS)
    await a.ok("MAIN", "create_or_replace_pou", path="Plc1/POUs/MAIN", type="program", declaration="PROGRAM MAIN\nVAR\nEND_VAR\n",
               implementation="// bRun őr\nGVL_Plant.fbPump();\nGVL_Plant.bRun := GVL_Plant.fbPump.bOn;\n")
    home.commit("code")
    for name in ("VIS_One", "VIS_Two"):
        await a.ok(name, "create_visualization", [name], path=f"Plc1/VISUs/{name}")
    if client:
        add_client(pid)
        await a.ok("save the client", "save_project")
    home.commit("visualizations")
    await a.ok("elements of VIS_One", "add_visu_elements", ["Changed and saved"], path="VIS_One", elements=[
        dict(type="Rectangle", x=20, y=20, width=100, height=50, name="bRun", text="bRun űrlap", props={
            "State variables.Invisible": "GVL_Plant.bRun AND NOT GVL_Plant.bHide", "Input configuration.Tap.Variable": "GVL_Plant.bRun",
            "Font variables.Size": "GVL_Plant.nSize"}),
        dict(type="Button", x=20, y=90, width=100, height=50, props={"State variables.Invisible": "GVL_Plant.fbPump.bOn"})])
    await a.ok("elements of VIS_Two", "add_visu_elements", ["Changed and saved"], path="VIS_Two", elements=[
        dict(type="Lamp", x=20, y=20, width=50, height=50, props={"Variable": "GVL_Plant.bRun"}),
        dict(type="Line", x=20, y=100, width=100, height=0, props={"State variables.Invisible": "SIZEOF(FB_Pump) > 99"})])
    home.commit("elements")
    return pid


async def names(home):
    print("\n----- names with a client", flush=True)
    async with Server(SERVER) as a:
        pid = await base(a, home, True)
        await shutdown(a, pid)
    start_with(home.plc, "VIS_One")
    home.commit("start visualization")
    async with Server(SERVER) as a:
        pid = await opened(a, home, "open")
        await a.ok("fixture builds", "compile_project", CLEAN)
        await a.ok("save what opening and building have added", "save_project")
        home.commit("built")
        found = await a.ok("find a variable", "find_references", [
            "places in 2 visualizations", '(Rectangle "bRun") | State variables.Invisible | GVL_Plant.bRun AND NOT GVL_Plant.bHide',
            "| Input configuration.Tap.Variable | GVL_Plant.bRun", "Plc1/VISUs/VIS_Two | "], name="bRun")
        check("no label and no element name", "űrlap" not in found, found)
        only = await a.ok("find in one visualization", "find_references", ["Plc1/VISUs/VIS_Two | "], name="bRun", scope=["Plc1/VISUs/VIS_Two"])
        check("only that one", "VIS_One" not in only and "MAIN" not in only, only)
        listed = await a.ok("find a function block", "find_references", ["SIZEOF(FB_Pump) > 99"], name="FB_Pump")
        check("the line is listed", '(Line "Line") | State variables.Invisible' in listed, listed)

        await rename_symbol(a, "variable", "bRun", "bMotorRun", ["| State variables.Invisible |", "VIS_Two"], 2)
        check("label and element name stay", '"bRun"' in home.visu("VIS_One") and "bRun űrlap" in "".join(f.read_text(encoding="utf-8-sig") for f in home.plc.rglob("*.TcGTLO")) + home.visu("VIS_One"))
        await a.ok("builds after the variable", "compile_project", CLEAN)
        home.commit("variable")
        await a.ok("rename the variable list", "rename_object", ["XAE changed the visualizations:", "VIS_One", "VIS_Two"], path="GVL_Plant", newName="GVL_Site")
        await a.ok("builds after the variable list", "compile_project", CLEAN)
        await a.ok("rename the function block", "rename_object", ["XAE changed the visualizations:", "VIS_Two"], path="FB_Pump", newName="FB_Drive")
        await a.ok("nothing is left", "find_references", ["No occurrence", "No place in"], name="FB_Pump")
        await a.ok("builds after the function block", "compile_project", CLEAN)
        home.commit("objects")
        # XAE has saved the visualization itself, so the variable of the font size may have its other form now.
        print("form of the font size:", "object" if 't="FontSizeObject"' in home.visu("VIS_One") else "plain", flush=True)
        form = 't="FontSizeObject"' in home.visu("VIS_One")
        await a.ok("font size is found", "find_references", ["| Font variables.Size | GVL_Site.nSize"], name="nSize")
        await rename_symbol(a, "font size", "nSize", "nHeight", ["| Font variables.Size |"], 1)
        check("its form is kept", form == ('t="FontSizeObject"' in home.visu("VIS_One")) and '"GVL_Site.nHeight"' in home.visu("VIS_One"))
        await a.ok("builds after the font size", "compile_project", CLEAN)
        home.commit("font size")
        await shutdown(a, pid)
    async with Server(SERVER) as a:
        pid = await opened(a, home, "open again")
        await a.ok("builds after reopening", "compile_project", CLEAN)
        await a.ok("names after reopening", "get_visualization", ["GVL_Site.bMotorRun", "GVL_Site.nHeight", "GVL_Site.fbPump.bOn"], path="VIS_One")
        home.commit("reopened")
        await shutdown(a, pid)


async def put_back(home):
    print("\n----- a rename fails at the second visualization", flush=True)
    before = set(BACKUPS.glob("*.TcVIS"))
    async with Server(FAULTS, env={"TWINCAT_MCP_VISU_FAULT": "import"}) as a:
        pid = await opened(a, home, "open with the test build")
        await a.ok("save what reopening has added", "save_project")
        home.commit("before the fault")
        text = await a.ok("dry run", "rename_symbol", ["2 visualizations"], oldName="bMotorRun", newName="bOther")
        count = int(re.search(r"(\d+) occurrences", text)[1])
        reply = await a.refused("the rename fails", "rename_symbol", ["VIS_Two", "The old content is back", "Everything else of this change was put back"],
                                oldName="bMotorRun", newName="bOther", dryRun=False, expectedCount=count)
        print(reply)
        new = set(BACKUPS.glob("*.TcVIS")) - before
        check("one backup, named", len(new) == 1 and all(str(f) in reply for f in new), new)
        check("code and visualizations are as committed", home.changed_lines() == [] and "??" not in home.status() and ".TcVIS" not in home.status(), home.status() + git(home.root, "diff"))
        await a.ok("nothing has the new name", "find_references", ["No occurrence", "No place in"], name="bOther")
        await a.ok("builds", "compile_project", CLEAN)
        await shutdown(a, pid)
    return new


async def frames(home):
    print("\n----- frames with parameters", flush=True)
    before = set(shells())
    home.root.mkdir()
    home.init()
    visualizations = ("VIS_ParFb", "VIS_ParDut", "VIS_Frames")
    async with Server(SERVER) as a:
        await a.ok("create_project", "create_project", directory=str(home.root), name="Smoke")
        pid = next(iter(set(shells()) - before))
        await a.ok("function block", "create_or_replace_pou", path="Plc1/POUs/FB_Probe", type="function_block", declaration="FUNCTION_BLOCK FB_Probe\nVAR\n\tbRun : BOOL;\nEND_VAR\n", implementation="")
        await a.ok("structure", "create_dut", path="Plc1/DUTs/ST_Probe", type="struct", declaration="TYPE ST_Probe :\nSTRUCT\n\tbX : BOOL;\nEND_STRUCT\nEND_TYPE\n")
        await a.ok("enumeration", "create_dut", path="Plc1/DUTs/E_Probe", type="enum", declaration="{attribute 'qualified_only'}\nTYPE E_Probe :\n(\n\teOff := 0,\n\teOn := 1\n);\nEND_TYPE\n")
        await a.ok("variables", "create_gvl", path="Plc1/GVLs/GVL_Par", declaration="{attribute 'qualified_only'}\nVAR_GLOBAL\n\tfbMotor : FB_Probe;\n\tstData : ST_Probe;\n\teMode : E_Probe;\nEND_VAR\n")
        home.commit("code")
        for name in visualizations:
            await a.ok(name, "create_visualization", [name], path=f"Plc1/VISUs/{name}")
        await shutdown(a, pid)
    for name in visualizations:
        fill(home, name)
    home.commit("content of the fixtures")
    plain = FOLDER / "frames-noclient"
    shutil.copytree(home.root, plain)
    async with Server(SERVER) as a:
        pid = await opened(a, home, "open")
        add_client(pid)
        await a.ok("save the client", "save_project")
        await shutdown(a, pid)
    start_with(home.plc, "VIS_Frames")
    async with Server(SERVER) as a:
        pid = await opened(a, home, "open with the client")
        await a.ok("frames build", "compile_project", CLEAN)
        await a.ok("save what the build has added", "save_project")
        home.commit("built")
        await a.ok("types of frame parameters are found", "find_references", ["parameter fbX, type | FB_Probe", "VIS_ParFb | interface | fbX : FB_Probe;"], name="FB_Probe")
        for old, shown in (("FB_Probe", "VIS_ParFb"), ("E_Probe", "VIS_ParDut"), ("ST_Probe", "VIS_ParDut")):
            await a.refused(f"rename of {old} would empty a frame", "rename_object", ["Nothing was changed", "Plc1/VISUs/VIS_Frames | ", f"shows Plc1/VISUs/{shown}"], path=old, newName="X_New")
        # Since 0.6.7 values of frame parameters are renamed (SPEC_0_6 8.3 rule 5); the change itself is in smoke_visu.py.
        await a.ok("variable in a frame parameter", "rename_symbol", ["Dry run, nothing was changed", "1 visualizations", "Frame VIS_ParFb, parameter fbX | GVL_Par.fbMotor"], oldName="fbMotor", newName="fbNew")
        await a.refused("parameter of a framed one", "rename_symbol", ["a frame would lose its parameter"], oldName="fbX", newName="fbY")
        check("refusals leave git clean", home.status() == "", home.status())
        await a.ok("the variable list is no problem", "rename_object", ["XAE changed the visualizations: Plc1/VISUs/VIS_Frames"], path="GVL_Par", newName="GVL_New")
        await a.ok("builds after it", "compile_project", CLEAN)
        home.commit("variable list")
        await shutdown(a, pid)

    print("\n----- the same without a client", flush=True)
    other = Home(plain.name)
    async with Server(SERVER) as a:
        pid = await opened(a, other, "open without a client")
        await a.ok("save what opening has added", "save_project")
        other.commit("opened")
        await a.ok("a framed type is renamed with a warning", "rename_object", ["Still the old name FB_Probe", "parameter fbX, type", "WARNING", NO_CLIENT], path="FB_Probe", newName="FB_New")
        await a.ok("builds", "compile_project", CLEAN)
        other.commit("type")
        await a.ok("only the frame has the old name", "delete_visu_elements", ["Changed and saved"], path="VIS_Frames", elements=["GenElemInst_1", "GenElemInst_2"])
        other.commit("no frames")
        text = await a.ok("an interface that no frame shows is corrected", "rename_object", ["Corrected the interface of Plc1/VISUs/VIS_ParDut", NO_CLIENT], path="E_Probe", newName="E_New")
        check("nothing is left", "Still" not in text, text)
        await a.ok("new type in the interface", "get_visualization", ["eX : E_New;", "stX : ST_Probe;"], path="VIS_ParDut")
        await a.ok("builds after the correction", "compile_project", CLEAN)
        other.commit("corrected")
        await shutdown(a, pid)
    async with Server(SERVER) as a:
        pid = await opened(a, other, "open again")
        await a.ok("the corrected interface stays", "get_visualization", ["eX : E_New;"], path="VIS_ParDut")
        await a.ok("builds after reopening", "compile_project", CLEAN)
        await shutdown(a, pid)


async def table(home):
    """A table made by hand in XAE (fixture VIS_Table): its configuration names the variable list as text (SPEC_0_6 6, pilot H11)."""
    print("\n----- a table", flush=True)
    before = set(shells())
    home.root.mkdir()
    home.init()
    async with Server(SERVER) as a:
        await a.ok("create_project", "create_project", directory=str(home.root), name="Smoke")
        pid = next(iter(set(shells()) - before))
        await a.ok("size", "create_gvl", path="Plc1/GVLs/GVL_TabSize", declaration="{attribute 'qualified_only'}\nVAR_GLOBAL CONSTANT\n\tnRows : INT := 8;\nEND_VAR\n")
        await a.ok("row", "create_dut", path="Plc1/DUTs/ST_Row", type="struct", declaration="TYPE ST_Row :\nSTRUCT\n\tnId : INT;\n\tsName : STRING;\nEND_STRUCT\nEND_TYPE\n")
        await a.ok("data", "create_gvl", path="Plc1/GVLs/GVL_TabData", declaration="{attribute 'qualified_only'}\nVAR_GLOBAL\n\taRows : ARRAY[1..GVL_TabSize.nRows] OF ST_Row;\nEND_VAR\n")
        await a.ok("VIS_Table", "create_visualization", ["VIS_Table"], path="Plc1/VISUs/VIS_Table")
        add_client(pid)
        await a.ok("save the client", "save_project")
        await shutdown(a, pid)
    fill(home, "VIS_Table")
    start_with(home.plc, "VIS_Table")
    async with Server(SERVER) as a:
        pid = await opened(a, home, "open")
        await a.ok("table builds", "compile_project", CLEAN)
        await a.ok("save what the build has added", "save_project")
        home.commit("table")
        text = await a.ok("found as text in the table", "find_references", ["GVL_TabSize found as text in visualizations, at places the server cannot change",
                                                                            "a text match in the saved file", "GenElemInst_2 (VisuFbElemTable", "DataVariableInformation.DataArrayType | ARRAY [1..GVL_TabSize.nRows] OF ST_Row",
                                                                            "DataVariableInformation.Bounds.Identifier | GVL_TabSize.nRows"], name="GVL_TabSize")
        print(text)
        await a.refused("rename_symbol of a name in the table", "rename_symbol", ["cannot change", "nothing was changed", "by hand in XAE", "scope without these visualizations",
                                                                                  "Plc1/VISUs/VIS_Table | GenElemInst_2"], oldName="nRows", newName="nCount")
        check("the refusal leaves git clean", home.status() == "", home.status())
        text = await a.ok("dry run of rename_object", "rename_object", ["Dry run, nothing was changed", "will keep GVL_TabSize", "set the array variable again", "DataArrayType"],
                          path="GVL_TabSize", newName="GVL_TabLen", dryRun=True)
        print(text)
        check("the dry run leaves git clean", home.status() == "", home.status())
        text = await a.ok("rename_object warns about the table", "rename_object", ["Renamed to Plc1/GVLs/GVL_TabLen", "set the array variable again", "VIS_Table | GenElemInst_2"],
                          path="GVL_TabSize", newName="GVL_TabLen")
        print(text)
        check("the warning comes first", text.startswith("WARNING: GVL_TabSize is still in visualizations"), text[:300])
        build = await a.ok("the build reports the table", "compile_project", ["configuration of table"])
        check("only the table fails", '"errors": 1' in build, build[:600])
        home.commit("renamed, table not corrected")
        await shutdown(a, pid)


async def main():
    if not FOLDER.is_dir() or any(FOLDER.iterdir()):
        sys.exit("The folder must exist and be empty.")
    first = Home("names")
    await names(first)
    backups = await put_back(first) if FAULTS else set()
    await frames(Home("frames"))
    await table(Home("table"))
    if not failures:
        for file in backups:
            file.unlink()
            file.with_suffix(".txt").unlink()
    finish()


asyncio.run(main())
