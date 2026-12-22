using System.Xml.Linq;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class LockTests
{
    private static (Board Board, BoardEditor Editor) Open()
    {
        var text = (string)typeof(BoardTests).GetField("Text", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var board = EagleBoardReader.Read(XDocument.Parse(text), "t");
        return (board, new BoardEditor(board, 0.1));
    }

    [Fact]
    public void A_locked_part_stays_where_it_is_but_can_be_renamed()
    {
        var (board, editor) = Open();
        var r1 = board.Elements["R1"];
        editor.StartLock();
        editor.Tool!.Click(new Point(10, 10), 0.2, 1);
        Assert.True(r1.Locked);
        Assert.Contains("locked", Assert.Throws<CommandException>(() => editor.Execute("MOVE R1 (20 20)")).Message);
        Assert.Throws<CommandException>(() => editor.Execute("ROTATE R1"));
        Assert.Throws<CommandException>(() => editor.Execute("MIRROR R1"));
        editor.StartMove();
        editor.Tool!.Click(new Point(10, 10), 0.2, 1);
        editor.Tool.Move(new Point(20, 20));
        Assert.Equal(new Point(10, 10), r1.Position);
        editor.Execute("NAME R1 R9");
        Assert.True(board.Elements.ContainsKey("R9"));

        editor.StartLock();
        editor.Tool!.Click(new Point(10, 10), 0.2, 1);           // again: unlocked
        Assert.False(r1.Locked);
        editor.Undo();
        Assert.True(r1.Locked);
        Assert.IsType<BoardClickTool>(editor.Execute("LOCK") is var _ ? editor.Tool : null);
    }

    [Fact]
    public void A_locked_parts_origin_is_drawn_as_an_x()
    {
        var (board, _) = Open();
        board.Elements["R1"].Locked = true;
        var origins = BoardView.Build(board).Wires.Where(w => w.Layer is 23 or 24).ToList();
        bool Diagonal(Wire w) => Math.Abs(Math.Abs(w.To.X - w.From.X) - Math.Abs(w.To.Y - w.From.Y)) < 1e-9 && w.To.X != w.From.X;
        Assert.Equal(2, origins.Count(w => Diagonal(w) && (w.From + w.To).DistanceTo(new Point(20, 20)) < 1e-9));  // R1 at (10 10)
        Assert.Equal(0, origins.Count(w => Diagonal(w) && (w.From + w.To).DistanceTo(new Point(60, 20)) < 1e-9));  // R2 at (30 10)
    }
}
