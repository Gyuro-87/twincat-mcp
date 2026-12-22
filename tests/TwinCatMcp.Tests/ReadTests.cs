using System.ComponentModel;
using System.Reflection;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;
using TwinCatMcp.Com;
using TwinCatMcp.Plc;
using TwinCatMcp.Safety;
using TwinCatMcp.Session;

namespace TwinCatMcp.Tests;

public sealed class PlcPathTests
{
    [Theory]
    [InlineData("Plc1/POUs/FB_Motor/Reset")]
    [InlineData("/Plc1/POUs/FB_Motor/Reset/")]
    [InlineData("TIPC^Plc1^Plc1 Project^POUs^FB_Motor^Reset")]
    public void Both_notations_give_the_same_path(string path) =>
        Assert.Equal(["Plc1", "POUs", "FB_Motor", "Reset"], PlcPath.Parse(path));

    [Fact]
    public void Project_name_is_optional_only_with_one_project()
    {
        Assert.Equal(("Plc1", new[] { "POUs", "MAIN" }), Assert.Single(PlcPath.Candidates(["POUs", "MAIN"], ["Plc1"])), Same);
        Assert.Empty(PlcPath.Candidates(["POUs", "MAIN"], ["Plc1", "Plc2"]));
        Assert.Equal(("Plc2", new[] { "POUs" }), Assert.Single(PlcPath.Candidates(["plc2", "POUs"], ["Plc1", "Plc2"])), Same);

        // A folder named like the project makes both readings possible; the caller decides by looking them up.
        Assert.Equal(2, PlcPath.Candidates(["Plc1", "MAIN"], ["Plc1"]).Count);

        static bool Same((string, string[]) a, (string, string[]) b) => a.Item1 == b.Item1 && a.Item2.SequenceEqual(b.Item2);
    }

    [Fact]
    public void Path_ending_must_match_whole_segments()
    {
        Assert.True(PlcPath.EndsWith("Plc1/POUs/FB_Motor/Reset", ["fb_motor", "reset"]));
        Assert.False(PlcPath.EndsWith("Plc1/POUs/MyFB_Motor", ["FB_Motor"]));
        Assert.Throws<ToolException>(() => PlcPath.Parse(" / "));
    }
}

public sealed class PlcCodeTests
{
    private static readonly PlcCode Code = new(
        "Plc1/POUs/FB_A", PlcKinds.FunctionBlock, "// őrző űrlap\nFUNCTION_BLOCK FB_A\nVAR\nEND_VAR\n", "a := 1;\nb := a;", null);

    [Fact]
    public void Format_shows_both_sections_and_the_hash()
    {
        var text = Code.Format();
        Assert.Equal(
            $"=== Plc1/POUs/FB_A (function_block) hash={Code.Hash}\n--- declaration\n// őrző űrlap\nFUNCTION_BLOCK FB_A\nVAR\nEND_VAR\n"
            + "--- implementation\na := 1;\nb := a;\n",
            text);
    }

    [Fact]
    public void Line_range_is_counted_per_section()
    {
        Assert.EndsWith("--- implementation, lines 2-2 of 2\nb := a;\n", Code.Format("implementation", 2, 99));
        Assert.DoesNotContain("declaration", Code.Format("implementation"));
    }

    [Fact]
    public void Hash_depends_on_content_and_on_the_section()
    {
        Assert.Equal(Code.Hash, (Code with { Path = "other" }).Hash);
        Assert.NotEqual(Code.Hash, new PlcCode("x", 604, Code.Declaration + " ", Code.Implementation, null).Hash);
        Assert.NotEqual(new PlcCode("x", 604, "a", "", null).Hash, new PlcCode("x", 604, "", "a", null).Hash);
        Assert.NotEqual(new PlcCode("x", 604, "a", null, null).Hash, new PlcCode("x", 604, "a", "", null).Hash);
    }

    [Fact]
    public void Diagram_is_named_and_not_shown()
    {
        var text = new PlcCode("Plc1/POUs/P", PlcKinds.Program, "PROGRAM P\n", null, "FBD").Format();
        Assert.Contains("FBD diagram, not available as text", text);
    }

    [Fact]
    public void Search_returns_section_and_line()
    {
        var hits = Code.Search(PlcCode.SearchPattern("ŐRZŐ", regex: false, caseSensitive: false)).ToList();
        Assert.Equal("Plc1/POUs/FB_A | declaration:1 | // őrző űrlap", Assert.Single(hits).ToString());
        Assert.Equal(2, Code.Search(PlcCode.SearchPattern(@"^\w :=", true, true)).Count());
        Assert.Empty(Code.Search(PlcCode.SearchPattern("a.:=", regex: false, caseSensitive: false)));
        Assert.Throws<ToolException>(() => PlcCode.SearchPattern("(", true, false));
    }
}

public sealed class VersionGuardTests
{
    private static readonly TwinCatInstallation Installed = new("3.1.4024.78", null, ["3.1.4022.30", "3.1.4024.78"]);

    private static string? Check(string? version, bool pinned = false, bool accept = false) =>
        VersionGuard.Check(new ProjectVersion(@"C:\x\a.tsproj", version, pinned), Installed, accept);

    [Fact]
    public void Installed_versions_open() => Assert.All(new[] { Check("3.1.4024.78"), Check("3.1.4022.30", pinned: true) }, Assert.Null);

    [Fact]
    public void Older_version_needs_consent()
    {
        Assert.NotNull(Check("3.1.4024.50"));
        Assert.Null(Check("3.1.4024.50", accept: true));
        Assert.NotNull(Check(null));
    }

    [Fact]
    public void Missing_pinned_and_newer_versions_are_always_refused()
    {
        Assert.Contains("pinned", Check("3.1.4024.50", pinned: true, accept: true));
        Assert.Contains("newer", Check("3.1.4026.10", accept: true));
    }
}

public sealed class SolutionFilesTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("twincat-mcp-tűrő-").FullName;

    public void Dispose() => Directory.Delete(_directory, true);

    [Fact]
    public void Versions_are_read_through_the_solution()
    {
        Directory.CreateDirectory(Path.Combine(_directory, "a"));
        File.WriteAllText(Path.Combine(_directory, "a", "a.tsproj"), """<?xml version="1.0"?><TcSmProject TcVersion="3.1.4024.7" TcVersionFixed="true"/>""");
        File.WriteAllText(Path.Combine(_directory, "b.tsproj"), """<?xml version="1.0"?><TcSmProject TcVersion="3.1.4024.78"><Project/></TcSmProject>""");
        var solution = Path.Combine(_directory, "s.sln");
        File.WriteAllText(
            solution,
            """
            Microsoft Visual Studio Solution File, Format Version 12.00
            Project("{B1E792BE-AA5F-4E3C-8C82-674BF9C0715B}") = "a", "a\a.tsproj", "{1}"
            EndProject
            Project("{B1E792BE-AA5F-4E3C-8C82-674BF9C0715B}") = "b", "b.tsproj", "{2}"
            EndProject
            Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "Docs", "Docs", "{3}"
            EndProject
            """);
        var versions = SolutionFiles.ReadVersions(solution);
        Assert.Equal([("3.1.4024.7", true), ("3.1.4024.78", false)], versions.Select(v => (v.Version!, v.Pinned)));
        Assert.Throws<ToolException>(() => SolutionFiles.ReadVersions(Path.Combine(_directory, "missing.sln")));
    }

    [Fact]
    public void Version_changes_by_a_tool_are_named()
    {
        var file = Path.Combine(_directory, "p.tsproj");
        File.WriteAllText(file, """<?xml version="1.0"?><TcSmProject TcVersion="3.1.4022.14"/>""");
        var before = SolutionFiles.Versions(file);
        Assert.Empty(SolutionFiles.VersionChanges(before, SolutionFiles.Versions(file)));
        File.WriteAllText(file, """<?xml version="1.0"?><TcSmProject TcVersion="3.1.4024.78" TcVersionFixed="true"/>""");
        var change = Assert.Single(SolutionFiles.VersionChanges(before, SolutionFiles.Versions(file)));
        Assert.Contains("TcVersion 3.1.4022.14 -> 3.1.4024.78, TcVersionFixed=\"true\" added", change);
        Assert.Contains("p.tsproj", change);
        Assert.Empty(SolutionFiles.Versions(Path.Combine(_directory, "missing.tsproj")));
    }

    [Fact]
    public void Broken_project_is_an_error()
    {
        var file = Path.Combine(_directory, "c.tsproj");
        File.WriteAllText(file, "<<<<<<< HEAD");
        Assert.Throws<ToolException>(() => SolutionFiles.ReadVersions(file));
    }

    [Theory]
    [InlineData("a.sln")]
    [InlineData(@"C:\x\a.plcproj")]
    public void Only_full_solution_or_project_paths(string path) => Assert.Throws<ToolException>(() => SolutionFiles.Normalize(path));

    [Fact]
    public void Folder_outside_git_is_recognised() => Assert.Null(GitState.Read(_directory).WorkTree);
}

public sealed class RunningObjectTableTests
{
    [Theory]
    [InlineData("!TcXaeShell.DTE.15.0:22060", "TcXaeShell.DTE.15.0", 22060)]
    [InlineData("!VisualStudio.DTE.17.0:1", "VisualStudio.DTE.17.0", 1)]
    public void Shell_monikers_are_read(string name, string progId, int processId)
    {
        Assert.True(RunningObjectTable.TryParse(name, out var p, out var id));
        Assert.Equal((progId, processId), (p, id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(@"C:\x\a.sln")]
    [InlineData("!{A731B066-C381-4701-926E-AF470E987D80}")]
    [InlineData("!TcXaeShell.DTE.15.0")]
    public void Other_monikers_are_ignored(string? name) => Assert.False(RunningObjectTable.TryParse(name, out _, out _));
}

/// <summary>What the model can reach. A new tool must be added here on purpose.</summary>
public sealed class ToolSurfaceTests
{
    private static readonly string[] Expected =
    [
        "add_library", "add_visu_elements", "browse_project", "check_all_objects", "check_visualizations", "close_project", "compile_project", "configure_task", "create_action", "create_dut", "create_folder", "create_gvl", "create_method",
        "create_or_replace_pou", "create_pou", "create_project", "create_property", "create_visualization", "delete_object", "delete_visu_elements", "export_plcopen", "find_references", "get_all_pou_code", "get_compile_messages", "get_library_info", "get_pou_code",
        "get_project_info", "get_visualization", "get_xae_status", "import_plcopen", "launch_xae", "link_io", "list_io_links", "list_project_libraries", "list_tasks", "list_visu_element_types", "list_visualizations", "open_project", "remove_library", "rename_object", "rename_symbol", "replace_in_pou",
        "save_project", "search_code", "search_libraries", "set_pou_code", "set_visualization_interface", "shutdown_xae", "unlink_io", "update_visu_elements",
    ];

    private static readonly List<MethodInfo> Tools = typeof(Cli).Assembly.GetTypes()
        .SelectMany(t => t.GetMethods())
        .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() is not null)
        .ToList();

    [Fact]
    public void Tool_list_is_exact() =>
        Assert.Equal(Expected, Tools.Select(m => m.GetCustomAttribute<McpServerToolAttribute>()!.Name!).Order(StringComparer.Ordinal));

    [Fact]
    public void Descriptions_are_short() =>
        Assert.All(Tools, m => Assert.InRange(m.GetCustomAttribute<DescriptionAttribute>()!.Description.Length, 30, 160));

    [Fact]
    public void Guides_are_compiled_in()
    {
        var uris = typeof(Cli).Assembly.GetTypes().SelectMany(t => t.GetMethods())
            .Select(m => m.GetCustomAttribute<McpServerResourceAttribute>()?.UriTemplate).OfType<string>().Order(StringComparer.Ordinal);
        Assert.Equal(["twincat://guide/st-dialect", "twincat://guide/workflow"], uris);
        Assert.Contains("DINT_TO_INT", TwinCatMcp.Tools.GuideResources.StDialect());
        Assert.Contains("expectedHash", TwinCatMcp.Tools.GuideResources.Workflow());
    }

    [Fact]
    public void Source_contains_no_runtime_call()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "TwinCatMcp.sln")))
        {
            root = Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar))!;
        }

        var forbidden = new Regex(@"ActivateConfiguration|StartRestartTwinCAT|SetTargetNetId|GenerateBootProject|ScanDevices|AutoSaveProjectToTarget|ConsumeMappingInfo|ClearMappingInfo|\.Log(in|off)\s*\(|LoginCmd");
        var files = Directory.EnumerateFiles(Path.Combine(root, "src", "TwinCatMcp"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\")).ToList();
        Assert.All(files, f => Assert.DoesNotMatch(forbidden, File.ReadAllText(f)));

        // Raw XML reaches XAE only at two places, built from checked values (SPEC_0_2): task settings and a library namespace.
        Assert.Equal(["Libraries.cs", "Tasks.cs"], files.Where(f => File.ReadAllText(f).Contains("ConsumeXml(", StringComparison.Ordinal)).Select(Path.GetFileName).Order());
        foreach (var name in new[] { "Libraries.cs", "Tasks.cs" })
        {
            Assert.Single(Regex.Matches(File.ReadAllText(files.Single(f => f.EndsWith(@"\" + name, StringComparison.Ordinal))), @"\.ConsumeXml\("));
        }
    }
}
