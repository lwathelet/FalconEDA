using System.Text;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class PatternTests
{
    [Fact]
    public void A_linear_pattern_copies_a_part_with_new_names_as_one_step()
    {
        var editor = new Editor();
        editor.Load(EagleSchematicReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(EagleSchematicReaderTests.Sample))), null);
        foreach (var command in CommandParser.Parse("GRID MM 1; PATTERN LINEAR 3 10 0;"))
            CommandExecutor.Execute(editor, command);
        var r1 = editor.Sheet.Instances.Single().Position;
        editor.Tool!.Click(r1, 0.5, 1);
        editor.Tool!.Click(new Point(100, 25), 0.5, 1);

        Assert.Equal(["R1", "R2", "R3", "R4"], editor.Schematic.Parts.Keys.Order(NaturalOrder.Instance));
        Assert.Equal([100.0, 110, 120], editor.Sheet.Instances.Where(i => i.Part != "R1").Select(i => i.Position.X).Order());
        editor.Undo();
        Assert.Single(editor.Schematic.Parts);
    }

    [Fact]
    public void A_circular_pattern_places_pads_round_the_centre_turned_with_it()
    {
        var library = LibraryDocument.New();
        library.AddPackage("RING");
        var editor = new Editor();
        editor.Load(library.OpenPackage("RING"), null);
        foreach (var command in CommandParser.Parse("GRID MM 1; PAD (10 0); PATTERN CIRCULAR 4 90;"))
            CommandExecutor.Execute(editor, command);
        editor.Tool!.Click(new Point(10, 0), 0.5, 1);
        editor.Tool!.Click(new Point(0, 0), 0.5, 1);
        editor.Tool!.Click(new Point(20, 0), 0.5, 1);

        var copies = editor.Sheet.Pads.Where(p => p.Name != "1").OrderBy(p => p.Name).ToList();
        Assert.Equal(["2", "3", "4", "5"], copies.Select(p => p.Name));
        Assert.Equal([(20.0, 0.0), (0.0, 20.0), (-20.0, 0.0), (0.0, -20.0)], copies.Select(p => (Math.Round(p.Position.X, 6) + 0, Math.Round(p.Position.Y, 6) + 0)));
        Assert.Equal(90, copies[1].Rotation.Angle, 6);
    }
}
