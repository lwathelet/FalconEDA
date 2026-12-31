using System.Xml.Linq;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class DimensionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private static string BoardText => (string)typeof(BoardTests).GetField("Text", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;

    private static void Near(Point expected, Point actual) =>
        Assert.True(expected.DistanceTo(actual) < 1e-6, $"expected {expected}, got {actual}");

    private static Dimension Make(DimensionType type, Point a, Point b, Point at) => new() { Type = type, From = a, To = b, At = at, Layer = 47 };

    [Fact]
    public void Each_kind_measures_what_it_should()
    {
        Assert.Equal("20.00", Make(DimensionType.Parallel, new(0, 0), new(12, 16), new(0, 5)).Label());
        Assert.Equal("12.00", Make(DimensionType.Horizontal, new(0, 0), new(12, 16), new(0, -5)).Label());
        Assert.Equal("16.00", Make(DimensionType.Vertical, new(0, 0), new(12, 16), new(20, 0)).Label());
        Assert.Equal("R5.00", Make(DimensionType.Radius, new(0, 0), new(3, 4), new(1, 1)).Label());
        Assert.Equal("Ø6.00", Make(DimensionType.Diameter, new(-3, 0), new(3, 0), new(0, 0)).Label());
        Assert.Equal("90.00°", Make(DimensionType.Angle, new(0, 0), new(5, 0), new(0, 5)).Label());
        Assert.Equal("", Make(DimensionType.Leader, new(0, 0), new(5, 5), new(9, 5)).Label());
        var mil = Make(DimensionType.Parallel, new(0, 0), new(2.54, 0), new(0, 1));
        (mil.Unit, mil.Precision, mil.ShowUnit) = ("mil", 0, true);
        Assert.Equal("100mil", mil.Label());

        // The alignment point goes to the middle of the dimension line; the drawing has the value along it.
        var d = Make(DimensionType.Parallel, new(0, 0), new(20, 0), new(3, -4));
        d.Normalize();
        Near(new Point(10, -4), d.At);
        var g = new Graphics();
        d.Draw(g);
        Assert.Contains(g.Texts, t => t.Value == "20.00" && Math.Abs(t.Rotation.Angle) < 1e-9);
        Assert.Contains(g.Wires, w => w.From.DistanceTo(new Point(0, -4)) < 1e-6 && w.To.DistanceTo(new Point(20, -4)) < 1e-6);
        Assert.Equal(2, g.Polygons.Count);   // the arrows
    }

    [Fact]
    public void A_board_with_dimensions_saves_the_same_and_changes_only_what_was_edited()
    {
        var text = BoardText.Replace("<wire x1=\"0\" y1=\"0\" x2=\"50\" y2=\"0\" width=\"0\" layer=\"20\"/>",
            "<wire x1=\"0\" y1=\"0\" x2=\"50\" y2=\"0\" width=\"0\" layer=\"20\"/>\n<dimension x1=\"0\" y1=\"0\" x2=\"50\" y2=\"0\" x3=\"25\" y3=\"-3\" textsize=\"1.778\" layer=\"47\" dtype=\"horizontal\" unit=\"mil\" precision=\"1\"/>");
        var path = Path.Combine(_folder, "a.brd");
        File.WriteAllText(path, text);
        var document = BoardDocument.Load(path);
        var dimension = Assert.Single(document.Board.Plain.Dimensions);
        Assert.Equal((DimensionType.Horizontal, "mil", 1, 47), (dimension.Type, dimension.Unit, dimension.Precision, dimension.Layer));
        Assert.Equal("1968.5", dimension.Label());

        var again = Path.Combine(_folder, "b.brd");
        document.IsModified = true;
        document.Save(again);
        Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(again));

        var editor = new BoardEditor(document.Board, 0.1);
        editor.Execute("GRID MM; DIMENSION VERTICAL (60 0) (60 10) (65 5)");
        dimension.At = new Point(25, -4);
        document.IsModified = true;
        document.Save(again);
        var saved = File.ReadAllText(again);
        Assert.Contains("<dimension x1=\"0\" y1=\"0\" x2=\"50\" y2=\"0\" x3=\"25\" y3=\"-4\" textsize=\"1.778\" layer=\"47\" dtype=\"horizontal\" unit=\"mil\" precision=\"1\"/>", saved);
        Assert.Contains("<dimension x1=\"60\" y1=\"0\" x2=\"60\" y2=\"10\" x3=\"65\" y3=\"5\" layer=\"51\" dtype=\"vertical\" textsize=\"1.27\"/>", saved);
        Assert.Equal(2, BoardDocument.Load(again).Board.Plain.Dimensions.Count);
    }

    [Fact]
    public void Clicking_a_line_measures_it_and_undo_takes_the_dimension_back()
    {
        var board = EagleBoardReader.Read(XDocument.Parse(BoardText), "t");
        var editor = new BoardEditor(board, 0.1);
        editor.StartDimension();
        Assert.Equal(51, editor.Layer);   // off copper: no Measures layer in this board, so tDocu
        editor.Tool!.Click(new Point(20, 0), 0.2, 1);   // the outline line from 0 0 to 50 0
        editor.Tool.Click(new Point(20, -5), 0.2, 1);
        var made = Assert.Single(board.Plain.Dimensions);
        Assert.Equal(("50.00", DimensionType.Parallel), (made.Label(), made.Type));
        Near(new Point(25, -5), made.At);

        // A right-click changes the kind; three clicks off any object give an angle.
        editor.Tool.RightClick(default);
        Assert.Equal(DimensionType.Horizontal, editor.DimensionType);
        while (editor.DimensionType != DimensionType.Angle)
            editor.Tool.RightClick(default);
        foreach (var p in new[] { new Point(100, 100), new Point(110, 100), new Point(100, 104) })
            editor.Tool.Click(p, 0.2, 1);
        Assert.Equal("90.00°", board.Plain.Dimensions[^1].Label());
        Near(new Point(104, 100), board.Plain.Dimensions[^1].To);   // the first leg as long as the second

        editor.Undo();
        Assert.Single(board.Plain.Dimensions);
        editor.Execute("DELETE (25 -5)");
        Assert.Empty(board.Plain.Dimensions);
        editor.Undo();
        Assert.Single(board.Plain.Dimensions);
    }

    [Fact]
    public void A_package_keeps_its_dimensions_through_the_library_editor()
    {
        var path = Path.Combine(_folder, "l.lbr");
        var library = LibraryDocument.New();
        library.AddPackage("P");
        LibraryDocument.Find(library.Library, LibraryKind.Package, "P")!
            .Add(new XElement("dimension", new XAttribute("x1", "0"), new XAttribute("y1", "0"), new XAttribute("x2", "2"), new XAttribute("y2", "0"),
                new XAttribute("x3", "1"), new XAttribute("y3", "1"), new XAttribute("textsize", "0.5"), new XAttribute("layer", "51")));
        library.Save(path);

        var loaded = LibraryDocument.Load(path);
        var sheet = loaded.OpenPackage("P").Sheets[0];
        Assert.Single(sheet.Plain.Dimensions);
        Assert.Single(SheetView.OfPackage(loaded.Read().Packages["P"]).Texts, t => t.Value == "2.00");
        loaded.Apply(LibraryKind.Package, "P", sheet);
        loaded.Save(path);
        Assert.Contains("<dimension x1=\"0\" y1=\"0\" x2=\"2\" y2=\"0\" x3=\"1\" y3=\"1\" textsize=\"0.5\" layer=\"51\"/>", File.ReadAllText(path));
    }
}

public class SheetDimensionTests
{
    private readonly Editor _editor = new();

    public SheetDimensionTests()
    {
        _editor.Load(EagleSchematicReader.Read(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(EagleSchematicReaderTests.Sample))), null);
        Run("GRID MM 1;");
    }

    private void Run(string text)
    {
        foreach (var command in CommandParser.Parse(text))
            CommandExecutor.Execute(_editor, command);
    }

    private Schematic Reload()
    {
        using var stream = new MemoryStream();
        EagleSchematicWriter.Write(_editor.Schematic, stream);
        stream.Position = 0;
        return EagleSchematicReader.Read(stream);
    }

    [Fact]
    public void Dimensions_are_drawn_measured_moved_changed_and_deleted_on_a_sheet()
    {
        var plain = _editor.Sheet.Plain;
        Run("DIMENSION HORIZONTAL (100 100) (130 110) (115 90);");
        var d = Assert.Single(plain.Dimensions);
        Assert.Equal(("30.00", Sheet.SymbolLayer), (d.Label(), d.Layer));

        // A click on a line measures it.
        Run("WIRE (100 120) (100 140);");
        Run("DIMENSION PARALLEL (100 130) (95 130);");
        Assert.Equal("20.00", plain.Dimensions[1].Label());

        Run("MOVE (115 90) (115 80);");
        Assert.Equal(new Point(100, 90), plain.Dimensions[0].From);
        Run("CHANGE DUNIT MIL ON 0;");
        _editor.Tool!.Click(new Point(115, 80), 0.5, 1);
        _editor.SetTool(null);
        Assert.Equal("1181mil", plain.Dimensions[0].Label());

        var saved = Reload().Sheets[0].Plain.Dimensions;
        Assert.Equal(2, saved.Count);
        Assert.Equal(("mil", true, 0), (saved[0].Unit, saved[0].ShowUnit, saved[0].Precision));

        Run("DELETE;");
        _editor.Tool!.Click(new Point(115, 80), 0.5, 1);
        Assert.Single(plain.Dimensions);
        _editor.Undo();
        Assert.Equal(2, plain.Dimensions.Count);
    }

    [Fact]
    public void A_mirrored_angle_keeps_measuring_counter_clockwise()
    {
        Run("DIMENSION ANGLE (50 50) (60 50) (50 60);");
        var d = Assert.Single(_editor.Sheet.Plain.Dimensions);
        _editor.Sheet.Mirror(_editor.Sheet.SelectAll(), new Point(50, 50));
        Assert.Equal("90.00°", d.Label());
    }
}
