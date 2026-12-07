using System.Text;
using System.Xml.Linq;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class BoardSyncTests
{
    // The schematic of BoardTests' board: R1 and R2, nets A (R1.2, R2.1) and B (R1.1, R2.2).
    private const string Schematic = """
        <?xml version="1.0" encoding="utf-8"?>
        <eagle version="9.4.2">
        <drawing>
        <layers>
        <layer number="91" name="Nets" color="2" fill="1" visible="yes" active="yes"/>
        <layer number="94" name="Symbols" color="4" fill="1" visible="yes" active="yes"/>
        </layers>
        <schematic>
        <libraries>
        <library name="rcl">
        <packages>
        <package name="R0603"><smd name="1" x="-0.8" y="0" dx="0.8" dy="0.8" layer="1"/><smd name="2" x="0.8" y="0" dx="0.8" dy="0.8" layer="1"/></package>
        <package name="R1206"><smd name="1" x="-1.6" y="0" dx="1.2" dy="1.6" layer="1"/><smd name="2" x="1.6" y="0" dx="1.2" dy="1.6" layer="1"/></package>
        </packages>
        <symbols>
        <symbol name="R">
        <wire x1="-2.54" y1="-1" x2="2.54" y2="-1" width="0.254" layer="94"/>
        <pin name="1" x="-5.08" y="0" visible="off" length="short" direction="pas"/>
        <pin name="2" x="5.08" y="0" visible="off" length="short" direction="pas" rot="R180"/>
        </symbol>
        </symbols>
        <devicesets>
        <deviceset name="R" prefix="R" uservalue="yes">
        <gates><gate name="G$1" symbol="R" x="0" y="0"/></gates>
        <devices>
        <device name="" package="R0603"><connects><connect gate="G$1" pin="1" pad="1"/><connect gate="G$1" pin="2" pad="2"/></connects><technologies><technology name=""/></technologies></device>
        <device name="1206" package="R1206"><connects><connect gate="G$1" pin="1" pad="1"/><connect gate="G$1" pin="2" pad="2"/></connects><technologies><technology name=""/></technologies></device>
        </devices>
        </deviceset>
        </devicesets>
        </library>
        </libraries>
        <parts>
        <part name="R1" library="rcl" deviceset="R" device="" value="10k"/>
        <part name="R2" library="rcl" deviceset="R" device="" value="1k"/>
        </parts>
        <sheets>
        <sheet>
        <instances>
        <instance part="R1" gate="G$1" x="10" y="10"/>
        <instance part="R2" gate="G$1" x="30" y="10"/>
        </instances>
        <nets>
        <net name="A" class="0"><segment><pinref part="R1" gate="G$1" pin="2"/><pinref part="R2" gate="G$1" pin="1"/></segment></net>
        <net name="B" class="0"><segment><pinref part="R1" gate="G$1" pin="1"/><pinref part="R2" gate="G$1" pin="2"/></segment></net>
        </nets>
        </sheet>
        </sheets>
        </schematic>
        </drawing>
        </eagle>
        """;

    private static string BoardText => (string)typeof(BoardTests)
        .GetField("Text", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;

    private static Schematic ReadSchematic(string text) => EagleSchematicReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(text)));
    private static Board ReadBoard() => EagleBoardReader.Read(XDocument.Parse(BoardText), "t");

    [Fact]
    public void A_board_made_from_its_schematic_has_no_differences()
    {
        Assert.Empty(BoardSync.Compare(ReadSchematic(Schematic), ReadBoard()));
        Assert.Empty(BoardSync.Forward(ReadSchematic(Schematic), ReadBoard()));
    }

    [Fact]
    public void A_part_renamed_in_the_schematic_keeps_its_place_and_tracks_on_the_board()
    {
        var schematic = ReadSchematic(Schematic.Replace("\"R1\"", "\"R7\""));
        var board = ReadBoard();
        var done = BoardSync.Forward(schematic, board);
        Assert.Contains("R1 renamed R7", done);
        Assert.False(board.Elements.ContainsKey("R1"));
        Assert.Equal(new Point(10, 10), board.Elements["R7"].Position);
        Assert.Contains(("R7", "1"), board.Signals.Single(s => s.Name == "B").Contacts);
        Assert.Equal(2, board.Signals.Single(s => s.Name == "B").Wires.Count(w => w.Layer == 1));
        Assert.Empty(BoardSync.Compare(schematic, board));
    }

    [Fact]
    public void Two_parts_swapping_names_swap_on_the_board()
    {
        var schematic = ReadSchematic(Schematic.Replace("\"R1\"", "\"TMP\"").Replace("\"R2\"", "\"R1\"").Replace("\"TMP\"", "\"R2\""));
        var board = ReadBoard();
        BoardSync.Forward(schematic, board);
        Assert.Equal(new Point(30, 10), board.Elements["R1"].Position);
        Assert.Equal(new Point(10, 10), board.Elements["R2"].Position);
        Assert.Empty(BoardSync.Compare(schematic, board));
    }

    [Fact]
    public void Values_packages_new_and_deleted_parts_and_renamed_nets_follow()
    {
        var text = Schematic
            .Replace("value=\"10k\"", "value=\"22k\"")
            .Replace("<part name=\"R2\" library=\"rcl\" deviceset=\"R\" device=\"\" value=\"1k\"/>",
                "<part name=\"R2\" library=\"rcl\" deviceset=\"R\" device=\"1206\" value=\"1k\"/>\n<part name=\"R3\" library=\"rcl\" deviceset=\"R\" device=\"\" value=\"4k7\"/>")
            .Replace("<instance part=\"R2\" gate=\"G$1\" x=\"30\" y=\"10\"/>", "<instance part=\"R2\" gate=\"G$1\" x=\"30\" y=\"10\"/>\n<instance part=\"R3\" gate=\"G$1\" x=\"50\" y=\"10\"/>")
            .Replace("<net name=\"A\" class=\"0\"><segment><pinref part=\"R1\" gate=\"G$1\" pin=\"2\"/><pinref part=\"R2\" gate=\"G$1\" pin=\"1\"/>",
                "<net name=\"VCC\" class=\"0\"><segment><pinref part=\"R1\" gate=\"G$1\" pin=\"2\"/><pinref part=\"R2\" gate=\"G$1\" pin=\"1\"/><pinref part=\"R3\" gate=\"G$1\" pin=\"1\"/>");
        var schematic = ReadSchematic(text);
        var board = ReadBoard();
        var differences = BoardSync.Compare(schematic, board);
        Assert.Contains(differences, d => d.Kind == "missing" && d.Name == "R3");
        Assert.Contains(differences, d => d.Kind == "value" && d.Name == "R1");
        Assert.Contains(differences, d => d.Kind == "package" && d.Name == "R2");

        var done = BoardSync.Forward(schematic, board);
        Assert.Contains("net A renamed VCC", done);
        Assert.Equal("22k", board.Elements["R1"].Value);
        Assert.Equal("R1206", board.Elements["R2"].Package);
        Assert.True(board.Elements["R3"].Position.X < 0);
        Assert.Contains(("R3", "1"), board.Signals.Single(s => s.Name == "VCC").Contacts);
        Assert.Empty(BoardSync.Compare(schematic, board));
        Assert.Contains(Ratsnest.Build(board), a => a.Signal == "VCC");
    }

    [Fact]
    public void A_part_deleted_in_the_schematic_leaves_the_board_and_its_tracks_stay()
    {
        var text = Schematic.Replace("<part name=\"R2\" library=\"rcl\" deviceset=\"R\" device=\"\" value=\"1k\"/>", "")
            .Replace("<instance part=\"R2\" gate=\"G$1\" x=\"30\" y=\"10\"/>", "")
            .Replace("<pinref part=\"R2\" gate=\"G$1\" pin=\"1\"/>", "").Replace("<pinref part=\"R2\" gate=\"G$1\" pin=\"2\"/>", "");
        var board = ReadBoard();
        var done = BoardSync.Forward(ReadSchematic(text), board);
        Assert.Contains("R2 removed", done);
        Assert.False(board.Elements.ContainsKey("R2"));
        var b = board.Signals.Single(s => s.Name == "B");
        Assert.Equal([("R1", "1")], b.Contacts);
        Assert.Equal(3, b.Wires.Count);
    }

    [Fact]
    public void The_synchronised_board_is_saved_with_new_parts_packages_and_pads()
    {
        var path = Path.Combine(Path.GetTempPath(), $"falcon-sync-{Guid.NewGuid():N}.brd");
        File.WriteAllText(path, BoardText, new UTF8Encoding(false));
        try
        {
            var text = Schematic
                .Replace("\"R1\"", "\"R7\"")
                .Replace("<part name=\"R2\" library=\"rcl\" deviceset=\"R\" device=\"\" value=\"1k\"/>",
                    "<part name=\"R2\" library=\"rcl\" deviceset=\"R\" device=\"\" value=\"1k\"/>\n<part name=\"R3\" library=\"rcl\" deviceset=\"R\" device=\"1206\" value=\"4k7\"/>")
                .Replace("<pinref part=\"R2\" gate=\"G$1\" pin=\"1\"/>", "<pinref part=\"R2\" gate=\"G$1\" pin=\"1\"/><pinref part=\"R3\" gate=\"G$1\" pin=\"2\"/>")
                .Replace("<instance part=\"R2\" gate=\"G$1\" x=\"30\" y=\"10\"/>", "<instance part=\"R2\" gate=\"G$1\" x=\"30\" y=\"10\"/>\n<instance part=\"R3\" gate=\"G$1\" x=\"50\" y=\"10\"/>");
            var schematic = ReadSchematic(text);
            var document = BoardDocument.Load(path);
            BoardSync.Forward(schematic, document.Board);
            document.IsModified = true;
            document.Save();

            var saved = File.ReadAllText(path);
            Assert.Contains("<element name=\"R7\" library=\"rcl\" package=\"R0603\" value=\"10k\" x=\"10\" y=\"10\"/>", saved);
            Assert.Contains("<package name=\"R1206\">", saved);
            Assert.Contains("<contactref element=\"R3\" pad=\"2\"/>", saved);
            Assert.Contains("<contactref element=\"R7\" pad=\"1\"/>", saved);
            Assert.Empty(BoardSync.Compare(schematic, BoardDocument.Load(path).Board));
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".*"))
                File.Delete(file);
        }
    }

    [Fact]
    public void A_part_deleted_and_brought_back_in_the_schematic_returns_to_its_place_on_the_board()
    {
        var path = Path.Combine(Path.GetTempPath(), $"falcon-back-{Guid.NewGuid():N}.brd");
        File.WriteAllText(path, BoardText, new UTF8Encoding(false));
        try
        {
            var without = Schematic.Replace("<part name=\"R2\" library=\"rcl\" deviceset=\"R\" device=\"\" value=\"1k\"/>", "")
                .Replace("<instance part=\"R2\" gate=\"G$1\" x=\"30\" y=\"10\"/>", "")
                .Replace("<pinref part=\"R2\" gate=\"G$1\" pin=\"1\"/>", "").Replace("<pinref part=\"R2\" gate=\"G$1\" pin=\"2\"/>", "");
            var document = BoardDocument.Load(path);
            BoardSync.Forward(ReadSchematic(without), document.Board);
            Assert.False(document.Board.Elements.ContainsKey("R2"));
            // Saved while it is gone: its entry leaves the file.
            document.IsModified = true;
            document.Save();
            Assert.DoesNotContain("element name=\"R2\"", File.ReadAllText(path));

            // UNDO in the schematic: R2 is back, and so is it on the board, where it was, on the bottom.
            var done = BoardSync.Forward(ReadSchematic(Schematic), document.Board);
            Assert.Contains("R2 back", done);
            var r2 = document.Board.Elements["R2"];
            Assert.Equal(new Point(30, 10), r2.Position);
            Assert.True(r2.IsBottom);
            Assert.Empty(Ratsnest.Build(document.Board).Where(a => a.Signal == "B"));
            document.Save();
            Assert.Contains("<element name=\"R2\" library=\"rcl\" package=\"R0603\" value=\"1k\" x=\"30\" y=\"10\" rot=\"MR0\"/>", File.ReadAllText(path));
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".*"))
                File.Delete(file);
        }
    }
}
