using Clipper2Lib;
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

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 3)]
    public void A_split_corner_put_back_into_line_joins_the_track_again_when_optimizing(bool optimize, int tracks)
    {
        var (board, editor) = Open();
        editor.Options.Optimize = optimize;
        var original = B(board).Wires.Single(w => w.Layer == 1 && w.From.Y == 20 && w.To.Y == 20);
        editor.StartSplit();
        editor.Tool!.Click(new Point(19, 20), 0.2, 1);
        editor.Tool.Move(new Point(19, 23));
        editor.Tool.Move(new Point(19, 20));
        editor.Tool.Click(new Point(19, 20), 0.2, 1);
        var top = B(board).Wires.Where(w => w.Layer == 1).ToList();
        Assert.Equal(tracks, top.Count);
        if (optimize)
        {
            // The track read from the file is kept, as it was.
            Assert.Contains(original, top);
            Near(new Point(9.2, 20), original.From);
            Near(new Point(29.2, 20), original.To);
        }
    }

    [Fact]
    public void Assign_on_the_board_passes_the_key_and_command_on_with_its_semicolons()
    {
        var (_, editor) = Open();
        var got = new List<(string?, string?)>();
        editor.AssignRequested += (key, command) => got.Add((key, command));
        editor.Execute("ASSIGN CS+R 'ROUTE;';");
        editor.Execute("ASSIGN F7 '';");
        editor.Execute("ASSIGN;");
        Assert.Equal([("Shift+Ctrl+R", "ROUTE"), ("F7", ""), (null, null)], got);
        Assert.Throws<CommandException>(() => editor.Execute("ASSIGN F7"));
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
        editor.RipupMode = RipupMode.Connected;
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

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 3)]
    public void Route_pieces_laid_in_one_line_become_one_track_when_optimizing(bool optimize, int tracks)
    {
        var (board, editor) = Crossing();
        editor.Options.Optimize = optimize;
        editor.StartRoute();
        editor.Tool!.Click(new Point(10.8, 10), 0.2, 1);
        editor.Tool.Click(new Point(13, 10), 0.2, 1);
        editor.Tool.Click(new Point(16, 10), 0.2, 1);
        editor.Tool.Click(new Point(18, 10), 0.2, 1);
        var a = board.Signals.Single(s => s.Name == "A");
        Assert.Equal(tracks, a.Wires.Count);
        Near(new Point(18, 10), a.Wires.Single(w => w.To.X > 17.9).To);
    }

    [Fact]
    public void Auto_route_width_takes_the_net_class_width_and_drill_when_a_route_starts()
    {
        var (board, editor) = Crossing();
        board.NetClasses.Add(new NetClass(1, "power", Width: 0.5, Drill: 0.8));
        board.Signals.Single(s => s.Name == "A").Class = 1;
        editor.Width = 0.2;
        editor.Drill = 0.3;
        editor.StartRoute();
        editor.Tool!.Click(new Point(10.8, 10), 0.2, 1);
        Assert.Equal((0.2, 0.3), (editor.Width, editor.Drill));
        editor.Tool.Cancel();

        var shown = 0;
        editor.SizesChanged += () => shown++;
        editor.Options.AutoRouteWidth = true;
        editor.Tool.Click(new Point(10.8, 10), 0.2, 1);
        Assert.Equal((0.5, 0.8), (editor.Width, editor.Drill));
        Assert.Equal(1, shown);
        editor.Tool.Click(new Point(14, 10), 0.2, 1);
        Assert.All(board.Signals.Single(s => s.Name == "A").Wires, w => Assert.Equal(0.5, w.Width));
    }

    [Theory]
    [InlineData(0.508, true)]
    [InlineData(0.2, false)]
    public void Route_starts_on_a_pad_within_the_snap_distance(double snap, bool starts)
    {
        var (_, editor) = Crossing();
        editor.Options.SnapLength = snap;
        editor.StartRoute();
        // The SMD at (10.8 10) reaches 0.4 mm: the click is 0.45 mm away.
        editor.Tool!.Click(new Point(10.8, 10.45), 0.01, 1);
        editor.Tool.Move(new Point(14, 10));
        Assert.Equal(starts, editor.Tool.Preview.Count > 0);
    }

    [Fact]
    public void The_board_marks_shown_follow_the_settings()
    {
        var (board, _) = Open();
        static List<string> Labels(Graphics g) => g.Texts.Where(t => t.Layer <= -100).Select(t => t.Value).ToList();

        var all = BoardView.Build(board);
        Assert.Contains("B", Labels(all));
        Assert.Contains("1", Labels(all));
        Assert.Contains(all.Circles, c => c.Layer == Package.DrillLayer);
        Assert.Contains(all.Texts, t => t.Layer == Package.ViaTextLayer);

        var names = BoardView.Build(board, marks: BoardMarks.PadNames);
        Assert.Contains("1", Labels(names));
        Assert.DoesNotContain("B", Labels(names));

        var none = BoardView.Build(board, marks: BoardMarks.None);
        Assert.Empty(Labels(none));
        Assert.DoesNotContain(none.Circles, c => c.Layer == Package.DrillLayer);
        Assert.DoesNotContain(none.Texts, t => t.Layer == Package.ViaTextLayer);
        // The copper itself is all there.
        Assert.Equal(all.Wires.Count, none.Wires.Count);
    }

    [Fact]
    public void Live_drc_finds_what_a_route_through_another_signal_breaks_and_nothing_before()
    {
        var (board, editor) = Crossing();
        var opened = board.Capture();
        Assert.Empty(Drc.Live(board, opened));
        editor.Width = 0.2;
        editor.StartRoute();
        editor.Tool!.Click(new Point(10.8, 10), 0.2, 1);
        editor.Tool.Click(new Point(29.2, 10), 0.2, 1);
        var found = Drc.Live(board, opened);
        Assert.Contains(found, i => i.Kind is "Overlap" or "Clearance" && i.Text.Contains("A") && i.Text.Contains("T"));
        Assert.All(found, i => Assert.NotEmpty(i.Outline));
        editor.Undo();
        Assert.Empty(Drc.Live(board, opened));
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
    public void Pushing_tracks_and_vias_moves_a_via_in_the_way_and_its_track_follows()
    {
        var (board, editor) = Crossing();
        var t = board.Signals.Single(s => s.Name == "T");
        t.Wires.Clear();
        var via = new Via { Position = new Point(20, 10.2), Drill = 0.3 };
        t.Vias.Add(via);
        t.Wires.Add(new Wire { From = new Point(20, 10.2), To = new Point(20, 16), Width = 0.2, Layer = 16 });
        var opened = board.Capture();
        editor.RouteMode = RouteMode.PushVias;
        editor.Width = 0.2;
        editor.StartRoute();
        editor.Tool!.Click(new Point(10.8, 10), 0.2, 1);
        editor.Tool.Click(new Point(29.2, 10), 0.2, 1);

        var a = board.Signals.Single(s => s.Name == "A");
        var wire = Assert.Single(a.Wires);
        Assert.Equal(10, wire.From.Y, 6);
        Assert.Equal(10, wire.To.Y, 6);
        // The via stepped up, out of the way, and its track still ends on it.
        Assert.True(via.Position.Y > 10.5, $"via at {via.Position}");
        Assert.Contains(t.Wires, w => w.From.DistanceTo(via.Position) < 1e-6 || w.To.DistanceTo(via.Position) < 1e-6);
        Assert.DoesNotContain(Drc.Live(board, opened), i => i.Text.Contains(" A") && i.Text.Contains(" T"));
        editor.Undo();
        Assert.Equal(new Point(20, 10.2), Assert.Single(t.Vias).Position);
    }

    [Fact]
    public void Pushing_tracks_only_leaves_a_via_in_the_way_where_it_is()
    {
        var (board, editor) = Crossing();
        var t = board.Signals.Single(s => s.Name == "T");
        t.Wires.Clear();
        var via = new Via { Position = new Point(20, 10.2), Drill = 0.3 };
        t.Vias.Add(via);
        editor.RouteMode = RouteMode.Push;
        editor.Width = 0.2;
        editor.StartRoute();
        editor.Tool!.Click(new Point(10.8, 10), 0.2, 1);
        editor.Tool.Click(new Point(29.2, 10), 0.2, 1);
        Assert.Equal(new Point(20, 10.2), via.Position);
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
        // The preview shows the new track, and the board is drawn with B where it goes (not where it was).
        Assert.Single(editor.Tool.Preview);
        var shown = Assert.Single(((RouteTool)editor.Tool).PreviewPushes);
        Assert.Equal("B", shown.Signal.Name);
        Assert.Contains(b.Wires, w => w.From.Y == 10.3 && w.To.Y == 10.3);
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
    public void A_width_typed_while_routing_goes_to_the_track_being_drawn_even_below_the_net_class()
    {
        var (board, editor) = Crossing();
        board.Signals.Single(s => s.Name == "T").Wires.Clear();
        board.NetClasses.Add(new NetClass(1, "wide", Width: 0.5));
        var a = board.Signals.Single(s => s.Name == "A");
        a.Class = 1;
        editor.Width = 0.2;
        editor.StartRoute();
        editor.Tool!.Click(new Point(10.8, 10), 0.2, 1);
        editor.Tool.Move(new Point(20, 10));
        Assert.All(editor.Tool.Preview, w => Assert.Equal(0.5, w.Width, 6));
        editor.Width = 0.3;
        ((RouteTool)editor.Tool).Replan(widthTyped: true);
        Assert.All(editor.Tool.Preview, w => Assert.Equal(0.3, w.Width, 6));
        editor.Tool.Click(new Point(29.2, 10), 0.2, 1);
        Assert.Equal(0.3, Assert.Single(a.Wires).Width, 6);
    }

    [Fact]
    public void A_pushed_track_pushes_the_next_one_in_turn()
    {
        var (board, editor) = Crossing();
        // B dips down to 0.3 mm above where A goes straight, and T runs just above B, as in a bus.
        var b = board.Signals.Single(s => s.Name == "B");
        var corners = new Point[] { new(9.2, 10), new(9.2, 14), new(14, 14), new(14, 10.3), new(26, 10.3), new(26, 14), new(30.8, 14), new(30.8, 10) };
        b.Wires.AddRange(corners.Zip(corners.Skip(1), (x, y) => new Wire { From = x, To = y, Width = 0.2, Layer = 1 }));
        var t = board.Signals.Single(s => s.Name == "T");
        t.Wires.Clear();
        var above = new Point[] { new(15, 20), new(15, 10.75), new(25, 10.75), new(25, 20) };
        t.Wires.AddRange(above.Zip(above.Skip(1), (x, y) => new Wire { From = x, To = y, Width = 0.2, Layer = 1 }));
        Assert.DoesNotContain(Drc.Check(board), i => i.Kind is "Clearance" or "Overlap");
        editor.RouteMode = RouteMode.Push;
        editor.Width = 0.2;
        editor.StartRoute();
        editor.Tool!.Click(new Point(10.8, 10), 0.2, 1);
        editor.Tool.Click(new Point(29.2, 10), 0.2, 1);

        var wire = Assert.Single(board.Signals.Single(s => s.Name == "A").Wires);
        Assert.Equal((10.0, 10.0), (wire.From.Y, wire.To.Y));
        Assert.DoesNotContain(t.Wires, w => w.From.Y == 10.75 && w.To.Y == 10.75);
        Assert.DoesNotContain(Drc.Check(board), i => i.Kind is "Clearance" or "Overlap");
        editor.Undo();
        Assert.Contains(t.Wires, w => w.From.Y == 10.75 && w.To.Y == 10.75);
    }

    [Fact]
    public void A_pushed_track_moves_a_via_in_its_way_when_vias_may_move()
    {
        var (board, editor) = Crossing();
        // B dips down to 0.3 mm above where A goes straight; just above B's dip sits a via of T, with a track up.
        var b = board.Signals.Single(s => s.Name == "B");
        var corners = new Point[] { new(9.2, 10), new(9.2, 14), new(14, 14), new(14, 10.3), new(26, 10.3), new(26, 14), new(30.8, 14), new(30.8, 10) };
        b.Wires.AddRange(corners.Zip(corners.Skip(1), (x, y) => new Wire { From = x, To = y, Width = 0.2, Layer = 1 }));
        var t = board.Signals.Single(s => s.Name == "T");
        t.Wires.Clear();
        var via = new Via { Position = new Point(20, 11.0), Drill = 0.3 };
        t.Vias.Add(via);
        t.Wires.Add(new Wire { From = new Point(20, 11.0), To = new Point(20, 13), Width = 0.2, Layer = 1 });
        Assert.DoesNotContain(Drc.Check(board), i => i.Kind is "Clearance" or "Overlap");
        editor.RouteMode = RouteMode.PushVias;
        editor.Width = 0.2;
        editor.StartRoute();
        editor.Tool!.Click(new Point(10.8, 10), 0.2, 1);
        editor.Tool.Click(new Point(29.2, 10), 0.2, 1);

        var wire = Assert.Single(board.Signals.Single(s => s.Name == "A").Wires);
        Assert.Equal((10.0, 10.0), (wire.From.Y, wire.To.Y));
        Assert.True(via.Position.Y > 11.01, $"via at {via.Position}");
        Assert.Contains(t.Wires, w => w.From.DistanceTo(via.Position) < 1e-6 || w.To.DistanceTo(via.Position) < 1e-6);
        Assert.DoesNotContain(Drc.Check(board), i => i.Kind is "Clearance" or "Overlap");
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

    [Fact]
    public void Changed_design_rules_are_saved_only_where_they_changed_and_undo_takes_them_back()
    {
        var text = Text.Replace("<libraries>", "<designrules name=\"shop\">\n<description language=\"en\">Two layers</description>\n<param name=\"mdWireWire\" value=\"8mil\"/>\n<param name=\"msWidth\" value=\"6mil\"/>\n</designrules>\n<libraries>");
        var path = Path.Combine(Path.GetTempPath(), $"rules-{Guid.NewGuid():N}.brd");
        File.WriteAllText(path, text, new UTF8Encoding(false));
        try
        {
            var document = BoardDocument.Load(path);
            var rules = document.Board.Rules;
            Assert.Equal(("shop", "Two layers", 8 * 0.0254), (rules.Name, rules.Descriptions["en"], rules.Mm("mdWireWire")));
            document.Save(path);
            Assert.Equal(text, File.ReadAllText(path));

            var editor = new BoardEditor(document.Board, 0.1);
            var changed = rules.Clone();
            changed.Set("mdWireWire", "0.2mm");
            changed.Set("mlViaStopLimit", "0.45mm");
            changed.Name = "shop 2";
            editor.Edit(() => rules.CopyFrom(changed));
            Assert.Equal(0.2, rules.Mm("mdWireWire"));
            document.IsModified = true;
            document.Save(path);
            var saved = File.ReadAllText(path);
            Assert.Contains("<designrules name=\"shop 2\">", saved);
            Assert.Contains("<param name=\"mdWireWire\" value=\"0.2mm\"/>\n<param name=\"msWidth\" value=\"6mil\"/>\n<param name=\"mlViaStopLimit\" value=\"0.45mm\"/>", saved.Replace("\r", ""));

            editor.Undo();
            Assert.Equal(("shop", 8 * 0.0254), (rules.Name, rules.Mm("mdWireWire")));
            document.Save(path);
            Assert.DoesNotContain("0.2mm", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
            File.Delete(Path.ChangeExtension(path, ".b#1"));
        }
    }

    [Fact]
    public void A_rules_file_is_read_and_written_with_its_description()
    {
        var rules = DesignRules.ReadDru("description[en] = <b>Shop</b>\\nfine pitch\nmdWireWire = 0.1mm\nrvPadTop = 0.300000\nbroken line\n", "fine");
        Assert.Equal(("fine", "<b>Shop</b>\nfine pitch", 0.1, 0.3), (rules.Name, rules.Descriptions["en"], rules.Mm("mdWireWire"), rules.Number("rvPadTop")));
        var again = DesignRules.ReadDru(rules.ToDru(), "fine");
        Assert.True(again.SameAs(rules) || again.Values.Count > rules.Values.Count);
        Assert.Equal(rules.Descriptions["en"], again.Descriptions["en"]);
        Assert.Equal("0.1mm", again.Get("mdWireWire"));
        // Rules the file does not give have their defaults, also once written.
        Assert.Equal(rules.Get("msDrill"), again.Get("msDrill"));
    }

    [Fact]
    public void A_pad_listed_twice_in_a_signal_stays_twice_when_the_board_is_saved()
    {
        var text = Text.Replace("<contactref element=\"R1\" pad=\"2\"/>", "<contactref element=\"R1\" pad=\"2\"/>\n<contactref element=\"R1\" pad=\"2\"/>");
        var path = Path.Combine(Path.GetTempPath(), $"twice-{Guid.NewGuid():N}.brd");
        File.WriteAllText(path, text, new UTF8Encoding(false));
        try
        {
            var document = BoardDocument.Load(path);
            document.IsModified = true;
            document.Save(path);
            var saved = File.ReadAllText(path);
            Assert.Equal(2, saved.Split("<contactref element=\"R1\" pad=\"2\"/>").Length - 1);
        }
        finally
        {
            File.Delete(path);
            File.Delete(Path.ChangeExtension(path, ".b#1"));
        }
    }

    [Fact]
    public void Smds_of_different_signals_are_measured_as_pads_and_the_smd_rules_are_for_one_signal()
    {
        // R1's two SMDs (A and B) are 0.8 mm apart.
        var board = EagleBoardReader.Read(XDocument.Parse(Text), "t");
        board.Rules.Set("mdPadPad", "1mm");
        board.Rules.Set("mdSmdSmd", "0mm");
        Assert.Contains(Drc.Check(board), i => i.Kind == "Clearance" && i.Text.Contains("R1.1") && i.Text.Contains("R1.2"));
        board.Rules.Set("mdPadPad", "0.5mm");
        Assert.DoesNotContain(Drc.Check(board), i => i.Kind == "Clearance" && i.Text.Contains("R1.1") && i.Text.Contains("R1.2"));

        // A via of A 0.45 mm above A's SMD R1.2: measured by the same-signal SMD to via rule, 0 turning it off.
        board.Signals.Single(s => s.Name == "A").Vias.Add(new Via { Position = new Point(10.8, 11.2), Drill = 0.3 });
        board.Rules.Set("mdSmdVia", "0.6mm");
        Assert.Contains(Drc.Check(board), i => i.Kind == "Clearance" && i.Text.Contains("same signal") && i.Text.Contains("R1.2"));
        board.Rules.Set("mdSmdVia", "0mm");
        Assert.DoesNotContain(Drc.Check(board), i => i.Text.Contains("same signal"));
    }

    [Fact]
    public void A_library_pad_diameter_counts_on_the_inner_layers_only_when_ticked()
    {
        var rules = new DesignRules();
        var pad = new Pad { Name = "1", Position = new Point(0, 0), Drill = 0.8, Diameter = 2 };
        // useDiameter 13: outer layers only. The inner ring is 25 % of the drill, at least 10 mil.
        Assert.Equal(2, rules.PadDiameter(pad, 1), 6);
        Assert.Equal(0.8 + 2 * 0.254, rules.PadDiameter(pad, 2), 6);
        rules.Set("useDiameter", "15");
        Assert.Equal(2, rules.PadDiameter(pad, 2), 6);
        var via = new Via { Position = new Point(0, 0), Drill = 0.3, Diameter = 1 };
        Assert.Equal(1, rules.ViaDiameter(via, 16), 6);
        Assert.Equal(0.3 + 2 * 0.2032, rules.ViaDiameter(via, 2), 6);
    }

    [Fact]
    public void The_layer_stack_follows_the_setup_with_its_thicknesses()
    {
        var rules = new DesignRules();
        rules.Set("layerSetup", "[2:1+2*15+16:15]");
        rules.Set("mtCopper", "0.035mm 0.0152mm 0.0152mm 0.035mm");
        rules.Set("mtIsolate", "0.2104mm 1.065mm 0.2104mm");
        var stack = rules.Stack();
        Assert.Equal([1, 2, 15, 16], stack.Where(s => s.Kind == DesignRules.StackKind.Copper).Select(s => s.Layer));
        Assert.Equal([DesignRules.StackKind.Prepreg, DesignRules.StackKind.Core, DesignRules.StackKind.Prepreg], stack.Where(s => s.Kind != DesignRules.StackKind.Copper).Select(s => s.Kind));
        Assert.Equal(1.5862, rules.TotalThickness, 6);
        rules.SetThickness(stack[3], "1.2mm");
        Assert.Equal("0.2104mm 1.2mm 0.2104mm", rules.Get("mtIsolate"));
    }

    // Letters as a plain box: 0.7 of the size wide each, as high as the size.
    private sealed class BoxLetters : ITextOutliner
    {
        public PathsD Outline(Text text) =>
        [
            [new PointD(text.Position.X, text.Position.Y), new PointD(text.Position.X + 0.7 * text.Size * text.Value.Length, text.Position.Y),
             new PointD(text.Position.X + 0.7 * text.Size * text.Value.Length, text.Position.Y + text.Size), new PointD(text.Position.X, text.Position.Y + text.Size)],
        ];
    }

    private static Board MiscBoard() => EagleBoardReader.Read(XDocument.Parse(Text
        .Replace("<wire x1=\"0\" y1=\"0\" x2=\"50\" y2=\"0\" width=\"0\" layer=\"20\"/>",
            "<wire x1=\"0\" y1=\"0\" x2=\"50\" y2=\"0\" width=\"0\" layer=\"20\"/>" +
            "<rectangle x1=\"17\" y1=\"19\" x2=\"19\" y2=\"21\" layer=\"41\"/>" +
            "<text x=\"40\" y=\"5\" size=\"1.5\" layer=\"1\">COPPER</text><text x=\"40\" y=\"10\" size=\"1.5\" layer=\"16\" font=\"vector\">FINE</text>" +
            "<wire x1=\"9\" y1=\"9\" x2=\"9\" y2=\"11\" width=\"0.1\" layer=\"21\"/>" +
            "<text x=\"10.6\" y=\"9.8\" size=\"0.5\" layer=\"25\">N</text>")
        .Replace("<package name=\"R0603\">", "<package name=\"R0603\"><rectangle x1=\"-1.3\" y1=\"-0.5\" x2=\"1.3\" y2=\"0.5\" layer=\"41\"/>")), "t");

    [Fact]
    public void Tracks_off_45_degrees_are_reported_when_asked()
    {
        var board = MiscBoard();
        board.Signals.Single(s => s.Name == "B").Wires.Add(new Wire { From = new Point(9.2, 20), To = new Point(12.2, 21), Width = 0.2, Layer = 1 });
        Assert.DoesNotContain(Drc.Check(board), i => i.Kind == "Angle");
        board.Rules.Set("checkAngle", "1");
        var angle = Assert.Single(Drc.Check(board), i => i.Kind == "Angle");
        Assert.Contains("18.4", angle.Text.Replace(',', '.'));
    }

    [Fact]
    public void A_track_end_joining_nothing_is_a_stub_and_one_ending_on_a_track_or_via_is_not()
    {
        var board = MiscBoard();
        var b = board.Signals.Single(s => s.Name == "B");
        Assert.DoesNotContain(Drc.Check(board), i => i.Kind == "Wire stub");
        // A branch from the middle of a track to nowhere: its far end is the stub.
        b.Wires.Add(new Wire { From = new Point(15, 20), To = new Point(15, 25), Width = 0.2, Layer = 1 });
        var stub = Assert.Single(Drc.Check(board), i => i.Kind == "Wire stub");
        Assert.Equal((15, 25), (stub.At.X, stub.At.Y));
        b.Vias.Add(new Via { Position = new Point(15, 25), Drill = 0.3 });
        Assert.DoesNotContain(Drc.Check(board), i => i.Kind == "Wire stub");
        board.Rules.Set("checkWireStubs", "0");
        b.Wires.Add(new Wire { From = new Point(15, 20), To = new Point(20, 25), Width = 0.2, Layer = 1 });
        Assert.DoesNotContain(Drc.Check(board), i => i.Kind == "Wire stub");
    }

    [Fact]
    public void Copper_in_a_restricted_area_is_reported_but_not_a_parts_own()
    {
        var board = MiscBoard();
        var issues = Drc.Check(board).Where(i => i.Kind == "Restrict").ToList();
        // B's top track crosses the board's tRestrict area and runs from R1.1 out through R1's own; the track to
        // R2.2 on the bottom ends in R2's (its tRestrict, mirrored to bRestrict).
        Assert.Contains(issues, i => i.Text.StartsWith("Track of B") && i.Text.EndsWith("(tRestrict).") && i.Layer == 1);
        Assert.Contains(issues, i => i.Text.StartsWith("Track of B") && i.Text.Contains("tRestrict of R1"));
        Assert.Contains(issues, i => i.Text.StartsWith("Track of B") && i.Text.Contains("bRestrict of R2") && i.Layer == 16);
        Assert.DoesNotContain(issues, i => i.Text.StartsWith("SMD"));
        board.Rules.Set("checkRestrict", "0");
        Assert.DoesNotContain(Drc.Check(board), i => i.Kind == "Restrict");
    }

    [Fact]
    public void Texts_in_copper_must_be_in_the_vector_font()
    {
        var font = Assert.Single(Drc.Check(MiscBoard()), i => i.Kind == "Font");
        Assert.Equal((1, "Text \"COPPER\" in copper is not in the vector font."), (font.Layer, font.Text));
    }

    [Fact]
    public void Silkscreen_on_a_mask_opening_is_reported_with_names_and_values_as_asked()
    {
        var board = MiscBoard();
        Assert.DoesNotContain(Drc.Check(board, texts: new BoxLetters()), i => i.Kind == "Stop mask");
        board.Rules.Set("checkStop", "1");
        board.Rules.Set("checkNames", "1");
        var issues = Drc.Check(board, texts: new BoxLetters()).Where(i => i.Kind == "Stop mask").ToList();
        Assert.Contains(issues, i => i.Text == "A line on tPlace lies in the solder mask opening of SMD R1.1." && i.Layer == 21);
        Assert.Contains(issues, i => i.Text == "Text \"N\" on tNames lies in the solder mask opening of SMD R1.2." && i.Layer == 25);
        board.Rules.Set("checkNames", "0");
        Assert.DoesNotContain(Drc.Check(board, texts: new BoxLetters()), i => i.Kind == "Stop mask" && i.Layer == 25);
    }

    [Fact]
    public void A_polygon_outline_thinner_than_the_least_width_is_reported_when_asked()
    {
        var board = MiscBoard();
        board.Rules.Set("msWidth", "0.2mm");
        board.Signals.Single(s => s.Name == "B").Polygons.Add(new Polygon
        {
            Vertices = [new Point(40, 30), new Point(45, 30), new Point(45, 35), new Point(40, 35)], Width = 0.1, Layer = 1,
        });
        Assert.DoesNotContain(Drc.Check(board), i => i.Text.StartsWith("Polygon"));
        board.Rules.Set("checkPolygonWidth", "1");
        Assert.Contains(Drc.Check(board), i => i.Kind == "Width" && i.Text.StartsWith("Polygon of B"));
    }
}
