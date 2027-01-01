using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

/// <summary>ADD with a small library file: a resistor (device set R, device 0402) and a dual op-amp with two gates.</summary>
public sealed class AddTests : IDisposable
{
    private const string LibraryXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <!DOCTYPE eagle SYSTEM "eagle.dtd">
        <eagle version="9.4.2">
        <drawing>
        <layers>
        <layer number="1" name="Top" color="4" fill="1" visible="yes" active="yes"/>
        <layer number="94" name="Symbols" color="4" fill="1" visible="yes" active="yes"/>
        <layer number="95" name="Names" color="7" fill="1" visible="yes" active="yes"/>
        <layer number="96" name="Values" color="7" fill="1" visible="yes" active="yes"/>
        <layer number="150" name="Notes" color="7" fill="1" visible="yes" active="yes"/>
        </layers>
        <library>
        <packages>
        <package name="0402"><smd name="1" x="-0.5" y="0" dx="0.6" dy="0.6" layer="1"/><smd name="2" x="0.5" y="0" dx="0.6" dy="0.6" layer="1"/></package>
        <package name="SO8"><smd name="1" x="-2" y="-2" dx="0.6" dy="1.5" layer="1"/></package>
        <package name="UNUSED"><smd name="1" x="0" y="0" dx="1" dy="1" layer="1"/></package>
        </packages>
        <symbols>
        <symbol name="R">
        <wire x1="-2.54" y1="-0.889" x2="2.54" y2="-0.889" width="0.254" layer="94"/>
        <wire x1="-2.54" y1="0" x2="2.54" y2="0" width="0.254" layer="150"/>
        <text x="-3.81" y="1.4986" size="1.778" layer="95">&gt;NAME</text>
        <pin name="1" x="-5.08" y="0" visible="off" length="short" direction="pas"/>
        <pin name="2" x="5.08" y="0" visible="off" length="short" direction="pas" rot="R180"/>
        </symbol>
        <symbol name="OPAMP">
        <wire x1="-5" y1="5" x2="5" y2="0" width="0.4" layer="94"/>
        <pin name="OUT" x="7.62" y="0" length="short" rot="R180"/>
        </symbol>
        <symbol name="UNUSED"><wire x1="0" y1="0" x2="1" y2="1" width="0.1" layer="94"/></symbol>
        </symbols>
        <devicesets>
        <deviceset name="R" prefix="R" uservalue="yes">
        <gates><gate name="G$1" symbol="R" x="0" y="0"/></gates>
        <devices><device name="0402" package="0402">
        <connects><connect gate="G$1" pin="1" pad="1"/><connect gate="G$1" pin="2" pad="2"/></connects>
        <technologies><technology name=""/></technologies>
        </device></devices>
        </deviceset>
        <deviceset name="LM358" prefix="IC">
        <gates><gate name="A" symbol="OPAMP" x="0" y="10"/><gate name="B" symbol="OPAMP" x="0" y="-10"/></gates>
        <devices><device name="D" package="SO8">
        <connects><connect gate="A" pin="OUT" pad="1"/></connects>
        <technologies><technology name=""/></technologies>
        </device></devices>
        </deviceset>
        <deviceset name="UNUSED">
        <gates><gate name="G$1" symbol="UNUSED" x="0" y="0"/></gates>
        <devices><device name="" package="UNUSED"><technologies><technology name=""/></technologies></device></devices>
        </deviceset>
        </devicesets>
        </library>
        </drawing>
        </eagle>
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("falconeda-add-").FullName;
    private readonly Editor _editor = new();

    public AddTests()
    {
        File.WriteAllText(Path.Combine(_folder, "testlib.lbr"), LibraryXml);
        _editor.LibraryProvider = new FolderLibraries(_folder);
        Run("GRID MM 1;");
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private sealed class FolderLibraries(string folder) : ILibraryProvider
    {
        private readonly LibraryIndex _index = LibraryIndex.Build([folder], Path.Combine(folder, "index.json"));

        public Library? Load(string name) =>
            _index.Paths.TryGetValue(name, out var path) ? EagleLibraryReader.Read(path) : null;

        public void SaveValues(string library, string deviceSet, Device device) =>
            EagleLibraryWriter.AddTechnologies(_index.Paths[library], deviceSet, device);

        public IReadOnlyList<string> LibrariesWith(string fullName) =>
            _index.Entries.Where(e => e.FullName == fullName).Select(e => e.Library).Distinct().ToList();

        public IReadOnlyList<string> Search(string text) => _index.Search(text).Select(e => e.AddName).ToList();
    }

    [Fact]
    public void Add_with_a_pattern_places_the_only_match_or_opens_the_search()
    {
        string? opened = null;
        _editor.AddDialogRequested += filter => opened = filter;
        _editor.Options.CheckConnects = false;

        Run("ADD *358* (10 10);");
        Assert.Null(opened);
        Assert.Contains(_editor.Schematic.Parts.Values, p => p.DeviceSet == "LM358");

        Run("ADD * (20 20);");
        Assert.Equal("*", opened);
    }

    private void Run(string text)
    {
        foreach (var command in CommandParser.Parse(text))
            CommandExecutor.Execute(_editor, command);
    }

    [Fact]
    public void Name_in_small_letters_is_a_capital_name_and_cannot_take_another_part_s()
    {
        Run("ADD R0402@testlib (10 20);");
        Run("ADD R0402@testlib (20 20);");
        Assert.Throws<CommandException>(() => Run("NAME R2 r1;"));
        Run("NAME R2 r7;");
        Assert.Contains("R7", _editor.Schematic.Parts.Keys);
    }

    [Fact]
    public void Pinswap_swaps_the_nets_of_two_pins()
    {
        Run("GRID MM 1;");
        Run("ADD R0402@testlib (20 20);");
        var instance = Assert.Single(_editor.Sheet.Instances);
        var pins = _editor.Schematic.Resolve(instance)!.Value.Symbol!.Pins
            .Select(p => new PinRef(instance.Part, instance.Gate, p.Name)).ToList();
        var at = pins.Select(r => _editor.Schematic.PinPosition(_editor.Sheet, r)!.Value).ToList();
        string F(double v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Run($"NET A ({F(at[0].X)} {F(at[0].Y)}) ({F(at[0].X)} {F(at[0].Y + 5)});");
        Run($"NET B ({F(at[1].X)} {F(at[1].Y)}) ({F(at[1].X)} {F(at[1].Y + 5)});");
        string On(PinRef r) => _editor.Sheet.Nets.First(n => n.PinRefs.Contains(r)).Name;
        Assert.Equal("A", On(pins[0]));

        var tool = new PinSwapTool(_editor);
        tool.Click(at[0], 0.5, 1);
        tool.Click(at[1], 0.5, 1);

        Assert.Equal("B", On(pins[0]));
        Assert.Equal("A", On(pins[1]));
        _editor.Undo();
        Assert.Equal("A", On(pins[0]));
    }

    [Fact]
    public void Move_with_ctrl_puts_the_part_origin_on_the_grid()
    {
        Run("GRID MM 1;");
        Run("ADD R0402@testlib (10.3 20.4);");
        var instance = Assert.Single(_editor.Sheet.Instances);

        // Without Ctrl the part keeps its offset from the grid.
        var plain = new MoveTool(_editor);
        plain.Click(new Point(10, 20), 1, 1);
        plain.Move(new Point(12, 20));
        plain.Click(new Point(12, 20), 1, 1);
        Assert.True(GeometryMath.SamePoint(new Point(12.3, 20.4), instance.Position));

        _editor.ControlHeld = true;
        var snapping = new MoveTool(_editor);
        snapping.Click(new Point(12, 20), 1, 1);
        snapping.Move(new Point(15, 21));
        snapping.Click(new Point(15, 21), 1, 1);
        Assert.True(GeometryMath.SamePoint(new Point(15, 21), instance.Position), instance.Position.ToString());
    }

    [Fact]
    public void Delete_on_a_smashed_name_hides_it_and_reposition_shows_it_again()
    {
        Run("ADD R0402@testlib (10 20);");
        var instance = Assert.Single(_editor.Sheet.Instances);
        var name = Assert.Single(instance.Attributes);

        new DeleteTool(_editor).Click(name.Position!.Value, 0.5, 1);
        Assert.Single(_editor.Sheet.Instances);
        Assert.Equal(AttributeDisplay.Off, Assert.Single(instance.Attributes).Display);

        Run("REPOSITION R1;");
        Assert.NotEqual(AttributeDisplay.Off, Assert.Single(instance.Attributes).Display);
    }

    [Fact]
    public void Add_places_a_named_part_with_only_its_device_set_in_the_schematic()
    {
        Run("ADD R0402@testlib (10 20);");

        var instance = Assert.Single(_editor.Sheet.Instances);
        Assert.Equal("R1", instance.Part);
        Assert.Equal(new Point(10, 20), instance.Position);
        Assert.NotNull(_editor.Schematic.Resolve(instance));
        var library = _editor.Schematic.Libraries["testlib"];
        Assert.Equal(new[] { "R" }, library.DeviceSets.Keys);
        Assert.Equal(new[] { "R" }, library.Symbols.Keys);
        Assert.Contains(_editor.Schematic.Layers, l => l.Number == 150);

        // Placed "smashed" like Eagle 9: the name gets an attribute where the symbol's >NAME text is.
        Assert.True(instance.Smashed);
        var name = Assert.Single(instance.Attributes);
        Assert.Equal("NAME", name.Name);
        Assert.True(GeometryMath.SamePoint(new Point(10 - 3.81, 20 + 1.4986), name.Position!.Value));
    }

    [Fact]
    public void Add_without_library_finds_the_device()
    {
        Run("ADD R0402 (0 0);");

        Assert.Equal("testlib", _editor.Schematic.Parts["R1"].LibraryKey);
    }

    [Fact]
    public void Add_accepts_name_and_orientation_like_eagle()
    {
        Run("ADD 'RSHUNT' R90 R0402@testlib (0 0);");

        var instance = Assert.Single(_editor.Sheet.Instances);
        Assert.Equal("RSHUNT", instance.Part);
        Assert.Equal(new Rotation(90), instance.Rotation);
    }

    [Fact]
    public void Unknown_device_gives_a_clear_message()
    {
        var ex = Assert.Throws<CommandException>(() => Run("ADD NOPE@testlib;"));
        Assert.Contains("no device NOPE", ex.Message);
    }

    [Fact]
    public void Add_refuses_a_part_whose_pins_lack_pads_unless_that_check_is_off()
    {
        var ex = Assert.Throws<CommandException>(() => Run("ADD LM358D@testlib;"));
        Assert.Contains("B.OUT", ex.Message);
        Assert.Empty(_editor.Schematic.Parts);

        _editor.Options.CheckConnects = false;
        Run("ADD LM358D@testlib;");
        Assert.IsType<AddTool>(_editor.Tool);
    }

    [Fact]
    public void Gates_are_placed_one_after_another_then_the_next_part_follows()
    {
        // Gate B's pin has no pad in the test library.
        _editor.Options.CheckConnects = false;
        Run("ADD LM358D@testlib;");
        var tool = Assert.IsType<AddTool>(_editor.Tool);

        tool.Click(new Point(0, 0), 0, 1);
        tool.Click(new Point(20, 0), 0, 1);
        tool.Click(new Point(40, 0), 0, 1);

        Assert.Equal(new[] { ("IC1", "A"), ("IC1", "B"), ("IC2", "A") },
            _editor.Sheet.Instances.Select(i => (i.Part, i.Gate)));
    }

    [Fact]
    public void Undo_removes_the_added_part()
    {
        Run("ADD R0402@testlib (10 20); UNDO;");

        Assert.Empty(_editor.Sheet.Instances);
        Assert.Empty(_editor.Schematic.Parts);
    }

    [Fact]
    public void Saved_schematic_contains_only_the_used_library_items()
    {
        Run("ADD R0402@testlib (10 20); ADD R0402@testlib (20 20);");
        var path = Path.Combine(_folder, "added.sch");

        EagleSchematicWriter.Save(_editor.Schematic, path);

        var text = File.ReadAllText(path);
        Assert.Contains("<package name=\"0402\"", text);
        Assert.DoesNotContain("UNUSED", text);
        Assert.Contains("<layer number=\"150\"", text);

        var read = EagleSchematicReader.Read(path);
        Assert.Equal(new[] { "R1", "R2" }, read.Parts.Keys.Order());
        Assert.All(read.Sheets[0].Instances, i => Assert.NotNull(read.Resolve(i)));
    }
}
