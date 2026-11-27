using System.Text;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class PinoutTests
{
    [Fact]
    public void An_ai_answer_is_read_with_titles_and_fences_skipped()
    {
        var pins = Pinout.ParseAnswer("""
            Here is the list:
            ```
            number;name;side;direction
            1;RA2;left;io
            5;VSS;left;pwr
            26;RE3/VPP/!MCLR;top;in
            17;VDD;right
            ```
            """);

        Assert.Equal(4, pins.Count);
        Assert.Equal(new PinoutPin("26", "RE3/VPP/!MCLR", PinSide.Top, "in"), pins[2]);
        Assert.Equal(("pwr", PinSide.Right), (pins[3].Direction, pins[3].Side));
    }

    [Fact]
    public void Usual_ocr_slips_are_mended_and_supplies_recognised()
    {
        Assert.Equal("VSS", Pinout.Mend("vss"));
        Assert.Equal("CLKIN/OSC1/RA7", Pinout.Mend("CLKlN/OSC1/RA7"));
        Assert.Equal("RB1", Pinout.Mend("RBI"));
        Assert.Equal("RB0", Pinout.Mend("RBO"));
        Assert.Equal("pwr", Pinout.GuessDirection("AVDD"));
        Assert.Equal("nc", Pinout.GuessDirection("NC"));
        Assert.Equal("io", Pinout.GuessDirection("RB7/ICSPDAT"));
    }

    private static OcrWord Word(string text, double x, double y, bool vertical = false) =>
        vertical
            ? new OcrWord(text, new Rect(new Point(x - 6, y - 4 * text.Length), new Point(x + 6, y + 4 * text.Length)), true)
            : new OcrWord(text, new Rect(new Point(x - 4 * text.Length, y - 6), new Point(x + 4 * text.Length, y + 6)), false);

    [Fact]
    public void Words_of_a_drawing_give_the_pins_numbered_round_the_chip_even_with_numbers_missing()
    {
        // Left: names at x 100, numbers at 160 (pin 2's number unread); right: numbers at 300, names at 360;
        // top: vertical names above numbers.
        IReadOnlyList<IReadOnlyList<OcrWord>> lines =
        [
            [Word("RA2", 100, 100), Word("1", 160, 100)],
            [Word("RA3", 100, 120)],
            [Word("vss", 100, 140), Word("3", 160, 140)],
            [Word("4", 300, 140), Word("RB1", 360, 140)],
            [Word("5", 300, 120), Word("RBO", 360, 120)],
            [Word("RA1", 260, 40, vertical: true)],
            [Word("6", 260, 80, vertical: true)],
        ];

        var pins = Pinout.FromWords(lines);

        Assert.Equal(["1 RA2 Left", "2 RA3 Left", "3 VSS Left", "4 RB1 Right", "5 RB0 Right", "6 RA1 Top"],
            pins.Select(p => $"{p.Number} {p.Name} {p.Side}"));
        Assert.Equal("pwr", pins[2].Direction);
    }

    [Fact]
    public void A_symbol_is_made_from_a_pinout_with_repeated_names_numbered()
    {
        var (pins, drawing) = Pinout.MakeSymbol(
        [
            new("1", "RA2", PinSide.Left, "io"), new("2", "VSS", PinSide.Left, "pwr"),
            new("3", "RB0", PinSide.Right, "io"), new("4", "VSS", PinSide.Right, "pwr"), new("5", "RA1", PinSide.Top, "io"),
        ]);

        Assert.Equal(["RA2", "VSS@1", "RB0", "VSS@2", "RA1"], pins.Select(p => p.Name));
        Assert.All(pins, p => Assert.Equal(0, Math.Round(p.Position.X / 2.54, 6) % 1, 6));
        Assert.Equal(0, pins[0].Rotation.Angle);
        Assert.Equal(180, pins[2].Rotation.Angle);
        Assert.Equal(270, pins[4].Rotation.Angle);
        Assert.Equal(4, drawing.Wires.Count);
        Assert.Contains(drawing.Texts, t => t.Value == ">NAME");
    }

    [Fact]
    public void The_symbol_editor_places_a_pinout_as_one_step()
    {
        var library = LibraryDocument.New();
        library.AddSymbol("PIC");
        var editor = new Editor();
        editor.Load(library.OpenSymbol("PIC"), null);

        CommandExecutor.AddPinout(editor, [new("1", "RA2", PinSide.Left, "io"), new("2", "VDD", PinSide.Right, "pwr")]);

        Assert.Equal(2, editor.Sheet.SymbolPins.Count);
        Assert.Equal("pwr", editor.Sheet.SymbolPins.Single(p => p.Name == "VDD").Direction);
        editor.Undo();
        Assert.Empty(editor.Sheet.SymbolPins);
    }

    [Fact]
    public void Dnp_leaves_supply_symbols_alone()
    {
        var editor = new Editor();
        editor.Load(EagleSchematicReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(EagleSchematicReaderTests.Sample))), null);
        var library = editor.Schematic.Libraries.Values.First();
        var supply = new DeviceSet { Name = "GND" };
        supply.Gates["1"] = new Gate { Name = "1", Symbol = library.Symbols.Keys.First() };
        supply.Devices[""] = new Device { Name = "" };
        library.DeviceSets["GND"] = supply;
        editor.Schematic.Parts["GND1"] = new Part { Name = "GND1", LibraryKey = editor.Schematic.Parts["R1"].LibraryKey, DeviceSet = "GND" };
        foreach (var command in CommandParser.Parse("CHANGE DNP ON R1 GND1;"))
            CommandExecutor.Execute(editor, command);

        Assert.True(Values.IsDnp(editor.Schematic.Parts["R1"]));
        Assert.False(Values.IsDnp(editor.Schematic.Parts["GND1"]));
    }
}
