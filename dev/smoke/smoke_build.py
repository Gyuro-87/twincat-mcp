"""Live smoke test of milestone M3 over real MCP stdio: build, and one error per kind of object at a known place.

Needs Windows, TwinCAT XAE, git, Python with `mcp` and `pywin32`. Another XAE may stay open; it is not touched.

    python dev/smoke/smoke_build.py <twincat-mcp.exe> <empty folder>

Everything happens in a new project below the folder. Nothing is activated or downloaded.
"""
import asyncio
import json
import pathlib
import subprocess
import sys

from smoke_common import Server, check, finish, shells

SERVER, FOLDER = sys.argv[1], pathlib.Path(sys.argv[2]).resolve()
WARNING = "TYPE E_E :\n(\n\tone := 0,\n\ttwo := 0\n);\nEND_TYPE\n"  # two values the same
BLOCK = "FUNCTION_BLOCK FB_E\nVAR\n\ta : INT;\nEND_VAR\nVAR CONSTANT\n\tc : INT := {};\nEND_VAR\n"

# path, section, line, good text, bad text. The bad name is unique, so the message is found by it.
CASES = [
    ("Plc1/POUs/FB_E", "declaration", 6, BLOCK.format(1), BLOCK.format("badConst")),
    ("Plc1/POUs/FB_E", "implementation", 3, "a := 1;\n\na := 2;\n", "a := 1;\n\na := badBody;\n"),
    ("Plc1/POUs/FB_E/Go", "declaration", 3, "METHOD PUBLIC Go : BOOL\nVAR\n\tx : INT;\nEND_VAR\n", "METHOD PUBLIC Go : BOOL\nVAR\n\tx : badMethodType;\nEND_VAR\n"),
    ("Plc1/POUs/FB_E/Go", "implementation", 2, "a := 1;\nGo := TRUE;\n", "a := 1;\nGo := badMethod;\n"),
    ("Plc1/POUs/FB_E/Act", "implementation", 2, "a := 1;\na := 2;\n", "a := 1;\na := badAction;\n"),
    ("Plc1/POUs/FB_E/Level/Get", "implementation", 2, "a := 1;\nLevel := a;\n", "a := 1;\nLevel := badGet;\n"),
    ("Plc1/POUs/FB_E/Level/Set", "implementation", 1, "a := Level;\n", "a := badSet;\n"),
    ("Plc1/POUs/F_E", "implementation", 1, "F_E := 1;\n", "F_E := badFunction;\n"),
    ("Plc1/GVLs/GVL_E", "declaration", 3, "{attribute 'qualified_only'}\nVAR_GLOBAL\n\tg : INT;\nEND_VAR\n", "{attribute 'qualified_only'}\nVAR_GLOBAL\n\tg : badGlobal;\nEND_VAR\n"),
    ("Plc1/DUTs/ST_E", "declaration", 4, "TYPE ST_E :\nSTRUCT\n\tx : INT;\n\ty : INT;\nEND_STRUCT\nEND_TYPE\n", "TYPE ST_E :\nSTRUCT\n\tx : INT;\n\ty : badField;\nEND_STRUCT\nEND_TYPE\n"),
    ("Plc1/DUTs/E_E", "declaration", 4, "TYPE E_E :\n(\n\tone := 0,\n\ttwo := 1\n);\nEND_TYPE\n", "TYPE E_E :\n(\n\tone := 0,\n\ttwo := badEnum\n);\nEND_TYPE\n"),
    ("Plc1/POUs/MAIN", "implementation", 4, "\n\nfb();\nfb.Act();\nfb.Go();\nfb.Level := fb.Level;\nGVL_E.g := F_E();\ne := E_E.one;\n",
     "\n\nfb();\nfb.badCall();\nfb.Go();\nfb.Level := fb.Level;\nGVL_E.g := F_E();\ne := E_E.one;\n"),
]


async def write(server, bad):
    for path, section, _, good, broken in CASES:
        failed, text = await server.call("set_pou_code", path=path, **{section: broken if bad else good})
        if failed:
            check(f"write {path} {section}", False, text)


def places(report):
    return {(m.get("object"), m.get("section"), m.get("line")) for m in report["messages"]}


async def main():
    if any(FOLDER.iterdir()):
        sys.exit("The folder must be empty.")
    others = shells()
    subprocess.run(["git", "init", "-q", str(FOLDER)], check=True)
    async with Server(SERVER) as a:
        await a.ok("create_project", "create_project", directory=str(FOLDER), name="Smoke")
        await a.refused("no build yet", "get_compile_messages", ["compile_project"])
        text = await a.ok("new project builds", "compile_project", ['"succeeded"'])
        first = json.loads(text[text.index("{"):])  # a note about git may come first
        check("no messages", first["errors"] == 0 and first["messages"] == [], first)

        await a.ok("function", "create_pou", path="Plc1/POUs/F_E", type="function", returnType="INT")
        await a.ok("gvl", "create_gvl", path="Plc1/GVLs/GVL_E")
        await a.ok("struct", "create_dut", path="Plc1/DUTs/ST_E", type="struct")
        await a.ok("enum", "create_dut", path="Plc1/DUTs/E_E", type="enum")
        await a.ok("block", "create_or_replace_pou", path="Plc1/POUs/FB_E", type="function_block", declaration=BLOCK.format(1), members=[
            dict(kind="method", name="Go", declaration="METHOD PUBLIC Go : BOOL\n"),
            dict(kind="action", name="Act", implementation=""),
            dict(kind="property", name="Level", declaration="PROPERTY PUBLIC Level : INT\n", getImplementation="", setImplementation="")])
        await a.ok("MAIN", "set_pou_code", path="MAIN", declaration="PROGRAM MAIN\nVAR\n\tfb : FB_E;\n\te : E_E;\n\tstE : ST_E;\nEND_VAR\n")
        await write(a, bad=False)
        await a.ok("all kinds build clean", "compile_project", ['"succeeded"', '"errors": 0'])
        print(await a.ok("up to date", "compile_project", ['"succeeded"']))

        await write(a, bad=True)
        text = await a.ok("build with errors", "compile_project", ['"failed"'])
        print(text)
        report = json.loads(text)
        found = places(report)
        for path, section, line, _, _ in CASES:
            check(f"{path} {section}:{line}", (path, section, line) in found, sorted(map(str, found)))
        check("every message has a place", all(m.get("line") for m in report["messages"]), [m for m in report["messages"] if not m.get("line")])
        check("count matches", report["errors"] == sum(m["severity"] == "error" for m in report["messages"]))
        again = json.loads(await a.ok("messages again", "get_compile_messages", ['"stale": false']))
        check("same messages", again["messages"] == report["messages"])
        part = json.loads(await a.ok("messages of one object", "get_compile_messages", path="FB_E/Level"))
        check("only its members", part["messages"] and all(m["object"].startswith("Plc1/POUs/FB_E/Level/") for m in part["messages"]), part["messages"])

        outcomes = [json.loads((await a.call("compile_project"))[1])["errors"] for _ in range(20)]
        check("repeated builds never lose the messages", set(outcomes) == {report["errors"]}, outcomes)

        await write(a, bad=False)
        await a.ok("stale after the fix", "get_compile_messages", ['"stale": true'])
        await a.ok("fixed project builds clean", "compile_project", ['"succeeded"', '"errors": 0'])
        await a.ok("a warning", "set_pou_code", path="Plc1/DUTs/E_E", declaration=WARNING)
        report = json.loads(await a.ok("build with a warning", "compile_project", ['"succeeded"']))
        check("warning with place", report["warnings"] == 1 and ("Plc1/DUTs/E_E", "declaration", 4) in places(report), report)
        report = json.loads(await a.ok("hidden warnings are counted", "compile_project", maxWarnings=0))
        check("an unchanged project keeps its warnings", report["warnings"] == 1 and report["hiddenWarnings"] == 1, report)

        # XAE skips compiling when the code is that of its last successful compile. After a failed build a change in
        # another object must still be compiled: here it removes the warning.
        bad, good = "a := 1;\n\na := badBody;\n", "a := 1;\n\na := 2;\n"
        await a.ok("an error", "set_pou_code", path="Plc1/POUs/FB_E", implementation=bad)
        await a.ok("a fix elsewhere", "set_pou_code", path="Plc1/DUTs/E_E", declaration=WARNING.replace("two := 0", "two := 1"))
        await a.ok("build with the error", "compile_project", ['"failed"'])
        await a.ok("error undone", "set_pou_code", path="Plc1/POUs/FB_E", implementation=good)
        report = json.loads(await a.ok("build after the undo", "compile_project", ['"succeeded"']))
        check("the change elsewhere is compiled", report["warnings"] == 0 and "notes" not in report, report)
        await a.ok("the warning back", "set_pou_code", path="Plc1/DUTs/E_E", declaration=WARNING)
        await a.ok("build with the warning", "compile_project", ['"succeeded"', '"warnings": 1'])
        await a.ok("the error again", "set_pou_code", path="Plc1/POUs/FB_E", implementation=bad)
        await a.ok("build with the error again", "compile_project", ['"failed"'])
        await a.ok("error undone again", "set_pou_code", path="Plc1/POUs/FB_E", implementation=good)
        report = json.loads(await a.ok("build after the second undo", "compile_project", ['"succeeded"']))
        check("an undone error keeps the warning of the last successful compile", report["warnings"] == 1 and "notes" not in report, report)
        async with Server(SERVER) as other:
            await other.ok("second server uses the same XAE", "open_project", solutionPath=str(FOLDER / "Smoke" / "Smoke.sln"))
            # XAE decides whether it compiles again. Either way the warning must not disappear silently.
            texts = [(await other.call("compile_project"))[1] for _ in range(5)]
            check("warning is listed or the reply says that it may be missing",
                  all("more than one enumeration" in t or "does not repeat the warnings" in t for t in texts), texts)
            print("    noted as unknown:", sum("does not repeat the warnings" in t for t in texts), "of 5")
        await a.ok("shutdown_xae", "shutdown_xae")
        for _ in range(60):
            if shells() == others:
                break
            await asyncio.sleep(0.5)
    check("only the XAE of this test has ended", shells() == others, shells())
    finish()


asyncio.run(main())
