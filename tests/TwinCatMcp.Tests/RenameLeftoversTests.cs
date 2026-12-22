using TwinCatMcp.Plc;

namespace TwinCatMcp.Tests;

/// <summary>Only bounds of arrays and subrange types are corrected after rename_object: the places XAE leaves (PROBES, pilot H4).</summary>
public sealed class RenameLeftoversTests
{
    private const string Declaration = """
        PROGRAM MAIN
        VAR
        	aB : ARRAY[1..GVL_A.nMax] OF BOOL;
        	aX : ARRAY[0..(GVL_A.nMax - 1), (GVL_A.nMax - 9)..20] OF BOOL;
        	nR : INT(0..GVL_A.nMax);
        	nR1 : UINT (1 .. GVL_A.nMax) := GVL_A.nMax;
        	nE : DINT(E_Mode.Idle..E_Mode.Stop);
        	sT : STRING(GVL_A.nLen);
        	nI : INT := GVL_A.nMax;
        	n : INT(0..10); // INT(0..GVL_A.nMax) in a comment
        	fb : FB_X(GVL_A.nMax);
        	r : REAL(GVL_A);
        END_VAR
        """;

    [Fact]
    public void Bounds_of_subranges_are_found()
    {
        Assert.Equal([3, 4, 4, 5, 6], RenameLeftovers.InBounds(Declaration, "gvl_a").Select(w => w.Line));
        Assert.Equal([7, 7], RenameLeftovers.InBounds(Declaration, "E_Mode").Select(w => w.Line));
    }

    [Fact]
    public void Only_those_bounds_are_corrected()
    {
        var after = RenameLeftovers.FixBounds(Declaration, "GVL_A", "GVL_B");
        Assert.Contains("nR : INT(0..GVL_B.nMax);", after);
        Assert.Contains("nR1 : UINT (1 .. GVL_B.nMax) := GVL_A.nMax;", after); // the initial value is left to XAE
        Assert.Contains("aB : ARRAY[1..GVL_B.nMax] OF BOOL;", after); // XAE renames it itself; correcting it too is harmless
        Assert.Contains("aX : ARRAY[0..(GVL_B.nMax - 1), (GVL_B.nMax - 9)..20] OF BOOL;", after);
        Assert.Contains("sT : STRING(GVL_A.nLen);", after);
        Assert.Contains("// INT(0..GVL_A.nMax) in a comment", after);
        Assert.Contains("fb : FB_X(GVL_A.nMax);", after);
        Assert.Equal(Declaration.Length, after.Length);
    }

    [Fact]
    public void Arrays_are_told_apart_from_other_brackets()
    {
        const string text = "VAR\n\tmyARRAY : INT;\n\tx : INT := aData[GVL_A.n];\n\ty : ARRAY [0..GVL_A.n] OF myArray;\nEND_VAR\n";
        Assert.Equal([4], RenameLeftovers.InBounds(text, "GVL_A").Select(w => w.Line));
    }

    [Fact]
    public void A_name_without_a_member_is_not_a_bound_to_correct()
    {
        const string text = "VAR\n\tn : INT(0..nMax);\n\tm : INT(0..nMax.x);\nEND_VAR\n";
        Assert.Equal([3], RenameLeftovers.InBounds(text, "nMax").Select(w => w.Line));
    }

    /// <summary>
    /// The states that probe H9-1 found after XAE renamed GVL_A to GVL_AB: simple bounds and STRING lengths renamed, expression bounds
    /// and subranges left, and on some projects the doubled name made by XAE.
    /// </summary>
    private const string AfterXae = """
        TYPE ST_Rec :
        STRUCT
        	aRenamed : ARRAY[1..GVL_AB.nMax] OF INT;
        	aExpr : ARRAY[0..GVL_A.nMax - 1] OF INT;
        	sRenamed : STRING(GVL_AB.nLen);
        	nSub : INT(0..GVL_A.nMax);
        	aDoubled : ARRAY[1..GVL_AB.GVL_AB.nMax] OF INT;
        	sDoubled : STRING(GVL_AB . GVL_AB.nLen);
        	nBoth : UINT(1..GVL_AB.GVL_AB.nMax); // GVL_AB.GVL_AB.nMax in a comment stays
        	sText : STRING := 'GVL_AB.GVL_AB.x';
        	nOther : INT := ST_X.GVL_AB.GVL_AB.n;
        END_STRUCT
        END_TYPE
        """;

    [Fact]
    public void Doubled_names_are_found_outside_comments_strings_and_members()
    {
        Assert.Equal([7, 8, 9], RenameLeftovers.Doubled(AfterXae, "gvl_ab").Select(w => w.Line));
        Assert.Empty(RenameLeftovers.Doubled("x := GVL_AB.GVL_AB;", "GVL_AB")); // a member of the list, not doubled
    }

    [Fact]
    public void Bounds_and_doubled_names_are_corrected_and_nothing_else()
    {
        var after = RenameLeftovers.FixDoubled(RenameLeftovers.FixBounds(AfterXae, "GVL_A", "GVL_AB"), "GVL_AB");
        Assert.Contains("aRenamed : ARRAY[1..GVL_AB.nMax] OF INT;", after);
        Assert.Contains("aExpr : ARRAY[0..GVL_AB.nMax - 1] OF INT;", after);
        Assert.Contains("sRenamed : STRING(GVL_AB.nLen);", after);
        Assert.Contains("nSub : INT(0..GVL_AB.nMax);", after); // pilot H4: still corrected
        Assert.Contains("aDoubled : ARRAY[1..GVL_AB.nMax] OF INT;", after);
        Assert.Contains("sDoubled : STRING(GVL_AB.nLen);", after);
        Assert.Contains("nBoth : UINT(1..GVL_AB.nMax); // GVL_AB.GVL_AB.nMax in a comment stays", after);
        Assert.Contains("sText : STRING := 'GVL_AB.GVL_AB.x';", after);
        Assert.Contains("nOther : INT := ST_X.GVL_AB.GVL_AB.n;", after);
        Assert.Empty(RenameLeftovers.InBounds(after, "GVL_A"));
        Assert.Empty(RenameLeftovers.Doubled(after, "GVL_AB"));
        Assert.Equal(after, RenameLeftovers.FixDoubled(after, "GVL_AB"));
    }

    [Fact]
    public void Doubled_names_in_an_implementation_are_corrected()
    {
        Assert.Equal("n := GVL_AB.nMax + GVL_AB.nLen;\n", RenameLeftovers.FixDoubled("n := GVL_AB.GVL_AB.nMax + GVL_AB.GVL_AB.GVL_AB.nLen;\n", "GVL_AB"));
    }

    [Fact]
    public void A_member_of_the_new_name_makes_the_doubled_form_valid()
    {
        Assert.False(RenameLeftovers.HasMember("VAR_GLOBAL CONSTANT\n\tnMax : INT := 5;\nEND_VAR\n", [], "GVL_AB"));
        Assert.True(RenameLeftovers.HasMember("VAR_GLOBAL\n\tGVL_AB : ST_Rec;\nEND_VAR\n", [], "GVL_AB"));
        Assert.False(RenameLeftovers.HasMember("TYPE ST_AB :\nSTRUCT\n\tn : INT;\nEND_STRUCT\nEND_TYPE\n", [], "ST_AB"));
        Assert.False(RenameLeftovers.HasMember("FUNCTION_BLOCK FB_AB // FB_AB in a comment\nVAR\nEND_VAR\n", ["M_Run"], "FB_AB"));
        Assert.True(RenameLeftovers.HasMember("FUNCTION_BLOCK FB_AB\nVAR\nEND_VAR\n", ["fb_ab"], "FB_AB"));
    }
}
