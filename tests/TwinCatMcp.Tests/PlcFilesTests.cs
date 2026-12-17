using TwinCatMcp.Session;

namespace TwinCatMcp.Tests;

/// <summary>Files that make XAE crash are found before it is started (SPEC_0_6 section 2).</summary>
public sealed class PlcFilesTests : IDisposable
{
    private const string Good = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<TcPlcObject><Visu Name=\"V\" /></TcPlcObject>";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"twincat-mcp őrző {Guid.NewGuid():N}");
    private readonly string _backups;
    private readonly string _plc;

    public PlcFilesTests()
    {
        _backups = Path.Combine(_root, "backup");
        _plc = Path.Combine(_root, "Gép sor", "Fűtés", "Plc 1");
        Directory.CreateDirectory(Path.Combine(_plc, "Képek őr"));
        File.WriteAllText(Solution, "\nProject(\"{B1E792BE}\") = \"Fűtés\", \"Fűtés\\Fűtés.tsproj\", \"{FD4F}\"\nEndProject\n");
        File.WriteAllText(Project, "<TcSmProject TcVersion=\"3.1.4024.78\"><Project><Plc><Project Name=\"Plc 1\" PrjFilePath=\"Plc 1\\Plc 1.plcproj\" /></Plc></Project></TcSmProject>");
        List("Képek őr\\VIS_A.TcVIS", "Képek őr\\VIS_B.TcVIS", "VIS_%28C%29.TcVIS", "Képek őr\\FB_Őr.TcPOU", "Képek őr\\GVL.TcGVL", "Képek őr\\ST.TcDUT", "Képek őr\\I_Őr.TcIO", "PlcTask.TcTTO", "Texts.TcGTLO", "Visualization Manager.TcVMO");
        foreach (string file in (string[])[A, B, Pou, .. Others, Path.Combine(_plc, "VIS_(C).TcVIS")])
        {
            File.WriteAllText(file, Good);
        }
    }

    private string Solution => Path.Combine(_root, "Gép sor", "Gép sor.sln");
    private string Project => Path.Combine(_root, "Gép sor", "Fűtés", "Fűtés.tsproj");
    private string PlcProject => Path.Combine(_plc, "Plc 1.plcproj");
    private string A => Path.Combine(_plc, "Képek őr", "VIS_A.TcVIS");
    private string B => Path.Combine(_plc, "Képek őr", "VIS_B.TcVIS");

    private string Pou => Path.Combine(_plc, "Képek őr", "FB_Őr.TcPOU");

    private string[] Others => [Path.Combine(_plc, "Képek őr", "GVL.TcGVL"), Path.Combine(_plc, "Képek őr", "ST.TcDUT"), Path.Combine(_plc, "Képek őr", "I_Őr.TcIO"),
        Path.Combine(_plc, "PlcTask.TcTTO"), Path.Combine(_plc, "Texts.TcGTLO"), Path.Combine(_plc, "Visualization Manager.TcVMO")];

    public void Dispose() => Directory.Delete(_root, true);

    private void List(params string[] files) => File.WriteAllText(PlcProject,
        $"<Project><ItemGroup>{string.Concat(files.Select(f => $"<Compile Include=\"{f}\"><SubType>Code</SubType></Compile>"))}<Compile Include=\"POUs\\Plc 1.tmc\" /></ItemGroup></Project>");

    private string Refusal(string path, bool isOpen = false) =>
        Assert.Throws<ToolException>(() => PlcFiles.Refuse(path, isOpen, _backups)).Message;

    private static void Break(string file, string how)
    {
        switch (how)
        {
            case "missing":
                File.Delete(file);
                break;
            case "empty":
                File.WriteAllBytes(file, []);
                break;
            default:
                File.WriteAllText(file, Good[..^20]);
                break;
        }
    }

    [Fact]
    public void Complete_project_is_accepted()
    {
        PlcFiles.Refuse(Solution, false, _backups);
        PlcFiles.Refuse(Project, true, _backups);
    }

    [Theory]
    [InlineData("missing", "is missing")]
    [InlineData("empty", "is empty")]
    [InlineData("cut", "is not readable XML")]
    public void Broken_file_is_refused_without_a_backup(string how, string reason)
    {
        foreach (var file in new[] { A, Pou }.Concat(Others))
        {
            RefusedWithoutBackup(file, how, reason);
            File.WriteAllText(file, Good);
        }
    }

    private void RefusedWithoutBackup(string file, string how, string reason)
    {
        Break(file, how);
        foreach (var path in new[] { Solution, Project })
        {
            var message = Refusal(path);
            Assert.Contains($"{file} {reason}", message);
            Assert.Contains("from git", message);
            Assert.DoesNotContain(B, message);
            Assert.DoesNotContain("close XAE", message);
            Assert.Equal(how == "missing", message.Contains("checkout HEAD") && message.Contains("not committed"));
        }
    }

    [Fact]
    public void Two_files_are_listed_each_with_its_own_way_back()
    {
        Break(A, "missing");
        Break(B, "cut");
        VisuBackup.Create(Solution, "Plc 1/Képek őr/VIS_A", A, [1], _backups);
        var newest = VisuBackup.Create(Solution, "Plc 1/Képek őr/VIS_A", A, [2], _backups);
        newest.MarkReported(); // a reported one counts too
        var lines = Refusal(Project).Split('\n');
        Assert.Contains(newest.File, Assert.Single(lines, l => l.StartsWith($"- {A} is missing", StringComparison.Ordinal)));
        Assert.Contains($"Copy-Item -LiteralPath '{newest.File}' -Destination '{A}'", Assert.Single(lines, l => l.Contains("Copy-Item")));
        Assert.Contains("from git", Assert.Single(lines, l => l.StartsWith($"- {B} is not readable XML", StringComparison.Ordinal)));
        Assert.Single(lines, l => l.Contains("restore the file from git") && l.Contains("older than the last commit"));
    }

    private static string Object(string tag, string name, string body = "") =>
        $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<TcPlcObject><{tag} Name=\"{name}\"><Declaration><![CDATA[{body}]]></Declaration></{tag}></TcPlcObject>";

    private string CutOff(string inside = "GVL")
    {
        var renamed = Path.Combine(_plc, "Képek őr", "GVL_Új's.TcGVL");
        File.Delete(Others[0]);
        File.WriteAllText(renamed, Object("GVL", inside));
        return renamed;
    }

    [Fact]
    public void Solution_opened_again_is_checked_again()
    {
        var (opening, first) = (new CheckedOpening(), new object());
        Assert.False(opening.Is("a.sln", first));
        opening.Set("a.sln", first);
        Assert.True(opening.Is("a.sln", first));
        Assert.False(opening.Is("a.sln", new object()));
        Assert.False(opening.Is("b.sln", first));
        opening.Clear();
        Assert.False(opening.Is("a.sln", first));
    }

    [Fact]
    public void Cut_off_rename_is_recognized()
    {
        var renamed = CutOff();
        Assert.Equal(renamed, PlcFiles.RenamedTo(Others[0]));
        var message = Refusal(Solution);
        Assert.Contains($"Rename-Item -LiteralPath '{renamed.Replace("'", "''")}' -NewName 'GVL.TcGVL'", message);
        Assert.DoesNotContain("checkout", message);
        File.Move(renamed, Others[0]);
        PlcFiles.Refuse(Solution, false, _backups);
    }

    [Fact]
    public void Cut_off_rename_is_not_undone_when_other_files_use_the_new_name()
    {
        CutOff();
        File.WriteAllText(Pou, Object("POU", "FB_Őr", "x := gvl_új's.bRun;"));
        Assert.Null(PlcFiles.RenamedTo(Others[0]));
        Assert.Contains("checkout HEAD", Refusal(Solution));
        Assert.DoesNotContain("Rename-Item", Refusal(Solution));
    }

    [Fact]
    public void Cut_off_rename_needs_one_unlisted_file_with_the_old_name()
    {
        File.Delete(CutOff("GVL_Új's"));
        Assert.Null(PlcFiles.RenamedTo(Others[0]));
        var renamed = CutOff("GVL_Új's"); // the save had already reached the object itself
        Assert.Null(PlcFiles.RenamedTo(Others[0]));
        File.WriteAllText(renamed, Object("GVL", "GVL"));
        File.WriteAllText(Path.Combine(_plc, "Copy.TcGVL"), Object("GVL", "GVL"));
        Assert.Null(PlcFiles.RenamedTo(Others[0]));
        File.Delete(renamed);
        File.Delete(Path.Combine(_plc, "Copy.TcGVL"));
        File.WriteAllText(Path.Combine(_plc, "Copy.TcPOU"), Object("POU", "GVL")); // another type
        Assert.Null(PlcFiles.RenamedTo(Others[0]));
    }

    [Fact]
    public void Open_solution_must_be_closed_without_saving_first()
    {
        Break(A, "missing");
        Assert.Contains("close XAE without saving", Refusal(Solution, isOpen: true));
    }

    [Fact]
    public void File_deleted_on_purpose_is_no_problem()
    {
        Break(A, "missing");
        List("Képek őr\\VIS_B.TcVIS");
        PlcFiles.Refuse(Solution, false, _backups);
    }

    [Fact]
    public void Escaped_control_character_is_not_broken()
    {
        File.WriteAllText(Pou, "<TcPlcObject><POU>s := '&#x1;';</POU></TcPlcObject>");
        PlcFiles.Refuse(Solution, false, _backups);
    }

    [Fact]
    public void File_in_use_is_not_taken_for_broken()
    {
        using var open = new FileStream(A, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        PlcFiles.Refuse(Solution, false, _backups);
    }

    [Theory]
    [InlineData(@"..\..\Plc 1\Plc 1.plcproj")]
    [InlineData(@"Plc 1\Plc 1.plcproj")]
    public void Plc_project_in_its_own_file_is_followed(string relative)
    {
        File.WriteAllText(Project, "<TcSmProject><Project><Plc><Project File=\"Plc 1.xti\" /></Plc></Project></TcSmProject>");
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Gép sor", "Fűtés", "_Config", "PLC")).FullName;
        File.WriteAllText(Path.Combine(folder, "Plc 1.xti"), $"<TcSmItem><Project PrjFilePath=\"{relative}\" /></TcSmItem>");
        Break(A, "missing");
        Assert.Contains(A, Refusal(Solution));
    }

    [Fact]
    public void Backup_note_has_all_full_paths()
    {
        var backup = VisuBackup.Create(Solution, "Plc 1/Képek őr/VIS_A", A, [1], _backups);
        Assert.Equal(
            [$"Solution: {Solution}", $"PlcProject: {PlcProject}", $"File: {A}", "Object: Plc 1/Képek őr/VIS_A"],
            File.ReadAllLines(Path.ChangeExtension(backup.File, ".txt")).Take(4));
    }

    [Fact]
    public void Files_that_are_not_open_do_not_wait()
    {
        File.SetAttributes(A, FileAttributes.ReadOnly);
        File.Delete(B);
        var time = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(PlcFiles.WaitUntilFree(Solution, TimeSpan.FromSeconds(30)));
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(10));
        File.SetAttributes(A, FileAttributes.Normal);
    }

    [Fact]
    public void A_file_that_another_program_only_reads_is_named()
    {
        foreach (string file in (string[])[Solution, Project, PlcProject, A, Pou, .. Others])
        {
            using var reader = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Assert.Equal(file, PlcFiles.WaitUntilFree(Solution, TimeSpan.Zero));
        }
    }

    [Fact]
    public async Task A_file_that_is_closed_in_time_is_waited_for()
    {
        var reader = new FileStream(Others[4], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var waiting = Task.Run(() => PlcFiles.WaitUntilFree(Solution, TimeSpan.FromSeconds(30)));
        await Task.Delay(300);
        Assert.False(waiting.IsCompleted);
        reader.Dispose();
        Assert.Null(await waiting);
    }
}
