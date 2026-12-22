using TwinCatMcp.Plc;

namespace TwinCatMcp.Tests;

/// <summary>Bodies of graphical objects searched as text in their saved files (SPEC_0_6 5.2). Invented examples.</summary>
public sealed class GraphicalBodiesTests
{
    private const string Ld = """
        <?xml version="1.0" encoding="utf-8"?>
        <TcPlcObject Version="1.1.0.1">
          <POU Name="PRG_Ld" Id="{00000000-0000-0000-0000-000000000001}" SpecialFunc="None">
            <Declaration><![CDATA[PROGRAM PRG_Ld
        VAR
            bOut : BOOL; // GVL_Old in a comment of the declaration
        END_VAR
        ]]></Declaration>
            <Implementation>
              <NWL>
                <XmlArchive>
                  <Data>
                    <o xml:space="preserve" t="NWLImplementationObject">
                      <v n="DefaultViewMode">"Ld"</v>
                      <v n="Title">"Uses GVL_Old"</v>
                      <v n="Operand">"GVL_Old.bStart"</v>
                      <v n="Operand">"bOut"</v>
                      <v n="Operand">"GVL_Older.bStop"</v>
                    </o>
                  </Data>
                </XmlArchive>
              </NWL>
            </Implementation>
          </POU>
        </TcPlcObject>
        """;

    private const string Sfc = """
        <?xml version="1.0" encoding="utf-8"?>
        <TcPlcObject Version="1.1.0.1">
          <POU Name="PRG_Seq" Id="{00000000-0000-0000-0000-000000000002}" SpecialFunc="None">
            <Declaration><![CDATA[PROGRAM PRG_Seq
        ]]></Declaration>
            <Implementation>
              <SFC>
                <XmlArchive>
                  <Data>
                    <o xml:space="preserve" t="SFCImplementationObject">
                      <v n="Name">"Step_Fill"</v>
                      <v n="Condition">"nLevel &gt; GVL_Old.nMax"</v>
                    </o>
                  </Data>
                </XmlArchive>
              </SFC>
            </Implementation>
          </POU>
        </TcPlcObject>
        """;

    private const string FbdMethod = """
        <?xml version="1.0" encoding="utf-8"?>
        <TcPlcObject Version="1.1.0.1">
          <POU Name="FB_Pump" Id="{00000000-0000-0000-0000-000000000003}" SpecialFunc="None">
            <Declaration><![CDATA[FUNCTION_BLOCK FB_Pump
        ]]></Declaration>
            <Implementation>
              <ST><![CDATA[M_Run();]]></ST>
            </Implementation>
            <Method Name="M_Run" Id="{00000000-0000-0000-0000-000000000004}">
              <Declaration><![CDATA[METHOD M_Run
        ]]></Declaration>
              <Implementation>
                <NWL>
                  <XmlArchive>
                    <Data>
                      <o xml:space="preserve" t="NWLImplementationObject">
                        <v n="DefaultViewMode">"Fbd"</v>
                        <v n="Operand">"GVL_Old.GVL_New.x"</v>
                        <v n="Operand">"GVL_New.GVL_New.nMax"</v>
                      </o>
                    </Data>
                  </XmlArchive>
                </NWL>
              </Implementation>
            </Method>
          </POU>
        </TcPlcObject>
        """;

    private static int Count(string xml, string path, string name) =>
        GraphicalBodies.Texts(xml, path)!.Sum(t => StLexer.Find(t, name).Count());

    [Fact]
    public void Ld_body_is_searched_as_whole_words_including_titles()
    {
        Assert.Equal(2, Count(Ld, "Plc1/POUs/PRG_Ld", "gvl_old")); // title and operand; not GVL_Older, not the declaration
        Assert.Equal(1, Count(Ld, "Plc1/POUs/PRG_Ld", "bOut"));
        Assert.Equal(0, Count(Ld, "Plc1/POUs/PRG_Ld", "GVL_New"));
    }

    [Fact]
    public void Sfc_body_is_searched_with_escapes_decoded()
    {
        Assert.Equal(1, Count(Sfc, "Plc1/PRG_Seq", "GVL_Old"));
        Assert.Equal(1, Count(Sfc, "Plc1/PRG_Seq", "nLevel"));
        Assert.Equal(0, Count(Sfc, "Plc1/PRG_Seq", "nMin"));
    }

    [Fact]
    public void Body_of_a_member_is_found_in_the_file_of_its_object()
    {
        Assert.Equal(1, Count(FbdMethod, "Plc1/POUs/FB_Pump/M_Run", "GVL_Old"));
        Assert.Equal(1, GraphicalBodies.Texts(FbdMethod, "Plc1/POUs/FB_Pump/M_Run")!.Sum(t => RenameLeftovers.Doubled(t, "GVL_New").Count));
        Assert.Null(GraphicalBodies.Texts(FbdMethod, "Plc1/POUs/FB_Pump/M_Stop"));
        Assert.Null(GraphicalBodies.Texts(FbdMethod, "Plc1/POUs/FB_Other"));
    }
}
