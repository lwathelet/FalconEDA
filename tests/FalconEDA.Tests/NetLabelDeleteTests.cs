using FalconEDA.Commands;
using FalconEDA.Core;

namespace FalconEDA.Tests;

public class NetLabelDeleteTests
{
    private readonly Editor _editor = new();

    public NetLabelDeleteTests()
    {
        var schematic = new Schematic();
        schematic.AddSheet();
        _editor.Load(schematic, null);
        Run("GRID MM 1;");
    }

    private void Run(string text)
    {
        foreach (var command in CommandParser.Parse(text))
            CommandExecutor.Execute(_editor, command);
    }

    private Net Net(string name, params Point[] points)
    {
        var net = _editor.Sheet.AddNet(points, name: name);
        return net;
    }

    [Fact]
    public void Deleting_the_wire_a_label_is_on_deletes_the_label()
    {
        var net = Net("SDA", new Point(0, 0), new Point(10, 0));
        net.Labels.Add(new Label { Position = new Point(5, 0) });

        Run("DELETE;");
        _editor.Tool!.Click(new Point(5, 0), 0.5, 1);

        Assert.DoesNotContain(_editor.Sheet.Nets, n => n.Labels.Count > 0);
    }

    [Fact]
    public void A_label_stays_while_its_segment_has_wires_and_goes_with_the_last_one()
    {
        var net = Net("SCL", new Point(0, 0), new Point(10, 0), new Point(10, 10));
        net.Labels.Add(new Label { Position = new Point(2, 0) });

        Run("DELETE;");
        _editor.Tool!.Click(new Point(10, 5), 0.5, 1);
        Assert.Single(_editor.Sheet.Nets.Single(n => n.Name == "SCL").Labels);

        _editor.Tool!.Click(new Point(5, 0), 0.5, 1);
        Assert.DoesNotContain(_editor.Sheet.Nets, n => n.Labels.Count > 0);
    }

    [Fact]
    public void Deleting_another_segment_of_the_net_keeps_the_label()
    {
        var net = Net("RX", new Point(0, 0), new Point(10, 0));
        net.Wires.Add(new Wire { From = new Point(0, 20), To = new Point(10, 20), Width = Sheet.DefaultNetWidth, Layer = Sheet.NetLayer });
        net.Labels.Add(new Label { Position = new Point(5, 0) });

        Run("DELETE;");
        _editor.Tool!.Click(new Point(5, 20), 0.5, 1);

        Assert.Single(_editor.Sheet.Nets.Single(n => n.Name == "RX").Labels);
        Run("UNDO;");
        Assert.Equal(2, _editor.Sheet.Nets.Single(n => n.Name == "RX").Wires.Count);
    }
}
