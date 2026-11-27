using FalconEDA.IO;

namespace FalconEDA.Tests;

public class LibraryDocumentTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "falcon-lbr-" + Guid.NewGuid().ToString("N"));

    private const string Text = """
        <?xml version="1.0" encoding="utf-8"?>
        <!DOCTYPE eagle SYSTEM "eagle.dtd">
        <eagle version="9.4.2">
        <drawing>
        <layers>
        <layer number="1" name="Top" color="4" fill="1" visible="yes" active="yes"/>
        <layer number="94" name="Symbols" color="4" fill="1" visible="yes" active="yes"/>
        </layers>
        <library>
        <packages>
        <package name="R0402">
        <smd name="1" x="-0.5" y="0" dx="0.6" dy="0.6" layer="1"/>
        <smd name="2" x="0.5" y="0" dx="0.6" dy="0.6" layer="1"/>
        </package>
        </packages>
        <symbols>
        <symbol name="R">
        <wire x1="-2.54" y1="-1" x2="2.54" y2="-1" width="0.254" layer="94"/>
        <pin name="1" x="-5.08" y="0" visible="off" length="short" direction="pas"/>
        <pin name="2" x="5.08" y="0" visible="off" length="short" direction="pas" rot="R180"/>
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
        <connect gate="G$1" pin="1" pad="1"/>
        <connect gate="G$1" pin="2" pad="2"/>
        </connects>
        <technologies>
        <technology name=""/>
        </technologies>
        </device>
        </devices>
        </deviceset>
        </devicesets>
        </library>
        </drawing>
        </eagle>
        """;

    public LibraryDocumentTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, true);

    private string Write(string name, string text)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, text.Replace("\r\n", "\n") + "\n");
        return path;
    }

    [Fact]
    public void An_unchanged_library_is_saved_byte_for_byte()
    {
        var path = Write("a.lbr", Text);
        var copy = Path.Combine(_folder, "copy.lbr");
        LibraryDocument.Load(path).Save(copy);
        Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(copy));
    }

    [Fact]
    public void A_copied_device_brings_its_symbol_and_package_to_another_library()
    {
        var source = LibraryDocument.Load(Write("a.lbr", Text));
        var target = LibraryDocument.New();
        LibraryClipboard.Current = LibraryClipboard.Copy(source.Library, [(LibraryKind.DeviceSet, "R-EU_")]);

        target.Paste(LibraryClipboard.Current, replace: false);

        var library = target.Read();
        Assert.True(library.DeviceSets.ContainsKey("R-EU_"));
        Assert.Equal(2, library.Symbols["R"].Pins.Count);
        Assert.Equal(2, library.Packages["R0402"].Smds.Count);
    }

    [Fact]
    public void Pasting_into_a_library_that_has_a_different_symbol_of_that_name_renames_the_pasted_one()
    {
        var source = LibraryDocument.Load(Write("a.lbr", Text));
        var target = LibraryDocument.Load(Write("b.lbr", Text.Replace("y1=\"-1\"", "y1=\"-2\"")));
        var clipboard = LibraryClipboard.Copy(source.Library, [(LibraryKind.DeviceSet, "R-EU_")]);

        Assert.Equal(["R-EU_"], target.Conflicts(clipboard));
        var said = target.Paste(clipboard, replace: false);

        var library = target.Read();
        Assert.Contains("R_2", said);
        Assert.Equal("R_2", library.DeviceSets["R-EU__2"].Gates["G$1"].Symbol);
        Assert.Equal("R", library.DeviceSets["R-EU_"].Gates["G$1"].Symbol);
        // The identical package is shared, not pasted twice.
        Assert.Single(target.Names(LibraryKind.Package));
    }

    [Fact]
    public void Renaming_a_symbol_renames_it_in_its_gates_and_a_used_symbol_cannot_be_removed()
    {
        var document = LibraryDocument.Load(Write("a.lbr", Text));
        document.Rename(LibraryKind.Symbol, "R", "RES");
        Assert.Equal("RES", document.Read().DeviceSets["R-EU_"].Gates["G$1"].Symbol);

        Assert.Throws<InvalidOperationException>(() => document.Remove(LibraryKind.Symbol, "RES"));
        document.Remove(LibraryKind.DeviceSet, "R-EU_");
        document.Remove(LibraryKind.Symbol, "RES");
        Assert.Empty(document.Names(LibraryKind.Symbol));

        document.Undo();
        document.Undo();
        document.Undo();
        Assert.Equal(["R"], document.Names(LibraryKind.Symbol));
        Assert.Equal(["R-EU_"], document.Names(LibraryKind.DeviceSet));
    }

    [Fact]
    public void Duplicates_and_descriptions_are_kept_in_the_file()
    {
        var path = Write("a.lbr", Text);
        var document = LibraryDocument.Load(path);
        document.Duplicate(LibraryKind.Package, "R0402", "R0402-WIDE");
        document.SetDescription(LibraryKind.Package, "R0402-WIDE", "<b>Wide</b> pads");
        document.Save();

        var again = LibraryDocument.Load(path);
        Assert.Equal(["R0402", "R0402-WIDE"], again.Names(LibraryKind.Package));
        Assert.Equal("<b>Wide</b> pads", again.Description(LibraryKind.Package, "R0402-WIDE"));
    }
}
