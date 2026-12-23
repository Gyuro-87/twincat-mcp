using TwinCatMcp.Plc;

namespace TwinCatMcp.Tests;

/// <summary>The variable check of SPEC_0_6 3.2: missing only when it is certain.</summary>
public sealed class VariableCheckTests
{
    private static PlcSymbol Symbol(string name, int kind, string text, params PlcSymbol[] members) => new(name, kind, () => text, () => members);

    private static readonly VariableCheck Check = new(
    [
        Symbol("GVL_Main", PlcKinds.Gvl, """
            {attribute 'qualified_only'}
            // bComment : BOOL;
            VAR_GLOBAL CONSTANT
                cMax : INT := 5; (* nested (* comment *) bAlso : BOOL; *)
            END_VAR
            VAR_GLOBAL PERSISTENT
                bStart, bStop AT %I* : BOOL;
                nSpeed : INT := LIMIT(0, 5, 10);
                fbMotor : FB_Motor(nId := 3, sName := 'a;b') := (nSet := 4);
                aAxis : ARRAY[0..3, 1..GVL_Main.cMax] OF ST_Axis := [4(0)];
                aList : ARRAY[0..1] OF ARRAY[0..1] OF FB_Motor[(nId := 1), (nId := 2)];
                pMotor : POINTER TO FB_Motor;
                rMotor : REFERENCE TO FB_Motor;
                stAlias : T_Axis;
                fbTimer : TON;
                fbLib : Tc2_Standard.TON;
                fbChild : FB_Child;
                fbForeign : FB_Foreign;
                fbBroken : FB_Broken;
                fbSwitch : FB_Switch;
                iMotor : I_Motor;
                eMode : E_Mode;
                sText : STRING(80) := 'x';
                tRun : TIME := T#1S500MS;
                wBits : WORD := 16#FF;
                eInline : (a, b);
            END_VAR
            """),
        Symbol("GVL_Open", PlcKinds.Gvl, "VAR_GLOBAL\n\tbGlobal : BOOL;\n\tstOpen : ST_Axis;\nEND_VAR"),
        Symbol("GVL_If", PlcKinds.Gvl, "{attribute 'qualified_only'}\nVAR_GLOBAL\n{IF defined (X)}\n\tbOnly : BOOL;\n{END_IF}\nEND_VAR"),
        new PlcSymbol("GVL_Out", PlcKinds.Gvl, () => "VAR_GLOBAL\n\tbOut : BOOL;\nEND_VAR", () => [], Excluded: true),
        Symbol("MAIN", PlcKinds.Program, "PROGRAM MAIN\nVAR\n\tnCount : INT;\nEND_VAR\nVAR_TEMP\n\tnTemp : INT;\nEND_VAR", Symbol("Act", PlcKinds.Action, "")),
        Symbol("FB_Motor", PlcKinds.FunctionBlock, "{attribute 'reflection'}\nFUNCTION_BLOCK PUBLIC FB_Motor IMPLEMENTS I_Motor, Lib.I_Any\nVAR_INPUT\n\tbEnable : BOOL;\nEND_VAR\nVAR_OUTPUT\n\tstAxis : ST_Axis;\nEND_VAR\nVAR\n\tnInner : INT;\nEND_VAR",
            Symbol("Level", PlcKinds.Property, "{attribute 'x'}\nPROPERTY PUBLIC Level : INT"),
            Symbol("Axis", PlcKinds.Property, "PROPERTY Axis : REFERENCE TO ST_Axis"),
            Symbol("Secret", PlcKinds.Property, "PROPERTY PRIVATE Secret : ST_Axis"),
            Symbol("Reset", PlcKinds.Method, "METHOD Reset : BOOL")),
        Symbol("FB_Child", PlcKinds.FunctionBlock, "FUNCTION_BLOCK FB_Child EXTENDS FB_Motor IMPLEMENTS I_Motor\nVAR\n\tbOwn : BOOL;\nEND_VAR"),
        Symbol("FB_Foreign", PlcKinds.FunctionBlock, "FUNCTION_BLOCK FB_Foreign EXTENDS Tc2_X.FB_Base\nVAR\n\tbOwn : BOOL;\nEND_VAR"),
        Symbol("FB_Broken", PlcKinds.FunctionBlock, "FUNCTION_BLOCK FB_Broken\nVAR\n\tbOk : BOOL;\n\t??? ;\n\tbAlso : BOOL;\nEND_VAR"),
        Symbol("FB_Switch", PlcKinds.FunctionBlock, "FUNCTION_BLOCK FB_Switch\nVAR\nEND_VAR"),
        Symbol("I_Motor", PlcKinds.Interface, "INTERFACE I_Motor EXTENDS I_Base", Symbol("State", PlcKinds.InterfaceProperty, "PROPERTY State : E_Mode")),
        Symbol("I_Base", PlcKinds.Interface, "INTERFACE I_Base", Symbol("Id", PlcKinds.InterfaceProperty, "PROPERTY Id : UDINT")),
        Symbol("ST_Axis", PlcKinds.Struct, "TYPE ST_Axis EXTENDS ST_Base :\nSTRUCT\n\tbReady : BOOL;\n\taPos : ARRAY[0..2] OF LREAL;\nEND_STRUCT\nEND_TYPE"),
        Symbol("ST_Base", PlcKinds.Struct, "TYPE ST_Base :\nSTRUCT\n\tnBase : INT;\nEND_STRUCT\nEND_TYPE"),
        Symbol("T_Axis", PlcKinds.Alias, "TYPE T_Axis : ST_Axis; END_TYPE"),
        Symbol("E_Mode", PlcKinds.Enum, "{attribute 'qualified_only'}\n{attribute 'strict'}\nTYPE E_Mode :\n(\n\teOff := 0,\n\teAuto := SHL(1, 2)\n) UINT := eOff;\nEND_TYPE"),
        Symbol("E_Old", PlcKinds.Enum, "TYPE E_Old : (eOld1, eOld2); END_TYPE"),
        Symbol("F_Scale", PlcKinds.Function, "FUNCTION F_Scale : REAL"),
    ]);

    private const string Local = "VAR_IN_OUT\n\tfbPart : FB_Motor;\n\tGVL_Open : ST_Axis;\nEND_VAR";

    [Theory]
    [InlineData("GVL_Main.bStart")]
    [InlineData("gvl_main.BSTOP AND NOT (GVL_Main.nSpeed > 5)")]
    [InlineData("GVL_Main.cMax * 2 + 16#FF - 1.5")]
    [InlineData("GVL_Main.fbMotor.bEnable")]
    [InlineData("GVL_Main.fbMotor.stAxis.bReady")]
    [InlineData("GVL_Main.fbMotor.stAxis.nBase")]
    [InlineData("GVL_Main.fbMotor.Level")]
    [InlineData("GVL_Main.fbMotor.Axis.aPos[2]")]
    [InlineData("GVL_Main.aAxis[1, 2].bReady")]
    [InlineData("GVL_Main.aAxis[GVL_Main.nSpeed, (1 + 1)].nBase")]
    [InlineData("GVL_Main.aList[0][1].nInner")]
    [InlineData("GVL_Main.rMotor.bEnable")]
    [InlineData("GVL_Main.stAlias.bReady")]
    [InlineData("GVL_Main.fbChild.bEnable")]
    [InlineData("GVL_Main.iMotor.Id")]
    [InlineData("GVL_Main.iMotor.State = E_Mode.eAuto")]
    [InlineData("GVL_Main.pMotor")]
    [InlineData("GVL_Main.tRun > T#1S500MS")]
    [InlineData("GVL_Main.sText = 'GVL_Main.nothing'")]
    [InlineData("GVL_Main.fbForeign.bOwn")]
    [InlineData("GVL_Main.fbBroken.bOk")]
    [InlineData("MAIN.nCount")]
    [InlineData("bGlobal OR stOpen.bReady")]
    [InlineData("eOld1")]
    [InlineData("fbPart.Level")]
    [InlineData("GVL_Open.bReady")] // the parameter hides the variable list
    [InlineData("TRUE")]
    [InlineData("")]
    public void Found(string expression) => Assert.Equal(VariableState.Found, Check.Check(expression, Local).State);

    [Theory]
    [InlineData("GVL_Main.sText", "STRING(80)")]
    [InlineData("GVL_Main.nSpeed", "INT")]
    [InlineData("GVL_Main.fbMotor.stAxis.aPos[2]", "LREAL")]
    [InlineData("GVL_Main.sText = 'x'", null)]
    [InlineData("GVL_Main.aAxis[GVL_Main.nSpeed, 1].bReady", null)]
    public void The_type_of_a_single_variable_is_given(string expression, string? type) => Assert.Equal(type, Check.Check(expression, Local).Type);

    [Theory]
    [InlineData("GVL_Main.bStrat", "GVL_Main has no bStrat; similar: bStart")]
    [InlineData("GVL_Main.bStart AND GVL_Main.zzz", "GVL_Main has no zzz")]
    [InlineData("GVL_Main.bComment", "GVL_Main has no bComment")]
    [InlineData("GVL_Main.bAlso", "GVL_Main has no bAlso")]
    [InlineData("GVL_Main.fbMotor.bEnabel", "GVL_Main.fbMotor has no bEnabel; similar: bEnable")]
    [InlineData("GVL_Main.fbMotor.stAxis.bRedy", "similar: bReady")]
    [InlineData("GVL_Main.fbMotor.Axis.x", "GVL_Main.fbMotor.Axis has no x")]
    [InlineData("GVL_Main.aAxis[1, 2].bBase", "GVL_Main.aAxis[] has no bBase")]
    [InlineData("GVL_Main.aAxis[GVL_Main.nSped, 2].bReady", "similar: nSpeed")]
    [InlineData("GVL_Main.stAlias.q", "has no q")]
    [InlineData("GVL_Main.fbChild.Levl", "similar: Level")]
    [InlineData("GVL_Main.iMotor.Idd", "similar: Id")]
    [InlineData("E_Mode.eAtuo", "E_Mode has no eAtuo")]
    [InlineData("MAIN.nCuont", "MAIN has no nCuont; similar: nCount")]
    [InlineData("fbPart.Reste", "fbPart has no Reste")]
    [InlineData("F_Scale(GVL_Main.bStrat)", "GVL_Main has no bStrat")]
    [InlineData("stOpen.zz", "stOpen has no zz")]
    public void Missing(string expression, string reason)
    {
        var result = Check.Check(expression, Local);
        Assert.Equal(VariableState.Missing, result.State);
        Assert.Contains(reason, result.Reason);
    }

    [Theory]
    [InlineData("GVL_Mian.bStart", "similar: GVL_Main")]
    [InlineData("bStart", "similar: GVL_Main.bStart")]
    [InlineData("eAuto", "similar: E_Mode.eAuto")]
    [InlineData("CurrentVisu", "can come from a library")]
    [InlineData("GVL_Main.fbTimer.Q", "TON")]
    [InlineData("GVL_Main.fbLib.Q", "Tc2_Standard")]
    [InlineData("GVL_Main.pMotor^.bNothing", "pointer")]
    [InlineData("GVL_Main.pMotor.bNothing", "POINTER")]
    [InlineData("GVL_Main.fbForeign.bBase", "Tc2_X.FB_Base")]
    [InlineData("GVL_Main.fbBroken.bNothing", "not fully understood")]
    [InlineData("GVL_Main.fbMotor.Reset()", "method")]
    [InlineData("GVL_Main.fbMotor.Secret", "property")]
    [InlineData("GVL_Main.fbMotor.__vftable", "__vftable")]
    [InlineData("GVL_Main.wBits.3", "WORD")]
    [InlineData("GVL_Main.eInline.a", "type")]
    [InlineData("GVL_Main.aAxis[1].bReady", "type ARRAY")]
    [InlineData("GVL_If.bOther", "compiler directives")]
    [InlineData("GVL_If.bOnly", "compiler directives")]
    [InlineData("GVL_Out.bOut", "excluded from the build")]
    [InlineData("MAIN.nTemp", "from outside")]
    [InlineData("MAIN.Act", "action")]
    [InlineData("MAIN", "not a variable")]
    [InlineData("F_Scale(1)", "call")]
    [InlineData("INT_TO_REAL(GVL_Main.nSpeed)", "call")]
    [InlineData("MAX(1, 2)", "call")]
    [InlineData("F_Scale(nValue := 1)", "argument")]
    [InlineData("%IX0.0", "not understood")]
    [InlineData(".bGlobal", "not understood")]
    [InlineData("THIS^.x", "not understood")]
    [InlineData("E_Mode#eAuto", "not understood")]
    [InlineData("GVL_Main.bStart := TRUE", "not understood")]
    [InlineData("<variable>", "library")]
    public void NotChecked(string expression, string reason)
    {
        var result = Check.Check(expression, Local);
        Assert.Equal(VariableState.NotChecked, result.State);
        Assert.Contains(reason, result.Reason);
    }

    [Fact]
    public void Aliases_of_a_type_name_are_followed()
    {
        var check = new VariableCheck(
        [
            Symbol("ST_Pos", PlcKinds.Struct, "TYPE ST_Pos :\nSTRUCT\n\tfX : LREAL;\nEND_STRUCT\nEND_TYPE"),
            Symbol("A_Pos", PlcKinds.Alias, "TYPE A_Pos : ST_Pos; END_TYPE"),
            Symbol("AA_Pos", PlcKinds.Alias, "TYPE AA_Pos : A_Pos; END_TYPE"),
            Symbol("A_Self", PlcKinds.Alias, "TYPE A_Self : A_Self; END_TYPE"),
        ]);
        Assert.Equal("ST_Pos", check.FollowAliases("A_Pos"));
        Assert.Equal("ST_Pos", check.FollowAliases("AA_Pos"));
        Assert.Equal("ST_Pos", check.FollowAliases("ST_Pos"));
        Assert.Equal("INT", check.FollowAliases("INT"));
        Assert.Equal("ST_Unknown", check.FollowAliases(" ST_Unknown "));
        Assert.Equal("A_Self", check.FollowAliases("A_Self")); // a loop ends after 20 steps
    }

    [Fact]
    public void Interface_that_is_not_understood_stops_the_check() =>
        Assert.Equal(VariableState.NotChecked, Check.Check("GVL_Main.bStrat", "VAR_IN_OUT\n\tGVL_Main ???").State);

    [Fact]
    public void Nothing_is_read_that_the_expression_does_not_need()
    {
        var check = new VariableCheck([Symbol("GVL", PlcKinds.Gvl, "VAR_GLOBAL\n\ta : BOOL;\nEND_VAR"), new PlcSymbol("FB", PlcKinds.FunctionBlock, () => throw new InvalidOperationException(), () => throw new InvalidOperationException())]);
        Assert.Equal(VariableState.Found, check.Check("GVL.a").State);
        Assert.Equal(VariableState.NotChecked, check.Check("nothing").State);
    }

    [Fact]
    public void Endless_aliases_and_bases_end()
    {
        var check = new VariableCheck(
        [
            Symbol("GVL", PlcKinds.Gvl, "VAR_GLOBAL\n\ta : T_A;\n\tb : FB_A;\nEND_VAR"),
            Symbol("T_A", PlcKinds.Alias, "TYPE T_A : T_A; END_TYPE"),
            Symbol("FB_A", PlcKinds.FunctionBlock, "FUNCTION_BLOCK FB_A EXTENDS FB_A\nVAR\nEND_VAR"),
        ]);
        Assert.Equal(VariableState.NotChecked, check.Check("GVL.a.x").State);
        Assert.Equal(VariableState.Missing, check.Check("GVL.b.x").State);
    }

    [Fact]
    public void Broken_texts_never_throw()
    {
        const string text = "FUNCTION_BLOCK A EXTENDS B.C, D IMPLEMENTS E\nVAR CONSTANT a, b AT %I* : ARRAY[0..1] OF INT := [1, 2]; c : (x, y); END_VAR {IF x} 'a$'b' (* (* *)";
        for (var i = 0; i <= text.Length; i++)
        {
            foreach (var part in new[] { text[..i], text[i..] })
            {
                var check = new VariableCheck([Symbol("G", PlcKinds.Gvl, part), Symbol("T", PlcKinds.Struct, part)]);
                check.Check("G.a[1].x");
                check.Check(part, part);
            }
        }
    }
}
