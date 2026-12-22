using System.Text;
using System.Text.RegularExpressions;
using TwinCatMcp.Plc;

namespace TwinCatMcp.Tests;

/// <summary>
/// Change of page by an element (SPEC_0_6 7.3, PROBES M22). The fixtures are pages of a throwaway probe project with invented names:
/// VIS_ActionsBase after the import of a change of page on btnFirst (fixed target) and recHome (expression), VIS_ActionsHand the same
/// after the user set btnLast to VIS_C by hand in XAE 4024.78 and saved. The mixed array is the form XAE wrote in pilot B2.
/// </summary>
public sealed class VisuActionTests
{
    private static readonly string Base = Fixture("VIS_ActionsBase");
    private static readonly string Hand = Fixture("VIS_ActionsHand");

    private const string Mixed = """
        <d n="VisualElementInputActions" t="Hashtable" ckt="String" cvt="IInputAction[]">
                          <v>OnMouseClick</v>
                          <a et="IInputAction">
                            <o t="ChangeVisuInputAction">
                              <v n="AssignExpr">""</v>
                              <n n="Assign" />
                              <v n="Assign33">"VIS_B"</v>
                              <v n="Type" t="ChangeVisuType">Assignment</v>
                            </o>
                            <o t="STSnippetInputAction">
                              <v n="STSnippet">"GVL_Nav.nCount := GVL_Nav.nCount + 1;"</v>
                            </o>
                          </a>
                        </d>
        """;

    private static string Fixture(string name) => new UTF8Encoding(false).GetString(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".TcVIS")));

    private static VisuTexts Texts() => VisuTexts.Parse([]);

    private static string Change(string text, Action<VisuEditor> change)
    {
        var editor = new VisuEditor(text, Texts());
        change(editor);
        return editor.Result();
    }

    private static VisuElement Element(string text, string name) => VisuDocument.Parse(text).Elements.Single(e => e.Name == name);

    /// <summary>The page with the mixed array on the lamp, in place of its empty list of actions.</summary>
    private static string WithMixed()
    {
        var at = Base.IndexOf("\"lmpMid\"", StringComparison.Ordinal);
        var empty = Base.IndexOf("<d n=\"VisualElementInputActions\" t=\"Hashtable\" />", at, StringComparison.Ordinal);
        Assert.True(at > 0 && empty > at);
        return string.Concat(Base.AsSpan(0, empty), Mixed.Trim(), Base.AsSpan(empty + "<d n=\"VisualElementInputActions\" t=\"Hashtable\" />".Length));
    }

    private static string ElementText(string text, string name) =>
        VisuEditor.ElementSpans(text).Single(e => VisuEditor.Plain(e.Child("VisualElementName")) == name).Outer;

    [Fact]
    public void Actions_are_read_in_every_form()
    {
        var hand = VisuDocument.Parse(Hand);
        Assert.Equal("Action OnMouseClick: change shown visualization to VIS_B", Assert.Single(hand.Elements.Single(e => e.Name == "btnFirst").Actions).Text);
        var expression = Assert.Single(hand.Elements.Single(e => e.Name == "recHome").Actions);
        Assert.Equal(("GVL_Nav.sNavTarget", null), (expression.Expression, expression.Target));
        Assert.Equal("VIS_C", Assert.Single(hand.Elements.Single(e => e.Name == "btnLast").Actions).Target);
        Assert.Empty(hand.Elements.Single(e => e.Name == "lmpMid").Actions);
        Assert.All(hand.Elements.Where(e => e.Actions.Count > 0), e => Assert.True(e.HasOnlyChangePage));

        var mixed = Element(WithMixed(), "lmpMid");
        Assert.Equal(["ChangeShownVisualization", "ExecuteST"], mixed.Actions.Select(a => a.Kind));
        Assert.False(mixed.HasOnlyChangePage);
        Assert.Equal("Action OnMouseClick: execute ST code: GVL_Nav.nCount := GVL_Nav.nCount + 1;", mixed.Actions[1].Text);
    }

    [Fact]
    public void Get_visualization_shows_every_action()
    {
        var text = VisuDocument.Parse(WithMixed()).Format("Plc1/VISUs/VIS_A");
        Assert.Contains("  Action OnMouseClick: change shown visualization to the name in GVL_Nav.sNavTarget\n", text);
        Assert.Contains("  Action OnMouseClick: change shown visualization to VIS_B\n  Action OnMouseClick: execute ST code: GVL_Nav.nCount", text);
        Assert.DoesNotContain("not shown)", text);
    }

    [Fact]
    public void An_unknown_kind_is_named_with_its_values()
    {
        var page = WithMixed().Replace("<o t=\"STSnippetInputAction\">\r\n", "<o t=\"WriteVariableInputAction\">\r\n", StringComparison.Ordinal)
            .Replace("<o t=\"STSnippetInputAction\">\n", "<o t=\"WriteVariableInputAction\">\n", StringComparison.Ordinal);
        var action = Element(page, "lmpMid").Actions[1];
        Assert.Equal("WriteVariableInputAction", action.Kind);
        Assert.Contains("WriteVariableInputAction (STSnippet=", action.Text);
    }

    [Fact]
    public void A_change_of_page_is_written_as_XAE_writes_it()
    {
        var after = Change(Base, e => e.SetAction("btnLast", new NewVisuAction("onmouseclick", "ChangeShownVisualization", "VIS_C", null)));
        // XAE saved the same element after the user set the action by hand.
        Assert.Equal(ElementText(Hand, "btnLast"), ElementText(after, "btnLast"));
        Assert.Equal("VIS_C", Assert.Single(Element(after, "btnLast").Actions).Target);
        Assert.Contains("<Type n=\"IInputAction[]\">_3S.CoDeSys.VisualElem.IInputAction[], VisualElem, Version=3.5.13.0", after);
        Assert.Equal(Base.Length + ElementText(Hand, "btnLast").Length - ElementText(Base, "btnLast").Length, after.Length);
    }

    [Fact]
    public void A_new_element_gets_its_change_of_page_and_clears_the_static_flag()
    {
        var after = Change(Base, e => e.Add(new NewVisuElement("Rectangle", 400, 20, 100, 40, "recGo", Action: new NewVisuAction("OnMouseClick", "ChangeShownVisualization", null, "GVL_Nav.sNavTarget"))));
        var element = Element(after, "recGo");
        Assert.Equal("GVL_Nav.sNavTarget", Assert.Single(element.Actions).Expression);
        Assert.Equal("false", element.Members.Single(m => m.Id == VisuEditor.IsStatic).Value);
        Assert.Contains("<v n=\"Type\" t=\"ChangeVisuType\">AssignExpression</v>", ElementText(after, "recGo"));
    }

    [Fact]
    public void A_change_of_page_is_changed_and_removed()
    {
        var changed = Change(Hand, e => e.SetAction("btnFirst", new NewVisuAction("OnMouseClick", "ChangeShownVisualization", "VIS_C", null)));
        Assert.Equal("VIS_C", Assert.Single(Element(changed, "btnFirst").Actions).Target);
        Assert.Contains("    Action OnMouseClick: change shown visualization to VIS_B -> change shown visualization to VIS_C\n", VisuEditor.Diff(Hand, changed));

        var removed = Change(Hand, e => e.SetAction("recHome", null));
        Assert.Empty(Element(removed, "recHome").Actions);
        Assert.Contains("<d n=\"VisualElementInputActions\" t=\"Hashtable\" />", ElementText(removed, "recHome"));
        Assert.Equal(ElementText(Hand, "btnLast"), ElementText(removed, "btnLast"));
    }

    [Fact]
    public void Other_kinds_and_mixed_actions_are_refused_and_kept()
    {
        var page = WithMixed();
        var editor = new VisuEditor(page, Texts());
        var error = Assert.Throws<ToolException>(() => editor.SetAction("lmpMid", null));
        Assert.Contains("execute ST code", error.Message);
        Assert.Contains("Nothing was changed", error.Message);
        Assert.Throws<ToolException>(() => editor.SetAction("lmpMid", new NewVisuAction("OnMouseClick", "ChangeShownVisualization", "VIS_C", null)));
        Assert.Equal(page.TrimStart('\uFEFF'), editor.Result().TrimStart('\uFEFF'));
    }

    [Theory]
    [InlineData("OnMouseDown", "ChangeShownVisualization", "VIS_C", null, "only OnMouseClick")]
    [InlineData("OnMouseClick", "ExecuteST", "VIS_C", null, "only ChangeShownVisualization")]
    [InlineData("OnMouseClick", "ChangeShownVisualization", "VIS_C", "GVL_Nav.sNavTarget", "either")]
    [InlineData("OnMouseClick", "ChangeShownVisualization", null, " ", "either")]
    [InlineData("OnMouseClick", "ChangeShownVisualization", "VIS C", null, "")]
    public void Wrong_actions_are_refused(string @event, string type, string? target, string? expression, string message)
    {
        var editor = new VisuEditor(Base, Texts());
        Assert.Contains(message, Assert.Throws<ToolException>(() => editor.SetAction("btnLast", new NewVisuAction(@event, type, target, expression))).Message);
    }

    [Fact]
    public void Fixed_targets_follow_a_renamed_visualization()
    {
        var editor = new VisuEditor(WithMixed(), Texts());
        Assert.Equal(1, editor.Retarget("vis_b", "VIS_Pumps"));
        var after = VisuDocument.Parse(editor.Result());
        Assert.Equal("VIS_Pumps", after.Elements.Single(e => e.Name == "btnFirst").Actions[0].Target);
        Assert.Equal("VIS_B", after.Elements.Single(e => e.Name == "lmpMid").Actions[0].Target); // mixed: kept
    }

    [Fact]
    public void Targets_and_expressions_are_places()
    {
        var targets = VisuDocument.Parse(WithMixed()).Find("VIS_B");
        Assert.Equal(2, targets.Count);
        var target = targets.Single(h => h.Element.Contains("btnFirst", StringComparison.Ordinal));
        Assert.True(target.IsTarget);
        Assert.Equal(VisuHit.TargetBlocked, target.Blocked);
        Assert.Equal("Action OnMouseClick: change shown visualization, target", target.Place);
        Assert.Equal("the element has other input actions", targets.Single(h => h.Element.Contains("lmpMid", StringComparison.Ordinal)).Blocked);

        var nav = VisuDocument.Parse(WithMixed()).Find("GVL_Nav");
        Assert.Null(nav.Single(h => h.Place == "Action OnMouseClick: change shown visualization, expression").Blocked);
        Assert.Contains(nav, h => h.Place == "input action such as OnMouseClick" && h.Blocked is not null);
        Assert.Contains(VisuDocument.Parse(Hand).Expressions(), e => e.Text == "GVL_Nav.sNavTarget" && e.Ignored is null);
    }

    [Fact]
    public void Rename_writes_the_expression_of_a_change_of_page()
    {
        var editor = new VisuEditor(Hand, Texts());
        Assert.True(editor.Rename("GVL_Nav", "GVL_Go") >= 1);
        var after = editor.Result();
        Assert.Equal("GVL_Go.sNavTarget", Element(after, "recHome").Actions[0].Expression);
        Assert.DoesNotMatch(new Regex("AssignExpr\">\"GVL_Nav"), after);
    }
}
