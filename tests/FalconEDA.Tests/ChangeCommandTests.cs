using System.Text;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class ChangeCommandTests
{
    private readonly Editor _editor = new();

    public ChangeCommandTests()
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
    public void Layer_width_and_style_change_on_click_and_are_saved()
    {
        Run("CIRCLE (0 0) (3 4);");
        Run("WIRE (10 10) (20 10);");
        Run("CHANGE LAYER 91;");
        _editor.Tool!.Click(new Point(5, 0), 0.5, 1);
        Run("CHANGE WIDTH 0.5;");
        _editor.Tool!.Click(new Point(15, 10), 0.5, 1);
        Run("CHANGE STYLE LONGDASH;");
        _editor.Tool!.Click(new Point(15, 10), 0.5, 1);

        var plain = Reload().Sheets[0].Plain;
        Assert.Equal(91, Assert.Single(plain.Circles).Layer);
        var wire = Assert.Single(plain.Wires, w => w.From == new Point(10, 10));
        Assert.Equal((0.5, "longdash"), (wire.Width, wire.Style));
    }

    [Fact]
    public void Texts_change_size_text_and_align_with_a_group_and_a_moved_circle_is_saved()
    {
        Run("TEXT 'Hello';");
        _editor.Tool!.Click(new Point(30, 30), 0.5, 1);
        Run("CIRCLE (0 0) (3 4);");
        _editor.SetTool(null);
        _editor.Selection.UnionWith(_editor.Sheet.SelectAll());
        _editor.Checkpoint();
        _editor.Sheet.Move(_editor.Selection, new Point(1, 2));

        Run("CHANGE SIZE 3; CHANGE TEXT 'Bye'; CHANGE ALIGN CENTER;");

        var plain = Reload().Sheets[0].Plain;
        var text = Assert.Single(plain.Texts);
        Assert.Equal(("Bye", 3.0, new Align(HAlign.Center, VAlign.Center)), (text.Value, text.Size, text.Align));
        Assert.Equal(new Point(1, 2), Assert.Single(plain.Circles).Center);
    }

    [Fact]
    public void Net_class_label_xref_and_size_change()
    {
        _editor.Schematic.NetClasses.Add(new NetClass(1, "power"));
        var net = _editor.Sheet.Nets.Single(n => n.Name == "VCC");
        var label = net.Labels.Single();

        Run("CHANGE CLASS 1;");
        _editor.Tool!.Click(net.Wires[0].From, 0.5, 1);
        Run("CHANGE XREF ON;");
        _editor.Tool!.Click(label.Position + new Point(0.5, 0.5), 0.5, 1);
        Run("CHANGE SIZE 2.54;");
        _editor.Tool!.Click(label.Position + new Point(0.5, 0.5), 0.5, 1);

        var saved = Reload().Sheets[0].Nets.Single(n => n.Name == "VCC");
        Assert.Equal(1, saved.Class);
        Assert.True(saved.Labels.Single().Xref);
        Assert.Equal(2.54, saved.Labels.Single().Size, 6);
    }

    [Fact]
    public void Package_and_technology_offer_only_what_the_device_has()
    {
        var instance = _editor.Sheet.Instances[0];
        Run("CHANGE PACKAGE 'NOPE';");
        _editor.Tool!.Click(instance.Position, 0.5, 1);
        Assert.Contains("has no package variant 'NOPE'", _editor.Message ?? "");

        string? asked = null;
        _editor.ChoiceRequested += (_, prompt, _, _) => asked = prompt;
        Run("CHANGE TECHNOLOGY;");
        _editor.Tool!.Click(instance.Position, 0.5, 1);
        Assert.True(asked is not null || (_editor.Message ?? "").Contains("no other technology"));
    }

    [Fact]
    public void An_unknown_property_explains_the_choices()
    {
        var ex = Assert.Throws<CommandException>(() => Run("CHANGE COLOUR RED;"));
        Assert.Contains("LAYER, WIDTH", ex.Message);
    }
}
