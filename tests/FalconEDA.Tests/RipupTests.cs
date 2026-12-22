using System.Xml.Linq;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

/// <summary>RIPUP's modes and command-line forms. Signal B: R1.1 - track (layer 1) - track - via - track (layer 16) - R2.2.</summary>
public class RipupTests
{
    private static (Board Board, BoardEditor Editor) Open()
    {
        var text = (string)typeof(BoardTests).GetField("Text", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var board = EagleBoardReader.Read(XDocument.Parse(text), "t");
        return (board, new BoardEditor(board, 0.1));
    }

    private static Signal B(Board board) => board.Signals.Single(s => s.Name == "B");

    private static void Click(BoardEditor editor, RipupMode mode, double x, double y)
    {
        editor.RipupMode = mode;
        editor.StartRipup();
        editor.Tool!.Click(new Point(x, y), 0.2, 1);
    }

    [Fact]
    public void By_default_only_the_track_or_via_clicked_goes()
    {
        var (board, editor) = Open();
        Click(editor, RipupMode.Default, 19, 20);
        Assert.Equal(2, B(board).Wires.Count);
        Assert.Single(B(board).Vias);
        editor.Tool!.Click(new Point(29.2, 20), 0.2, 1);       // the via
        Assert.Empty(B(board).Vias);
        Assert.Equal(2, B(board).Wires.Count);
    }

    [Fact]
    public void Connected_copper_goes_up_to_the_pads_and_on_one_layer_keeps_the_via_and_the_other_side()
    {
        var (board, editor) = Open();
        Click(editor, RipupMode.ConnectedLayer, 19, 20);
        Assert.Equal([16], B(board).Wires.Select(w => w.Layer));
        Assert.Single(B(board).Vias);
        editor.Undo();
        Click(editor, RipupMode.Connected, 19, 20);
        Assert.Empty(B(board).Wires);
        Assert.Empty(B(board).Vias);
    }

    [Fact]
    public void Between_two_parts_takes_the_tracks_joining_them()
    {
        var (board, editor) = Open();
        editor.RipupMode = RipupMode.Between;
        editor.StartRipup();
        editor.Tool!.Click(new Point(10, 10), 0.2, 1);           // R1
        Assert.Contains("R1", editor.Tool.Prompt);
        editor.Tool.Click(new Point(30, 10), 0.2, 1);            // R2
        Assert.Empty(B(board).Wires);
        Assert.Empty(B(board).Vias);
    }

    [Fact]
    public void Right_click_goes_through_the_modes()
    {
        var (_, editor) = Open();
        editor.RipupMode = RipupMode.Default;
        editor.StartRipup();
        var seen = new List<RipupMode>();
        for (var i = 0; i < 5; i++)
        {
            editor.Tool!.RightClick(new Point(0, 0));
            seen.Add(editor.RipupMode);
        }
        Assert.Equal([RipupMode.Signal, RipupMode.Connected, RipupMode.ConnectedLayer, RipupMode.Between, RipupMode.Default], seen);
    }

    [Fact]
    public void Named_forms_take_signals_all_but_some_all_and_polygons()
    {
        var (board, editor) = Open();
        Assert.Contains("1 signal(s)", editor.Execute("RIPUP ! A"));
        Assert.Empty(B(board).Wires);
        editor.Undo();
        editor.Execute("RIPUP b*");                               // wildcards, any case
        Assert.Empty(B(board).Wires);
        editor.Undo();
        editor.Execute("RIPUP ;");
        Assert.All(board.Signals, s => Assert.Empty(s.Wires));
        editor.Undo();
        Assert.Throws<CommandException>(() => editor.Execute("RIPUP NOSUCH"));

        // RIPUP @: a poured polygon goes back to its outline; its tracks stay.
        var polygon = new Polygon { Vertices = [new(0, 0), new(5, 0), new(5, 5)], Layer = 1, Width = 0.2 };
        B(board).Polygons.Add(polygon);
        board.Poured[polygon] = [];
        Assert.Contains("1 polygon", editor.Execute("RIPUP @ B"));
        Assert.False(board.Poured.ContainsKey(polygon));
        Assert.Equal(3, B(board).Wires.Count);
        editor.Undo();
        Assert.True(board.Poured.ContainsKey(polygon));
        Assert.Contains("1 polygon", editor.Execute("RIPUP @ ;"));
    }
}
