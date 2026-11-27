using FalconEDA.Commands;
using FalconEDA.Core;

namespace FalconEDA.Tests;

public class BomTests
{
    private static Schematic Make()
    {
        var schematic = new Schematic();
        schematic.AddSheet();
        var library = new Library { Name = "rcl" };
        var set = new DeviceSet { Name = "R", UserValue = true };
        set.Gates["G$1"] = new Gate { Name = "G$1", Symbol = "R" };
        var device = new Device { Name = "0402", Package = "R0402" };
        device.Technologies["10K_"] = new Dictionary<string, string> { ["VAL"] = "10K", ["MNF"] = "RC0402-10K", ["REF"] = "001" };
        device.Technologies["1K_"] = new Dictionary<string, string> { ["VAL"] = "1K", ["MNF"] = "RC0402-1K", ["REF"] = "002" };
        set.Devices[device.Name] = device;
        library.DeviceSets[set.Name] = set;
        var frame = new DeviceSet { Name = "FRAME" };
        frame.Devices[""] = new Device { Name = "" };
        library.DeviceSets[frame.Name] = frame;
        schematic.Libraries["rcl"] = library;

        void Part(string name, string technology, string? value = null, params (string, string)[] attributes)
        {
            var part = new Part { Name = name, LibraryKey = "rcl", DeviceSet = name.StartsWith("FRAME") ? "FRAME" : "R", Device = name.StartsWith("FRAME") ? "" : "0402", Technology = technology, Value = value };
            foreach (var (k, v) in attributes)
                part.Attributes[k] = v;
            schematic.Parts[name] = part;
        }
        Part("R10", "10K_", "10K");
        Part("R2", "10K_", "10K");
        Part("R1", "1K_", "1K");
        Part("R3", "10K_", "10K", ("DNP", "yes"));
        Part("R4", "10K_", "10K", ("NO_BOM", "yes"));
        Part("FRAME1", "");
        return schematic;
    }

    [Fact]
    public void Identical_parts_share_a_line_and_frames_and_no_bom_parts_are_left_out()
    {
        var rows = Bom.Build(Make());

        Assert.Equal(3, rows.Count);
        Assert.Equal(["R1"], rows[0].Parts);
        Assert.Equal(["R2", "R10"], rows[1].Parts);
        Assert.Equal(("10K", "R0402", "RC0402-10K", "001"), (rows[1].Value, rows[1].Package, rows[1].Mnf, rows[1].Ref));
        Assert.True(rows[2].Dnp);
        Assert.Equal(["R3"], rows[2].Parts);
        Assert.Equal(2, Bom.Build(Make(), includeDnp: false).Count);
    }

    [Fact]
    public void The_csv_has_a_header_and_quotes_fields_with_separators()
    {
        var csv = Bom.ToCsv(Bom.Build(Make()));
        var lines = csv.Split("\r\n");
        Assert.Equal("Qty;Value;Device;Package;MNF;REF;DNP;Parts", lines[0]);
        Assert.Equal("2;10K;R0402;R0402;RC0402-10K;001;;R2, R10", lines[2]);
    }

    [Fact]
    public void The_bom_command_writes_a_csv_file()
    {
        var editor = new Editor();
        editor.Load(Make(), null);
        var path = Path.Combine(Path.GetTempPath(), $"falcon-bom-{Guid.NewGuid():N}.csv");
        try
        {
            var status = CommandExecutor.Execute(editor, CommandParser.Parse($"BOM '{path}';")[0]);
            Assert.Contains("3 line(s), 4 part(s)", status);
            Assert.StartsWith("Qty;", File.ReadAllText(path).TrimStart('\uFEFF'));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
