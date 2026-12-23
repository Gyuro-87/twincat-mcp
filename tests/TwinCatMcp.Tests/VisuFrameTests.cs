using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TwinCatMcp.Plc;

namespace TwinCatMcp.Tests;

/// <summary>
/// Frames with parameters (SPEC_0_6 8.3, dev/PROBES.md I1 - I6). The fixtures are pages of a throwaway probe project with invented
/// names, saved by XAE 4024.78: VIS_FaceEmpty a new page, VIS_FaceInterface the same with an interface written by import (I1),
/// VIS_HostEmpty an empty page, VIS_FrameHand a frame on VIS_Face that the maintainer made by hand (I2), VIS_FrameEdited three
/// frames that the maintainer moved and saved, one of them after OK in the parameter dialog, which fills the tree too (I3).
/// </summary>
public sealed class VisuFrameTests
{
    private static readonly string FaceEmpty = Fixture("VIS_FaceEmpty");
    private static readonly string FaceInterface = Fixture("VIS_FaceInterface");
    private static readonly string HostEmpty = Fixture("VIS_HostEmpty");
    private static readonly string Hand = Fixture("VIS_FrameHand");
    private static readonly string Edited = Fixture("VIS_FrameEdited");

    private static readonly Dictionary<string, string?> HandValues = new()
    {
        ["bValue"] = "GVL_Par.bRun", ["nValue"] = "GVL_Par.nSpeed", ["fValue"] = "GVL_Par.fLevel", ["sText"] = "GVL_Par.sName",
        ["eLevel"] = "GVL_Par.eLevel", ["fbBox"] = "GVL_Par.afbBox[1]", ["stBox"] = "GVL_Par.astBox[1]",
    };

    private static string Fixture(string name) => new UTF8Encoding(false).GetString(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".TcVIS")));

    private static IReadOnlyList<VisuParameter> FaceParameters() => VisuFrames.Parse(VisuDocument.Parse(FaceInterface).Interface, out _);

    private static NewFrameParameters FaceFrame(Dictionary<string, string?> values) => new(
        FaceParameters().Select(p => (p, VisuFrames.TypeClass(p, t => t == "E_Lvl" ? PlcKinds.Enum : null, out _)!)).ToList(), values);

    private static string Change(string text, Action<VisuEditor> change)
    {
        var editor = new VisuEditor(text, VisuTexts.Parse([]));
        change(editor);
        return editor.Result();
    }

    private static VisuElement Frame(string text, int index = 0) => VisuDocument.Parse(text).Elements.Where(e => e.Type == "Frame").ElementAt(index);

    [Fact]
    public void Interface_is_parsed_in_the_form_of_the_probe()
    {
        var parameters = FaceParameters();
        Assert.Equal(["bValue", "nValue", "fValue", "sText", "eLevel", "fbBox", "stBox"], parameters.Select(p => p.Name));
        Assert.Equal([false, false, false, false, false, true, true], parameters.Select(p => p.InOut));
        Assert.Equal("E_Lvl", parameters[4].Type);
        Assert.Equal(VisuDocument.Parse(FaceInterface).Interface, string.Concat(VisuFrames.Lines(parameters).Select(l => l + "\n")));
        Assert.Empty(VisuFrames.Parse(VisuDocument.Parse(FaceEmpty).Interface, out var problem));
        Assert.Null(problem);
    }

    [Theory]
    [InlineData("VAR_INPUT\n    a : INT; // comment\nEND_VAR", "not of the form")]
    [InlineData("VAR_INPUT\n    a : INT := 5;\nEND_VAR", "not of the form")]
    [InlineData("VAR_INPUT\n    a, b : INT;\nEND_VAR", "not of the form")]
    [InlineData("VAR_INPUT\n    a : ARRAY[1..2] OF INT;\nEND_VAR", "not of the form")]
    [InlineData("VAR\n    a : INT;\nEND_VAR", "is not VAR_INPUT or VAR_IN_OUT")]
    [InlineData("VAR_INPUT\n    a : INT;", "END_VAR is missing")]
    [InlineData("VAR_INPUT\n    a : INT;\nEND_VAR\nVAR_IN_OUT\n    A : FB_X;\nEND_VAR", "declared twice")]
    public void Interface_of_an_unprobed_form_is_refused(string text, string reason)
    {
        Assert.Empty(VisuFrames.Parse(text, out var problem));
        Assert.Contains(reason, problem);
    }

    [Fact]
    public void Comments_of_an_existing_interface_are_taken_out_before_parsing()
    {
        // The forms of probe F1, and a comment that holds the signs of a declaration (SPEC_0_7 2.2 rule 1).
        const string commented = "VAR_INPUT // the inputs\n    // a line of its own\n    nA : INT; // at the end\n    fB : REAL; (* block *)\n"
            + "    (* over\n       two lines *)\n    bC : BOOL; (* x : INT; END_VAR *)\n    /* c : INT; */ sD : STRING(80);\nEND_VAR\n"
            + "VAR_IN_OUT\n    fbE : FB_E; // 'not a string\nEND_VAR\n";
        var parameters = VisuFrames.ParseExisting(commented, out var problem);
        Assert.Null(problem);
        Assert.Equal(["nA : INT", "fB : REAL", "bC : BOOL", "sD : STRING(80)", "fbE : FB_E"], parameters.Select(p => $"{p.Name} : {p.Type}"));
        Assert.True(parameters[4].InOut);
        Assert.Empty(VisuFrames.Parse(commented, out problem)); // set_visualization_interface still refuses comments
        Assert.Contains("VAR_INPUT // the inputs", problem);
        Assert.Empty(VisuFrames.ParseExisting("VAR_INPUT\n    a : INT := 5; // initial\nEND_VAR", out problem));
        Assert.Contains("not of the form", problem);
        Assert.Empty(VisuFrames.ParseExisting("VAR_INPUT\n    {attribute 'hide'}\n    a : INT;\nEND_VAR", out problem));
        Assert.Contains("not of the form", problem);
    }

    [Fact]
    public void Comments_are_stripped_outside_strings_and_pragmas()
    {
        Assert.Equal("a := 'x // y'; \nb := \"(* z *)\";   {attribute 'a // b'}", StLexer.StripComments("a := 'x // y'; // c\nb := \"(* z *)\"; (* d *) {attribute 'a // b'}"));
        Assert.Equal("a;  \n\nb;", StLexer.StripComments("a; (* one\n(* nested *)\nthree *)b;"));
        Assert.Equal("a;  ", StLexer.StripComments("a; (* never closed"));
    }

    [Fact]
    public void Node_ids_are_the_crc_of_the_path()
    {
        // The ids of the probe (PROBES I2) and the fixed ones of the frame template.
        Assert.Equal(3295163800, VisuEditor.ParameterId("bValue"));
        Assert.Equal(3813363275, VisuEditor.ParameterId("fbBox"));
        Assert.Equal(983811321, VisuEditor.ParameterId("sTitle"));
        Assert.Equal(2473092364u, VisuEditor.Crc32(Encoding.UTF8.GetBytes("m_References.pReferences.[0]")));
        Assert.Equal(363316305u, VisuEditor.Crc32(Encoding.UTF8.GetBytes("m_References")));
    }

    [Fact]
    public void Type_class_is_only_given_for_probed_types()
    {
        string? Of(string name, bool inOut, string type, int? kind = null) => VisuFrames.TypeClass(new VisuParameter(name, inOut, type), _ => kind, out _);
        Assert.Equal("Bool", Of("b", false, "bool"));
        Assert.Equal("String", Of("s", false, "STRING"));
        Assert.Equal("Userdef", Of("e", false, "E_X", PlcKinds.Enum));
        Assert.Equal("Reference", Of("f", true, "FB_X"));
        Assert.Equal("Reference", Of("n", true, "DINT"));
        Assert.Equal("WString", Of("w", false, "WSTRING"));
        Assert.Equal("DInt", Of("d", false, "DINT"));
        Assert.Equal("TimeOfDay", Of("t", false, "TOD"));
        Assert.Equal("String", Of("s", false, "STRING(GVL_Const.nLen)"));
        Assert.Equal("Userdef", Of("st", false, "ST_X", PlcKinds.Struct));
        Assert.Equal("Userdef", Of("a", false, "T_X", PlcKinds.Alias));
        Assert.Null(Of("w", false, "WSTRING(20)"));
        Assert.Null(Of("u", false, "U_X", PlcKinds.Union));
        Assert.Null(Of("f", false, "FB_X", PlcKinds.FunctionBlock));
        Assert.Null(Of("l", false, "LDATE"));
        Assert.Equal("TIME_OF_DAY", VisuFrames.QualifiedName("tod"));
        Assert.Equal("DATE_AND_TIME", VisuFrames.QualifiedName("DT"));
        Assert.Equal("STRING(80)", VisuFrames.QualifiedName("STRING( 80 )"));
        Assert.Equal("ST_X", VisuFrames.QualifiedName("ST_X"));
    }

    [Theory]
    [InlineData("GVL.fbA", true)]
    [InlineData("GVL.afb[GVL.n]", true)]
    [InlineData("GVL.a[1].st.b[i, j + 1]", true)]
    [InlineData("fbLocal", true)]
    [InlineData("0", false)]
    [InlineData("TRUE", false)]
    [InlineData("GVL.n + 1", false)]
    [InlineData("GVL.p^", false)]
    [InlineData("F(1)", false)]
    [InlineData("GVL.a[1", false)]
    public void In_out_needs_a_variable(string value, bool variable) => Assert.Equal(variable, VisuFrames.IsVariable(value));

    [Fact]
    public void Values_are_refused_only_where_xae_refuses_them()
    {
        var box = new VisuParameter("fbBox", true, "FB_Box");
        var speed = new VisuParameter("nValue", false, "INT");
        var text = new VisuParameter("sText", false, "STRING");
        Assert.Contains("needs a variable", VisuFrames.Refusal(box, "0", null));
        Assert.Contains("FB_Other", VisuFrames.Refusal(box, "GVL.fbX", "FB_Other"));
        Assert.Null(VisuFrames.Refusal(box, "GVL.afb[GVL.n]", null));
        Assert.Null(VisuFrames.Refusal(speed, "GVL.n + 1", null)); // I4: an expression builds
        Assert.Null(VisuFrames.Refusal(speed, "GVL.f", "REAL"));
        Assert.Null(VisuFrames.Refusal(speed, "GVL.s", "STRING(80)")); // not built in I8: left to the build
        Assert.Null(VisuFrames.Refusal(text, "GVL.s", "STRING(80)"));
        Assert.True(VisuFrames.HasNonAsciiString("'Tank ő'"));
        Assert.False(VisuFrames.IsString("WSTRING"));
        Assert.True(VisuFrames.IsString("STRING(80)"));
        Assert.False(VisuFrames.HasNonAsciiString("GVL.sŐ"));
    }

    [Theory]
    [InlineData("WSTRING", "GVL.s", "STRING(80)", true)]
    [InlineData("STRING(80)", "GVL.w", "WSTRING", true)]
    [InlineData("STRING(80)", "'Tank ő'", null, false)]
    [InlineData("WSTRING", "'Tank ő'", null, true)]
    [InlineData("WSTRING", "\"Tank ő\"", null, false)]
    [InlineData("T_Name", "GVL.s", "STRING(80)", false)]
    [InlineData("TIME", "GVL.n", "DINT", true)]
    [InlineData("TIME", "T#5S", null, false)]
    [InlineData("LREAL", "GVL.n", "INT", false)]
    [InlineData("DWORD", "GVL.n", "DINT", false)]
    [InlineData("UINT", "GVL.n", "UDINT", true)]
    [InlineData("DINT", "GVL.n", "LINT", true)]
    [InlineData("BYTE", "GVL.n", "WORD", true)]
    [InlineData("SINT", "300", null, false)]
    [InlineData("ST_Box", "GVL.n", "INT", true)]
    [InlineData("ST_Box", "GVL.st", "ST_Other", true)]
    [InlineData("E_Mode", "GVL.n", "INT", false)]
    public void Conversions_are_refused_as_in_probe_i8(string parameterType, string value, string? valueType, bool refused)
    {
        int? Kind(string t) => t switch { "ST_Box" => PlcKinds.Struct, "T_Name" => PlcKinds.Alias, "E_Mode" => PlcKinds.Enum, _ => null };
        var refusal = VisuFrames.Refusal(new VisuParameter("p", false, parameterType), value, valueType, Kind);
        Assert.Equal(refused, refusal is not null);
    }

    [Theory]
    [InlineData("VIS_Types", "VIS_TypesHand")]
    [InlineData("VIS_Types2", "VIS_Types2Hand")]
    public void New_frame_of_every_probed_type_equals_the_hand_frame(string target, string hand)
    {
        var parameters = VisuFrames.Parse(VisuDocument.Parse(Fixture(target)).Interface, out var problem);
        Assert.Null(problem);
        var handText = Fixture(hand);
        var reference = Assert.Single(Frame(handText).References);
        var values = reference.Details.ToDictionary(d => d.Name, d => d.Value);
        int? Kind(string t) => t switch { "ST_Box" => PlcKinds.Struct, "T_Name" => PlcKinds.Alias, _ => null };
        var frame = new NewFrameParameters(parameters.Select(p => (p, VisuFrames.TypeClass(p, Kind, out _)!)).ToList(), values);
        var after = Change(HostEmpty, e => e.Add(new NewVisuElement("Frame", 10, 10, 200, 100, "frmNew",
            Props: new Dictionary<string, string?> { [VisuEditor.FrameReference] = target }, Parameters: frame)));
        Assert.Equal(Parts(handText, parameters), Parts(after, parameters));
        Assert.Equal(values, Assert.Single(Frame(after).References).Details.ToDictionary(d => d.Name, d => d.Value));

        // TOD in the interface, TIME_OF_DAY in the frame: still the same parameters.
        var uid = Frame(handText).Uid;
        var changed = Change(handText, e => e.SetParameters(uid, new Dictionary<string, string?> { [parameters[0].Name] = values[parameters[0].Name] }, parameters, target));
        Assert.All(Frame(changed).References[0].Details, d => Assert.Null(d.Disagree));
    }

    [Fact]
    public void Hand_frame_shows_type_and_value_of_each_parameter()
    {
        var reference = Assert.Single(Frame(Hand).References);
        Assert.Equal("VIS_Face", reference.Name);
        Assert.Equal(HandValues, reference.Details.ToDictionary(d => d.Name, d => d.Value));
        Assert.All(reference.Details, d => Assert.Null(d.Disagree));
        Assert.Equal("fbBox : FB_Box (VAR_IN_OUT) := GVL_Par.afbBox[1]", reference.Parameters[5]);
    }

    [Fact]
    public void Edited_frames_agree_also_where_the_tree_holds_the_values()
    {
        var frames = VisuDocument.Parse(Edited).Elements.Where(e => e.Type == "Frame").ToList();
        Assert.Equal(3, frames.Count);
        Assert.All(frames, f => Assert.All(Assert.Single(f.References).Details, d => Assert.Null(d.Disagree)));
        Assert.All(frames, f => Assert.Null(VisuEditor.FrameBlocked(f)));
        Assert.Equal(["GVL_Par.afbBox[1]", "GVL_Par.afbBox[2]", "GVL_Par.afbBox[3]"], frames.Select(f => f.References[0].Details.Single(d => d.Name == "fbBox").Value).Order());
    }

    [Fact]
    public void New_frame_has_the_parameter_parts_of_the_hand_frame()
    {
        var after = Change(HostEmpty, e => e.Add(new NewVisuElement("Frame", 10, 10, 200, 100, "frmNew",
            Props: new Dictionary<string, string?> { [VisuEditor.FrameReference] = "VIS_Face" }, Parameters: FaceFrame(HandValues))));
        var reference = Assert.Single(Frame(after).References);
        Assert.Equal(HandValues, reference.Details.ToDictionary(d => d.Name, d => d.Value));
        Assert.All(reference.Details, d => Assert.Null(d.Disagree));
        Assert.Equal(Parts(Hand), Parts(after));
        Assert.Single(Regex.Matches(after, $"<v n=\"Id\">{VisuEditor.FirstReference}L</v>"));
        Assert.Equal("true", Field(Member(after, 2597686782)!, "Value")); // IsStatic, as XAE saves a frame
    }

    [Fact]
    public void New_frame_leaves_an_input_without_value_out_of_its_members()
    {
        var values = new Dictionary<string, string?>(HandValues) { ["sText"] = null };
        var after = Change(HostEmpty, e => e.Add(new NewVisuElement("Frame", 10, 10, 200, 100, "frmNew",
            Props: new Dictionary<string, string?> { [VisuEditor.FrameReference] = "VIS_Face" }, Parameters: FaceFrame(values))));
        Assert.Null(Member(after, VisuEditor.ParameterId("sText")));
        Assert.Null(Frame(after).References[0].Details.Single(d => d.Name == "sText").Value);
    }

    [Theory]
    [InlineData(true, "A_Pos", "GVL.st", "ST_Pos", false)] // F2: the case that 0.6.8 refused
    [InlineData(true, "AA_Pos", "GVL.st", "ST_Pos", false)]
    [InlineData(false, "A_Pos", "GVL.st", "ST_Pos", false)]
    [InlineData(false, "ST_Pos", "GVL.a", "ST_Pos", false)] // the value's alias is followed by the variable check
    [InlineData(true, "A_Pos", "GVL.o", "ST_Other", true)]
    [InlineData(false, "A_Pos", "GVL.n", "INT", true)] // F2 control: the build refuses an INT for a structure
    [InlineData(false, "A_Small", "GVL.n", "DINT", true)] // an alias of INT narrows as INT does (I8)
    [InlineData(false, "A_Small", "GVL.n", "SINT", false)]
    public void Aliases_of_the_parameter_type_are_followed(bool inOut, string parameterType, string value, string valueType, bool refused)
    {
        int? Kind(string t) => t switch { "ST_Pos" or "ST_Other" => PlcKinds.Struct, "A_Pos" or "AA_Pos" or "A_Small" => PlcKinds.Alias, _ => null };
        string Follow(string t) => t switch { "A_Pos" or "AA_Pos" => "ST_Pos", "A_Small" => "INT", _ => t };
        var refusal = VisuFrames.Refusal(new VisuParameter("p", inOut, parameterType), value, valueType, Kind, Follow);
        Assert.Equal(refused, refusal is not null);
        if (refused && parameterType.StartsWith('A'))
        {
            Assert.Contains($"{parameterType} (an alias of {Follow(parameterType)})", refusal);
        }
    }

    [Theory]
    [InlineData(2, 363316305L, false, "press OK in its parameter dialog")] // the value node in the tree of the frame that holds the values there too
    [InlineData(0, 2473092364L, true, "press OK in its parameter dialog")] // the whole copy of the reference node
    [InlineData(2, 2473092364L, true, "press OK in its parameter dialog")]
    [InlineData(0, 2473092364L, false, "holds different values")] // the value node in the copy: the places disagree, read only
    public void Missing_place_of_a_value_is_refused_with_the_frame_and_the_parameter(int index, long member, bool whole, string reason)
    {
        var frame = Frame(Edited, index);
        var broken = whole ? WithoutMember(Edited, index, member) : WithoutValueNode(Edited, index, member, "nValue");
        var error = Assert.Throws<ToolException>(() => Change(broken, e => e.SetParameters(frame.Uid, new Dictionary<string, string?> { ["nValue"] = "GVL_Par.nOther" }, FaceParameters(), "VIS_Face")));
        Assert.Contains($"'{frame.Name}'", error.Message);
        Assert.Contains(whole ? "2473092364" : "nValue", error.Message);
        Assert.Contains("Nothing was changed", error.Message);
        Assert.Contains(reason, error.Message);
    }

    [Fact]
    public void Changed_value_is_written_in_every_place()
    {
        // The third frame holds its values in the tree too (OK in the parameter dialog).
        foreach (var index in new[] { 0, 1, 2 })
        {
            var frame = Frame(Edited, index);
            var after = Change(Edited, e => e.SetParameters(frame.Uid, new Dictionary<string, string?> { ["fbBox"] = "GVL_Par.afbBox[GVL_Par.nIndex]", ["sText"] = null }, FaceParameters(), "VIS_Face"));
            var changed = VisuDocument.Parse(after).Elements.Single(e => e.Uid == frame.Uid).References[0].Details;
            Assert.Equal("GVL_Par.afbBox[GVL_Par.nIndex]", changed.Single(d => d.Name == "fbBox").Value);
            Assert.Null(changed.Single(d => d.Name == "sText").Value);
            Assert.All(changed, d => Assert.Null(d.Disagree));
            Assert.Equal(VisuDocument.Parse(Edited).Elements.Count, VisuDocument.Parse(after).Elements.Count);
        }
    }

    [Fact]
    public void Frame_is_changed_only_with_the_interface_and_the_target_it_shows()
    {
        var uid = Frame(Edited).Uid;
        var fewer = FaceParameters().Take(6).ToList();
        Assert.Contains("do not match", Assert.Throws<ToolException>(() => Change(Edited, e => e.SetParameters(uid, new Dictionary<string, string?> { ["nValue"] = "1" }, fewer, "VIS_Face"))).Message);
        Assert.Contains("not VIS_Other", Assert.Throws<ToolException>(() => Change(Edited, e => e.SetParameters(uid, new Dictionary<string, string?> { ["nValue"] = "1" }, FaceParameters(), "VIS_Other"))).Message);
        Assert.Contains("must have a value", Assert.Throws<ToolException>(() => Change(Edited, e => e.SetParameters(uid, new Dictionary<string, string?> { ["fbBox"] = null }, FaceParameters(), "VIS_Face"))).Message);
    }

    [Fact]
    public void Disagreeing_places_make_the_frame_read_only()
    {
        var own = $"<v n=\"Id\">{VisuEditor.ParameterId("nValue")}L</v>";
        var at = Hand.IndexOf(own, StringComparison.Ordinal);
        var wrong = Hand[..at] + Hand[at..].Replace("\"GVL_Par.nSpeed\"", "\"GVL_Par.nOther\"", StringComparison.Ordinal);
        var frame = Frame(wrong);
        Assert.NotNull(frame.References[0].Details.Single(d => d.Name == "nValue").Disagree);
        Assert.Contains("nValue", VisuEditor.FrameBlocked(frame));
        Assert.Contains("different values", Assert.Throws<ToolException>(() => Change(wrong, e => e.SetParameters(frame.Uid, new Dictionary<string, string?> { ["bValue"] = "TRUE" }, FaceParameters(), "VIS_Face"))).Message);
        Assert.Equal(0, new VisuEditor(wrong, VisuTexts.Parse([])).Rename("GVL_Par", "GVL_X"));
    }

    [Fact]
    public void Rename_reaches_every_place_of_the_values()
    {
        var hits = VisuDocument.Parse(Edited).Find("GVL_Par");
        Assert.All(hits.Where(h => h.Place.StartsWith("Frame ", StringComparison.Ordinal)), h => Assert.Null(h.Blocked));
        var editor = new VisuEditor(Edited, VisuTexts.Parse([]));
        Assert.Equal(hits.Sum(h => h.Count), editor.Rename("GVL_Par", "GVL_New"));
        var after = editor.Result();
        Assert.DoesNotContain("GVL_Par", after, StringComparison.Ordinal);
        Assert.All(VisuDocument.Parse(after).Elements.Where(e => e.Type == "Frame"), f => Assert.All(f.References[0].Details, d => Assert.Null(d.Disagree)));
    }

    [Fact]
    public void Interface_is_written_as_xae_writes_it()
    {
        var after = Change(FaceEmpty, e => e.SetInterface(VisuFrames.Lines(FaceParameters())));
        Assert.Equal(VisuDocument.Parse(FaceInterface).Interface, VisuDocument.Parse(after).Interface);
        Assert.Equal(Lines(FaceInterface), Lines(after)); // ids and the kept END_VAR of id 1, as in the import of the probe
        var back = Change(after, e => e.SetInterface(["VAR_IN_OUT", "\t", "END_VAR"]));
        Assert.Equal(VisuDocument.Parse(FaceEmpty).Interface, VisuDocument.Parse(back).Interface);
    }

    /// <summary>Id and text of each line of the interface, and the id counter.</summary>
    private static string Lines(string text)
    {
        var doc = XDocument.Parse(text.TrimStart('\uFEFF'));
        var lines = doc.Descendants().Single(e => (string?)e.Attribute("n") == "TextLines").Elements()
            .Select(o => $"{Field(o, "Id")}={Field(o, "Text")}");
        return string.Join("|", lines) + "|" + doc.Descendants().First(e => (string?)e.Attribute("n") == "UniqueIdGenerator").Value;
    }

    /// <summary>The text without the BasicTypeNodeValue of one parameter in a member of the frame with the index.</summary>
    private static string WithoutValueNode(string text, int index, long member, string parameter)
    {
        var lines = text.Split('\n').ToList();
        var frames = lines.Select((l, i) => (l, i)).Where(x => x.l.Contains("<v n=\"VisualElementTypeName\">\"VisuFbFrame\"</v>")).Select(x => x.i).ToList();
        var start = index == 0 ? 0 : frames[index - 1];
        var at = lines.FindIndex(start, l => l.Trim() == $"<v n=\"Id\">{member}L</v>");
        var name = lines.FindIndex(at, l => l.Trim() == $"<v n=\"TypeNodeName\">\"{parameter}\"</v>");
        Assert.True(at > 0 && name < frames[index]);
        var value = lines.FindLastIndex(name, l => l.Contains("n=\"BasicTypeNodeValue\""));
        Assert.True(value > at);
        lines.RemoveAt(value);
        return string.Join('\n', lines);
    }

    /// <summary>The text without a member of the frame with the index.</summary>
    private static string WithoutMember(string text, int index, long member)
    {
        var lines = text.Split('\n').ToList();
        var frames = lines.Select((l, i) => (l, i)).Where(x => x.l.Contains("<v n=\"VisualElementTypeName\">\"VisuFbFrame\"</v>")).Select(x => x.i).ToList();
        var at = lines.FindIndex(index == 0 ? 0 : frames[index - 1], l => l.Trim() == $"<v n=\"Id\">{member}L</v>");
        var open = at - 1;
        var indent = lines[open][..lines[open].IndexOf('<')];
        var close = lines.FindIndex(at, l => l.TrimEnd('\r') == indent + "</o>");
        Assert.True(lines[open].Trim() == "<o>" && close < frames[index]);
        lines.RemoveRange(open, close - open + 1);
        return string.Join('\n', lines);
    }

    private static string? Field(XElement o, string name) => o.Elements().FirstOrDefault(e => (string?)e.Attribute("n") == name)?.Value;

    private static XElement? Member(string text, long id) => XDocument.Parse(text.TrimStart('\uFEFF')).Descendants("o")
        .FirstOrDefault(o => o.Elements("v").Any(v => (string?)v.Attribute("n") == "Id" && v.Value == $"{id}L"));

    /// <summary>
    /// The member 2473092364 and the members of the parameters with blank values and type names left out: the server and XAE may
    /// name a type of the same definition differently (dev/PROBES.md I3).
    /// </summary>
    private static string Parts(string text) => Parts(text, FaceParameters());

    private static string Parts(string text, IReadOnlyList<VisuParameter> parameters)
    {
        var parts = new List<XElement> { new(Member(text, VisuEditor.FirstReference)!) };
        parts.AddRange(parameters.Select(p => Member(text, VisuEditor.ParameterId(p.Name))).OfType<XElement>().Select(x => new XElement(x)));
        foreach (var e in parts.SelectMany(p => p.DescendantsAndSelf()))
        {
            e.Attribute("t")?.Remove();
            if ((string?)e.Attribute("n") is "BasicTypeNodeValue" or "Value" && !e.HasElements)
            {
                e.Value = "";
            }
        }

        return string.Join("\n", parts.Select(p => p.ToString(SaveOptions.DisableFormatting)));
    }
}
