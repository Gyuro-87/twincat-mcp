using System.Runtime.InteropServices;
using TwinCatMcp.Plc;
using TwinCatMcp.Session;

namespace TwinCatMcp.Tests;

/// <summary>Backup and restore when a visualization is replaced (SPEC_0_6 section 2). Every step fails once.</summary>
public sealed class VisuReplacementTests : IDisposable
{
    private const string Path1 = "Plc1/VISUs/VIS_Page";
    private const string Name = "VIS_Page";
    private const string Solution = @"C:\Work\Line\Line.sln";
    private const string ProjectFile = @"C:\Work\Line\Line\Plc1\VISUs\VIS_Page.TcVIS";
    private static readonly byte[] Old = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "VIS_Page.TcVIS"));
    private static readonly string New = Changed("Uj_elem", "Uj_elem2");

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"twincat-mcp-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    private static string Changed(string from, string to) => VisuReplacement.Decode(Old).Replace(from, to);

    private static COMException Gone() => new("gone", unchecked((int)0x800706BA));

    /// <summary>XAE in memory. Before a step runs, Before may throw; Loads decides whether an import is accepted.</summary>
    private sealed class FakeTarget : IVisuTarget
    {
        private readonly Dictionary<string, byte[]> _objects = new() { [Name] = Old };
        private byte[]? _file = Old;

        public List<string> Steps { get; } = [];
        public Action<string, int> Before { get; init; } = (_, _) => { };
        public Func<int, bool> Loads { get; init; } = _ => true;
        public Func<byte[], byte[]> Stores { get; init; } = c => c;
        public byte[]? Saved => _file;
        public bool TrialLeft => _objects.ContainsKey(VisuReplacement.TrialName);

        private int Step(string step)
        {
            Steps.Add(step);
            var count = Steps.Count(s => s == step);
            Before(step, count);
            return count;
        }

        public bool Import(string name, byte[] content)
        {
            var step = name == VisuReplacement.TrialName ? "trial" : "import";
            var count = Step(step);
            if (step == "import" && !Loads(count))
            {
                return false;
            }

            Assert.False(_objects.ContainsKey(name), "XAE would ask whether to overwrite it");
            _objects[name] = content;
            return true;
        }

        public void Remove(string name)
        {
            Step("remove " + name);
            _objects.Remove(name);
        }

        public void Delete()
        {
            Step("delete");
            _objects.Remove(Name);
        }

        public void Save()
        {
            Step("save");
            _file = _objects.TryGetValue(Name, out var content) ? Stores(content) : null;
        }

        public byte[] Read()
        {
            Step("read");
            return _file ?? throw new FileNotFoundException("missing");
        }
    }

    private void Run(FakeTarget target) => VisuReplacement.Run(target, Path1, New, New, old => VisuBackup.Create(Solution, Path1, ProjectFile, old, _folder));

    private ToolException Fails(FakeTarget target) => Assert.Throws<ToolException>(() => Run(target));

    private string[] Backups() => Directory.Exists(_folder) ? Directory.GetFiles(_folder, "*.TcVIS") : [];

    /// <summary>The only backup has the old bytes and is named in the error.</summary>
    private void AssertKept(ToolException error)
    {
        var file = Assert.Single(Backups());
        Assert.Equal(Old, File.ReadAllBytes(file));
        Assert.Contains(file, error.Message);
    }

    private static void AssertRestored(FakeTarget target, ToolException error)
    {
        Assert.Contains("The old content is back", error.Message);
        Assert.Equal(Old, target.Saved);
    }

    [Fact]
    public void Success_leaves_no_backup()
    {
        var target = new FakeTarget
        {
            Before = (step, _) =>
            {
                if (step is "trial" or "delete")
                {
                    Assert.Equal(step == "delete" ? 1 : 0, Backups().Length);
                }
            },
        };
        Run(target);
        Assert.Equal(VisuReplacement.Encode(New), target.Saved);
        Assert.Empty(Directory.GetFiles(_folder));
        Assert.False(target.TrialLeft);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Failed_trial_touches_nothing(bool throws)
    {
        var target = new FakeTarget { Before = (step, _) => _ = step == "trial" && throws ? throw new IOException("disk") : 0 };
        if (throws)
        {
            Assert.Throws<IOException>(() => Run(target));
        }
        else
        {
            var refusing = new RefusingTrial(target);
            Assert.Contains("Nothing was changed", Assert.Throws<ToolException>(() =>
                VisuReplacement.Run(refusing, Path1, New, New, old => VisuBackup.Create(Solution, Path1, ProjectFile, old, _folder))).Message);
        }

        Assert.DoesNotContain("delete", target.Steps);
        Assert.False(target.TrialLeft);
        Assert.Empty(Backups());
    }

    private sealed class RefusingTrial(IVisuTarget target) : IVisuTarget
    {
        public bool Import(string name, byte[] content) => name != VisuReplacement.TrialName && target.Import(name, content);
        public void Remove(string name) => target.Remove(name);
        public void Delete() => target.Delete();
        public void Save() => target.Save();
        public byte[] Read() => target.Read();
    }

    [Fact]
    public void Without_a_backup_nothing_is_deleted()
    {
        var file = Path.GetTempFileName(); // a file where the folder should be
        try
        {
            var target = new FakeTarget();
            var error = Assert.Throws<ToolException>(() => VisuReplacement.Run(target, Path1, New, New, old => VisuBackup.Create(Solution, Path1, ProjectFile, old, file)));
            Assert.Contains("Nothing was changed", error.Message);
            Assert.DoesNotContain("delete", target.Steps);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Refused_import_is_restored()
    {
        var target = new FakeTarget { Loads = n => n > 1 };
        var error = Fails(target);
        AssertRestored(target, error);
        AssertKept(error);
    }

    [Theory]
    [InlineData("delete", 1)]
    [InlineData("import", 1)]
    [InlineData("save", 1)]
    [InlineData("read", 2)] // the first one reads the old content
    public void Exception_in_a_step_is_restored(string failing, int time)
    {
        var target = new FakeTarget { Before = (step, n) => _ = step == failing && n == time ? throw new IOException("broken step") : 0 };
        var error = Fails(target);
        Assert.Contains("broken step", error.Message);
        AssertRestored(target, error);
        AssertKept(error);
    }

    [Fact]
    public void Other_content_than_written_is_restored()
    {
        var other = VisuReplacement.Encode(Changed("Uj_elem", "Other"));
        var target = new FakeTarget { Stores = c => c.AsSpan().SequenceEqual(Old) ? c : other };
        var error = Fails(target);
        Assert.Contains("stored another content", error.Message);
        Assert.Matches("for \\S+: \\S", error.Message); // says what differs
        AssertRestored(target, error);
        AssertKept(error);
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("import")]
    [InlineData("save")]
    [InlineData("other")]
    public void Failed_restore_names_the_backup(string how)
    {
        var target = new FakeTarget
        {
            Loads = n => how != "refused" && n > 1,
            Before = (step, n) => _ = (how == "import" && step == "import" && n == 2) || (how == "save" && step == "save") ? throw new IOException("broken restore") : 0,
            Stores = c => how == "other" ? VisuReplacement.Encode(New) : c,
        };
        var error = Fails(target);
        Assert.DoesNotContain("is back", error.Message);
        Assert.Contains("from git", error.Message);
        AssertKept(error);
    }

    [Theory]
    [InlineData("delete", 1, 0)]
    [InlineData("import", 1, 1)]
    [InlineData("save", 1, 1)]
    [InlineData("read", 2, 1)]
    [InlineData("import", 2, 2)] // during the restore
    public void Without_XAE_nothing_more_is_tried(string failing, int time, int imports)
    {
        var target = new FakeTarget
        {
            Loads = n => time == 1 || failing == "read",
            Before = (step, n) => _ = step == failing && n == time ? throw Gone() : 0,
        };
        var error = Fails(target);
        Assert.Contains("outcome is unknown", error.Message);
        Assert.Contains(ProjectFile, error.Message);
        Assert.Equal(failing, target.Steps[^1]);
        Assert.Equal(imports, target.Steps.Count(s => s == "import"));
        Assert.True(XaeGateway.IsGone(error)); // so the gateway resets the session and nothing is saved afterwards
        AssertKept(error);
    }

    [Fact]
    public void Backup_is_reported_once_and_only_for_its_solution()
    {
        Assert.Empty(VisuBackup.Left(Solution, _folder));
        var first = VisuBackup.Create(Solution, Path1, ProjectFile, Old, _folder);
        var second = VisuBackup.Create(Solution, Path1, ProjectFile, Old, _folder);
        VisuBackup.Create(@"C:\Work\Other\Other.sln", Path1, ProjectFile, Old, _folder);
        Assert.NotEqual(first.File, second.File);
        Assert.Matches(@"^\d{8}-\d{6}-\d{3}_VIS_Page\.TcVIS$", Path.GetFileName(first.File));
        Assert.Contains(Solution, File.ReadAllText(Path.ChangeExtension(first.File, ".txt")));

        var left = VisuBackup.Left(Solution.ToUpperInvariant(), _folder);
        Assert.Equal([first.File, second.File], left.Select(b => b.File));
        Assert.Contains(first.File, left[0].Describe());
        Assert.Contains(Path1, left[0].Describe());

        left[0].MarkReported();
        Assert.Equal([second.File], VisuBackup.Left(Solution, _folder).Select(b => b.File));
        Assert.True(File.Exists(first.File));
    }

    [Fact]
    public void Released_server_has_no_fault_switch()
    {
        Assert.Null(typeof(VisuBackup).Assembly.GetType("TwinCatMcp.Plc.VisuFaults"));
        Assert.DoesNotContain("faults", ServerInfo.Version);
    }

    // ---- several visualizations and code as one change (SPEC_0_6 3.1)

    private ToolException? RunAll(FakeTarget[] targets, List<string> work, Action? during = null)
    {
        var jobs = targets.Select(t => new VisuJob(t, Path1, New, New, old => VisuBackup.Create(Solution, Path1, ProjectFile, old, _folder))).ToList();
        return Record.Exception(() => VisuReplacement.RunAll(jobs, new VisuSideWork(
            () =>
            {
                Assert.Equal(targets.Length, Backups().Length); // all old files are kept before anything changes
                Assert.All(targets, t => Assert.DoesNotContain("delete", t.Steps));
                during?.Invoke();
                work.Add("do");
            },
            () => work.Add("undo")))) as ToolException;
    }

    [Fact]
    public void Several_are_replaced_after_the_code()
    {
        var work = new List<string>();
        FakeTarget[] targets = [new(), new(), new()];
        targets[2] = new FakeTarget { Before = (step, _) => _ = step == "delete" ? Assert.IsType<int>(Backups().Length == 3 ? 3 : throw new InvalidOperationException("a backup is gone")) : 0 };
        Assert.Null(RunAll(targets, work));
        Assert.Equal(["do"], work);
        Assert.All(targets, t => Assert.Equal(VisuReplacement.Encode(New), t.Saved));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void One_refused_trial_stops_all()
    {
        var work = new List<string>();
        FakeTarget[] targets = [new(), new() { Before = (step, _) => _ = step == "trial" ? throw new ToolException("no") : 0 }];
        Assert.NotNull(RunAll(targets, work));
        Assert.Empty(work);
        Assert.All(targets, t => Assert.Equal(Old, t.Saved));
        Assert.Empty(Backups());
    }

    [Fact]
    public void Failed_code_leaves_the_visualizations_alone()
    {
        var work = new List<string>();
        FakeTarget[] targets = [new(), new()];
        Assert.Equal("code", RunAll(targets, work, () => throw new ToolException("code"))?.Message);
        Assert.Empty(work);
        Assert.All(targets, t => Assert.DoesNotContain("delete", t.Steps));
        Assert.Empty(Backups());
    }

    [Fact]
    public void Failure_at_the_second_puts_the_first_and_the_code_back()
    {
        var work = new List<string>();
        FakeTarget[] targets = [new(), new() { Loads = n => n > 1 }, new()];
        var error = RunAll(targets, work);
        Assert.Contains("Everything else of this change was put back", error?.Message);
        Assert.Equal(["do", "undo"], work);
        Assert.All(targets, t => Assert.Equal(Old, t.Saved));
        Assert.DoesNotContain("delete", targets[2].Steps);
        AssertKept(error!);
    }

    [Fact]
    public void First_that_cannot_be_put_back_is_named_with_its_backup()
    {
        var work = new List<string>();
        FakeTarget[] targets = [new() { Loads = n => n == 1 }, new() { Loads = n => n > 1 }];
        var error = RunAll(targets, work);
        Assert.Contains("has not got its old content back", error?.Message);
        Assert.Equal(["do", "undo"], work);
        Assert.Equal(2, Backups().Length);
        Assert.All(Backups(), b => Assert.Contains(b, error!.Message));
    }

    [Fact]
    public void End_of_XAE_keeps_and_names_all_backups()
    {
        var work = new List<string>();
        FakeTarget[] targets = [new(), new() { Before = (step, _) => _ = step == "import" ? throw Gone() : 0 }, new()];
        var error = RunAll(targets, work);
        Assert.True(XaeGateway.IsGone(error!));
        Assert.Equal(["do"], work); // nothing more is tried
        Assert.Equal(3, Backups().Length);
        Assert.All(Backups(), b => Assert.Contains(b, error!.Message));
    }
}
