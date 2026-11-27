using System.Text;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class InfoTests
{
    private readonly Editor _editor = new();

    public InfoTests()
    {
        _editor.Load(EagleSchematicReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(EagleSchematicReaderTests.Sample))), null);
    }

    [Fact]
    public void Info_on_a_part_renames_it_and_changes_its_value_as_one_step()
    {
        ObjectInfo? shown = null;
        _editor.InfoRequested += info => shown = info;
        CommandExecutor.Execute(_editor, CommandParser.Parse("INFO R1;")[0]);
        Assert.Equal("Part R1", shown!.Title);

        var name = shown.Fields.Single(f => f.Name == "Name");
        var value = shown.Fields.Single(f => f.Name == "Value");
        CommandExecutor.ApplyInfo(_editor, [(name, "R7"), (value, "22k")]);
        Assert.Equal("22k", _editor.Schematic.Parts["R7"].Value);

        _editor.Undo();
        Assert.Equal("10k", _editor.Schematic.Parts["R1"].Value);
    }

    [Fact]
    public void Info_on_a_net_wire_shows_the_net_and_changes_its_width()
    {
        var wire = _editor.Sheet.Nets.Single().Wires.Single();
        var info = CommandExecutor.InfoAt(_editor, new Point(50.8, 35), 0.5)!;
        Assert.Equal("Net VCC", info.Title);
        Assert.Contains("R1.2", info.Fields.Single(f => f.Name == "Pins").Value);

        CommandExecutor.ApplyInfo(_editor, [(info.Fields.Single(f => f.Name == "Width (mm)"), "0.4")]);
        Assert.Equal(0.4, wire.Width, 6);
        Assert.Throws<CommandException>(() => CommandExecutor.ApplyInfo(_editor, [(info.Fields.Single(f => f.Name == "Width (mm)"), "wide")]));
    }
}
