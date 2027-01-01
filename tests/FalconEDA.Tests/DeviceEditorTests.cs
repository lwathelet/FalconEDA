using FalconEDA.IO;

namespace FalconEDA.Tests;

public class DeviceEditorTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "falcon-dev-" + Guid.NewGuid().ToString("N"));
    private readonly string _path;
    private readonly LibraryDocument _library;

    private const string Text = """
        <?xml version="1.0" encoding="utf-8"?>
        <!DOCTYPE eagle SYSTEM "eagle.dtd">
        <eagle version="9.4.2">
        <drawing>
        <layers>
        <layer number="94" name="Symbols" color="4" fill="1" visible="yes" active="yes"/>
        </layers>
        <library>
        <packages>
        <package name="R0402">
        <smd name="1" x="-0.5" y="0" dx="0.6" dy="0.6" layer="1"/>
        <smd name="2" x="0.5" y="0" dx="0.6" dy="0.6" layer="1"/>
        </package>
        <package name="R0603">
        <smd name="1" x="-0.8" y="0" dx="0.8" dy="0.8" layer="1"/>
        <smd name="2" x="0.8" y="0" dx="0.8" dy="0.8" layer="1"/>
        </package>
        </packages>
        <symbols>
        <symbol name="R">
        <pin name="1" x="-5.08" y="0" length="short" direction="pas"/>
        <pin name="2" x="5.08" y="0" length="short" direction="pas" rot="R180"/>
        </symbol>
        </symbols>
        <devicesets>
        <deviceset name="R-EU_" prefix="R" uservalue="yes">
        <gates>
        <gate name="G$1" symbol="R" x="0" y="0"/>
        </gates>
        <devices>
        <device name="R0402" package="R0402">
        <connects>
        <connect gate="G$1" pin="1" pad="1" route="any"/>
        <connect gate="G$1" pin="2" pad="2"/>
        </connects>
        <technologies>
        <technology name="">
        <attribute name="MNF" value="" constant="no"/>
        <attribute name="PACKAGE" value="R0402"/>
        </technology>
        </technologies>
        </device>
        </devices>
        </deviceset>
        </devicesets>
        </library>
        </drawing>
        </eagle>
        """;

    public DeviceEditorTests()
    {
        Directory.CreateDirectory(_folder);
        _path = Path.Combine(_folder, "a.lbr");
        File.WriteAllText(_path, Text.Replace("\r\n", "\n") + "\n");
        _library = LibraryDocument.Load(_path);
    }

    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public void A_device_is_made_from_scratch_and_is_usable()
    {
        _library.AddDeviceSet("RES");
        _library.SetPrefix("RES", "R");
        _library.SetUserValue("RES", true);
        Assert.Equal("G$1", _library.AddGate("RES", "R"));
        _library.AddVariant("RES", "R0603", "0603");
        _library.SetConnects("RES", "0603", [new ConnectInfo("G$1", "1", "1"), new ConnectInfo("G$1", "2", "2")]);
        _library.Save();

        var device = LibraryDocument.Load(_path).Read().DeviceSets["RES"];
        Assert.Equal(("R", true), (device.Prefix, device.UserValue));
        Assert.Equal("R", device.Gates["G$1"].Symbol);
        Assert.Equal("R0603", device.Devices["0603"].Package);
        Assert.Equal("2", device.Devices["0603"].Connects[("G$1", "2")]);
    }

    [Fact]
    public void A_new_variant_gets_the_technologies_and_unchanged_connections_keep_their_xml()
    {
        _library.AddVariant("R-EU_", "R0603", "R0603");
        var variant = _library.DeviceSet("R-EU_").Variants.Single(v => v.Name == "R0603");
        Assert.Equal("R0603", variant.Technologies.Single().Attributes.Single(a => a.Name == "PACKAGE").Value);
        Assert.Empty(variant.Connects);

        // Only pin 2 changes; pin 1 keeps route="any".
        _library.SetConnects("R-EU_", "R0402", [new ConnectInfo("G$1", "1", "1"), new ConnectInfo("G$1", "2", "1 2")]);
        _library.Save();
        var lines = File.ReadAllLines(_path);
        Assert.Contains("<connect gate=\"G$1\" pin=\"1\" pad=\"1\" route=\"any\"/>", lines);
        Assert.Contains("<connect gate=\"G$1\" pin=\"2\" pad=\"1 2\"/>", lines);
    }

    [Fact]
    public void Technologies_are_added_to_all_variants_and_their_attributes_edited()
    {
        _library.AddVariant("R-EU_", "R0603", "R0603");
        _library.AddTechnology("R-EU_", "10K_");
        Assert.All(_library.DeviceSet("R-EU_").Variants, v => Assert.Contains(v.Technologies, t => t.Name == "10K_"));
        // Typed in small letters, kept in capitals.
        _library.AddTechnology("R-EU_", "1p1_");
        Assert.All(_library.DeviceSet("R-EU_").Variants, v => Assert.Contains(v.Technologies, t => t.Name == "1P1_"));

        _library.SetTechnologyAttributes("R-EU_", "R0402", "10K_",
            [new TechnologyAttribute("MNF", "RC0402-10K", false), new TechnologyAttribute("VAL", "10K", false)]);
        var device = _library.Read().DeviceSets["R-EU_"].Devices["R0402"];
        Assert.Equal("10K", device.Technologies["10K_"]["VAL"]);

        _library.RemoveTechnology("R-EU_", "10K_", ["R0603"]);
        Assert.DoesNotContain(_library.DeviceSet("R-EU_").Variants.Single(v => v.Name == "R0603").Technologies, t => t.Name == "10K_");
    }

    [Fact]
    public void Renaming_a_gate_renames_its_connections_and_everything_can_be_undone()
    {
        _library.RenameGate("R-EU_", "G$1", "A");
        Assert.All(_library.DeviceSet("R-EU_").Variants.Single().Connects, c => Assert.Equal("A", c.Gate));
        _library.ChangeGate("R-EU_", "A", x: 10, swapLevel: 1, addLevel: "must");
        Assert.Equal((10, 1, "must"), (_library.DeviceSet("R-EU_").Gates[0].X, _library.DeviceSet("R-EU_").Gates[0].SwapLevel, _library.DeviceSet("R-EU_").Gates[0].AddLevel));

        _library.Undo();
        _library.Undo();
        _library.Save();
        Assert.Equal(File.ReadAllText(_path), Text.Replace("\r\n", "\n") + "\n");
    }
}
