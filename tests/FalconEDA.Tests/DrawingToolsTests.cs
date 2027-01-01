using System.Text;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class DrawingToolsTests
{
    private readonly Editor _editor = new();

    public DrawingToolsTests()
    {
        _editor.Load(EagleSchematicReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(EagleSchematicReaderTests.Sample))), null);
        Run("GRID MM 1;");
    }

    private void Run(string text)
    {
        foreach (var command in CommandParser.Parse(text))
            CommandExecutor.Execute(_editor, command);
    }

    private Schematic Reload()
    {
        using var stream = new MemoryStream();
        EagleSchematicWriter.Write(_editor.Schematic, stream);
        stream.Position = 0;
        return EagleSchematicReader.Read(stream);
    }

    [Fact]
    public void Circles_rectangles_polygons_texts_and_arcs_are_drawn_and_saved()
    {
        Run("CIRCLE (0 0) (3 4);");
        Run("RECT (10 10) (5 2);");
        Run("POLYGON (0 0) (10 0) (5 8);");
        Run("ARC (0 0) (10 0) (5 5);");
        Run("TEXT 'Hello';");
        _editor.Tool!.Click(new Point(20, 20), 0, 1);

        var plain = Reload().Sheets[0].Plain;
        Assert.Equal(5, Assert.Single(plain.Circles).Radius, 6);
        Assert.Equal(new Point(5, 2), Assert.Single(plain.Rectangles).Min);
        Assert.Equal(3, Assert.Single(plain.Polygons).Vertices.Count);
        Assert.Equal("Hello", Assert.Single(plain.Texts).Value);
        Assert.Equal(-180, Assert.Single(plain.Wires, w => w.Curve != 0).Curve, 3);
    }

    [Fact]
    public void Drawn_shapes_can_be_undone_and_deleted()
    {
        Run("CIRCLE (0 0) (3 4);");
        Run("UNDO;");
        Assert.Empty(_editor.Sheet.Plain.Circles);

        Run("RECT (10 10) (5 2); DELETE;");
        _editor.Tool!.Click(new Point(7, 5), 0.5, 1);
        Assert.Empty(_editor.Sheet.Plain.Rectangles);
    }

    [Fact]
    public void Split_bends_a_wire_at_the_click_and_the_corner_follows_the_mouse()
    {
        Run("NET (0 -20) (20 -20);");
        _editor.Bend = WireBend.Direct;
        Run("SPLIT;");

        _editor.Tool!.Click(new Point(10, -20), 0.5, 1);
        _editor.Tool!.Move(new Point(10, -15));
        _editor.Tool!.Click(new Point(10, -15), 0.5, 1);

        var net = Assert.Single(_editor.Sheet.Nets, n => n.Wires.Any(w => w.From == new Point(0, -20)));
        Assert.Equal(2, net.Wires.Count);
        Assert.Contains(net.Wires, w => w.To == new Point(10, -15));
        Assert.Contains(net.Wires, w => w.From == new Point(10, -15) && w.To == new Point(20, -20));
        Assert.IsType<SplitTool>(_editor.Tool);
    }

    [Fact]
    public void Split_bends_both_halves_the_way_wires_bend()
    {
        Run("NET (0 0) (20 0);");
        _editor.Bend = WireBend.HorizontalThenVertical;
        Run("SPLIT;");
        _editor.Tool!.Click(new Point(10, 0), 0.5, 1);
        _editor.Tool!.Move(new Point(15, 10));
        _editor.Tool!.Click(new Point(15, 10), 0.5, 1);

        var net = _editor.Sheet.Nets.Single(n => n.Name == "N$1");
        Assert.All(net.Wires, w => Assert.True(w.From.X == w.To.X || w.From.Y == w.To.Y));
        Assert.Contains(net.Wires, w => w.To == new Point(15, 10));
        Assert.Contains(net.Wires, w => w.To == new Point(20, 0));
    }

    [Fact]
    public void Attribute_sets_and_deletes_an_attribute_of_the_part()
    {
        Run("ATTRIBUTE R1 TOLERANCE '1%';");
        Assert.Equal("1%", _editor.Schematic.Parts["R1"].Attributes["TOLERANCE"]);
        Assert.Equal("1%", Reload().Parts["R1"].Attributes["TOLERANCE"]);

        Run("ATTRIBUTE R1 TOLERANCE DELETE;");
        Assert.False(_editor.Schematic.Parts["R1"].Attributes.ContainsKey("TOLERANCE"));

        Run("UNDO;");
        Assert.Equal("1%", _editor.Schematic.Parts["R1"].Attributes["TOLERANCE"]);
    }

    [Fact]
    public void Reposition_puts_a_moved_name_back()
    {
        var instance = _editor.Sheet.Instances[0];
        _editor.Sheet.Smash(instance, true);
        var name = instance.Attributes.First(a => a.Name == "NAME");
        var home = name.Position;
        name.Position = new Point(99, 99);

        Run("REPOSITION R1;");

        Assert.Equal(home, instance.Attributes.First(a => a.Name == "NAME").Position);
    }

    [Fact]
    public void Paint_copies_the_width_and_style_of_one_line_to_another()
    {
        Run("WIRE 0.5 (0 30) (10 30);");
        Run("WIRE (0 40) (10 40);");
        _editor.Sheet.Wires.First(w => w.From == new Point(0, 30)).Style = "longdash";

        Run("PAINT;");
        _editor.Tool!.Click(new Point(5, 30), 0.5, 1);
        _editor.Tool!.Click(new Point(5, 40), 0.5, 1);

        var target = _editor.Sheet.Wires.First(w => w.From == new Point(0, 40));
        Assert.Equal(0.5, target.Width, 6);
        Assert.Equal("longdash", target.Style);
        var saved = Reload().Sheets[0].Plain.Wires.First(w => w.From == new Point(0, 40));
        Assert.Equal("longdash", saved.Style);
    }

    [Fact]
    public void Invoke_on_a_part_with_one_gate_says_so()
    {
        Assert.Contains("only one gate", CommandExecutor.Execute(_editor, CommandParser.Parse("INVOKE R1;")[0]));
    }

    [Fact]
    public void Description_sets_the_sheet_description_saves_it_and_undoes()
    {
        var before = _editor.Sheet.Description;
        Run("DESCRIPTION 'POWER SUPPLY';");
        Assert.Equal("POWER SUPPLY", _editor.Sheet.Title);
        Assert.Equal("POWER SUPPLY", Reload().Sheets[0].Description);

        CommandExecutor.SetDescriptions(_editor, "<b>Board</b> &amp; more", null);
        Assert.Equal("<b>Board</b> &amp; more", Reload().Description);
        Assert.Equal("Board & more", Schematic.PlainDescription(_editor.Schematic.Description));

        Run("UNDO; UNDO;");
        Assert.Equal(before, _editor.Sheet.Description);
        Assert.Equal("", _editor.Schematic.Description);
    }

    [Fact]
    public void The_arc_through_a_point_has_eagles_curve()
    {
        Assert.Equal(-180, GeometryMath.ArcCurve(new Point(0, 0), new Point(2, 0), new Point(1, 1)), 6);
        Assert.Equal(-90, GeometryMath.ArcCurve(new Point(0, 0), new Point(1, 1), new Point(1 - Math.Sqrt(0.5), Math.Sqrt(0.5))), 3);
    }
}
