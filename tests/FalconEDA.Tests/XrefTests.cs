using System.Text;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class XrefTests
{
    [Fact]
    public void An_xref_label_lists_every_other_sheet_of_its_net()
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
        var view = SheetView.Build(schematic, 0);
        Assert.Contains(view.Texts, t => t.Value == "VCC /2,3");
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
