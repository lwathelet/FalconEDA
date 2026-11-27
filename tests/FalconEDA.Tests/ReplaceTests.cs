using System.Text;
using System.Xml.Linq;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class ReplaceTests
{
    private const string OtherLibrary = """
        <library name="other">
        <packages>
        <package name="R0603"><smd name="1" x="-0.8" y="0" dx="0.8" dy="0.8" layer="1"/><smd name="2" x="0.8" y="0" dx="0.8" dy="0.8" layer="1"/></package>
        </packages>
        <symbols>
        <symbol name="RES">
        <wire x1="-2.54" y1="-1" x2="2.54" y2="-1" width="0.254" layer="94"/>
        <pin name="A" x="-5.08" y="0" visible="off" length="short" direction="pas"/>
        <pin name="B" x="5.08" y="0" visible="off" length="short" direction="pas" rot="R180"/>
        </symbol>
        </symbols>
        <devicesets>
        <deviceset name="RES" prefix="R" uservalue="yes">
        <gates><gate name="G$1" symbol="RES" x="0" y="0"/></gates>
        <devices><device name="0603" package="R0603">
        <connects><connect gate="G$1" pin="A" pad="1"/><connect gate="G$1" pin="B" pad="2"/></connects>
        <technologies><technology name=""/></technologies>
        </device></devices>
        </deviceset>
        </devicesets>
        </library>
        """;

    private static Schematic Read(Stream stream) => EagleSchematicReader.Read(stream);

    [Fact]
    public void A_replaced_part_keeps_name_value_place_and_its_connection_by_position()
    {
        var schematic = Read(new MemoryStream(Encoding.UTF8.GetBytes(EagleSchematicReaderTests.Sample)));
        var library = EagleSchematicReader.ReadLibrary(XElement.Parse(OtherLibrary));
        var editor = new Editor();
        editor.Load(schematic, null);
        var position = editor.Sheet.Instances[0].Position;

        editor.Checkpoint(allSheets: true);
        var lost = schematic.ReplaceDevice("R1", library, library.DeviceSets["RES"], "0603", "");

        Assert.Empty(lost);
        var part = schematic.Parts["R1"];
        Assert.Equal(("RES", "0603", "10k"), (part.DeviceSet, part.Device, part.Value));
        Assert.Equal(position, editor.Sheet.Instances.Single().Position);
        // Pin 2 sat where the new pin B is.
        Assert.Contains(new PinRef("R1", "G$1", "B"), editor.Sheet.Nets.Single().PinRefs);

        using var stream = new MemoryStream();
        EagleSchematicWriter.Write(schematic, stream);
        stream.Position = 0;
        var saved = Read(stream);
        Assert.Equal("RES", Assert.Single(saved.Parts).Value.DeviceSet);
        Assert.Contains(new PinRef("R1", "G$1", "B"), saved.Sheets[0].Nets.Single().PinRefs);
        Assert.Contains(saved.Libraries.Values, l => l.Packages.ContainsKey("R0603"));

        editor.Undo();
        Assert.Equal("R", schematic.Parts["R1"].DeviceSet);
        Assert.Contains(new PinRef("R1", "G$1", "2"), editor.Sheet.Nets.Single().PinRefs);
    }

    [Fact]
    public void Replace_without_a_device_asks_for_one()
    {
        var editor = new Editor();
        editor.Load(Read(new MemoryStream(Encoding.UTF8.GetBytes(EagleSchematicReaderTests.Sample))), null);
        var asked = false;
        editor.ReplaceDialogRequested += () => asked = true;
        CommandExecutor.Execute(editor, CommandParser.Parse("REPLACE;")[0]);
        Assert.True(asked);
    }
}
