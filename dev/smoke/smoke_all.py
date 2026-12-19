"""Full live smoke test: a fresh throwaway project for the read test, then every other live test in its own folder.

Needs Windows, TwinCAT XAE, git, Python with `mcp` and `pywin32`. No XAE may run: the read test checks that XAE is started
and ended by the server.

    python dev/smoke/smoke_all.py <twincat-mcp.exe> <empty folder>

Everything happens below the folder. Nothing is activated or downloaded. The exit code is 0 only if every test passes.
"""
import asyncio
import pathlib
import subprocess
import sys
import time

from smoke_common import Server, check, finish, git, shells

SERVER, FOLDER = sys.argv[1], pathlib.Path(sys.argv[2]).resolve()
HERE = pathlib.Path(__file__).parent

PUMP = dict(
    path="Plc1/POUs/FB_Pump", type="function_block",
    declaration="// őrző űrlap árvíztűrő\nFUNCTION_BLOCK FB_Pump\nVAR\n\tn : INT;\nEND_VAR\n",
    implementation="// ŐRZŐ ŰRLAP ÁRVÍZTŰRŐ tükörfúrógép °µ€\nn := n + 2;\n",
    members=[dict(kind="method", name="Reset", declaration="METHOD PUBLIC Reset : BOOL\n", implementation="// őrző űrlap árvíztűrő\nn := 0;\n"),
             dict(kind="property", name="Level", declaration="PROPERTY PUBLIC Level : INT\n", getImplementation="Level := n;\n")])
MOTOR = dict(
    path="Plc1/POUs/FB_Motor", type="function_block", declaration="FUNCTION_BLOCK FB_Motor\nVAR\n\ton : BOOL;\nEND_VAR\n", implementation="",
    members=[dict(kind="method", name="Reset", declaration="METHOD PUBLIC Reset : BOOL\n", implementation="on := FALSE;\n")])


async def fixture(folder):
    """The project of the read test, made with the server itself and committed."""
    folder.mkdir()
    subprocess.run(["git", "init", "-q", str(folder)], check=True)
    (folder / ".gitignore").write_text(".vs/\n*.suo\n")  # user state of XAE, changes on every start
    async with Server(SERVER) as a:
        await a.ok("fixture: create_project", "create_project", directory=str(folder), name="Testbed")
        await a.ok("fixture: FB_Pump", "create_or_replace_pou", **PUMP)
        await a.ok("fixture: FB_Motor", "create_or_replace_pou", **MOTOR)
        await a.ok("fixture: builds clean", "compile_project", ['"succeeded"', '"errors": 0'])
        await a.ok("fixture: shutdown_xae", "shutdown_xae")
    for _ in range(60):
        if not shells():
            break
        time.sleep(0.5)
    git(folder, "add", "-A")
    git(folder, "-c", "user.name=smoke", "-c", "user.email=smoke@localhost", "commit", "-q", "-m", "fixture")
    check("fixture: committed, XAE ended", git(folder, "status", "--short") == "" and not shells(), git(folder, "status", "--short"))
    return folder / "Testbed" / "Testbed.sln"


def run(script, *args):
    print(f"\n===== {script}", flush=True)
    code = subprocess.run([sys.executable, str(HERE / script), SERVER, *map(str, args)]).returncode
    check(f"{script} passed", code == 0, f"exit {code}")
    if shells():  # every later test would fail because of it
        check(f"{script} left no XAE", False, shells())
        finish()


async def main():
    if not FOLDER.is_dir() or any(FOLDER.iterdir()):
        sys.exit("The folder must exist and be empty.")
    if shells():
        sys.exit("Close every TcXaeShell first.")
    solution = await fixture(FOLDER / "read")
    if solution.exists():
        run("smoke_read.py", solution)
    for name in ("write", "build", "library", "tasks", "refs", "checks", "io", "multi", "visu", "visurefs", "visucheck", "visutexts"):
        (FOLDER / name).mkdir()
        run(f"smoke_{name}.py", FOLDER / name)
    finish()


asyncio.run(main())
