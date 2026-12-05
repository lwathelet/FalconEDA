using System.Text;
using System.Xml.Linq;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class BoardEditingTests
{
    private static string Text => (string)typeof(BoardTests)
        .GetField("Text", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;

    private static string WriteTemp()
    {
        var path = Path.Combine(Path.GetTempPath(), $"falcon-board-{Guid.NewGuid():N}.brd");
        File.WriteAllText(path, Text, new UTF8Encoding(false));
        return path;
    }

    private static Signal B(Board board) => board.Signals.Single(s => s.Name == "B");

    [Fact]
    public void Moving_a_part_drags_the_tracks_on_its_pads_and_undo_puts_it_back()
    {
        var board = EagleBoardReader.Read(XDocument.Parse(Text), "t");
        var editor = new BoardEditor(board, 1.27);
        var r1 = board.Elements["R1"];
        editor.Edit(() => board.Move(r1, new Point(0, -5)));
        Assert.Equal(new Point(10, 5), r1.Position);
        Assert.Equal(new Point(9.2, 5), B(board).Wires[0].From);
        Assert.Equal(new Point(9.2, 20), B(board).Wires[0].To);
        editor.Undo();
        Assert.Equal(new Point(10, 10), r1.Position);
        Assert.Equal(new Point(9.2, 10), B(board).Wires[0].From);
        editor.Redo();
        Assert.Equal(new Point(10, 5), r1.Position);
    }

    private static void Near(Point expected, Point actual) =>
        Assert.True(expected.DistanceTo(actual) < 1e-6, $"expected {expected}, got {actual}");

    [Fact]
    public void Move_slides_a_track_segment_and_the_tracks_joined_to_it_stretch()
    {
        var board = EagleBoardReader.Read(XDocument.Parse(Text), "t");
        var editor = new BoardEditor(board, 0.1);
        var wires = B(board).Wires;
        editor.StartMove();
        editor.Tool!.Click(new Point(19.2, 20.05), 0.2, 1);   // the middle of the top track
        editor.Tool.Move(new Point(19.2, 22));
        editor.Tool.Click(new Point(19.2, 22), 0.2, 1);
        Near(new Point(9.2, 22), wires[1].From);
        Near(new Point(29.2, 22), wires[1].To);
        Near(new Point(9.2, 22), wires[0].To);           // the joined track stretched
        Near(new Point(9.2, 10), wires[0].From);         // its other end stays on the pad
        Near(new Point(29.2, 20), wires[2].From);        // the bottom track (other layer) stays at the via
        Assert.True(editor.CanUndo);
        editor.Undo();
        Near(new Point(9.2, 20), B(board).Wires[1].From);
    }

    [Fact]
    public void Move_drags_a_corner_and_carries_a_via_with_its_tracks()
    {
        var board = EagleBoardReader.Read(XDocument.Parse(Text), "t");
        var editor = new BoardEditor(board, 0.1);
        var wires = B(board).Wires;
        editor.StartMove();
        editor.Tool!.Click(new Point(9.25, 19.9), 0.2, 1);    // near the corner of the first two tracks
        editor.Tool.Move(new Point(8, 21));
        editor.Tool.Click(new Point(8, 21), 0.2, 1);
        Near(new Point(8, 21), wires[0].To);
        Near(new Point(8, 21), wires[1].From);

        editor.Tool.Click(new Point(29.2, 20), 0.2, 1);       // the via
        editor.Tool.Move(new Point(30, 21));
        editor.Tool.Click(new Point(30, 21), 0.2, 1);
        Near(new Point(30, 21), B(board).Vias[0].Position);
        Near(new Point(30, 21), wires[1].To);
        Near(new Point(30, 21), wires[2].From);
    }

    [Fact]
    public void Escape_puts_a_carried_track_back()
    {
        var board = EagleBoardReader.Read(XDocument.Parse(Text), "t");
        var editor = new BoardEditor(board, 0.1);
        editor.StartMove();
        editor.Tool!.Click(new Point(19.2, 20), 0.2, 1);
        editor.Tool.Move(new Point(19.2, 25));
        editor.Tool.Cancel();
        Near(new Point(9.2, 20), B(board).Wires[1].From);
        Assert.False(editor.CanUndo);
    }

    [Fact]
    public void Rotate_and_mirror_turn_and_flip_a_part()
    {
        var board = EagleBoardReader.Read(XDocument.Parse(Text), "t");
        var r1 = board.Elements["R1"];
        board.Rotate(r1);
        Assert.Equal(90, r1.Rotation.Angle);
        // Pad 1 (-0.8, 0) turned a quarter is below the origin.
        var pad1 = board.PadPositions().Single(p => p.Element == "R1" && p.Pad == "1");
        Assert.Equal(10, pad1.At.X, 6);
        Assert.Equal(9.2, pad1.At.Y, 6);
        board.Flip(r1);
        Assert.True(r1.IsBottom);
        Assert.Equal(16, board.PadPositions().Single(p => p.Element == "R1" && p.Pad == "1").Layer);
    }

    [Fact]
    public void A_part_is_picked_in_its_package_extent_also_on_the_bottom()
    {
        var board = EagleBoardReader.Read(XDocument.Parse(Text), "t");
        Assert.Equal("R1", board.ElementAt(new Point(10.9, 10))?.Name);
        Assert.Equal("R2", board.ElementAt(new Point(29.1, 10))?.Name);
        Assert.Null(board.ElementAt(new Point(20, 10)));
    }

    [Fact]
    public void Route_lays_tracks_from_pad_to_pad_and_the_airwire_goes()
    {
        var board = EagleBoardReader.Read(XDocument.Parse(Text), "t");
        Assert.Contains(Ratsnest.Build(board), a => a.Signal == "A");
        var editor = new BoardEditor(board, 0.1) { Bend = WireBend.Direct };
        editor.StartRoute();
        editor.Tool!.Click(new Point(10.8, 10), 0.2, 1);   // R1 pad 2
        editor.Tool.Click(new Point(20, 12), 0.2, 1);
        // R2's pad 1 is on the bottom: on the top it is refused, so change side with a via first.
        editor.Tool.RightClick(new Point(20, 12));
        Assert.Equal(16, editor.Layer);
        editor.Tool.Click(new Point(30.8, 10), 0.2, 1);    // R2 pad 1 (mirrored: x 30.8)
        var a = board.Signals.Single(s => s.Name == "A");
        Assert.Equal(2, a.Wires.Count);
        Assert.Single(a.Vias);
        Assert.Equal(16, a.Wires[1].Layer);
        Assert.DoesNotContain(Ratsnest.Build(board), w => w.Signal == "A");
    }

    [Fact]
    public void Ripup_takes_a_run_back_to_the_pads()
    {
        var board = EagleBoardReader.Read(XDocument.Parse(Text), "t");
        Assert.DoesNotContain(Ratsnest.Build(board), w => w.Signal == "B");
        board.Ripup(B(board), B(board).Wires[1]);
        Assert.Empty(B(board).Wires);
        Assert.Empty(B(board).Vias);
        Assert.Contains(Ratsnest.Build(board), w => w.Signal == "B");
    }

    [Fact]
    public void An_edited_board_is_saved_in_place_with_a_backup()
    {
        var path = WriteTemp();
        try
        {
            var document = BoardDocument.Load(path);
            var editor = new BoardEditor(document.Board, 1.27);
            editor.Edit(() => document.Board.Move(document.Board.Elements["R1"], new Point(1, 0)));
            editor.StartVia();
            editor.Tool!.Click(new Point(19, 20), 0.2, 1);
            document.IsModified = true;
            document.Save();

            var saved = File.ReadAllText(path);
            Assert.Contains("<element name=\"R1\" library=\"rcl\" package=\"R0603\" value=\"10k\" x=\"11\" y=\"10\"/>", saved);
            Assert.Contains("<wire x1=\"10.2\" y1=\"10\" x2=\"9.2\" y2=\"20\" width=\"0.2\" layer=\"1\"/>", saved);
            Assert.Contains("<via x=\"19\" y=\"20\" extent=\"1-16\" drill=\"0.6\"/>", saved);
            Assert.Contains("<element name=\"R2\" library=\"rcl\" package=\"R0603\" value=\"1k\" x=\"30\" y=\"10\" rot=\"MR0\"/>", saved);
            Assert.True(File.Exists(Path.ChangeExtension(path, ".b#1")));
            Assert.Equal(Text, File.ReadAllText(Path.ChangeExtension(path, ".b#1")));

            // Read back: what was saved is what was edited.
            var again = BoardDocument.Load(path).Board;
            Assert.Equal(new Point(11, 10), again.Elements["R1"].Position);
            Assert.Equal(2, B(again).Vias.Count);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".*"))
                File.Delete(file);
        }
    }

    [Fact]
    public void The_grid_comes_from_the_board()
    {
        var path = WriteTemp();
        try
        {
            var text = Text.Replace("<layers>", "<grid distance=\"0.025\" unitdist=\"inch\" unit=\"inch\"/>\n<layers>");
            File.WriteAllText(path, text);
            Assert.Equal(0.635, BoardDocument.Load(path).Grid, 6);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
