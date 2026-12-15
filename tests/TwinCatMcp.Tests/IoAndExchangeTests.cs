using System.Xml.Linq;
using TwinCatMcp.Plc;
using TwinCatMcp.Tools;

namespace TwinCatMcp.Tests;

public sealed class IoLinkTests
{
    private const string Plc = "TIPC^Plc1^Plc1 Instance^PlcTask Inputs^";
    private const string Io = "TIID^Device 1 (EtherCAT)^Term 1 (EK1100)^";

    private const string Mapping = """
        <?xml version="1.0"?><VarLinks><OwnerA Name="TIPC^Plc1^Plc1 Instance">
        <OwnerB Name="TIID^Device 1 (EtherCAT)^Term 1 (EK1100)^Term 2 (EL1008)"><Link VarA="PlcTask Inputs^GVL_IO.aIn[1]" VarB="Channel 5^Input"/><Link VarA="PlcTask Inputs^GVL_IO.bStart" VarB="Channel 1^Input"/></OwnerB>
        <OwnerB Name="TIID^Device 1 (EtherCAT)^Term 1 (EK1100)^Term 4 (EL3064)"><Link VarA="PlcTask Inputs^GVL_IO.nIn" VarB="AI Standard Channel 3^Value" Size="8" OffsB="8"/><Link VarA="PlcTask Inputs^GVL_IO.stIn^aB[1]" VarB="AI Standard Channel 2^Value"/></OwnerB>
        </OwnerA><OwnerA Name="TIID^Device 2"><OwnerB Name="TIPC^Plc1^Plc1 Instance"><Link VarA="Box^Value" VarB="PlcTask Inputs^MAIN.x"/></OwnerB></OwnerA></VarLinks>
        """;

    private static readonly List<IoLink> Links = IoLink.Parse(Mapping);

    [Fact]
    public void Mapping_is_read_with_the_plc_side_first() => Assert.Equal(
        [
            "GVL_IO.aIn[1] = Device 1 (EtherCAT)^Term 1 (EK1100)^Term 2 (EL1008)^Channel 5^Input",
            "GVL_IO.bStart = Device 1 (EtherCAT)^Term 1 (EK1100)^Term 2 (EL1008)^Channel 1^Input",
            "GVL_IO.nIn = Device 1 (EtherCAT)^Term 1 (EK1100)^Term 4 (EL3064)^AI Standard Channel 3^Value (Size 8, OffsB 8)",
            "GVL_IO.stIn.aB[1] = Device 1 (EtherCAT)^Term 1 (EK1100)^Term 4 (EL3064)^AI Standard Channel 2^Value",
            "MAIN.x = Device 2^Box^Value",
        ],
        Links.Select(l => l.ToString()));

    [Fact]
    public void Empty_mapping_has_no_links() => Assert.Empty(IoLink.Parse("""<?xml version="1.0"?><VarLinks/>"""));

    [Theory]
    [InlineData("gvl_io.bstart", null, 1)]
    [InlineData("GVL_IO.stIn.aB[1]", null, 1)]
    [InlineData("bStart", null, 0)]
    [InlineData(null, "Term 2 (EL1008)^Channel 1^Input", 1)]
    [InlineData(null, "Input", 2)]
    [InlineData("GVL_IO.bStart", "Channel 5^Input", 0)]
    [InlineData(null, "nnel 1^Input", 0)]
    public void Links_are_selected_by_either_side(string? variable, string? channel, int count) =>
        Assert.Equal(count, IoTools.Select(Links, variable, channel).Count);

    [Theory]
    [InlineData("GVL_IO.aIn", "GVL_IO.aIn[1]", true)]
    [InlineData("GVL_IO.aIn[1]", "GVL_IO.aIn", true)]
    [InlineData("GVL_IO.aIn[1]", "GVL_IO.aIn[2]", false)]
    [InlineData("GVL_IO.stIn", "GVL_IO.stIn^nV", true)]
    [InlineData("GVL_IO.bStart", "GVL_IO.bStart2", false)]
    [InlineData("GVL_IO.bStart", "gvl_io.BSTART", true)]
    [InlineData("GVL_IO.aIn[1]", "GVL_IO.aIn[10]", false)]
    public void A_part_overlaps_its_whole(string a, string b, bool expected) => Assert.Equal(expected, IoPath.Overlaps(Plc + a, Plc + b));

    [Theory]
    [InlineData("Term 2 (EL1008)^Channel 1^Input", false)]
    [InlineData("Term 2 (EL1008)^WcState^WcState", true)]
    [InlineData("Term 2 (EL1008)^InfoData^State", true)]
    public void Diagnostic_values_are_recognised(string path, bool expected) => Assert.Equal(expected, IoPath.IsDiagnostic(Io + path));

    [Theory]
    [InlineData("Term 2 (EL1008)", true)]
    [InlineData("term 2 (el1008)^Channel 1^Input", true)]
    [InlineData("Device 1 (EtherCAT)^Term 2 (EL1008)^Channel 1^Input", true)]
    [InlineData("EL1008", true)]
    [InlineData("Term 22 (EL1008)^Channel 1^Input", false)]
    [InlineData("Channel 1^Input", false)]
    [InlineData("GVL_IO", false)]
    public void Text_names_a_terminal(string text, bool expected) => Assert.Equal(expected, IoPath.NamesItem("TIID^Device 1 (EtherCAT)^Term 2 (EL1008)", text));

    [Fact]
    public void Index_of_links_agrees_with_the_links()
    {
        string[] paths =
        [
            Plc + "GVL_IO.aIn", Plc + "GVL_IO.aIn[1]", Plc + "GVL_IO.aIn[10]", Plc + "GVL_IO.aInput", Plc + "GVL_IO.stIn", Plc + "GVL_IO.stIn^nV", Plc + "gvl_io.STIN^nv^x",
            Io + "Term 2 (EL1008)", Io + "Term 2 (EL1008)^Channel 1", Io + "Term 2 (EL1008)^Channel 1^Input", Io + "Term 2 (EL1008)^Channel 10^Input",
        ];
        foreach (var a in paths)
        {
            foreach (var b in paths)
            {
                var link = new IoLink(a, b, null);
                var index = new LinkIndex([link]);
                Assert.All(paths, p => Assert.Equal(link.Touches(p), index.Touches(p)));
            }
        }
    }

    [Fact]
    public void Variables_come_from_the_input_and_output_areas_of_the_instance() => Assert.Equal(
        ["I^PlcTask Inputs^GVL.a", "I^PlcTask Inputs^GVL.b", "I^PlcTask Outputs^GVL.q"],
        IoVariable.PathsOf("I", """
            <TreeItem><TcModuleInstance><Module><DataAreas>
            <DataArea><AreaNo AreaType="InputDst">0</AreaNo><Name>PlcTask Inputs</Name><Symbol><Name>GVL.a</Name></Symbol><Symbol><Name>GVL.b</Name></Symbol></DataArea>
            <DataArea><AreaNo AreaType="OutputSrc">1</AreaNo><Name>PlcTask Outputs</Name><Symbol><Name>GVL.q</Name></Symbol></DataArea>
            <DataArea><AreaNo AreaType="Internal">3</AreaNo><Name>PlcTask Internal</Name><Symbol><Name>GVL.n</Name></Symbol></DataArea>
            </DataAreas></Module></TcModuleInstance></TreeItem>
            """));

    [Fact]
    public void Side_is_checked()
    {
        Assert.Equal((true, true), IoTools.Sides(null, false));
        Assert.Equal((true, false), IoTools.Sides("PLC", true));
        Assert.Equal((false, true), IoTools.Sides("io", true));
        Assert.Throws<ToolException>(() => IoTools.Sides("plc", false));
        Assert.Throws<ToolException>(() => IoTools.Sides("x", true));
    }

    [Fact]
    public void Device_state_is_diagnostic() => Assert.True(IoPath.IsDiagnostic("TIID^Device 1 (EtherCAT)^Inputs^DevState"));

    [Theory]
    [InlineData("BOOL", 8, false, "BIT", 1, false, null)]
    [InlineData("INT", 16, false, "INT", 16, false, null)]
    [InlineData("UINT", 16, false, "INT", 16, false, null)]
    [InlineData("BYTE", 8, false, "BIT", 1, false, "sizes differ")]
    [InlineData("BYTE", 8, false, "INT", 16, false, "sizes differ")]
    [InlineData("BOOL", 8, true, "BIT", 1, false, "an output, the channel an input")]
    public void Direction_and_size_must_fit(string plcType, int plcBits, bool plcOutput, string ioType, int ioBits, bool ioOutput, string? reason)
    {
        var conflict = IoType.Conflict(new IoType(plcType, plcBits, plcOutput), new IoType(ioType, ioBits, ioOutput));
        if (reason is null)
        {
            Assert.Null(conflict);
        }
        else
        {
            Assert.Contains(reason, conflict);
        }
    }

    [Fact]
    public void Device_of_a_channel_is_found()
    {
        Assert.Equal("TIID^Device 1 (EtherCAT)", IoPath.DeviceOf(Io + "Term 2 (EL1008)^Channel 1^Input"));
        Assert.Null(IoPath.DeviceOf(Plc + "GVL_IO.bStart"));
    }

    [Theory]
    [InlineData("VAR_GLOBAL\n\tbStart AT %I* : BOOL;\n\tbLamp at %q*: BOOL;\nEND_VAR", "bStart;bLamp")]
    [InlineData("VAR_GLOBAL\n\ta, b AT %I* : BOOL;\n\tc : INT;\n\td AT %Q* : INT;\nEND_VAR", "a;b;d")]
    [InlineData("VAR_GLOBAL\n\t// a AT %I* : BOOL;\n\t(* b AT %I* : BOOL; *)\nEND_VAR", "")]
    [InlineData("VAR_GLOBAL\n\ta AT %IX0.0 : BOOL;\n\tb AT %M* : BOOL;\nEND_VAR", "")]
    [InlineData("{attribute 'qualified_only'}\nVAR_GLOBAL\n\t{attribute 'x'}\n\taIn AT %I* : ARRAY[0..3] OF BOOL;\nEND_VAR", "aIn")]
    public void Variables_with_an_open_address_are_found(string declaration, string names) =>
        Assert.Equal(names, string.Join(';', AtVariables.Parse(declaration)));

    [Theory]
    [InlineData("gvl_io.ain", true)]
    [InlineData("GVL_IO.aIn[1]", true)]
    [InlineData(Plc + "GVL_IO.aIn^GVL_IO.aIn[1]", true)]
    [InlineData(Plc + "GVL_IO.aIn", true)]
    [InlineData("GVL_IO.aIn2", false)]
    [InlineData("aIn", false)]
    public void A_missing_variable_is_recognised_by_name(string text, bool expected) =>
        Assert.Equal(expected, AtVariables.IsNamedBy("GVL_IO.aIn", text));

    [Fact]
    public void Type_is_read() => Assert.Equal(
        new IoType("BOOL", 8, false),
        IoType.Parse("<TreeItem><VarDef><VarType>BOOL</VarType><VarBitSize>8</VarBitSize><VarInOut>0</VarInOut></VarDef></TreeItem>"));
}

public sealed class PlcOpenTests
{
    private static string File(string types, string data) => $"""
        <project xmlns="http://www.plcopen.org/xml/tc6_0200"><types>{types}</types><addData>{data}</addData></project>
        """;

    private const string Structure = """
        <data name="http://www.3s-software.com/plcopenxml/projectstructure" handleUnknown="discard"><ProjectStructure><Folder Name="Sub"><Object Name="FB_A" ObjectId="1"><Object Name="Reset" ObjectId="2" /></Object></Folder><Object Name="GVL_IO" ObjectId="3" /></ProjectStructure></data>
        """;

    private const string Types = """<dataTypes><dataType name="ST_D" /></dataTypes><pous><pou name="FB_A" pouType="functionBlock" /></pous>""";

    [Fact]
    public void Objects_are_listed_without_members() =>
        Assert.Equal(["FB_A", "GVL_IO", "ST_D"], PlcOpenXml.Parse(XDocument.Parse(File(Types, Structure))).Objects);

    [Fact]
    public void Content_is_moved_below_the_folders()
    {
        var document = XDocument.Parse(File(Types, Structure));
        PlcOpenXml.Parse(document).MoveBelow(["POUs", "New"]);
        var structure = document.Descendants().Single(e => e.Name.LocalName == "ProjectStructure");
        var pous = Assert.Single(structure.Elements());
        var target = Assert.Single(pous.Elements());
        Assert.Equal(("POUs", "New"), ((string?)pous.Attribute("Name"), (string?)target.Attribute("Name")));
        Assert.Equal(["Sub", "GVL_IO"], target.Elements().Select(e => (string?)e.Attribute("Name")));
        Assert.All(structure.Descendants(), e => Assert.Equal(structure.Name.Namespace, e.Name.Namespace));
    }

    [Fact]
    public void A_folder_needs_a_structure() =>
        Assert.Contains("no project structure", Assert.Throws<ToolException>(() => PlcOpenXml.Parse(XDocument.Parse(File(Types, ""))).MoveBelow(["POUs"])).Message);

    [Theory]
    [InlineData("<project />", "not PLCopen")]
    [InlineData("""<project xmlns="http://www.plcopen.org/xml/tc6_0200" />""", "no POU")]
    [InlineData("""<project xmlns="http://www.plcopen.org/xml/tc6_0200"><pou name="A" /><task name="T" /></project>""", "tasks")]
    [InlineData("""<project xmlns="http://www.plcopen.org/xml/tc6_0200"><pou name="A" /><data name="http://x/libraries" /></project>""", "library references")]
    public void Other_files_are_refused(string xml, string reason) =>
        Assert.Contains(reason, Assert.Throws<ToolException>(() => PlcOpenXml.Parse(XDocument.Parse(xml))).Message);

    private const string Attributes = """<data name="http://x/attributes"><Attributes><Attribute Name="qualified_only" Value="" /><Attribute Name="strict" Value="" /></Attributes></data>""";
    private const string Mixed = """<data name="http://x/mixedattrsvarlist"><MixedAttrsVarList><globalVars name="GVL_A" /><globalVars name="GVL_A" constant="true" /></MixedAttrsVarList></data>""";
    private const string PlainText = """<data name="http://x/interfaceasplaintext"><InterfaceAsPlainText /></data>""";

    [Theory]
    [InlineData(Attributes + Mixed, "GVL_A (qualified_only, strict)")]
    [InlineData(Attributes + PlainText + Mixed, "")]
    [InlineData(Attributes, "")]
    [InlineData(Mixed, "")]
    public void Lists_that_lose_their_attributes_are_named(string data, string expected)
    {
        var lost = PlcOpenXml.Parse(XDocument.Parse(File("", $"""<data name="http://x/globalvars"><globalVars name="GVL_A"><addData>{data}</addData></globalVars></data>"""))).LostAttributes;
        Assert.Equal(expected, string.Join(';', lost));
        Assert.Equal(expected.Length > 0, ExchangeTools.Warning(lost).Contains("GVL_A (qualified_only, strict)", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(100, "")]
    [InlineData(200, "roughly 50 s")]
    [InlineData(400, "roughly 3 min")]
    [InlineData(600, "gives up after 6 min")]
    public void Large_imports_are_announced(int pous, string expected)
    {
        Assert.Contains(expected, ExchangeTools.Duration(pous), StringComparison.Ordinal);
        Assert.Equal(pous <= 100, ExchangeTools.Duration(pous).Length == 0);
        Assert.Equal(pous >= 600, ExchangeTools.Duration(pous).Contains("gives up", StringComparison.Ordinal));
    }

    [Fact]
    public void Selection_has_no_plc_project() => Assert.Equal("POUs.Sub.FB_A;DUTs", ExchangeTools.Selection(["Plc1/POUs/Sub/FB_A", "Plc1/DUTs"]));
}

public sealed class CheckAllObjectsTests
{
    [Fact]
    public void Repeated_messages_count_once()
    {
        const string line = @"C:\x\Plc1\I_Dev.TcIO;I_Dev.Start(1) : error: Unknown type: 'T'";
        var output = Builder.WithoutRepeats(BuildOutputParser.Parse($"typify code ...\n{line}\n{line}\nCompile complete -- 2 errors, 0 warnings"));
        Assert.Single(output.Messages);
        Assert.Equal((1, 0), (output.Errors, output.Warnings));
    }

    [Fact]
    public void Counts_stay_unknown_without_a_summary() => Assert.Null(Builder.WithoutRepeats(BuildOutputParser.Parse("typify code ...")).Errors);
}
