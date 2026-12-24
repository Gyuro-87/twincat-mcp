using TwinCatMcp.Plc;

namespace TwinCatMcp.Tests;

/// <summary>
/// Names at places of a saved visualization that the server does not understand, such as the configuration of a table, are found
/// as text (SPEC_0_6 6.2, pilot H11). Invented names; the table member is built after the form XAE 4024 saves.
/// </summary>
public sealed class VisuTextHitsTests
{
    private const string Table = """
                    <o>
                      <v n="Id">3234392039L</v>
                      <o n="Value" t="DataVariableInformation">
                        <v n="DataArrayType">"ARRAY [1..GVL_TabSize.nRows] OF ST_Row"</v>
                        <v n="ColumnCount">2</v>
                        <a n="ColumnNames" cet="String">
                          <v>GVL_TabData.aRows[INDEX].nId</v>
                          <v>GVL_TabData.aRows[INDEX].sName</v>
                        </a>
                        <a n="Bounds" cet="ArrayBound">
                          <o>
                            <v n="Identifier">"GVL_TabSize.nRows"</v>
                            <v n="Value">8</v>
                          </o>
                        </a>
                      </o>
                    </o>
                    <o>
                      <v n="Id">2827249010L</v>
        """;

    private static VisuDocument Page()
    {
        var page = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "VIS_Page.TcVIS"));
        Assert.Contains("\"árvíztűrő ÜTVEFÚRÓGÉP\"", page);
        page = page.Replace("\"árvíztűrő ÜTVEFÚRÓGÉP\"", "\"Rows of GVL_TabSize\"", StringComparison.Ordinal);
        page = page.Replace("""
                          <v n="Id">571893170L</v>
                          <v n="Value">""</v>
            """.Replace("\r\n", "\n", StringComparison.Ordinal), """
                          <v n="Id">571893170L</v>
                          <v n="Value">"Tooltip GVL_TabSize"</v>
            """.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        var marker = "                    <o>\n                      <v n=\"Id\">2827249010L</v>\n";
        var normalized = page.Replace("\r\n", "\n", StringComparison.Ordinal);
        var at = normalized.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(at > 0);
        return VisuDocument.Parse(normalized[..at] + Table.Replace("\r\n", "\n", StringComparison.Ordinal) + normalized[(at + marker.Length)..]);
    }

    [Fact]
    public void Names_in_the_configuration_of_a_table_are_found_as_text()
    {
        var hits = Page().Find("gvl_tabsize");
        Assert.Equal(2, hits.Count);
        Assert.All(hits, h => Assert.True(h.IsText));
        Assert.All(hits, h => Assert.Equal(VisuHit.TextBlocked, h.Blocked));
        Assert.Contains(hits, h => h.Place.EndsWith("DataVariableInformation.DataArrayType", StringComparison.Ordinal) && h.Text == "ARRAY [1..GVL_TabSize.nRows] OF ST_Row");
        Assert.Contains(hits, h => h.Place.EndsWith("DataVariableInformation.Bounds.Identifier", StringComparison.Ordinal) && h.Text == "GVL_TabSize.nRows");
    }

    [Fact]
    public void Unquoted_values_count_too()
    {
        var hits = Page().Find("GVL_TabData");
        Assert.Equal(2, hits.Count);
        Assert.All(hits, h => Assert.EndsWith("ColumnNames", h.Place, StringComparison.Ordinal));
    }

    [Fact]
    public void Static_texts_and_tooltips_are_not_searched()
    {
        Assert.DoesNotContain(Page().Find("GVL_TabSize"), h => h.Text.Contains("Rows of", StringComparison.Ordinal) || h.Text.Contains("Tooltip", StringComparison.Ordinal));
    }

    [Fact]
    public void Known_places_are_not_reported_twice_and_are_not_text()
    {
        var page = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "VIS_Page.TcVIS"));
        var plain = VisuDocument.Parse(page);
        foreach (var name in new[] { "MAIN", "GVL_Visu" })
        {
            // Every place of the fixture is a known one: the text search adds nothing there.
            Assert.DoesNotContain(plain.Find(name), h => h.IsText);
            Assert.Equal(plain.Find(name).Count, Page().Find(name).Count);
        }
    }

    [Fact]
    public void Text_places_are_not_checked_as_variables()
    {
        Assert.DoesNotContain(Page().Expressions(), e => e.Text.Contains("GVL_TabSize", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("VIS_Page")]
    [InlineData("VIS_Frames")]
    [InlineData("VIS_ParDut")]
    [InlineData("VIS_ParFb")]
    public void Pages_without_unknown_places_give_no_text_hits(string fixture)
    {
        var document = VisuDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", $"{fixture}.TcVIS")));
        var words = document.Expressions().SelectMany(e => StLexer.Words(e.Text)).Select(w => w.Text).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Assert.NotEmpty(words);
        Assert.DoesNotContain(words.SelectMany(w => document.Find(w)), h => h.IsText);
    }

    /// <summary>
    /// A table made by hand in XAE 4024.78 on a throwaway project (SPEC_0_6 6.3). Since 0.7.2 its places are known and
    /// written by the server (SPEC_0_7 4.2 rule 5).
    /// </summary>
    [Fact]
    public void Table_made_in_XAE_is_searched()
    {
        var document = VisuDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "VIS_Table.TcVIS")));
        var size = document.Find("GVL_TabSize");
        Assert.Equal(["Data variable information.Data array type", "Data variable information.Bounds[0].Identifier"], size.Select(h => h.Place));
        Assert.All(size, h => Assert.True(h is { IsText: false, IsTable: true, Blocked: null }));
        Assert.All(size, h => Assert.StartsWith("GenElemInst_2 (Table", h.ToString(), StringComparison.Ordinal));
        var data = document.Find("GVL_TabData");
        Assert.Contains(data, h => h.Place == "Data array");
        Assert.DoesNotContain(data, h => h.IsText || h.Blocked is not null);
        Assert.Equal(2, document.Find("nRows").Count); // in the data array type and in the bound
    }
}
