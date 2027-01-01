using System.Xml.Linq;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

/// <summary>The board command line as Eagle's: abbreviations, units, clicks, and the commands scripts and ULPs send.</summary>
public class BoardCommandLineTests
{
    private static (Board Board, BoardEditor Editor) Open()
    {
        var text = (string)typeof(BoardTests).GetField("Text", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var board = EagleBoardReader.Read(XDocument.Parse(text), "t");
        return (board, new BoardEditor(board, 0.1));
    }

    private static void Near(Point expected, Point actual) =>
        Assert.True(expected.DistanceTo(actual) < 1e-6, $"expected {expected}, got {actual}");

    private static Signal B(Board board) => board.Signals.Single(s => s.Name == "B");

    [Fact]
    public void Open_asks_the_board_window_for_the_library()
    {
        var (_, editor) = Open();
        var asked = new List<string>();
        editor.WindowCommand += asked.Add;
        editor.Execute("OPEN rcl");
        editor.Execute("OPEN");
        Assert.Equal(["OPEN rcl", "OPEN "], asked);
    }

    [Fact]
    public void Numbers_are_in_the_grid_unit_or_their_own_and_coordinates_can_be_from_the_mark()
    {
        var (board, editor) = Open();
        editor.Execute("GRID MIL 25; MOVE R1 (400 500)");
        Near(new Point(10.16, 12.7), board.Elements["R1"].Position);
        editor.Execute("MOVE R1 (12mm 11mm)");
        Near(new Point(12, 11), board.Elements["R1"].Position);
        editor.Execute("MARK (10mm 10mm); MOVE R1 (R 1mm 0); MOVE R2 (P 2mm 90)");
        Near(new Point(11, 10), board.Elements["R1"].Position);
        Near(new Point(10, 12), board.Elements["R2"].Position);
        Assert.Equal("Mark removed.", editor.Execute("MARK;"));
    }

    [Fact]
    public void Commands_may_be_shortened_as_long_as_they_stay_clear()
    {
        var (board, editor) = Open();
        var window = "";
        editor.WindowCommand += c => window = c;
        editor.Execute("WIN FIT");
        Assert.Equal("FIT", window);
        editor.Execute("DISP NONE 1 Dimension");
        Assert.Equal([1, 20], board.Layers.Where(l => l.Visible).Select(l => l.Number).Order());
        editor.Execute("DISPLAY -1");
        Assert.Equal([20], board.Layers.Where(l => l.Visible).Select(l => l.Number));
        editor.Execute("DISPLAY LAST");
        Assert.Equal([1, 20], board.Layers.Where(l => l.Visible).Select(l => l.Number).Order());
        Assert.Contains("could be", Assert.Throws<CommandException>(() => editor.Execute("RE")).Message);
    }

    [Fact]
    public void Coordinates_after_a_drawing_command_are_its_clicks()
    {
        var (board, editor) = Open();
        editor.Execute("LAYER 21; WIRE 0.2 (0 0) (10 0) (10 5);");
        var lines = board.Plain.Wires.Where(w => w.Layer == 21).ToList();
        Assert.Equal(2, lines.Count);
        Assert.All(lines, w => Assert.Equal(0.2, w.Width, 9));
        editor.Execute("LAYER 1; POLY 'GND' 0.3 (0 0) (5 0) (5 5);");
        var gnd = board.Signals.Single(s => s.Name == "GND");
        Assert.Equal(3, Assert.Single(gnd.Polygons).Vertices.Count);
        editor.Execute("LAYER 21; ARC CCW 0.1 (0 20) (2 20) (2 20);");
        var arc = board.Plain.Wires.Last();
        Assert.Equal(180, arc.Curve, 6);
        editor.Execute("TEXT 'Hello' (30 30);");
        Assert.Equal("Hello", board.Plain.Texts.Last().Value);
        editor.Execute("DELETE (19.2 20);");                      // the middle of B's top track
        Assert.Equal(2, B(board).Wires.Count);
    }

    [Fact]
    public void Change_set_rotate_signal_lock_and_assign_as_scripts_write_them()
    {
        var (board, editor) = Open();
        board.NetClasses.Add(new NetClass(1, "power", 0.4));
        editor.Execute("CHANGE CLASS power (19.2 20)");
        Assert.Equal(1, B(board).Class);
        editor.Execute("CHANGE DIA 0.8 (29.2 20)");                // CHANGE options shorten too
        Assert.Equal(0.8, B(board).Vias.Single().Diameter, 9);
        board.Plain.Texts.Add(new Text { Value = "x", Position = new Point(40, 40), Size = 1, Layer = 21 });
        editor.Execute("CHANGE SIZE 2 (40 40); CHANGE RATIO 15 (40 40); CHANGE ALIGN TOP RIGHT (40 40)");
        var text = board.Plain.Texts.Last();
        Assert.Equal((2.0, 15, new Align(HAlign.Right, VAlign.Top)), (text.Size, text.Ratio, text.Align));

        editor.Execute("ROTATE R45 R1");
        Assert.Equal(45, board.Elements["R1"].Rotation.Angle, 6);
        editor.Execute("ROTATE =MR90 R1");
        Assert.Equal((90.0, true), (board.Elements["R1"].Rotation.Angle, board.Elements["R1"].Rotation.Mirror));

        Assert.Equal("Bend 2.", editor.Execute("SET WIRE_BEND 2"));
        Assert.Equal(WireBend.Direct, editor.Bend);
        Assert.Contains("let through", editor.Execute("SET UNDO_LOG OFF"));
        editor.Execute("SET FILL_LAYER 1 Hatch");
        Assert.Equal(7, board.Layers.Single(l => l.Number == 1).Fill);

        editor.Execute("SIGNAL 'NEW' R1 1 R2 2");
        Assert.Equal([("R1", "1"), ("R2", "2")], board.Signals.Single(s => s.Name == "NEW").Contacts);
        Assert.DoesNotContain(("R1", "1"), B(board).Contacts);

        editor.Execute("LOCK R2");
        Assert.True(board.Elements["R2"].Locked);
        editor.Execute("LOCK (>30mm 10mm)");
        Assert.False(board.Elements["R2"].Locked);

        (string?, string?) assigned = default;
        editor.AssignRequested += (k, c) => assigned = (k, c);
        editor.Execute("ASSIGN C+M MOVE;");
        Assert.Equal(("Ctrl+M", "MOVE"), assigned);

        editor.Execute("GRID MM 1; GRID FINEST");
        Assert.Equal(0.0001, editor.GridSettings.Size, 9);
        editor.Execute("GRID LAST");
        Assert.Equal(1, editor.GridSettings.Size, 9);
    }
}
