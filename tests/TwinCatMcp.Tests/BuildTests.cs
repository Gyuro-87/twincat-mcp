using TwinCatMcp.Plc;

namespace TwinCatMcp.Tests;

public sealed class BuildTests
{
    // Output of 4024.78, shortened.
    private const string Failed = """
        ------ Build started: Project: Plc1, Configuration: Release TwinCAT RT (x64) ------
        typify code ...
        C:\p\Plc1\POUs\FB_P.TcPOU(10) : error: Cannot convert type 'Unknown type: 'x'' to type 'INT'
        C:\p\Plc1\POUs\FB_P.TcPOU;FB_P.Prop.Get(6) : error: Identifier 'badGet2' not defined
        C:\p\Plc1\POUs\FB_P.TcPOU;FB_P.Trans : error: Cannot convert type 'INT' to type 'BOOL'
        C:\p\Plc1\DUTs\E_P.TcDUT(4) : warning: The constant 0 is assigned to more than one enumeration
        Compile complete -- 3 errors, 1 warnings
        Build complete -- 3 errors, 1 warnings : no download possible!
        ------ Build started: Project: testbed, Configuration: Release TwinCAT RT (x64) ------
        Error: The operation could not be completed
        ========== Build: 0 succeeded or up-to-date, 2 failed, 0 skipped ==========
        """;

    private const string Clean = """
        Size of generated code: 58334 bytes
        Build complete -- 0 errors, 0 warnings : ready for download!
        PLC.Plc1 : message: generate boot information...
        ========== Build: 2 succeeded or up-to-date, 0 failed, 0 skipped ==========
        """;

    private static readonly PlcCode Block = new(
        "Plc1/POUs/FB_P", PlcKinds.FunctionBlock, "FUNCTION_BLOCK FB_P\nVAR\n\ta : INT;\nEND_VAR\n", "a := 1;\n\ta := x;\n", null);

    [Fact]
    public void Messages_of_4024_are_parsed()
    {
        var output = BuildOutputParser.Parse(Failed);
        Assert.Equal((3, 1), (output.Errors, output.Warnings));
        Assert.Equal(
            [
                new RawMessage("error", null, "Cannot convert type 'Unknown type: 'x'' to type 'INT'", @"C:\p\Plc1\POUs\FB_P.TcPOU", null, 10),
                new RawMessage("error", null, "Identifier 'badGet2' not defined", @"C:\p\Plc1\POUs\FB_P.TcPOU", "FB_P.Prop.Get", 6),
                new RawMessage("error", null, "Cannot convert type 'INT' to type 'BOOL'", @"C:\p\Plc1\POUs\FB_P.TcPOU", "FB_P.Trans", null),
                new RawMessage("warning", null, "The constant 0 is assigned to more than one enumeration", @"C:\p\Plc1\DUTs\E_P.TcDUT", null, 4),
            ],
            output.Messages);
    }

    [Fact]
    public void Quoted_code_with_a_line_end_continues_on_the_next_line()
    {
        var output = BuildOutputParser.Parse("""
            C:\p\Plc1\POUs\MAIN.TcPOU(19) : error: '(nSmall = 1);
            ' is no valid statement
            Compile complete -- 1 errors, 0 warnings
            """);
        Assert.Equal("'(nSmall = 1);' is no valid statement", Assert.Single(output.Messages).Text);
        Assert.Equal(1, output.Errors);
    }

    [Theory]
    [InlineData(@"C:\a\FB_A.TcPOU(8) : error: C0007: Expression expected", "error", "C0007", 8)]
    [InlineData(@"C:\a\FB_A.TcPOU(3) : warning SA0033: Unused", "warning", "SA0033", 3)]
    [InlineData(@"C:\a (1)\FB_A.TcPOU : Fehler: C0007: x", "error", "C0007", null)]
    public void Codes_of_4026_and_german_levels_are_parsed(string line, string severity, string code, int? number)
    {
        var message = Assert.Single(BuildOutputParser.Parse(line).Messages);
        Assert.Equal((severity, code, number), (message.Severity, message.Code, message.Line));
        Assert.EndsWith("FB_A.TcPOU", message.File);
    }

    [Fact]
    public void Generic_error_is_kept_only_when_it_is_alone() =>
        Assert.Equal("error", Assert.Single(BuildOutputParser.Parse("Error: The operation could not be completed").Messages).Severity);

    [Fact]
    public void Outcome_needs_agreement()
    {
        Assert.Equal("succeeded", Builder.Judge(0, BuildOutputParser.Parse(Clean)));
        Assert.Empty(BuildOutputParser.Parse(Clean).Messages);
        Assert.Equal("failed", Builder.Judge(2, BuildOutputParser.Parse(Failed)));
        Assert.Equal("unknown", Builder.Judge(1, BuildOutputParser.Parse(Clean)));
        Assert.Equal("unknown", Builder.Judge(0, BuildOutputParser.Parse(Failed)));
        Assert.Equal("unknown", Builder.Judge(0, BuildOutputParser.Parse("")));
        Assert.Equal(3, BuildOutputParser.Parse("Build complete -- 1 errors, 0 warnings\nBuild complete -- 2 errors, 4 warnings").Errors);
    }

    [Fact]
    public void Up_to_date_is_recognized()
    {
        Assert.True(BuildOutputParser.IsUpToDate("The application is up to date\r\nBuild complete -- 0 errors, 0 warnings : ready for download!"));
        Assert.False(BuildOutputParser.IsUpToDate(Clean)); // "2 succeeded or up-to-date" is always printed
    }

    [Theory]
    [InlineData(3, "declaration", 3, "a : INT;")]
    [InlineData(5, "declaration", 5, "")] // the empty line after the final line end counts
    [InlineData(7, "implementation", 2, "a := x;")]
    [InlineData(9, null, null, null)]
    [InlineData(null, null, null, null)]
    public void Numbers_become_section_and_line(int? number, string? section, int? line, string? text)
    {
        var message = BuildMessage.Locate(new RawMessage("error", null, "m", "FB_P.TcPOU", null, number), Block);
        Assert.Equal((section, line, text, number), (message.Section, message.Line, message.SourceLine, message.XaeLine));
    }

    [Theory]
    [InlineData(@"C:\p\Plc1\POUs\FB_P.TcPOU", null, "Plc1/POUs/FB_P")]
    [InlineData(@"C:\p\Plc2\POUs\FB_P.TcPOU", "FB_P.Prop.Get", "Plc2/POUs/FB_P/Prop/Get")]
    [InlineData(@"C:\elsewhere\FB_P.TcPOU", null, null)] // two candidates, no guessing
    [InlineData(@"C:\elsewhere\GVL.TcGVL", null, "Plc1/GVLs/GVL")]
    [InlineData(@"C:\p\Plc1\POUs\FB_P.TcPOU", "FB_P.Gone", null)]
    [InlineData(null, null, null)]
    public void Files_become_objects(string? file, string? member, string? expected) => Assert.Equal(
        expected,
        BuildMessage.FindObject(
            new RawMessage("error", null, "m", file, member, 1),
            ["Plc1/POUs/FB_P", "Plc1/POUs/FB_P/Prop/Get", "Plc2/POUs/FB_P", "Plc2/POUs/FB_P/Prop/Get", "Plc1/GVLs/GVL"]));

    [Theory]
    [InlineData("a", "ab", "b")]
    [InlineData("ab", "x", "x")]
    [InlineData("ab", "ab", "ab")]
    public void New_text_of_the_pane(string before, string after, string expected) => Assert.Equal(expected, Builder.New(before, after));
}
