using System.Text;
using System.Xml.Linq;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class UpdateTests
{
    private sealed class Provider(Library library) : ILibraryProvider
    {
        public Library? Load(string name) => name == library.Name ? library : null;
        public IReadOnlyList<string> LibrariesWith(string fullName) => [];
        public void SaveValues(string library, string deviceSet, Device device) { }
    }

    // The sample's library with pin 2 of the symbol moved 2.54 mm further out.
    private static Library NewVersion()
    {
        var sample = XDocument.Parse(EagleSchematicReaderTests.Sample);
        var library = new XElement(sample.Descendants("library").Single());
        library.Descendants("pin").Single(p => (string?)p.Attribute("name") == "2").SetAttributeValue("x", "7.62");
        library.Add(new XElement("packages", new XElement("package", new XAttribute("name", "0402"))));
        return EagleSchematicReader.ReadLibrary(library);
    }

    [Fact]
    public void Update_takes_the_new_symbol_keeps_the_connection_and_can_be_undone()
    {
        var editor = new Editor { LibraryProvider = new Provider(NewVersion()) };
        editor.Load(EagleSchematicReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(EagleSchematicReaderTests.Sample))), null);

        var said = CommandExecutor.Execute(editor, CommandParser.Parse("UPDATE;")[0]);

        Assert.StartsWith("UPDATE: test updated", said);
        Assert.Equal(7.62, editor.Schematic.Libraries.Values.Single().Symbols["R"].Pins.Single(p => p.Name == "2").Position.X, 6);
        var net = editor.Sheet.Nets.Single();
        Assert.Contains(new PinRef("R1", "G$1", "2"), net.PinRefs);
        Assert.Equal(2, net.Wires.Count);

        using var stream = new MemoryStream();
        EagleSchematicWriter.Write(editor.Schematic, stream);
        Assert.Contains("x=\"7.62\"", Encoding.UTF8.GetString(stream.ToArray()));

        editor.Undo();
        Assert.Equal(5.08, editor.Schematic.Libraries.Values.Single().Symbols["R"].Pins.Single(p => p.Name == "2").Position.X, 6);
    }

    [Fact]
    public void Update_of_a_library_the_schematic_does_not_use_says_so()
    {
        var editor = new Editor { LibraryProvider = new Provider(NewVersion()) };
        editor.Load(EagleSchematicReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(EagleSchematicReaderTests.Sample))), null);
        Assert.Throws<CommandException>(() => CommandExecutor.Execute(editor, CommandParser.Parse("UPDATE rcl;")[0]));
    }
}
