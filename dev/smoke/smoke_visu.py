"""Live smoke test of milestone M16 over real MCP stdio: create, list and read PLC visualizations, rename and delete them.

Needs Windows, TwinCAT XAE, git, Python with `mcp` and `pywin32`. Another XAE may stay open; it is not touched.

    python dev/smoke/smoke_visu.py <twincat-mcp.exe> <empty folder>

Everything happens in a new project below the folder. Nothing is activated or downloaded.
The elements come from the test fixtures: their content replaces the empty files while the solution is closed.
"""
import asyncio
import pathlib
import re
import subprocess
import sys
import time

import pythoncom
import win32com.client
from smoke_common import Server, check, finish, git, modal_windows, shells

SERVER, FOLDER = sys.argv[1], pathlib.Path(sys.argv[2]).resolve()
PLC = FOLDER / "Smoke" / "Smoke" / "Plc1"
FIXTURES = pathlib.Path(__file__).resolve().parents[2] / "tests" / "TwinCatMcp.Tests" / "Fixtures"


def commit(message):
    git(FOLDER, "add", "-A")
    git(FOLDER, "-c", "user.name=smoke", "-c", "user.email=smoke@localhost", "commit", "-q", "-m", message)


def status():
    return git(FOLDER, "status", "--short")


def object_id(text):
    return re.search(r'<Visu Name="[^"]+" Id="\{([^}]+)\}"', text)[1]


def fill(name):
    """The content of the fixture in the file XAE has made; the object keeps its GUID."""
    file = PLC / "VISUs" / f"{name}.TcVIS"
    fixture = (FIXTURES / file.name).read_bytes().decode("utf-8")
    new = fixture.replace(object_id(fixture), object_id(file.read_text(encoding="utf-8-sig")))
    file.write_bytes(new.encode("utf-8"))


def retry(action):
    """XAE rejects calls while it is busy."""
    for _ in range(60):
        try:
            return action()
        except pythoncom.com_error:
            time.sleep(0.5)
    return action()


def dte(pid):
    table, context = pythoncom.GetRunningObjectTable(), pythoncom.CreateBindCtx(0)
    for moniker in table:
        name = moniker.GetDisplayName(context, None)
        if name.startswith("!TcXaeShell") and name.endswith(f":{pid}"):
            return win32com.client.Dispatch(table.GetObject(moniker).QueryInterface(pythoncom.IID_IDispatch))
    raise RuntimeError(f"XAE {pid} not found")


def paste_in_editor(pid, name):
    """An unsaved edit like one of the user: copy and paste in the open editor."""
    xae = dte(pid)
    retry(lambda: xae.ItemOperations.OpenFile(str(PLC / "VISUs" / f"{name}.TcVIS")))
    time.sleep(2)
    for command in ("Edit.SelectAll", "Edit.Copy", "Edit.Paste"):
        retry(lambda: xae.ExecuteCommand(command))
    return retry(lambda: [d.Name for d in xae.Documents if not d.Saved])


async def closed(pid):
    for _ in range(60):
        if pid not in shells():
            return
        await asyncio.sleep(0.5)


async def create(a):
    await a.ok("none at first", "list_visualizations", ["No visualizations."])
    text = await a.ok("first visualization", "create_visualization",
                      ["Created and saved Plc1/VISUs/VIS_Page (visualization)", "Visualization Manager", "GlobalTextList", "library System_VisuElems", "library files"],
                      path="Plc1/VISUs/VIS_Page")
    print(text)
    second = await a.ok("second visualization", "create_visualization", ["VIS_Part"], path="Plc1/VISUs/VIS_Part")
    check("the second one adds nothing else", "XAE also added" not in second and "library files" not in second, second)
    await a.ok("in the project itself", "create_visualization", ["Plc1/VIS_Root"], path="Plc1/VIS_Root")
    await a.refused("name is taken", "create_visualization", ["already exists"], path="Plc1/VISUs/VIS_Page")
    await a.refused("wrong parent", "create_visualization", ["needs a folder"], path="Plc1/POUs/MAIN/VIS_X")
    await a.refused("unknown folder", "create_visualization", ["not found"], path="Plc1/Nothing/VIS_X")
    await a.ok("listed", "list_visualizations", ["Plc1/VISUs/VIS_Page  0 x 0, 0 elements", "Plc1/VIS_Root  0 x 0, 0 elements"])
    await a.ok("empty one read", "get_visualization", ["0 elements", "VAR_IN_OUT", "hash="], path="VIS_Page")
    await a.ok("builds", "compile_project", ['"succeeded"', '"errors": 0'])
    commit("visualizations")


async def read(a, pid):
    await a.ok("list with content", "list_visualizations", ["Plc1/VISUs/VIS_Page  600 x 340, 9 elements, frames: VIS_Part", "Plc1/VISUs/VIS_Part  0 x 0, 0 elements"])
    listed = await a.ok("list below a folder", "list_visualizations", ["VIS_Part"], folder="Plc1/VISUs")
    check("only that folder", "VIS_Root" not in listed, listed)
    text = await a.ok("read", "get_visualization", [
        "=== Plc1/VISUs/VIS_Page (visualization) hash=", "árvíztűrő ÜTVEFÚRÓGÉP", "x=20 y=20 width=160 height=60", "Frame reference: VIS_Part(iVal := GVL_Visu.nFrame)",
        'Input configuration.Tap.Variable = "GVL_Visu.bTap1"', "#FFFF0000 (Red)", "  #", "Position.Points[1].X = 460"], path="VIS_Page")
    print(text[:3000])
    one = await a.ok("one element", "get_visualization", ["x=480 y=230"], path="VIS_Page", element="Uj_elem")
    check("only one", "x=20 y=20" not in one)
    everything = await a.ok("includeAll", "get_visualization", ["_pstTextId"], path="VIS_Page", element="Uj_elem", includeAll=True)
    check("more than before", len(everything) > len(one))
    await a.refused("unknown element", "get_visualization", ["Uj_elem"], path="VIS_Page", element="nothing")
    await a.refused("not a visualization", "get_visualization", ["list_visualizations"], path="MAIN")
    await a.ok("types", "list_visu_element_types", ["RoundedRectangle", "Frame"])
    await a.ok("one type", "list_visu_element_types", ["Scaling type  ISOTROPIC | ANISOTROPIC"], type="Frame")
    await a.ok("builds with content", "compile_project", ['"succeeded"', '"errors": 0'])
    check("no dialog", not modal_windows(pid))

    print("unsaved:", paste_in_editor(pid, "VIS_Page"))
    await a.refused("unsaved edit", "get_visualization", ["unsaved edits", "save_project"], path="VIS_Page")
    await a.ok("unsaved edit in the list", "list_visualizations", ["9 elements, frames: VIS_Part, has unsaved edits"])
    await a.refused("no creating while it is unsaved", "create_visualization", ["Unsaved changes"], path="Plc1/VIS_New")
    await a.ok("save", "save_project", ["VIS_Page"])
    await a.ok("read after saving", "get_visualization", ["elements, used area"], path="VIS_Page")
    commit("edited in XAE")


async def change(a):
    await a.refused("rename of a framed one", "rename_object", ["shown in frames of Plc1/VISUs/VIS_Page"], path="VIS_Part", newName="VIS_Other")
    check("nothing changed", status() == "", status())
    await a.ok("rename", "rename_object", ["Renamed to Plc1/VISUs/VIS_Start"], path="VIS_Page", newName="VIS_Start")
    check("file renamed", (PLC / "VISUs/VIS_Start.TcVIS").exists() and not (PLC / "VISUs/VIS_Page.TcVIS").exists())
    await a.ok("read under the new name", "get_visualization", ["árvíztűrő", "VIS_Part(iVal := GVL_Visu.nFrame)"], path="VIS_Start")
    await a.ok("builds after the rename", "compile_project", ['"succeeded"', '"errors": 0'])
    commit("renamed")
    await a.ok("delete a variable list", "delete_object", ["Visualizations that mention it", "Plc1/VISUs/VIS_Start | GenElemInst_"], path="Plc1/GVLs/GVL_Visu")
    await a.ok("delete a framed one", "delete_object", ["Plc1/VISUs/VIS_Start | ", "(Frame)"], path="Plc1/VISUs/VIS_Part")
    await a.ok("delete an unused one", "delete_object", ["No other object mentions the name"], path="Plc1/VIS_Root")
    left = await a.ok("one is left", "list_visualizations", ["VIS_Start"])
    check("the others are gone", "VIS_Root" not in left and "Plc1/VISUs/VIS_Part" not in left and not (PLC / "VIS_Root.TcVIS").exists(), left)


async def main():
    if not FOLDER.is_dir() or any(FOLDER.iterdir()):
        sys.exit("The folder must exist and be empty.")
    subprocess.run(["git", "init", "-q", str(FOLDER)], check=True)
    (FOLDER / ".gitignore").write_text(".vs/\n*.suo\n")
    before = set(shells())
    async with Server(SERVER) as a:
        await a.ok("create_project", "create_project", directory=str(FOLDER), name="Smoke")
        names = sorted(set(re.findall(r"GVL_Visu\.(\w+)", (FIXTURES / "VIS_Page.TcVIS").read_text(encoding="utf-8-sig"))))
        kinds = {"b": "BOOL", "s": "STRING", "n": "INT", "d": "DWORD"}
        lines = "".join(f"\t{n} : {kinds[n[0]]};\n" for n in names)
        await a.ok("variables", "create_gvl", path="Plc1/GVLs/GVL_Visu", declaration=f"{{attribute 'qualified_only'}}\nVAR_GLOBAL\n{lines}END_VAR\n")
        commit("base")
        await create(a)
        pid = next(iter(set(shells()) - before))
        await a.ok("shutdown_xae", "shutdown_xae")
        await closed(pid)
    commit("closed")
    for name in ("VIS_Page", "VIS_Part"):
        fill(name)
    commit("content of the fixtures")
    before = set(shells())
    async with Server(SERVER) as a:
        await a.ok("open_project", "open_project", solutionPath=str(FOLDER / "Smoke" / "Smoke.sln"))
        pid = next(iter(set(shells()) - before))
        await read(a, pid)
        await change(a)
        await a.ok("shutdown_xae", "shutdown_xae")
        await closed(pid)
    commit("end")
    before = set(shells())
    async with Server(SERVER) as a:
        await a.ok("opens again", "open_project", solutionPath=str(FOLDER / "Smoke" / "Smoke.sln"))
        pid = next(iter(set(shells()) - before))
        await a.ok("same content", "list_visualizations", ["Plc1/VISUs/VIS_Start"])
        await a.ok("shutdown_xae", "shutdown_xae", save=False)
        await closed(pid)
    finish()


asyncio.run(main())
