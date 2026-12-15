"""Live smoke test of milestone M1 over real MCP stdio: session, dialogs, read tools.

Needs Windows, TwinCAT XAE, Python with `mcp` and `pywin32`. Use a THROWAWAY solution under git only, and have no XAE running.
The solution must contain FB_Pump with a method Reset and a second object with a member Reset.

    python dev/smoke/smoke_read.py <twincat-mcp.exe> <throwaway.sln>

Nothing is written to the project. Two dialogs are opened in XAE and closed again by this script (never by the server).
"""
import asyncio
import json
import pathlib
import sys
import tempfile

from smoke_common import Server, check, close_dialog, close_xae, finish, git, open_dialog, shells

SERVER, SOLUTION = sys.argv[1], str(pathlib.Path(sys.argv[2]).resolve())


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

    before = git(pathlib.Path(SOLUTION).parent, "status", "--short")
    async with Server(SERVER) as a:
        tools = (await a.session.list_tools()).tools
        print(f"{len(tools)} tools")
        resources = sorted(str(r.uri) for r in (await a.session.list_resources()).resources)
        check("two guides", resources == ["twincat://guide/st-dialect", "twincat://guide/workflow"], resources)
        guide = await a.session.read_resource("twincat://guide/st-dialect")
        check("guide is readable", "DINT_TO_INT" in guide.contents[0].text)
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
            async with Server(SERVER) as other:
                await other.refused(f"{kind}: a new server does not start a second XAE", "open_project", ["does not answer"], solutionPath=SOLUTION)
            check(f"{kind}: one XAE", shells() == [pid], shells())
            close_dialog(pid, helper)
            await a.ok(f"{kind}: works again after closing", "get_pou_code", ["PROGRAM MAIN"], path="MAIN")

        async with Server(SERVER) as b:
            await b.ok("second server adopts on first read", "get_pou_code", ["PROGRAM MAIN"], path="MAIN")
            status = json.loads(await b.ok("adopted, not owned", "get_xae_status", ['"startedByServer": false']))
            check("same process", status["connection"]["processId"] == pid)
            await b.refused("adopted XAE is not closed", "shutdown_xae", ["started by the user"])
        async with Server(SERVER, "--solution", str(pathlib.Path(SOLUTION).with_name("other.sln"))) as bound:
            await bound.refused("bound server refuses another solution", "open_project", ["bound to"], solutionPath=SOLUTION)
        check("XAE survives the end of a server", shells() == [pid], shells())

        await a.ok("shutdown_xae of the own instance", "shutdown_xae")
        for _ in range(60):
            if not shells():
                break
            await asyncio.sleep(0.5)
        check("XAE has ended", not shells(), shells())

    async with Server(SERVER) as d:
        await d.ok("second start", "open_project", solutionPath=SOLUTION)
        started = shells()
    await asyncio.sleep(3)
    check("a started XAE survives the end of its server", len(started) == 1 and shells() == started, shells())
    close_xae()

    async with Server(SERVER, "--no-launch") as c:
        await c.refused("--no-launch", "open_project", ["--no-launch"], solutionPath=SOLUTION)
        check("nothing was started", not shells())

    check("the project is unchanged", git(pathlib.Path(SOLUTION).parent, "status", "--short") == before, git(pathlib.Path(SOLUTION).parent, "status", "--short"))
    finish()


asyncio.run(main())
