using System.Diagnostics;
using TwinCatMcp.Plc;
using TwinCatMcp.Safety;

namespace TwinCatMcp.Tests;

public sealed class DeclarationTests
{
    [Theory]
    [InlineData(PlcKinds.FunctionBlock, "FB_A", "FUNCTION_BLOCK FB_A\nVAR\nEND_VAR")]
    [InlineData(PlcKinds.FunctionBlock, "FB_A", "// őrző\n(* outer (* inner *) FUNCTION_BLOCK X *)\n{attribute 'hide'}\nFUNCTION_BLOCK ABSTRACT INTERNAL fb_a EXTENDS FB_B")]
    [InlineData(PlcKinds.Method, "Reset", "METHOD Reset")]
    [InlineData(PlcKinds.Method, "Reset", "METHOD PRIVATE FINAL Reset : BOOL")]
    [InlineData(PlcKinds.Property, "Level", "PROPERTY PUBLIC Level : INT\n")]
    [InlineData(PlcKinds.Struct, "ST_A", "TYPE ST_A EXTENDS ST_B :\nSTRUCT")]
    [InlineData(PlcKinds.Gvl, "GVL", "{attribute 'qualified_only'}\nVAR_GLOBAL CONSTANT\nEND_VAR")]
    [InlineData(PlcKinds.Gvl, "GVL", "")]
    [InlineData(PlcKinds.PropertyGet, "Get", "")]
    public void Matching_declarations_pass(int kind, string name, string text) => Assert.Null(Declarations.Check(kind, name, text));

    [Theory]
    [InlineData(PlcKinds.FunctionBlock, "FB_A", "FUNCTION_BLOCK FB_B\n")]
    [InlineData(PlcKinds.FunctionBlock, "FB_A", "PROGRAM FB_A\n")]
    [InlineData(PlcKinds.FunctionBlock, "FB_A", "VAR\nEND_VAR")]
    [InlineData(PlcKinds.FunctionBlock, "FB_A", "")]
    [InlineData(PlcKinds.Function, "F_A", "FUNCTION_BLOCK F_A")]
    [InlineData(PlcKinds.Method, "Reset", "// METHOD Reset")]
    public void Wrong_header_or_name_is_refused(int kind, string name, string text) => Assert.NotNull(Declarations.Check(kind, name, text));

    [Theory]
    [InlineData("FB_Motor", true)]
    [InlineData("_internal", true)]
    [InlineData("1st", false)]
    [InlineData("a__b", false)]
    [InlineData("a b", false)]
    [InlineData("ajtó", false)]
    [InlineData("a/b", false)]
    [InlineData("a^b", false)]
    [InlineData("a\n", false)]
    [InlineData("", false)]
    public void Names_are_identifiers(string name, bool valid)
    {
        if (valid)
        {
            Declarations.CheckName(name);
        }
        else
        {
            Assert.Throws<ToolException>(() => Declarations.CheckName(name));
        }
    }
}

public sealed class TextEditTests
{
    private static readonly PlcCode Code = new(
        "Plc1/POUs/FB_A", PlcKinds.FunctionBlock, "FUNCTION_BLOCK FB_A\nVAR\n\ta : INT;\nEND_VAR\n", "a := 1;\nb := 2;\na := 1;\n", null);

    private static TextEdits.Result Apply(params TextEdit[] edits) => TextEdits.Apply(Code, edits);

    [Fact]
    public void Edits_apply_in_order_to_the_right_section()
    {
        var result = Apply(new TextEdit("\ta : INT;\n", "\ta : INT;\r\n\tő : INT;\r\n"), new TextEdit("b := 2;", "b := 3;"), new TextEdit("b := 3;", "b := 4;"));
        Assert.Equal("FUNCTION_BLOCK FB_A\nVAR\n\ta : INT;\n\tő : INT;\nEND_VAR\n", result.Declaration);
        Assert.Equal("a := 1;\nb := 4;\na := 1;\n", result.Implementation);
    }

    [Fact]
    public void Diff_shows_whole_lines() =>
        Assert.Equal("@@ implementation line 2\n-b := 2;\n+b := 22;\n", Apply(new TextEdit(":= 2", ":= 22")).Diff);

    [Fact]
    public void Deleting_a_line_shows_only_the_old_one()
    {
        var result = Apply(new TextEdit("b := 2;\n", ""));
        Assert.Equal("a := 1;\na := 1;\n", result.Implementation);
        Assert.Equal("@@ implementation line 2\n-b := 2;\n", result.Diff);
    }

    [Fact]
    public void Ambiguous_text_needs_replaceAll()
    {
        Assert.Contains("lines 1, 3", Assert.Throws<ToolException>(() => Apply(new TextEdit("a := 1;", "x"))).Message);
        Assert.Equal("x\nb := 2;\nx\n", Apply(new TextEdit("a := 1;", "x", ReplaceAll: true)).Implementation);
    }

    [Fact]
    public void Text_in_both_sections_needs_a_section()
    {
        Assert.Contains("both", Assert.Throws<ToolException>(() => Apply(new TextEdit("a ", "x", ReplaceAll: true))).Message);
        Assert.Contains("\tx: INT", Apply(new TextEdit("a ", "x", "declaration")).Declaration);
    }

    [Fact]
    public void Missing_text_explains_whitespace_and_changes_nothing()
    {
        var error = Assert.Throws<ToolException>(() => Apply(new TextEdit("b := 2;", "b := 3;"), new TextEdit("b:=3;", "x")));
        Assert.StartsWith("Edit 2:", error.Message);
        Assert.Contains("implementation, line 2", error.Message);
        Assert.Contains("Nothing was changed", error.Message);
        Assert.Throws<ToolException>(() => Apply(new TextEdit("", "x")));
        Assert.Throws<ToolException>(() => Apply());
    }
}

public sealed class ChangeGuardTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("twincat-mcp-").FullName;

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_directory, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal); // git marks its objects read-only
        }

        Directory.Delete(_directory, true);
    }

    [Fact]
    public void Folder_outside_git_is_refused_unless_allowed()
    {
        Assert.Contains("git work tree", Assert.Throws<ToolException>(() => new ChangeGuard(new Cli()).CheckGit(_directory)).Message);
        Assert.Contains("--allow-no-git", new ChangeGuard(new Cli { AllowNoGit = true }).CheckGit(_directory));
    }

    [Fact]
    public void Dirty_work_tree_is_mentioned()
    {
        using (var git = Process.Start(new ProcessStartInfo("git", ["init", "-q", _directory]) { CreateNoWindow = true })!)
        {
            git.WaitForExit();
        }

        var guard = new ChangeGuard(new Cli());
        Assert.Null(guard.CheckGit(_directory));
        File.WriteAllText(Path.Combine(_directory, "új.txt"), "x");
        Assert.Contains("1 changed files", guard.CheckGit(_directory));
    }

    [Theory]
    [InlineData("FB_Pump.TcPOU", "FB_Pump")]
    [InlineData("FB_Pump.TcPOU;FB_Pump.Level.Get", "FB_Pump;FB_Pump.Level.Get")]
    public void Document_names_are_compared_without_extension(string name, string key) => Assert.Equal(key, PlcWriter.KeyOf(name));

    [Fact]
    public void Text_on_disk_is_compared_as_a_whole_section()
    {
        const string Xml = "<Declaration><![CDATA[VAR_GLOBAL\r\n\tő : INT;\r\nEND_VAR\r\n]]></Declaration>";
        Assert.True(PlcWriter.Contains(Xml, new PlcCode("GVL", PlcKinds.Gvl, "VAR_GLOBAL\n\tő : INT;\nEND_VAR\n", null, null)));
        Assert.False(PlcWriter.Contains(Xml, new PlcCode("GVL", PlcKinds.Gvl, "VAR_GLOBAL\n", null, null)));
    }
}
