using System.Runtime.InteropServices;
using System.Text;
using TwinCatMcp.Plc;
using TwinCatMcp.Tools;
using Xunit;

namespace TwinCatMcp.Tests;

/// <summary>Text ids of visualizations over several pages and PLC projects (SPEC_0_6 section 4, PROBES T1 - T4).</summary>
public sealed class VisuTextIdsTests
{
    private static readonly string Page = new UTF8Encoding(false).GetString(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "VIS_Page.TcVIS")));

    /// <summary>The same page with other texts under the same ids, as two pages written while XAE took no text into the list.</summary>
    private static readonly string Other = Page.Replace("\"Nézet 2\"", "\"Másik 2\"").Replace("\"Nézet 3\"", "\"Másik 3\"");

    private static List<PageText> Texts(string page, string text) => VisuTextIds.PageTexts(page, text).ToList();

    private static List<TextRow> ListOf(IEnumerable<PageText> texts) => texts.Select(t => new TextRow(t.Id, t.Text)).DistinctBy(r => r.Id).ToList();

    private static string Gtl(params (string Id, string Text)[] rows) =>
        "\uFEFF<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<TcPlcObject><GlobalTextList><XmlArchive><Data><o><l n=\"TextList\">"
        + string.Concat(rows.Select(r => $"<o><v n=\"TextID\">\"{r.Id}\"</v><v n=\"TextDefault\">\"{r.Text.Replace("<", "&lt;")}\"</v><l n=\"LanguageTexts\" /></o>"))
        + "</l></o></Data></XmlArchive></GlobalTextList></TcPlcObject>";

    [Fact]
    public void Page_texts_are_read_with_their_ids()
    {
        var texts = Texts("Plc1/VIS_A", Page);
        Assert.Equal(8, texts.Count); // the element with an empty text has none
        Assert.Equal(("árvíztűrő ÜTVEFÚRÓGÉP", "1"), (texts[0].Text, texts[0].Id));
        Assert.Contains(texts, t => t is { Text: "Szöveg 1", Id: "117" });
        Assert.All(texts, t => Assert.Equal("Plc1/VIS_A", t.Page));
    }

    [Fact]
    public void A_new_text_gets_no_id_that_a_page_uses_although_the_list_is_empty()
    {
        var texts = VisuTexts.Parse([], [Page]);
        Assert.Equal("8", texts.IdOf("Neu"));
        Assert.Equal("8", texts.IdOf("Neu"));
        Assert.Equal("9", texts.IdOf("Neu 2"));
        Assert.Equal("2", texts.IdOf("Nézet 2")); // the same text keeps the id of its page
        Assert.Equal("117", texts.IdOf("Szöveg 1"));
    }

    [Fact]
    public void The_list_decides_before_the_pages_and_the_first_page_before_the_next()
    {
        var texts = VisuTexts.Of([new TextRow("2", "Listed")], Texts("A", Page).Concat(Texts("B", Other)));
        Assert.Equal("2", texts.IdOf("Listed"));
        Assert.Equal("8", texts.IdOf("Nézet 2")); // its id holds another text in the list
        Assert.Equal("3", texts.IdOf("Nézet 3")); // page A was first
        Assert.Equal("9", texts.IdOf("Másik 2"));
        Assert.Equal("10", texts.IdOf("Másik 3"));
    }

    [Fact]
    public void Colliding_pages_are_found_and_repaired_with_unique_ids()
    {
        var a = Texts("Plc1/VIS_A", Page);
        var list = ListOf(a); // XAE took the texts of page A into the list, those of page B not
        var pages = a.Concat(Texts("Plc1/VIS_B", Other)).ToList();
        var findings = VisuTextIds.Check(list, pages, null);
        Assert.False(findings.Clean);
        Assert.Equal(2, findings.Collisions.Count);
        Assert.Contains("id 2: \"Nézet 2\" (GlobalTextList), \"Nézet 2\" (Plc1/VIS_A | ", findings.Collisions[0]);
        Assert.Contains("\"Másik 2\" (Plc1/VIS_B | ", findings.Collisions[0]);
        Assert.Empty(findings.NotInList);
        Assert.Equal(["Plc1/VIS_B"], findings.PagesToRepair);

        var editor = new VisuEditor(Other, VisuTexts.Of(list, pages));
        Assert.Equal(2, editor.RenumberTexts());
        var repaired = Texts("Plc1/VIS_B", editor.Result());
        Assert.Equal(("Másik 2", "8"), (repaired[1].Text, repaired[1].Id));
        Assert.Equal(("Másik 3", "9"), (repaired[2].Text, repaired[2].Id));

        // After the import XAE takes the new texts into the list.
        var after = a.Concat(repaired).ToList();
        Assert.True(VisuTextIds.Check(ListOf(after), after, null).Clean);
    }

    [Fact]
    public void Repair_changes_only_the_id_members()
    {
        var editor = new VisuEditor(Other, VisuTexts.Of(ListOf(Texts("A", Page)), Texts("A", Page).Concat(Texts("B", Other))));
        editor.RenumberTexts();
        var after = editor.Result();
        Assert.Equal("", VisuEditor.Diff(Other, after)); // the diff leaves text ids out
        Assert.Equal(Other.TrimStart('\uFEFF').Length, after.TrimStart('\uFEFF').Length); // "2" -> "8", "3" -> "9"
        Assert.Equal(Page.TrimStart('\uFEFF'), new VisuEditor(Page, VisuTexts.Parse([], [Page])).Result().TrimStart('\uFEFF'));
    }

    [Fact]
    public void Texts_missing_from_the_list_need_an_import_but_keep_their_ids()
    {
        var pages = Texts("Plc1/VIS_A", Page);
        var findings = VisuTextIds.Check([], pages, null);
        Assert.Equal(8, findings.NotInList.Count);
        Assert.Empty(findings.Collisions);
        Assert.Equal(["Plc1/VIS_A"], findings.PagesToRepair);
        Assert.Equal(0, new VisuEditor(Page, VisuTexts.Of([], pages)).RenumberTexts());
    }

    [Fact]
    public void A_text_without_id_gets_one()
    {
        // What the Update command of XAE leaves (PROBES T2).
        var emptied = Page.Replace("<v n=\"Value\">\"117\"</v>", "<v n=\"Value\">\"\"</v>");
        var pages = Texts("A", emptied);
        var findings = VisuTextIds.Check(ListOf(pages.Where(p => p.Id.Length > 0)), pages, null);
        Assert.Equal("Szöveg 1", Assert.Single(findings.WithoutId).Text);
        var editor = new VisuEditor(emptied, VisuTexts.Of([], pages));
        Assert.Equal(1, editor.RenumberTexts());
        Assert.Contains(Texts("A", editor.Result()), t => t is { Text: "Szöveg 1", Id: "8" });
    }

    [Fact]
    public void Two_PLC_projects_have_ids_of_their_own()
    {
        // PROBES T4: both lists may hold id 1. Each project is checked with its own list.
        var one = Texts("Plc1/VIS_A", Page);
        var two = Texts("Plc2/VIS_B", Other);
        Assert.True(VisuTextIds.Check(ListOf(one), one, null).Clean);
        Assert.True(VisuTextIds.Check(ListOf(two), two, null).Clean);
        Assert.Equal("8", VisuTexts.Of(ListOf(two), two).IdOf("Nézet 2"));
    }

    [Fact]
    public void A_text_twice_in_the_list_is_named()
    {
        var findings = VisuTextIds.Check([new TextRow("1", "A"), new TextRow("2", "A")], [], null);
        Assert.Equal("\"A\": ids 1, 2", Assert.Single(findings.ListTwice));
        Assert.Equal("1", VisuTexts.Of([new TextRow("1", "A"), new TextRow("2", "A")], []).IdOf("A"));
    }

    [Fact]
    public void Gtl_rows_are_read_in_file_order()
    {
        var rows = VisuTextIds.ListRows(Gtl(("10", "Xi"), ("2", "a < b"))).ToList();
        Assert.Equal([new TextRow("10", "Xi"), new TextRow("2", "a < b")], rows);
        Assert.Equal("8", VisuTexts.Parse([Gtl(("10", "Xi"))], [Page]).IdOf("New")); // 1 - 7 on the page, 10 in the list
        Assert.Equal("10", VisuTexts.Parse([Gtl(("10", "Xi"))], [Page]).IdOf("Xi"));
    }

    [Fact]
    public void Check_after_a_write_names_texts_that_the_list_lacks_or_holds_otherwise()
    {
        var pages = Texts("A", Page);
        var list = ListOf(pages).Where(r => r.Id != "117").Select(r => r.Id == "2" ? r with { Text = "Other" } : r).ToList();
        var wrong = VisuTextIds.AgainstList(list, pages);
        Assert.Equal(["Nézet 2", "Szöveg 1"], wrong.Select(w => w.Text));
        Assert.Empty(VisuTextIds.AgainstList(ListOf(pages), pages));
    }

    [Fact]
    public void Runtime_list_is_compared_by_id_and_text()
    {
        var pages = Texts("A", Page);
        var ansi = new List<byte>(Encoding.ASCII.GetBytes("Id;Default\r\n"));
        foreach (var p in pages.Where(p => p.Id != "117"))
        {
            // Characters outside the code page are written as '?'; ű and ő are not in 1252.
            ansi.AddRange(Encoding.Latin1.GetBytes($"{p.Id};{new string(p.Text.Select(c => c > 0xFF ? '?' : c).ToArray())}\r\n"));
        }

        var rows = VisuTextIds.RuntimeRows([.. ansi]);
        Assert.Equal(7, rows.Count);
        var findings = VisuTextIds.Check(ListOf(pages), pages, rows);
        Assert.Equal("Szöveg 1", Assert.Single(findings.NotInRuntime!).Text);
        Assert.False(findings.Clean);

        var utf8 = Encoding.UTF8.GetBytes("Id;Default\n1;árvíztűrő ÜTVEFÚRÓGÉP\n2;a;b\n");
        Assert.Equal(new Dictionary<string, string> { ["1"] = "árvíztűrő ÜTVEFÚRÓGÉP", ["2"] = "a;b" }, VisuTextIds.RuntimeRows(utf8));
        Assert.Equal(8, VisuTextIds.Check(ListOf(pages), pages, new Dictionary<string, string>()).NotInRuntime!.Count);
    }

    [Fact]
    public void Ams_port_comes_from_the_project_tag_of_the_plc_project()
    {
        const string tsproj = """
            <Project GUID="{5B92}" Name="Plc1" PrjFilePath="Plc1\Plc1.plcproj" TmcFilePath="Plc1\Plc1.tmc" ReloadTmc="true" AmsPort="851">
            <Project GUID="{7DDB}" Name="Plc2" PrjFilePath="Plc2\Plc2.plcproj" AmsPort="852" FileArchiveSettings="#x000e">
            """;
        Assert.Equal(852, VisuTextIds.AmsPort(tsproj, "plc2.plcproj"));
        Assert.Equal(851, VisuTextIds.AmsPort(tsproj, "Plc1.plcproj"));
        Assert.Null(VisuTextIds.AmsPort(tsproj, "Plc3.plcproj"));
    }

    [Fact]
    public void Findings_are_formatted_by_section()
    {
        var text = VisuTextIds.Check([], Texts("A", Page), null).Format(max: 2);
        Assert.StartsWith("Texts of pages that are not in the GlobalTextList: 8\n  A | ", text);
        Assert.Contains("  ... and 6 more\n", text);
    }

    [Fact]
    public void Plcproj_lists_the_files_of_one_kind()
    {
        const string project = """
            <ItemGroup>
              <Compile Include="VISUs\VIS_A.TcVIS"><SubType>Code</SubType></Compile>
              <Compile Include="VISUs\VIS_B%28old%29 &amp; new.TcVIS" />
              <Compile Include="GlobalTextList.TcGTLO" />
              <Compile Include="POUs\MAIN.TcPOU" />
            </ItemGroup>
            """;
        Assert.Equal(["VISUs\\VIS_A.TcVIS", "VISUs\\VIS_B(old) & new.TcVIS"], VisuTextIds.Listed(project, ".tcvis"));
        Assert.Equal(["GlobalTextList.TcGTLO"], VisuTextIds.Listed(project, ".TcGTLO"));
    }

    [Fact]
    public void Only_files_of_the_plc_project_count_and_a_bad_one_is_named()
    {
        var folder = Directory.CreateTempSubdirectory("twincat-mcp-test").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "VISUs"));
            File.WriteAllText(Path.Combine(folder, "GlobalTextList.TcGTLO"), Gtl(("1", "Listed")));
            File.WriteAllText(Path.Combine(folder, "VISUs", "VIS_Copy.TcVIS"), Page.Replace("\"Nézet 9\"", "\"Copy only\"").Replace("<v n=\"Value\">\"7\"</v>", "<v n=\"Value\">\"9\"</v>")); // left in the folder, not in the project
            File.WriteAllText(Path.Combine(folder, "VISUs", "VIS_A.TcVIS"), Other);
            File.WriteAllText(Path.Combine(folder, "Plc1.plcproj"),
                "<Project><ItemGroup><Compile Include=\"GlobalTextList.TcGTLO\" /><Compile Include=\"VISUs\\VIS_A.TcVIS\" /></ItemGroup></Project>");
            var texts = Visualizations.TextsIn(folder);
            Assert.Equal("1", texts.IdOf("Listed"));
            Assert.Equal("2", texts.IdOf("Másik 2")); // its page uses 2; the list does not hold 2
            Assert.Equal("8", texts.IdOf("Copy only")); // counted, the copy would give it 9
            Assert.Equal([new TextRow("1", "Listed")], Visualizations.TextListIn(folder));

            File.WriteAllText(Path.Combine(folder, "VISUs", "VIS_A.TcVIS"), Page[..3000]);
            var error = Assert.Throws<ToolException>(() => Visualizations.TextsIn(folder));
            Assert.Contains(Path.Combine(folder, "VISUs", "VIS_A.TcVIS"), error.Message);
            File.Delete(Path.Combine(folder, "VISUs", "VIS_A.TcVIS"));
            Assert.Contains("VIS_A.TcVIS cannot be read", Assert.Throws<ToolException>(() => Visualizations.TextsIn(folder)).Message);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void A_check_after_the_change_gives_a_note_instead_of_an_error()
    {
        Assert.Equal("ok", VisuTools.AfterTheChange(() => "ok", "x"));
        Assert.Equal("Note: the text ids of P were not checked: locked\n", VisuTools.AfterTheChange(() => throw new IOException("locked"), "the text ids of P"));
        Assert.StartsWith("Note: ", VisuTools.AfterTheChange(() => throw new UnauthorizedAccessException("no"), "x"));
        Assert.StartsWith("Note: ", VisuTools.AfterTheChange(() => throw new ToolException("unknown form"), "x"));
        Assert.StartsWith("Note: ", VisuTools.AfterTheChange(() => throw new InvalidOperationException("Tag without end."), "x"));
        Assert.Throws<COMException>(() => VisuTools.AfterTheChange(() => throw new COMException("gone", unchecked((int)0x800706BA)), "x"));
    }

    /// <summary>A page made by the server and changed by hand in XAE: a tooltip and a label of two lines (PROBES, 0.6.3).</summary>
    private static readonly string Hand = new UTF8Encoding(false).GetString(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "VIS_Texts.TcVIS")));

    [Fact]
    public void Tooltips_and_labels_of_several_lines_are_read()
    {
        var texts = Texts("P", Hand);
        Assert.Equal(4, texts.Count);
        Assert.Contains(texts, t => t is { Text: "Tipp szöveg", Id: "109", Tooltip: true, Name: "recTooltip" });
        Assert.Contains(texts, t => t is { Text: "Tooltip owner", Id: "2", Tooltip: false });
        var multi = Assert.Single(texts, t => t.Name == "recMulti");
        Assert.Equal("Első sor\nMásodik sor", VisuTextIds.Key(multi.Text));
        Assert.Contains("tooltip \"Tipp szöveg\" id 109", texts.Single(t => t.Tooltip).ToString());
        Assert.Contains("\"Első sor\\nMásodik sor\" id 308", multi.ToString());
    }

    [Fact]
    public void Runtime_list_with_escapes_matches_the_page()
    {
        // As XAE 4024.78 wrote it, in the ANSI code page: a line break is $R$N.
        var file = Encoding.Latin1.GetBytes("Id;Default\r\n308;Els? sor$R$NM\u00e1sodik sor\r\n1;Server text\r\n109;Tipp sz\u00f6veg\r\n2;Tooltip owner\r\n");
        var rows = VisuTextIds.RuntimeRows(file);
        Assert.Equal("Els? sor\r\nMásodik sor", rows["308"]);
        var pages = Texts("P", Hand);
        var findings = VisuTextIds.Check(ListOf(pages), pages, rows);
        Assert.Empty(findings.NotInRuntime!);
        Assert.True(findings.Clean);
        rows.Remove("109");
        Assert.True(Assert.Single(VisuTextIds.Check(ListOf(pages), pages, rows).NotInRuntime!).Tooltip);
    }

    [Theory]
    [InlineData("a$R$Nb", "a\r\nb")]
    [InlineData("a$$b$'c$\"", "a$b'c\"")]
    [InlineData("$T$L$n$41", "\t\n\nA")]
    [InlineData("100$", "100$")]
    [InlineData("$Q", "$Q")]
    public void Iec_escapes_are_read(string written, string text) => Assert.Equal(text, VisuTextIds.Unescape61131(written));

    [Fact]
    public void A_tooltip_id_counts_as_used_and_is_repaired()
    {
        var hand = Texts("P", Hand);
        Assert.Equal("3", VisuTexts.Of([], hand).IdOf("New")); // 1, 2, 109 and 308 are taken
        Assert.Equal("109", VisuTexts.Of([], hand).IdOf("Tipp szöveg")); // the same text as the tooltip gets its id

        // The tooltip collides with a label of another page.
        var other = Hand.Replace("<v n=\"Value\">\"109\"</v>", "<v n=\"Value\">\"1\"</v>");
        var pages = Texts("A", Hand.Replace("\"Tipp szöveg\"", "\"\"")).Concat(Texts("B", other)).ToList();
        var findings = VisuTextIds.Check(ListOf(pages.Where(p => p.Page == "A")), pages, null);
        Assert.Contains(findings.Collisions, c => c.StartsWith("id 1: ", StringComparison.Ordinal) && c.Contains("\"Tipp szöveg\" (B | "));
        Assert.Contains("B", findings.PagesToRepair);
        var editor = new VisuEditor(other, VisuTexts.Of(ListOf(pages.Where(p => p.Page == "A")), pages));
        Assert.Equal(1, editor.RenumberTexts());
        var repaired = editor.Result();
        Assert.Equal("", VisuEditor.Diff(other, repaired)); // ids are left out of the diff
        Assert.True(VisuEditor.SameContent(other, repaired));
        var tooltip = Texts("B", repaired).Single(t => t.Tooltip);
        Assert.Equal("3", tooltip.Id);
    }
}
