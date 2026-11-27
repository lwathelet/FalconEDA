using System.Text;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class RenumberTests
{
    private static Editor Make(params (string Name, double X, double Y, int Sheet)[] parts)
    {
        var editor = new Editor();
        var schematic = EagleSchematicReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(EagleSchematicReaderTests.Sample)));
        schematic.AddSheet();
        var template = schematic.Parts["R1"];
        schematic.Parts.Clear();
        foreach (var sheet in schematic.Sheets)
        {
            sheet.Instances.Clear();
            sheet.Nets.Clear();
        }
        foreach (var (name, x, y, sheet) in parts)
        {
            schematic.Parts[name] = template.Renamed(name);
            schematic.Sheets[sheet].Instances.Add(new Instance { Part = name, Gate = "G$1", Position = new Point(x, y) });
        }
        editor.Load(schematic, null);
        return editor;
    }

    [Fact]
    public void Parts_are_numbered_in_rows_from_the_top_left()
    {
        var editor = Make(("R7", 50, 100, 0), ("R3", 10, 100, 0), ("R9", 10, 50, 0), ("R1", 30, 101, 0));

        CommandExecutor.Execute(editor, CommandParser.Parse("RENUMBER ROWS;")[0]);

        string At(double x, double y) => editor.Sheet.Instances.Single(i => i.Position == new Point(x, y)).Part;
        Assert.Equal(["R1", "R2", "R3", "R4"], new[] { At(10, 100), At(30, 101), At(50, 100), At(10, 50) });
    }

    [Fact]
    public void Each_sheet_can_start_at_a_hundred_and_undo_brings_the_old_names_back()
    {
        var editor = Make(("R5", 10, 10, 0), ("R6", 20, 10, 0), ("R1", 10, 10, 1));

        CommandExecutor.Execute(editor, CommandParser.Parse("RENUMBER SHEET 100;")[0]);

        Assert.Equal(["R101", "R102", "R201"], editor.Schematic.Parts.Keys.Order());
        editor.Undo();
        Assert.Equal(["R1", "R5", "R6"], editor.Schematic.Parts.Keys.Order());
    }

    [Fact]
    public void The_order_by_columns_and_a_prefix_filter_are_kept()
    {
        var editor = Make(("R2", 10, 10, 0), ("R1", 10, 50, 0), ("R3", 50, 50, 0));
        var plan = Renumber.Plan(editor.Schematic, new RenumberOptions { Rows = false, Prefixes = ["C"] });
        Assert.Empty(plan);
        plan = Renumber.Plan(editor.Schematic, new RenumberOptions { Rows = false });
        Assert.Equal("R2", plan.GetValueOrDefault("R2", "R2"));
        Assert.Equal("R1", plan.GetValueOrDefault("R1", "R1"));
    }
}
