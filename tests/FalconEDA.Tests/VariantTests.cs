using System.Text;
using System.Xml.Linq;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;
using FalconEDA.Ulp;

namespace FalconEDA.Tests;

public class VariantTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private static string SchematicText => (string)typeof(BoardSyncTests)
        .GetField("Schematic", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;

    // The test schematic (R1 10k, R2 1k) with variant LOW: R1 not fitted, R2 4k7.
    private static string WithVariants => SchematicText
        .Replace("<parts>", "<variantdefs>\n<variantdef name=\"LOW\" current=\"yes\"/>\n<variantdef name=\"HIGH\"/>\n</variantdefs>\n<parts>")
        .Replace("<part name=\"R1\" library=\"rcl\" deviceset=\"R\" device=\"\" value=\"10k\"/>",
            "<part name=\"R1\" library=\"rcl\" deviceset=\"R\" device=\"\" value=\"10k\">\n<variant name=\"LOW\" populate=\"no\"/>\n</part>")
        .Replace("<part name=\"R2\" library=\"rcl\" deviceset=\"R\" device=\"\" value=\"1k\"/>",
            "<part name=\"R2\" library=\"rcl\" deviceset=\"R\" device=\"\" value=\"1k\">\n<variant name=\"LOW\" value=\"4k7\"/>\n</part>");

    private static Schematic Read(string text) => EagleSchematicReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void Variants_are_read_and_a_part_is_unfitted_or_has_another_value_in_the_current_one()
    {
        var s = Read(WithVariants);
        Assert.Equal(["LOW", "HIGH"], s.Variants);
        Assert.Equal("LOW", s.CurrentVariant);
        Assert.False(s.Populated(s.Parts["R1"]));
        Assert.Equal("4k7", s.ValueOf(s.Parts["R2"]));
        s.CurrentVariant = "";
        Assert.True(s.Populated(s.Parts["R1"]));
        Assert.Equal("1k", s.ValueOf(s.Parts["R2"]));
    }

    [Fact]
    public void Saved_again_unchanged_the_file_is_the_same_and_changes_are_written_back()
    {
        var first = Path.Combine(_folder, "a.sch");
        File.WriteAllText(first, WithVariants);
        var second = Path.Combine(_folder, "b.sch");
        EagleSchematicWriter.Save(EagleSchematicReader.Read(first), second);
        var third = Path.Combine(_folder, "c.sch");
        EagleSchematicWriter.Save(EagleSchematicReader.Read(second), third);
        Assert.Equal(File.ReadAllBytes(second), File.ReadAllBytes(third));

        var editor = new Editor();
        editor.Load(EagleSchematicReader.Read(second), second);
        foreach (var command in CommandParser.Parse("VARIANT HIGH R2 POPULATE 22k; VARIANT HIGH"))
            CommandExecutor.Execute(editor, command);
        EagleSchematicWriter.Save(editor.Schematic, third);
        var text = File.ReadAllText(third);
        Assert.Contains("<variantdef name=\"HIGH\" current=\"yes\"/>", text);
        Assert.Contains("<variant name=\"LOW\" value=\"4k7\"/>", text);
        Assert.Contains("<variant name=\"HIGH\" value=\"22k\"/>", text);
        Assert.Equal("22k", EagleSchematicReader.Read(third) is var back ? back.ValueOf(back.Parts["R2"]) : null);
    }

    [Fact]
    public void The_variant_command_makes_renames_deletes_and_sets_parts_and_undo_takes_it_back()
    {
        var editor = new Editor();
        editor.Load(Read(SchematicText), null);
        var s = editor.Schematic;
        void Run(string text)
        {
            foreach (var command in CommandParser.Parse(text))
                CommandExecutor.Execute(editor, command);
        }
        Run("VARIANT PROTO");
        Assert.Equal(["PROTO"], s.Variants);
        Assert.Equal("PROTO", s.CurrentVariant);
        Run("VARIANT PROTO R1 NOPOPULATE");
        Assert.False(s.Populated(s.Parts["R1"]));
        Run("VARIANT PROTO = SERIES");
        Assert.Equal("SERIES", s.CurrentVariant);
        Assert.False(s.Populated(s.Parts["R1"]));
        Run("VARIANT ''");
        Assert.True(s.Populated(s.Parts["R1"]));
        editor.Undo();
        Assert.Equal("SERIES", s.CurrentVariant);
        Run("VARIANT SERIES DELETE");
        Assert.Empty(s.Variants);
        Assert.Empty(s.Parts["R1"].Variants);
        editor.Undo();
        Assert.Equal(["SERIES"], s.Variants);
        Assert.False(s.Parts["R1"].Variants["SERIES"].Populate);
    }

    [Fact]
    public void The_bom_and_the_board_follow_the_current_variant()
    {
        var s = Read(WithVariants);
        var rows = Bom.Build(s);
        Assert.Contains(rows, r => r.Parts.Contains("R1") && r.Dnp);
        Assert.Contains(rows, r => r.Parts.Contains("R2") && r.Value == "4k7");
        Assert.DoesNotContain(Bom.Build(s, includeDnp: false), r => r.Parts.Contains("R1"));

        var boardText = (string)typeof(BoardTests).GetField("Text", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        boardText = boardText.Replace("<smd name=\"2\" x=\"0.8\" y=\"0\" dx=\"0.8\" dy=\"0.8\" layer=\"1\"/>",
            "<smd name=\"2\" x=\"0.8\" y=\"0\" dx=\"0.8\" dy=\"0.8\" layer=\"1\"/><wire x1=\"-1\" y1=\"0.6\" x2=\"1\" y2=\"0.6\" width=\"0.1\" layer=\"21\"/>");
        var path = Path.Combine(_folder, "t.brd");
        File.WriteAllText(path, boardText);
        var document = BoardDocument.Load(path);
        var board = document.Board;
        Assert.Contains(BoardSync.Compare(s, board), d => d.Kind == "populate");
        BoardSync.Forward(s, board);
        Assert.False(board.Elements["R1"].Populate);
        Assert.Equal("4k7", board.Elements["R2"].Value);
        Assert.Equal("LOW", board.CurrentVariant);
        Assert.DoesNotContain(BoardSync.Compare(s, board), d => d.Kind is "populate" or "variant");

        // R1 (at 10 10) loses its silkscreen line; R2 (mirrored, at 30 10) keeps it on bPlace.
        var view = BoardView.Build(board);
        Assert.DoesNotContain(view.Wires, w => w.Layer == 21 && Math.Abs(w.From.X - 9) < 1e-6);
        Assert.Contains(view.Wires, w => w.Layer == 22);

        document.IsModified = true;
        document.Save();
        var saved = File.ReadAllText(path);
        Assert.Contains("populate=\"no\"", saved);
        Assert.Contains("<variantdef name=\"LOW\" current=\"yes\"/>", saved);
        Assert.False(BoardDocument.Load(path).Board.Elements["R1"].Populate);
    }

    [Fact]
    public void A_ulp_reads_variants_and_can_switch_them()
    {
        var s = Read(WithVariants);
        var host = new TestUlpHost { Schematic = UlpModel.Schematic(s, "t.sch").Object };
        Interpreter.RunText(host, """
            schematic(S) {
              S.variantdefs(V) printf("%s ", V.name);
              S.parts(P) { printf("%s:%d:%s", P.name, P.populate, P.value); P.variants(X) printf("[%s %d %s]", X.variantdef.name, X.populate, X.value); printf(" "); }
              printf("%s", variant());
            }
            """);
        Assert.Equal("LOW HIGH R1:0:10k[LOW 0 10k] R2:1:4k7[LOW 1 4k7] ", host.Printed.ToString());
    }
}
