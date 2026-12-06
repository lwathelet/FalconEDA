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
    public void A_track_thinner_than_its_net_class_asks_is_a_width_error()
    {
        var board = Read("<signal name=\"RF1\" class=\"1\"><wire x1=\"30\" y1=\"20\" x2=\"40\" y2=\"20\" width=\"0.3\" layer=\"1\"/></signal>", polygon: "");
        board.NetClasses.Add(new NetClass(1, "RF", Width: 0.362));
        var width = Assert.Single(Drc.Check(board), i => i.Kind == "Width");
        Assert.Contains("net class RF", width.Text);
        Assert.StartsWith("3,1,", width.Hash);
    }

    [Fact]
    public void A_track_of_another_signal_between_two_pins_of_an_ic_is_found()
    {
        // An 8-pin IC (pins 0.3 x 1.2 at 0.65 pitch, two rows): S passes between pins 1 and 2 (it is not theirs);
        // T, pin 3's signal, squeezes between pins 3 and 4 to reach it, which is not reported.
        var smds = string.Concat(Enumerable.Range(0, 4).Select(i => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"<smd name=\"{i + 1}\" x=\"{i * 0.65}\" y=\"0\" dx=\"0.3\" dy=\"1.2\" layer=\"1\"/><smd name=\"{8 - i}\" x=\"{i * 0.65}\" y=\"4\" dx=\"0.3\" dy=\"1.2\" layer=\"1\"/>")));
        var text = BoardText
            .Replace("</packages>", $"<package name=\"SO8\">{smds}</package></packages>")
            .Replace("</elements>", "<element name=\"U1\" library=\"rcl\" package=\"SO8\" value=\"\" x=\"30\" y=\"20\"/></elements>")
            .Replace("</signals>", "<signal name=\"S\"><wire x1=\"30.325\" y1=\"17\" x2=\"30.325\" y2=\"22\" width=\"0.15\" layer=\"1\"/></signal>"
                + "<signal name=\"T\"><contactref element=\"U1\" pad=\"3\"/><wire x1=\"31.625\" y1=\"17\" x2=\"31.625\" y2=\"20\" width=\"0.15\" layer=\"1\"/><wire x1=\"31.625\" y1=\"20\" x2=\"31.3\" y2=\"20\" width=\"0.15\" layer=\"1\"/></signal></signals>");
        var issues = Drc.Check(EagleBoardReader.Read(XDocument.Parse(text), "t")).Where(i => i.Kind == "Between pins").ToList();
        var found = Assert.Single(issues);
        Assert.Equal("Track of S runs between pins U1.1 and 2.", found.Text);
        Assert.NotEmpty(found.Outline);
    }

    [Fact]
    public void Copper_exactly_at_the_clearance_is_not_an_error()
    {
        // B's track at x 9.2 is 0.2 wide; a 0.15 wide track at 9.575 is exactly 0.2 mm (the rule) away.
        var board = Read("<signal name=\"C\"><wire x1=\"9.575\" y1=\"12\" x2=\"9.575\" y2=\"18\" width=\"0.15\" layer=\"1\"/></signal>", polygon: "");
        Assert.DoesNotContain(Drc.Check(board), i => i.Kind == "Clearance" && i.Text.Contains("of C"));
    }

    [Fact]
    public void Findings_approved_in_eagle_or_here_are_marked_approved()
    {
        var c = "<signal name=\"C\"><wire x1=\"9.45\" y1=\"12\" x2=\"9.45\" y2=\"18\" width=\"0.15\" layer=\"1\"/></signal>";
        var board = Read(c, polygon: "");
        var clearance = Drc.Check(board).Where(i => i.Kind == "Clearance" && i.Text.Contains("of C")).ToList();
        Assert.NotEmpty(clearance);
        Assert.All(clearance, i => Assert.False(i.Approved));

        // Eagle approved as many clearance findings (code 5) on layer 1: they count as approved in Eagle.
        foreach (var _ in clearance)
            board.ApprovedErrors.Add($"5,1,{Guid.NewGuid():N}"[..21]);
        Assert.All(Drc.Check(board).Where(i => i.Kind == "Clearance" && i.Text.Contains("of C")), i => Assert.True(i.ApprovedImported));

        // Approved here: by its own checksum, and kept through saving the board.
        board = Read(c, polygon: "");
        var issue = Drc.Check(board).First(i => i.Kind == "Clearance" && i.Text.Contains("of C"));
        board.ApprovedErrors.Add(issue.Hash);
        var again = Drc.Check(board).First(i => i.Hash == issue.Hash);
        Assert.True(again.Approved);
        Assert.False(again.ApprovedImported);
        Assert.StartsWith("5,1,", issue.Hash);
    }

    [Fact]
    public void Approved_findings_are_saved_in_the_board()
    {
        var path = Path.Combine(Path.GetTempPath(), $"falcon-drc-{Guid.NewGuid():N}.brd");
        File.WriteAllText(path, BoardText);
        try
        {
            var document = BoardDocument.Load(path);
            document.Board.ApprovedErrors.Add("5,1,0123456789abcdef");
            document.IsModified = true;
            document.Save();
            Assert.Contains("<approved hash=\"5,1,0123456789abcdef\"/>", File.ReadAllText(path));
            Assert.Equal(["5,1,0123456789abcdef"], BoardDocument.Load(path).Board.ApprovedErrors);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".*"))
                File.Delete(file);
        }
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
    public void An_edited_cam_job_is_saved_with_its_other_settings_kept()
    {
        var job = CamJob.Read("""
            {"author":{"name":"someone"},"description":{"EN":"Two layers"},"type":"EAGLE CAM job","outputs":[
              {"output_type":"gerber","filename_prefix":"Out","generate_job_file":true,"outputs":[
                {"type":"gerber_layer","name":"Top Copper","filename_format":"%PREFIX/top.gbr","layers":[1,17,18],"polarity":"positive","advanced_options":{"mirror":true},"config":{"file_function":"Copper","layer":1,"layer_type":"top"}},
                {"type":"gerber_layer","name":"Profile","filename_format":"%PREFIX/profile.gbr","layers":[20,46],"config":{"file_function":"Profile"}}]},
              {"output_type":"drill","filename_prefix":"Out","outputs":[{"type":"autodrills","filename_format":"%DRILLPREFIX/drill_%FROM_%TO.xln"}]},
              {"output_type":"assembly","filename_prefix":"Asm","outputs":[]}]}
            """);
        var layers = job.Layers.ToList();
        layers.RemoveAt(1);
        layers[0] = layers[0] with { Layers = [1, 17, 18, 21] };
        layers.Add(new CamLayer("Silk", "Out/silk.gbr", [21, 25], "Legend", "top", 0));
        var saved = (job with { Layers = layers }).ToJson();

        var again = CamJob.Read(saved);
        Assert.Equal(["Top Copper", "Silk"], again.Layers.Select(l => l.Name));
        Assert.Equal([1, 17, 18, 21], again.Layers[0].Layers);
        Assert.Equal("Out/silk.gbr", again.Layers[1].FileName);
        Assert.Equal("Legend", again.Layers[1].Function);
        Assert.Contains("%PREFIX/silk.gbr", saved);
        Assert.Contains("\"mirror\": true", saved);          // a setting not edited here, kept
        Assert.Contains("\"assembly\"", saved);              // another output, kept
        Assert.Equal("Out/drill_%FROM_%TO.xln", again.DrillPattern);
        Assert.DoesNotContain("profile.gbr", saved);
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
