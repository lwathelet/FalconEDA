using FalconEDA.Commands;
using FalconEDA.Core;

namespace FalconEDA.Tests;

public class CommandExecutorTests
{
    private readonly Editor _editor = new();

    private void Run(string text)
    {
        foreach (var command in CommandParser.Parse(text))
            CommandExecutor.Execute(_editor, command);
    }

    [Fact]
    public void Open_asks_the_app_for_the_library_named_or_a_file_dialog()
    {
        var asked = new List<string?>();
        _editor.OpenLibraryRequested += asked.Add;
        Run("OPEN rcl;");
        Run("OPEN 'C:\\my libs\\parts.lbr';");
        Run("OPEN;");
        Assert.Equal(["rcl", "C:\\my libs\\parts.lbr", null], asked);
    }

    [Fact]
    public void Grid_sets_unit_and_size()
    {
        Run("GRID MM 1;");

        Assert.Equal(Unit.Mm, _editor.Grid.Unit);
        Assert.Equal(1, _editor.Grid.Size);
    }

    [Fact]
    public void Grid_unit_alone_keeps_physical_size()
    {
        Run("GRID MM;");

        Assert.Equal(2.54, _editor.Grid.Size, 9);
    }

    [Fact]
    public void Net_with_coordinates_creates_named_net()
    {
        Run("GRID MM 1; NET (0 0) (10 0) (10 5);");

        var net = Assert.Single(_editor.Sheet.Nets);
        Assert.Equal("N$1", net.Name);
        Assert.Equal(2, net.Wires.Count);
    }

    [Fact]
    public void Net_ending_on_another_net_joins_it_with_a_junction()
    {
        Run("GRID MM 1; NET (0 0) (10 0); NET (5 0) (5 10);");

        var net = Assert.Single(_editor.Sheet.Nets);
        Assert.Equal(new Point(5, 0), Assert.Single(net.FindJunctions()));
        // The dot is stored, so it is drawn and saved.
        Assert.Equal(new Point(5, 0), Assert.Single(net.Junctions));
    }

    [Fact]
    public void Without_auto_junction_a_net_ending_on_another_gets_no_dot()
    {
        _editor.Options.AutoJunction = false;
        Run("GRID MM 1; NET (0 0) (10 0); NET (5 0) (5 10);");

        Assert.Empty(Assert.Single(_editor.Sheet.Nets).Junctions);
    }

    [Fact]
    public void A_net_continuing_from_another_nets_end_gets_no_dot()
    {
        Run("GRID MM 1; NET (0 0) (10 0); NET (10 0) (10 10);");

        Assert.Empty(Assert.Single(_editor.Sheet.Nets).Junctions);
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public void Net_ends_by_itself_on_another_net_only_with_auto_end(bool autoEnd, int wires)
    {
        _editor.Options.AutoEndNet = autoEnd;
        Run("GRID MM 1; NET (0 0) (10 0); NET;");
        _editor.Tool!.Click(new Point(5, 5), 0.5, 1);
        _editor.Tool!.Click(new Point(5, 0), 0.5, 1);

        Assert.Equal(wires, Assert.Single(_editor.Sheet.Nets).Wires.Count);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public void A_corner_moved_back_into_line_leaves_one_wire_when_optimizing(bool optimize, int wires)
    {
        _editor.Options.Optimize = optimize;
        Run("GRID MM 1; NET (0 0) (20 0); SPLIT;");
        _editor.Tool!.Click(new Point(10, 0), 0.5, 1);
        _editor.Tool!.Move(new Point(10, 5));
        _editor.Tool!.Move(new Point(10, 0));
        _editor.Tool!.Click(new Point(10, 0), 0.5, 1);

        var net = Assert.Single(_editor.Sheet.Nets);
        Assert.Equal(wires, net.Wires.Count);
        if (optimize)
            Assert.Equal((new Point(0, 0), new Point(20, 0)), (net.Wires[0].From, net.Wires[0].To));
        // Undo brings back the net as it was before SPLIT.
        _editor.Undo();
        Assert.Single(Assert.Single(_editor.Sheet.Nets).Wires);
    }

    [Fact]
    public void Net_connecting_two_nets_merges_them()
    {
        Run("GRID MM 1; NET (0 0) (10 0); NET (20 0) (30 0); NET (10 0) (20 0);");

        Assert.Single(_editor.Sheet.Nets);
    }

    [Fact]
    public void Separate_nets_get_separate_names()
    {
        Run("GRID MM 1; NET (0 0) (10 0); NET (0 5) (10 5); NET VCC (0 10) (10 10);");

        Assert.Equal(new[] { "N$1", "N$2", "VCC" }, _editor.Sheet.Nets.Select(n => n.Name));
    }

    [Fact]
    public void Delete_removes_nearest_segment()
    {
        Run("GRID MM 1; NET (0 0) (10 0) (10 10); DEL (10 5);");

        var net = Assert.Single(_editor.Sheet.Nets);
        Assert.Single(net.Wires);
    }

    [Fact]
    public void Net_without_coordinates_starts_mouse_tool()
    {
        Run("NET;");

        Assert.IsType<PolylineTool>(_editor.Tool);
    }

    [Fact]
    public void Ambiguous_abbreviation_is_rejected()
    {
        Assert.Throws<CommandException>(() => Run("W (0 0);"));
    }

    [Fact]
    public void Unknown_command_is_rejected()
    {
        Assert.Throws<CommandException>(() => Run("FOO;"));
    }
}
