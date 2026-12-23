using System.Text;
using System.Text.RegularExpressions;
using TwinCatMcp.Plc;
using TwinCatMcp.Tools;

namespace TwinCatMcp.Tests;

/// <summary>
/// Bar display, meter 180° and meter (SPEC_0_7 section 3). VIS_Meters is the page of probe E1, made by the maintainer in XAE
/// 4024.78 (the names GVL_E1.* are invented).
/// </summary>
public sealed class VisuMeterTests
{
    private const string Area = "Colors.Color areas.Areas[0]";
    private const string MeterArea = "Colors.Color areas.Color areas.Areas[0]";

    private static readonly string Meters = Fixture("VIS_Meters");
    private static readonly string Part = Fixture("VIS_Part");

    private static string Fixture(string name) => new UTF8Encoding(false).GetString(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".TcVIS")));

    private static string Change(string text, Action<VisuEditor> change)
    {
        var editor = new VisuEditor(text, VisuTexts.Parse([]));
        change(editor);
        return editor.Result();
    }

    private static string Update(int index, params (string, string?)[] props) =>
        Change(Meters, e => e.Update(Element(Meters, index).Uid, props.ToDictionary(p => p.Item1, p => p.Item2)));

    private static VisuElement Element(string text, int index) => VisuDocument.Parse(text).Elements[index];

    private static string RawMember(string text, int index, long id)
    {
        var uid = Element(text, index).Uid;
        var element = Regex.Match(text, $"(?s)^ {{14}}<o>\r?\n(?:(?!^ {{14}}</o>).)*\"{uid}\".*?^ {{14}}</o>", RegexOptions.Multiline).Value;
        return Regex.Match(element, $"(?s)<v n=\"Id\">{id}L</v>\\s*(.*?)\\s*</o>").Groups[1].Value;
    }

    [Fact]
    public void Hand_made_elements_are_read_with_their_names()
    {
        var elements = VisuDocument.Parse(Meters).Elements;
        Assert.Equal(["BarDisplay", "Meter180", "Meter"], elements.Select(e => e.Type));
        Assert.All(elements, e => Assert.True(e.Known));
        Assert.Equal(["\"GVL_E1.fLevel\"", "\"GVL_E1.nSpeed\"", "\"GVL_E1.fTemp\""], elements.Select(e => e.Value("Value")));
        Assert.Equal(["0", "100", "20", "5"], new[] { "Scale.Scale start", "Scale.Scale end", "Scale.Main scale", "Scale.Subscale" }.Select(elements[0].Value));
        Assert.Equal(["80", "100", "#FFFF0000 (Red)"], new[] { "Begin", "End", "Color" }.Select(p => elements[0].Value($"{Area}.{p}")));
        Assert.Equal(["2500", "3000"], new[] { "Begin", "End" }.Select(p => elements[1].Value($"{MeterArea}.{p}")));
        Assert.Equal(["0", "-350"], new[] { "Arrow.Arrow start", "Arrow.Arrow end" }.Select(elements[2].Value));
        Assert.Null(elements[1].Value("Arrow.Arrow start")); // a meter 180° has no scaled arc

        var text = VisuDocument.Parse(Meters).Format("Plc1/VISUs/VIS_E1");
        Assert.DoesNotContain("type not supported", text);
        Assert.Contains("  Scale.Scale end = 3000\n", text);
        Assert.Contains("  Scale.Scale color = ", text); // read-only
    }

    [Fact]
    public void Every_verified_property_is_written_in_the_form_of_XAE()
    {
        for (var i = 0; i < 3; i++)
        {
            var type = VisuMap.Get(Element(Meters, i).Type);
            foreach (var p in type.Properties.Where(p => p is { Verified: true, Path: not null }))
            {
                var current = Element(Meters, i).Value(p.Path!)?.Trim('"');
                var value = p.Kind switch
                {
                    "int" => current == "77" ? "78" : "77",
                    "real" => current == "12.5" ? "13" : "12.5",
                    "complex" => "Green",
                    _ => "GVL_E1.fOther",
                };
                var after = Update(i, (p.Path!, value));
                Assert.Contains($"    {p.Path}: ", VisuEditor.Diff(Meters, after));
                Assert.Equal(p.Kind == "complex" ? "#FF00FF00 (Green)" : value, Element(after, i).Value(p.Path!)?.Trim('"'));
                Assert.Equal(2, VisuEditor.Diff(Meters, after).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
            }
        }

        Assert.Equal("<v n=\"Value\" t=\"Single\">12.5</v>", RawMember(Update(0, ("Scale.Scale end", "12.5")), 0, 3837067714));
        Assert.Equal("<v n=\"Value\" t=\"Single\">-40</v>", RawMember(Update(1, ($"{MeterArea}.Begin", "-40")), 1, 2197070093));
        Assert.Equal("<v n=\"Value\" t=\"Int16\">220</v>", RawMember(Update(2, ("Arrow.Arrow start", "220")), 2, 3176031255));
        Assert.Equal("<v n=\"Value\">\"GVL_E1.fOther\"</v>", RawMember(Update(2, ("value", "GVL_E1.fOther")), 2, 2216112));
    }

    [Fact]
    public void Colour_area_is_written_only_where_XAE_has_made_it()
    {
        // A meter made by hand without a colour area has neither the flat members nor the node of the area.
        var none = new[] { 2197070093L, 4128618665L, 3597027722L }.Aggregate(Meters, WithoutMember);
        Assert.Null(Element(none, 1).Value($"{MeterArea}.Begin"));
        foreach (var path in new[] { "Begin", "End", "Color" })
        {
            Assert.Contains("has no colour area", Assert.Throws<ToolException>(() => Change(none, e => e.Update(Element(none, 1).Uid, new Dictionary<string, string?> { [$"{MeterArea}.{path}"] = path == "Color" ? "Red" : "10" }))).Message);
        }

        Assert.Equal("10", Element(Change(none, e => e.Update(Element(none, 1).Uid, new Dictionary<string, string?> { ["Scale.Scale end"] = "10" })), 1).Value("Scale.Scale end"));
    }

    /// <summary>The first member with this id taken out: from its opening line to the closing line of the same indent.</summary>
    private static string WithoutMember(string text, long id)
    {
        var lines = text.Split('\n').ToList();
        var at = lines.FindIndex(l => l.Trim() == $"<v n=\"Id\">{id}L</v>") - 1;
        var indent = lines[at][..lines[at].IndexOf('<')];
        var end = lines.FindIndex(at, l => l.TrimEnd('\r') == indent + "</o>");
        lines.RemoveRange(at, end - at + 1);
        return string.Join('\n', lines);
    }

    [Fact]
    public void Scale_end_is_written_as_given()
    {
        // XAE keeps an end that is not a multiple of the main step, also after reopening (PROBES E4).
        var after = Update(1, ("Scale.Scale end", "1100"), ("Scale.Main scale", "200"));
        Assert.Equal(["1100", "200"], new[] { "Scale.Scale end", "Scale.Main scale" }.Select(Element(after, 1).Value));
    }

    [Theory]
    [InlineData(0, "Scale.Main scale", "0", "more than 0")]
    [InlineData(1, "Scale.Subscale", "-5", "more than 0")]
    [InlineData(0, "Scale.Scale end", "1e40", "a number")]
    [InlineData(0, "Scale.Scale end", "abc", "a number")]
    [InlineData(2, "Value", "", "cannot be removed")]
    [InlineData(0, "Texts.Text", "Level", "no property")]
    [InlineData(1, "Arrow.Arrow start", "10", "no property")]
    [InlineData(2, "Scale.Scale color", "Red", "not verified")]
    [InlineData(0, "Bar.Orientation", "HORIZONTAL", "not verified")]
    [InlineData(1, "Input configuration.Tap.Variable", "MAIN.b", "no tap or toggle input")]
    public void Wrong_input_is_refused(int index, string path, string value, string expected) =>
        Assert.Contains(expected, Assert.Throws<ToolException>(() => Update(index, (path, value))).Message);

    [Fact]
    public void New_elements_come_from_the_probed_templates()
    {
        var uids = new List<string>();
        var after = Change(Part, e => uids.AddRange(new[] { "BarDisplay", "Meter180", "Meter" }.Select((t, i) =>
            e.Add(new NewVisuElement(t, 10 + (230 * i), 20, 60 + (160 * Math.Sign(i)), 220, Props: new Dictionary<string, string?>
            {
                ["Value"] = $"MAIN.f{t}", ["Scale.Scale end"] = "120", [i == 0 ? $"{Area}.Color" : $"{MeterArea}.Color"] = "Yellow",
            })))));
        var elements = VisuDocument.Parse(after).Elements;
        Assert.Equal(["BarDisplay", "Meter180", "Meter"], elements.Select(e => e.Type));
        Assert.Equal(["BarDisplay", "Meter180", "Meter"], elements.Select(e => e.Name));
        Assert.Equal(["\"MAIN.fBarDisplay\"", "\"MAIN.fMeter180\"", "\"MAIN.fMeter\""], elements.Select(e => e.Value("Value")));
        Assert.Equal(["0", "120", "20", "5"], new[] { "Scale.Scale start", "Scale.Scale end", "Scale.Main scale", "Scale.Subscale" }.Select(elements[2].Value));
        Assert.Equal("#FFFFFF00 (Yellow)", elements[0].Value($"{Area}.Color"));
        Assert.Equal(["240", "20", "220", "220"], new[] { "Position.X", "Position.Y", "Position.Width", "Position.Height" }.Select(elements[1].Value));
        Assert.DoesNotContain("&lt;value&gt;", after);
        Assert.Equal(3, Regex.Matches(after, "<a n=\"LMGuids\" et=\"Guid\" />").Count);

        // The value stays where XAE has it, before the flag and the colour area (PROBES E1, E3).
        foreach (var e in elements)
        {
            var ids = e.Members.Select(m => m.Id).ToList();
            Assert.True(ids.IndexOf(2216112) < ids.IndexOf(VisuEditor.IsStatic));
            Assert.True(ids.IndexOf(VisuEditor.IsStatic) == ids.Count - 1);
        }

        // Every type name of the new elements is in the type list of the file.
        var types = Regex.Matches(after, "<Type n=\"([^\"]+)\">([^<]+)</Type>").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        Assert.Equal("System.Single", types["Single"]);
        Assert.All(Regex.Matches(after[..after.IndexOf("<TypeList>", StringComparison.Ordinal)], " (?:t|cet|et|ckt|cvt)=\"([^\"]+)\"").Select(m => m.Groups[1].Value).Distinct(), t => Assert.Contains(t, types.Keys));
    }

    [Fact]
    public void New_element_needs_its_value()
    {
        Assert.Contains("needs 'Value'", Assert.Throws<ToolException>(() => Change(Part, e => e.Add(new NewVisuElement("Meter", 0, 0, 220, 220)))).Message);
        Assert.Contains("no property 'Texts.Text'", Assert.Throws<ToolException>(() => Change(Part, e => e.Add(new NewVisuElement("BarDisplay", 0, 0, 60, 250, Text: "Level", Props: new Dictionary<string, string?> { ["Value"] = "MAIN.f" })))).Message);
    }

    [Fact]
    public void Value_is_found_and_renamed_like_the_variable_of_a_lamp()
    {
        var hits = VisuDocument.Parse(Meters).Find("GVL_E1");
        Assert.Equal(3, hits.Count);
        Assert.All(hits, h => Assert.Equal(("Value", (string?)null), (h.Place, h.Blocked)));

        var editor = new VisuEditor(Meters, VisuTexts.Parse([]));
        Assert.Equal(3, editor.Rename("GVL_E1", "GVL_Meters"));
        var after = editor.Result();
        Assert.Equal(["\"GVL_Meters.fLevel\"", "\"GVL_Meters.nSpeed\"", "\"GVL_Meters.fTemp\""], VisuDocument.Parse(after).Elements.Select(e => e.Value("Value")));
        Assert.Equal(Meters.TrimStart('\uFEFF'), after.TrimStart('\uFEFF').Replace("GVL_Meters", "GVL_E1"));
    }

    [Fact]
    public void Label_text_of_the_old_library_is_no_static_text()
    {
        // "Zeigerinstrument" (member 2511968087) gets no id in the GlobalTextList (PROBES E1, E3): nothing to number.
        var editor = new VisuEditor(Meters, VisuTexts.Parse([]));
        Assert.Equal(0, editor.RenumberTexts());
        Assert.Equal(Meters, editor.Result());
    }

    [Fact]
    public void Type_list_names_the_writable_properties()
    {
        var list = VisuTools.ListVisuElementTypes();
        Assert.Contains("BarDisplay  ", list);
        Assert.Contains("Meter180  ", list);
        var meter = VisuTools.ListVisuElementTypes("meter");
        Assert.Contains("Meter (VisuFbElemMeter360)", meter);
        Assert.Contains("Value  variable\n", meter);
        Assert.Contains("Scale.Scale end  number, default 100\n", meter);
        Assert.Contains("Arrow.Arrow end  int, default -350\n", meter);
        Assert.Contains($"{MeterArea}.Color  color\n", meter);
        Assert.Contains("Scale.Scale type  LINES | DOTS | SQUARES, default LINES  [r]\n", meter);
        Assert.DoesNotContain("Second arrow", meter);
        Assert.DoesNotContain("Input configuration", meter);
        Assert.DoesNotContain("Positioning.Horizontal offset", VisuTools.ListVisuElementTypes("BarDisplay"));
    }
}
