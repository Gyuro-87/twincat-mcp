"""Live test of milestone M19 over real MCP stdio: the old content of a visualization survives a replacement that fails.

Two faults, made with a test build of the server (the released exe has no switch for them, see VisuFaults.cs):
1. XAE does not take the real import after a good trial import: the old content must come back.
2. The XAE that the server has started is ended by its process id between the delete and the import. The project cannot be
   opened then, and an XAE in which it was opened by hand is refused without making that XAE crash.

    dotnet publish src/TwinCatMcp -c Release --self-contained -p:PublishSingleFile=true -p:VisuFaults=true --artifacts-path <temp> -o <folder>
    python dev/smoke/smoke_restore.py <twincat-mcp.exe> <test build exe> <empty folder>

Everything happens in a new project below the folder. Nothing is activated or downloaded. The backups of this test are
deleted at the end, if every check has passed.
"""
import asyncio
import os
import pathlib
import re
import subprocess
import sys

import pythoncom
import win32com.client
from smoke_common import Server, add_client, check, failures, finish, git, modal_windows, shells, start_with

SERVER, FAULTS, FOLDER = sys.argv[1], sys.argv[2], pathlib.Path(sys.argv[3]).resolve()
HOME = FOLDER / "Próba őr"
SOLUTION = HOME / "Smoke" / "Smoke.sln"
PROJECT = HOME / "Smoke" / "Smoke" / "Smoke.tsproj"
PLC = PROJECT.parent / "Plc1"
FILE = PLC / "VISUs" / "VIS_Page.TcVIS"
BACKUPS = pathlib.Path(os.environ["LOCALAPPDATA"]) / "twincat-mcp" / "backup"
CHANGE = dict(path="VIS_Page", changes=[dict(element="elRect", props={"Position.X": 77})])


def commit(message):
    git(FOLDER, "add", "-A")
    git(FOLDER, "-c", "user.name=smoke", "-c", "user.email=smoke@localhost", "commit", "-q", "-m", message)


def status():
    return "".join(line for line in git(FOLDER, "status", "--short").splitlines(True) if "~u" not in line)


def committed():
    return subprocess.run(["git", "-C", str(FOLDER), "show", f"HEAD:{FILE.relative_to(FOLDER).as_posix()}"], capture_output=True, check=True).stdout


def backups():
    return set(BACKUPS.glob("*.TcVIS")) if BACKUPS.is_dir() else set()


def kept(before, reply):
    """The one new backup: named in the reply, with the bytes of the commit."""
    new = backups() - before
    check("exactly one backup", len(new) == 1, new)
    file = new.pop()
    check("the reply names it", str(file) in reply, reply)
    check("backup = committed file, byte for byte", file.read_bytes() == committed(), f"{file} {file.stat().st_size} bytes")
    note = file.with_suffix(".txt").read_text(encoding="utf-8")
    check("its note has the full paths", all(str(p) in note for p in (SOLUTION, PLC / "Plc1.plcproj", FILE)) and "Plc1/VISUs/VIS_Page" in note, note)
    return file


async def closed(pid):
    for _ in range(60):
        if pid not in shells():
            return True
        await asyncio.sleep(0.5)
    return False


async def opened(a, name):
    before = set(shells())
    await a.ok(name, "open_project", solutionPath=str(SOLUTION))
    pid = next(iter(set(shells()) - before))
    check(f"{name}: no dialog", not modal_windows(pid))
    return pid


async def healthy(a, pid, name, x=20):
    await a.ok(f"{name}: readable", "get_visualization", ["2 elements", f"x={x} y=20"], path="VIS_Page")
    await a.ok(f"{name}: builds", "compile_project", ['"succeeded"', '"errors": 0'])
    check(f"{name}: still no dialog", not modal_windows(pid))


async def shutdown(a, pid):
    await a.ok("shutdown_xae", "shutdown_xae")
    check("XAE ended", await closed(pid))


async def fixture():
    before = set(shells())
    async with Server(SERVER) as a:
        await a.ok("create_project", "create_project", directory=str(HOME), name="Smoke")
        pid = next(iter(set(shells()) - before))
        global EXECUTABLE
        EXECUTABLE = subprocess.run(["powershell", "-NoProfile", "-Command", f"(Get-Process -Id {pid}).Path"], capture_output=True, text=True).stdout.strip()
        await a.ok("GVL", "create_gvl", path="Plc1/GVLs/GVL_Any", declaration="VAR_GLOBAL\n\tnAny : INT;\nEND_VAR\n")
        await a.ok("data type", "create_dut", path="Plc1/DUTs/ST_Any", type="struct")
        await a.ok("interface", "create_pou", path="Plc1/POUs/I_Any", type="interface")
        await a.ok("visualization", "create_visualization", path="Plc1/VISUs/VIS_Page")
        await a.ok("elements", "add_visu_elements", ["Changed and saved"], path="VIS_Page", elements=[
            dict(type="Rectangle", x=20, y=20, width=100, height=50, name="elRect", text="árvíztűrő"), dict(type="Line", x=20, y=100, width=100, height=0)])
        check("a normal change leaves no backup", backups() == start, backups() - start)
        add_client(pid)
        await a.ok("save the client", "save_project")
        await shutdown(a, pid)
    start_with(PLC, "VIS_Page")
    async with Server(SERVER) as a:
        pid = await opened(a, "open")
        await healthy(a, pid, "fixture")
        await a.ok("save what the first build has added", "save_project")
        await healthy(a, pid, "fixture again")
        await shutdown(a, pid)
    async with Server(SERVER) as a:  # XAE adds TmcPath to the .tsproj with the first save after reopening, whatever was changed
        pid = await opened(a, "open once more")
        await a.ok("save what reopening has added", "save_project")
        await shutdown(a, pid)
    commit("fixture")


async def refused_import():
    print("\n----- 1: XAE does not take the real import", flush=True)
    before = backups()
    async with Server(FAULTS, env={"TWINCAT_MCP_VISU_FAULT": "import"}) as a:
        pid = await opened(a, "open")
        reply = await a.refused("the change fails", "update_visu_elements", ["did not load the new content", "The old content is back"], **CHANGE)
        print(reply)
        backup = kept(before, reply)
        check("the project file has the committed bytes again", FILE.read_bytes() == committed())
        check("git status is clean", status() == "", status())
        text = await a.ok("next change tool", "save_project")
        check("it reports the backup", str(backup) in text, text)
        text = await a.ok("the one after it", "save_project")
        check("only once", str(backup) not in text, text)
        await healthy(a, pid, "after the restore")
        check("the backup is still there", backup.exists())
        await shutdown(a, pid)
    check("git status is clean after closing", status() == "", status())
    async with Server(SERVER) as a:
        pid = await opened(a, "open with the released server")
        await healthy(a, pid, "after reopening")
        await shutdown(a, pid)
    return backup


async def ended_between():
    print("\n----- 2: XAE is ended between delete and import", flush=True)
    commit("before the second fault")
    before, marker = backups(), FOLDER.parent / f"{FOLDER.name}.marker"
    async with Server(FAULTS, env={"TWINCAT_MCP_VISU_FAULT": f"pause:{marker}"}) as a:
        pid = await opened(a, "open")
        call = asyncio.create_task(a.refused("the change fails", "update_visu_elements", ["outcome is unknown"], **CHANGE))
        for _ in range(600):
            if marker.exists() or call.done():
                break
            await asyncio.sleep(0.1)
        check("the delete was reached", marker.exists() and not call.done())
        print("file of the visualization after the delete:", "there" if FILE.exists() else "gone", flush=True)
        subprocess.run(["taskkill", "/F", "/PID", str(pid)], capture_output=True)
        check("XAE ended by process id", await closed(pid))
        marker.unlink()
        reply = await call
        print(reply)
        backup = kept(before, reply)
        print("left on the disk:", git(FOLDER, "status", "--short") or "no difference", flush=True)
        check("nothing was started again", set(shells()) == others)
    return backup


def dte(pid):
    table, context = pythoncom.GetRunningObjectTable(), pythoncom.CreateBindCtx(0)
    for moniker in table:
        name = moniker.GetDisplayName(context, None)
        if name.startswith("!TcXaeShell") and name.endswith(f":{pid}"):
            return win32com.client.Dispatch(table.GetObject(moniker).QueryInterface(pythoncom.IID_IDispatch))
    return None


async def by_hand(path):
    """XAE with the solution, started like by a user. Nothing here reads its tree."""
    before = set(shells())
    subprocess.Popen([EXECUTABLE, str(path)])
    for _ in range(120):
        await asyncio.sleep(1)
        pid = next(iter(set(shells()) - before), None)
        try:
            if pid and (xae := dte(pid)) and xae.Solution.IsOpen and xae.Solution.Projects.Count > 0:
                await asyncio.sleep(5)  # the PLC project loads after that
                return pid
        except (pythoncom.com_error, AttributeError):
            pass  # busy
    raise RuntimeError("XAE did not open the solution")


async def end_by_hand(pid):
    """Ends the XAE of by_hand by its process id. Closing a project with a missing file can show "Closing project failed!",
    which waits for a person (PROBES, M19)."""
    subprocess.run(["taskkill", "/F", "/PID", str(pid)], capture_output=True)
    check("XAE ended without saving", await closed(pid))


async def after_the_end(backup):
    """XAE crashes when it reads the tree of a project with a missing file, so the server must not touch it."""
    copy = f"Copy-Item -LiteralPath '{backup}' -Destination '{FILE}'"
    left = status()
    async with Server(SERVER) as a:
        for path in (SOLUTION, PROJECT):
            for tool in ("open_project", "launch_xae"):
                text = await a.refused(f"{tool} {path.suffix} without the file", tool, [f"{FILE} is missing", copy], solutionPath=str(path))
                check("nothing about closing XAE", "without saving" not in text)
        print(text)
        check("no XAE was started", set(shells()) == others)
    for path in (SOLUTION, PROJECT):
        pid = await by_hand(path)
        calls = [("open_project", dict(solutionPath=str(path))), ("launch_xae", dict(solutionPath=str(path)))]
        if not others:  # with another XAE the automatic connection is ambiguous
            calls += [("launch_xae", {}), ("list_visualizations", {}), ("save_project", {}), ("compile_project", {})]
        for tool, args in calls:
            async with Server(SERVER) as a:  # each one connects for the first time
                text = await a.refused(f"{path.suffix} opened by hand: {tool} {'' if args else 'automatic'}", tool, [f"{FILE} is missing", copy, "close XAE without saving"], **args)
                await a.ok("status is answered", "get_xae_status", ['"connected": false'])
        print(text)
        await asyncio.sleep(5)
        check("that XAE still runs", pid in shells() and dte(pid).Solution.IsOpen and not modal_windows(pid))
        await end_by_hand(pid)
        check("and nothing was saved", status() == left, status())
    content = backup.read_bytes()
    for name, broken in (("empty", b""), ("not readable XML", content[:5000])):
        FILE.write_bytes(broken)
        async with Server(SERVER) as a:
            await a.refused(f"file is {name}", "open_project", [f"{FILE} is {name}", copy], solutionPath=str(SOLUTION))
    pou = PLC / "POUs" / "MAIN.TcPOU"
    FILE.write_bytes(content)
    code = pou.read_bytes()
    for name, broken in (("not readable XML", code[:200]), ("empty", b""), ("missing", None)):
        pou.unlink() if broken is None else pou.write_bytes(broken)
        async with Server(SERVER) as a:
            text = await a.refused(f"POU is {name}", "open_project", [f"{pou} is {name}. No backup. Restore it from git"], solutionPath=str(SOLUTION))
            check("only the POU is listed", str(FILE) not in text)
    pid = await by_hand(SOLUTION)
    async with Server(SERVER) as a:
        await a.refused("POU is missing, opened by hand", "open_project", [f"{pou} is missing", "close XAE without saving"], solutionPath=str(SOLUTION))
    await asyncio.sleep(5)
    check("that XAE still runs", pid in shells() and dte(pid).Solution.IsOpen and not modal_windows(pid))
    await end_by_hand(pid)
    git(FOLDER, "restore", "--", str(pou))
    check("POU restored from git", pou.read_bytes() == code)
    others_of_plc = [PLC / "GVLs" / "GVL_Any.TcGVL", PLC / "DUTs" / "ST_Any.TcDUT", PLC / "POUs" / "I_Any.TcIO",
                     PLC / "PlcTask.TcTTO", PLC / "GlobalTextList.TcGTLO", PLC / "Visualization Manager.TcVMO"]
    tmc = PLC / "Plc1.tmc"
    check("the project has a .tmc", tmc.exists())
    for file in (*others_of_plc, tmc):
        file.unlink()
    async with Server(SERVER) as a:
        text = await a.refused("files of all other kinds are missing", "open_project", [f"{f} is missing" for f in others_of_plc], solutionPath=str(SOLUTION))
        check("a missing .tmc is no reason", str(tmc) not in text)
    check("no XAE was started for them", set(shells()) == others)
    for file in (*others_of_plc, tmc):
        git(FOLDER, "restore", "--", str(file))
    FILE.unlink()
    done = subprocess.run(["powershell", "-NoProfile", "-Command", copy], capture_output=True, text=True)
    check("the command of the reply copies it back", done.returncode == 0 and FILE.read_bytes() == content, done.stderr)
    check("backup copied back: only the commit is left", status() == "", status())
    async with Server(SERVER) as a:
        pid = await opened(a, "open with the backup copied back")
        text = await a.ok("next change tool", "save_project")
        check("it reports the backup", str(backup) in text, text)
        text = await a.ok("the one after it", "save_project")
        check("only once", str(backup) not in text, text)
        await healthy(a, pid, "copied back")
        now = backups()
        await a.ok("the same change works now", "update_visu_elements", ["Changed and saved"], **CHANGE)
        check("and leaves no backup", backups() == now)
        await healthy(a, pid, "after the change", x=77)
        await shutdown(a, pid)


async def main():
    if not FOLDER.is_dir() or any(FOLDER.iterdir()):
        sys.exit("The folder must exist and be empty.")
    for exe, faults in ((SERVER, False), (FAULTS, True)):
        version = subprocess.run([exe, "--version"], capture_output=True, text=True).stdout.strip()
        check(f"version {version}", version.endswith("-faults") == faults)
    if failures:
        finish()
    subprocess.run(["git", "init", "-q", str(FOLDER)], check=True)
    git(FOLDER, "config", "core.autocrlf", "false")  # the bytes of the commit are compared
    (FOLDER / ".gitignore").write_text(".vs/\n*.suo\n_Boot/\n_CompileInfo/\n*.tsproj.bak\n")  # change with every build; XAE copies the old .tsproj to .bak on every save
    HOME.mkdir()
    await fixture()
    first = await refused_import()
    second = await ended_between()
    await after_the_end(second)
    if not failures:
        for file in (first, second):
            file.unlink()
            file.with_suffix(".txt").unlink()
        check("no backup of this test is left", backups() == start)
    finish()


others, start = set(shells()), backups()
asyncio.run(main())
