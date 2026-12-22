using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging.Abstractions;
using TwinCatMcp.Com;
using TwinCatMcp.Session;

namespace TwinCatMcp.Tests;

/// <summary>Behaviour around a call that does not return, without XAE.</summary>
public sealed class GatewayTests : IDisposable
{
    private readonly StaThread _sta = new();
    private readonly XaeGateway _gateway;

    public GatewayTests()
    {
        var cli = new Cli();
        _gateway = new XaeGateway(_sta, new XaeSession(cli, NullLogger<XaeSession>.Instance), cli, NullLogger<XaeGateway>.Instance);
    }

    public void Dispose() => _sta.Dispose();

    private Task<int> Call(string tool, Func<XaeSession, int> work, TimeSpan? timeout = null, bool changes = false) =>
        _gateway.CallAsync(tool, work, CancellationToken.None, timeout, changes);

    [Fact]
    public async Task Work_runs_on_one_STA_thread_in_order()
    {
        var order = new List<int>();
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Call("t", _ =>
        {
            Assert.Equal(ApartmentState.STA, Thread.CurrentThread.GetApartmentState());
            order.Add(i);
            return i;
        })));
        Assert.Equal(20, order.Count);
        Assert.Null(_gateway.Pending);
    }

    [Fact]
    public async Task Call_that_hangs_blocks_the_next_ones_until_it_returns()
    {
        using var release = new ManualResetEventSlim();
        var seen = CancellationToken.None;
        var hanging = await Assert.ThrowsAsync<ToolException>(() => Call(
            "set_code",
            s =>
            {
                seen = s.Abandoned;
                release.Wait();
                return 1;
            },
            TimeSpan.FromMilliseconds(200),
            changes: true));
        Assert.Contains("did not answer", hanging.Message);
        Assert.Contains("outcome of set_code is unknown", hanging.Message);
        Assert.True(seen.IsCancellationRequested);
        Assert.Equal("set_code", _gateway.Pending?.Tool);

        var next = await Assert.ThrowsAsync<ToolException>(() => Call("read", _ => 2));
        Assert.Contains("blocked by set_code", next.Message);

        release.Set();
        for (var i = 0; i < 100 && _gateway.Pending is not null; i++)
        {
            await Task.Delay(20);
        }

        Assert.Equal(3, await Call("read", _ => 3));
    }

    [Fact]
    public async Task Errors_are_explained()
    {
        var own = await Assert.ThrowsAsync<ToolException>(() => Call("t", _ => throw new ToolException("as is")));
        Assert.Equal("as is", own.Message);
        var gone = await Assert.ThrowsAsync<ToolException>(() => Call("t", _ => throw new COMException("x", unchecked((int)0x800706BA))));
        Assert.Contains("no longer running", gone.Message);
        var busy = await Assert.ThrowsAsync<ToolException>(() => Call("t", _ => throw new COMException("x", unchecked((int)0x80010001))));
        Assert.Contains("busy", busy.Message);
    }

    [Fact]
    public async Task Unexpected_error_gives_type_and_place_and_keeps_the_stack_in_the_local_log()
    {
        var folder = Directory.CreateTempSubdirectory("twincat-mcp-log").FullName;
        ErrorLog.FolderOverride = folder;
        try
        {
            ErrorLog.Arguments.Value = new Dictionary<string, System.Text.Json.JsonElement>
            {
                ["path"] = System.Text.Json.JsonDocument.Parse("\"Plc1/VIS_Main\"").RootElement,
                ["declaration"] = System.Text.Json.JsonDocument.Parse("\"VAR secret : INT; END_VAR\"").RootElement,
            };
            var error = await Assert.ThrowsAsync<ToolException>(() => Call("check_visualizations", _ => Overflow()));
            Assert.StartsWith("Unexpected error: OverflowException: Value was either too large or too small for a UInt32. (at GatewayTests.Overflow", error.Message);
            Assert.Contains("local error log", error.Message);
            Assert.DoesNotContain(" at ", error.Message.Replace("(at ", "", StringComparison.Ordinal), StringComparison.Ordinal);

            var log = File.ReadAllText(Path.Combine(folder, "errors.log"));
            Assert.Contains($"twincat-mcp {ServerInfo.Version} check_visualizations", log);
            Assert.Contains("path=\"Plc1/VIS_Main\", declaration=(25 characters)", log);
            Assert.DoesNotContain("secret", log);
            Assert.Contains("System.OverflowException", log);
            Assert.Contains("GatewayTests.Overflow", log);
        }
        finally
        {
            ErrorLog.FolderOverride = null;
            ErrorLog.Arguments.Value = null;
            Directory.Delete(folder, true);
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int Overflow() => throw new OverflowException("Value was either too large or too small for a UInt32.");

    [Fact]
    public void Error_log_keeps_its_last_megabyte_from_an_entry_on()
    {
        var file = Path.GetTempFileName();
        try
        {
            var entry = $"=== entry\n{new string('x', 1000)}\n\n";
            File.WriteAllText(file, string.Concat(Enumerable.Repeat(entry, 1200)));
            ErrorLog.Trim(file);
            Assert.True(new FileInfo(file).Length <= ErrorLog.MaxBytes);
            Assert.StartsWith("=== entry\n", File.ReadAllText(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task Lost_XAE_behind_an_explained_error_keeps_the_message()
    {
        var cause = new COMException("x", unchecked((int)0x800706BE));
        var error = await Assert.ThrowsAsync<ToolException>(() => Call("t", _ => throw new ToolException("backup is in X", cause)));
        Assert.Equal("backup is in X", error.Message);
        Assert.True(XaeGateway.IsGone(error));
        Assert.False(XaeGateway.IsGone(new ToolException("other", new IOException())));
    }

    [Fact]
    public async Task Waiting_that_ends_early_names_the_backup()
    {
        using var release = new ManualResetEventSlim();
        var error = await Assert.ThrowsAsync<ToolException>(() => Call(
            "update_visu_elements",
            s =>
            {
                s.BackupFile = @"C:\backup\VIS_Page.TcVIS";
                release.Wait();
                return 1;
            },
            TimeSpan.FromMilliseconds(200),
            changes: true));
        release.Set();
        Assert.Contains(@"C:\backup\VIS_Page.TcVIS", error.Message);
    }

    [Fact]
    public void Program_starts_outside_our_process_tree_with_the_user_environment()
    {
        var file = Path.Combine(Path.GetTempPath(), $"twincat-mcp {Guid.NewGuid():N}.ps1");
        var output = Path.ChangeExtension(file, ".txt");
        File.WriteAllText(file, "param($o) Get-ChildItem env: | ForEach-Object { $_.Name + '=' + $_.Value } | Set-Content \"$o.tmp\"; Move-Item \"$o.tmp\" $o");
        Environment.SetEnvironmentVariable("TWINCAT_MCP_TEST", "only in this process");
        try
        {
            Assert.NotEqual(0, DesktopLauncher.Start(
                Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", file, output));
            for (var i = 0; i < 400 && !File.Exists(output); i++)
            {
                Thread.Sleep(50);
            }

            var variables = File.ReadAllText(output);
            Assert.Contains("CommonProgramFiles=", variables);
            Assert.Contains("ProgramData=", variables);
            Assert.DoesNotContain("TWINCAT_MCP_TEST", variables);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TWINCAT_MCP_TEST", null);
            File.Delete(file);
            File.Delete(output);
        }
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(20, false)]
    public void End_of_a_process_is_awaited_up_to_the_limit(int seconds, bool ends)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            Path.Combine(Environment.SystemDirectory, "ping.exe"), $"-n {seconds} 127.0.0.1") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        try
        {
            Assert.Equal(ends, XaeSession.HasEnded(process, ends ? TimeSpan.FromSeconds(15) : TimeSpan.FromMilliseconds(300)));
            Assert.Equal(ends, process.HasExited);
            Assert.True(XaeSession.HasEnded(null, TimeSpan.Zero));
        }
        finally
        {
            process.Kill();
        }
    }
}
