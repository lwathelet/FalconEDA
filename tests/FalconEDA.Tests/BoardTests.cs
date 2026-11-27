using System.Xml.Linq;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class BoardTests
{
    private const string Text = """
        <?xml version="1.0" encoding="utf-8"?>
        <!DOCTYPE eagle SYSTEM "eagle.dtd">
        <eagle version="9.4.2">
        <drawing>
        <layers>
        <layer number="1" name="Top" color="4" fill="1" visible="yes" active="yes"/>
        <layer number="16" name="Bottom" color="1" fill="1" visible="yes" active="yes"/>
        <layer number="20" name="Dimension" color="24" fill="1" visible="yes" active="yes"/>
        </layers>
        <board>
        <plain>
        <wire x1="0" y1="0" x2="50" y2="0" width="0" layer="20"/>
        </plain>
        <libraries>
        <library name="rcl">
        <packages>
        <package name="R0603">
        <smd name="1" x="-0.8" y="0" dx="0.8" dy="0.8" layer="1"/>
        <smd name="2" x="0.8" y="0" dx="0.8" dy="0.8" layer="1"/>
        </package>
        </packages>
        </library>
        </libraries>
        <elements>
        <element name="R1" library="rcl" package="R0603" value="10k" x="10" y="10"/>
        <element name="R2" library="rcl" package="R0603" value="1k" x="30" y="10" rot="MR0"/>
        </elements>
        <signals>
        <signal name="A">
        <contactref element="R1" pad="2"/>
        <contactref element="R2" pad="1"/>
        </signal>
        <signal name="B">
        <contactref element="R1" pad="1"/>
        <contactref element="R2" pad="2"/>
        <wire x1="9.2" y1="10" x2="9.2" y2="20" width="0.2" layer="1"/>
        <wire x1="9.2" y1="20" x2="29.2" y2="20" width="0.2" layer="1"/>
        <via x="29.2" y="20" extent="1-16" drill="0.3"/>
        <wire x1="29.2" y1="20" x2="29.2" y2="10" width="0.2" layer="16"/>
        </signal>
        </signals>
        </board>
        </drawing>
        </eagle>
        """;

    private static Board Read() => EagleBoardReader.Read(XDocument.Parse(Text), "test");

    [Fact]
    public void A_board_is_read_with_bottom_parts_on_the_bottom_layers()
    {
        var board = Read();
        Assert.Equal(2, board.Elements.Count);
        Assert.True(board.Elements["R2"].IsBottom);
        // R2 is mirrored: its pad 2 (at +0.8 in the package) is at x 29.2, on the bottom copper.
        var pad = board.PadPositions().Single(p => p.Element == "R2" && p.Pad == "2");
        Assert.Equal((29.2, 16), (Math.Round(pad.At.X, 6), pad.Layer));
        Assert.Contains(BoardView.Build(board).Polygons, p => p.Layer == 16);
    }

    [Fact]
    public void The_ratsnest_joins_what_is_routed_and_shows_what_is_not()
    {
        var airwires = Ratsnest.Build(Read());
        // Signal B is routed over the via; A is not.
        var airwire = Assert.Single(airwires);
        Assert.Equal("A", airwire.Signal);
        Assert.Equal(20, airwire.From.DistanceTo(airwire.To), 3);
    }

    [Fact]
    public void Example_boards_are_read_and_saved_byte_for_byte()
    {
        var folder = @"C:\EAGLE 9.4.2\examples";
        if (!Directory.Exists(folder))
            return;
        foreach (var file in Directory.GetFiles(folder, "*.brd", SearchOption.AllDirectories).Take(6))
        {
            var document = BoardDocument.Load(file);
            Assert.NotEmpty(document.Board.Elements);
            var copy = Path.GetTempFileName();
            try
            {
                document.Save(copy);
                Assert.True(File.ReadAllBytes(file).AsSpan().SequenceEqual(File.ReadAllBytes(copy)), file);
            }
            finally
            {
                File.Delete(copy);
            }
        }
    }
}
