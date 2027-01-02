using System.Xml.Linq;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class AutorouterTests
{
    // Two resistors side by side on a 40 x 20 mm board; A joins the inner pads, B the outer ones (so B must go round A).
    private static Board Read(string plain = "")
    {
        var text = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <eagle version="9.4.2"><drawing>
            <layers>
            <layer number="1" name="Top" color="4" fill="1" visible="yes" active="yes"/>
            <layer number="16" name="Bottom" color="1" fill="1" visible="yes" active="yes"/>
            <layer number="20" name="Dimension" color="24" fill="1" visible="yes" active="yes"/>
            <layer number="41" name="tRestrict" color="4" fill="10" visible="yes" active="yes"/>
            </layers>
            <board>
            <plain>
            <wire x1="0" y1="0" x2="40" y2="0" width="0" layer="20"/>
            <wire x1="40" y1="0" x2="40" y2="20" width="0" layer="20"/>
            <wire x1="40" y1="20" x2="0" y2="20" width="0" layer="20"/>
            <wire x1="0" y1="20" x2="0" y2="0" width="0" layer="20"/>
            {plain}
            </plain>
            <libraries><library name="rcl"><packages><package name="R0603">
            <smd name="1" x="-0.8" y="0" dx="0.8" dy="0.8" layer="1"/>
            <smd name="2" x="0.8" y="0" dx="0.8" dy="0.8" layer="1"/>
            </package></packages></library></libraries>
            <elements>
            <element name="R1" library="rcl" package="R0603" value="10k" x="10" y="10"/>
            <element name="R2" library="rcl" package="R0603" value="1k" x="30" y="10"/>
            </elements>
            <signals>
            <signal name="A"><contactref element="R1" pad="2"/><contactref element="R2" pad="1"/></signal>
            <signal name="B"><contactref element="R1" pad="1"/><contactref element="R2" pad="2"/></signal>
            </signals>
            </board></drawing></eagle>
            """;
        return EagleBoardReader.Read(XDocument.Parse(text), "t");
    }

    private static readonly string[] Broken = ["Clearance", "Overlap", "Dimension", "Drill distance", "Restrict", "Width"];

    [Fact]
    public void Every_connection_is_routed_within_the_design_rules()
    {
        var board = Read();
        Assert.Equal(2, Ratsnest.Build(board).Count);

        var result = Autorouter.Route(board, new AutorouteOptions { TimeLimit = TimeSpan.FromSeconds(30) });

        Assert.Equal(2, result.Connections);
        Assert.Equal(2, result.Routed);
        Assert.Empty(Ratsnest.Build(board));
        Assert.DoesNotContain(Drc.Check(board), i => Broken.Contains(i.Kind));
        // Both fit on the top: no via is needed.
        Assert.Equal(0, result.Vias);
        Assert.All(board.Signals.SelectMany(s => s.Wires), w => Assert.Equal(1, w.Layer));
    }

    [Fact]
    public void A_restricted_strip_on_top_sends_the_tracks_under_it_through_vias()
    {
        var board = Read("""<rectangle x1="19" y1="0" x2="21" y2="20" layer="41"/>""");

        var result = Autorouter.Route(board, new AutorouteOptions { TimeLimit = TimeSpan.FromSeconds(30) });

        Assert.Equal(1.0, result.Completion);
        Assert.Empty(Ratsnest.Build(board));
        Assert.DoesNotContain(Drc.Check(board), i => Broken.Contains(i.Kind));
        Assert.True(result.Vias >= 4, $"{result.Vias} vias");
        Assert.Contains(board.Signals.SelectMany(s => s.Wires), w => w.Layer == 16);
    }

    [Fact]
    public void Only_the_signals_named_are_routed_and_nothing_changes_before_the_plan_is_applied()
    {
        var board = Read();
        var plan = Autorouter.Plan(board, new AutorouteOptions { Signals = ["B"], TimeLimit = TimeSpan.FromSeconds(30) });

        Assert.All(board.Signals, s => Assert.Empty(s.Wires));
        plan.Apply();
        Assert.Empty(board.Signals.Single(s => s.Name == "A").Wires);
        Assert.NotEmpty(board.Signals.Single(s => s.Name == "B").Wires);
        Assert.Equal(["A"], Ratsnest.Build(board).Select(a => a.Signal));
    }

    [Fact]
    public void Auto_on_the_command_line_goes_to_the_board_window()
    {
        var editor = new BoardEditor(Read(), 0.1);
        var asked = new List<string>();
        editor.WindowCommand += asked.Add;
        editor.Execute("AUTO");
        editor.Execute("AUTO A B");
        Assert.Equal(["AUTO ", "AUTO A B"], asked);
    }
}
