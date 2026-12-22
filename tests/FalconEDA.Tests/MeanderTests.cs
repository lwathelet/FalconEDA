using System.Xml.Linq;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class MeanderTests
{
    private static Wire Straight() => new() { From = new Point(0, 0), To = new Point(20, 0), Width = 0.2, Layer = 1 };

    private static void Joined(IReadOnlyList<Wire> pieces, Wire original)
    {
        Assert.True(pieces[0].From.DistanceTo(original.From) < 1e-9);
        Assert.True(pieces[^1].To.DistanceTo(original.To) < 1e-9);
        for (var i = 1; i < pieces.Count; i++)
            Assert.True(pieces[i - 1].To.DistanceTo(pieces[i].From) < 1e-9, $"piece {i} is not joined");
        Assert.All(pieces, p => Assert.True(Math.Abs(p.From.X - p.To.X) < 1e-9 || Math.Abs(p.From.Y - p.To.Y) < 1e-9, "a piece is not along or across the track"));
    }

    [Fact]
    public void A_meander_adds_just_the_length_wanted_with_the_fewest_loops()
    {
        var wire = Straight();
        var shape = Meander.Make(wire, new Point(10, 0), new Point(14, 1), pitch: 0.7, symmetric: true, needed: 5)!;
        Assert.Equal(5, shape.Added, 6);
        Joined(shape.Pieces, wire);
        // Both sides, inside the mouse's height, around the pick.
        Assert.Contains(shape.Pieces, p => p.From.Y > 0.1);
        Assert.Contains(shape.Pieces, p => p.From.Y < -0.1);
        Assert.All(shape.Pieces, p => Assert.InRange(Math.Abs(p.From.Y), 0, 1 + 1e-9));
        Assert.All(shape.Pieces.Skip(1).SkipLast(1), p => Assert.InRange(p.From.X, 6 - 1e-9, 14 + 1e-9));
    }

    [Fact]
    public void Without_a_target_it_fills_the_room_and_one_sided_loops_keep_to_the_mouse_side()
    {
        var wire = Straight();
        var full = Meander.Make(wire, new Point(10, 0), new Point(14, 1), 0.7, true, null)!;
        Assert.Equal((2 * 12 - 2) * 1.0, full.Added, 6);          // 12 legs in 8 mm at 0.7 mm
        var below = Meander.Make(wire, new Point(10, 0), new Point(14, -1), 0.7, false, 3)!;
        Assert.Equal(3, below.Added, 6);
        Joined(below.Pieces, wire);
        Assert.All(below.Pieces, p => Assert.True(p.From.Y <= 1e-9 && p.To.Y <= 1e-9));
        Assert.Null(Meander.Make(wire, new Point(10, 0), new Point(10.2, 1), 0.7, true, null));   // no room for two legs
    }

    private static (Board Board, BoardEditor Editor) Open()
    {
        var text = (string)typeof(BoardTests).GetField("Text", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var board = EagleBoardReader.Read(XDocument.Parse(text), "t");
        return (board, new BoardEditor(board, 0.1));
    }

    private static double Routed(Signal s) => s.Wires.Sum(Meander.Length);

    [Fact]
    public void The_tool_meanders_a_signal_to_the_length_typed_and_undo_takes_it_back()
    {
        var (board, editor) = Open();
        var b = board.Signals.Single(s => s.Name == "B");
        Assert.Equal(40, Routed(b), 6);                            // 10 + 20 + 10 mm
        editor.Execute("MEANDER 45mm");
        Assert.IsType<MeanderTool>(editor.Tool);
        editor.Tool!.Click(new Point(19.2, 20), 0.2, 1);
        editor.Tool.Move(new Point(23.2, 21.5));
        Assert.Contains("Target 45 mm", editor.Tool.Prompt);
        editor.Tool.Click(new Point(23.2, 21.5), 0.2, 1);
        Assert.Equal(45, Routed(b), 6);
        editor.Undo();
        Assert.Equal(40, Routed(b), 6);
        Assert.Equal(3, b.Wires.Count);
    }

    [Fact]
    public void A_differential_pair_is_meandered_to_its_longer_partner()
    {
        var (board, editor) = Open();
        var a = board.Signals.Single(s => s.Name == "A");
        var b = board.Signals.Single(s => s.Name == "B");
        a.Name = "CLK_P";
        b.Name = "CLK_N";
        a.Wires.Add(new Wire { From = new Point(10.8, 10), To = new Point(10.8, 30), Width = 0.2, Layer = 1 });
        a.Wires.Add(new Wire { From = new Point(10.8, 30), To = new Point(40.8, 30), Width = 0.2, Layer = 1 });   // 50 mm
        editor.MeanderTarget = 0;
        editor.StartMeander();
        editor.Tool!.Click(new Point(19.2, 20), 0.2, 1);
        editor.Tool.Move(new Point(24.2, 21.8));
        Assert.Contains("partner 50 mm", editor.Tool.Prompt);
        editor.Tool.Click(new Point(24.2, 21.8), 0.2, 1);
        Assert.Equal(50, Routed(b), 6);
        editor.Tool.Cancel();
    }
}
