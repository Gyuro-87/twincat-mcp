using TwinCatMcp.Plc;

namespace TwinCatMcp.Tests;

public sealed class StLexerTests
{
    [Fact]
    public void Comments_strings_pragmas_and_literals_are_skipped()
    {
        const string text = """
            {attribute 'qualified_only'}
            // nOld in a comment
            (* nOld (* nested nOld *) still a comment nOld *)
            s := 'nOld $' nOld';
            w := "nOld";
            t := T#1S; h := 16#FF; i := INT#5;
            nOld := nOld + fb.nOld; e := E_Mode#nOld;
            """;
        var hits = StLexer.Find(text, "NOLD").Select(w => (w.Line, w.Column)).ToList();
        Assert.Equal([(7, 1), (7, 9), (7, 19), (7, 37)], hits);
        Assert.DoesNotContain(StLexer.Words(text), w => w.Text is "FF" or "S" or "T");
    }

    [Fact]
    public void A_name_after_a_range_is_found()
    {
        // Pilot A: 38 of 61 places of a parameter list were missed (TcUnit).
        const string text = """
            a : ARRAY[1..GVL_Par.nMax] OF INT;
            b : UINT(0..GVL_Par.nMax);
            c : ARRAY[GVL_Par.nMin..GVL_Par.nMax, 0..9] OF BOOL;
            """;
        Assert.Equal([1, 2, 3, 3], StLexer.Find(text, "GVL_Par").Select(w => w.Line));
        Assert.Equal(["nMax", "nMax", "nMin", "nMax"], StLexer.Words(text).Where(w => w.Text.StartsWith('n')).Select(w => w.Text));
    }

    [Fact]
    public void Numbers_are_not_words()
    {
        const string text = "x := 1.5E-3 + 2.0e+2 + 3E4 + 1_000 + 16#FF_FF + 2#1010 + 8#17 + 0.5; y := 5E;";
        Assert.Equal(["x", "y"], StLexer.Words(text).Select(w => w.Text).Where(w => w is "x" or "y"));
        Assert.Equal(["x", "y", "E"], StLexer.Words(text).Select(w => w.Text));
    }

    [Fact]
    public void Replace_changes_only_words()
    {
        const string text = "nOld := nOldX + nOld; // nOld\ns := 'nOld';\n";
        Assert.Equal("nNew := nOldX + nNew; // nOld\ns := 'nOld';\n", StLexer.Replace(text, "nold", "nNew"));
    }

    [Fact]
    public void Lines_are_counted_through_block_comments() =>
        Assert.Equal(5, StLexer.Find("(* a\nb *)\nx := 1;\n\nx := 2;", "x").Last().Line);
}

public sealed class LibraryTests
{
    // Shortened output of ProduceLibrarySignatures on 4024.78.
    private const string Xml = """
        <Library><LibraryName>Tc2_MC2</LibraryName><Version>3.3.74.0</Version><Distributor>Beckhoff Automation GmbH</Distributor><TypeSignatures>
        <TypeSignature type="FunctionBlock"><Name>MC_MoveAbsolute</Name><Inputs><Input><Name>Execute</Name><DataType>BOOL</DataType><Comment> Start the motion at rising edge </Comment></Input></Inputs><Outputs><Output><Name>Done</Name><DataType>BOOL</DataType></Output></Outputs><InOuts><InOut><Name>Axis</Name><DataType>AXIS_REF</DataType><Comment>Reference to an axis</Comment></InOut></InOuts></TypeSignature>
        <TypeSignature type="Function"><Name>F_AxisCamDataQueued</Name><Inputs><Input><Name>StateDWord</Name><DataType>DWORD</DataType></Input></Inputs><Outputs><Output><Name>F_AxisCamDataQueued</Name><DataType>BOOL</DataType></Output></Outputs></TypeSignature>
        <TypeSignature type="Type"><Name>MC_Direction</Name></TypeSignature>
        <TypeSignature type="VarGlobal"><Name>GVL</Name><Comment>
        	Constants.
        </Comment><Constants><Constant><Name>S_OK</Name><DataType>HRESULT</DataType><Comment> SUCCESS</Comment></Constant></Constants></TypeSignature>
        </TypeSignatures></Library>
        """;

    [Fact]
    public void Signatures_are_parsed()
    {
        var library = LibrarySignatures.Parse(Xml);
        Assert.Equal(("Tc2_MC2", "3.3.74.0", "Beckhoff Automation GmbH"), (library.Name, library.Version, library.Company));
        Assert.Equal(["FunctionBlock", "Function", "Type", "VarGlobal"], library.Elements.Select(e => e.Kind));
        Assert.Equal("Constants.", library.Elements[3].Summary);
    }

    [Fact]
    public void Elements_read_like_declarations()
    {
        var elements = LibrarySignatures.Parse(Xml).Elements;
        Assert.Equal(
            "FUNCTION_BLOCK MC_MoveAbsolute\nVAR_INPUT\n\tExecute : BOOL; // Start the motion at rising edge\nEND_VAR\n"
            + "VAR_OUTPUT\n\tDone : BOOL;\nEND_VAR\nVAR_IN_OUT\n\tAxis : AXIS_REF; // Reference to an axis\nEND_VAR\n",
            elements[0].Declaration());
        Assert.Equal("FUNCTION F_AxisCamDataQueued : BOOL\nVAR_INPUT\n\tStateDWord : DWORD;\nEND_VAR\n", elements[1].Declaration());
    }

    [Theory]
    [InlineData("Tc2_Standard, 3.4.7.0 (Beckhoff Automation GmbH)", "Tc2_Standard")]
    [InlineData("Tc2_MC2, * (Beckhoff Automation GmbH)", "Tc2_MC2")]
    [InlineData("nonsense", null)]
    public void Name_of_a_display_name(string display, string? name) => Assert.Equal(name, Libraries.NameOf(display));
}

public sealed class TaskTimeTests
{
    [Theory]
    [InlineData("T#10MS", 100_000)]
    [InlineData("t#1s500ms", 15_000_000)]
    [InlineData("TIME#250US", 2_500)]
    [InlineData("LTIME#1M", 600_000_000)]
    [InlineData("2ms", 20_000)]
    [InlineData("T#1.5MS", 15_000)]
    [InlineData("T#1_000MS", 10_000_000)]
    public void Time_literals_in_100_ns(string text, long ticks) => Assert.Equal(ticks, Tasks.ParseTime(text));

    [Theory]
    [InlineData("10")]
    [InlineData("T#")]
    [InlineData("T#10XS")]
    [InlineData("T#50NS")]
    public void Bad_time_literals_are_refused(string text) => Assert.Throws<ToolException>(() => Tasks.ParseTime(text));

    [Theory]
    [InlineData(50_000L, null, "CycleTime=50000,Priority=1,Priority=20")] // the priority makes XAE update the PLC task
    [InlineData(50_000L, 20, "CycleTime=50000,Priority=1,Priority=20")]
    [InlineData(50_000L, 25, "CycleTime=50000,Priority=25")]
    [InlineData(null, 25, "Priority=25")]
    [InlineData(null, null, "")]
    public void Settings_of_a_task_that_a_plc_uses(long? cycle, int? priority, string expected)
    {
        var task = new TaskInfo("PlcTask", 100_000, 20, 350, true, [new TaskCalls("Plc1", null, ["MAIN"])]);
        var change = new TaskChange(false, cycle, priority, [], null, []);
        Assert.Equal(expected, string.Join(',', Tasks.Settings(change, task, [20, 2]).Select(s => $"{s.Setting}={s.Value}")));
    }

    [Fact]
    public void Settings_of_a_task_without_plc()
    {
        var change = new TaskChange(false, 50_000, null, [], null, []);
        Assert.Equal(("CycleTime", 50_000L), Assert.Single(Tasks.Settings(change, new TaskInfo("T", 100_000, 20, 350, true, []), [20])));
        Assert.Equal(2, Tasks.Settings(change with { Create = true, Priority = 5 }, null, [20]).Count);
    }

    [Theory]
    [InlineData("<PlcTaskDef><LinkedTask>TIRT^PlcTask1</LinkedTask></PlcTaskDef>", "PlcTask1")]
    [InlineData("<PlcTaskDef><LinkedTask></LinkedTask></PlcTaskDef>", null)]
    [InlineData("<PlcTaskDef />", null)]
    [InlineData("", null)]
    public void System_task_of_a_plc_task(string definition, string? expected) =>
        Assert.Equal(expected, Tasks.LinkedTask($"<TreeItem><ItemName>PlcTask</ItemName>{definition}</TreeItem>"));

    [Theory]
    [InlineData(100_000, "T#10MS")]
    [InlineData(2_500, "T#250US")]
    [InlineData(5, "T#500NS")]
    public void Times_are_written_as_literals(long ticks, string text) => Assert.Equal(text, Tasks.Format(ticks));
}
