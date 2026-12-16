"""Shared helpers of the live smoke tests."""
import os
import pathlib
import re
import subprocess
import sys
import tempfile
import time
import traceback

import win32con
import win32gui
import win32process
from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client


failures = []


def check(name, ok, detail=""):
    print(f"{'PASS' if ok else 'FAIL'}  {name}  {str(detail).strip()[:400]}", flush=True)
    if not ok:
        failures.append(name)


class Server:
    def __init__(self, executable, *args, env=None):
        self.executable = executable
        self.env = env  # in addition to the default one
        self.args = list(args)

    async def __aenter__(self):
        self.log = open(pathlib.Path(tempfile.gettempdir()) / "twincat-mcp-smoke.log", "a", encoding="utf-8")
        self.stdio = stdio_client(StdioServerParameters(command=self.executable, args=["--verbose", *self.args], env=self.env), errlog=self.log)
        read, write = await self.stdio.__aenter__()
        self.session = ClientSession(read, write)
        await self.session.__aenter__()
        await self.session.initialize()
        return self

    async def __aexit__(self, *error):
        if error[0]:  # the client library hangs when it is closed with an exception
            traceback.print_exception(*error)
            os._exit(2)
        await self.session.__aexit__(*error)
        await self.stdio.__aexit__(*error)
        self.log.close()

    async def call(self, tool, /, **args):
        start = time.monotonic()
        result = await self.session.call_tool(tool, args)
        self.seconds = time.monotonic() - start
        failed = getattr(result, "isError", None)
        if failed is None:
            failed = getattr(result, "is_error", False)
        return bool(failed), "".join(getattr(c, "text", "") for c in result.content)

    async def ok(self, name, tool, expect=(), /, **args):
        failed, text = await self.call(tool, **args)
        missing = [e for e in expect if e not in text]
        check(f"{name} ({self.seconds:.1f} s)", not failed and not missing, text if failed else f"missing {missing}: {text}" if missing else "")
        return text

    async def refused(self, name, tool, expect=(), /, **args):
        failed, text = await self.call(tool, **args)
        check(f"{name} ({self.seconds:.1f} s)", failed and all(e in text for e in expect), text)
        return text


def shells():
    out = subprocess.run(["tasklist", "/fo", "csv", "/nh", "/fi", "imagename eq TcXaeShell.exe"], capture_output=True, text=True).stdout
    return [int(line.split('","')[1]) for line in out.splitlines() if "TcXaeShell" in line]


def git(folder, *args):
    return subprocess.run(["git", "-C", str(folder), *args], capture_output=True, text=True, encoding="utf-8").stdout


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


def add_client(pid):
    script = pathlib.Path(__file__).resolve().parents[1] / "load" / "xae.ps1"
    done = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(script), "-ProcessId", str(pid), "-Action", "client",
                           "-Name", "TIPC^Plc1^Plc1 Project^Visualization Manager"], capture_output=True, text=True)
    check("client added", done.returncode == 0, done.stdout + done.stderr)


def start_with(plc, name):
    file = plc / "Visualization Manager.TcVMO"
    text = file.read_bytes().decode("utf-8")
    new, count = re.subn(r'<(?:n n="StartVisu" />|v n="StartVisu">[^<]*</v>)(?!\s*<[nv] n="StartVisu33")', f'<v n="StartVisu">"{name}"</v>', text)
    check("start visualization set", count == 1, count)
    file.write_bytes(new.encode("utf-8"))


def close_xae():
    """Ends every XAE that a script has started, like a user. Only the visible main window: closing the hidden "TwinCAT XAE"
    window deletes PlcTask.TcTTO from the project."""
    for pid in shells():
        def visit(window, _):
            if (win32process.GetWindowThreadProcessId(window)[1] == pid and win32gui.IsWindowVisible(window)
                    and not win32gui.GetWindow(window, win32con.GW_OWNER) and win32gui.GetWindowText(window).endswith("TcXaeShell")):
                win32gui.PostMessage(window, win32con.WM_CLOSE, 0, 0)

        win32gui.EnumWindows(visit, None)
    for _ in range(60):
        if not shells():
            return
        time.sleep(0.5)


def finish():
    print(f"\n{'ALL PASSED' if not failures else 'FAILED: ' + ', '.join(failures)}")
    sys.exit(bool(failures))
