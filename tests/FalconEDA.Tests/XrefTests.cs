using System.Text;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class XrefTests
{
    [Fact]
    public void Moving_an_xref_label_on_a_wire_end_takes_the_wire_end_along()
    {
        var schematic = EagleSchematicReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(EagleSchematicReaderTests.Sample)));
        var sheet = schematic.Sheets[0];
        var net = new Net { Name = "DEC1" };
        var wire = new Wire { From = new Point(0, 0), To = new Point(10, 0), Width = 0.1524, Layer = 91 };
        net.Wires.Add(wire);
        var label = new Label { Position = new Point(0, 0), Xref = true, Rotation = new Rotation(180, false) };
        net.Labels.Add(label);
        sheet.Nets.Add(net);

        var selection = sheet.SelectForMove(new Point(0, 0), 0.5);

        Assert.Contains(label, selection.Labels);
        Assert.Contains((wire, false), selection.WireEnds);
    }

    [Fact]
    public void An_xref_label_s_target_is_the_sheet_it_names()
    {
        var schematic = EagleSchematicReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(EagleSchematicReaderTests.Sample)));
        foreach (var _ in new[] { 1, 2 })
        {
            var sheet = schematic.AddSheet();
            var net = new Net { Name = "VCC" };
            net.Wires.Add(new Wire { From = new Point(5, 5), To = new Point(10, 5), Width = 0.1524, Layer = 91 });
            sheet.Nets.Add(net);
        }
        Assert.Equal(2, schematic.XrefTarget("VCC", 1, 0)!.Sheet);
        Assert.Equal(0, schematic.XrefTarget("VCC", 1, 180)!.Sheet);
        Assert.Equal(new Point(5, 5), schematic.XrefTarget("VCC", 1, 0)!.At);
    }

    [Fact]
    public void A_label_points_out_of_the_wire_end_it_is_picked_near()
    {
        var net = new Net { Name = "RF_CS" };
        net.Wires.Add(new Wire { From = new Point(0, 0), To = new Point(10, 0), Width = 0.1524, Layer = 91 });
        net.Wires.Add(new Wire { From = new Point(20, 0), To = new Point(20, 10), Width = 0.1524, Layer = 91 });
        Assert.Equal(0, FalconEDA.Commands.LabelTool.AwayFromWireEnd(net, new Point(9, 0)));
        Assert.Equal(180, FalconEDA.Commands.LabelTool.AwayFromWireEnd(net, new Point(1, 0)));
        Assert.Equal(90, FalconEDA.Commands.LabelTool.AwayFromWireEnd(net, new Point(20, 9)));
        Assert.Equal(270, FalconEDA.Commands.LabelTool.AwayFromWireEnd(net, new Point(20, 1)));
    }

    [Fact]
    public void An_xref_label_names_the_next_sheet_of_its_net_the_way_it_points()
    {
        var schematic = EagleSchematicReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(EagleSchematicReaderTests.Sample)));
        foreach (var _ in new[] { 1, 2 })
        {
            var sheet = schematic.AddSheet();
            var net = new Net { Name = "VCC" };
            net.Wires.Add(new Wire { From = new Point(0, 0), To = new Point(10, 0), Width = 0.1524, Layer = 91 });
            sheet.Nets.Add(net);
        }
        schematic.Sheets[0].Nets.Single().Labels.Single().Xref = true;

        Assert.Equal(["1", "2", "3"], schematic.NetPlaces("VCC").Select(p => p.Reference));
        // Pointing right: the next sheet; no frame there, so no column or row ("?", as the format defines).
        var view = SheetView.Build(schematic, 0);
        Assert.Contains(view.Texts, t => t.Value == "VCC/2.??");
        // In a flag (%F): five lines around the text.
        Assert.True(view.Wires.Count(w => w.Layer == schematic.Sheets[0].Nets.Single().Labels.Single().Layer) >= 5);

        // From the last sheet, pointing right there is no next one: it names the one before.
        Assert.Equal(("VCC/2.??", true), schematic.XrefText("VCC", 2, 0));
        // From the middle, pointing left: the sheet before.
        Assert.Equal(("VCC/1.??", true), schematic.XrefText("VCC", 1, 180));
        // On no other sheet: only the name.
        schematic.XrefFormat = "%N/%S";
        Assert.Equal(("GND", false), schematic.XrefText("GND", 0, 0));
    }

    [Fact]
    public void An_xref_label_follows_its_net_to_another_sheet_and_cell_without_being_touched()
    {
        var schematic = new Schematic();
        for (var s = 0; s < 3; s++)
            schematic.AddSheet().Plain.Frames.Add(new Frame { Min = new Point(0, 0), Max = new Point(260, 180), Columns = 6, Rows = 4, Layer = 94 });
        Net Add(int sheet, Point from)
        {
            var net = new Net { Name = "CLK" };
            net.Wires.Add(new Wire { From = from, To = from + new Point(10, 0), Width = 0.1524, Layer = 91 });
            schematic.Sheets[sheet].Nets.Add(net);
            return net;
        }
        var here = Add(0, new Point(20, 90));
        here.Labels.Add(new Label { Position = new Point(30, 90), Xref = true, Layer = 95 });
        var there = Add(1, new Point(10, 170));
        string Shown() => SheetView.Build(schematic, 0).Texts.Single(t => t.Value.StartsWith("CLK")).Value;

        Assert.Equal("CLK/2.1A", Shown());
        // The net moves elsewhere on its sheet: the label names the new cell.
        foreach (var wire in there.Wires)
            (wire.From, wire.To) = (wire.From + new Point(230, -160), wire.To + new Point(230, -160));
        Assert.Equal("CLK/2.6D", Shown());
        // It moves to the third sheet: the label names that sheet.
        schematic.Sheets[1].Nets.Remove(there);
        Add(2, new Point(100, 100));
        Assert.Equal("CLK/3.3B", Shown());
        // It is on no other sheet any more: only the name.
        schematic.Sheets[2].Nets.Clear();
        Assert.Equal("CLK", Shown());
    }

    [Fact]
    public void The_frame_cell_is_column_then_row_from_the_top()
    {
        var schematic = new Schematic();
        var sheet = schematic.AddSheet();
        sheet.Plain.Frames.Add(new Frame { Min = new Point(0, 0), Max = new Point(260, 180), Columns = 6, Rows = 4, Layer = 94 });

        Assert.Equal("1A", schematic.FrameCell(0, new Point(10, 170)));
        Assert.Equal("6D", schematic.FrameCell(0, new Point(250, 10)));
        Assert.Null(schematic.FrameCell(0, new Point(300, 10)));
    }
}
