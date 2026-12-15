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

    private static Regex Word(string name) => new($@"(?<!\w){name}(?!\w)");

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
        Assert.Equal(["iVal := GVL_Visu.nFrame"], reference.Parameters);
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
        Assert.Contains("  Frame reference: VIS_Part(iVal := GVL_Visu.nFrame)\n", text);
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
    public void Mentions_cover_variables_references_and_interface_but_no_labels()
    {
        var page = VisuDocument.Parse(Page);
        Assert.Equal([$"{page.Elements[6].Uid} (Frame)"], page.Mentions(Word("VIS_Part")));
        Assert.Contains($"{page.Elements[0].Uid} (Rectangle)", page.Mentions(Word("bTap1")));
        Assert.Contains($"{page.Elements[0].Uid} (Rectangle)", page.Mentions(Word("dwFill")));
        Assert.Empty(page.Mentions(Word("árvíztűrő")));
        Assert.Empty(page.Mentions(Word("Uj_elem")));
        Assert.Equal(["interface"], VisuDocument.Parse(Part).Mentions(Word("INT")));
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
        Assert.Equal(["Button", "Ellipse", "Frame", "Lamp", "Line", "Rectangle", "RoundedRectangle", "TextField"], VisuMap.Types.Select(t => t.Type).Order());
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
        Assert.Contains("Known: ", Assert.Throws<ToolException>(() => VisuTools.ListVisuElementTypes("Table")).Message);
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
