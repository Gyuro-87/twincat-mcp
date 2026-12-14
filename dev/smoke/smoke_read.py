"""Live smoke test of milestone M1 over real MCP stdio: session, dialogs, read tools.

Needs Windows, TwinCAT XAE, Python with `mcp` and `pywin32`. Use a THROWAWAY solution under git only, and have no XAE running.
The solution must contain FB_Pump with a method Reset and a second object with a member Reset.

    python dev/smoke/smoke_read.py <twincat-mcp.exe> <throwaway.sln>

Nothing is written to the project. Two dialogs are opened in XAE and closed again by this script (never by the server).
"""
import asyncio
import json
import pathlib
import subprocess
import sys
import tempfile
import time

import win32con
import win32gui
import win32process
from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client

SERVER, SOLUTION = sys.argv[1], str(pathlib.Path(sys.argv[2]).resolve())
failures = []


def check(name, ok, detail=""):
    print(f"{'PASS' if ok else 'FAIL'}  {name}  {str(detail).strip()[:400]}", flush=True)
    if not ok:
        failures.append(name)


class Server:
    def __init__(self, *args):
        self.args = list(args)

    async def __aenter__(self):
        self.log = open(pathlib.Path(tempfile.gettempdir()) / "twincat-mcp-smoke.log", "a", encoding="utf-8")
        self.stdio = stdio_client(StdioServerParameters(command=SERVER, args=["--verbose", *self.args]), errlog=self.log)
        read, write = await self.stdio.__aenter__()
        self.session = ClientSession(read, write)
        await self.session.__aenter__()
        await self.session.initialize()
        return self

    async def __aexit__(self, *error):
        await self.session.__aexit__(*error)
        await self.stdio.__aexit__(*error)
        self.log.close()

    async def call(self, tool, **args):
        start = time.monotonic()
        result = await self.session.call_tool(tool, args)
        self.seconds = time.monotonic() - start
        failed = getattr(result, "isError", None)
        if failed is None:
            failed = getattr(result, "is_error", False)
        return bool(failed), "".join(getattr(c, "text", "") for c in result.content)

    async def ok(self, name, tool, expect=(), **args):
        failed, text = await self.call(tool, **args)
        missing = [e for e in expect if e not in text]
        check(f"{name} ({self.seconds:.1f} s)", not failed and not missing, text if failed else f"missing {missing}: {text}" if missing else "")
        return text

    async def refused(self, name, tool, expect=(), **args):
        failed, text = await self.call(tool, **args)
        check(f"{name} ({self.seconds:.1f} s)", failed and all(e in text for e in expect), text)
        return text


def shells():
    out = subprocess.run(["tasklist", "/fo", "csv", "/nh", "/fi", "imagename eq TcXaeShell.exe"], capture_output=True, text=True).stdout
    return [int(line.split('","')[1]) for line in out.splitlines() if "TcXaeShell" in line]


def project_state():
    return subprocess.run(["git", "-C", str(pathlib.Path(SOLUTION).parent), "status", "--short"], capture_output=True, text=True).stdout


def modal_windows(pid):
    found = []

    def visit(window, _):
        owner = win32gui.GetWindow(window, win32con.GW_OWNER)
        if (win32process.GetWindowThreadProcessId(window)[1] == pid and win32gui.IsWindowVisible(window)
                and win32gui.IsWindowEnabled(window) and owner and not win32gui.IsWindowEnabled(owner)):
            found.append(window)

    win32gui.EnumWindows(visit, None)
    return found


def open_dialog(pid, command):
    """The command blocks until the dialog is closed, so it runs in a helper process."""
    code = (
        "import pythoncom, win32com.client as w\n"
        "rot = pythoncom.GetRunningObjectTable(); ctx = pythoncom.CreateBindCtx(0)\n"
        "for m in rot:\n"
        f"    if m.GetDisplayName(ctx, None).startswith('!TcXaeShell') and m.GetDisplayName(ctx, None).endswith(':{pid}'):\n"
        f"        w.Dispatch(rot.GetObject(m).QueryInterface(pythoncom.IID_IDispatch)).ExecuteCommand('{command}'); break\n")
    helper = subprocess.Popen([sys.executable, "-c", code], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    for _ in range(40):
        if modal_windows(pid):
            return helper
        time.sleep(0.25)
    helper.kill()
    return None


def close_dialog(pid, helper):
    for window in modal_windows(pid):
        win32gui.PostMessage(window, win32con.WM_CLOSE, 0, 0)
    for _ in range(40):
        if not modal_windows(pid):
            break
        time.sleep(0.25)
    try:
        helper.wait(10)
    except subprocess.TimeoutExpired:
        helper.kill()


def fake_solution(directory, version, pinned):
    folder = pathlib.Path(directory) / f"v{version}{pinned}"
    folder.mkdir()
    (folder / "a.tsproj").write_text(
        f'<?xml version="1.0"?>\n<TcSmProject TcVersion="{version}"{" TcVersionFixed=%strue%s" % (chr(34), chr(34)) if pinned else ""}/>')
    (folder / "a.sln").write_text('Project("{B1E792BE-AA5F-4E3C-8C82-674BF9C0715B}") = "a", "a.tsproj", "{1}"\nEndProject\n')
    return str(folder / "a.sln")


async def main():
    if shells():
        sys.exit("Close every TcXaeShell first.")

    before = project_state()
    async with Server() as a:
        tools = (await a.session.list_tools()).tools
        print(f"{len(tools)} tools")
        await a.ok("status without XAE", "get_xae_status", ['"connected": false'])
        await a.refused("read without XAE", "get_pou_code", ["open_project"], path="MAIN")
        with tempfile.TemporaryDirectory() as temp:
            await a.refused("older version", "open_project", ["acceptVersionChange"], solutionPath=fake_solution(temp, "3.1.4020.0", False))
            await a.refused("pinned version", "open_project", ["pinned"], solutionPath=fake_solution(temp, "3.1.4020.0", True), acceptVersionChange=True)
            await a.refused("newer version", "open_project", ["newer"], solutionPath=fake_solution(temp, "3.1.4099.0", False), acceptVersionChange=True)
        check("nothing was started by a refusal", not shells())

        print(await a.ok("open_project starts XAE", "open_project", ['"startedByServer": true', '"pinned": false'], solutionPath=SOLUTION))
        pid = shells()[0]
        await a.ok("open_project again", "open_project", [f'"processId": {pid}'], solutionPath=SOLUTION)
        print(await a.ok("browse_project", "browse_project", ["FB_Pump  [function_block]"]))
        await a.ok("browse with members", "browse_project", ["Reset  [method]"], includeMembers=True)
        await a.ok("browse with glob", "browse_project", ["/FB_Pump  ["], glob="FB_*")
        print(await a.ok("get_pou_code", "get_pou_code", ["// őrző űrlap árvíztűrő", "ŐRZŐ ŰRLAP ÁRVÍZTŰRŐ", "°µ€", "hash="], path="FB_Pump", includeChildren=True))
        await a.ok("short member path", "get_pou_code", ["/FB_Pump/Reset (method)"], path="FB_Pump/Reset")
        await a.ok("line range", "get_pou_code", ["lines 2-3 of"], path="FB_Pump", section="declaration", startLine=2, endLine=3)
        await a.refused("ambiguous path", "get_pou_code", ["ambiguous", "FB_Pump/Reset"], path="Reset")
        await a.refused("unknown path", "get_pou_code", ["not found"], path="FB_Nothing")
        await a.refused("folder has no code", "get_pou_code", ["no code"], path="POUs")
        everything = await a.ok("get_all_pou_code", "get_all_pou_code", ["=== end,"])
        first = await a.ok("first page", "get_all_pou_code", ["offset="], maxChars=300)
        offset = int(first.rsplit("offset=", 1)[1])
        pages = first.rsplit("=== objects", 1)[0]
        while True:
            _, page = await a.call("get_all_pou_code", maxChars=300, offset=offset)
            if "=== end," in page:
                pages += page
                break
            offset = int(page.rsplit("offset=", 1)[1])
            pages += page.rsplit("=== objects", 1)[0]
        check("pages add up to the whole", pages == everything)
        print(await a.ok("search_code", "search_code", ["FB_Pump | implementation:"], pattern="ŐRZŐ"))
        await a.refused("invalid regex", "search_code", ["regular expression"], pattern="(", regex=True)
        print(await a.ok("list_project_libraries", "list_project_libraries", ["Tc2_Standard"]))
        await a.ok("get_project_info", "get_project_info", ['"twinCatVersion": "3.1.'])

        for command, kind in (("File.OpenFile", "#32770 dialog"), ("Help.About", "WPF dialog")):
            helper = open_dialog(pid, command)
            if helper is None:
                check(f"{kind}: opened", False)
                continue
            await a.refused(f"{kind}: read is refused quickly", "get_pou_code", ["dialog is open"], path="MAIN")
            check(f"{kind}: within 15 s", a.seconds < 15, f"{a.seconds:.1f} s")
            await a.ok(f"{kind}: status still works", "get_xae_status", ["openDialog"])
            async with Server() as other:
                await other.refused(f"{kind}: a new server does not start a second XAE", "open_project", ["does not answer"], solutionPath=SOLUTION)
            check(f"{kind}: one XAE", shells() == [pid], shells())
            close_dialog(pid, helper)
            await a.ok(f"{kind}: works again after closing", "get_pou_code", ["PROGRAM MAIN"], path="MAIN")

        async with Server() as b:
            await b.ok("second server adopts on first read", "get_pou_code", ["PROGRAM MAIN"], path="MAIN")
            status = json.loads(await b.ok("adopted, not owned", "get_xae_status", ['"startedByServer": false']))
            check("same process", status["connection"]["processId"] == pid)
            await b.refused("adopted XAE is not closed", "shutdown_xae", ["started by the user"])
        async with Server("--solution", str(pathlib.Path(SOLUTION).with_name("other.sln"))) as bound:
            await bound.refused("bound server refuses another solution", "open_project", ["bound to"], solutionPath=SOLUTION)
        check("XAE survives the end of a server", shells() == [pid], shells())

        await a.ok("shutdown_xae of the own instance", "shutdown_xae")
        for _ in range(60):
            if not shells():
                break
            await asyncio.sleep(0.5)
        check("XAE has ended", not shells(), shells())

    async with Server() as d:
        await d.ok("second start", "open_project", solutionPath=SOLUTION)
        started = shells()
    await asyncio.sleep(3)
    check("a started XAE survives the end of its server", len(started) == 1 and shells() == started, shells())
    # It belongs to this script: close its main window like a user. Only the visible one: closing the hidden
    # "TwinCAT XAE" window deletes PlcTask.TcTTO from the project.
    for pid in started:
        win32gui.EnumWindows(lambda w, _: win32gui.PostMessage(w, win32con.WM_CLOSE, 0, 0)
                             if win32process.GetWindowThreadProcessId(w)[1] == pid and win32gui.IsWindowVisible(w) and pathlib.Path(SOLUTION).stem in win32gui.GetWindowText(w) else None, None)
    for _ in range(60):
        if not shells():
            break
        await asyncio.sleep(0.5)

    async with Server("--no-launch") as c:
        await c.refused("--no-launch", "open_project", ["--no-launch"], solutionPath=SOLUTION)
        check("nothing was started", not shells())

    check("the project is unchanged", project_state() == before, project_state())
    print(f"\n{'ALL PASSED' if not failures else 'FAILED: ' + ', '.join(failures)}")
    sys.exit(bool(failures))


asyncio.run(main())
