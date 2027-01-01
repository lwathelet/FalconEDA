using System.Text;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class NetOptionsAndSheetsTests
{
    private readonly Editor _editor = new();

    public NetOptionsAndSheetsTests()
    {
        _editor.Load(ReadSample(), null);
        Run("GRID MM 1;");
    }

    private static Schematic ReadSample() =>
        EagleSchematicReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(EagleSchematicReaderTests.Sample)));

    private void Run(string text)
    {
        foreach (var command in CommandParser.Parse(text))
            CommandExecutor.Execute(_editor, command);
    }

    private static Schematic Reload(Schematic schematic)
    {
        using var stream = new MemoryStream();
        EagleSchematicWriter.Write(schematic, stream);
        stream.Position = 0;
        return EagleSchematicReader.Read(stream);
    }

    [Theory]
    [InlineData(WireBend.HorizontalThenVertical, 10, 0)]
    [InlineData(WireBend.VerticalThenHorizontal, 0, 5)]
    [InlineData(WireBend.StraightThen45, 5, 0)]
    [InlineData(WireBend.Diagonal45ThenStraight, 5, 5)]
    public void A_bend_has_its_corner_where_eagle_puts_it(WireBend bend, double cornerX, double cornerY)
    {
        var pieces = WireRouting.Route(new Point(0, 0), new Point(10, 5), bend);

        Assert.Equal(2, pieces.Count);
        Assert.Equal(new Point(cornerX, cornerY), pieces[0].To);
        Assert.Equal(new Point(10, 5), pieces[1].To);
    }

    [Fact]
    public void Direct_is_one_straight_piece()
    {
        var piece = Assert.Single(WireRouting.Route(new Point(0, 0), new Point(10, 5), WireBend.Direct));
        Assert.Equal(0, piece.Curve);
    }

    [Fact]
    public void Quarter_circle_is_a_straight_piece_and_a_90_degree_arc()
    {
        var pieces = WireRouting.Route(new Point(0, 0), new Point(10, 5), WireBend.QuarterCircle);

        Assert.Equal(2, pieces.Count);
        Assert.Equal(new Point(5, 0), pieces[0].To);
        Assert.Equal(90, pieces[1].Curve);
    }

    [Theory]
    [InlineData(MiterStyle.Round, 90)]
    [InlineData(MiterStyle.Straight, 0)]
    public void A_corner_radius_cuts_the_corner(MiterStyle miter, double curve)
    {
        var pieces = WireRouting.Route(new Point(0, 0), new Point(10, 10), WireBend.HorizontalThenVertical, 2, miter);

        Assert.Equal(3, pieces.Count);
        Assert.Equal(new Point(8, 0), pieces[0].To);
        Assert.Equal(new Point(10, 2), pieces[1].To);
        Assert.Equal(curve, pieces[1].Curve);
    }

    [Fact]
    public void Net_tool_draws_with_the_bend_style_and_class_set()
    {
        _editor.Schematic.NetClasses.Add(new NetClass(1, "power"));
        _editor.NetClass = 1;
        _editor.LineStyle = "longdash";
        Run("SET WIRE_BEND 0;");
        Run("NET;");
        var tool = _editor.Tool!;

        tool.Click(new Point(-20, -20), 0, 1);
        tool.Click(new Point(-10, -15), 0, 1);
        tool.Click(new Point(-10, -15), 0, 2);

        var net = Assert.Single(_editor.Sheet.Nets, n => n.Wires.Any(w => w.From == new Point(-20, -20)));
        Assert.Equal(1, net.Class);
        Assert.Equal(new Point(-10, -20), net.Wires[0].To);
        Assert.All(net.Wires, w => Assert.Equal("longdash", w.Style));
    }

    [Fact]
    public void Right_click_puts_the_corner_the_other_way_round()
    {
        Run("SET WIRE_BEND 0;");
        Run("NET;");

        _editor.Tool!.RightClick(new Point(0, 0));
        Assert.Equal(WireBend.VerticalThenHorizontal, _editor.Bend);
        _editor.Tool!.RightClick(new Point(0, 0));
        Assert.Equal(WireBend.HorizontalThenVertical, _editor.Bend);
    }

    [Fact]
    public void Display_shows_and_hides_layers()
    {
        Run("DISPLAY NONE 91 94;");
        Assert.Equal([91, 94], _editor.Schematic.Layers.Where(l => l.Visible).Select(l => l.Number).Order());

        Run("DISPLAY ALL -94;");
        Assert.False(_editor.Schematic.Layers.Single(l => l.Number == 94).Visible);
        Assert.True(_editor.Schematic.Layers.Single(l => l.Number == 91).Visible);
    }

    [Fact]
    public void Edit_after_the_last_sheet_adds_one_and_it_is_saved()
    {
        Run("EDIT .s2;");

        Assert.Equal(1, _editor.SheetIndex);
        Assert.Equal(2, Reload(_editor.Schematic).Sheets.Count);
    }

    [Fact]
    public void Remove_takes_the_sheet_and_the_parts_only_on_it()
    {
        Run("EDIT .s2;");
        Run("REMOVE .s1;");

        Assert.Single(_editor.Schematic.Sheets);
        Assert.Empty(_editor.Schematic.Parts);
        var reloaded = Reload(_editor.Schematic);
        Assert.Single(reloaded.Sheets);
        Assert.Empty(reloaded.Sheets[0].Instances);
        Assert.Empty(reloaded.Parts);
    }

    [Fact]
    public void Adding_and_removing_a_sheet_leaves_the_file_as_it_was()
    {
        var original = ReadSample();
        using var before = new MemoryStream();
        EagleSchematicWriter.Write(original, before);

        Run("EDIT .s2;");
        Run("REMOVE .s2;");
        _editor.Schematic.PartsModified = false;
        using var after = new MemoryStream();
        EagleSchematicWriter.Write(_editor.Schematic, after);

        Assert.Equal(Encoding.UTF8.GetString(before.ToArray()), Encoding.UTF8.GetString(after.ToArray()));
    }

    [Fact]
    public void A_new_schematic_has_eagles_standard_layers()
    {
        var layers = Reload(Schematic.CreateNew()).Layers.ToDictionary(l => l.Number);

        Assert.Equal(64, layers.Count);
        Assert.Equal("tPlace", layers[21].Name);
        Assert.False(layers[1].Visible);
        Assert.False(layers[93].Visible);
        Assert.True(layers[91].Visible);
        Assert.Equal(3, layers[2].Fill);
    }

    [Fact]
    public void The_last_sheet_cannot_be_removed()
    {
        Assert.Throws<CommandException>(() => Run("REMOVE .s1;"));
    }
}
