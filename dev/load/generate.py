"""Writes the PLC code of a load test project into the files of a project that create_project has made.

The size follows from the number of EtherCAT terminals. Everything is computed, nothing is random, so the expected counts are known.
"""
import re
import uuid

PATTERN = ("EL1008", "EL2008", "EL1008", "EL3064", "EL1008", "EL2008", "EL4004", "EL1008", "EL2008", "EL3064")
PRODUCT = {"EL1008": "EL1008-0000-0017", "EL2008": "EL2008-0000-0017", "EL3064": "EL3064-0000-0018", "EL4004": "EL4004-0000-0017"}
PER_COUPLER, PER_GVL = 25, 8


class Plan:
    """Sizes and names for a number of terminals."""

    def __init__(self, terminals):
        self.terminals = terminals
        self.units = terminals            # function blocks FB_Unit_0001...
        self.functions = terminals // 5
        self.programs = max(2, terminals // 20)
        self.duts = terminals // 4
        self.axes = terminals // 4        # instances of FB_Axis with I/O variables inside the block
        self.kbus = max(2, terminals // 10)
        self.variables, self.links = [], []   # (name in the process image, terminal, channel, direction)
        self.gvls = {}
        for k in range(terminals):
            self._terminal(k)

    def kind(self, k):
        return PATTERN[k % len(PATTERN)]

    def terminal_name(self, k):
        return f"Term {k + 1} ({self.kind(k)})"

    def _terminal(self, k):
        kind, gvl = self.kind(k), f"GVL_IO_{k // PER_GVL:03}"
        lines = self.gvls.setdefault(gvl, [])
        output = kind in ("EL2008", "EL4004")
        area = "Outputs" if output else "Inputs"
        at = "AT %Q*" if output else "AT %I*"
        digital = kind in ("EL1008", "EL2008")
        count = 8 if digital else 4
        if digital and k % 3 == 0:
            base = f"aD_{k:04}"
            lines.append(f"\t{base} {at} : ARRAY[0..7] OF BOOL; // tömb, {self.terminal_name(k)}")
            names = [f"{base}[{c}]" for c in range(count)]
            self.variables.append(f"{gvl}.{base}")
        elif kind == "EL3064":
            base = f"stA_{k:04}"
            lines.append(f"\t{base} {at} : ST_AnalogIn; // struktúra")
            names = [f"{base}^nValue{c + 1}" for c in range(count)]
            self.variables.append(f"{gvl}.{base}")
        else:
            prefix, data = ("bD", "BOOL") if digital else ("nA", "INT")
            names = [f"{prefix}_{k:04}_{c}" for c in range(count)]
            lines.extend(f"\t{n} {at} : {data}; // őrző jel {c + 1}" for c, n in enumerate(names))
            self.variables.extend(f"{gvl}.{n}" for n in names)
        channel = {"EL1008": "Channel {}^Input", "EL2008": "Channel {}^Output", "EL3064": "AI Standard Channel {}^Value",
                   "EL4004": "AO Outputs Channel {}^Analog output"}[kind]
        for c, name in enumerate(names):
            if (k + c) % 9 < 5:
                self.links.append((f"TIPC^Plc1^Plc1 Instance^PlcTask {area}^{gvl}.{name}", k, channel.format(c + 1)))

    @property
    def axis_variables(self):
        return [f"PRG_Axis.fbAxis_{i:03}.{v}" for i in range(self.axes) for v in ("bSensor", "nTarget")]

    def terminal_lines(self):
        for k in range(self.terminals):
            if k % PER_COUPLER == 0:
                yield f"Coupler {k // PER_COUPLER + 1} (EK1100)\tEK1100-0000-0017"
            yield f"{self.terminal_name(k)}\t{PRODUCT[self.kind(k)]}"


def _dut(name, text):
    return f'<DUT Name="{name}" Id="{{{uuid.uuid4()}}}"><Declaration><![CDATA[{text}]]></Declaration></DUT>', "TcDUT"


def _gvl(name, lines):
    text = "{attribute 'qualified_only'}\nVAR_GLOBAL\n" + "\n".join(lines) + "\nEND_VAR\n"
    return f'<GVL Name="{name}" Id="{{{uuid.uuid4()}}}"><Declaration><![CDATA[{text}]]></Declaration></GVL>', "TcGVL"


def _code(declaration, body):
    return f"<Declaration><![CDATA[{declaration}]]></Declaration><Implementation><ST><![CDATA[{body}]]></ST></Implementation>"


def _pou(name, declaration, body, members=""):
    return f'<POU Name="{name}" Id="{{{uuid.uuid4()}}}" SpecialFunc="None">{_code(declaration, body)}{members}</POU>', "TcPOU"


def _unit(i, prefix, duts):
    name = f"{prefix}Unit_{i:04}"
    leaf = i % 10 == 0
    sub = f"{prefix}Unit_{i - i % 10:04}"
    declaration = (
        f"// Egység {i}: őrző űrlap árvíztűrő\nFUNCTION_BLOCK {name}\nVAR_INPUT\n\tbEnable : BOOL;\n\tfSetpoint : REAL;\n\tstConfig : {prefix}Config_{i % duts:03};\nEND_VAR\n"
        "VAR_OUTPUT\n\tbReady : BOOL;\n\tfActual : REAL;\nEND_VAR\nVAR\n\tnState : INT;\n\taBuffer : ARRAY[0..15] OF REAL;\n\tnIndex : INT;\n\tfSum : REAL;\n\ttonDelay : TON;\n"
        + ("" if leaf else f"\tfbSub : {sub};\n") + "END_VAR\n")
    body = (
        "// Állapotgép\nCASE nState OF\n\t0: // várakozás\n\t\tIF bEnable THEN\n\t\t\tnState := 10;\n\t\tEND_IF\n"
        "\t10: // indulás\n\t\ttonDelay(IN := TRUE, PT := stConfig.tDelay);\n\t\tIF tonDelay.Q THEN\n\t\t\ttonDelay(IN := FALSE);\n\t\t\tnState := 20;\n\t\tEND_IF\n"
        "\t20: // üzem\n\t\tIF NOT bEnable THEN\n\t\t\tnState := 0;\n\t\tEND_IF\nEND_CASE\n\nfSum := 0;\nFOR nIndex := 0 TO 15 DO\n\tfSum := fSum + aBuffer[nIndex];\nEND_FOR\n"
        "fActual := Compute(fSum / 16.0) * stConfig.fGain;\nbReady := nState = 20;\n"
        + ("" if leaf else "fbSub(bEnable := bReady, fSetpoint := fActual);\n"))
    members = (
        f'<Method Name="Compute" Id="{{{uuid.uuid4()}}}">' + _code("METHOD Compute : REAL\nVAR_INPUT\n\tfIn : REAL;\nEND_VAR\n", "Compute := LIMIT(0.0, fIn + fSetpoint, 100.0);\n") + "</Method>"
        f'<Method Name="Reset" Id="{{{uuid.uuid4()}}}">' + _code("METHOD Reset : BOOL\n", "nState := 0; // visszaállítás\nfSum := 0;\nReset := TRUE;\n") + "</Method>"
        f'<Property Name="State" Id="{{{uuid.uuid4()}}}"><Declaration><![CDATA[PROPERTY State : INT\n]]></Declaration>'
        f'<Get Name="Get" Id="{{{uuid.uuid4()}}}">' + _code("VAR\nEND_VAR\n", "State := nState;\n") + "</Get></Property>")
    return _pou(name, declaration, body, members)


def _write(plc, objects, main_declaration, main_body):
    """objects: (folder, name, (xml, extension))."""
    project = plc / f"{plc.name}.plcproj"
    compiled, folders = [], set()
    for folder, name, (xml, extension) in objects:
        directory = plc / folder.replace("\\", "/")
        directory.mkdir(parents=True, exist_ok=True)
        text = f'<?xml version="1.0" encoding="utf-8"?>\n<TcPlcObject Version="1.1.0.1" ProductVersion="3.1.4024.16">{xml}</TcPlcObject>'
        (directory / f"{name}.{extension}").write_bytes(b"\xef\xbb\xbf" + text.replace("\n", "\r\n").encode("utf-8"))
        compiled.append(f'    <Compile Include="{folder}\\{name}.{extension}">\n      <SubType>Code</SubType>\n    </Compile>\n')
        parts = folder.split("\\")
        folders.update("\\".join(parts[:n]) for n in range(1, len(parts) + 1))
    text = project.read_text(encoding="utf-8-sig")
    folders -= set(re.findall(r'<Folder Include="([^"]+)"', text))
    text = text.replace('    <Compile Include="PlcTask.TcTTO">', "".join(compiled) + '    <Compile Include="PlcTask.TcTTO">', 1)
    text = text.replace('    <Folder Include="POUs" />', "".join(f'    <Folder Include="{f}" />\n' for f in sorted(folders)) + '    <Folder Include="POUs" />', 1)
    assert text.count("<Compile ") == len(objects) + 2, "unexpected .plcproj"
    project.write_text(text, encoding="utf-8")
    main = plc / "POUs" / "MAIN.TcPOU"
    text = main.read_text(encoding="utf-8-sig")
    text = re.sub(r"(<Declaration><!\[CDATA\[).*?(\]\]>)", lambda m: m[1] + main_declaration + m[2], text, count=1, flags=re.S)
    text = re.sub(r"(<ST><!\[CDATA\[).*?(\]\]>)", lambda m: m[1] + main_body + m[2], text, count=1, flags=re.S)
    main.write_text(text, encoding="utf-8-sig")
    return len(objects) + 1


def _config(name):
    return _dut(name, f"TYPE {name} :\nSTRUCT\n\tfGain : REAL := 1.0; // erősítés\n\ttDelay : TIME := T#2S;\n\tnLimit : INT := 100;\nEND_STRUCT\nEND_TYPE\n")


def plc1(plc, plan):
    objects = [("DUTs\\IO", "ST_AnalogIn", _dut("ST_AnalogIn", "TYPE ST_AnalogIn :\nSTRUCT\n" + "".join(f"\tnValue{c} : INT;\n" for c in range(1, 5)) + "END_STRUCT\nEND_TYPE\n"))]
    objects += [(f"DUTs\\Config\\Group_{i // 25:02}", f"FB_Config_{i:03}", _config(f"FB_Config_{i:03}")) for i in range(plan.duts)]
    objects += [("GVLs\\IO", name, _gvl(name, lines)) for name, lines in plan.gvls.items()]
    objects.append(("GVLs\\IO", "GVL_KBus", _gvl("GVL_KBus", [f"\tbK_{t:03}_{c} AT {'%I*' if t % 2 == 0 else '%Q*'} : BOOL;" for t in range(plan.kbus) for c in range(8)])))
    objects += [(f"POUs\\Units\\Area_{i // 100:02}\\Group_{i // 20:03}", f"FB_Unit_{i:04}", _unit(i, "FB_", plan.duts)) for i in range(plan.units)]
    objects += [("POUs\\Functions", f"F_Scale_{i:03}", _pou(f"F_Scale_{i:03}", f"FUNCTION F_Scale_{i:03} : REAL\nVAR_INPUT\n\tnRaw : INT;\nEND_VAR\n", f"F_Scale_{i:03} := INT_TO_REAL(nRaw) * {i + 1}.5; // skálázás\n")) for i in range(plan.functions)]
    objects.append(("POUs\\Axes", "FB_Axis", _pou("FB_Axis", "FUNCTION_BLOCK FB_Axis\nVAR\n\tbSensor AT %I* : BOOL;\n\tnTarget AT %Q* : INT;\n\tnCounter : INT;\nEND_VAR\n", "IF bSensor THEN\n\tnCounter := nCounter + 1;\nEND_IF\nnTarget := nCounter;\n")))
    objects.append(("POUs\\Axes", "PRG_Axis", _pou("PRG_Axis", "PROGRAM PRG_Axis\nVAR\n" + "".join(f"\tfbAxis_{i:03} : FB_Axis;\n" for i in range(plan.axes)) + "END_VAR\n", "".join(f"fbAxis_{i:03}();\n" for i in range(plan.axes)))))
    objects.append(("POUs\\Areas", "PRG_Slow", _pou("PRG_Slow", "PROGRAM PRG_Slow\nVAR\n\tnCycles : UDINT;\nEND_VAR\n", "nCycles := nCycles + 1;\n")))
    # One unit of ten is used by no program, like old code in a real project.
    used = [i for i in range(plan.units) if i % 10 != 9]
    for p in range(plan.programs):
        mine = used[p::plan.programs]
        objects.append(("POUs\\Areas", f"PRG_Area_{p:02}", _pou(
            f"PRG_Area_{p:02}", f"PROGRAM PRG_Area_{p:02}\nVAR\n" + "".join(f"\tfbUnit_{i:04} : FB_Unit_{i:04};\n" for i in mine) + "END_VAR\n",
            "".join(f"fbUnit_{i:04}(bEnable := TRUE, fSetpoint := F_Scale_{i % plan.functions:03}({i}));\n" for i in mine))))
    return _write(plc, objects, "PROGRAM MAIN\nVAR\nEND_VAR\n", "PRG_Axis();\n" + "".join(f"PRG_Area_{p:02}();\n" for p in range(plan.programs)))


def plc2(plc, plan):
    units, duts = max(10, plan.units // 10), max(2, plan.duts // 10)
    objects = [("DUTs\\Config", f"P2_Config_{i:03}", _config(f"P2_Config_{i:03}")) for i in range(duts)]
    objects += [("POUs\\Units", f"P2_Unit_{i:04}", _unit(i, "P2_", duts)) for i in range(units)]
    objects.append(("GVLs\\IO", "GVL_P2", _gvl("GVL_P2", [f"\tbP2_{c:02} AT %I* : BOOL;" for c in range(16)])))
    return _write(plc, objects, "PROGRAM MAIN\nVAR\n" + "".join(f"\tfbUnit_{i:04} : P2_Unit_{i:04};\n" for i in range(units)) + "END_VAR\n",
                  "".join(f"fbUnit_{i:04}(bEnable := GVL_P2.bP2_00, fSetpoint := {i}.0);\n" for i in range(units)))
