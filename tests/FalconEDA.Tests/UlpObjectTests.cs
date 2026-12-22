using System.Text;
using System.Xml.Linq;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;
using FalconEDA.Ulp;

namespace FalconEDA.Tests;

public class UlpObjectTests
{
    private static string BoardText => (string)typeof(BoardTests)
        .GetField("Text", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;

    private static string SchematicText => (string)typeof(BoardSyncTests)
        .GetField("Schematic", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;

    private static TestUlpHost BoardHost(out Board board)
    {
        board = EagleBoardReader.Read(XDocument.Parse(BoardText), "t");
        return new TestUlpHost { Board = UlpModel.Board(board, "C:/designs/t.brd") };
    }

    private static string Run(TestUlpHost host, string program)
    {
        Interpreter.RunText(host, program);
        return host.Printed.ToString();
    }

    [Fact]
    public void A_board_gives_its_elements_contacts_on_the_board_and_signals()
    {
        var host = BoardHost(out _);
        var printed = Run(host, """
            board(B) {
              printf("%s\n", filename(B.name));
              B.elements(E) {
                printf("%s %s (%g %g) mirror %d:", E.name, E.value, u2mm(E.x), u2mm(E.y), E.mirror);
                E.package.contacts(C) printf(" %s(%g %g L%d %s)", C.name, u2mm(C.x), u2mm(C.y), C.smd.layer, C.signal);
                printf("\n");
              }
              B.signals(S) {
                int w = 0, v = 0;
                S.wires(W) w++;
                S.vias(V) v++;
                printf("%s: %d wires %d vias;", S.name, w, v);
                S.contactrefs(R) printf(" %s.%s", R.element.name, R.contact.name);
                printf("\n");
              }
            }
            """);
        Assert.Equal("""
            t.brd
            R1 10k (10 10) mirror 0: 1(9.2 10 L1 B) 2(10.8 10 L1 A)
            R2 1k (30 10) mirror 1: 1(30.8 10 L16 A) 2(29.2 10 L16 B)
            A: 0 wires 0 vias; R1.2 R2.1
            B: 3 wires 1 vias; R1.1 R2.2

            """.Replace("\r\n", "\n"), printed.Replace("\r\n", "\n"));
    }

    [Fact]
    public void A_schematic_gives_parts_nets_and_pins_with_their_pads()
    {
        var schematic = EagleSchematicReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(SchematicText)));
        var model = UlpModel.Schematic(schematic, "t.sch");
        var host = new TestUlpHost { Schematic = model.Object, Sheet = model.Sheet(0) };
        var printed = Run(host, """
            schematic(S) {
              S.parts(P) printf("%s %s %s %s\n", P.name, P.value, P.device.name, P.device.package.name);
              S.nets(N) N.pinrefs(R) printf("%s %s.%s pad %s at (%g %g)\n", N.name, R.part.name, R.pin.name, R.pin.contact.name, u2mm(R.pin.x), u2mm(R.pin.y));
            }
            if (board) printf("no board expected");
            sheet(SH) SH.instances(I) printf("%s on sheet %d\n", I.name, I.sheet);
            """);
        Assert.Equal("""
            R1 10k R R0603
            R2 1k R R0603
            A R1.2 pad 2 at (15.08 10)
            A R2.1 pad 1 at (24.92 10)
            B R1.1 pad 1 at (4.92 10)
            B R2.2 pad 2 at (35.08 10)
            R1 on sheet 1
            R2 on sheet 1

            """.Replace("\r\n", "\n"), printed.Replace("\r\n", "\n"));
    }

    [Fact]
    public void In_a_library_editor_library_deviceset_package_and_symbol_are_there()
    {
        var schematic = EagleSchematicReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(SchematicText)));
        var library = schematic.Libraries.Values.Single();
        var set = library.DeviceSets["R"];
        var host = new TestUlpHost
        {
            Library = UlpModel.Library(library, "C:/libs/rcl.lbr"),
            DeviceSet = UlpModel.DeviceSet(library, set),
            Package = UlpModel.Package(library.Packages["R1206"], library.Name),
            Symbol = UlpModel.Symbol(library, library.Symbols["R"], null),
        };
        var printed = Run(host, """
            library(L) {
              printf("%s:", filename(L.name));
              L.devicesets(D) D.devices(V) printf(" %s/%s", V.name, V.package.name);
              printf("\n");
            }
            deviceset(D) D.gates(G) printf("%s %s %s\n", D.name, G.name, G.symbol.name);
            package(P) P.contacts(C) printf("%s(%g %g) ", C.name, u2mm(C.x), u2mm(C.y));
            symbol(S) S.pins(P) printf("%s ", P.name);
            if (board || schematic) printf("not expected");
            """);
        Assert.Equal("rcl.lbr: R/R0603 R1206/R1206\nR G$1 R\n1(-1.6 0) 2(1.6 0) 1 2 ".Replace("\\n", "\n"), printed.Replace("\r\n", "\n"));
    }

    [Fact]
    public void A_ulp_without_the_design_it_needs_stops_with_a_message()
    {
        var host = new TestUlpHost();
        var ex = Assert.Throws<UlpException>(() => Interpreter.RunText(host, "board(B) { }"));
        Assert.Contains("needs a board", ex.Message);
    }

    [Fact]
    public void Dialog_values_go_into_the_variables_on_accept_and_back_on_reject()
    {
        var host = new TestUlpHost();
        var program = """
            string name = "Linus";
            int check = 0;
            int r = dlgDialog("Test") {
              dlgStringEdit(name);
              dlgCheckBox("&Check", check);
              dlgHBoxLayout {
                dlgPushButton("+OK") dlgAccept(42);
                dlgPushButton("-Cancel") dlgReject();
              }
            };
            printf("%d %s %d|", r, name, check);
            """;
        DlgItem[] All(DlgItem i) => i is DlgContainer c ? c.Children.SelectMany(All).Prepend(i).ToArray() : [i];
        string pressed = "OK";
        host.OnDialog = d =>
        {
            var items = All(d.Root);
            items.OfType<DlgEdit>().Single().Set("Bob");
            items.OfType<DlgCheckBox>().Single().Set(true);
            items.OfType<DlgButton>().Single(b => b.Text == pressed).Click!();
            return d.Result;
        };
        Assert.Equal("42 Bob 1|", Run(host, program));
        pressed = "Cancel";
        host.Printed.Clear();
        Assert.Equal("-1 Linus 0|", Run(host, program));
    }

    [Fact]
    public void Run_on_the_board_runs_the_command_the_ulp_hands_back()
    {
        var host = BoardHost(out var board);
        var editor = new BoardEditor(board, 0.1)
        {
            RunUlp = (name, arguments, execute) =>
            {
                var (_, command) = Interpreter.RunText(host, $"board(B) B.elements(E) if (E.name == \"{arguments[0]}\") exit(\"MOVE R1 (12 11); GRID 25 mil\");");
                return ScriptFile.RunText(command!, name, "BRD", execute);
            },
        };
        editor.Execute("RUN mover R1");
        Assert.Equal(new Point(12, 11), board.Elements["R1"].Position);
        Assert.Equal(0.635, editor.Grid, 6);
    }
}
