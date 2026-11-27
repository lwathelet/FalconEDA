using FalconEDA.Commands;
using FalconEDA.Core;

namespace FalconEDA.Tests;

public class ErcTests
{
    private readonly Schematic _schematic = new();
    private readonly Sheet _sheet;

    public ErcTests()
    {
        _sheet = _schematic.AddSheet();
        var library = new Library { Name = "test" };
        // A buffer: input A at (-5 0), output Y at (5 0), power VCC at (0 5).
        var buffer = new Symbol { Name = "BUF" };
        buffer.Pins.Add(new Pin { Name = "A", Position = new Point(-5, 0), Direction = "in" });
        buffer.Pins.Add(new Pin { Name = "Y", Position = new Point(5, 0), Direction = "out" });
        buffer.Pins.Add(new Pin { Name = "VCC", Position = new Point(0, 5), Direction = "pwr" });
        library.Symbols[buffer.Name] = buffer;
        var supply = new Symbol { Name = "VCC" };
        supply.Pins.Add(new Pin { Name = "VCC", Position = new Point(0, 0), Direction = "sup" });
        library.Symbols[supply.Name] = supply;

        foreach (var (name, symbol) in new[] { ("BUF", "BUF"), ("VCC", "VCC") })
        {
            var set = new DeviceSet { Name = name };
            set.Gates["G$1"] = new Gate { Name = "G$1", Symbol = symbol };
            set.Devices[""] = new Device { Name = "" };
            library.DeviceSets[name] = set;
        }
        _schematic.Libraries[Library.Key("test", "")] = library;
    }

    private void Place(string part, string deviceSet, Point at)
    {
        _schematic.Parts[part] = new Part { Name = part, LibraryKey = "test", DeviceSet = deviceSet };
        _sheet.Instances.Add(new Instance { Part = part, Gate = "G$1", Position = at });
    }

    private void Wire(string name, params PinRef[] pins)
    {
        var net = new Net { Name = name };
        var y = 100 + 10 * _sheet.Nets.Count;
        net.Wires.Add(new Wire { From = new Point(100, y), To = new Point(110, y), Width = 0.1524, Layer = 91 });
        net.PinRefs.AddRange(pins);
        _sheet.Nets.Add(net);
    }

    private static PinRef P(string part, string pin) => new(part, "G$1", pin);

    [Fact]
    public void Unconnected_inputs_and_outputs_driving_each_other_are_errors()
    {
        Place("U1", "BUF", new Point(0, 0));
        Place("U2", "BUF", new Point(0, 20));
        Wire("N1", P("U1", "Y"), P("U2", "Y"));

        var issues = Erc.Check(_schematic);

        Assert.Contains(issues, i => i.Severity == ErcSeverity.Error && i.Message.Contains("outputs drive each other"));
        Assert.Contains(issues, i => i.Severity == ErcSeverity.Error && i.Message == "Input pin U1.A is not connected");
        Assert.Equal(new Point(-5, 0), issues.First(i => i.Message == "Input pin U1.A is not connected").Location);
    }

    [Fact]
    public void Power_pins_need_a_supply_and_a_supply_symbol_satisfies_them()
    {
        Place("U1", "BUF", new Point(0, 0));
        Place("U2", "BUF", new Point(0, 20));
        Wire("N1", P("U1", "Y"), P("U2", "A"));
        Wire("N2", P("U2", "Y"), P("U1", "A"));

        Assert.Contains(Erc.Check(_schematic), i => i.Message.StartsWith("Net VCC: power pins"));

        Place("SUP1", "VCC", new Point(40, 40));
        Wire("VCC", P("SUP1", "VCC"));
        Assert.Empty(Erc.Check(_schematic));
    }

    [Fact]
    public void A_net_with_one_pin_and_a_pin_lying_on_a_net_are_warnings()
    {
        Place("U1", "BUF", new Point(0, 0));
        Wire("N1", P("U1", "Y"));
        var other = new Net { Name = "N2" };
        other.Wires.Add(new Wire { From = new Point(-10, 0), To = new Point(-5, 0), Width = 0.1524, Layer = 91 });
        _sheet.Nets.Add(other);

        var issues = Erc.Check(_schematic);

        Assert.Contains(issues, i => i.Severity == ErcSeverity.Warning && i.Message == "Net N1 has only one pin (U1.Y)");
        Assert.Contains(issues, i => i.Message == "Pin U1.A lies on net N2 but is not connected to it");
    }

    [Fact]
    public void Approved_findings_are_listed_last_and_kept_in_the_file_next_to_eagles()
    {
        var schematic = FalconEDA.IO.EagleSchematicReader.Read(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
            EagleSchematicReaderTests.Sample.Replace("</sheets>", "</sheets><errors><approved hash=\"113,1,1,1,X,,,,,\"/></errors>"))));
        Assert.Equal(["113,1,1,1,X,,,,,"], schematic.ApprovedErc);

        var issue = new ErcIssue(ErcSeverity.Warning, "Net N1 has only one pin (U1.Y)", 0, new Point(0, 0));
        Erc.SetApproved(schematic, issue, true);
        using var stream = new MemoryStream();
        FalconEDA.IO.EagleSchematicWriter.Write(schematic, stream);
        stream.Position = 0;
        var reloaded = FalconEDA.IO.EagleSchematicReader.Read(stream);
        Assert.Equal(["113,1,1,1,X,,,,,", "FalconEDA,Net N1 has only one pin (U1.Y)"], reloaded.ApprovedErc);

        Place("U1", "BUF", new Point(0, 0));
        Wire("N1", P("U1", "Y"));
        Erc.SetApproved(_schematic, issue, true);
        var issues = Erc.Check(_schematic);
        Assert.True(issues[^1].Approved);
        Assert.Equal(issue.Message, issues[^1].Message);
        Assert.All(issues.SkipLast(1), i => Assert.False(i.Approved));
    }

    [Fact]
    public void Net_names_over_pins_or_other_names_and_too_small_net_names_are_warnings()
    {
        Place("U1", "BUF", new Point(0, 0));
        Place("U2", "BUF", new Point(0, 20));
        Wire("N1", P("U1", "Y"), P("U2", "A"));
        Wire("N2", P("U2", "Y"), P("U1", "A"));
        Place("SUP1", "VCC", new Point(40, 40));
        Wire("VCC", P("SUP1", "VCC"));
        Assert.Empty(Erc.Check(_schematic));

        // On top of U1's input pin, and a tiny one far away.
        _sheet.Nets.First(n => n.Name == "N2").Labels.Add(new Label { Position = new Point(-6, -0.3) });
        _sheet.Nets.First(n => n.Name == "N1").Labels.Add(new Label { Position = new Point(100, 60), Size = 0.8 });

        var issues = Erc.Check(_schematic);

        Assert.Contains(issues, i => i.Message.StartsWith("Net name N2 ") && (i.Message.Contains("U1") || i.Message.Contains("overlaps")));
        Assert.Contains(issues, i => i.Message.StartsWith("Net name N1 is too small to read"));
        Assert.Equal(2, issues.Count);
    }

    [Fact]
    public void The_erc_command_reports_and_selecting_a_finding_marks_it()
    {
        var editor = new Editor();
        Place("U1", "BUF", new Point(0, 0));
        editor.Load(_schematic, null);
        IReadOnlyList<ErcIssue>? reported = null;
        editor.ErcResultsReady += issues => reported = issues;

        var status = CommandExecutor.Execute(editor, CommandParser.Parse("ERC;")[0]);

        Assert.StartsWith("ERC: 1 error(s)", status);
        Assert.NotNull(reported);
        editor.ShowPoint(reported![0].Sheet, reported[0].Location);
        Assert.Equal(new Point(-5, 0), editor.Marker);
        editor.ClearHighlight();
        Assert.Null(editor.Marker);
    }
}
