using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class SymbolEditorTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "falcon-sym-" + Guid.NewGuid().ToString("N"));
    private readonly string _path;
    private readonly LibraryDocument _library;
    private readonly Editor _editor = new();

    private const string Text = """
        <?xml version="1.0" encoding="utf-8"?>
        <!DOCTYPE eagle SYSTEM "eagle.dtd">
        <eagle version="9.4.2">
        <drawing>
        <layers>
        <layer number="94" name="Symbols" color="4" fill="1" visible="yes" active="yes"/>
        <layer number="95" name="Names" color="7" fill="1" visible="yes" active="yes"/>
        <layer number="96" name="Values" color="7" fill="1" visible="yes" active="yes"/>
        </layers>
        <library>
        <symbols>
        <symbol name="R">
        <wire x1="-2.540" y1="-1" x2="2.54" y2="-1" width="0.254" layer="94"/>
        <wire x1="-2.54" y1="1" x2="2.54" y2="1" width="0.254" layer="94"/>
        <text x="-2.54" y="2" size="1.778" layer="95" font="vector">&gt;NAME</text>
        <pin name="1" x="-5.08" y="0" visible="off" length="short" direction="pas"/>
        <pin name="2" x="5.08" y="0" visible="off" length="short" direction="pas" rot="R180"/>
        </symbol>
        </symbols>
        </library>
        </drawing>
        </eagle>
        """;

    public SymbolEditorTests()
    {
        Directory.CreateDirectory(_folder);
        _path = Path.Combine(_folder, "a.lbr");
        File.WriteAllText(_path, Text.Replace("\r\n", "\n") + "\n");
        _library = LibraryDocument.Load(_path);
        _editor.Load(_library.OpenSymbol("R"), null);
        Run("GRID INCH 0.1;");
    }

    public void Dispose() => Directory.Delete(_folder, true);

    private string Run(string text)
    {
        var said = "";
        foreach (var command in CommandParser.Parse(text))
            said = CommandExecutor.Execute(_editor, command);
        return said;
    }

    private Symbol Saved()
    {
        Assert.True(_library.ApplySymbol("R", _editor.Sheet));
        _library.Save();
        return LibraryDocument.Load(_path).Read().Symbols["R"];
    }

    [Fact]
    public void Pins_are_placed_with_the_options_and_written_into_the_library()
    {
        Run("PIN 'CLK' IN CLK SHORT R180 (0.3 0.2);");
        Run("PIN (0.3 -0.2);");

        var symbol = Saved();
        var clk = symbol.Pins.Single(p => p.Name == "CLK");
        Assert.Equal(("in", PinFunction.Clock, PinLength.Short, 180.0), (clk.Direction, clk.Function, clk.Length, clk.Rotation.Angle));
        Assert.Equal(new Point(7.62, 5.08), clk.Position);
        Assert.Contains(symbol.Pins, p => p.Name == "P$1");
    }

    [Fact]
    public void Unchanged_lines_keep_their_xml_and_only_edited_ones_change()
    {
        // Move the second wire up by one grid step.
        _editor.Selection.UnionWith(_editor.Sheet.SelectAt(new Point(0, 1), 0.3));
        _editor.Checkpoint();
        _editor.Sheet.Move(_editor.Selection, new Point(0, 2.54));

        Saved();
        var before = File.ReadAllLines(_path).Length;
        var lines = File.ReadAllLines(_path);
        Assert.Contains(lines, l => l == "<wire x1=\"-2.540\" y1=\"-1\" x2=\"2.54\" y2=\"-1\" width=\"0.254\" layer=\"94\"/>");
        Assert.Contains(lines, l => l.StartsWith("<wire x1=\"-2.54\" y1=\"3.54\"", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("font=\"vector\"") && l.Contains("&gt;NAME"));
        Assert.Equal(before, lines.Length);
    }

    [Fact]
    public void Pins_and_texts_move_rotate_change_rename_delete_and_undo()
    {
        var pin = _editor.Sheet.SymbolPins.Single(p => p.Name == "1");
        Run("ROTATE;");
        _editor.Tool!.Click(new Point(-5.08, 0), 0.3, 1);
        Assert.Equal(90, pin.Rotation.Angle);

        _editor.Selection.SymbolPins.Add(pin);
        Run("CHANGE DIRECTION OUT;");
        Assert.Equal("out", pin.Direction);
        _editor.Selection.Clear();

        _editor.TextInputRequested += (_, _, _, answer) => answer("A");
        Run("NAME;");
        _editor.Tool!.Click(new Point(5.08, 0), 0.3, 1);
        Assert.Contains(_editor.Sheet.SymbolPins, p => p.Name == "A");

        Run("DELETE;");
        _editor.Tool!.Click(new Point(-2.54, 2.5), 0.3, 1);
        Assert.Empty(_editor.Sheet.Plain.Texts);

        Run("UNDO;");
        Assert.Single(_editor.Sheet.Plain.Texts);

        var symbol = Saved();
        Assert.Equal(["1", "A"], symbol.Pins.Select(p => p.Name).Order());
        Assert.Equal("out", symbol.Pins.Single(p => p.Name == "1").Direction);
    }

    [Fact]
    public void Text_name_goes_on_the_names_layer_and_a_new_symbol_can_be_drawn()
    {
        _library.AddSymbol("NEW");
        var editor = new Editor();
        editor.Load(_library.OpenSymbol("NEW"), null);
        foreach (var command in CommandParser.Parse("GRID MM 1; WIRE (0 0) (5 0); TEXT '>VALUE';"))
            CommandExecutor.Execute(editor, command);
        editor.Tool!.Click(new Point(0, -3), 0.3, 1);

        Assert.True(_library.ApplySymbol("NEW", editor.Sheet));
        var symbol = _library.Read().Symbols["NEW"];
        Assert.Single(symbol.Graphics.Wires);
        Assert.Equal(96, Assert.Single(symbol.Graphics.Texts).Layer);
    }
}
