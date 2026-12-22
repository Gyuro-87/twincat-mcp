using TwinCatMcp.Session;

namespace TwinCatMcp.Tests;

/// <summary>XAE instances that a server started are known after the end of that server (pilot 0.6.6).</summary>
public sealed class LaunchedShellsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "twincat-mcp-tests", Guid.NewGuid().ToString("N"));
    private readonly int _id = Environment.ProcessId;
    private readonly long _start;

    public LaunchedShellsTests()
    {
        LaunchedShells.FolderOverride = _folder;
        _start = LaunchedShells.StartOf(_id)!.Value;
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        LaunchedShells.FolderOverride = null;
        Directory.Delete(_folder, true);
    }

    private void Write(params string[] lines) => File.WriteAllLines(LaunchedShells.File, lines);

    [Fact]
    public void A_process_whose_server_still_runs_does_not_count()
    {
        // Here the test process stands for both: the server that started it is still running.
        LaunchedShells.Add(_id);
        Assert.Equal([new LaunchedShells.Entry(_id, _start, _id, _start)], LaunchedShells.Read());
        Assert.False(LaunchedShells.Contains(_id));
    }

    [Fact]
    public void A_process_whose_server_ended_counts_until_it_is_removed()
    {
        Write($"{_id} {_start} {_id} {_start - 1}");
        Assert.True(LaunchedShells.Contains(_id));
        LaunchedShells.Remove(_id);
        Assert.False(LaunchedShells.Contains(_id));
        Assert.Empty(LaunchedShells.Read());
    }

    [Fact]
    public void A_reused_process_id_does_not_count_and_ended_processes_are_dropped()
    {
        Write($"{_id} {_start - 1} 0 0", "0 5 0 0", "x y z w", "", "1 2");
        Assert.False(LaunchedShells.Contains(_id));
        LaunchedShells.Add(_id);
        Assert.Equal([new LaunchedShells.Entry(_id, _start, _id, _start)], LaunchedShells.Read());
    }

    [Fact]
    public void A_damaged_file_is_ignored()
    {
        Assert.Empty(LaunchedShells.Parse(["12", "a 1 2 3", "1 2 3"]));
        Assert.Equal([new LaunchedShells.Entry(4, 7, 8, 9)], LaunchedShells.Parse(["4 7 8 9"]));
        Assert.Null(LaunchedShells.StartOf(0));
    }
}
