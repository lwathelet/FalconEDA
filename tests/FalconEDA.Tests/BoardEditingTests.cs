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
    public void Move_slides_a_track_segment_along_the_track_it_joins_and_lays_a_45_degree_piece_from_a_via()
    {
        var board = EagleBoardReader.Read(XDocument.Parse(Text), "t");
        var editor = new BoardEditor(board, 0.1);
        var wires = B(board).Wires;
        editor.StartMove();
        editor.Tool!.Click(new Point(19.2, 20.05), 0.2, 1);   // the middle of the top track
        editor.Tool.Move(new Point(19.2, 22));
        editor.Tool.Click(new Point(19.2, 22), 0.2, 1);
        Near(new Point(9.2, 22), wires[1].From);
        Near(new Point(9.2, 22), wires[0].To);           // the joined track grew along its own line
        Near(new Point(9.2, 10), wires[0].From);         // its other end stays on the pad
        Near(new Point(27.2, 22), wires[1].To);          // the via stays; a 45° piece runs from it to the track
        Assert.Contains(wires, w => w.From.DistanceTo(new Point(29.2, 20)) < 1e-6 && w.To.DistanceTo(new Point(27.2, 22)) < 1e-6 && w.Layer == wires[1].Layer);
        Near(new Point(29.2, 20), wires[2].From);        // the bottom track (other layer) stays at the via
        Assert.True(editor.CanUndo);
        editor.Undo();
        Near(new Point(9.2, 20), B(board).Wires[1].From);
    }

    [Fact]
    public void Move_puts_the_pointer_on_the_track_it_picks_up_and_the_track_follows_from_there()
    {
        var board = EagleBoardReader.Read(XDocument.Parse(Text), "t");
        var editor = new BoardEditor(board, 0.1);
        var wires = B(board).Wires;
        editor.StartMove();
        editor.Tool!.Click(new Point(19.23, 20.08), 0.2, 1);  // off the centre line of the top track
        Near(new Point(19.2, 20), editor.Tool.TakePointerJump()!.Value);
        Assert.Null(editor.Tool.TakePointerJump());         // once
        editor.Tool.Move(new Point(19.2, 20));              // where the pointer went: nothing moves
        Near(new Point(9.2, 20), wires[1].From);
        editor.Tool.Move(new Point(19.2, 20.1));            // one grid step up
        Near(new Point(9.2, 20.1), wires[1].From);
        Near(new Point(29.1, 20.1), wires[1].To);           // 45° off the via
        // Carried and drawn highlighted: the segment, the track its end slides along and the piece off the via.
        var carried = editor.Tool.Carried;
        Assert.Contains(wires[1], carried);
        Assert.Contains(wires[0], carried);
        Assert.Contains(carried, w => w.From.DistanceTo(new Point(29.2, 20)) < 1e-6);
        Assert.Equal(3, carried.Count);
        editor.Tool.Click(new Point(19.2, 20.1), 0.2, 1);
        Assert.Empty(editor.Tool.Carried);
    }

    [Fact]
    public void A_dragged_segment_snaps_onto_a_track_in_line_with_it_off_the_grid_when_the_mouse_comes_near()
    {
        var board = EagleBoardReader.Read(XDocument.Parse(Text), "t");
        var editor = new BoardEditor(board, 0.508);          // 20 mil
        var wires = B(board).Wires;
        // Another track of the signal, in line with the top one but 0.836 below it: off the 20 mil steps.
        var other = new Wire { From = new Point(40, 19.164), To = new Point(50, 19.164), Width = wires[1].Width, Layer = wires[1].Layer };
        wires.Add(other);
        editor.StartMove();
        editor.Tool!.Click(new Point(19.304, 20), 0.2, 1);       // held at the grid point 19.812
        editor.Tool.Move(new Point(19.304, 19.304));             // one step down: not near it yet
        Near(new Point(9.2, 19.492), wires[1].From);
        editor.Tool.Move(new Point(19.304, 19.1));               // the mouse near the other track: onto it
        Near(new Point(9.2, 19.164), wires[1].From);
        Assert.Contains(other, editor.Tool.Carried);             // and that track is highlighted with it
        editor.Tool.Move(new Point(19.304, 19.0));               // still near it: stays
        Near(new Point(9.2, 19.164), wires[1].From);
        editor.Tool.Move(new Point(19.304, 18.4));               // away from it: back on the grid steps
        Near(new Point(9.2, 18.476), wires[1].From);
        Assert.DoesNotContain(other, editor.Tool.Carried);
        editor.Tool.Move(new Point(19.304, 19.1));
        editor.Tool.Click(new Point(19.304, 19.1), 0.2, 1);
        Near(new Point(9.2, 19.164), wires[1].From);
    }

    [Fact]
    public void A_dragged_segment_slides_along_a_45_degree_track_which_keeps_its_angle_and_far_end()
    {
        var board = EagleBoardReader.Read(XDocument.Parse(Text), "t");
        var editor = new BoardEditor(board, 0.1);
        var wires = B(board).Wires;
        // Make the first track a diagonal: from (5.2, 16) up to the corner at (9.2, 20).
        wires[0].From = new Point(5.2, 16);
        editor.StartMove();
        editor.Tool!.Click(new Point(19.2, 20), 0.2, 1);
        editor.Tool.Move(new Point(19.2, 19));
        editor.Tool.Click(new Point(19.2, 19), 0.2, 1);
        Near(new Point(5.2, 16), wires[0].From);         // the far end stays
        Near(new Point(8.2, 19), wires[0].To);           // the corner slid down the diagonal
        Near(new Point(8.2, 19), wires[1].From);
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
    public void A_board_saved_under_another_name_is_the_same_bytes_and_a_file_it_replaces_is_kept()
    {
        var path = WriteTemp();
        var other = WriteTemp();
        File.WriteAllText(other, "older");
        try
        {
            var document = BoardDocument.Load(path);
            document.Save(other);
            Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(other));
            Assert.Equal("older", File.ReadAllText(Path.ChangeExtension(other, ".b#1")));
            Assert.Equal(other, document.Path);
        }
        finally
        {
            foreach (var p in new[] { path, other })
                foreach (var file in Directory.GetFiles(Path.GetDirectoryName(p)!, Path.GetFileNameWithoutExtension(p) + ".*"))
                    File.Delete(file);
        }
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

            File.WriteAllText(path, Text.Replace("<layers>",
                "<grid distance=\"1\" unitdist=\"mil\" unit=\"mil\" style=\"dots\" multiple=\"4\" display=\"no\" altdistance=\"5\" altunitdist=\"mil\" altunit=\"mil\"/>\n<layers>"));
            var grid = BoardDocument.Load(path).GridSettings;
            Assert.Equal((1.0, Unit.Mil, GridStyle.Dots, 4, false, 5.0, Unit.Mil), (grid.Size, grid.Unit, grid.Style, grid.Multiple, grid.Visible, grid.AltSize, grid.AltUnit));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Grid_alone_asks_for_the_grid_window_and_grid_with_a_semicolon_shows_or_hides_it()
    {
        var board = EagleBoardReader.Read(XDocument.Parse(Text), "t");
        var editor = new BoardEditor(board, GridSettings.BoardDefault());
        var asked = 0;
        editor.GridRequested += () => asked++;
        editor.Execute("grid");
        Assert.Equal(1, asked);
        Assert.True(editor.GridSettings.Visible);
        editor.Execute("GRID;");
        Assert.False(editor.GridSettings.Visible);
        Assert.Equal(1, asked);
        editor.Execute("GRID 0.5 mm dots on");
        Assert.Equal((0.5, Unit.Mm, GridStyle.Dots, true), (editor.GridSettings.Size, editor.GridSettings.Unit, editor.GridSettings.Style, editor.GridSettings.Visible));
        Assert.Equal(0.5, editor.Grid, 9);
        editor.Execute("GRID mil");                         // a unit alone keeps the step
        Assert.Equal(0.5 / 0.0254, editor.GridSettings.Size, 6);
        editor.GridSettings.UseAlt = true;                  // Alt held: the alternative grid (25 mil)
        Assert.Equal(0.635, editor.Grid, 9);
    }
}
