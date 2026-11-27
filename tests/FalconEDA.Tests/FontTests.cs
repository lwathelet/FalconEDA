using System.Text;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class FontTests
{
    private static string Sample => EagleSchematicReaderTests.Sample.Replace("<instances>",
        "<plain><text x=\"10\" y=\"10\" size=\"2.54\" layer=\"97\" font=\"vector\" ratio=\"12\">Hello</text></plain>\n        <instances>");

    private static Schematic Reload(Schematic schematic)
    {
        using var stream = new MemoryStream();
        EagleSchematicWriter.Write(schematic, stream);
        stream.Position = 0;
        return EagleSchematicReader.Read(stream);
    }

    [Fact]
    public void Font_and_ratio_are_read_changed_and_saved()
    {
        var editor = new Editor();
        editor.Load(EagleSchematicReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(Sample))), null);
        var text = editor.Sheet.Plain.Texts.Single();
        Assert.Equal(("vector", 12), (text.Font, text.Ratio));
        Assert.Contains(SheetView.Build(editor.Schematic, 0).Texts, t => t.Value == "Hello" && t.Font == "vector" && t.Ratio == 12);

        editor.Selection.Shapes.Add(text);
        editor.Selection.Labels.Add(editor.Sheet.Nets.Single().Labels.Single());
        foreach (var command in CommandParser.Parse("CHANGE FONT FIXED; CHANGE RATIO 15;"))
            CommandExecutor.Execute(editor, command);

        var saved = Reload(editor.Schematic);
        Assert.Equal(("fixed", 15), (saved.Sheets[0].Plain.Texts.Single().Font, saved.Sheets[0].Plain.Texts.Single().Ratio));
        var label = saved.Sheets[0].Nets.Single().Labels.Single();
        Assert.Equal(("fixed", 15), (label.Font, label.Ratio));
    }
}
