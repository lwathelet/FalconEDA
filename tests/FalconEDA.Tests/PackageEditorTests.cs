using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class PackageEditorTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "falcon-pkg-" + Guid.NewGuid().ToString("N"));
    private readonly string _path;
    private readonly LibraryDocument _library;
    private readonly Editor _editor = new();

    private const string Text = """
        <?xml version="1.0" encoding="utf-8"?>
        <!DOCTYPE eagle SYSTEM "eagle.dtd">
        <eagle version="9.4.2">
        <drawing>
        <layers>
        <layer number="1" name="Top" color="4" fill="1" visible="yes" active="yes"/>
        <layer number="17" name="Pads" color="2" fill="1" visible="yes" active="yes"/>
        <layer number="21" name="tPlace" color="7" fill="1" visible="yes" active="yes"/>
        <layer number="25" name="tNames" color="7" fill="1" visible="yes" active="yes"/>
        </layers>
        <library>
        <packages>
        <package name="DIL2">
        <wire x1="-2.540" y1="-1" x2="2.54" y2="-1" width="0.1524" layer="21"/>
        <pad name="1" x="-1.27" y="0" drill="0.8" shape="long" rot="R90" first="yes"/>
        <pad name="2" x="1.27" y="0" drill="0.8" shape="long" rot="R90"/>
        <text x="-2" y="2" size="1.27" layer="25" font="vector">&gt;NAME</text>
        </package>
        </packages>
        </library>
        </drawing>
        </eagle>
        """;

    public PackageEditorTests()
    {
        Directory.CreateDirectory(_folder);
        _path = Path.Combine(_folder, "a.lbr");
        File.WriteAllText(_path, Text.Replace("\r\n", "\n") + "\n");
        _library = LibraryDocument.Load(_path);
        _editor.Load(_library.OpenPackage("DIL2"), null);
        Run("GRID MM 0.1;");
    }

    public void Dispose() => Directory.Delete(_folder, true);

    private void Run(string text)
    {
        foreach (var command in CommandParser.Parse(text))
            CommandExecutor.Execute(_editor, command);
    }

    private Package Saved()
    {
        Assert.True(_library.Apply(LibraryKind.Package, "DIL2", _editor.Sheet));
        _library.Save();
        return LibraryDocument.Load(_path).Read().Packages["DIL2"];
    }

    [Fact]
    public void Smds_pads_and_holes_are_placed_numbered_and_saved()
    {
        Run("SMD 1.2 0.6 -50 R90 (0 5);");
        Run("PAD 1.6 SQUARE (5 0);");
        Run("HOLE 3.2 (10 10);");

        var package = Saved();
        var smd = Assert.Single(package.Smds);
        Assert.Equal(("3", 1.2, 0.6, 50, 90.0), (smd.Name, smd.Width, smd.Height, smd.Roundness, smd.Rotation.Angle));
        var pad = package.Pads.Single(p => p.Name == "4");
        Assert.Equal((PadShape.Square, 1.6), (pad.Shape, pad.Diameter));
        Assert.Equal(3.2, Assert.Single(package.Holes).Drill);
    }

    [Fact]
    public void A_moved_pad_keeps_its_other_attributes_and_unchanged_lines_stay()
    {
        var pad = _editor.Sheet.Pads.Single(p => p.Name == "1");
        _editor.Selection.Contacts.Add(pad);
        _editor.Checkpoint();
        _editor.Sheet.Move(_editor.Selection, new Point(0, 1));
        Run("CHANGE DRILL 1;");

        Saved();
        var lines = File.ReadAllLines(_path);
        Assert.Contains("<wire x1=\"-2.540\" y1=\"-1\" x2=\"2.54\" y2=\"-1\" width=\"0.1524\" layer=\"21\"/>", lines);
        Assert.Contains("<pad name=\"2\" x=\"1.27\" y=\"0\" drill=\"0.8\" shape=\"long\" rot=\"R90\"/>", lines);
        Assert.Contains("<pad name=\"1\" x=\"-1.27\" y=\"1\" drill=\"1\" shape=\"long\" rot=\"R90\" first=\"yes\"/>", lines);
    }

    [Fact]
    public void Pads_rotate_rename_delete_and_undo()
    {
        Run("ROTATE;");
        _editor.Tool!.Click(new Point(1.27, 0), 0.3, 1);
        Assert.Equal(180, _editor.Sheet.Pads.Single(p => p.Name == "2").Rotation.Angle);

        _editor.TextInputRequested += (_, _, _, answer) => answer("A");
        Run("NAME;");
        _editor.Tool!.Click(new Point(-1.27, 0), 0.3, 1);
        Assert.Contains(_editor.Sheet.Pads, p => p.Name == "A");

        Run("DELETE;");
        _editor.Tool!.Click(new Point(1.27, 0), 0.3, 1);
        Assert.Single(_editor.Sheet.Pads);
        Run("UNDO;");
        Assert.Equal(2, _editor.Sheet.Pads.Count);

        Assert.Equal(["2", "A"], Saved().Pads.Select(p => p.Name).Order());
    }

    [Fact]
    public void Text_name_goes_on_tnames_in_a_package()
    {
        Run("TEXT '>VALUE';");
        _editor.Tool!.Click(new Point(0, -3), 0.3, 1);
        Assert.Equal(27, Saved().Graphics.Texts.Single(t => t.Value == ">VALUE").Layer);
    }
}
