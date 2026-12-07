using System.Text;
using System.Xml.Linq;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class BoardToolsTests
{
    private static string Text => ((string)typeof(BoardTests)
        .GetField("Text", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!)
        // The package shows the part's name and value, so SMASH has texts to take out.
        .Replace("<smd name=\"2\" x=\"0.8\" y=\"0\" dx=\"0.8\" dy=\"0.8\" layer=\"1\"/>",
            "<smd name=\"2\" x=\"0.8\" y=\"0\" dx=\"0.8\" dy=\"0.8\" layer=\"1\"/><text x=\"-1\" y=\"1\" size=\"0.8\" layer=\"25\">&gt;NAME</text><text x=\"-1\" y=\"-1.5\" size=\"0.8\" layer=\"27\">&gt;VALUE</text>");

    private static (Board Board, BoardEditor Editor) Open()
    {
        var board = EagleBoardReader.Read(XDocument.Parse(Text), "t");
        return (board, new BoardEditor(board, 0.1));
    }

    private static Signal B(Board board) => board.Signals.Single(s => s.Name == "B");

    private static void Near(Point expected, Point actual) =>
        Assert.True(expected.DistanceTo(actual) < 1e-6, $"expected {expected}, got {actual}");

    [Fact]
    public void Split_puts_a_corner_in_a_track_and_undo_takes_it_out()
    {
        var (board, editor) = Open();
        editor.StartSplit();
        editor.Tool!.Click(new Point(19, 20), 0.2, 1);
        editor.Tool.Move(new Point(19, 23));
        editor.Tool.Click(new Point(19, 23), 0.2, 1);
        var top = B(board).Wires.Where(w => w.Layer == 1).ToList();
        Assert.Equal(3, top.Count);
        Near(new Point(19, 23), top[1].To);
        Near(new Point(19, 23), top[2].From);
        editor.Undo();
        Assert.Equal(2, B(board).Wires.Count(w => w.Layer == 1));
    }

    [Fact]
    public void Ripup_of_a_signal_or_of_everything_takes_its_tracks_and_vias()
    {
        var (board, editor) = Open();
        editor.StartRipupSignal();
        editor.Tool!.Click(new Point(19, 20), 0.2, 1);
        Assert.Empty(B(board).Wires);
        Assert.Empty(B(board).Vias);
        editor.Undo();
        Assert.Equal(3, B(board).Wires.Count);
        editor.RipupAll();
        Assert.All(board.Signals, s => Assert.Empty(s.Wires));
        editor.Undo();
        Assert.Single(B(board).Vias);
    }

    [Fact]
    public void Change_width_sets_the_width_box_on_clicked_tracks()
    {
        var (board, editor) = Open();
        editor.Width = 0.5;
        editor.StartChangeWidth();
        editor.Tool!.Click(new Point(19, 20), 0.2, 1);
        Assert.Equal(0.5, B(board).Wires[1].Width);
        Assert.Equal(0.2, B(board).Wires[0].Width);
    }

    [Fact]
    public void Name_and_value_change_the_part_and_tell_the_schematic()
    {
        var (board, editor) = Open();
        var told = new List<(string, string, string)>();
        editor.PartEdited += (old, name, value) => told.Add((old, name, value));
        editor.Rename(board.Elements["R1"], "R9");
        Assert.True(board.Elements.ContainsKey("R9"));
        Assert.Contains(("R9", "1"), B(board).Contacts);
        editor.SetValue(board.Elements["R9"], "47k");
        Assert.Equal([("R1", "R9", "10k"), ("R9", "R9", "47k")], told);
        editor.Undo();
        editor.Undo();
        Assert.True(board.Elements.ContainsKey("R1"));
        Assert.Equal("10k", board.Elements["R1"].Value);
        Assert.Contains(("R1", "1"), B(board).Contacts);
    }

    [Fact]
    public void Smash_takes_out_the_name_and_value_texts_and_they_are_saved()
    {
        var path = Path.Combine(Path.GetTempPath(), $"falcon-smash-{Guid.NewGuid():N}.brd");
        File.WriteAllText(path, Text, new UTF8Encoding(false));
        try
        {
            var document = BoardDocument.Load(path);
            var r1 = document.Board.Elements["R1"];
            document.Board.Smash(r1, true);
            Assert.True(r1.Smashed);
            var name = r1.Attributes.Single(a => a.Name == "NAME");
            Near(new Point(9, 11), name.Position!.Value);
            Assert.Equal(25, name.Layer);
            document.IsModified = true;
            document.Save();
            var saved = File.ReadAllText(path);
            Assert.Contains("smashed=\"yes\"", saved);
            Assert.Contains("<attribute name=\"NAME\" x=\"9\" y=\"11\" size=\"0.8\" layer=\"25\"/>", saved);

            var again = BoardDocument.Load(path);
            again.Board.Smash(again.Board.Elements["R1"], false);
            again.IsModified = true;
            again.Save();
            Assert.DoesNotContain("smashed", File.ReadAllText(path));
            Assert.DoesNotContain("<attribute name=\"NAME\"", File.ReadAllText(path));
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".*"))
                File.Delete(file);
        }
    }

    [Fact]
    public void Drawing_tools_add_lines_circles_rectangles_polygons_texts_and_holes()
    {
        var (board, editor) = Open();
        editor.Layer = 21;
        editor.Width = 0.15;
        editor.Bend = WireBend.Direct;
        editor.StartWire();
        editor.Tool!.Click(new Point(1, 1), 0.2, 1);
        editor.Tool.Click(new Point(5, 1), 0.2, 1);
        editor.Tool.Click(new Point(5, 1), 0.2, 2);
        Assert.Single(board.Plain.Wires, w => w.Layer == 21);

        editor.StartCircle();
        editor.Tool!.Click(new Point(10, 25), 0.2, 1);
        editor.Tool.Click(new Point(12, 25), 0.2, 1);
        Assert.Equal(2, Assert.Single(board.Plain.Circles).Radius, 6);

        editor.StartRect();
        editor.Tool!.Click(new Point(30, 25), 0.2, 1);
        editor.Tool.Click(new Point(32, 27), 0.2, 1);
        Assert.Single(board.Plain.Rectangles);

        editor.StartPolygon();
        foreach (var p in new[] { new Point(40, 2), new Point(45, 2), new Point(45, 6) })
            editor.Tool!.Click(p, 0.2, 1);
        editor.Tool!.Click(new Point(45, 6), 0.2, 2);
        Assert.Single(board.Plain.Polygons, p => p.Layer == 21);

        // On copper the polygon belongs to a signal, chosen when it is closed.
        editor.Layer = 1;
        editor.ChoiceRequested += (_, _, choices, answer) => answer(choices.Contains("A") ? "A" : choices[0]);
        editor.StartPolygon();
        foreach (var p in new[] { new Point(2, 2), new Point(8, 2), new Point(8, 8) })
            editor.Tool!.Click(p, 0.2, 1);
        editor.Tool!.Click(new Point(8, 8), 0.2, 2);
        Assert.Single(board.Signals.Single(s => s.Name == "A").Polygons);

        editor.TextRequested += (_, _, _, answer) => answer("REV A");
        editor.Layer = 21;
        editor.StartText();
        editor.Tool!.RightClick(new Point(0, 0));
        editor.Tool.Click(new Point(20, 28), 0.2, 1);
        var text = Assert.Single(board.Plain.Texts);
        Assert.Equal(("REV A", 90.0), (text.Value, text.Rotation.Angle));

        editor.Drill = 3;
        editor.StartHole();
        editor.Tool!.Click(new Point(3, 27), 0.2, 1);
        Assert.Equal(3, Assert.Single(board.Holes).Drill);

        for (var i = 0; i < 7; i++)
            editor.Undo();
        Assert.DoesNotContain(board.Plain.Wires, w => w.Layer == 21);
        Assert.Empty(board.Holes);
        Assert.Empty(board.Signals.Single(s => s.Name == "A").Polygons);
    }

    [Fact]
    public void Drawing_and_holes_are_moved_deleted_and_saved()
    {
        var path = Path.Combine(Path.GetTempPath(), $"falcon-draw-{Guid.NewGuid():N}.brd");
        File.WriteAllText(path, Text, new UTF8Encoding(false));
        try
        {
            var document = BoardDocument.Load(path);
            var board = document.Board;
            var editor = new BoardEditor(board, 0.1);
            editor.Edit(() =>
            {
                board.Holes.Add(new Hole { Position = new Point(3, 27), Drill = 3 });
                board.Plain.Texts.Add(new Text { Value = "TFP", Position = new Point(40, 25), Size = 1.27, Layer = 21, Font = "vector" });
                board.Plain.Circles.Add(new Circle { Center = new Point(45, 10), Radius = 1, Width = 0.2, Layer = 21 });
            });
            editor.StartMove();
            editor.Tool!.Click(new Point(3, 27), 0.2, 1);
            editor.Tool.Move(new Point(4, 27));
            editor.Tool.Click(new Point(4, 27), 0.2, 1);
            Near(new Point(4, 27), board.Holes[0].Position);
            editor.StartDelete();
            editor.Tool!.Click(new Point(45, 11), 0.2, 1);
            Assert.Empty(board.Plain.Circles);

            document.IsModified = true;
            document.Save();
            var saved = File.ReadAllText(path);
            Assert.Contains("<hole x=\"4\" y=\"27\" drill=\"3\"/>", saved);
            Assert.Contains(">TFP</text>", saved);
            var again = BoardDocument.Load(path).Board;
            Assert.Single(again.Holes);
            Assert.Equal("TFP", Assert.Single(again.Plain.Texts).Value);
            Assert.Empty(again.Plain.Circles);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".*"))
                File.Delete(file);
        }
    }

    [Fact]
    public void A_group_moves_with_its_tracks_and_the_tracks_joining_it_stretch()
    {
        var (board, editor) = Open();
        // R1 and the first two tracks of B (x 9.2), not R2 or the via side.
        editor.StartGroup();
        editor.Tool!.Click(new Point(5, 5), 0.2, 1);
        editor.Tool!.Click(new Point(20, 22), 0.2, 1);
        Assert.NotNull(editor.Group);
        Assert.Equal(["R1"], editor.Group!.Elements.Select(e => e.Name));
        editor.StartMove();
        editor.Tool!.Click(new Point(10, 15), 0.2, 1);
        editor.Tool.Move(new Point(10, 13));
        editor.Tool.Click(new Point(10, 13), 0.2, 1);
        Near(new Point(10, 8), board.Elements["R1"].Position);
        var b = B(board).Wires;
        Near(new Point(9.2, 8), b[0].From);     // in the group: moved
        Near(new Point(9.2, 18), b[0].To);
        Near(new Point(9.2, 18), b[1].From);    // the track leaving the group: its end follows
        Near(new Point(29.2, 20), b[1].To);     // its other end stays at the via
        Assert.Empty(Ratsnest.Build(board).Where(a => a.Signal == "B"));
    }

    [Fact]
    public void Deleting_a_group_removes_its_tracks_and_vias_but_not_parts()
    {
        var (board, editor) = Open();
        editor.SetGroup(board.GroupIn(new Point(0, 0), new Point(50, 30)));
        editor.DeleteGroup();
        Assert.Empty(B(board).Wires);
        Assert.Empty(B(board).Vias);
        Assert.Equal(2, board.Elements.Count);
        editor.Undo();
        Assert.Equal(3, B(board).Wires.Count);
    }

    [Fact]
    public void The_command_line_runs_board_commands()
    {
        var (board, editor) = Open();
        editor.Execute("MOVE R1 (12 11)");
        Near(new Point(12, 11), board.Elements["R1"].Position);
        editor.Execute("ROTATE R1");
        Assert.Equal(90, board.Elements["R1"].Rotation.Angle);
        editor.Execute("NAME R1 R7; VALUE R7 22k");
        Assert.Equal("22k", board.Elements["R7"].Value);
        editor.Execute("CHANGE WIDTH 0.4");
        Assert.Equal(0.4, editor.Width);
        Assert.IsType<BoardClickTool>(editor.Tool);
        editor.Execute("GRID 25 mil");
        Assert.Equal(0.635, editor.Grid, 6);
        editor.Execute("RIPUP B");
        Assert.Empty(B(board).Wires);
        editor.Execute("HOLE 3 (5 25)");
        Assert.Single(board.Holes);
        editor.Execute("ROUTE");
        Assert.IsType<RouteTool>(editor.Tool);
        var window = "";
        editor.WindowCommand += c => window = c;
        editor.Execute("DRC");
        Assert.Equal("DRC", window);
        Assert.Throws<CommandException>(() => editor.Execute("MOVE R99 (1 1)"));
        Assert.Throws<CommandException>(() => editor.Execute("FROBNICATE"));
    }

    [Fact]
    public void Undo_and_redo_keep_the_tool_for_the_next_click()
    {
        var (board, editor) = Open();
        editor.StartRipup();
        var ripup = editor.Tool;
        editor.Tool!.Click(new Point(19, 20), 0.2, 1);
        Assert.Empty(B(board).Wires);
        editor.Undo();
        Assert.Same(ripup, editor.Tool);
        Assert.Equal(3, B(board).Wires.Count);
        editor.Redo();
        Assert.Same(ripup, editor.Tool);
        editor.Undo();
        editor.Tool!.Click(new Point(19, 20), 0.2, 1);  // the next click rips up again
        Assert.Empty(B(board).Wires);
        editor.Undo();

        // In the middle of carrying a part: undo puts it back and takes back the last change; MOVE stays.
        editor.StartMove();
        var move = editor.Tool;
        editor.Tool!.Click(new Point(10, 10), 0.2, 1);
        editor.Tool.Move(new Point(15, 15));
        editor.Undo();
        Assert.Same(move, editor.Tool);
        Assert.Equal(new Point(10, 10), board.Elements["R1"].Position);

        foreach (var start in new Action[] { editor.StartRoute, editor.StartWire, editor.StartDelete, editor.StartSplit })
        {
            editor.Edit(() => board.Holes.Add(new Hole { Position = new Point(1, 1), Drill = 1 }));
            start();
            var tool = editor.Tool;
            editor.Undo();
            Assert.Same(tool, editor.Tool);
        }
    }

    // Both resistors on the top, A to be routed from R1.2 (10.8, 10) to R2.1 (29.2, 10), and a track of T standing
    // across the way at x 20.
    private static (Board Board, BoardEditor Editor) Crossing(string aWires = "")
    {
        var text = Text.Replace("value=\"1k\" x=\"30\" y=\"10\" rot=\"MR0\"", "value=\"1k\" x=\"30\" y=\"10\"")
            .Replace("<signal name=\"A\">", "<signal name=\"T\"><wire x1=\"20\" y1=\"5\" x2=\"20\" y2=\"15\" width=\"0.2\" layer=\"1\"/></signal><signal name=\"A\">" + aWires);
        var board = EagleBoardReader.Read(XDocument.Parse(text), "t");
        foreach (var signal in board.Signals.Where(s => s.Name == "B"))
        {
            signal.Wires.Clear();
            signal.Vias.Clear();
        }
        return (board, new BoardEditor(board, 0.1) { Bend = WireBend.Direct });
    }

    [Fact]
    public void Walking_around_finds_a_way_past_another_signal_with_its_clearance()
    {
        var (board, editor) = Crossing();
        editor.RouteMode = RouteMode.Walkaround;
        editor.Width = 0.2;
        editor.StartRoute();
        editor.Tool!.Click(new Point(10.8, 10), 0.2, 1);
        editor.Tool.Move(new Point(29.2, 10));
        Assert.NotEmpty(editor.Tool.Preview);
        editor.Tool.Click(new Point(29.2, 10), 0.2, 1);
        var a = board.Signals.Single(s => s.Name == "A");
        Assert.NotEmpty(a.Wires);
        Assert.DoesNotContain(Ratsnest.Build(board), w => w.Signal == "A");
        // Round the end of T's track (y 5 to 15), not through it.
        Assert.Contains(a.Wires, w => w.From.Y < 5 || w.From.Y > 15);
        Assert.DoesNotContain(Drc.Check(board), i => i.Kind is "Clearance" or "Overlap" && i.Text.Contains("of A") && i.Text.Contains("of T"));
    }

    [Fact]
    public void Loop_removal_takes_out_the_old_way_when_a_new_route_joins_the_same_points()
    {
        var old = "<wire x1=\"10.8\" y1=\"10\" x2=\"10.8\" y2=\"3\" width=\"0.2\" layer=\"1\"/><wire x1=\"10.8\" y1=\"3\" x2=\"29.2\" y2=\"3\" width=\"0.2\" layer=\"1\"/><wire x1=\"29.2\" y1=\"3\" x2=\"29.2\" y2=\"10\" width=\"0.2\" layer=\"1\"/>";
        var (board, editor) = Crossing(old);
        var a = board.Signals.Single(s => s.Name == "A");
        Assert.Equal(3, a.Wires.Count);
        editor.StartRoute();
        editor.Tool!.Click(new Point(10.8, 10), 0.2, 1);
        editor.Tool.Click(new Point(29.2, 10), 0.2, 1);
        Assert.Single(a.Wires);
        Assert.Equal(10, a.Wires[0].From.Y, 6);
        editor.Undo();
        Assert.Equal(3, a.Wires.Count);

        // With loop removal off, the old way stays.
        editor.LoopRemoval = false;
        editor.StartRoute();
        editor.Tool!.Click(new Point(10.8, 10), 0.2, 1);
        editor.Tool.Click(new Point(29.2, 10), 0.2, 1);
        Assert.Equal(4, a.Wires.Count);
    }

    [Fact]
    public void A_corner_radius_rounds_the_bends_and_new_vias_take_the_shape_and_size_set()
    {
        var (board, editor) = Crossing();
        editor.Bend = WireBend.HorizontalThenVertical;
        editor.CornerRadius = 1;
        editor.ViaShape = PadShape.Square;
        editor.ViaDiameter = 0.8;
        editor.StartRoute();
        editor.Tool!.Click(new Point(10.8, 10), 0.2, 1);
        editor.Tool.Click(new Point(14, 13), 0.2, 1);
        var a = board.Signals.Single(s => s.Name == "A");
        Assert.Contains(a.Wires, w => w.Curve != 0);
        editor.Tool.RightClick(new Point(14, 13));
        var via = Assert.Single(a.Vias);
        Assert.Equal((PadShape.Square, 0.8), (via.Shape, via.Diameter));
        Assert.Contains("shape=\"square\"", FalconEDA.IO.SymbolWriter.ViaElement(via).ToString());
    }

    [Fact]
    public void Pushing_moves_another_signals_track_aside_and_keeps_it_joined()
    {
        var (board, editor) = Crossing();
        // B dips down to 0.3 mm above where A goes straight.
        var b = board.Signals.Single(s => s.Name == "B");
        var corners = new Point[] { new(9.2, 10), new(9.2, 14), new(14, 14), new(14, 10.3), new(26, 10.3), new(26, 14), new(30.8, 14), new(30.8, 10) };
        b.Wires.AddRange(corners.Zip(corners.Skip(1), (x, y) => new Wire { From = x, To = y, Width = 0.2, Layer = 1 }));
        board.Signals.Single(s => s.Name == "T").Wires.Clear();
        editor.RouteMode = RouteMode.Push;
        editor.Width = 0.2;
        editor.StartRoute();
        editor.Tool!.Click(new Point(10.8, 10), 0.2, 1);
        editor.Tool.Move(new Point(29.2, 10));
        // The preview shows the new track and where B goes.
        Assert.True(editor.Tool.Preview.Count > 1);
        editor.Tool.Click(new Point(29.2, 10), 0.2, 1);
        var a = board.Signals.Single(s => s.Name == "A");
        var wire = Assert.Single(a.Wires);
        Assert.Equal((10.0, 10.0), (wire.From.Y, wire.To.Y));
        Assert.DoesNotContain(b.Wires, w => w.From.Y == 10.3 && w.To.Y == 10.3);
        Assert.Empty(Ratsnest.Build(board));
        Assert.DoesNotContain(Drc.Check(board), i => i.Kind is "Clearance" or "Overlap");
        editor.Undo();
        Assert.Empty(a.Wires);
        Assert.Contains(b.Wires, w => w.From.Y == 10.3 && w.To.Y == 10.3);
    }

    [Fact]
    public void A_track_that_cannot_go_round_is_not_pushed()
    {
        // T crosses A's way from below to above: it cannot be pushed out of it.
        var (board, editor) = Crossing();
        editor.RouteMode = RouteMode.Push;
        editor.StartRoute();
        editor.Tool!.Click(new Point(10.8, 10), 0.2, 1);
        editor.Tool.Click(new Point(29.2, 10), 0.2, 1);
        Assert.Empty(board.Signals.Single(s => s.Name == "A").Wires);
        Assert.Single(board.Signals.Single(s => s.Name == "T").Wires);
    }
}
