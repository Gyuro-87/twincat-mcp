"""Live smoke test of milestone M7 over real MCP stdio: find_references and rename_symbol.

Needs Windows, TwinCAT XAE, git, Python with `mcp` and `pywin32`. Another XAE may stay open; it is not touched.

    python dev/smoke/smoke_refs.py <twincat-mcp.exe> <empty folder>

Everything happens in a new project below the folder. Nothing is activated or downloaded.
"""
import asyncio
import pathlib
import subprocess
import sys

from smoke_common import Server, check, finish, git, shells

SERVER, FOLDER = sys.argv[1], pathlib.Path(sys.argv[2]).resolve()

MOTOR_DECL = "FUNCTION_BLOCK FB_Motor\nVAR_OUTPUT\n\tnSpeed : INT; // nSpeed in a comment\nEND_VAR\nVAR\n\tnLocal : INT;\nEND_VAR\n"
MOTOR_IMPL = "nSpeed := nSpeed + 1;\nnLocal := nSpeed; (* nSpeed *)\n"
CALC = "FUNCTION F_Calc : INT\nVAR_INPUT\n\tnSpeed : INT;\nEND_VAR\n"
MAIN_DECL = "PROGRAM MAIN\nVAR\n\tfb : FB_Motor;\n\tn : INT;\n\tsText : STRING := 'nSpeed';\nEND_VAR\n"
MAIN_IMPL = "fb();\nn := fb.nSpeed + F_Calc(2);\n"

# rename_object and the places XAE leaves: bounds of subrange types (pilot H4)
LIM = "{attribute 'qualified_only'}\nVAR_GLOBAL CONSTANT\n\tnMax : INT := 10;\n\tnLen : INT := 20;\nEND_VAR\n"
STEP = "{attribute 'qualified_only'}\nTYPE E_Step :\n(\n\tIdle := 0,\n\tRun := 1,\n\tDone := 2\n);\nEND_TYPE\n"
# The forms of probe H9-1 (SPEC_0_6 5.1): XAE renames simple bounds and STRING lengths, leaves expressions and subranges; the new
# name starts with the old one, as in the pilot where XAE wrote it twice.
REC = "TYPE ST_Rec :\nSTRUCT\n\taF : ARRAY[0..GVL_Lim.nMax - 1] OF INT;\n\tnF : INT(0..GVL_Lim.nMax);\n\tsF : STRING(GVL_Lim.nLen);\n\taS : ARRAY[1..GVL_Lim.nMax] OF INT;\nEND_STRUCT\nEND_TYPE\n"
BUF = "TYPE T_Buf : ARRAY[0..GVL_Lim.nMax - 1] OF BYTE;\nEND_TYPE\n"
RANGE_DECL = ("PROGRAM PRG_Range\nVAR_INPUT\n\tnIn : INT(0..GVL_Lim.nMax);\n\taIn : ARRAY[0..GVL_Lim.nMax - 1] OF INT;\nEND_VAR\nVAR\n\taB : ARRAY[1..GVL_Lim.nMax] OF BOOL;\n\taE : ARRAY[0..(GVL_Lim.nMax - 1)] OF BOOL;\n\tnR : INT(0..GVL_Lim.nMax) := GVL_Lim.nMax;\n\tsTxt : STRING(GVL_Lim.nLen);\n"
              "\tnPh : INT(E_Step.Idle..E_Step.Done);\n\teS : E_Step := E_Step.Run;\n\tfbA : FB_A;\n\tfbB : FB_B;\n\tstRec : ST_Rec;\n\taBuf : T_Buf;\nEND_VAR\n")
RANGE_IMPL = "CASE eS OF\n\tE_Step.Run: nR := GVL_Lim.nMax;\nEND_CASE\nfbA.Reset();\nfbB.Reset();\n"
# A program in FBD whose body uses GVL_Limit.nMax, imported as PLCopen XML (SPEC_0_6 5.2). Invented.
FBD = """<?xml version="1.0" encoding="utf-8"?>
<project xmlns="http://www.plcopen.org/xml/tc6_0200">
  <fileHeader companyName="" productName="smoke" productVersion="1" creationDateTime="2026-12-22T00:00:00" />
  <contentHeader name="smoke"><coordinateInfo><fbd><scaling x="1" y="1" /></fbd><ld><scaling x="1" y="1" /></ld><sfc><scaling x="1" y="1" /></sfc></coordinateInfo></contentHeader>
  <types><dataTypes /><pous>
    <pou name="PRG_Fbd" pouType="program">
      <interface><localVars><variable name="nOut"><type><INT /></type></variable></localVars></interface>
      <body><FBD>
        <inVariable localId="1" height="20" width="120"><position x="0" y="0" /><connectionPointOut /><expression>GVL_Limit.nMax</expression></inVariable>
        <outVariable localId="2" height="20" width="60"><position x="200" y="0" /><connectionPointIn><connection refLocalId="1" /></connectionPointIn><expression>nOut</expression></outVariable>
      </FBD></body>
    </pou>
  </pous></types>
  <instances><configurations /></instances>
</project>
"""
RESET = [{"kind": "method", "name": "Reset", "declaration": "METHOD Reset : BOOL\n", "implementation": "Reset := TRUE;\n"}]


async def main():
    if any(FOLDER.iterdir()):
        sys.exit("The folder must be empty.")
    others = shells()
    subprocess.run(["git", "init", "-q", str(FOLDER)], check=True)
    (FOLDER / ".gitignore").write_text(".vs/\n*.~u\n_Boot/\n_CompileInfo/\n")
    async with Server(SERVER) as a:
        await a.ok("create_project", "create_project", directory=str(FOLDER), name="Smoke")
        await a.ok("FB_Motor", "create_or_replace_pou", path="Plc1/POUs/FB_Motor", type="function_block", declaration=MOTOR_DECL, implementation=MOTOR_IMPL)
        await a.ok("F_Calc", "create_or_replace_pou", path="Plc1/POUs/F_Calc", type="function", declaration=CALC, implementation="F_Calc := nSpeed * 2;\n")
        await a.ok("MAIN", "set_pou_code", path="MAIN", declaration=MAIN_DECL, implementation=MAIN_IMPL)
        await a.ok("builds", "compile_project", ['"succeeded"', '"errors": 0'])

        text = await a.ok("find_references", "find_references", ["6 lines in 3 objects", "Plc1/POUs/FB_Motor | declaration:3 | nSpeed : INT; // nSpeed in a comment",
                                                                 "Plc1/POUs/MAIN | implementation:2 |", "Plc1/POUs/F_Calc | implementation:1 |"], name="NSPEED")
        print(text)
        check("comments and strings are not hits", "declaration:5" not in text, text)
        await a.ok("scope", "find_references", ["3 lines in 1 objects"], name="nSpeed", scope=["FB_Motor"])
        print(await a.ok("a program", "find_references", ["called by task Plc1/PlcTask", "object Plc1/POUs/MAIN (program)"], name="MAIN"))
        await a.refused("not an identifier", "find_references", ["not a valid IEC identifier"], name="n Speed")

        await a.refused("object name", "rename_symbol", ["Use rename_object"], oldName="FB_Motor", newName="FB_Drive", dryRun=False)
        await a.refused("keyword", "rename_symbol", ["keyword or operator"], oldName="nSpeed", newName="MOVE")
        await a.refused("clash", "rename_symbol", ["nLocal already occurs"], oldName="nSpeed", newName="nLocal", scope=["FB_Motor"])
        await a.refused("object as new name", "rename_symbol", ["already the name of Plc1/POUs/F_Calc"], oldName="nSpeed", newName="F_Calc")

        plan = await a.ok("dry run", "rename_symbol", ["Dry run", "5 occurrences in 2 objects would become nRate", "expectedCount=5"],
                          oldName="nSpeed", newName="nRate", scope=["FB_Motor", "MAIN"])
        print(plan)
        check("F_Calc is not in the plan", "F_Calc |" not in plan, plan)
        check("dry run is the default", "nRate" not in await a.ok("unchanged", "get_pou_code", path="FB_Motor"))
        await a.refused("count changed", "rename_symbol", ["Run the dry run again"], oldName="nSpeed", newName="nRate", scope=["FB_Motor", "MAIN"], dryRun=False, expectedCount=4)
        print(await a.ok("rename", "rename_symbol", ["Renamed and saved: 5 occurrences"], oldName="nSpeed", newName="nRate", scope=["FB_Motor", "MAIN"],
                         dryRun=False, expectedCount=5))
        motor = await a.ok("block", "get_pou_code", ["nRate : INT; // nSpeed in a comment", "nRate := nRate + 1;", "nLocal := nRate; (* nSpeed *)"], path="FB_Motor")
        await a.ok("caller", "get_pou_code", ["n := fb.nRate + F_Calc(2);", "sText : STRING := 'nSpeed';"], path="MAIN")
        await a.ok("outside the scope unchanged", "get_pou_code", ["nSpeed : INT;", "F_Calc := nSpeed * 2;"], path="F_Calc")
        await a.ok("builds after the rename", "compile_project", ['"succeeded"', '"errors": 0'])
        check("nothing unsaved", '"unsaved"' not in await a.ok("status", "get_xae_status"))

        await a.ok("constants", "create_gvl", path="Plc1/GVLs/GVL_Lim", declaration=LIM)
        await a.ok("enum", "create_dut", path="Plc1/DUTs/E_Step", type="enum", declaration=STEP)
        await a.ok("structure", "create_dut", path="Plc1/DUTs/ST_Rec", type="struct", declaration=REC)
        await a.ok("alias", "create_dut", path="Plc1/DUTs/T_Buf", type="alias", declaration=BUF)
        for name in ("FB_A", "FB_B"):
            await a.ok(f"{name} with Reset", "create_or_replace_pou", path=f"Plc1/POUs/{name}", type="function_block",
                       declaration=f"FUNCTION_BLOCK {name}\nVAR\nEND_VAR\n", implementation="", members=RESET)
        await a.ok("ranges", "create_or_replace_pou", path="Plc1/POUs/PRG_Range", type="program", declaration=RANGE_DECL, implementation=RANGE_IMPL)
        await a.ok("called", "set_pou_code", path="MAIN", implementation=MAIN_IMPL.replace("fb.nSpeed", "fb.nRate") + "PRG_Range();\n")
        await a.ok("builds with ranges", "compile_project", ['"errors": 0'])
        text = await a.ok("rename a variable list", "rename_object", ["Renamed to Plc1/GVLs/GVL_Limit", "Also corrected, after saving everything", "in bounds of arrays and subrange types",
                                                                       "Plc1/POUs/PRG_Range", "Plc1/DUTs/ST_Rec", "Plc1/DUTs/T_Buf"],
                          path="GVL_Lim", newName="GVL_Limit")
        print(text)
        check("no warning when nothing is left", "WARNING" not in text, text)
        await a.ok("rename an enumeration", "rename_object", ["in bounds of arrays and subrange types"], path="E_Step", newName="E_Phase")
        await a.ok("ranges renamed", "get_pou_code", ["nR : INT(0..GVL_Limit.nMax) := GVL_Limit.nMax;", "aB : ARRAY[1..GVL_Limit.nMax]", "aE : ARRAY[0..(GVL_Limit.nMax - 1)] OF BOOL;",
                                                      "nPh : INT(E_Phase.Idle..E_Phase.Done);", "nIn : INT(0..GVL_Limit.nMax);", "aIn : ARRAY[0..GVL_Limit.nMax - 1] OF INT;", "sTxt : STRING(GVL_Limit.nLen);"], path="PRG_Range")
        await a.ok("structure renamed", "get_pou_code", ["aF : ARRAY[0..GVL_Limit.nMax - 1] OF INT;", "nF : INT(0..GVL_Limit.nMax);", "sF : STRING(GVL_Limit.nLen);", "aS : ARRAY[1..GVL_Limit.nMax] OF INT;"], path="ST_Rec")
        await a.ok("alias renamed", "get_pou_code", ["TYPE T_Buf : ARRAY[0..GVL_Limit.nMax - 1] OF BYTE;"], path="T_Buf")
        for name in ("PRG_Range", "ST_Rec", "T_Buf"):
            code = await a.ok(f"{name}: no old and no doubled name", "get_pou_code", path=name)
            check(f"{name} is clean", "GVL_Lim." not in code and "GVL_Limit.GVL_Limit" not in code, code)
        await a.ok("builds after both", "compile_project", ['"errors": 0'])

        # Graphical bodies are searched as text in their saved files (SPEC_0_6 5.2).
        xml = FOLDER / "fbd.xml"
        xml.write_text(FBD, encoding="utf-8")
        await a.ok("import an FBD program", "import_plcopen", ["Imported and saved"], file=str(xml))
        xml.unlink()
        await a.ok("builds with FBD", "compile_project", ['"errors": 0'])
        git(FOLDER, "add", "-A")
        git(FOLDER, "commit", "-q", "-m", "fbd")
        text = await a.ok("found in a graphical body", "find_references", ["GVL_Limit found as text in graphical bodies, not changed: Plc1/PRG_Fbd (1)",
                                                                            "comment or the title of a network"], name="GVL_Limit")
        print(text)
        text = await a.refused("rename_symbol refuses a graphical hit", "rename_symbol", ["nMax found as text in graphical bodies", "Plc1/PRG_Fbd (1)", "scope without these objects", "nothing was changed"],
                               oldName="nMax", newName="nTop")
        await a.ok("scope without the FBD", "rename_symbol", ["Dry run"], oldName="nMax", newName="nTop", scope=["GVL_Limit", "PRG_Range"])
        text = await a.ok("rename a method", "rename_object", ["WARNING: Reset is still in the code", "another symbol with the same name", "fbB.Reset();"], path="FB_A/Reset", newName="Clear")
        check("the warning comes first", text.startswith("WARNING"), text[:300])
        await a.ok("builds after the method", "compile_project", ['"errors": 0'])
        git(FOLDER, "add", "-A")
        git(FOLDER, "commit", "-q", "-m", "method")

        # Does XAE rename a use in an FBD body? Either way the reply must say what is there (new XAE fact for PROBES).
        text = await a.ok("rename the list used in FBD", "rename_object", ["Renamed to Plc1/GVLs/GVL_Top"], path="GVL_Limit", newName="GVL_Top")
        print(text)
        if "WARNING" in text:
            check("the FBD hit is named", "Plc1/PRG_Fbd (1)" in text, text)
        else:
            check("the FBD body was searched", "not in the 1 graphical bodies" in text, text)
            await a.ok("builds after the FBD rename", "compile_project", ['"errors": 0'])

        await a.ok("shutdown_xae", "shutdown_xae")
        for _ in range(60):
            if shells() == others:
                break
            await asyncio.sleep(0.5)
    check("only the XAE of this test has ended", shells() == others, shells())
    finish()


asyncio.run(main())
