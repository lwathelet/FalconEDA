using System.Xml.Linq;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class ManufacturingTests
{
    private static string BoardText => (string)typeof(BoardTests)
        .GetField("Text", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;

    // BoardTests' board with a board outline, design rules and a GND polygon over the left half.
    private static Board Read(string? extraSignal = null, string polygon = "<polygon width=\"0.2\" layer=\"1\"><vertex x=\"1\" y=\"1\"/><vertex x=\"20\" y=\"1\"/><vertex x=\"20\" y=\"29\"/><vertex x=\"1\" y=\"29\"/></polygon>")
    {
        var text = BoardText
            .Replace("<wire x1=\"0\" y1=\"0\" x2=\"50\" y2=\"0\" width=\"0\" layer=\"20\"/>",
                "<wire x1=\"0\" y1=\"0\" x2=\"50\" y2=\"0\" width=\"0\" layer=\"20\"/><wire x1=\"50\" y1=\"0\" x2=\"50\" y2=\"30\" width=\"0\" layer=\"20\"/><wire x1=\"50\" y1=\"30\" x2=\"0\" y2=\"30\" width=\"0\" layer=\"20\"/><wire x1=\"0\" y1=\"30\" x2=\"0\" y2=\"0\" width=\"0\" layer=\"20\"/>")
            .Replace("<elements>", "<designrules name=\"t\"><param name=\"mdWireWire\" value=\"0.2mm\"/><param name=\"mdWirePad\" value=\"0.2mm\"/><param name=\"mdCopperDimension\" value=\"0.3mm\"/><param name=\"msWidth\" value=\"0.15mm\"/><param name=\"msDrill\" value=\"0.25mm\"/></designrules>\n<elements>")
            .Replace("</signals>", $"<signal name=\"GND\"><contactref element=\"R1\" pad=\"1\"/>{polygon}</signal>{extraSignal}</signals>");
        // R1.1 now on GND (it was on B): take it out of B.
        text = text.Replace("<signal name=\"B\">\n<contactref element=\"R1\" pad=\"1\"/>", "<signal name=\"B\">");
        return EagleBoardReader.Read(XDocument.Parse(text), "t");
    }

    private static bool InPour(Board board, Point p) =>
        board.Poured.Values.SelectMany(a => a).Any(a => GeometryMath.InsidePolygon(p, a.Vertices) && !a.Holes.Any(h => GeometryMath.InsidePolygon(p, h)));

    [Fact]
    public void Design_rules_read_lengths_and_size_pads_and_vias()
    {
        Assert.Equal(0.2032, DesignRules.ParseLength("8mil"), 6);
        Assert.Equal(0.5, DesignRules.ParseLength("0.5mm"), 6);
        var rules = Read().Rules;
        Assert.Equal(0.2, rules.Mm("mdWireWire"), 6);
        // Eagle's defaults: ring a quarter of the drill, at least 10 mil for pads and 8 mil for vias.
        Assert.Equal(0.8 + 2 * 0.254, rules.PadDiameter(new Pad { Name = "1", Position = new Point(0, 0), Drill = 0.8 }, 1), 6);
        Assert.Equal(0.3 + 2 * 0.2032, rules.ViaDiameter(new Via { Position = new Point(0, 0), Drill = 0.3 }, 1), 6);
    }

    [Fact]
    public void A_poured_polygon_keeps_clear_of_other_signals_and_reaches_its_own_pad()
    {
        var board = Read();
        PolygonPour.Pour(board);
        // The track of B at x = 9.2 (from y 10 to 20) is cut out with its clearance; open copper elsewhere.
        Assert.False(InPour(board, new Point(9.2, 15)));
        Assert.False(InPour(board, new Point(9.2 + 0.1 + 0.15, 15)));
        Assert.True(InPour(board, new Point(14, 25)));
        // The border: half the polygon's width beyond the outline, within the board less 0.3 mm.
        Assert.True(InPour(board, new Point(0.95, 15)));
        Assert.False(InPour(board, new Point(0.2, 15)));
        Assert.Empty(Ratsnest.Build(board).Where(a => a.Signal == "GND"));
    }

    [Fact]
    public void A_polygon_touching_nothing_of_its_signal_is_dropped_unless_it_keeps_orphans()
    {
        var island = "<polygon width=\"0.2\" layer=\"1\"><vertex x=\"30\" y=\"22\"/><vertex x=\"45\" y=\"22\"/><vertex x=\"45\" y=\"28\"/><vertex x=\"30\" y=\"28\"/></polygon>";
        var board = Read(polygon: island);
        PolygonPour.Pour(board);
        Assert.Empty(board.Poured.Values.SelectMany(a => a));
        board = Read(polygon: island.Replace("layer=\"1\">", "layer=\"1\" orphans=\"yes\">"));
        PolygonPour.Pour(board);
        Assert.NotEmpty(board.Poured.Values.SelectMany(a => a));
    }

    [Fact]
    public void The_drc_finds_clearance_width_and_unrouted_connections()
    {
        // A thin track of C passing 0.05 mm from B's track (0.2 mm asked), and nothing routing A.
        var board = Read("<signal name=\"C\"><wire x1=\"9.45\" y1=\"12\" x2=\"9.45\" y2=\"18\" width=\"0.1\" layer=\"1\"/></signal>", polygon: "");
        var issues = Drc.Check(board);
        Assert.Contains(issues, i => i.Kind == "Clearance" && i.Text.Contains("of C") && i.Text.Contains("of B"));
        Assert.Contains(issues, i => i.Kind == "Width" && i.Text.Contains("Track of C"));
        Assert.Contains(issues, i => i.Kind == "Airwire" && i.Text.StartsWith("A "));
    }

    [Fact]
    public void Gerber_files_flash_pads_draw_tracks_and_fill_polygons()
    {
        var board = Read();
        PolygonPour.Pour(board);
        var top = Cam.Gerber(board, new CamLayer("Top", "top.gbr", [1, 17, 18], "Copper", "top", 1), null);
        Assert.Contains("%TF.FileFunction,Copper,L1,Top*%", top);
        Assert.Contains("%FSLAX46Y46*%", top);
        Assert.Contains("%ADD", top);
        Assert.Contains("R,0.8X0.8*%", top);          // the SMDs, flashed
        Assert.Contains("X10800000Y10000000D03*", top);  // R1.2
        Assert.Contains("G36*", top);                 // the poured polygon
        Assert.EndsWith("M02*\n", top);
        // The bottom carries R2 (mirrored onto it) and the bottom track; the profile the outline.
        var bottom = Cam.Gerber(board, new CamLayer("Bottom", "bottom.gbr", [16, 17, 18], "Copper", "bottom", 2), null);
        Assert.Contains("X29200000Y10000000D03*", bottom);
        var profile = Cam.Gerber(board, new CamLayer("Profile", "profile.gbr", [20, 46], "Profile", "", 0), null);
        Assert.Contains("X50000000Y30000000D01*", profile);
    }

    [Fact]
    public void Drill_files_list_each_tool_and_hole()
    {
        var board = Read();
        var (name, content) = Assert.Single(Cam.Drills(board, "drill_%FROM_%TO.xln"));
        Assert.Equal("drill_1_16.xln", name);
        Assert.Contains("METRIC,TZ,000.000", content);
        Assert.Contains("T1C0.300", content);
        Assert.Contains("X29200Y20000", content);
        Assert.EndsWith("M30\n", content);
    }

    [Fact]
    public void An_eagle_cam_job_is_read()
    {
        var job = CamJob.Read("""
            {"description":{"EN":"Two layers"},"outputs":[
              {"output_type":"gerber","filename_prefix":"Out","generate_job_file":true,"outputs":[
                {"type":"gerber_layer","name":"Top Copper","filename_format":"%PREFIX/top.gbr","layers":[1,17,18],"config":{"file_function":"Copper","layer":1,"layer_type":"top"}},
                {"type":"gerber_layer","name":"Profile","filename_format":"%PREFIX/profile.gbr","layers":[20,46],"config":{"file_function":"Profile"}}]},
              {"output_type":"drill","filename_prefix":"Out","outputs":[{"type":"autodrills","filename_format":"%DRILLPREFIX/drill_%FROM_%TO.xln"}]}]}
            """);
        Assert.Equal("Two layers", job.Description);
        Assert.Equal(2, job.Layers.Count);
        Assert.Equal("Out/top.gbr", job.Layers[0].FileName);
        Assert.Equal([1, 17, 18], job.Layers[0].Layers);
        Assert.Equal(1, job.Layers[0].CopperIndex);
        Assert.Equal("Out/drill_%FROM_%TO.xln", job.DrillPattern);
        Assert.True(job.JobFile);
    }

    [Fact]
    public void A_part_on_the_bottom_keeps_its_inner_layer_copper_where_it_is()
    {
        Assert.Equal(16, Board.Flip(1));
        Assert.Equal(2, Board.Flip(2));
        Assert.Equal(15, Board.Flip(15));
        Assert.Equal(22, Board.Flip(21));
    }
}
