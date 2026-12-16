"""Live smoke test of 0.4 over real MCP stdio: a solution with two PLC projects (build counts, repeated warnings, tasks).

Needs Windows, TwinCAT XAE, git, Python with `mcp` and `pywin32`. Another XAE may stay open; it is not touched.

    python dev/smoke/smoke_multi.py <twincat-mcp.exe> <empty folder>

Everything happens in a new project below the folder. The server has no tool for a second PLC project, so dev/load/xae.ps1 adds it.
Nothing is activated or downloaded.
"""
import asyncio
import json
import pathlib
import re
import subprocess
import sys

from smoke_common import Server, check, finish, shells

SERVER, FOLDER = sys.argv[1], pathlib.Path(sys.argv[2]).resolve()
HELPER = pathlib.Path(__file__).resolve().parents[1] / "load" / "xae.ps1"
PROJECT = FOLDER / "Smoke" / "Smoke"


async def main():
    if any(FOLDER.iterdir()):
        sys.exit("The folder must be empty.")
    others = shells()
    subprocess.run(["git", "init", "-q", str(FOLDER)], check=True)
    async with Server(SERVER) as a:
        async def code(plc, text):
            await a.ok(f"{plc}: {text.strip()!r}", "set_pou_code", path=f"{plc}/POUs/MAIN", implementation=text)

        async def build(name, outcome, errors, warnings, texts, not_compiled=None):
            report = json.loads(await a.ok(name, "compile_project"))
            found = [m["message"] for m in report["messages"] if m["severity"] == "warning" and m.get("object")]
            notes = " ".join(report.get("notes", []))
            check(f"{name}: {outcome}, {errors} errors, warnings {texts}",
                  (report["outcome"], report["errors"], report["warnings"], sorted(found)) == (outcome, errors, warnings, texts), report)
            check(f"{name}: not compiled without known warnings: {not_compiled}",
                  f"did not compile {not_compiled}:" in notes if not_compiled else "did not compile" not in notes, notes)
            check(f"{name}: all errors read", "could be read" not in notes, notes)

        async def tasks():
            return {t.get("name", t.get("problem")): t for t in json.loads(await a.ok("list_tasks", "list_tasks"))}

        created = await a.ok("create_project", "create_project", directory=str(FOLDER), name="Smoke")
        pid = json.loads(created[created.index("{"):])["connection"]["processId"]
        helper = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(HELPER), "-ProcessId", str(pid), "-Action", "plc", "-Name", "Plc2"],
                                capture_output=True, text=True)
        check("second PLC project", helper.returncode == 0, helper.stdout + helper.stderr)
        for plc in ("Plc1", "Plc2"):
            await a.ok(f"{plc}: variable", "set_pou_code", path=f"{plc}/POUs/MAIN", declaration="PROGRAM MAIN\nVAR\n\tn : INT;\nEND_VAR\n", implementation="n := 1;\n")

        await code("Plc2", "{warning 'W2'}\nn := 1;\n")
        await build("first build", "succeeded", 0, 1, ["W2"])
        await build("nothing changed", "succeeded", 0, 1, ["W2"])
        await code("Plc1", "{warning 'W1'}\nn := 2;\n")
        await build("only Plc1 changed", "succeeded", 0, 2, ["W1", "W2"])
        await code("Plc1", "nope := 1;\n")
        await build("error in Plc1", "failed", 2, 1, ["W2"])
        await code("Plc1", "n := 3;\n")
        await build("Plc1 corrected", "succeeded", 0, 1, ["W2"])
        await code("Plc2", "nope := 1;\n")
        await build("error in Plc2", "failed", 2, 0, [])
        report = json.loads(await a.ok("maxErrors", "get_compile_messages", maxErrors=1))
        check("one error listed, one counted", len(report["messages"]) == 1 and report["hiddenErrors"] == 1 and report["errors"] == 2, report)
        await code("Plc2", "n := 4;\n")
        await build("Plc2 corrected", "succeeded", 0, 0, [])

        found = await tasks()
        check("each PLC project in its own task", found["PlcTask"]["calls"] == [{"plcProject": "Plc1", "programs": ["MAIN"]}]
              and found["PlcTask1"]["calls"] == [{"plcProject": "Plc2", "reference": "PlcTask", "programs": ["MAIN"]}], found)
        for plc in ("Plc1", "Plc2"):
            await a.ok(f"program in {plc}", "create_pou", path=f"{plc}/POUs/PRG_More", type="program", implementation="")
        await a.refused("name taken by another task reference", "configure_task", ["Plc2 has a task reference PlcTask of its own", "runs in PlcTask1", "Nothing was changed"],
                        task="PlcTask", plcProject="Plc2", addPrograms=["Plc2/POUs/PRG_More"])
        await a.refused("the same in a dry run", "configure_task", ["runs in PlcTask1"], task="PlcTask", plcProject="Plc2", addPrograms=["Plc2/POUs/PRG_More"], dryRun=True)
        await a.refused("called already", "configure_task", ["already calls MAIN"], task="PlcTask1", plcProject="Plc2", addPrograms=["Plc2/POUs/MAIN"])
        await a.ok("call in the task of Plc2", "configure_task", ["call PRG_More before MAIN in Plc2"], task="PlcTask1", plcProject="Plc2", addPrograms=["Plc2/POUs/PRG_More"], before="MAIN")
        found = await tasks()
        check("no task was added", sorted(found) == ["PlcTask", "PlcTask1"], found)
        check("call order", found["PlcTask1"]["calls"][0]["programs"] == ["PRG_More", "MAIN"], found)
        check("in the existing task file", "PRG_More" in (PROJECT / "Plc2" / "PlcTask.TcTTO").read_text("utf-8-sig") and not (PROJECT / "Plc2" / "PlcTask1.TcTTO").exists())
        await a.ok("a task for both PLC projects", "configure_task", ["call PRG_More last in Plc1"], task="PlcTask1", plcProject="Plc1", addPrograms=["Plc1/POUs/PRG_More"])
        await a.ok("cycle time", "configure_task", ["cycle time T#10MS -> T#20MS"], task="PlcTask1", plcProject="Plc2", cycleTime="T#20MS")
        await a.ok("stop calling", "configure_task", ["stop calling PRG_More in Plc2"], task="PlcTask1", plcProject="Plc2", removePrograms=["PRG_More"])
        await a.ok("builds", "compile_project", ['"succeeded"', '"errors": 0'])
        await a.ok("shutdown_xae", "shutdown_xae")

        for _ in range(60):  # the process lives a little longer than the call
            if shells() == others:
                break
            await asyncio.sleep(0.5)
        await a.ok("reopen", "open_project", solutionPath=str(FOLDER / "Smoke" / "Smoke.sln"))
        found = await tasks()
        check("kept after reopening", sorted(found) == ["PlcTask", "PlcTask1"] and found["PlcTask"]["cycleTime"] == "T#10MS" and found["PlcTask1"]["cycleTime"] == "T#20MS"
              and sorted((c["plcProject"], c.get("reference"), c["programs"]) for c in found["PlcTask1"]["calls"]) == [("Plc1", None, ["PRG_More"]), ("Plc2", "PlcTask", ["MAIN"])], found)
        names = re.findall(r"<Task [^>]*>\s*<Name>(.*?)</Name>", (PROJECT / "Smoke.tsproj").read_text("utf-8-sig"))
        check("tasks on disk", names == ["PlcTask", "PlcTask1"], names)
        await a.ok("builds after reopening", "compile_project", ['"succeeded"', '"errors": 0'])
        files = {f"{f.parent.name}/{f.stem}": re.findall(r"<(?:CycleTime|Priority)>(\d+)<", f.read_text("utf-8-sig")) for f in PROJECT.glob("Plc*/*.TcTTO")}
        check("cycle time in both PLC projects", files == {"Plc1/PlcTask": ["10000", "20"], "Plc1/PlcTask1": ["20000", "21"], "Plc2/PlcTask": ["20000", "21"]}, files)
        await a.ok("shutdown_xae again", "shutdown_xae")
        for _ in range(60):
            if shells() == others:
                break
            await asyncio.sleep(0.5)
    check("only the XAE of this test has ended", shells() == others, shells())
    finish()


asyncio.run(main())
