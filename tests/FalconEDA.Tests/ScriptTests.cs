using System.Xml.Linq;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class ScriptTests
{
    [Fact]
    public void A_script_is_split_into_commands_with_comments_continuations_quotes_and_sections()
    {
        var text = "# a comment\nGRID mm 1;\nSET WIRE_BEND 2; MOVE R1 (1 2)\n;\n\nBRD:\nMENU 'Fit : Window Fit;'\\\n     'Add';\nSCH:\nGrid Default;\nChange Width\\\n 0.006in;\n";
        var statements = ScriptFile.Statements(text);
        Assert.Equal(["GRID mm 1", "SET WIRE_BEND 2", "MOVE R1 (1 2)", "MENU 'Fit : Window Fit;'     'Add'", "Grid Default", "Change Width 0.006in"],
            statements.Select(s => s.Text));
        Assert.Equal(["", "", "", "BRD", "SCH", "SCH"], statements.Select(s => s.Section));
        Assert.Equal(2, statements[0].Line);
        Assert.Equal(7, statements[3].Line);
    }

    [Fact]
    public void Script_runs_the_board_commands_of_a_file_and_says_which_failed()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "setup.scr"), "# board setup\nSCH:\nGRID mm 1;\nBRD:\nGRID 25 mil;\nNOSUCH thing;\nMOVE R1 (12mm 11mm);\n");
            var text = (string)typeof(BoardTests).GetField("Text", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
            var board = EagleBoardReader.Read(XDocument.Parse(text), "t");
            var editor = new BoardEditor(board, 0.1) { DesignFolder = folder };
            var said = editor.Execute("SCRIPT setup");
            Assert.Equal(0.635, editor.Grid, 6);                       // the BRD: part only
            Assert.Equal(new Point(12, 11), board.Elements["R1"].Position);
            Assert.Contains("2 of 3 commands run", said);
            Assert.Contains("line 6", said);
            Assert.Throws<CommandException>(() => editor.Execute("SCRIPT missing"));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
