using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class MarkTests
{
    [Fact]
    public void Pads_are_placed_round_a_mark_with_polar_coordinates()
    {
        var library = LibraryDocument.New();
        library.AddPackage("RING");
        var editor = new Editor();
        editor.Load(library.OpenPackage("RING"), null);
        foreach (var command in CommandParser.Parse("GRID MM 0.1; MARK (10 0); PAD (P 50 0); PAD (P 50 90); PAD (R 0 -5);"))
            CommandExecutor.Execute(editor, command);

        var pads = editor.Sheet.Pads.Select(p => (Math.Round(p.Position.X, 6), Math.Round(p.Position.Y, 6))).ToList();
        Assert.Equal([(60.0, 0.0), (10.0, 50.0), (10.0, -5.0)], pads);
    }

    [Fact]
    public void Relative_coordinates_need_a_mark_and_mark_off_removes_it()
    {
        var editor = new Editor();
        var schematic = new Schematic();
        schematic.AddSheet();
        editor.Load(schematic, null);
        Assert.Throws<CommandException>(() => CommandExecutor.Execute(editor, CommandParser.Parse("WIRE (R 1 1) (2 2);")[0]));
        CommandExecutor.Execute(editor, CommandParser.Parse("MARK (1 1);")[0]);
        Assert.NotNull(editor.Mark);
        CommandExecutor.Execute(editor, CommandParser.Parse("MARK OFF;")[0]);
        Assert.Null(editor.Mark);
    }
}
