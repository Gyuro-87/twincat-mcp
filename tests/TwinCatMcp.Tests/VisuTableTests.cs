using System.Text;
using System.Text.RegularExpressions;
using TwinCatMcp.Plc;

namespace TwinCatMcp.Tests;

/// <summary>
/// The table (SPEC_0_7 section 4). VIS_Table10 is the page of the maintainer's fixture of M31, made in XAE 4024.78 on a
/// throwaway project: one table on GVL_Ten.aRows : ARRAY[1..nRows] OF ST_Ten with ten fields (the names are invented).
/// </summary>
public sealed class VisuTableTests
{
    private const string TenFields = "TYPE ST_Ten :\nSTRUCT\n\tbOn : BOOL;\n\tnId : INT;\n\tnCount : DINT;\n\tnCode : UDINT;\n\twStatus : WORD;\n\tfValue : REAL;\n"
        + "\tfTemp : LREAL;\n\tsName : STRING;\n\ttRun : TIME;\n\tnByte : BYTE;\nEND_STRUCT\nEND_TYPE\n";

    private static readonly string Table10 = Fixture("VIS_Table10");
    private static readonly string Part = Fixture("VIS_Part");

    private static readonly VariableCheck Check = new(
    [
        Symbol("ST_Ten", PlcKinds.Struct, TenFields),
        Symbol("ST_Three", PlcKinds.Struct, "TYPE ST_Three :\nSTRUCT\n\tnId : INT;\n\tsName : STRING;\n\tfValue : REAL; // comment\nEND_STRUCT\nEND_TYPE\n"),
        Symbol("ST_Long", PlcKinds.Struct, "TYPE ST_Long :\nSTRUCT\n\tsText : STRING(80);\nEND_STRUCT\nEND_TYPE\n"),
        Symbol("ST_Eleven", PlcKinds.Struct, TenFields.Replace("ST_Ten", "ST_Eleven").Replace("END_STRUCT", "\tnMore : INT;\nEND_STRUCT")),
        Symbol("ST_Child", PlcKinds.Struct, "TYPE ST_Child EXTENDS ST_Three :\nSTRUCT\n\tbOn : BOOL;\nEND_STRUCT\nEND_TYPE\n"),
        Symbol("GVL_Ten", PlcKinds.Gvl, "{attribute 'qualified_only'}\nVAR_GLOBAL CONSTANT\n\tnRows : INT := 6;\nEND_VAR\nVAR_GLOBAL\n\taRows : ARRAY[1..nRows] OF ST_Ten;\nEND_VAR\n"),
        Symbol("GVL_Size", PlcKinds.Gvl, "VAR_GLOBAL CONSTANT\n\tnMax : INT := 4;\nEND_VAR\n"),
        Symbol("GVL_Data", PlcKinds.Gvl, "VAR_GLOBAL\n\taThree : ARRAY[1..GVL_Size.nMax] OF ST_Three;\n\taFive : ARRAY[0..4] OF ST_Three;\n"
            + "\taLong : ARRAY[1..3] OF ST_Long;\n\taEleven : ARRAY[1..3] OF ST_Eleven;\n\taChild : ARRAY[1..3] OF ST_Child;\n\taInt : ARRAY[1..3] OF INT;\n"
            + "\taTwo : ARRAY[1..3, 1..2] OF ST_Three;\n\taVar : ARRAY[1..nVar] OF ST_Three;\n\tnVar : INT := 3;\n\taSize : ARRAY[1..nMax] OF ST_Three;\nEND_VAR\n"),
    ]);

    private static PlcSymbol Symbol(string name, int kind, string text) => new(name, kind, () => text, () => []);

    private static string Fixture(string name) => new UTF8Encoding(false).GetString(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".TcVIS")));

    private static VisuEditor Editor(string text) => new(text, VisuTexts.Parse([])) { TableOf = e => VisuTable.Resolve(Check, e, "") };

    private static string Change(string text, Action<VisuEditor> change)
    {
        var editor = Editor(text);
        change(editor);
        return editor.Result();
    }

    private static string SetArray(string text, string array) =>
        Change(text, e => e.Update(VisuDocument.Parse(text).Elements[0].Uid, new Dictionary<string, string?> { ["Data array"] = array }));

    /// <summary>The members of the table, in the order of the file.</summary>
    private static List<(long Id, string Value)> Members(string text, int index = 0)
    {
        var element = VisuEditor.ElementSpans(text)[index];
        return VisuEditor.MembersOf(element).Select(m => (VisuEditor.IdOfMember(m), m.Child("Value")!.Outer)).ToList();
    }

    private static List<string> Guids(string text) =>
        Regex.Matches(Regex.Match(text, "(?s)<a n=\"LMGuids\".*?</a>").Value, "[0-9a-f-]{36}").Select(m => m.Value).ToList();

    private static string Value(string text, long id, int index = 0) => Members(text, index).Single(m => m.Id == id).Value;

    [Fact]
    public void Fixture_array_is_found_as_XAE_copied_it()
    {
        var data = VisuTable.Resolve(Check, "GVL_Ten.aRows", "");
        Assert.Equal("ARRAY [1..nRows] OF ST_Ten", data.ArrayType);
        Assert.Equal((1, 6, "GVL_Ten.nRows"), (data.First, data.Rows, data.Bound));
        Assert.Equal(["Bool", "Int", "DInt", "UDInt", "Word", "Real", "LReal", "String", "Time", "Byte"], data.Columns.Select(c => c.TypeClass));
        Assert.Equal("nByte", data.Columns[9].Field);
    }

    [Fact]
    public void Bounds_are_numbers_or_global_constants()
    {
        var qualified = VisuTable.Resolve(Check, "GVL_Data.aThree", "");
        Assert.Equal(("ARRAY [1..GVL_Size.nMax] OF ST_Three", 4, "GVL_Size.nMax"), (qualified.ArrayType, qualified.Rows, qualified.Bound));
        var numbers = VisuTable.Resolve(Check, "GVL_Data.aFive", "");
        Assert.Equal(("ARRAY [0..4] OF ST_Three", 0, 5, (string?)null), (numbers.ArrayType, numbers.First, numbers.Rows, numbers.Bound));
        var unqualified = VisuTable.Resolve(Check, "GVL_Data.aSize", "");
        Assert.Equal(("ARRAY [1..nMax] OF ST_Three", "GVL_Size.nMax"), (unqualified.ArrayType, unqualified.Bound));
        Assert.Equal(["nId", "sName", "fValue"], numbers.Columns.Select(c => c.Field));
    }

    [Theory]
    [InlineData("GVL_Data.aLong", "STRING(80)")]
    [InlineData("GVL_Data.aEleven", "11 fields")]
    [InlineData("GVL_Data.aChild", "extends")]
    [InlineData("GVL_Data.aInt", "INT, which is not a structure")]
    [InlineData("GVL_Data.aTwo", "one dimension")]
    [InlineData("GVL_Data.aVar", "not a VAR_GLOBAL CONSTANT")]
    [InlineData("GVL_Data.aMissing", "aMissing")]
    [InlineData("GVL_Data.aFive[1]", "plain variable path")]
    [InlineData("GVL_Data.aFive + 1", "plain variable path")]
    [InlineData("", "give the array variable")]
    public void Other_arrays_are_refused_with_the_reason(string array, string reason)
    {
        var e = Assert.Throws<ToolException>(() => VisuTable.Resolve(Check, array, ""));
        Assert.Contains(reason, e.Message, StringComparison.Ordinal);
        Assert.EndsWith("Nothing was changed.", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Same_array_gives_the_file_of_XAE_byte_for_byte()
    {
        Assert.Equal(Table10.TrimStart('\uFEFF'), SetArray(Table10, "GVL_Ten.aRows").TrimStart('\uFEFF'));
    }

    [Fact]
    public void Fixture_is_read_as_a_table()
    {
        var table = VisuDocument.Parse(Table10).Elements.Single();
        Assert.Equal(("Table", true), (table.Type, table.Known));
        Assert.Equal("\"GVL_Ten.aRows\"", table.Value("Data array"));
        Assert.Equal("\"GVL_Ten.aRows[INDEX].nByte\"", table.Value("Columns.Column[9].Variable"));
        var expressions = VisuDocument.Parse(Table10).Expressions().ToList();
        Assert.Equal(11, expressions.Count); // the data array and one variable per column
        Assert.All(expressions, e => Assert.Null(e.Ignored));
    }

    [Fact]
    public void Another_structure_keeps_the_settings_of_the_columns_that_stay()
    {
        var wide = Regex.Replace(Table10, "(<v n=\"Id\">1010392116L</v>\\s*<v n=\"Value\">)40<", "${1}77<");
        var after = SetArray(wide, "GVL_Data.aThree");
        Assert.Contains("<v n=\"Value\">77</v>", Value(after, 1010392116));
        var members = Members(after);
        Assert.Equal(Members(Table10).Count - 70, members.Count);
        Assert.DoesNotContain(members, m => m.Id is 4084595458 or 244056951 or 1488378029); // columns 3 - 9
        Assert.Equal("<v n=\"Value\">\"GVL_Data.aThree[INDEX].fValue\"</v>", Value(after, 1791247317));
        Assert.Equal("<v n=\"Value\">4</v>", Value(after, 3527550656)); // row count of column 2
        Assert.Equal("<v n=\"Value\">\"GVL_Data.aThree\"</v>", Value(after, VisuEditor.DataArray));
        var information = Value(after, VisuEditor.DataVariableInformation);
        Assert.Contains("\"ARRAY [1..GVL_Size.nMax] OF ST_Three\"", information);
        Assert.Contains("<v n=\"Identifier\">\"GVL_Size.nMax\"</v>", information);
        Assert.Contains("<v>GVL_Data.aThree[INDEX].sName</v>", information);
        Assert.Matches("<v>Int</v>\\s*<v>String</v>\\s*<v>Real</v>\\s*</a>", information);
        Assert.Equal(2, Regex.Matches(Value(after, 1668544811), "BasicTypeNodeValue\" t=\"Int16\">3<").Count);
        Assert.Equal(Guids(Table10), Guids(after)); // the same table keeps its initialization

        // and back: the columns 3 - 9 come from the fixture
        var back = SetArray(after, "GVL_Ten.aRows");
        Assert.Equal(Table10.TrimStart('\uFEFF'), back.TrimStart('\uFEFF').Replace(">77<", ">40<", StringComparison.Ordinal));
    }

    [Fact]
    public void A_number_as_bound_gives_no_bound_entry()
    {
        var information = Value(SetArray(Table10, "GVL_Data.aFive"), VisuEditor.DataVariableInformation);
        Assert.Contains("<v n=\"FirstRowIndex\">0</v>", information);
        Assert.Contains("<v n=\"RowCount\">5</v>", information);
        Assert.Contains("<a n=\"Bounds\" cet=\"ArrayBound\" />", information);
    }

    [Fact]
    public void New_table_is_built_from_the_fixture_with_GUIDs_of_its_own()
    {
        var editor = Editor(Part);
        var uid = editor.Add(new NewVisuElement("Table", 10, 20, 400, 200, Props: new Dictionary<string, string?> { ["Data array"] = "GVL_Data.aThree" }));
        var after = editor.Result();
        var index = VisuDocument.Parse(after).Elements.Count - 1;
        var table = VisuDocument.Parse(after).Elements[index];
        Assert.Equal((uid, "Table", "Table"), (table.Uid, table.Type, table.Name));
        Assert.Equal(("10", "20", "400", "200"), (table.Value("Position.X"), table.Value("Position.Y"), table.Value("Position.Width"), table.Value("Position.Height")));
        Assert.Equal(Members(Table10).Count - 70, Members(after, index).Count);
        Assert.DoesNotContain("GVL_Ten", VisuEditor.ElementSpans(after)[index].Outer);
        Assert.DoesNotContain("ST_Ten", VisuEditor.ElementSpans(after)[index].Outer);
        var guids = Guids(Table10);
        Assert.Equal(2, guids.Count);
        Assert.All(guids, g => Assert.DoesNotContain(g, after));
        Assert.Contains("<Type n=\"DataVariableInformation\">", after);
        Assert.Contains("<Type n=\"ArrayBound\">", after);
        Assert.Contains("<Type n=\"EArrayType\">", after);
        Assert.Equal(after.Count(c => c == '\n'), after.Split("\r\n").Length - 1); // CRLF like the page
    }

    /// <summary>A table with another name builds to "At least one statement is expected" (PROBES, M31).</summary>
    [Fact]
    public void Every_table_is_named_Table()
    {
        var props = new Dictionary<string, string?> { ["Data array"] = "GVL_Data.aThree" };
        var e = Assert.Throws<ToolException>(() => Editor(Part).Add(new NewVisuElement("Table", 10, 20, 400, 200, Name: "tblRows", Props: props)));
        Assert.Contains("cannot have a name of its own", e.Message, StringComparison.Ordinal);
        var editor = Editor(Table10);
        editor.Add(new NewVisuElement("Table", 10, 340, 400, 200, Name: "Table", Props: props));
        editor.Add(new NewVisuElement("Table", 10, 560, 400, 200, Props: props));
        Assert.Equal(["Table", "Table", "Table"], VisuDocument.Parse(editor.Result()).Elements.Select(t => t.Name));
    }

    /// <summary>Every table is named Table, so a change goes by uid; the name alone is refused when a page has two.</summary>
    [Fact]
    public void Two_tables_on_a_page_are_told_apart_by_uid()
    {
        var adding = Editor(Table10);
        var second = adding.Add(new NewVisuElement("Table", 10, 340, 400, 200, Props: new Dictionary<string, string?> { ["Data array"] = "GVL_Data.aThree" }));
        var page = adding.Result();
        var first = VisuDocument.Parse(page).Elements[0].Uid;
        Assert.NotEqual(first, second);

        var e = Assert.Throws<ToolException>(() => Editor(page).Update("Table", new Dictionary<string, string?> { ["Data array"] = "GVL_Data.aFive" }));
        Assert.Contains("Several elements have the name 'Table'", e.Message, StringComparison.Ordinal);
        Assert.Contains(first, e.Message, StringComparison.Ordinal);
        Assert.Contains(second, e.Message, StringComparison.Ordinal);
        Assert.Contains("Use the uid. Nothing was changed.", e.Message, StringComparison.Ordinal);

        var after = Change(page, x => x.Update(second, new Dictionary<string, string?> { ["Data array"] = "GVL_Data.aFive" }));
        var tables = VisuDocument.Parse(after).Elements;
        Assert.Equal("\"GVL_Ten.aRows\"", tables.Single(t => t.Uid == first).Value("Data array"));
        Assert.Equal("\"GVL_Data.aFive\"", tables.Single(t => t.Uid == second).Value("Data array"));
        Assert.Equal(VisuEditor.ElementSpans(page)[0].Outer, VisuEditor.ElementSpans(after)[0].Outer);
    }

    [Fact]
    public void New_table_needs_its_data_array()
    {
        var e = Assert.Throws<ToolException>(() => Editor(Part).Add(new NewVisuElement("Table", 10, 20, 400, 200)));
        Assert.Contains("needs 'Data array'", e.Message, StringComparison.Ordinal);
        Assert.Throws<ToolException>(() => SetArray(Table10, ""));
        Assert.Throws<ToolException>(() => SetArray(Table10, "GVL_Data.aLong"));
    }

    [Fact]
    public void Unknown_settings_of_a_table_are_not_overwritten()
    {
        // The member that hides column 2 (PROBES E6); its id for other columns is not known.
        var hidden = Table10.Replace("<v n=\"Id\">1882453005L</v>\r\n                      <v n=\"Value\">true</v>\r\n                    </o>",
            "<v n=\"Id\">1882453005L</v>\r\n                      <v n=\"Value\">true</v>\r\n                    </o>\r\n                    <o>\r\n                      <v n=\"Id\">3829854167L</v>\r\n                      <v n=\"Value\">false</v>\r\n                    </o>", StringComparison.Ordinal);
        Assert.NotEqual(Table10, hidden);
        var e = Assert.Throws<ToolException>(() => SetArray(hidden, "GVL_Data.aThree"));
        Assert.Contains("3829854167", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_place_of_a_table_is_found_and_renamed()
    {
        var document = VisuDocument.Parse(Table10);
        var hits = document.Find("GVL_Ten");
        Assert.Equal(42, hits.Sum(h => h.Count)); // data array, 3 x 10 column expressions, 10 column names, the bound
        Assert.All(hits, h => Assert.Null(h.Blocked));
        Assert.All(hits, h => Assert.False(h.IsText));
        Assert.All(hits, h => Assert.True(h.IsTable));
        Assert.Equal(["Data variable information.Data array type", "Data variable information.Bounds[0].Identifier"], document.Find("nRows").Select(h => h.Place));
        Assert.Single(document.Find("ST_Ten"));
        Assert.Equal(4, document.Find("bOn").Sum(h => h.Count)); // three expressions and the column name of column 0
    }

    [Theory]
    [InlineData("GVL_Ten", "GVL_Rows", 42)]
    [InlineData("nRows", "nLines", 2)]
    [InlineData("ST_Ten", "ST_Line", 1)]
    [InlineData("bOn", "bActive", 4)]
    public void Rename_changes_every_place_and_nothing_else(string oldName, string newName, int count)
    {
        var editor = Editor(Table10);
        Assert.Equal(count, editor.Rename(oldName, newName));
        var after = editor.Result();
        Assert.Empty(VisuDocument.Parse(after).Find(oldName));
        Assert.Equal(count, VisuDocument.Parse(after).Find(newName).Sum(h => h.Count));
        Assert.Equal(Table10.Length + (count * (newName.Length - oldName.Length)), after.Length);

        var tables = Editor(Table10);
        Assert.Equal(count, tables.RenameTables(oldName, newName));
        Assert.Equal(after, tables.Result());
    }
}
