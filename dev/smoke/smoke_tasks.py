"""Live smoke test of milestone M6 over real MCP stdio: list and configure tasks.

Needs Windows, TwinCAT XAE, git, Python with `mcp` and `pywin32`. Another XAE may stay open; it is not touched.

    python dev/smoke/smoke_tasks.py <twincat-mcp.exe> <empty folder>

Everything happens in a new project below the folder. Nothing is activated or downloaded.
"""
import asyncio
import json
import pathlib
import subprocess
import sys

from smoke_common import Server, check, finish, git, shells

SERVER, FOLDER = sys.argv[1], pathlib.Path(sys.argv[2]).resolve()
SOLUTION = FOLDER / "Smoke" / "Smoke.sln"
TSPROJ = FOLDER / "Smoke" / "Smoke" / "Smoke.tsproj"


def task(tasks, name):
    return next((t for t in tasks if t.get("name") == name), None)


async def tasks_of(server):
    return json.loads(await server.ok("list_tasks", "list_tasks"))


async def main():
    if any(FOLDER.iterdir()):
        sys.exit("The folder must be empty.")
    others = shells()
    subprocess.run(["git", "init", "-q", str(FOLDER)], check=True)
    (FOLDER / ".gitignore").write_text(".vs/\n*.~u\n_Boot/\n_CompileInfo/\n")
    async with Server(SERVER) as a:
        await a.ok("create_project", "create_project", directory=str(FOLDER), name="Smoke")
        for name in ("PRG_Slow", "PRG_Fast"):
            await a.ok(f"program {name}", "create_pou", path=f"Plc1/POUs/{name}", type="program", implementation="")
        await a.ok("block", "create_pou", path="Plc1/POUs/FB_Not", type="function_block", implementation="")
        await a.ok("first build", "compile_project", ['"succeeded"'])
        git(FOLDER, "add", "-A")
        git(FOLDER, "-c", "user.name=smoke", "-c", "user.email=smoke@localhost", "commit", "-q", "-m", "base")

        tasks = await tasks_of(a)
        print(tasks)
        plc = task(tasks, "PlcTask")
        check("template task", plc and plc["cycleTime"] == "T#10MS" and plc["priority"] == 20 and plc["calls"] == [{"plcProject": "Plc1", "programs": ["MAIN"]}], tasks)

        print(await a.ok("change cycle and priority", "configure_task", ["cycle time T#10MS -> T#5MS", "priority 20 -> 21", '"cycleTime": "T#5MS"'],
                         task="PlcTask", cycleTime="T#5MS", priority=21))
        check("written to the .tsproj", 'CycleTime="50000"' in TSPROJ.read_text("utf-8-sig") and 'Priority="21"' in TSPROJ.read_text("utf-8-sig"))
        await a.refused("not a multiple of the base time", "configure_task", ["multiple of the base time T#1MS", "Nothing was changed"], task="PlcTask", cycleTime="T#1500US")
        await a.refused("bad literal", "configure_task", ["time literal"], task="PlcTask", cycleTime="fast")
        await a.refused("priority taken", "configure_task", ["already has priority 21", "Nothing was changed"], task="SlowTask", create=True, priority=21)
        await a.refused("unknown task", "configure_task", ["not found", "create=true"], task="NoTask", priority=30)
        await a.refused("create twice", "configure_task", ["already exists"], task="plctask", create=True)
        await a.refused("bad name", "configure_task", ["not a valid IEC identifier"], task="Slow Task", create=True)

        print(await a.ok("dry run", "configure_task", ["Dry run", "create task SlowTask", "call PRG_Slow last in Plc1"],
                         task="SlowTask", create=True, cycleTime="T#50MS", priority=25, addPrograms=["PRG_Slow"], dryRun=True))
        check("dry run changed nothing", task(await tasks_of(a), "SlowTask") is None)

        print(await a.ok("create a task", "configure_task", ["Done and saved", '"cycleTime": "T#50MS"', '"PRG_Slow"'],
                         task="SlowTask", create=True, cycleTime="T#50MS", priority=25, addPrograms=["PRG_Slow"]))
        await a.ok("call before MAIN", "configure_task", ["call PRG_Fast before MAIN"], task="PlcTask", addPrograms=["PRG_Fast"], before="MAIN")
        tasks = await tasks_of(a)
        check("call order", task(tasks, "PlcTask")["calls"][0]["programs"] == ["PRG_Fast", "MAIN"], tasks)
        tto = (FOLDER / "Smoke" / "Smoke" / "Plc1" / "PlcTask.TcTTO").read_text("utf-8-sig")
        check("call order on disk", tto.index("<Name>PRG_Fast</Name>") < tto.index("<Name>MAIN</Name>"), tto)
        check("new task", task(tasks, "SlowTask")["calls"][0]["programs"] == ["PRG_Slow"] and task(tasks, "SlowTask")["priority"] == 25, tasks)
        await a.refused("called twice", "configure_task", ["already calls MAIN"], task="PlcTask", addPrograms=["MAIN"])
        await a.refused("only programs", "configure_task", ["is not a program"], task="PlcTask", addPrograms=["FB_Not"])
        await a.refused("not called", "configure_task", ["does not call PRG_Slow"], task="PlcTask", removePrograms=["PRG_Slow"])
        await a.refused("before unknown", "configure_task", ["does not call PRG_Slow"], task="PlcTask", addPrograms=["PRG_Slow"], before="PRG_Slow")
        await a.ok("stop calling", "configure_task", ["stop calling PRG_Fast"], task="PlcTask", removePrograms=["PRG_Fast"])
        await a.ok("builds", "compile_project", ['"succeeded"', '"errors": 0'])
        check("task file", (FOLDER / "Smoke" / "Smoke" / "Plc1" / "SlowTask.TcTTO").exists())
        check("nothing unsaved", '"unsaved"' not in await a.ok("status", "get_xae_status"))

        await a.ok("shutdown_xae", "shutdown_xae")
        for _ in range(60):  # the process lives a little longer than the call
            if shells() == others:
                break
            await asyncio.sleep(0.5)
        await a.ok("reopen", "open_project", solutionPath=str(SOLUTION))
        tasks = await tasks_of(a)
        check("kept after reopening", task(tasks, "PlcTask")["calls"][0]["programs"] == ["MAIN"] and task(tasks, "SlowTask")["cycleTime"] == "T#50MS"
              and task(tasks, "PlcTask")["cycleTime"] == "T#5MS", tasks)
        await a.ok("builds after reopening", "compile_project", ['"succeeded"', '"errors": 0'])
        await a.ok("only the cycle time", "configure_task", ["cycle time T#5MS -> T#2MS"], task="PlcTask", cycleTime="T#2MS")
        tto = (FOLDER / "Smoke" / "Smoke" / "Plc1" / "PlcTask.TcTTO").read_text("utf-8-sig")
        check("cycle time in the PLC task file", "<CycleTime>2000</CycleTime>" in tto and "<Priority>21</Priority>" in tto, tto)
        check("priority kept", task(await tasks_of(a), "PlcTask")["priority"] == 21)
        await a.ok("shutdown_xae again", "shutdown_xae")
        for _ in range(60):  # the process lives a little longer than the call
            if shells() == others:
                break
            await asyncio.sleep(0.5)
        await a.ok("reopen again", "open_project", solutionPath=str(SOLUTION))
        tasks = await tasks_of(a)
        check("the PLC task is still linked", task(tasks, "PlcTask")["calls"][0]["programs"] == ["MAIN"] and len(tasks) == 2, tasks)
        await a.ok("builds after the second reopening", "compile_project", ['"succeeded"', '"errors": 0'])
        await a.ok("shutdown_xae at the end", "shutdown_xae")
        for _ in range(60):
            if shells() == others:
                break
            await asyncio.sleep(0.5)
    check("only the XAE of this test has ended", shells() == others, shells())
    finish()


asyncio.run(main())
