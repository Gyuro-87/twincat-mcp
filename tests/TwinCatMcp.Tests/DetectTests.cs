using System.Text.Json;
using TwinCatMcp.Com;

namespace TwinCatMcp.Tests;

public sealed class DetectTests
{
    private const string Exe = @"C:\Program Files\Beckhoff\TcXaeShell\Common7\IDE\TcXaeShell.exe";
    private static readonly TwinCatInstallation Installation = new("3.1.4024.78", @"C:\TwinCAT\3.1\", ["3.1.4024.78"]);

    private static bool Exists(string path) => path.Equals(Exe, StringComparison.OrdinalIgnoreCase);

    [Theory]
    [InlineData(Exe)]
    [InlineData(Exe + " -Embedding")]
    [InlineData("\"" + Exe + "\" /automation")]
    [InlineData("  \"" + Exe + "\"  ")]
    public void Executable_is_found_in_the_command_line(string command) =>
        Assert.Equal(Exe, ComRegistration.ExecutableFromCommand(command, Exists));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(@"C:\Missing\Tool.exe -Embedding")]
    [InlineData("\"C:\\Missing\\Tool.exe\"")]
    public void Missing_executable_gives_null(string? command) =>
        Assert.Null(ComRegistration.ExecutableFromCommand(command, Exists));

    [Fact]
    public void Default_is_the_newest_usable_TcXaeShell()
    {
        Assert.Equal("TcXaeShell.DTE.15.0", ProgIds.SelectDefault(
            [new("VisualStudio.DTE.17.0", Exe), new("TcXaeShell.DTE.15.0", Exe), new("TcXaeShell.DTE.17.0", null)]));
        Assert.Equal("TcXaeShell.DTE.17.0", ProgIds.SelectDefault(
            [new("TcXaeShell.DTE.9.0", Exe), new("TcXaeShell.DTE.17.0", Exe), new("TcXaeShell.DTE.15.0", Exe)]));
        Assert.Null(ProgIds.SelectDefault([new("VisualStudio.DTE.17.0", Exe)]));
    }

    [Fact]
    public void Report_ends_with_a_valid_config()
    {
        var report = DetectReport.Create(Installation, [new("TcXaeShell.DTE.15.0", Exe)], null, @"C:\tools\szűrő\twincat-mcp.exe");
        Assert.Contains("3.1.4024.78", report);
        using var config = JsonDocument.Parse(report[report.IndexOf('{')..]);
        var server = config.RootElement.GetProperty("mcpServers").GetProperty("twincat");
        Assert.Equal(@"C:\tools\szűrő\twincat-mcp.exe", server.GetProperty("command").GetString());
        Assert.Equal("TcXaeShell.DTE.15.0", server.GetProperty("args")[1].GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("TcXaeShell.DTE.17.0")]
    public void Report_gives_no_config_without_a_usable_shell(string? requested) =>
        Assert.DoesNotContain("mcpServers", DetectReport.Create(Installation, [new("VisualStudio.DTE.10.0", Exe)], requested, "x.exe"));

    [Fact]
    public void Reading_this_PC_does_not_throw()
    {
        // Also runs in CI, where TwinCAT is not installed.
        Assert.NotNull(TwinCatInstallation.Read());
        Assert.NotNull(ComRegistration.FindShells());
    }
}
