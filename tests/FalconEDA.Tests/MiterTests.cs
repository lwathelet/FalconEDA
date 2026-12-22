using System.Xml.Linq;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class MiterTests
{
    private static void Near(Point expected, Point actual) =>
        Assert.True(expected.DistanceTo(actual) < 1e-6, $"expected {expected}, got {actual}");

    private static List<Wire> L() =>
    [
        new() { From = new Point(0, 0), To = new Point(10, 0), Width = 0.2, Layer = 1 },
        new() { From = new Point(10, 0), To = new Point(10, 10), Width = 0.2, Layer = 1 },
    ];

    [Fact]
    public void A_corner_is_rounded_by_an_arc_or_cut_straight_and_comes_back_when_the_miter_is_taken_out()
    {
        var wires = L();
        var arc = Miter.Cut(wires, new Point(10, 0), 2)!;
        Assert.Equal(3, wires.Count);
        Near(new Point(8, 0), arc.From);
        Near(new Point(10, 2), arc.To);
        Assert.Equal(90, arc.Curve, 6);
        Near(new Point(8, 0), wires[0].To);
        Near(new Point(10, 2), wires[2].From);
        Assert.True(Miter.Uncut(wires, arc));
        Assert.Equal(2, wires.Count);
        Near(new Point(10, 0), wires[0].To);
        Near(new Point(10, 0), wires[1].From);

        var straight = Miter.Cut(wires, new Point(10, 0), -2)!;
        Assert.Equal(0, straight.Curve);

        // A 45 degree bend: the cut reaches r tan(22.5 degrees) each way.
        var bend = new List<Wire>
        {
            new() { From = new Point(0, 0), To = new Point(10, 0), Width = 0.2, Layer = 1 },
            new() { From = new Point(10, 0), To = new Point(20, 10), Width = 0.2, Layer = 1 },
        };
        var piece = Miter.Cut(bend, new Point(10, 0), 1)!;
        Near(new Point(10 - Math.Tan(Math.PI / 8), 0), piece.From);
        Assert.Equal(45, piece.Curve, 6);
    }

    [Fact]
    public void Nothing_is_cut_at_a_straight_run_a_branch_or_a_pad()
    {
        var straight = new List<Wire>
        {
            new() { From = new Point(0, 0), To = new Point(10, 0), Width = 0.2, Layer = 1 },
            new() { From = new Point(10, 0), To = new Point(20, 0), Width = 0.2, Layer = 1 },
        };
        Assert.Null(Miter.Cut(straight, new Point(10, 0), 2));
        var branch = L();
        branch.Add(new Wire { From = new Point(10, 0), To = new Point(20, 0), Width = 0.2, Layer = 1 });
        Assert.Null(Miter.Cut(branch, new Point(10, 0), 2));
        Assert.Null(Miter.Cut(L(), new Point(10, 0), 2, (_, _) => true));
    }

    private static (Board Board, BoardEditor Editor) Open()
    {
        var text = (string)typeof(BoardTests).GetField("Text", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var board = EagleBoardReader.Read(XDocument.Parse(text), "t");
        return (board, new BoardEditor(board, 0.1));
    }

    [Fact]
    public void Miter_and_optimize_work_on_a_board_by_click_and_by_name()
    {
        var (board, editor) = Open();
        var b = board.Signals.Single(s => s.Name == "B");
        editor.Execute("MITER 1 (9.2 19.8)");                     // near the corner of B's first two tracks
        Assert.Contains(b.Wires, w => Math.Abs(w.Curve - -90) < 1e-6 || Math.Abs(w.Curve - 90) < 1e-6);
        Assert.Equal(4, b.Wires.Count);
        var arc = b.Wires.Single(w => w.Curve != 0);
        var middle = new Point((arc.From.X + arc.To.X) / 2, (arc.From.Y + arc.To.Y) / 2);
        editor.Execute($"MITER 0 ({middle.X.ToString(System.Globalization.CultureInfo.InvariantCulture)} {middle.Y.ToString(System.Globalization.CultureInfo.InvariantCulture)})");
        Assert.Equal(3, b.Wires.Count);
        Assert.Contains(b.Wires, w => w.To.DistanceTo(new Point(9.2, 20)) < 1e-6);

        // By name: every corner of B, but not at its via.
        Assert.Equal("1 corner cut.", editor.Execute("MITER -0.5 B"));
        editor.Undo();
        Assert.Equal(3, b.Wires.Count);

        // OPTIMIZE: pieces in one line become one; not across the via.
        var top = b.Wires.Single(w => w.From.DistanceTo(new Point(9.2, 20)) < 1e-6 && w.To.DistanceTo(new Point(29.2, 20)) < 1e-6);
        b.Wires.Insert(b.Wires.IndexOf(top), new Wire { From = new Point(9.2, 20), To = new Point(15, 20), Width = 0.2, Layer = 1 });
        top.From = new Point(15, 20);
        Assert.Equal(4, b.Wires.Count);
        Assert.Equal("1 piece joined.", editor.Execute("OPTIMIZE;"));
        Assert.Equal(3, b.Wires.Count);
    }
}
