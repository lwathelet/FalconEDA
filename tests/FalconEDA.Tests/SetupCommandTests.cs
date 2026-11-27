using System.Text;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class SetupCommandTests
{
    private readonly Editor _editor = new();

    public SetupCommandTests()
    {
        _editor.Load(EagleSchematicReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(EagleSchematicReaderTests.Sample))), null);
        Run("GRID MM 1;");
    }

    private string Run(string text)
    {
        var said = "";
        foreach (var command in CommandParser.Parse(text))
            said = CommandExecutor.Execute(_editor, command);
        return said;
    }

    private Schematic Reload()
    {
        using var stream = new MemoryStream();
        EagleSchematicWriter.Write(_editor.Schematic, stream);
        stream.Position = 0;
        return EagleSchematicReader.Read(stream);
    }

    [Fact]
    public void Classes_are_defined_picked_and_saved_and_a_used_class_cannot_go()
    {
        Run("CLASS 1 'power' 0.5 0.8; CLASS 1;");
        Assert.Equal(1, _editor.NetClass);
        Assert.Equal(new NetClass(1, "power", 0.5, 0.8), Reload().NetClasses.Single(c => c.Number == 1));

        _editor.Sheet.Nets.Single().Class = 1;
        Assert.Throws<CommandException>(() => CommandExecutor.SetNetClasses(_editor, [new NetClass(0, "default")]));
    }

    [Fact]
    public void Layers_are_picked_renamed_added_and_deleted_when_unused()
    {
        Run("LAYER 94;");
        Assert.Equal(94, _editor.ActiveLayer);
        Run("LAYER 94 'Drawing'; LAYER 120 'Notes';");
        var saved = Reload();
        Assert.Equal("Drawing", saved.Layers.Single(l => l.Number == 94).Name);
        Assert.Equal("Notes", saved.Layers.Single(l => l.Number == 120).Name);

        Run("LAYER -120;");
        Assert.DoesNotContain(Reload().Layers, l => l.Number == 120);
        Assert.Throws<CommandException>(() => Run("LAYER -94;"));
    }

    [Fact]
    public void Assign_takes_eagles_key_names()
    {
        (string? Key, string? Command) asked = default;
        _editor.AssignRequested += (k, c) => asked = (k, c);
        Run("ASSIGN CS+A 'ADD';");
        Assert.Equal(("Shift+Ctrl+A", "ADD"), asked);
        Run("ASSIGN F7 '';");
        Assert.Equal(("F7", ""), asked);
        Assert.Equal("Alt+N", CommandExecutor.KeyName("A+N"));
        Assert.Throws<CommandException>(() => CommandExecutor.KeyName("Q"));
    }
}
