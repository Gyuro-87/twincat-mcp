"""Live smoke test of milestones M16, M17, M23, M25, M29, M30 and M31 over real MCP stdio: create, list, read, rename and delete PLC visualizations,
add, change and delete their elements, change the page by buttons between three visualizations, and frames with parameters, also
on an interface with comments and with an alias of a structure, bar display and meters, and tables (M31).

Needs Windows, TwinCAT XAE, git, Python with `mcp` and `pywin32`. Another XAE may stay open; it is not touched.

    python dev/smoke/smoke_visu.py <twincat-mcp.exe> <empty folder>

Everything happens in a new project below the folder. Nothing is activated or downloaded.
The elements to read come from the test fixtures: their content replaces the empty files while the solution is closed.
A TargetVisualization is added directly over COM, because only a client makes the build compile a visualization.
"""
import asyncio
import pathlib
import re
import shutil
import subprocess
import sys
import tempfile
import time

import pythoncom
import win32com.client
from smoke_common import Server, add_client, check, finish, git, modal_windows, shells, start_with

SERVER, FOLDER = sys.argv[1], pathlib.Path(sys.argv[2]).resolve()
PLC = FOLDER / "Smoke" / "Smoke" / "Plc1"
FIXTURES = pathlib.Path(__file__).resolve().parents[2] / "tests" / "TwinCatMcp.Tests" / "Fixtures"


def commit(message):
    git(FOLDER, "add", "-A")
    git(FOLDER, "-c", "user.name=smoke", "-c", "user.email=smoke@localhost", "commit", "-q", "-m", message)


def status():
    """Changed files. XAE keeps its lock file *.~u as long as the project is open."""
    return "".join(line for line in git(FOLDER, "status", "--short").splitlines(True) if "~u" not in line)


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


async def create(a, pid):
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
    await a.ok("VIS_Edit", "create_visualization", ["VIS_Edit"], path="Plc1/VISUs/VIS_Edit")
    add_client(pid)
    await a.ok("save the client", "save_project")
    await a.ok("with a client and no start visualization", "create_visualization",
               ["VIS_Sub", "Note: a client of Plc1 has no start visualization", "double-click the client"], path="Plc1/VISUs/VIS_Sub")
    await a.ok("builds", "compile_project", ['"succeeded"', '"errors": 0', "No start visualization is configured", "A client has no start visualization", "Start visualization."])
    commit("visualizations")


async def read(a, pid):
    await a.ok("list with content", "list_visualizations", ["Plc1/VISUs/VIS_Page  600 x 340, 9 elements, frames: VIS_Part", "Plc1/VISUs/VIS_Part  0 x 0, 0 elements"])
    listed = await a.ok("list below a folder", "list_visualizations", ["VIS_Part"], folder="Plc1/VISUs")
    check("only that folder", "VIS_Root" not in listed, listed)
    text = await a.ok("read", "get_visualization", [
        "=== Plc1/VISUs/VIS_Page (visualization) hash=", "árvíztűrő ÜTVEFÚRÓGÉP", "x=20 y=20 width=160 height=60", "Frame reference: VIS_Part(iVal : INT (VAR_IN_OUT) := GVL_Visu.nFrame)",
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


ALL = ["Rectangle", "RoundedRectangle", "Ellipse", "Button", "TextField", "Lamp", "Frame", "Line"]
FILE = PLC / "VISUs/VIS_Edit.TcVIS"


def name_of(kind):
    return kind if kind == "Line" else f"el{kind}"


def hash_of(text):
    return re.search(r"hash=(\w+)", text)[1]


async def edit(a, pid):
    path = "VIS_Edit"
    text = await a.ok("start visualization is shown", "get_visualization", ["0 elements"], path=path)
    await a.ok("it is the start", "list_visualizations", ["Plc1/VISUs/VIS_Edit  0 x 0, 0 elements, start visualization"])
    stale = hash_of(text)
    elements = []
    for i, kind in enumerate(ALL):
        e = dict(type=kind, x=20 + 200 * (i % 4), y=20 + 120 * (i // 4), width=150, height=60, name=None if kind == "Line" else f"el{kind}")
        e["props"] = {"State variables.Invisible": "GVL_Visu.bInv1"}
        if kind != "Lamp":
            e["text"] = f"űrlap {kind}"
            e["props"]["Input configuration.Tap.Variable"] = "GVL_Visu.bTap1"
        if kind == "Frame":
            e["props"]["Frame reference"] = "VIS_Sub"
        elements.append(e)
    content = FILE.read_bytes()
    await a.ok("dry run", "add_visu_elements", ["Dry run", '(Rectangle "elRectangle") Position.X=20'], path=path, elements=elements, dryRun=True)
    check("dry run changes nothing", FILE.read_bytes() == content and status() == "", status())
    text = await a.ok("all types in one call", "add_visu_elements", ["Changed and saved Plc1/VISUs/VIS_Edit", *[f'({k} "{name_of(k)}")' for k in ALL]], path=path, elements=elements, expectedHash=stale)
    check("no dialog after adding", not modal_windows(pid))
    check("no trace of the trial import", not any("VIS_MCP_Trial" in f.read_text(encoding="utf-8-sig") for f in (PLC / "Plc1.plcproj", FILE)) and not (PLC / "VISUs/VIS_MCP_Trial.TcVIS").exists())
    listed = await a.ok("read them back", "get_visualization", ["8 elements, used area 770 x 200", 'Texts.Text = "űrlap Frame"', "Frame reference: VIS_Sub"], path=path)
    check("the hash is the one of the reply", hash_of(text) == hash_of(listed))
    await a.ok("builds with all types", "compile_project", ['"succeeded"', '"errors": 0'])
    commit("elements added")

    await a.refused("stale hash", "update_visu_elements", ["has changed since it was read", "Nothing was changed"], path=path, changes=[dict(element="elLamp", props={"Position.X": 1})], expectedHash=stale)
    await a.refused("unknown property", "update_visu_elements", ["no property", "Position.X"], path=path, changes=[dict(element="elLamp", props={"Position.Q": 1})])
    await a.refused("all or nothing", "update_visu_elements", ["Nothing was changed"], path=path,
                    changes=[dict(element="elLamp", props={"Position.X": 1}), dict(element="nothing", props={"Position.X": 1})])
    await a.refused("frame without the VAR_IN_OUT of its target", "add_visu_elements", ["The VAR_IN_OUT iVal", "needs a value"], path=path,
                    elements=[dict(type="Frame", x=0, y=0, width=9, height=9, props={"Frame reference": "VIS_Part"})])
    await a.refused("line with a name", "add_visu_elements", ["Leave the name out"], path=path, elements=[dict(type="Line", x=0, y=0, width=9, height=9, name="L1")])
    await a.refused("empty frame", "add_visu_elements", ["empty frame"], path=path, elements=[dict(type="Frame", x=0, y=0, width=9, height=9)])
    check("refusals change nothing", status() == "", status())

    changes = [dict(element=name_of(k), props={"Position.X": 30 + 200 * (i % 4), "State variables.Invisible": ""} if k != "Line" else {"Position.Points[1].X": 800, "Position.Points[1].Y": 150})
               for i, k in enumerate(ALL)]
    changes[0]["props"] |= {"Colors.Normal state.Fill color": "#FFCC00", "Colors.Normal state.Frame color": "Blue", "Appearance.Line width": 3, "Appearance.Line style": "PS_DASH",
                            "Text properties.Horizontal alignment": "LEFT", "Texts.Text": 'új "szöveg" <&>', "Color variables.Normal state.Fill color": "GVL_Visu.dwFill",
                            "Input configuration.Toggle.Variable": "GVL_Visu.bToggle1", "Font variables.Size": "GVL_Visu.nFrame"}
    changes[5]["props"]["Variable"] = "GVL_Visu.bLamp"
    changes[5]["props"]["Background.Image"] = "Element-Lamp-Lamp1-Red"
    await a.ok("every type changed", "update_visu_elements", ["Changed and saved", "Position.X: 20 -> 30", "Position.Points[1].X: ", "(none) -> \"GVL_Visu.dwFill\""], path=path, changes=changes)
    await a.ok("read the changes", "get_visualization", ['Texts.Text = "új "szöveg" <&>"', "#FF0000FF (Blue)", "Colors.Normal state.Fill color = #FFFFCC00"], path=path, element="elRectangle")
    await a.ok("only the line width of a line", "update_visu_elements", ["Changed and saved", "Appearance.Line width: 1 -> 6"], path=path, changes=[dict(element="Line", props={"Appearance.Line width": 6})])
    await a.ok("read the line width", "get_visualization", ["Appearance.Line width = 6"], path=path, element="Line")
    await a.ok("builds with the changes", "compile_project", ['"succeeded"', '"errors": 0'])
    commit("elements changed")
    before = FILE.read_bytes()
    await a.ok("same values again", "update_visu_elements", ["already had these values"], path=path, changes=changes)
    check("nothing written", FILE.read_bytes() == before and status() == "", status())

    for prop in ("Text variables.Text variable", "State variables.Invisible", "Color variables.Toggle color", "Color variables.Alarm state.Fill color", "Input configuration.Tap.Variable"):
        await a.ok(f"wrong variable in {prop}", "update_visu_elements", path=path, changes=[dict(element="elEllipse", props={prop: "MAIN.nNotThere"})])
        await a.ok("the compiler reports it", "compile_project", ['"failed"', "nNotThere"])
        await a.ok("removed", "update_visu_elements", path=path, changes=[dict(element="elEllipse", props={prop: ""})])
    await a.ok("builds again", "compile_project", ['"succeeded"', '"errors": 0'])

    await a.ok("delete two", "delete_visu_elements", ['- GenElemInst_', '(Line "Line")', '(Button "elButton")'], path=path, elements=["Line", "elButton"])
    await a.ok("six are left", "list_visualizations", ["6 elements, frames: VIS_Sub, start visualization"])
    await a.ok("one more on top", "add_visu_elements", ['+ GenElemInst_9 (Button "Button")'], path=path, elements=[dict(type="Button", x=400, y=300, width=100, height=40)])
    await a.ok("builds after deleting", "compile_project", ['"succeeded"', '"errors": 0'])
    commit("elements deleted")
    print("unsaved:", paste_in_editor(pid, "VIS_Edit"))
    for tool, args in (("update_visu_elements", dict(changes=[dict(element="elLamp", props={"Position.X": 1})])), ("delete_visu_elements", dict(elements=["elLamp"]))):
        await a.refused(f"{tool} with an unsaved editor", tool, ["unsaved edits"], path=path, **args)
    await a.ok("save the edit", "save_project", ["VIS_Edit"])
    await a.ok("change while the editor is open", "update_visu_elements", ["Changed and saved"], path=path, changes=[dict(element="elFrame", props={"Position.Y": 160})])
    check("no dialog at the end", not modal_windows(pid))
    commit("edited")


async def pages(a, pid):
    """Three visualizations with buttons between them (SPEC_0_6 7.3)."""
    await a.ok("variables for pages", "create_gvl", path="Plc1/GVLs/GVL_Pages", declaration="{attribute 'qualified_only'}\nVAR_GLOBAL\n\tsTarget : STRING := 'VIS_Nav1';\n\tnPage : INT;\nEND_VAR\n")
    for name in ("VIS_Nav1", "VIS_Nav2", "VIS_Nav3"):
        text = await a.ok(name, "create_visualization", [name], path=f"Plc1/VISUs/{name}")
        check(f"{name}: the start visualization is set, no note", "Note:" not in text, text)
    go = lambda target: [dict(type="ChangeShownVisualization", visualization=target)]
    await a.ok("buttons on VIS_Nav1", "add_visu_elements", ["Changed and saved Plc1/VISUs/VIS_Nav1", '(Button "btnTo2")', '(Button "btnTo3")'], path="VIS_Nav1", elements=[
        dict(type="Button", x=20, y=20, width=160, height=50, name="btnTo2", text="Page 2", actions=go("vis_nav2")),
        dict(type="Button", x=20, y=90, width=160, height=50, name="btnTo3", text="By name", actions=[dict(type="ChangeShownVisualization", visualizationExpression="GVL_Pages.sTarget")])])
    await a.ok("a button on VIS_Nav2", "add_visu_elements", ['(Button "btnTo1")'], path="VIS_Nav2", elements=[dict(type="Button", x=20, y=20, width=160, height=50, name="btnTo1", text="Page 1", actions=go("VIS_Nav1"))])
    await a.ok("a rectangle on VIS_Nav3", "add_visu_elements", ['(Rectangle "recHome")'], path="VIS_Nav3", elements=[dict(type="Rectangle", x=20, y=20, width=160, height=50, name="recHome", text="Home", actions=go("VIS_Nav1"))])
    await a.ok("its target changed", "update_visu_elements", ["Action OnMouseClick: change shown visualization to VIS_Nav1 -> change shown visualization to VIS_Nav2"],
               path="VIS_Nav3", changes=[dict(element="recHome", actions=go("VIS_Nav2"))])
    await a.ok("its action removed", "update_visu_elements", ["Action OnMouseClick: change shown visualization to VIS_Nav2 -> (none)"], path="VIS_Nav3", changes=[dict(element="recHome", actions=[])])
    await a.ok("and set again with a move", "update_visu_elements", ["Position.X: 20 -> 30", "(none) -> change shown visualization to VIS_Nav1"],
               path="VIS_Nav3", changes=[dict(element="recHome", props={"Position.X": 30}, actions=go("VIS_Nav1"))])
    commit("pages with buttons")

    await a.refused("unknown target", "add_visu_elements", ["no visualization 'VIS_Nowhere'"], path="VIS_Nav3", elements=[dict(type="Button", x=0, y=200, width=9, height=9, actions=go("VIS_Nowhere"))])
    await a.refused("target with parameters", "update_visu_elements", ["has parameters"], path="VIS_Nav3", changes=[dict(element="recHome", actions=go("VIS_Part"))])
    await a.refused("expression of another type", "update_visu_elements", ["has the type INT; a STRING is needed"], path="VIS_Nav3",
                    changes=[dict(element="recHome", actions=[dict(type="ChangeShownVisualization", visualizationExpression="GVL_Pages.nPage")])])
    await a.refused("expression that is not a variable", "update_visu_elements", ["must be a STRING variable"], path="VIS_Nav3",
                    changes=[dict(element="recHome", actions=[dict(type="ChangeShownVisualization", visualizationExpression="GVL_Pages.nothing")])])
    await a.refused("two actions", "update_visu_elements", ["Only one action"], path="VIS_Nav3", changes=[dict(element="recHome", actions=go("VIS_Nav1") + go("VIS_Nav2"))])
    await a.refused("another event", "update_visu_elements", ["only OnMouseClick"], path="VIS_Nav3",
                    changes=[dict(element="recHome", actions=[dict(type="ChangeShownVisualization", visualization="VIS_Nav1", event="OnMouseDown")])])
    await a.refused("another kind", "update_visu_elements", ["only ChangeShownVisualization"], path="VIS_Nav3", changes=[dict(element="recHome", actions=[dict(type="ExecuteST", visualization="VIS_Nav1")])])
    check("refusals change nothing", status() == "", status())

    text = await a.ok("actions are shown", "get_visualization", ["Action OnMouseClick: change shown visualization to VIS_Nav2", "Action OnMouseClick: change shown visualization to the name in GVL_Pages.sTarget"], path="VIS_Nav1")
    check("the exact name is written", "to vis_nav2" not in text, text)
    await a.ok("found as places", "find_references", ["VIS_Nav1 | GenElemInst_1 (Button \"btnTo2\") | Action OnMouseClick: change shown visualization, target | VIS_Nav2"], name="VIS_Nav2")
    await a.ok("pages build", "compile_project", ['"succeeded"', '"errors": 0'])
    check("no dialog after the pages", not modal_windows(pid))
    commit("pages built")

    await a.ok("dry run of a delete of a target", "delete_object", ["Dry run: the deletion would be refused", '(Button \"btnTo2\")'], path="VIS_Nav2", dryRun=True)
    await a.ok("dry run of a delete of a page that is no fixed target", "delete_object", ["Dry run, nothing was deleted. Plc1/VISUs/VIS_Nav3 can be deleted"], path="VIS_Nav3", dryRun=True)
    await a.refused("delete of a target", "delete_object", ["is the target of a change of page", "Plc1/VISUs/VIS_Nav1 | GenElemInst_1 (Button \"btnTo2\")", "Nothing was deleted"], path="VIS_Nav2")
    check("the refusal changes nothing", status() == "", status())
    dry = await a.ok("dry run of a rename of a target", "rename_object", ["Dry run", "Fixed targets of a change of page", "Plc1/VISUs/VIS_Nav1 | GenElemInst_1 (Button \"btnTo2\")",
                      "WARNING: these elements change the page to the name that a variable gives", "GVL_Pages.sTarget"],
                     path="VIS_Nav2", newName="VIS_NavTwo", dryRun=True)
    print(dry)
    text = await a.ok("rename of a target", "rename_object", ["Renamed to Plc1/VISUs/VIS_NavTwo", "btnTo3"], path="VIS_Nav2", newName="VIS_NavTwo")
    print(text)
    check("the warning comes first", text.startswith("WARNING: these elements change the page"), text[:300])
    await a.ok("the target follows", "get_visualization", ["change shown visualization to VIS_NavTwo"], path="VIS_Nav1", element="btnTo2")
    await a.ok("VIS_Nav3 keeps its target", "get_visualization", ["change shown visualization to VIS_Nav1"], path="VIS_Nav3", element="recHome")
    await a.ok("builds after the rename", "compile_project", ['"succeeded"', '"errors": 0'])
    check("no old target left", "VIS_Nav2\"" not in (PLC / "VISUs/VIS_Nav1.TcVIS").read_text(encoding="utf-8-sig"))
    commit("target renamed")


FACE = "VAR_INPUT\n    sTitle : STRING;\nEND_VAR\nVAR_IN_OUT\n    fbBox : FB_Box;\nEND_VAR\n"


async def frames(a, pid):
    """A visualization with an interface in three frames with different FB instances (SPEC_0_6 8.3)."""
    await a.ok("FB_Box", "create_pou", path="Plc1/POUs/FB_Box", type="function_block", declaration="FUNCTION_BLOCK FB_Box\nVAR_INPUT\n\tbOn : BOOL;\nEND_VAR\n", implementation="")
    await a.ok("variables for frames", "create_gvl", path="Plc1/GVLs/GVL_Par",
               declaration="{attribute 'qualified_only'}\nVAR_GLOBAL\n\tafbBox : ARRAY[1..3] OF FB_Box;\n\tsName : STRING(40);\n\tnIndex : INT := 1;\nEND_VAR\n")
    await a.ok("VIS_Face", "create_visualization", ["VIS_Face"], path="Plc1/VISUs/VIS_Face")
    await a.ok("VIS_Host", "create_visualization", ["VIS_Host"], path="Plc1/VISUs/VIS_Host")
    commit("before the interface")
    await a.ok("dry run of the interface", "set_visualization_interface", ["Dry run, nothing was changed", "sTitle : STRING;", "fbBox : FB_Box;"], path="VIS_Face", declaration=FACE, dryRun=True)
    check("the dry run changes nothing", status() == "", status())
    await a.refused("interface with a comment", "set_visualization_interface", ["not of the form"], path="VIS_Face", declaration="VAR_INPUT\n    sTitle : STRING; // title\nEND_VAR\n")
    await a.refused("interface with a VAR block", "set_visualization_interface", ["is not VAR_INPUT or VAR_IN_OUT"], path="VIS_Face", declaration="VAR\n    n : INT;\nEND_VAR\n")
    await a.ok("interface", "set_visualization_interface", ["Changed and saved Plc1/VISUs/VIS_Face"], path="VIS_Face", declaration=FACE)
    await a.ok("interface is read", "get_visualization", ["VAR_INPUT", "sTitle : STRING;", "VAR_IN_OUT", "fbBox : FB_Box;"], path="VIS_Face")
    commit("interface")

    frame = lambda n, y, parameters: dict(type="Frame", x=20, y=y, width=300, height=80, name=f"frm{n}", props={"Frame reference": "VIS_Face"}, parameters=parameters)
    await a.refused("VAR_IN_OUT with 0", "add_visu_elements", ["needs a variable", "Nothing was changed"], path="VIS_Host", elements=[frame(9, 0, {"fbBox": "0"})])
    await a.refused("VAR_IN_OUT missing", "add_visu_elements", ["needs a value"], path="VIS_Host", elements=[frame(9, 0, {"sTitle": "GVL_Par.sName"})])
    await a.refused("VAR_IN_OUT of another type", "add_visu_elements", ["has the type FB_Box", "INT"], path="VIS_Host", elements=[frame(9, 0, {"fbBox": "GVL_Par.nIndex"})])
    await a.refused("unknown parameter", "add_visu_elements", ["no parameter 'nOther'"], path="VIS_Host", elements=[frame(9, 0, {"fbBox": "GVL_Par.afbBox[1]", "nOther": "1"})])
    check("refusals change nothing", status() == "", status())
    text = await a.ok("three frames", "add_visu_elements", ["Changed and saved Plc1/VISUs/VIS_Host", '(Frame "frm1")', '(Frame "frm3")',
                      "Warning: sTitle of 'frm3' is not assigned", "WSTRING"], path="VIS_Host", elements=[
        frame(1, 20, {"fbBox": "GVL_Par.afbBox[1]", "sTitle": "GVL_Par.sName"}),
        frame(2, 120, {"fbBox": "GVL_Par.afbBox[2]", "sTitle": "'Tank \u0151'"}),
        frame(3, 220, {"fbBox": "GVL_Par.afbBox[3]"})])
    print(text)
    await a.ok("frames build", "compile_project", ['"succeeded"', '"errors": 0'])
    check("no dialog after the frames", not modal_windows(pid))
    commit("frames")

    await a.ok("a value changes", "update_visu_elements", ["Changed and saved"], path="VIS_Host",
               changes=[dict(element="frm1", props={"References.VIS_Face.fbBox": "GVL_Par.afbBox[GVL_Par.nIndex]"})])
    commit("value changed")
    await a.ok("values are shown", "get_visualization", ["fbBox : FB_Box (VAR_IN_OUT) := GVL_Par.afbBox[GVL_Par.nIndex]", "sTitle : STRING := 'Tank \u0151'", "sTitle : STRING := (not assigned)"], path="VIS_Host")
    await a.refused("a wrong value", "update_visu_elements", ["needs a variable"], path="VIS_Host", changes=[dict(element="frm2", props={"References.VIS_Face.fbBox": "GVL_Par.nIndex + 1"})])
    await a.refused("the interface of a framed one", "set_visualization_interface", ["is shown in the frames", "frm1"], path="VIS_Face", declaration=FACE.replace("sTitle", "sHead"))
    await a.ok("dry run of a delete of a framed one", "delete_object", ["Dry run: the deletion would be refused", "shown with parameters"], path="VIS_Face", dryRun=True)
    check("refusals change nothing", status() == "", status())
    await a.ok("value places are found", "find_references", ["Frame VIS_Face, parameter fbBox"], name="afbBox")
    text = await a.ok("rename in values: dry run", "rename_symbol", ["Dry run", "1 visualizations"], oldName="afbBox", newName="afbTank")
    count = int(re.search(r"(\d+) occurrences", text)[1])
    await a.ok("rename in values", "rename_symbol", ["Renamed and saved", f"{count} occurrences"], oldName="afbBox", newName="afbTank", dryRun=False, expectedCount=count)
    await a.ok("renamed in every frame", "get_visualization", ["GVL_Par.afbTank[GVL_Par.nIndex]", "GVL_Par.afbTank[2]", "GVL_Par.afbTank[3]"], path="VIS_Host")
    check("no old name in the file", "afbBox" not in (PLC / "VISUs/VIS_Host.TcVIS").read_text(encoding="utf-8-sig"))
    await a.ok("builds after the rename", "compile_project", ['"succeeded"', '"errors": 0'])
    check("no dialog after the rename", not modal_windows(pid))
    commit("frames changed")


TYPES = "VAR_INPUT\n    wName : WSTRING;\n    sLong : STRING(80);\n    nCount : DINT;\n    fLevel : LREAL;\n    tdStart : TIME_OF_DAY;\n    tRun : TIME;\n    stPos : ST_Pos;\nEND_VAR\n"


async def types(a, pid):
    """VAR_INPUT parameters of the types of probes I7 and I8 in one frame (SPEC_0_6 8.4)."""
    await a.ok("ST_Pos", "create_dut", path="Plc1/DUTs/ST_Pos", type="struct", declaration="TYPE ST_Pos :\nSTRUCT\n\tnX : INT;\n\tnY : INT;\nEND_STRUCT\nEND_TYPE\n")
    await a.ok("variables for types", "create_gvl", path="Plc1/GVLs/GVL_Types", declaration="{attribute 'qualified_only'}\nVAR_GLOBAL\n\twName : WSTRING;\n\tsLong : STRING(80);\n"
               "\tnCount : DINT;\n\tnBig : LINT;\n\tfLevel : LREAL;\n\ttdStart : TIME_OF_DAY;\n\ttRun : TIME;\n\tstPos : ST_Pos;\nEND_VAR\n")
    await a.ok("VIS_TypeFace", "create_visualization", ["VIS_TypeFace"], path="Plc1/VISUs/VIS_TypeFace")
    await a.ok("VIS_TypeHost", "create_visualization", ["VIS_TypeHost"], path="Plc1/VISUs/VIS_TypeHost")
    await a.refused("a parameter named like a type", "set_visualization_interface", ["is the name of a type"], path="VIS_TypeFace", declaration="VAR_INPUT\n    usint : USINT;\nEND_VAR\n")
    await a.ok("interface with the types", "set_visualization_interface", ["Changed and saved", "sLong : STRING(80);", "tdStart : TIME_OF_DAY;"], path="VIS_TypeFace", declaration=TYPES)
    commit("types: interface")
    frame = lambda **values: [dict(type="Frame", x=20, y=20, width=300, height=200, name="frmTypes", props={"Frame reference": "VIS_TypeFace"}, parameters=values)]
    good = dict(wName='"Tank \u0151"', sLong="GVL_Types.sLong", nCount="GVL_Types.nCount", fLevel="GVL_Types.fLevel", tdStart="GVL_Types.tdStart", tRun="T#5S", stPos="GVL_Types.stPos")
    await a.refused("STRING into WSTRING", "add_visu_elements", ["has the type WSTRING", "STRING(80)"], path="VIS_TypeHost", elements=frame(**{**good, "wName": "GVL_Types.sLong"}))
    await a.refused("single-quoted literal into WSTRING", "add_visu_elements", ["double quotes"], path="VIS_TypeHost", elements=frame(**{**good, "wName": "'Tank'"}))
    await a.refused("LINT into DINT", "add_visu_elements", ["more bits"], path="VIS_TypeHost", elements=frame(**{**good, "nCount": "GVL_Types.nBig"}))
    await a.refused("a number into a structure", "add_visu_elements", ["ST_Pos"], path="VIS_TypeHost", elements=frame(**{**good, "stPos": "GVL_Types.nCount"}))
    check("refusals change nothing", status() == "", status())
    text = await a.ok("frame with the types", "add_visu_elements", ['(Frame "frmTypes")'], path="VIS_TypeHost", elements=frame(**good))
    check("no ASCII note for a WSTRING", "WSTRING keeps them" not in text, text)
    await a.ok("types are shown", "get_visualization", ["tdStart : TIME_OF_DAY := GVL_Types.tdStart", "wName : WSTRING := \"Tank \u0151\"", "sLong : STRING(80) := GVL_Types.sLong"], path="VIS_TypeHost")
    check("long name in the node", '<v n="QualifiedName">"TIME_OF_DAY"</v>' in (PLC / "VISUs/VIS_TypeHost.TcVIS").read_text(encoding="utf-8-sig"))
    await a.ok("types build", "compile_project", ['"succeeded"', '"errors": 0'])
    check("no dialog after the types", not modal_windows(pid))
    commit("types: frame")


async def meters(a, pid):
    """Bar display, meter 180 and meter (SPEC_0_7 section 3): add, refusals, change, check, references, rename, build."""
    await a.ok("variables for the meters", "create_gvl", path="Plc1/GVLs/GVL_Meters",
               declaration="{attribute 'qualified_only'}\nVAR_GLOBAL\n\tfLevel : REAL;\n\tnSpeed : INT;\n\tfTemp : LREAL;\n\tfFlow : REAL;\nEND_VAR\n")
    await a.ok("VIS_Meters", "create_visualization", ["VIS_Meters"], path="Plc1/VISUs/VIS_Meters")
    commit("meters: page")
    area = "Colors.Color areas.Color areas.Areas[0]"
    bar = dict(type="BarDisplay", x=20, y=20, width=60, height=250, name="barLevel",
               props={"Value": "GVL_Meters.fLevel", "Scale.Scale end": 95, "Scale.Main scale": 20, "Colors.Color areas.Areas[0].Begin": 70,
                      "Colors.Color areas.Areas[0].End": 95, "Colors.Color areas.Areas[0].Color": "Green"})
    m180 = dict(type="Meter180", x=100, y=20, width=220, height=220, name="mtrSpeed",
                props={"Value": "GVL_Meters.nSpeed", "Scale.Scale end": 3000, "Scale.Main scale": 500, "Scale.Subscale": 100, f"{area}.Begin": 2500, f"{area}.End": 3000})
    m360 = dict(type="Meter", x=340, y=20, width=220, height=220, name="mtrTemp",
                props={"Value": "GVL_Meters.fTemp", "Scale.Scale end": 150, "Scale.Main scale": 25, "Arrow.Arrow start": 30, "Arrow.Arrow end": -300,
                       f"{area}.Begin": 120.5, f"{area}.End": 150, f"{area}.Color": "Yellow"})
    await a.refused("a meter without a value", "add_visu_elements", ["needs 'Value'"], path="VIS_Meters", elements=[{**m360, "props": {}}])
    await a.refused("a main step of 0", "add_visu_elements", ["more than 0"], path="VIS_Meters", elements=[{**bar, "props": {**bar["props"], "Scale.Main scale": 0}}])
    await a.refused("a tap on a meter", "add_visu_elements", ["no tap or toggle input"], path="VIS_Meters",
                    elements=[{**m180, "props": {**m180["props"], "Input configuration.Tap.Variable": "GVL_Meters.fFlow"}}])
    await a.refused("a label on a bar display", "add_visu_elements", ["no property 'Texts.Text'"], path="VIS_Meters", elements=[{**bar, "text": "Level"}])
    check("refusals of the meters change nothing", status() == "", status())
    await a.ok("three elements", "add_visu_elements", ['(BarDisplay "barLevel")', '(Meter180 "mtrSpeed")', '(Meter "mtrTemp")'], path="VIS_Meters", elements=[bar, m180, m360])
    commit("meters: added")
    await a.ok("meters are read", "get_visualization", ["BarDisplay  \"barLevel\"", "Value = \"GVL_Meters.fLevel\"", "Scale.Scale end = 95", "Colors.Color areas.Areas[0].Begin = 70",
               "Arrow.Arrow end = -300", f"{area}.Begin = 120.5", f"{area}.Color = #FFFFFF00 (Yellow)", "--- check", "3 found, 0 missing"], path="VIS_Meters", check=True)
    text = (PLC / "VISUs" / "VIS_Meters.TcVIS").read_text(encoding="utf-8-sig")
    check("no placeholder in the file", "&lt;value&gt;" not in text)
    await a.ok("a wrong value is reported", "update_visu_elements", ["Dry run", "missing", "GVL_Meters.nope"], path="VIS_Meters",
               changes=[dict(element="mtrTemp", props={"Value": "GVL_Meters.nope"})], dryRun=True)
    await a.refused("the value cannot be removed", "update_visu_elements", ["cannot be removed"], path="VIS_Meters", changes=[dict(element="mtrTemp", props={"Value": ""})])
    await a.ok("meters changed", "update_visu_elements", ["Changed and saved", "Scale.Scale end: 3000 -> 2500", "Value: \"GVL_Meters.fTemp\" -> \"GVL_Meters.fFlow\""], path="VIS_Meters",
               changes=[dict(element="mtrSpeed", props={"Scale.Scale end": 2500, f"{area}.End": 2500, f"{area}.Color": "Blue"}),
                        dict(element="mtrTemp", props={"Value": "GVL_Meters.fFlow"})])
    commit("meters: changed")
    await a.ok("value found", "find_references", ["VIS_Meters | ", "(BarDisplay \"barLevel\") | Value | GVL_Meters.fLevel"], name="fLevel")
    await a.ok("value of a meter found", "find_references", ["(Meter180 \"mtrSpeed\") | Value | GVL_Meters.nSpeed"], name="nSpeed")
    await a.ok("value renamed", "rename_symbol", ["Renamed and saved", "1 visualizations"], oldName="nSpeed", newName="nRpm", dryRun=False)
    await a.ok("renamed value is read", "get_visualization", ["Value = \"GVL_Meters.nRpm\""], path="VIS_Meters", element="mtrSpeed")
    commit("meters: renamed")
    await a.ok("meters build", "compile_project", ['"succeeded"', '"errors": 0'])
    check("no dialog after the meters", not modal_windows(pid))
    commit("meters: build")


TAB_FIELDS = "\tbOn : BOOL;\n\tnId : INT;\n\tnCount : DINT;\n\tnCode : UDINT;\n\twStatus : WORD;\n\tfValue : REAL;\n\tfTemp : LREAL;\n\tsName : STRING;\n\ttRun : TIME;\n\tnByte : BYTE;\n"


def struct(name, fields):
    return f"TYPE {name} :\nSTRUCT\n{fields}END_STRUCT\nEND_TYPE\n"


async def tables(a, pid):
    """Table (SPEC_0_7 section 4): add with a constant and with numbers as bounds, refusals, another data array, renames, build."""
    await a.ok("ST_Tab", "create_dut", path="Plc1/DUTs/ST_Tab", type="struct", declaration=struct("ST_Tab", TAB_FIELDS))
    await a.ok("ST_Small", "create_dut", path="Plc1/DUTs/ST_Small", type="struct", declaration=struct("ST_Small", "\tnNo : INT;\n\tsText : STRING;\n\tfLevel : REAL;\n"))
    await a.ok("ST_Wide", "create_dut", path="Plc1/DUTs/ST_Wide", type="struct", declaration=struct("ST_Wide", "\tsLong : STRING(80);\n"))
    await a.ok("ST_Many", "create_dut", path="Plc1/DUTs/ST_Many", type="struct", declaration=struct("ST_Many", TAB_FIELDS + "\tnMore : INT;\n"))
    await a.ok("constant in a list of its own", "create_gvl", path="Plc1/GVLs/GVL_TabSize", declaration="VAR_GLOBAL CONSTANT\n\tnLines : INT := 4;\nEND_VAR\n")
    await a.ok("arrays for the tables", "create_gvl", path="Plc1/GVLs/GVL_Tab",
               declaration="{attribute 'qualified_only'}\nVAR_GLOBAL CONSTANT\n\tnRows : INT := 6;\nEND_VAR\nVAR_GLOBAL\n\taRows : ARRAY[1..nRows] OF ST_Tab;\n"
               "\taSmall : ARRAY[1..GVL_TabSize.nLines] OF ST_Small;\n\taFive : ARRAY[0..4] OF ST_Small;\n\taWide : ARRAY[1..3] OF ST_Wide;\n\taMany : ARRAY[1..3] OF ST_Many;\nEND_VAR\n")
    await a.ok("VIS_Tables", "create_visualization", ["VIS_Tables"], path="Plc1/VISUs/VIS_Tables")
    commit("tables: declarations")
    rows = dict(type="Table", x=20, y=20, width=1000, height=300, props={"Data array": "GVL_Tab.aRows"})
    small = dict(type="Table", x=20, y=340, width=400, height=200, props={"Data array": "GVL_Tab.aSmall"})
    await a.refused("a table with a name of its own", "add_visu_elements", ["cannot have a name of its own"], path="VIS_Tables", elements=[{**rows, "name": "tblRows"}])
    await a.refused("a table without its array", "add_visu_elements", ["needs 'Data array'"], path="VIS_Tables", elements=[{**rows, "props": {}}])
    await a.refused("a field of another type", "add_visu_elements", ["ST_Wide.sLong has the type STRING(80)"], path="VIS_Tables",
                    elements=[{**rows, "props": {"Data array": "GVL_Tab.aWide"}}])
    await a.refused("eleven fields", "add_visu_elements", ["11 fields", "1 to 10 columns"], path="VIS_Tables", elements=[{**rows, "props": {"Data array": "GVL_Tab.aMany"}}])
    await a.refused("not an array", "add_visu_elements", ["Only ARRAY"], path="VIS_Tables", elements=[{**rows, "props": {"Data array": "GVL_Tab.nRows"}}])
    await a.refused("a tap on a table", "add_visu_elements", ["no tap or toggle input"], path="VIS_Tables",
                    elements=[{**rows, "props": {**rows["props"], "Input configuration.Tap.Variable": "GVL_Visu.bStart"}}])
    check("refusals of the tables change nothing", status() == "", status())
    text = await a.ok("two tables", "add_visu_elements", ['(Table "Table")'], path="VIS_Tables", elements=[rows, small])
    first, second = re.findall(r'\+ (GenElemInst_\d+) \(Table "Table"\)', text)
    commit("tables: added")
    await a.ok("tables are read", "get_visualization", ['Data array = "GVL_Tab.aRows"', 'Columns.Column[9].Variable = "GVL_Tab.aRows[INDEX].nByte"', "--- check", "0 missing"],
               path="VIS_Tables", check=True)
    await a.ok("tables build", "compile_project", ['"succeeded"', '"errors": 0'])
    check("no dialog after the tables", not modal_windows(pid))
    commit("tables: build")
    await a.refused("the name of two tables", "update_visu_elements", ["Several elements have the name 'Table'", first, second, "Use the uid"],
                    path="VIS_Tables", changes=[dict(element="Table", props={"Data array": "GVL_Tab.aFive"})])
    check("the refusal by name changes nothing", status() == "", status())
    await a.ok("one table by uid", "update_visu_elements", [f"~ {second} (Table \"Table\")"], path="VIS_Tables",
               changes=[dict(element=second, props={"Data array": "GVL_Tab.aFive"})])
    await a.ok("that table changed", "get_visualization", ['Data array = "GVL_Tab.aFive"'], path="VIS_Tables", element=second)
    await a.ok("the other table kept", "get_visualization", ['Data array = "GVL_Tab.aRows"'], path="VIS_Tables", element=first)
    commit("tables: one changed by uid")
    await a.ok("numbers as bounds", "add_visu_elements", ['(Table "Table")'], path="VIS_Tables",
               elements=[dict(type="Table", x=440, y=340, width=400, height=200, props={"Data array": "GVL_Tab.aFive"})])
    await a.ok("numbers as bounds build", "compile_project", ['"succeeded"', '"errors": 0'])
    commit("tables: numbers as bounds")
    await a.ok("other arrays", "update_visu_elements", ["Changed and saved"], path="VIS_Tables",
               changes=[dict(element=first, props={"Data array": "GVL_Tab.aSmall"}), dict(element=second, props={"Data array": "GVL_Tab.aRows"})])
    await a.ok("other arrays are read", "get_visualization", ['Columns.Column[9].Variable = "GVL_Tab.aRows[INDEX].nByte"'], path="VIS_Tables", element=second)
    await a.ok("the first has the other", "get_visualization", ['Data array = "GVL_Tab.aSmall"'], path="VIS_Tables", element=first)
    await a.ok("other arrays build", "compile_project", ['"succeeded"', '"errors": 0'])
    commit("tables: other arrays")
    await a.ok("the bound is found", "find_references", ["Data variable information.Bounds[0].Identifier | GVL_TabSize.nLines"], name="GVL_TabSize")
    await a.ok("list of the bound renamed", "rename_object", ["Renamed to Plc1/GVLs/GVL_TabLen"], path="Plc1/GVLs/GVL_TabSize", newName="GVL_TabLen")
    await a.ok("renamed list builds", "compile_project", ['"succeeded"', '"errors": 0'])
    commit("tables: list renamed")
    await a.ok("structure renamed", "rename_object", ["Renamed to Plc1/DUTs/ST_Little"], path="Plc1/DUTs/ST_Small", newName="ST_Little")
    await a.ok("renamed structure builds", "compile_project", ['"succeeded"', '"errors": 0'])
    commit("tables: structure renamed")
    await a.ok("constant renamed", "rename_symbol", ["Renamed and saved", "1 visualizations"], oldName="nLines", newName="nLen", dryRun=False)
    await a.ok("field renamed", "rename_symbol", ["Renamed and saved", "1 visualizations"], oldName="nNo", newName="nNumber", dryRun=False)
    await a.ok("renamed names build", "compile_project", ['"succeeded"', '"errors": 0'])
    text = (PLC / "VISUs" / "VIS_Tables.TcVIS").read_text(encoding="utf-8-sig")
    check("no old name in the tables", not re.search(r"\b(GVL_TabSize|ST_Small|nLines|nNo)\b", text))
    check("the renamed names are there", all(n in text for n in ("GVL_TabLen.nLen", "OF ST_Little", "[INDEX].nNumber")))
    check("no dialog after the renames", not modal_windows(pid))
    commit("tables: renamed")


async def change(a):
    await a.ok("dry run of a rename of a framed one", "rename_object", ["Dry run: the rename would be refused", "shown in frames of Plc1/VISUs/VIS_Page", "Dry run, nothing was changed"],
               path="VIS_Part", newName="VIS_Other", dryRun=True)
    await a.refused("rename of a framed one", "rename_object", ["shown in frames of Plc1/VISUs/VIS_Page"], path="VIS_Part", newName="VIS_Other")
    check("nothing changed", status() == "", status())
    await a.ok("rename", "rename_object", ["Renamed to Plc1/VISUs/VIS_Start"], path="VIS_Page", newName="VIS_Start")
    check("file renamed", (PLC / "VISUs/VIS_Start.TcVIS").exists() and not (PLC / "VISUs/VIS_Page.TcVIS").exists())
    await a.ok("read under the new name", "get_visualization", ["árvíztűrő", "VIS_Part(iVal : INT (VAR_IN_OUT) := GVL_Visu.nFrame)"], path="VIS_Start")
    await a.ok("builds after the rename", "compile_project", ['"succeeded"', '"errors": 0'])
    commit("renamed")
    await a.ok("delete a variable list", "delete_object", ["Places in visualizations with the name", "Plc1/VISUs/VIS_Start | GenElemInst_"], path="Plc1/GVLs/GVL_Visu")
    await a.refused("delete a framed one with parameters", "delete_object", ["shown with parameters in the frames", "Plc1/VISUs/VIS_Start | "], path="Plc1/VISUs/VIS_Part")
    framed = re.search(r"VIS_Start \| (\S+) \(Frame", await a.ok("frame of VIS_Part", "find_references", ["Frame reference"], name="VIS_Part"))[1]
    await a.ok("its frame deleted", "delete_visu_elements", ["Changed and saved"], path="VIS_Start", elements=[framed])
    await a.ok("then deleted", "delete_object", ["Deleted Plc1/VISUs/VIS_Part"], path="Plc1/VISUs/VIS_Part")
    await a.ok("delete an unused one", "delete_object", ["No other object mentions the name"], path="Plc1/VIS_Root")
    left = await a.ok("one is left", "list_visualizations", ["VIS_Start"])
    check("the others are gone", "VIS_Root" not in left and "Plc1/VISUs/VIS_Part" not in left and not (PLC / "VIS_Root.TcVIS").exists(), left)


COMMENTED = {"VAR_INPUT": "VAR_INPUT // the inputs", "    nA : INT;": "    nA : INT; // at the end", "    stP : A_Pos;": "    stP : A_Pos; (* x : INT; END_VAR *)",
             "VAR_IN_OUT": "VAR_IN_OUT (* by reference *)"}


def import_page(pid, name, text):
    """A changed page through the import of XAE, as the server replaces one (CreateChild 58); the old one is deleted before."""
    folder = pathlib.Path(tempfile.mkdtemp(prefix="smoke_import_"))
    (folder / f"{name}.TcVIS").write_bytes(text.encode("utf-8"))
    parent = retry(lambda: dte(pid).Solution.Projects.Item(1).Object.LookupTreeItem("TIPC^Plc1^Plc1 Project^VISUs"))
    try:
        parent.CreateChild("", 58, None, str(folder / f"{name}.TcVIS"))
    except pythoncom.com_error as e:
        print("import:", e)
    names = retry(lambda: [parent.Child(i).Name for i in range(1, parent.ChildCount + 1)])
    shutil.rmtree(folder, ignore_errors=True)
    return name in names


async def comments(a, pid):
    """An interface with comments written in XAE, an alias of a structure as a value, also by VAR_IN_OUT (SPEC_0_7 2.2 rules 1 and 3)."""
    await a.ok("A_Pos", "create_dut", path="Plc1/DUTs/A_Pos", type="alias", declaration="TYPE A_Pos : ST_Pos;\nEND_TYPE\n")
    await a.ok("variables for the comments", "create_gvl", path="Plc1/GVLs/GVL_Com", declaration="{attribute 'qualified_only'}\nVAR_GLOBAL\n\tnA : INT;\n\tstP : ST_Pos;\n\tstIo : ST_Pos;\nEND_VAR\n")
    await a.ok("VIS_ComFace", "create_visualization", ["VIS_ComFace"], path="Plc1/VISUs/VIS_ComFace")
    await a.ok("VIS_ComHost", "create_visualization", ["VIS_ComHost"], path="Plc1/VISUs/VIS_ComHost")
    await a.ok("plain interface", "set_visualization_interface", ["Changed and saved"], path="VIS_ComFace",
               declaration="VAR_INPUT\n    nA : INT;\n    stP : A_Pos;\nEND_VAR\nVAR_IN_OUT\n    stIo : A_Pos;\nEND_VAR\n")
    commit("comments: plain interface")
    text = (PLC / "VISUs" / "VIS_ComFace.TcVIS").read_text(encoding="utf-8-sig")
    for line, commented in COMMENTED.items():
        old = f'<v n="Text">"{line}"</v>'
        check(f"interface line {line.strip()}", text.count(old) == 1, line)
        text = text.replace(old, f'<v n="Text">"{commented}"</v>')
    await a.ok("delete the plain page", "delete_object", path="Plc1/VISUs/VIS_ComFace")
    check("page with comments imported", import_page(pid, "VIS_ComFace", text))
    await a.ok("save the import", "save_project")
    await a.ok("comments are kept", "get_visualization", ["VAR_INPUT // the inputs", "(* x : INT; END_VAR *)"], path="VIS_ComFace")
    commit("comments: interface with comments")
    frame = lambda **values: [dict(type="Frame", x=20, y=20, width=300, height=120, name="frmCom", props={"Frame reference": "VIS_ComFace"}, parameters=values)]
    await a.refused("a number into an alias of a structure", "add_visu_elements", ["A_Pos (an alias of ST_Pos)"], path="VIS_ComHost",
                    elements=frame(nA="GVL_Com.nA", stP="GVL_Com.nA", stIo="GVL_Com.stIo"))
    check("refusal changes nothing", status() == "", status())
    await a.ok("frame on the commented interface", "add_visu_elements", ['(Frame "frmCom")'], path="VIS_ComHost",
               elements=frame(nA="GVL_Com.nA", stP="GVL_Com.stP", stIo="GVL_Com.stIo"))
    await a.ok("frame is shown", "get_visualization", ["stIo : A_Pos (VAR_IN_OUT) := GVL_Com.stIo", "stP : A_Pos := GVL_Com.stP"], path="VIS_ComHost")
    await a.ok("comments and aliases build", "compile_project", ['"succeeded"', '"errors": 0'])
    check("no dialog after the comments", not modal_windows(pid))
    commit("comments: frame")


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
        pid = next(iter(set(shells()) - before))
        await create(a, pid)
        await a.ok("shutdown_xae", "shutdown_xae")
        await closed(pid)
    commit("closed")
    for name in ("VIS_Page", "VIS_Part"):
        fill(name)
    start_with(PLC, "VIS_Edit")
    commit("content of the fixtures")
    before = set(shells())
    async with Server(SERVER) as a:
        await a.ok("open_project", "open_project", solutionPath=str(FOLDER / "Smoke" / "Smoke.sln"))
        pid = next(iter(set(shells()) - before))
        await read(a, pid)
        await edit(a, pid)
        await pages(a, pid)
        await frames(a, pid)
        await types(a, pid)
        await comments(a, pid)
        await meters(a, pid)
        await tables(a, pid)
        await a.ok("shutdown_xae", "shutdown_xae")
        await closed(pid)
    commit("closed after editing")
    before = set(shells())
    async with Server(SERVER) as a:
        await a.ok("open_project", "open_project", solutionPath=str(FOLDER / "Smoke" / "Smoke.sln"))
        pid = next(iter(set(shells()) - before))
        check("no dialog with the edited elements", not modal_windows(pid))
        await a.ok("builds after reopening", "compile_project", ['"succeeded"', '"errors": 0'])
        await a.ok("pages after reopening", "get_visualization", ["change shown visualization to VIS_NavTwo"], path="VIS_Nav1", element="btnTo2")
        await a.ok("types after reopening", "get_visualization", ["tdStart : TIME_OF_DAY := GVL_Types.tdStart"], path="VIS_TypeHost")
        await a.ok("comments after reopening", "get_visualization", ["stIo : A_Pos (VAR_IN_OUT) := GVL_Com.stIo"], path="VIS_ComHost")
        await a.ok("meters after reopening", "get_visualization", ["Scale.Scale end = 95", "Value = \"GVL_Meters.fFlow\"", "Arrow.Arrow start = 30"], path="VIS_Meters")
        await a.ok("tables after reopening", "get_visualization", ['Columns.Column[9].Variable = "GVL_Tab.aRows[INDEX].nByte"', 'Data array = "GVL_Tab.aFive"'], path="VIS_Tables")
        await a.ok("frames after reopening", "get_visualization", ["GVL_Par.afbTank[GVL_Par.nIndex]", "sTitle : STRING := 'Tank \u0151'"], path="VIS_Host")
        commit("built after reopening")
        await change(a)
        await a.ok("shutdown_xae", "shutdown_xae")
        await closed(pid)
    commit("end")
    before = set(shells())
    async with Server(SERVER) as a:
        await a.ok("opens again", "open_project", solutionPath=str(FOLDER / "Smoke" / "Smoke.sln"))
        pid = next(iter(set(shells()) - before))
        await a.ok("same content", "list_visualizations", ["Plc1/VISUs/VIS_Start"])
        await a.ok("elements are there", "get_visualization", ["elFrame", "y=160 width=150 height=60"], path="VIS_Edit")
        check("no dialog after reopening", not modal_windows(pid))
    # The server ended without closing XAE; the next one still knows that a server started it (pilot 0.6.6).
    check("XAE still runs after the server ended", pid in shells())
    async with Server(SERVER) as a:
        await a.ok("a new server connects", "open_project", ['"startedByServer": true'], solutionPath=str(FOLDER / "Smoke" / "Smoke.sln"))
        check("the same XAE", set(shells()) >= {pid} and len(set(shells()) - before) == 1, shells())
        await a.ok("and closes it", "shutdown_xae", save=False)
        await closed(pid)
    check("XAE ended", pid not in shells())
    finish()


asyncio.run(main())
