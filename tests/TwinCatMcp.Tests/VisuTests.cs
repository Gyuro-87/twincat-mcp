using System.Text;
using System.Text.RegularExpressions;
using TwinCatMcp.Plc;
using TwinCatMcp.Tools;

namespace TwinCatMcp.Tests;

/// <summary>Files saved by XAE 4024.78 in a throwaway project.</summary>
public sealed class VisuDocumentTests
{
    private static readonly string Page = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "VIS_Page.TcVIS"));
    private static readonly string Part = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "VIS_Part.TcVIS"));

    private static VisuElement Element(string uid) => VisuDocument.Parse(Page).Elements.Single(e => e.Uid == uid);

    private static readonly string Frames = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "VIS_Frames.TcVIS"));

    [Fact]
    public void Elements_have_type_name_and_order()
    {
        var elements = VisuDocument.Parse(Page).Elements;
        Assert.Equal(
            ["Rectangle", "RoundedRectangle", "Ellipse", "Button", "TextField", "Lamp", "Frame", "Line", "Rectangle"], elements.Select(e => e.Type));
        Assert.All(elements, e => Assert.True(e.Known));
        Assert.Equal(elements.Count, elements.Select(e => e.Uid).Distinct().Count());
        Assert.Equal("Uj_elem", elements[^1].Name);
    }

    [Fact]
    public void Values_are_readable()
    {
        var rectangle = VisuDocument.Parse(Page).Elements[0];
        Assert.Equal("20", rectangle.Value("Position.X"));
        Assert.Equal("160", rectangle.Value("Position.Width"));
        Assert.Equal("\"árvíztűrő ÜTVEFÚRÓGÉP\"", rectangle.Value("Texts.Text"));
        Assert.Equal("\"RIGHT\"", rectangle.Value("Text properties.Horizontal alignment"));
        Assert.Equal("3", rectangle.Value("Appearance.Line width"));
        Assert.Equal("#FFFF0000 (Red)", rectangle.Value("Colors.Normal state.Frame color"));
        Assert.Equal("\"GVL_Visu.dwFill\"", rectangle.Value("Color variables.Normal state.Fill color"));
        Assert.Equal(["Input configuration.Tap.Tap FALSE = true", "Input configuration.Tap.Variable = \"GVL_Visu.bTap1\"", "Input configuration.Toggle.Variable = \"GVL_Visu.bToggle1\""], rectangle.Inputs);
    }

    [Fact]
    public void Line_has_its_points()
    {
        var line = VisuDocument.Parse(Page).Elements.Single(e => e.Type == "Line");
        Assert.Equal(
            ["260", "230", "460", "330"],
            new[] { "Position.Points[0].X", "Position.Points[0].Y", "Position.Points[1].X", "Position.Points[1].Y" }.Select(line.Value));
    }

    [Fact]
    public void Frame_shows_its_reference_with_the_parameter_only_once()
    {
        var frame = VisuDocument.Parse(Page).Elements.Single(e => e.Type == "Frame");
        var reference = Assert.Single(frame.References);
        Assert.Equal("VIS_Part", reference.Name);
        Assert.Equal(["iVal : INT (VAR_IN_OUT) := GVL_Visu.nFrame"], reference.Parameters);
        Assert.DoesNotContain(frame.Members, m => m.Value.Contains("nFrame", StringComparison.Ordinal));
    }

    [Fact]
    public void Interface_and_empty_visualization()
    {
        var part = VisuDocument.Parse(Part);
        Assert.Empty(part.Elements);
        Assert.Equal("VAR_IN_OUT\n\tiVal : INT;\nEND_VAR\n", part.Interface);
        Assert.Contains("0 elements", part.Format("Plc1/VIS_Part"));
    }

    [Fact]
    public void Format_lists_positions_marks_unverified_and_leaves_out_defaults()
    {
        var document = VisuDocument.Parse(Page);
        var text = document.Format("Plc1/VISUs/VIS_Page");
        Assert.StartsWith($"=== Plc1/VISUs/VIS_Page (visualization) hash={document.Hash}\n9 elements, used area 600 x 340\n", text);
        Assert.Contains("  Rectangle  \"Rectangle\"  x=20 y=20 width=160 height=60\n", text);
        Assert.Contains("  Texts.Text = \"árvíztűrő ÜTVEFÚRÓGÉP\"\n", text);
        Assert.Contains("  Position.Angle = 0  [r]\n", text);
        Assert.Contains("  Text properties.Font = Arial 12 (Font-Standard), #FF000000 (Font-Default-Color)  [r]\n", text);
        Assert.DoesNotContain("Center.X", text); // just the middle
        Assert.Contains("  Frame reference: VIS_Part(iVal : INT (VAR_IN_OUT) := GVL_Visu.nFrame)\n", text);
        Assert.DoesNotContain("_pstTextId", text);
        Assert.DoesNotContain("  Texts.Tooltip = \"\"\n", text);

        var all = document.Format("Plc1/VISUs/VIS_Page", includeAll: true);
        Assert.Contains("#823443203 _pstTextId = ", all);
        Assert.Contains("  Texts.Tooltip = \"\"", all);
        Assert.Contains("  Center.X = 100  [r]\n", all);
    }

    [Fact]
    public void One_element_by_uid_or_name()
    {
        var document = VisuDocument.Parse(Page);
        Assert.Contains("x=480 y=230", document.Format("p", "uj_elem"));
        Assert.DoesNotContain("x=20 y=20", document.Format("p", "uj_elem"));
        Assert.Contains("x=20 y=20", document.Format("p", document.Elements[0].Uid));
        Assert.Contains("Uj_elem", Assert.Throws<ToolException>(() => document.Format("p", "nothing")).Message);
    }

    [Fact]
    public void Too_long_output_keeps_every_element()
    {
        var document = VisuDocument.Parse(Page);
        var text = document.Format("p", maxChars: 1000);
        Assert.All(document.Elements, e => Assert.Contains(e.Uid + "  ", text));
        Assert.Contains("The properties are left out", text);
        Assert.DoesNotContain("Texts.Text", text);
    }

    [Fact]
    public void Unknown_members_and_types_are_shown()
    {
        var text = VisuDocument.Parse(Page.Replace("\"VisuFbElemLamp\"", "\"VisuFbElemNew\"").Replace("4253639993L", "12345L")).Format("p");
        Assert.Contains("  VisuFbElemNew (type not supported)  ", text);
        Assert.Contains("x=380 y=120 width=70 height=70", text); // ids mean the same in every type
        Assert.Contains("  #12345 = 12\n", text);
        Assert.Contains("members have an id without a known name", text);
    }

    [Fact]
    public void Identifier_that_is_not_unique_is_replaced_by_the_guid()
    {
        var document = VisuDocument.Parse(Page);
        var twice = VisuDocument.Parse(Page.Replace($"\"{document.Elements[1].Uid}\"", $"\"{document.Elements[0].Uid}\""));
        Assert.All(twice.Elements.Take(2), e => Assert.StartsWith("{", e.Uid));
        Assert.Equal(document.Elements[2].Uid, twice.Elements[2].Uid);
    }

    [Fact]
    public void Find_covers_variables_references_and_interface_but_no_labels()
    {
        var page = VisuDocument.Parse(Page);
        Assert.Contains(page.Find("VIS_Part"), h => h.Uid == page.Elements[6].Uid && h.Place == "Frame reference" && h.Blocked is not null);
        Assert.All(page.Find("VIS_Part"), h => Assert.Equal(page.Elements[6].Uid, h.Uid));
        Assert.Contains(page.Find("BTAP1"), h => h.Uid == page.Elements[0].Uid && h.Place == "Input configuration.Tap.Variable" && h.Blocked is null);
        Assert.Contains(page.Find("dwFill"), h => h.Uid == page.Elements[0].Uid && h.Text == "GVL_Visu.dwFill");
        Assert.Empty(page.Find("árvíztűrő"));
        Assert.Empty(page.Find("Uj_elem"));
        Assert.Empty(page.Find("tap")); // the default "<toggle/tap variable>" is no name
        var hit = Assert.Single(VisuDocument.Parse(Part).Find("iVal"), h => h.Uid is null);
        Assert.Equal(("interface", "iVal : INT;", 1), (hit.Place, hit.Text, hit.Count));
    }

    private static int Places(string text, string name) => VisuDocument.Parse(text).Find(name).Sum(h => h.Count);

    [Fact]
    public void Rename_changes_every_writable_place_and_nothing_else()
    {
        var before = Places(Page, "GVL_Visu");
        var writable = VisuDocument.Parse(Page).Find("GVL_Visu").Where(h => h.Blocked is null).Sum(h => h.Count);
        Assert.True(writable > 10);
        var editor = new VisuEditor(Page, VisuTexts.Parse([]));
        Assert.Equal(writable, editor.Rename("gvl_visu", "GVL_New"));
        var after = editor.Result();
        Assert.Equal(before - writable, Places(after, "GVL_Visu"));
        Assert.Equal(writable, Places(after, "GVL_New"));
        Assert.Equal(Page.TrimStart('\uFEFF'), after.TrimStart('\uFEFF').Replace("GVL_New", "GVL_Visu"));
    }

    [Fact]
    public void Rename_in_the_interface_keeps_all_other_bytes()
    {
        var editor = new VisuEditor(Part, VisuTexts.Parse([]));
        Assert.Equal(1, editor.Rename("INT", "FB_New", interfaceOnly: true));
        Assert.Equal(Part.TrimStart('\uFEFF').Replace("\tiVal : INT;", "\tiVal : FB_New;"), editor.Result().TrimStart('\uFEFF'));
    }

    /// <summary>The form XAE gives the variable of the font size when it saves the visualization itself (PROBES, R1).</summary>
    private static string WithSizeObject(out string uid)
    {
        var editor = new VisuEditor(Page, VisuTexts.Parse([]));
        uid = VisuDocument.Parse(Page).Elements[0].Uid;
        editor.Update(uid, new Dictionary<string, string?> { ["Font variables.Size"] = "GVL_Visu.nSizeOfFont" });
        var text = editor.Result();
        Assert.Contains("<v n=\"Value\">\"GVL_Visu.nSizeOfFont\"</v>", text);
        return text.Replace("<v n=\"Value\">\"GVL_Visu.nSizeOfFont\"</v>", "<o n=\"Value\" t=\"FontSizeObject\"><v n=\"Expression\">\"GVL_Visu.nSizeOfFont\"</v><v n=\"Unit\">\"px\"</v></o>")
            .Replace("<Type n=\"GenericVisualElem\">", "<Type n=\"FontSizeObject\">{fe19822d-e88b-4f99-a013-64f8f2a23582}</Type>\n        <Type n=\"GenericVisualElem\">");
    }

    [Fact]
    public void Font_size_is_read_and_searched_in_both_forms()
    {
        var page = VisuDocument.Parse(WithSizeObject(out var uid));
        Assert.Contains("nSizeOfFont", page.Elements[0].Value("Font variables.Size"));
        Assert.DoesNotContain("not shown", page.Elements[0].Value("Font variables.Size"));
        Assert.Contains("[pt]", VisuDocument.Parse(WithSizeObject(out _).Replace("\"px\"", "\"pt\"")).Elements[0].Value("Font variables.Size"));
        var hit = Assert.Single(page.Find("nSizeOfFont"));
        Assert.Equal((uid, "Font variables.Size", "GVL_Visu.nSizeOfFont", null), (hit.Uid, hit.Place, hit.Text, hit.Blocked));
    }

    [Fact]
    public void Font_size_keeps_its_form_when_it_is_written()
    {
        var text = WithSizeObject(out var uid);
        var update = new VisuEditor(text, VisuTexts.Parse([]));
        update.Update(uid, new Dictionary<string, string?> { ["Font variables.Size"] = "MAIN.nOther" });
        Assert.Equal(text.Replace("GVL_Visu.nSizeOfFont", "MAIN.nOther").TrimStart('\uFEFF'), update.Result().TrimStart('\uFEFF'));
        var rename = new VisuEditor(text, VisuTexts.Parse([]));
        Assert.Equal(1, rename.Rename("nSizeOfFont", "nOther"));
        Assert.Equal(text.Replace("nSizeOfFont", "nOther").TrimStart('\uFEFF'), rename.Result().TrimStart('\uFEFF'));
    }

    [Fact]
    public void Expressions_are_those_with_a_known_meaning()
    {
        var page = VisuDocument.Parse(Page);
        var all = page.Expressions().ToList();
        Assert.Contains(all, e => e.Uid == page.Elements[0].Uid && e.Place == "Input configuration.Tap.Variable" && e.Text == "GVL_Visu.bTap1");
        Assert.Contains(all, e => e.Place == "Frame VIS_Part, parameter iVal" && e.Text == "GVL_Visu.nFrame");
        Assert.DoesNotContain(all, e => e.Text.Contains("árvíztűrő", StringComparison.Ordinal) || e.Text.Contains("VISU_ST", StringComparison.Ordinal) || e.Text == "VIS_Part");
        Assert.DoesNotContain(all.Where(e => e.Text.StartsWith("GVL_Visu.", StringComparison.Ordinal)), e => e.Ignored is not null);
    }

    [Fact]
    public void Variables_of_a_static_element_are_not_judged()
    {
        var uid = VisuDocument.Parse(Page).Elements[0].Uid;
        var text = System.Text.RegularExpressions.Regex.Replace(Page, @"(<v n=""Id"">2597686782L?</v>\s*<v n=""Value"">)false", "${1}true");
        Assert.NotEqual(Page, text);
        Assert.Contains("static", VisuDocument.Parse(text).Expressions().First(e => e.Uid == uid).Ignored);
    }

    [Fact]
    public void Unsupported_places_are_found_and_blocked()
    {
        var element = VisuDocument.Parse(Page).Elements[0].Uid;
        var action = Page.Replace("<v n=\"VisualElementIdentifier\">\"" + element + "\"</v>",
            "<v n=\"VisualElementIdentifier\">\"" + element + "\"</v><o n=\"VisualElementInputActions\"><v>\"GVL_Secret.bGo := TRUE;\"</v></o>");
        Assert.NotEqual(Page, action);
        var hits = VisuDocument.Parse(action).Find("GVL_Secret");
        Assert.NotNull(Assert.Single(hits).Blocked);
    }

    [Fact]
    public void Frame_parameters_and_their_types_are_found_and_values_can_be_written()
    {
        var hits = VisuDocument.Parse(Frames).Find("FB_Probe");
        var type = Assert.Single(hits);
        Assert.True(type.IsFrameType);
        Assert.Equal("Frame VIS_ParFb, parameter fbX, type", type.Place);
        var values = VisuDocument.Parse(Frames).Find("GVL_Par");
        Assert.Equal(3, values.Count);
        Assert.All(values, v => Assert.Null(v.Blocked)); // one reference each, places agree (SPEC_0_6 8.3 rule 5)
        Assert.Contains(values, v => v.Place == "Frame VIS_ParDut, parameter eX" && v.Text == "GVL_Par.eMode");
    }

    [Fact]
    public void Hash_ignores_line_ends_only()
    {
        var hash = VisuDocument.Parse(Page).Hash;
        Assert.Equal(hash, VisuDocument.Parse(Page.Replace("\r\n", "\n")).Hash);
        Assert.NotEqual(hash, VisuDocument.Parse(Page.Replace("bTap1", "bTap2")).Hash);
    }

    [Theory]
    [InlineData("<TcPlcObject><Visu")]
    [InlineData("<TcPlcObject><POU Name=\"a\"/></TcPlcObject>")]
    public void Other_content_is_refused(string text) => Assert.Throws<ToolException>(() => VisuDocument.Parse(text));

    [Fact]
    public void File_path_comes_from_the_tree_item()
    {
        const string xml = "<TreeItem><VSProperties><VSProperty category=\"Misc\"><Name>FileName</Name><Value>A</Value></VSProperty>"
            + "<VSProperty category=\"Misc\" readonly=\"true\"><Name>FullPath</Name><Value>C:\\x\\A.TcVIS</Value></VSProperty></VSProperties></TreeItem>";
        Assert.Equal(@"C:\x\A.TcVIS", Visualizations.PathIn(xml));
        Assert.Null(Visualizations.PathIn("<TreeItem/>"));
    }
}

public sealed class VisuMapTests
{
    /// <summary>The id of a member is the CRC-32 of its path, so a damaged map shows up here.</summary>
    [Fact]
    public void Ids_are_the_checksums_of_the_nodes() =>
        Assert.All(VisuMap.Types.SelectMany(t => t.Properties), p => Assert.Equal(p.Id, Crc32(p.Node)));

    [Fact]
    public void Types_and_paths_are_unique()
    {
        Assert.Equal(["BarDisplay", "Button", "Ellipse", "Frame", "Lamp", "Line", "Meter", "Meter180", "Rectangle", "RoundedRectangle", "Table", "TextField"], VisuMap.Types.Select(t => t.Type).Order());
        Assert.All(VisuMap.Types, t =>
        {
            var paths = t.Properties.Select(p => p.Path).OfType<string>().ToList();
            Assert.Equal(paths.Count, paths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal(t.Properties.Count, t.Properties.Select(p => p.Id).Distinct().Count());
            Assert.DoesNotContain(t.Properties, p => p is { Verified: true, Missing: true });
        });
    }

    [Fact]
    public void Type_list_and_properties()
    {
        Assert.Contains("Rectangle  ", VisuTools.ListVisuElementTypes());
        var text = VisuTools.ListVisuElementTypes("lamp");
        Assert.Contains("Variable  variable\n", text);
        Assert.Contains("Position.Width  int, default 70\n", text);
        Assert.Contains("Image settings.Horizontal alignment  LEFT | HCENTER | RIGHT  [r]\n", text);
        Assert.DoesNotContain("Absolute movement.Rotation", text); // not in 4024.78
        Assert.Contains("Known: ", Assert.Throws<ToolException>(() => VisuTools.ListVisuElementTypes("Trend")).Message);
    }

    private static long Crc32(string text)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in Encoding.ASCII.GetBytes(text))
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }
}

/// <summary>Changes of a .TcVIS file: only the named values, every other byte stays.</summary>
public sealed class VisuEditorTests
{
    private static readonly string Page = Fixture("VIS_Page");
    private static readonly string Part = Fixture("VIS_Part");

    private static string Fixture(string name) => new UTF8Encoding(false).GetString(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".TcVIS")));

    private static VisuTexts Texts() => VisuTexts.Parse(["<a><o><v n=\"TextID\">\"1\"</v><v n=\"TextDefault\">\"Start\"</v></o><o><v n=\"TextID\">\"3\"</v><v n=\"TextDefault\">\"a &lt; b\"</v></o></a>"]);

    private static string Change(string text, Action<VisuEditor> change)
    {
        var editor = new VisuEditor(text, Texts());
        change(editor);
        return editor.Result();
    }

    private static string Update(string element, params (string, string?)[] props) => Change(Page, e => e.Update(element, props.ToDictionary(p => p.Item1, p => p.Item2)));

    private static VisuElement Element(string text, int index) => VisuDocument.Parse(text).Elements[index];

    private static string Uid(int index) => Element(Page, index).Uid;

    private static (List<string> Removed, List<string> Added) Lines(string before, string after)
    {
        var (a, b) = (before.Split('\n').ToList(), after.Split('\n').ToList());
        var removed = new List<string>(a);
        foreach (var line in b)
        {
            removed.Remove(line);
        }

        foreach (var line in a)
        {
            b.Remove(line);
        }

        return (removed, b);
    }

    private static string RawMember(string text, int index, long id)
    {
        var uid = Element(text, index).Uid;
        var element = Regex.Match(text, $"(?s)^ {{14}}<o>\r?\n(?:(?!^ {{14}}</o>).)*\"{uid}\".*?^ {{14}}</o>", RegexOptions.Multiline).Value;
        return Regex.Match(element, $"(?s)<v n=\"Id\">{id}L</v>\\s*(.*?)\\s*</o>").Groups[1].Value;
    }

    [Fact]
    public void Nothing_changed_gives_the_same_text() => Assert.Equal(Page, Change(Page, _ => { }));

    [Fact]
    public void A_moved_element_changes_four_lines_at_most()
    {
        var after = Update(Uid(0), ("Position.X", "40"), ("Position.Y", "25"));
        Assert.Equal(("40", "25"), (Element(after, 0).Value("Position.X"), Element(after, 0).Value("Position.Y")));
        Assert.Equal(("120", "55"), (Element(after, 0).Value("Center.X"), Element(after, 0).Value("Center.Y")));
        var (removed, added) = Lines(Page, after);
        Assert.Equal((4, 4), (removed.Count, added.Count));
        Assert.Contains("Position.X: 20 -> 40", VisuEditor.Diff(Page, after));
    }

    [Fact]
    public void Values_keep_their_form()
    {
        Assert.Equal("<v n=\"Value\" t=\"Int16\">7</v>", RawMember(Update(Uid(0), ("Appearance.Line width", "7")), 0, 2678395525));
        Assert.Equal("<v n=\"Value\">\"LEFT\"</v>", RawMember(Update(Uid(0), ("text properties.horizontal alignment", "left")), 0, 2340015797));
        var old = Change(Page.Replace("<v n=\"Value\" t=\"Int16\">3</v>", "<v n=\"Value\">1U</v>"), e => e.Update(Uid(0), new Dictionary<string, string?> { ["Appearance.Line width"] = "2" }));
        Assert.Equal("<v n=\"Value\">2U</v>", RawMember(old, 0, 2678395525));
    }

    [Fact]
    public void Colors_by_number_and_name()
    {
        const string path = "Colors.Normal state.Fill color";
        Assert.Equal("<v n=\"Value\">4278255360U</v>", RawMember(Update(Uid(0), (path, "#00FF00")), 0, 2812299069));
        Assert.Equal("<v n=\"Value\">287454020U</v>", RawMember(Update(Uid(0), (path, "#11223344")), 0, 2812299069));
        Assert.Equal("#FF00B050", Element(Update(Uid(0), (path, "#00B050")), 0).Value(path));
        Assert.Equal("#11223344", Element(Update(Uid(0), (path, "#11223344")), 0).Value(path));
        Assert.Contains("-> #FF00B050", VisuEditor.Diff(Page, Update(Uid(0), (path, "#00B050"))));
        Assert.Equal("#FFFF0000 (Red)", Element(Update(Uid(0), (path, "red")), 0).Value(path));
        Assert.Throws<ToolException>(() => Update(Uid(0), (path, "MyColor")));
    }

    [Fact]
    public void Text_gets_the_id_of_the_same_text_or_a_free_one()
    {
        Assert.Equal("<v n=\"Value\">\"1\"</v>", RawMember(Update(Uid(0), ("Texts.Text", "Start")), 0, 823443203));
        var after = Update(Uid(0), ("Texts.Text", "a & \"b\" <ű>"));
        Assert.Equal("\"a & \"b\" <ű>\"", Element(after, 0).Value("Texts.Text"));
        Assert.Equal("<v n=\"Value\">\"a &amp; \"b\" &lt;ű&gt;\"</v>", RawMember(after, 0, 390574330));
        Assert.Equal("<v n=\"Value\">\"2\"</v>", RawMember(after, 0, 823443203));
        Assert.Equal("", RawMember(Update(Uid(0), ("Texts.Text", "")), 0, 823443203));
        Assert.Equal("3", Texts().IdOf("a < b"));
        Assert.Throws<ToolException>(() => Update(Uid(0), ("Texts.Text", "a\nb")));
    }

    [Fact]
    public void New_variable_comes_behind_the_static_flag_and_clears_it()
    {
        var editable = Page.Replace("<v n=\"Id\">2597686782L</v>\r\n                      <v n=\"Value\">false</v>", "<v n=\"Id\">2597686782L</v>\r\n                      <v n=\"Value\">true</v>");
        Assert.NotEqual(Page, editable);
        var after = Change(editable, e => e.Update(Uid(1), new Dictionary<string, string?> { ["Color variables.Normal state.Fill color"] = "MAIN.dwColor" }));
        var ids = Element(after, 1).Members.Select(m => m.Id).ToList();
        Assert.Equal(ids.IndexOf(2597686782) + 1, ids.IndexOf(401380312));
        Assert.Equal("<v n=\"Value\">false</v>", RawMember(after, 1, 2597686782));
        Assert.Equal("<v n=\"Value\">true</v>", RawMember(after, 2, 2597686782));
    }

    [Fact]
    public void Empty_variable_is_removed_and_the_toggle_color_gets_its_default()
    {
        var after = Update(Uid(0), ("State variables.Invisible", ""), ("Color variables.Toggle color", null));
        Assert.Null(Element(after, 0).Value("State variables.Invisible"));
        Assert.True(Element(after, 0).Members.Single(m => m.Id == 1999528970).IsDefault);
    }

    [Fact]
    public void Inputs_are_replaced_removed_and_added()
    {
        Assert.Contains("Input configuration.Tap.Variable = \"MAIN.b\"", Element(Update(Uid(0), ("Input configuration.Tap.Variable", "MAIN.b")), 0).Inputs);
        var one = Update(Uid(0), ("Input configuration.Tap.Variable", ""));
        Assert.Equal(["Input configuration.Toggle.Variable = \"GVL_Visu.bToggle1\""], Element(one, 0).Inputs);
        var none = Change(one, e => e.Update(Uid(0), new Dictionary<string, string?> { ["Input configuration.Toggle.Variable"] = null }));
        Assert.Empty(Element(none, 0).Inputs);
        Assert.Contains("<a n=\"ConfiguredComplexInputs\" et=\"ComplexInput\" />", none);
        var both = Change(none, e => e.Update(Uid(0), new Dictionary<string, string?> { ["Input configuration.Toggle.Variable"] = "MAIN.t", ["Input configuration.Tap.Variable"] = "MAIN.b" }));
        Assert.Equal(["Input configuration.Tap.Variable = \"MAIN.b\"", "Input configuration.Toggle.Variable = \"MAIN.t\""], Element(both, 0).Inputs);
        Assert.Throws<ToolException>(() => Update(Uid(5), ("Input configuration.Tap.Variable", "MAIN.b")));
    }

    [Fact]
    public void Line_width_of_a_line_is_in_the_diff()
    {
        // A line has a second, unused member with the same path.
        var after = Update(Uid(7), ("Appearance.Line width", "9"));
        Assert.Equal("9", Element(after, 7).Value("Appearance.Line width"));
        Assert.Contains("Appearance.Line width: ", VisuEditor.Diff(Page, after));
        Assert.Contains("-> 9", VisuEditor.Diff(Page, after));
    }

    /// <summary>Every property that can be written must show up in the diff: an empty diff once meant that nothing was saved.</summary>
    [Fact]
    public void Every_written_property_is_in_the_diff()
    {
        for (var i = 0; i < 8; i++)
        {
            var type = VisuMap.Get(Element(Page, i).Type);
            foreach (var p in type.Properties.Where(p => p is { Verified: true, Missing: false, Path: not null }))
            {
                var current = Element(Page, i).Value(p.Path!)?.Trim('"');
                var value = p.Kind switch
                {
                    "int" => current == "77" ? "78" : "77",
                    "enum" => p.EnumValues.First(v => v != current),
                    "complex" => "#FF123456",
                    _ => "MAIN.nOther",
                };
                var after = Update(Uid(i), (p.Path!, value));
                Assert.Contains($"    {p.Path}: ", VisuEditor.Diff(Page, after));
                Assert.Equal(value, Element(after, i).Value(p.Path!)?.Trim('"'));
            }
        }
    }

    [Fact]
    public void Points_of_a_line_move_its_box()
    {
        var line = Element(Update(Uid(7), ("Position.Points[1].X", "300"), ("Position.Points[1].Y", "400")), 7);
        Assert.Equal(["260", "400", "40", "-170", "280", "315"], new[] { "Position.X", "Position.Y", "Position.Width", "Position.Height", "Center.X", "Center.Y" }.Select(line.Value));
    }

    [Theory]
    [InlineData("Texts.Tooltip", "a", "not verified")]
    [InlineData("Position.Z", "1", "'Position.X'")]
    [InlineData("Position.X", "1.5", "whole number")]
    [InlineData("Position.X", "40000", "32767")]
    [InlineData("Position.Width", "0", "at least 1")]
    [InlineData("Text properties.Horizontal alignment", "MIDDLE", "HCENTER")]
    [InlineData("Font variables.Alarm color", "MAIN.n", "no property")]
    public void Wrong_input_is_refused(string path, string value, string expected) =>
        Assert.Contains(expected, Assert.Throws<ToolException>(() => Update(Uid(0), (path, value))).Message);

    [Fact]
    public void Names_must_be_unique_to_address_an_element()
    {
        Assert.Contains(Uid(1), Assert.Throws<ToolException>(() => Update("Rectangle", ("Position.X", "1"))).Message);
        Assert.Equal("1", Element(Update("Uj_elem", ("Position.X", "1")), 8).Value("Position.X"));
        Assert.Throws<ToolException>(() => Update("nothing", ("Position.X", "1")));
        Assert.Throws<ToolException>(() => Update("Uj_elem"));
    }

    [Fact]
    public void Deleted_elements_leave_the_others_unchanged()
    {
        var after = Change(Page, e => e.Delete(["Uj_elem", Uid(0)]));
        Assert.Equal(Enumerable.Range(1, 7).Select(Uid), VisuDocument.Parse(after).Elements.Select(e => e.Uid));
        var back = Change(Page, e => e.Delete(Enumerable.Range(0, 9).Select(Uid).ToList()));
        Assert.Empty(VisuDocument.Parse(back).Elements);
        Assert.Contains("<l n=\"VisualElementList\" t=\"VisualElemCollection\" />", back);
        Assert.Contains("- " + Uid(0), VisuEditor.Diff(Page, after));
    }

    [Fact]
    public void Every_type_can_be_added_to_an_empty_visualization()
    {
        var uids = new List<string>();
        // A table needs the declarations of its data array: VisuTableTests.
        var shown = VisuMap.Types.Where(t => t.Type != "Table").ToList();
        var after = Change(Part, e => uids.AddRange(shown.Select((t, i) => e.Add(new NewVisuElement(
            t.Type, 10, 20 * i, 100, 50, Text: t.Type is "Lamp" or "BarDisplay" or "Meter180" or "Meter" ? null : "Start", Props: t.Type switch
            {
                "Frame" => new Dictionary<string, string?> { ["Frame reference"] = "VIS_Other" },
                "BarDisplay" or "Meter180" or "Meter" => new Dictionary<string, string?> { ["Value"] = "MAIN.fValue" },
                _ => null,
            })))));
        var document = VisuDocument.Parse(after);
        Assert.Equal(shown.Select(t => t.Type), document.Elements.Select(e => e.Type));
        Assert.Equal(uids, document.Elements.Select(e => e.Uid));
        Assert.Equal(uids.Count, uids.Distinct().Count());
        Assert.Equal((110, 250), (document.Width, document.Height));
        Assert.Equal(["VIS_Other"], document.Elements.SelectMany(e => e.References).Select(r => r.Name));
        Assert.DoesNotContain("VIS_Reference", after);
        Assert.Equal("VAR_IN_OUT\n\tiVal : INT;\nEND_VAR\n", document.Interface);
        var own = Regex.Match(after, "<Visu Name=\"VIS_Part\" Id=\"([^\"]+)\"").Groups[1].Value;
        Assert.All(Regex.Matches(after, "VisualElementOwningObjectGuid\">([^<]+)<").Select(m => m.Groups[1].Value), id => Assert.Equal(own, id));
        Assert.Equal(11, Regex.Matches(after, "VisualElementIdentification\">([^<]+)<").Select(m => m.Groups[1].Value).Distinct().Count());

        // Both types with the same name are there, each with its own name in this file.
        var types = Regex.Matches(after, "<Type n=\"([^\"]+)\">([^<]+)</Type>").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        Assert.Equal("{7df88604-7ac5-4e36-91c4-55e4fdad3e68}", types["CaseInsensitiveHashtable"]);
        Assert.Equal("{02a85e84-ef2d-46fc-93f2-acb0bbff3eda}", types["CaseInsensitiveHashtable_1"]);
        Assert.All(Regex.Matches(after[..after.IndexOf("<TypeList>", StringComparison.Ordinal)], " (?:t|cet|et|ckt|cvt)=\"([^\"]+)\"").Select(m => m.Groups[1].Value).Distinct(), t => Assert.Contains(t, types.Keys));
        Assert.Equal(types.Count, types.Values.Distinct().Count());
    }

    [Fact]
    public void Added_elements_get_names_counters_and_values()
    {
        var after = Change(Page, e =>
        {
            e.Add(new NewVisuElement("rectangle", 1, 2, 30, 40, Text: "Start", Props: new Dictionary<string, string?> { ["Input configuration.Tap.Variable"] = "MAIN.b", ["Appearance.Line width"] = "4" }));
            e.Add(new NewVisuElement("Line", 5, 6, 10, -4));
        });
        var elements = VisuDocument.Parse(after).Elements;
        Assert.Equal(("Rectangle_1", "GenElemInst_19", "16"), (elements[9].Name, elements[9].Uid, elements[9].Value("Center.X")));
        Assert.Equal(["Input configuration.Tap.Variable = \"MAIN.b\""], elements[9].Inputs);
        Assert.Equal(["5", "6", "15", "2"], new[] { "Position.Points[0].X", "Position.Points[0].Y", "Position.Points[1].X", "Position.Points[1].Y" }.Select(elements[10].Value));
        Assert.Equal("Line", elements[10].Name);
        Assert.Empty(VisuEditor.NamedLines(after));
        Assert.Equal(["GenElemInst_20 (L1)"], VisuEditor.NamedLines(after[..after.LastIndexOf("\"Line\"", StringComparison.Ordinal)] + "\"L1\"" + after[(after.LastIndexOf("\"Line\"", StringComparison.Ordinal) + 6)..]));
        Assert.Contains("uid", Assert.Throws<ToolException>(() => Change(Page, e => e.Add(new NewVisuElement("Line", 5, 6, 10, 4, "L1")))).Message);
        Assert.Contains("<v n=\"UniqueIdGenerator\">\"503\"</v>", after);
        Assert.Contains("<v n=\"LastUsedIdForIdentifier\">20</v>", after);
        Assert.Throws<ToolException>(() => Change(Page, e => e.Add(new NewVisuElement("Rectangle", 0, 0, 9, 9, "Uj_elem"))));
        Assert.Throws<ToolException>(() => Change(Page, e => e.Add(new NewVisuElement("Rectangle", 0, 0, 0, 9))));
        Assert.Contains("empty frame", Assert.Throws<ToolException>(() => Change(Page, e => e.Add(new NewVisuElement("Frame", 0, 0, 9, 9)))).Message);
    }

    [Fact]
    public void Comparison_ignores_what_belongs_to_XAE()
    {
        var planned = Update(Uid(0), ("Texts.Text", "new"));
        Assert.True(VisuEditor.SameContent(planned, planned.Replace("<v n=\"Value\">\"2\"</v>", "<v n=\"Value\">\"815\"</v>").Replace("\r\n", "\n")));
        Assert.True(VisuEditor.SameContent(planned, planned.Replace("\"CaseInsensitiveHashtable_1\"", "\"X\"")));
        Assert.False(VisuEditor.SameContent(planned, Page));
    }
}
