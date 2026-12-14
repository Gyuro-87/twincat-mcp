using Microsoft.Extensions.Logging;

namespace TwinCatMcp.Tests;

public sealed class CliTests
{
    private static Cli Parse(params string[] args) => Cli.Parse(args, _ => null);

    [Fact]
    public void Defaults_are_the_safe_ones()
    {
        var cli = Parse();
        Assert.Null(cli.ProgId);
        Assert.Null(cli.Solution);
        Assert.False(cli.NoLaunch);
        Assert.False(cli.AllowNoGit);
        Assert.Equal(TimeSpan.FromSeconds(60), cli.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(300), cli.BuildTimeout);
        Assert.Equal(LogLevel.Warning, cli.LogLevel);
    }

    [Fact]
    public void All_options_are_read()
    {
        var cli = Parse("--progid", "TcXaeShell.DTE.17.0", "--solution", @"C:\work\űrlap\a.sln", "--no-launch", "--allow-no-git",
            "--timeout", "5000", "--build-timeout", "7000", "--debug", "--verbose");
        Assert.Equal("TcXaeShell.DTE.17.0", cli.ProgId);
        Assert.Equal(@"C:\work\űrlap\a.sln", cli.Solution);
        Assert.True(cli.NoLaunch);
        Assert.True(cli.AllowNoGit);
        Assert.Equal(TimeSpan.FromSeconds(5), cli.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(7), cli.BuildTimeout);
        Assert.Equal(LogLevel.Debug, cli.LogLevel);
    }

    [Theory]
    [InlineData("--unknown")]
    [InlineData("--allow-nogit")]
    [InlineData("--progid")]
    [InlineData("--progid", "--no-launch")]
    [InlineData("--progid", "VisualStudio.DTE")]
    [InlineData("--progid", "Excel.Application")]
    [InlineData("--solution", "testbed.sln")]
    [InlineData("--solution", @"C:\work\a.txt")]
    [InlineData("--timeout", "0")]
    [InlineData("--timeout", "-5")]
    [InlineData("--timeout", "1.5")]
    public void Invalid_input_is_refused(params string[] args) => Assert.Throws<CliException>(() => Parse(args));

    [Fact]
    public void Option_wins_over_environment()
    {
        string? Env(string name) => name == Cli.ProgIdVariable ? "TcXaeShell.DTE.15.0" : null;
        Assert.Equal("TcXaeShell.DTE.15.0", Cli.Parse([], Env).ProgId);
        Assert.Equal("TcXaeShell.DTE.17.0", Cli.Parse(["--progid", "TcXaeShell.DTE.17.0"], Env).ProgId);
        Assert.Throws<CliException>(() => Cli.Parse([], _ => "VisualStudio.DTE"));
    }
}
