"""Live smoke test of milestone M2 over real MCP stdio: create a project, create, change, rename and delete objects.

Needs Windows, TwinCAT XAE, git, Python with `mcp` and `pywin32`. Another XAE may stay open; it is not touched.

    python dev/smoke/smoke_write.py <twincat-mcp.exe> <empty folder>

Everything happens in a new project below the folder. Nothing is activated or downloaded.
"""
import asyncio
import ctypes
import pathlib
import re
import subprocess
import sys
import time
import uuid

import pythoncom
import win32com.client

from smoke_common import Server, check, finish, git, shells

SERVER, FOLDER = sys.argv[1], pathlib.Path(sys.argv[2]).resolve()
LOWER, UPPER = "// őrző űrlap árvíztűrő", "// ŐRZŐ ŰRLAP ÁRVÍZTŰRŐ °µ€"
PLC = FOLDER / "Smoke" / "Smoke" / "Plc1"
RPC_E_CALL_REJECTED = -2147418111


def dte():
    table, context = pythoncom.GetRunningObjectTable(), pythoncom.CreateBindCtx(0)
    for moniker in table:
        if moniker.GetDisplayName(context, None).startswith("!TcXaeShell.DTE."):
            found = win32com.client.Dispatch(table.GetObject(moniker).QueryInterface(pythoncom.IID_IDispatch))
            if found.Solution.FullName.lower().startswith(str(FOLDER).lower()):
                return found
    raise RuntimeError("the XAE of this test is not running")


def engineer_edits(path, text):
    """A busy XAE rejects calls from outside; the change can simply be repeated."""
    for attempt in range(60):
        try:
            return write_unsaved(path, text)
        except (pythoncom.com_error, OSError, AttributeError) as e:
            # a rejected call can also come back as a missing attribute, when the name of a method is looked up
            code = e.hresult if isinstance(e, pythoncom.com_error) else getattr(e, "winerror", RPC_E_CALL_REJECTED)
            if code != RPC_E_CALL_REJECTED or attempt == 59:
                raise
            time.sleep(0.5)


def write_unsaved(path, text):
    """An unsaved change made outside the server, like by the engineer. The interface has no IDispatch, hence ctypes."""
    item = dte().Solution.Projects.Item(1).Object.LookupTreeItem("TIPC^Plc1^Plc1 Project^" + path.replace("/", "^"))
    unknown = item._oleobj_.QueryInterface(pythoncom.IID_IUnknown)
    pointer = ctypes.c_void_p(int(re.search(r"with obj at (0x[0-9a-fA-F]+)", repr(unknown))[1], 16))
    iid = (ctypes.c_byte * 16).from_buffer_copy(uuid.UUID("{1E70BCEE-A064-4A22-A408-9EA73954AF16}").bytes_le)  # ITcPlcImplementation
    implementation = ctypes.c_void_p()

    def method(target, slot, *types):
        table = ctypes.cast(target, ctypes.POINTER(ctypes.POINTER(ctypes.c_void_p))).contents
        return ctypes.WINFUNCTYPE(ctypes.HRESULT, ctypes.c_void_p, *types)(table[slot])

    method(pointer, 0, ctypes.c_void_p, ctypes.c_void_p)(pointer, ctypes.addressof(iid), ctypes.addressof(implementation))
    allocate, free = ctypes.windll.oleaut32.SysAllocString, ctypes.windll.oleaut32.SysFreeString
    allocate.restype, allocate.argtypes, free.argtypes = ctypes.c_void_p, [ctypes.c_wchar_p], [ctypes.c_void_p]
    string = allocate(text.replace("\n", "\r\n"))
    method(implementation, 4, ctypes.c_void_p)(implementation, string)  # put_ImplementationText
    free(string)
    method(implementation, 2)(implementation)  # Release


def commit(message):
    git(FOLDER, "add", "-A")
    git(FOLDER, "-c", "user.name=smoke", "-c", "user.email=smoke@example.invalid", "commit", "-qm", message)


def changed():
    return sorted(line[3:].strip('"').rsplit("/", 1)[-1] for line in git(FOLDER, "status", "--short", "-uall").splitlines())


def hash_of(text):
    return re.search(r"hash=(\w+)", text)[1]


async def main():
    others = shells()
    if any(FOLDER.iterdir()):
        sys.exit("The folder must be empty.")

    async with Server(SERVER) as a:
        await a.refused("create_project outside git", "create_project", ["git work tree"], directory=str(FOLDER), name="Smoke")
        check("nothing was started", shells() == others)
        subprocess.run(["git", "init", "-q", str(FOLDER)], check=True)
        (FOLDER / ".gitignore").write_text(".vs/\n_Boot/\n_CompileInfo/\n_Libraries/\n*.~u\n*.bak\n*.tmc\n*.tmcRefac\n*.suo\n")
        print(await a.ok("create_project", "create_project", ['"name": "Plc1"', '"pinned": false'], directory=str(FOLDER), name="Smoke"))
        await a.refused("create_project again", "create_project", ["not empty"], directory=str(FOLDER), name="Smoke")
        commit("new project")
        print(await a.ok("browse", "browse_project", ["MAIN  [program]"]))

        # create
        await a.ok("create_folder", "create_folder", path="Plc1/POUs/Drives")
        await a.ok("create struct", "create_dut", [LOWER], path="Plc1/DUTs/ST_Data", type="struct",
                   declaration=f"{LOWER}\nTYPE ST_Data :\nSTRUCT\n\tnValue : INT; {UPPER}\nEND_STRUCT\nEND_TYPE\n")
        await a.ok("create enum", "create_dut", path="Plc1/DUTs/E_Mode", type="enum",
                   declaration="{attribute 'qualified_only'}\nTYPE E_Mode :\n(\n\tIdle := 0,\n\tRun := 1\n);\nEND_TYPE\n")
        await a.ok("create alias", "create_dut", ["T_Name : STRING(80)"], path="Plc1/DUTs/T_Name", type="alias", baseType="STRING(80)")
        print(await a.ok("create union, skeleton", "create_dut", ["UNION"], path="Plc1/DUTs/U_Raw", type="union"))
        await a.ok("create_gvl", "create_gvl", path="Plc1/GVLs/GVL_Io",
                   declaration="{attribute 'qualified_only'}\nVAR_GLOBAL\n\tstData : ST_Data;\n\tsName : T_Name;\nEND_VAR\n")
        print(await a.ok("create interface", "create_pou", ["INTERFACE I_Drive"], path="Plc1/POUs/Drives/I_Drive", type="interface"))
        print(await a.ok("interface method", "create_method", ["Start : BOOL"], path="Plc1/POUs/Drives/I_Drive/Start", returnType="BOOL"))
        print(await a.ok("interface property", "create_property", path="Plc1/POUs/Drives/I_Drive/Speed", type="INT", set=True))
        await a.ok("create function", "create_pou", ["FUNCTION F_Add : INT"], path="Plc1/POUs/F_Add", type="function",
                   declaration="FUNCTION F_Add : INT\nVAR_INPUT\n\ta : INT;\n\tb : INT;\nEND_VAR\n", implementation="F_Add := a + b;\n")
        await a.ok("create function block", "create_pou", path="Plc1/POUs/Drives/FB_Drive", type="function_block",
                   declaration="FUNCTION_BLOCK FB_Drive IMPLEMENTS I_Drive\nVAR\n\tnSpeed : INT;\n\teMode : E_Mode;\nEND_VAR\n",
                   implementation=f"{UPPER}\nnSpeed := F_Add(nSpeed, 1);\n")
        print(await a.ok("create_method", "create_method", ["METHOD PUBLIC Start : BOOL"], path="FB_Drive/Start", returnType="BOOL",
                         implementation="eMode := E_Mode.Run;\nStart := TRUE;\n"))
        print(await a.ok("create_property", "create_property", path="Plc1/POUs/Drives/FB_Drive/Speed", type="INT",
                         getImplementation="Speed := nSpeed;\n", setImplementation="nSpeed := Speed;\n"))
        await a.ok("create_action", "create_action", path="Plc1/POUs/Drives/FB_Drive/Clear", implementation="nSpeed := 0;\n")
        await a.ok("set MAIN", "set_pou_code", path="MAIN", declaration="PROGRAM MAIN\nVAR\n\tfbDrive : FB_Drive;\nEND_VAR\n",
                   implementation="fbDrive();\nfbDrive.Start();\nfbDrive.Speed := fbDrive.Speed + 1;\nfbDrive.Clear();\nGVL_Io.stData.nValue := fbDrive.Speed;\n")
        await a.ok("builds clean", "compile_project", ['"succeeded"'])
        text = (PLC / "DUTs" / "ST_Data.TcDUT").read_bytes().decode("utf-8-sig")
        check("text on disk, CRLF kept", LOWER in text and UPPER in text and "\r\n" in text and "\r\r" not in text)
        # The first build of a new project adds the .tmc file and the task assignment to the project files.
        print(await a.ok("save after the first build", "save_project", []))
        commit("objects")

        # refused creations
        await a.refused("existing object", "create_gvl", ["already exists"], path="Plc1/GVLs/GVL_Io")
        await a.refused("missing parent", "create_gvl", ["not found"], path="Plc1/Nowhere/GVL_X")
        await a.refused("wrong name in declaration", "create_pou", ["must", "FB_X"], path="Plc1/POUs/FB_X", type="function_block", declaration="PROGRAM FB_X\n")
        await a.refused("method on a folder", "create_method", ["parent must be"], path="Plc1/POUs/Reset")
        await a.refused("invalid identifier", "create_folder", ["identifier"], path="Plc1/POUs/új mappa")
        check("refusals change nothing", changed() == [], changed())

        # change text
        code = await a.ok("read FB_Drive", "get_pou_code", path="FB_Drive")
        edit = [{"oldText": "F_Add(nSpeed, 1)", "newText": "F_Add(nSpeed, 2)"}, {"oldText": "\tnSpeed : INT;", "newText": f"\tnSpeed : INT; {LOWER}"}]
        print(await a.ok("replace_in_pou dry run", "replace_in_pou", ["Dry run", "+nSpeed := F_Add(nSpeed, 2);"], path="FB_Drive", edits=edit, dryRun=True))
        check("dry run changes nothing", changed() == [], changed())
        await a.ok("replace_in_pou", "replace_in_pou", ["declaration, implementation"], path="FB_Drive", edits=edit, expectedHash=hash_of(code))
        check("only this file has changed", changed() == ["FB_Drive.TcPOU"], changed())
        diff = git(FOLDER, "diff", "-U0")
        check("diff contains only the edits", LOWER in diff and len([x for x in diff.splitlines() if re.match(r"[-+][^-+]", x) and "LineId" not in x]) == 4, diff)
        await a.ok("edit a GVL without editor", "replace_in_pou", ["Changed and saved"], path="GVL_Io", edits=[{"oldText": "T_Name;", "newText": "T_Name; // x"}])
        await a.ok("edit a struct", "replace_in_pou", ["Changed and saved"], path="ST_Data", edits=[{"oldText": "nValue : INT;", "newText": "nValue : INT; // y"}])
        await a.ok("edit an interface method", "set_pou_code", ["Changed and saved"], path="I_Drive/Start", declaration="METHOD Start : BOOL\n")
        check("all on disk", changed() == ["FB_Drive.TcPOU", "GVL_Io.TcGVL", "I_Drive.TcIO", "ST_Data.TcDUT"], changed())
        await a.refused("stale hash", "replace_in_pou", ["has changed since", "F_Add(nSpeed, 2)"], path="FB_Drive", expectedHash=hash_of(code),
                        edits=[{"oldText": "2", "newText": "3"}])
        await a.refused("text not found", "replace_in_pou", ["different whitespace"], path="FB_Drive", edits=[{"oldText": "nSpeed:=F_Add", "newText": ""}])
        await a.ok("member text", "set_pou_code", path="FB_Drive/Speed/Get", implementation="Speed := nSpeed * 1;\n")
        await a.ok("same text again", "set_pou_code", ["nothing was changed"], path="FB_Drive/Speed/Get", implementation="Speed := nSpeed * 1;\n")
        await a.ok("empty string clears", "set_pou_code", path="FB_Drive/Clear", implementation="")
        await a.ok("omitted is unchanged", "get_pou_code", ["--- implementation (empty)"], path="FB_Drive/Clear")
        await a.refused("declaration of an action", "set_pou_code", ["no declaration"], path="FB_Drive/Clear", declaration="x")
        await a.refused("empty declaration of a block", "set_pou_code", ["must start with"], path="FB_Drive", declaration="")
        commit("edits")

        # the engineer has unsaved work elsewhere
        engineer_edits("POUs/F_Add", "F_Add := a + b; // engineer\n")
        await a.ok("text change with other unsaved work", "set_pou_code", path="FB_Drive/Clear", implementation="nSpeed := 0;\n")
        check("unrelated work is not saved", changed() == ["FB_Drive.TcPOU"], changed())
        await a.refused("structure change with unsaved work", "create_folder", ["F_Add.TcPOU", "Nothing was changed"], path="Plc1/POUs/Later")
        await a.ok("same object: text of the engineer is visible", "get_pou_code", ["// engineer"], path="F_Add")
        await a.ok("change an object with unsaved work", "replace_in_pou", path="F_Add", edits=[{"oldText": "// engineer", "newText": "// both"}])
        check("saved together", "F_Add.TcPOU" in changed() and "// both" in (PLC / "POUs" / "F_Add.TcPOU").read_text("utf-8-sig"), changed())
        await a.ok("save_project", "save_project", ["Nothing was marked unsaved; the TwinCAT projects were saved anyway."])
        commit("engineer")

        # whole POU
        pump = dict(path="Plc1/POUs/FB_Pump", type="function_block", declaration="FUNCTION_BLOCK FB_Pump\nVAR\n\tfLevel : LREAL;\nEND_VAR\n",
                    implementation="Fill();\n",
                    members=[dict(kind="method", name="Reset", declaration="METHOD PUBLIC Reset : BOOL\n", implementation="fLevel := 0;\n"),
                             dict(kind="property", name="Level", declaration="PROPERTY PUBLIC Level : LREAL\n", getImplementation="Level := fLevel;\n",
                                  setImplementation="fLevel := Level;\n"),
                             dict(kind="action", name="Fill", implementation="fLevel := fLevel + 1;\n")])
        print(await a.ok("whole POU dry run", "create_or_replace_pou", ["create method Reset"], dryRun=True, **pump))
        check("dry run creates nothing", changed() == [], changed())
        await a.ok("create whole POU", "create_or_replace_pou", ["Done and saved"], **pump)
        print(await a.ok("read it back", "get_pou_code", ["METHOD PUBLIC Reset : BOOL", "Level := fLevel;", "fLevel := Level;"], path="FB_Pump", includeChildren=True))
        commit("pump")
        pump["members"] = [dict(kind="method", name="Reset", declaration="METHOD PUBLIC Reset : BOOL\n", implementation="fLevel := 1;\n")]
        await a.ok("replace whole POU", "create_or_replace_pou", ["replace method Reset", "unchanged: "], **pump)
        check("only this file has changed", changed() == ["FB_Pump.TcPOU"], changed())
        commit("pump 2")
        pump["members"] = [dict(kind="method", name="Reset", declaration="METHOD PUBLIC Reset : BOOL\n", implementation="fLevel := 2;\n"),
                           dict(kind="method", name="END_IF", declaration="METHOD PUBLIC END_IF : BOOL\n")]
        failed, text = await a.call("create_or_replace_pou", **pump)
        print("    keyword as member name:", failed, text[:300])
        if failed:
            lines = [x for x in git(FOLDER, "diff", "-U0").splitlines() if re.match(r"[-+][^-+]", x) and "LineId" not in x]
            check("failed POU change is rolled back", lines == [] and set(changed()) <= {"FB_Pump.TcPOU"}, lines or changed())
        else:
            git(FOLDER, "status")
            await a.ok("remove it again", "delete_object", path="Plc1/POUs/FB_Pump/END_IF")

        # rename and delete
        commit("before rename")
        print(await a.ok("rename_object", "rename_object", ["Plc1/POUs/MAIN"], path="FB_Drive", newName="FB_Axis"))
        check("file and project entry", (PLC / "POUs" / "Drives" / "FB_Axis.TcPOU").exists() and "FB_Axis.TcPOU" in (PLC / "Plc1.plcproj").read_text("utf-8-sig")
              and "FB_Drive" not in (PLC / "Plc1.plcproj").read_text("utf-8-sig"), changed())
        await a.ok("use was renamed", "get_pou_code", ["fbDrive : FB_Axis;"], path="MAIN")
        print(await a.ok("rename a method", "rename_object", path="FB_Pump/Reset", newName="Restart"))
        print(await a.ok("rename a folder", "rename_object", path="Plc1/POUs/Drives", newName="Motion"))
        check("folder on disk", (PLC / "POUs" / "Motion" / "FB_Axis.TcPOU").exists(), changed())
        await a.refused("rename to an existing name", "rename_object", ["already exists"], path="FB_Pump", newName="F_Add")
        await a.refused("delete a folder with objects", "delete_object", ["not empty"], path="Plc1/POUs/Motion")
        await a.refused("delete the task", "delete_object", ["cannot be deleted"], path="Plc1/PlcTask")
        await a.refused("delete the PLC project", "delete_object", ["cannot be deleted"], path="Plc1")
        print(await a.ok("delete_object names the uses", "delete_object", ["GVL_Io"], path="Plc1/DUTs/T_Name"))
        check("file and project entry are gone", not (PLC / "DUTs" / "T_Name.TcDUT").exists() and "T_Name" not in (PLC / "Plc1.plcproj").read_text("utf-8-sig"))
        await a.ok("repair the use", "replace_in_pou", path="GVL_Io", edits=[{"oldText": "T_Name", "newText": "STRING(80)"}])
        await a.ok("delete a method", "delete_object", path="Plc1/POUs/FB_Pump/Restart")
        await a.ok("delete an unused union", "delete_object", ["No other object"], path="U_Raw")
        await a.ok("builds clean after all changes", "compile_project", ['"succeeded"'])
        versions = git(FOLDER, "diff", "HEAD", "--", "*.tsproj")
        check("TwinCAT version is unchanged", "TcVersion" not in versions, versions)
        before = await a.ok("read everything", "get_all_pou_code", ["=== end,"])
        await a.ok("shutdown_xae without unsaved work", "shutdown_xae")
        for _ in range(60):
            if shells() == others:
                break
            await asyncio.sleep(0.5)

        await a.ok("reopen from disk", "open_project", solutionPath=str(FOLDER / "Smoke" / "Smoke.sln"))
        after = await a.ok("read everything again", "get_all_pou_code", ["=== end,"])
        check("disk and XAE agree", before == after)
        engineer_edits("POUs/F_Add", "F_Add := a;\n")
        await a.ok("a build saves the work of the engineer and says so", "compile_project", ['"succeeded"', '"saved": [', "F_Add.TcPOU"])
        check("saved on disk", "F_Add := a;" in (PLC / "POUs" / "F_Add.TcPOU").read_text("utf-8-sig"))
        engineer_edits("POUs/F_Add", "F_Add := 0;\n")
        await a.refused("shutdown with unsaved work", "shutdown_xae", ["Unsaved changes"])
        await a.ok("shutdown discards on request", "shutdown_xae", save=False)
    for _ in range(60):
        if shells() == others:
            break
        await asyncio.sleep(0.5)
    check("only the XAE of this test has ended", shells() == others, shells())
    finish()


asyncio.run(main())
