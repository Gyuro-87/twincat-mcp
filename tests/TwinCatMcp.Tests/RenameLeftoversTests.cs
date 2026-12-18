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
}
