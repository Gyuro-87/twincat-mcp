"""Live smoke test of milestone M5 over real MCP stdio: search, add, describe and remove libraries.

Needs Windows, TwinCAT XAE with Tc2_MC2 installed (part of every XAE), git, Python with `mcp` and `pywin32`.
Another XAE may stay open; it is not touched.

    python dev/smoke/smoke_library.py <twincat-mcp.exe> <empty folder>

Everything happens in a new project below the folder. Nothing is activated or downloaded.
"""
import asyncio
import pathlib
import subprocess
import sys

from smoke_common import Server, check, finish, git, shells

SERVER, FOLDER = sys.argv[1], pathlib.Path(sys.argv[2]).resolve()
PLCPROJ = FOLDER / "Smoke" / "Smoke" / "Plc1" / "Plc1.plcproj"


async def main():
    if any(FOLDER.iterdir()):
        sys.exit("The folder must be empty.")
    others = shells()
    subprocess.run(["git", "init", "-q", str(FOLDER)], check=True)
    (FOLDER / ".gitignore").write_text(".vs/\n*.~u\n_Boot/\n_CompileInfo/\n")
    async with Server(SERVER) as a:
        await a.ok("create_project", "create_project", directory=str(FOLDER), name="Smoke")
        await a.ok("first build", "compile_project", ['"succeeded"'])
        await a.ok("save", "save_project")
        git(FOLDER, "add", "-A")
        git(FOLDER, "-c", "user.name=smoke", "-c", "user.email=smoke@localhost", "commit", "-q", "-m", "base")

        print(await a.ok("installed libraries", "search_libraries", ["Tc2_MC2, ", "Tc2_Standard, ", "[referenced]"], query="Tc2_"))
        await a.ok("nothing found", "search_libraries", ["No installed library"], query="NoSuchLibraryXyz")
        await a.refused("bad scope", "search_libraries", ["scope"], query="x", scope="everything")
        await a.refused("contents need a reference", "get_library_info", ["not referenced", "search_libraries"], library="Tc2_MC2")

        print(await a.ok("add_library", "add_library", ["Added and saved", "Tc2_MC2, * (Beckhoff Automation GmbH) -> Tc2_MC2, 3."], library="Tc2_MC2"))
        diff = git(FOLDER, "diff", "--", str(PLCPROJ))
        removed = [l for l in diff.splitlines() if l.startswith("-") and not l.startswith("---")]
        check("only the new reference in the .plcproj", "Tc2_MC2" in diff and not removed, diff)
        check("namespace written like the XAE dialog", "<Namespace>Tc2_MC2</Namespace>" in diff, diff)
        check("saved to disk", "Plc1.plcproj" in git(FOLDER, "status", "--short"), git(FOLDER, "status", "--short"))
        await a.refused("added twice", "add_library", ["already referenced", "Nothing was changed"], library="tc2_mc2")
        await a.refused("unknown library", "add_library", ["No installed library", "Nothing was changed"], library="Tc2_NoSuchLib")
        await a.refused("version not installed", "add_library", ["not installed", "Nothing was changed"], library="Tc2_Utilities", version="0.0.0.1")
        await a.ok("not left behind", "list_project_libraries", ["Tc2_MC2"])
        _, text = await a.call("list_project_libraries")
        check("failed add left nothing", "Tc2_Utilities" not in text, text)

        info = await a.ok("library contents", "get_library_info", ["function_block", "MC_MoveAbsolute", "not available"], library="Tc2_MC2")
        print(info[:600])
        print(await a.ok("one element", "get_library_info", ["FUNCTION_BLOCK MC_MoveAbsolute", "VAR_IN_OUT", "Axis : AXIS_REF;", "Execute : BOOL;"],
                         library="Tc2_MC2", element="mc_moveabsolute"))
        await a.ok("a function", "get_library_info", ["FUNCTION F_AxisCamDataQueued : BOOL"], library="Tc2_MC2", element="F_AxisCamDataQueued")
        await a.refused("unknown element", "get_library_info", ["has no"], library="Tc2_MC2", element="MC_Nothing")
        print(await a.ok("search referenced", "search_libraries", ["Tc2_MC2 | function_block | MC_MoveAbsolute"], query="MoveAbsolute", scope="referenced"))

        await a.ok("use it", "set_pou_code", path="MAIN", declaration="PROGRAM MAIN\nVAR\n\tmover : MC_MoveAbsolute;\n\taxis : AXIS_REF;\nEND_VAR\n",
                   implementation="mover(Axis := axis, Execute := TRUE, Position := 10);\n")
        await a.ok("builds with the library", "compile_project", ['"succeeded"', '"errors": 0'])

        print(await a.ok("remove_library", "remove_library", ["Removed and saved", "Plc1/POUs/MAIN | declaration:3 | mover : MC_MoveAbsolute;",
                                                              "Plc1/POUs/MAIN | declaration:4 | axis : AXIS_REF;"], library="Tc2_MC2"))
        _, text = await a.call("list_project_libraries")
        check("gone", "Tc2_MC2" not in text, text)
        await a.ok("build shows the missing names", "compile_project", ['"failed"', "MC_MoveAbsolute"])
        await a.refused("remove twice", "remove_library", ["not referenced"], library="Tc2_MC2")
        await a.ok("code back", "set_pou_code", path="MAIN", declaration="PROGRAM MAIN\nVAR\nEND_VAR\n", implementation="")
        await a.ok("builds again", "compile_project", ['"succeeded"'])
        diff = git(FOLDER, "diff", "--", str(PLCPROJ))
        check("the .plcproj is as before, apart from XAE's own entries", "Tc2_MC2" not in diff, diff)

        await a.ok("shutdown_xae", "shutdown_xae")
        for _ in range(60):
            if shells() == others:
                break
            await asyncio.sleep(0.5)
    check("only the XAE of this test has ended", shells() == others, shells())
    finish()


asyncio.run(main())
