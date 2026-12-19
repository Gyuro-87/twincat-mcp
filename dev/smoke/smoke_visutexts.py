"""Live smoke test of milestone M26 over real MCP stdio: unique text ids of visualizations in two PLC projects, the check
after a write, check_visualizations with repair, and the runtime text list of the build (SPEC_0_6 section 4).

Needs Windows, TwinCAT XAE, git, Python with `mcp` and `pywin32`. Another XAE may stay open; it is not touched.

    python dev/smoke/smoke_visutexts.py <twincat-mcp.exe> <empty folder>

Everything happens in a new project below the folder. Nothing is activated or downloaded. The second PLC project and the
clients are added directly over COM. Session 1 makes pages in both PLC projects, the second one with a server bound to the
same XAE, so that XAE leaves texts of the first PLC project out of its list (PROBES T1). Between the sessions the script
writes a colliding and an empty id into a page on purpose. Session 2 opens the project in a new XAE and repairs it.
"""
import asyncio
import json
import pathlib
import re
import subprocess
import sys
import time

import pythoncom
import win32com.client
from smoke_common import Server, check, finish, git, modal_windows, shells, start_with

SERVER, FOLDER = sys.argv[1], pathlib.Path(sys.argv[2]).resolve()
SYSTEM = FOLDER / "Smoke" / "Smoke"
SOLUTION = FOLDER / "Smoke" / "Smoke.sln"
XAE_PS1 = pathlib.Path(__file__).resolve().parents[1] / "load" / "xae.ps1"
TEXT, TEXT_ID = "390574330L", "823443203L"


def commit(message):
    git(FOLDER, "add", "-A")
    git(FOLDER, "-c", "user.name=smoke", "-c", "user.email=smoke@localhost", "commit", "-q", "-m", message)


def xae(pid, action, name):
    done = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(XAE_PS1), "-ProcessId", str(pid), "-Action", action, "-Name", name],
                          capture_output=True, text=True)
    check(f"{action} {name} over COM", done.returncode == 0, done.stdout + done.stderr)


def quit_xae(pid):
    """An XAE that the bound server did not start: Solution.Close and DTE.Quit over COM, never WM_CLOSE."""
    table, context = pythoncom.GetRunningObjectTable(), pythoncom.CreateBindCtx(0)
    for moniker in table:
        name = moniker.GetDisplayName(context, None)
        if name.startswith("!TcXaeShell") and name.endswith(f":{pid}"):
            dte = win32com.client.Dispatch(table.GetObject(moniker).QueryInterface(pythoncom.IID_IDispatch))
            dte.Solution.Close(True)
            dte.Quit()
            break
    for _ in range(60):
        if pid not in shells():
            check("XAE of session 1 ended", True)
            return
        time.sleep(0.5)
    check("XAE of session 1 ended", False, pid)


async def closed(pid):
    for _ in range(60):
        if pid not in shells():
            return
        await asyncio.sleep(0.5)
    check("XAE ended", False, pid)


def labels(*texts, y=20):
    return [dict(type="Rectangle", x=20 + 130 * i, y=y, width=120, height=40, text=t) for i, t in enumerate(texts)]


def page_texts(file):
    """(text, id) of every element, read from the file without the server. The members of an element come before its identifier."""
    found = []
    for element in re.split(r"<v n=\"VisualElementIdentifier\">", file.read_text(encoding="utf-8-sig"))[:-1]:
        text = re.search(rf'<v n="Id">{TEXT}</v>\s*<v n="Value">"(.*?)"</v>', element, re.S)
        if text and text[1]:
            ident = re.search(rf'<v n="Id">{TEXT_ID}</v>\s*<v n="Value">"(.*?)"</v>', element, re.S)
            found.append((text[1], ident[1] if ident else ""))
    return found


def list_rows(plc):
    file = SYSTEM / plc / "GlobalTextList.TcGTLO"
    if not file.exists():
        return {}
    return dict(re.findall(r'<v n="TextID">"(.*?)"</v>\s*<v n="TextDefault">"(.*?)"</v>', file.read_text(encoding="utf-8-sig")))


def runtime_rows(port):
    files = list((SYSTEM / "_Boot").glob(f"*/Plc/Port_{port}/Visu/port_{port}.globaltextlist.txt"))
    if not files:
        return {}
    lines = files[0].read_bytes().decode("mbcs").splitlines()[1:]
    return dict(line.split(";", 1) for line in lines if ";" in line)


def all_texts(plc):
    return [(p.stem, t, i) for p in sorted((SYSTEM / plc / "VISUs").glob("*.TcVIS")) for t, i in page_texts(p)]


def set_id(file, text, new):
    """Writes another id behind the text of one element, as a page made while XAE took no text into the list."""
    content = file.read_text(encoding="utf-8-sig")
    start = content.index(f'<v n="Value">"{text}"</v>')
    pattern = re.compile(rf'(<v n="Id">{TEXT_ID}</v>\s*<v n="Value">)"[^"<]*"(</v>)')
    match = pattern.search(content, start)
    file.write_bytes(b"\xef\xbb\xbf" + (content[:match.start()] + f'{match[1]}"{new}"{match[2]}' + content[match.end():]).encode("utf-8"))


def ids_of(plc):
    return {t: i for _, t, i in all_texts(plc)}


async def main():
    if not FOLDER.is_dir() or any(FOLDER.iterdir()):
        sys.exit("The folder must exist and be empty.")
    subprocess.run(["git", "init", "-q", str(FOLDER)], check=True)
    (FOLDER / ".gitignore").write_text(".vs/\n*.suo\n_Boot/\n_CompileInfo/\n*.tsproj.bak\n*.~u\n")

    # ---- session 1: one XAE, two server sessions
    before = set(shells())
    async with Server(SERVER) as a:
        await a.ok("create_project", "create_project", directory=str(FOLDER), name="Smoke")
        pid = next(iter(set(shells()) - before))
        await a.ok("VIS_A1", "create_visualization", path="Plc1/VISUs/VIS_A1")
        text = await a.ok("texts on VIS_A1", "add_visu_elements", ["Changed and saved"], path="Plc1/VISUs/VIS_A1", elements=labels("Alpha", "Beta", "Áttekintés"))
        check("one PLC project: no warning", "Warning:" not in text, text[:400])
        check("XAE took the texts into the list", set(list_rows("Plc1").values()) >= {"Alpha", "Beta", "Áttekintés"}, list_rows("Plc1"))
        await a.ok("save", "save_project")
        commit("session 1, one PLC project")
    # The first server ends, XAE stays: the next one binds to it.
    xae(pid, "plc", "Plc2")
    async with Server(SERVER, "--solution", str(SOLUTION)) as b:
        await b.ok("save the second PLC project", "save_project")
        await b.ok("VIS_B1", "create_visualization", path="Plc2/VISUs/VIS_B1")
        xae(pid, "client", "TIPC^Plc1^Plc1 Project^Visualization Manager")
        xae(pid, "client", "TIPC^Plc2^Plc2 Project^Visualization Manager")
        await b.ok("save the clients", "save_project")
        text = await b.ok("texts on VIS_B1", "add_visu_elements", path="Plc2/VISUs/VIS_B1", elements=labels("Alpha", "Omega"))
        check("Plc2 starts its own ids at 1 (T4)", ids_of("Plc2") == {"Alpha": "1", "Omega": "2"}, ids_of("Plc2"))
        await b.ok("VIS_A2", "create_visualization", path="Plc1/VISUs/VIS_A2")
        text = await b.ok("texts on VIS_A2", "add_visu_elements", path="Plc1/VISUs/VIS_A2", elements=labels("Alpha", "Gamma", "Delta"))
        ids = ids_of("Plc1")
        check("the same text keeps its id", ids["Alpha"] == "1", ids)
        check("new texts get ids that no page uses", len(set(ids.values())) == len(ids) == 5, ids)
        missing = "Gamma" not in list_rows("Plc1").values()
        print(f"XAE left the texts of Plc1 out of its list (T1): {missing}", flush=True)
        check("the warning follows the list", ("Warning: the GlobalTextList of Plc1" in text) == missing and (not missing or "close_project" in text), text[:700])
        text = await b.ok("check_visualizations reads", "check_visualizations", ["=== Plc1:", "=== Plc2:"])
        check("ids are unique: no collision", "Ids with different texts" not in text, text)
        check("missing texts are named", ("Texts of pages that are not in the GlobalTextList: 2" in text) == missing, text)
        await b.ok("save", "save_project")
        check("no dialog", not modal_windows(pid))
    quit_xae(pid)

    # ---- between the sessions: a colliding and an empty id, as pages of 0.6.1 had them
    for plc in ("Plc1", "Plc2"):
        start_with(SYSTEM / plc, "VIS_A1" if plc == "Plc1" else "VIS_B1")
    page = SYSTEM / "Plc1" / "VISUs" / "VIS_A2.TcVIS"
    set_id(page, "Gamma", ids_of("Plc1")["Beta"])
    set_id(page, "Delta", "")
    check("collision written", ids_of("Plc1")["Gamma"] == ids_of("Plc1")["Beta"] and ids_of("Plc1")["Delta"] == "", ids_of("Plc1"))
    commit("collision and empty id on purpose")

    # ---- session 2: a new XAE, repair, build
    before = set(shells())
    async with Server(SERVER) as c:
        await c.ok("open_project", "open_project", solutionPath=str(SOLUTION))
        pid = next(iter(set(shells()) - before))
        await c.ok("save what opening has added", "save_project")
        commit("session 2 opened")
        text = await c.ok("check finds the collision", "check_visualizations", ["Ids with different texts: 1", "\"Gamma\" (Plc1/VISUs/VIS_A2", "Texts without an id: 1"], plcProject="Plc1")
        text = await c.ok("repair, dry run", "check_visualizations", ["Dry run", "Would import Plc1/VISUs/VIS_A2 again, new ids:", "\"Gamma\" id"], repair=True, dryRun=True)
        check("the dry run changes nothing", not git(FOLDER, "status", "--short").strip(), git(FOLDER, "status", "--short"))
        text = await c.ok("repair", "check_visualizations", ["Imported and saved", "Check after the repair"], repair=True)
        after = text[text.index("Check after the repair"):]
        check("clean after the repair", "Ids with different texts" not in after and "not in the GlobalTextList" not in after and "without an id" not in after, text)
        ids = ids_of("Plc1")
        check("Alpha and Beta keep their ids, Gamma and Delta get free ones", ids["Alpha"] == "1" and len(set(ids.values())) == len(ids) == 5 and ids["Delta"], ids)
        for plc in ("Plc1", "Plc2"):
            rows = list_rows(plc)
            wrong = [(p, t, i) for p, t, i in all_texts(plc) if rows.get(i) != t]
            check(f"{plc}: the list holds every text with its id", not wrong, f"{wrong} {rows}")

        failed, text = await c.call("compile_project", maxWarnings=0)
        result = json.loads(text[text.index("{"):])
        check("build 0 errors", not failed and result["errors"] == 0, text[:600])
        check("compile_project names no missing runtime text", "runtime text list" not in text, result.get("notes"))
        for plc, port in (("Plc1", 851), ("Plc2", 852)):
            runtime = runtime_rows(port)
            wrong = [(p, t, i) for p, t, i in all_texts(plc) if runtime.get(i) != t]
            check(f"{plc}: the runtime list holds every text", not wrong, f"{wrong} {runtime}")
        text = await c.ok("check after the build", "check_visualizations", ["Runtime text list:"])
        check("both clean", text.count("Text ids are clean.") == 2, text)

        text = await c.ok("a new text in a healthy session", "add_visu_elements", path="Plc1/VISUs/VIS_A1", elements=labels("Epsilon", y=100))
        check("no warning", "Warning:" not in text, text[:500])
        check("its id is new", list(ids_of("Plc1").values()).count(ids_of("Plc1")["Epsilon"]) == 1, ids_of("Plc1"))
        failed, text = await c.call("compile_project", maxWarnings=0)
        check("runtime list renewed", runtime_rows(851).get(ids_of("Plc1")["Epsilon"]) == "Epsilon", runtime_rows(851))
        check("no dialog", not modal_windows(pid))
        await c.ok("shutdown_xae", "shutdown_xae", save=True)
        await closed(pid)
    finish()


asyncio.run(main())
