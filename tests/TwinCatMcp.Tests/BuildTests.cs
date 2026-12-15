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
    }

    // Output of 4024.78 with two PLC projects, shortened: the counts are running totals.
    private static string Two(string first, int firstWarnings, string second, int total) => $"""
        ------ Build started: Project: Plc1, Configuration: Release TwinCAT RT (x64) ------
        ------ Build started: Application: Two.Plc1 -------
        {first}
        Build complete -- 0 errors, {firstWarnings} warnings : ready for download!
        ------ Build started: Project: Plc2, Configuration: Release TwinCAT RT (x64) ------
        {second}
        Build complete -- 0 errors, {total} warnings : ready for download!
        ------ Build started: Project: Two, Configuration: Release TwinCAT RT (x64) ------
        ========== Build: 3 succeeded or up-to-date, 0 failed, 0 skipped ==========
        """;

    private const string UpToDate = "The application is up to date";
    private const string W1 = @"C:\p\Plc1\POUs\MAIN.TcPOU(6) : warning: W1";
    private const string W2 = @"C:\p\Plc2\POUs\MAIN.TcPOU(6) : warning: W2";

    [Fact]
    public void Counts_of_several_plc_projects_are_running_totals()
    {
        var output = BuildOutputParser.Parse(Two(W1, 1, W2, 2));
        Assert.Equal((0, 2, 2), (output.Errors, output.Warnings, output.Messages.Count));
        Assert.Equal(["Plc1 False W1", "Plc2 False W2"], output.Sections.Select(s => $"{s.Project} {s.UpToDate} {Assert.Single(s.Messages).Text}"));
    }

    [Fact]
    public void Failed_first_project_is_not_counted_again_with_the_second()
    {
        var output = BuildOutputParser.Parse("""
            ------ Build started: Project: Plc1, Configuration: Release TwinCAT RT (x64) ------
            C:\p\Plc1\POUs\MAIN.TcPOU(6) : error: Identifier 'x' not defined
            Compile complete -- 1 errors, 0 warnings
            Build complete -- 1 errors, 0 warnings : no download possible!
            ------ Build started: Project: Plc2, Configuration: Release TwinCAT RT (x64) ------
            The application is up to date
            Build complete -- 1 errors, 0 warnings : no download possible!
            PLC.Plc2 : warning: Creation of Offline Bootproject has failed (Error: x).
            """);
        Assert.Equal(1, output.Errors);
        Assert.Equal(["Plc1 False 1", "Plc2 True 0"], output.Sections.Select(s => $"{s.Project} {s.UpToDate} {s.Messages.Count}"));
    }

    [Fact]
    public void Warnings_of_a_project_that_is_not_compiled_are_repeated()
    {
        var code = new Dictionary<string, string> { ["Plc1"] = "a", ["Plc2"] = "a" };
        var compiled = new CompiledWarnings();
        (string, string) Build(string output)
        {
            var (repeated, unknown) = compiled.Update(BuildOutputParser.Parse(output).Sections, p => code[p!]);
            return (string.Join(',', repeated.Select(m => m.Text)), string.Join(',', unknown));
        }

        Assert.Equal(("", "Plc2"), Build(Two(W1, 1, UpToDate, 1))); // Plc2 was compiled before this server came
        Assert.Equal(("", ""), Build(Two("typify code ...", 0, W2, 1)));
        code["Plc1"] = "b";
        Assert.Equal(("W2", ""), Build(Two(W1, 1, UpToDate, 1)));
        Assert.Equal(("W1,W2", ""), Build(Two(UpToDate, 0, UpToDate, 0)));
        code["Plc1"] = "c"; // changed, but not in a way that XAE compiles
        Assert.Equal(("W2", "Plc1"), Build(Two(UpToDate, 0, UpToDate, 0)));
    }

    [Fact]
    public void Output_without_project_lines_has_one_section()
    {
        Assert.True(Assert.Single(BuildOutputParser.Parse("The application is up to date\r\nBuild complete -- 0 errors, 0 warnings : ready for download!").Sections).UpToDate);
        Assert.False(Assert.Single(BuildOutputParser.Parse(Clean).Sections).UpToDate); // "2 succeeded or up-to-date" is always printed
    }

    [Fact]
    public void Long_lists_are_cut_and_counted()
    {
        var messages = Enumerable.Range(0, 60).Select(i => new BuildMessage("error", null, $"E{i}.", null, null, null, null, null, null))
            .Concat(Enumerable.Range(0, 5).Select(i => new BuildMessage("warning", null, $"W{i}.", null, null, null, null, null, null))).ToList();
        var result = new BuildResult("s", DateTime.Now, "c", "failed", 60, 5, messages, [], "f", false, [], null);
        var report = Tools.BuildTools.Report(result, null, maxWarnings: 2, maxErrors: 50, stale: null);
        Assert.Contains("\"hiddenErrors\": 10", report, StringComparison.Ordinal);
        Assert.Contains("\"hiddenWarnings\": 3", report, StringComparison.Ordinal);
        Assert.Contains("E49.", report, StringComparison.Ordinal);
        Assert.DoesNotContain("E50.", report, StringComparison.Ordinal);
        Assert.DoesNotContain("could be read", report, StringComparison.Ordinal);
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
