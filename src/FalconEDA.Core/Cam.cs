using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clipper2Lib;

namespace FalconEDA.Core;

/// <summary>The outline of a text as areas in board mm (letters with their holes), placed, turned and mirrored.</summary>
public interface ITextOutliner
{
    PathsD Outline(Text text);
}

/// <summary>One Gerber file of a CAM job: its name, the file it writes, the layers it draws and what it is.</summary>
public sealed record CamLayer(string Name, string FileName, IReadOnlyList<int> Layers, string Function, string Side, int CopperIndex)
{
    /// <summary>The output as it was read (its JSON), so settings not edited here are written back unchanged.</summary>
    public string? Raw { get; init; }
}

/// <summary>A CAM job: the Gerber files and the drill files' name pattern (the .cam file, JSON).</summary>
public sealed record CamJob(string Description, IReadOnlyList<CamLayer> Layers, string DrillPattern, bool JobFile)
{
    /// <summary>The folder the Gerber files go to (their names start with it), as the job's %PREFIX.</summary>
    public string GerberPrefix { get; init; } = "";

    /// <summary>The folder the drill files go to, as the job's %DRILLPREFIX.</summary>
    public string DrillPrefix { get; init; } = "";

    /// <summary>The job as it was read, so its other outputs (assembly, drawings) and header are kept when saved.</summary>
    public string? Source { get; init; }

    /// <summary>Reads a CAM job (.cam): its Gerber layers and its drill output.</summary>
    public static CamJob Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var description = root.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.Object && d.TryGetProperty("EN", out var en) ? en.GetString() ?? "" : "";
        var layers = new List<CamLayer>();
        var drill = "drill_%FROM_%TO.xln";
        var jobFile = false;
        var (gerberPrefix, drillPrefix) = ("", "");
        foreach (var output in root.GetProperty("outputs").EnumerateArray())
        {
            var type = output.TryGetProperty("output_type", out var t) ? t.GetString() : "";
            var prefix = output.TryGetProperty("filename_prefix", out var p) ? p.GetString() ?? "" : "";
            if (type == "gerber")
            {
                gerberPrefix = prefix;
                jobFile = output.TryGetProperty("generate_job_file", out var g) && g.ValueKind == JsonValueKind.True;
                foreach (var layer in output.GetProperty("outputs").EnumerateArray())
                {
                    if (layer.TryGetProperty("type", out var lt) && lt.GetString() != "gerber_layer")
                        continue;
                    var config = layer.TryGetProperty("config", out var c) ? c : default;
                    string Config(string name) => config.ValueKind == JsonValueKind.Object && config.TryGetProperty(name, out var v)
                        ? v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString() : "";
                    var fileName = (layer.TryGetProperty("filename_format", out var f) ? f.GetString() ?? "" : "").Replace("%PREFIX", prefix);
                    var numbers = layer.TryGetProperty("layers", out var l) ? l.EnumerateArray().Select(x => x.GetInt32()).ToList() : [];
                    var name = layer.TryGetProperty("name", out var n) ? n.GetString() ?? fileName : Config("file_function");
                    layers.Add(new CamLayer(name, fileName, numbers, Config("file_function"), Config("layer_type"),
                        int.TryParse(Config("layer"), out var index) ? index : 0) { Raw = layer.GetRawText() });
                }
            }
            else if (type == "drill")
            {
                drillPrefix = prefix;
                foreach (var o in output.GetProperty("outputs").EnumerateArray())
                {
                    if (o.TryGetProperty("filename_format", out var f))
                        drill = (f.GetString() ?? drill).Replace("%DRILLPREFIX", prefix);
                }
            }
        }
        return new CamJob(description, layers, drill, jobFile) { GerberPrefix = gerberPrefix, DrillPrefix = drillPrefix, Source = json };
    }

    /// <summary>
    /// The job as a CAM job file (.cam, JSON): its Gerber files and drill output as edited here; its header and
    /// other outputs (assembly, drawings) as they were read.
    /// </summary>
    public string ToJson()
    {
        var root = Source is not null && JsonNode.Parse(Source) is JsonObject read ? read : new JsonObject
        {
            ["author"] = new JsonObject { ["name"] = "FalconEDA" },
            ["output_type"] = "directory",
            ["type"] = "EAGLE CAM job",
            ["units"] = "metric",
            ["version"] = "9.2.0",
        };
        root["description"] = new JsonObject { ["EN"] = Description };
        root["timestamp"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        var outputs = root["outputs"] as JsonArray ?? new JsonArray();
        root["outputs"] = outputs;
        JsonObject Output(string type)
        {
            if (outputs.OfType<JsonObject>().FirstOrDefault(o => (string?)o["output_type"] == type) is { } have)
                return have;
            var made = new JsonObject { ["output_type"] = type, ["outputs"] = new JsonArray() };
            outputs.Insert(type == "gerber" ? 0 : Math.Min(1, outputs.Count), made);
            return made;
        }

        var gerber = Output("gerber");
        gerber["filename_prefix"] = GerberPrefix;
        gerber["generate_job_file"] = JobFile;
        gerber["format_specifier"] ??= new JsonObject { ["decimal"] = 4, ["integer"] = 3 };
        var layers = new JsonArray();
        foreach (var layer in Layers)
        {
            var o = layer.Raw is not null && JsonNode.Parse(layer.Raw) is JsonObject raw ? raw : new JsonObject
            {
                ["advanced_options"] = new JsonObject { ["mirror"] = false, ["offset_x"] = 0, ["offset_y"] = 0, ["rotate"] = false, ["upside_down"] = false },
                ["polarity"] = "positive",
                ["type"] = "gerber_layer",
            };
            o["name"] = layer.Name;
            o["filename_format"] = GerberPrefix.Length > 0 && layer.FileName.StartsWith(GerberPrefix + "/", StringComparison.Ordinal)
                ? "%PREFIX" + layer.FileName[GerberPrefix.Length..] : layer.FileName;
            o["layers"] = new JsonArray(layer.Layers.Select(n => (JsonNode)n).ToArray());
            o["board_outline"] = layer.Function == "Profile";
            var config = o["config"] as JsonObject ?? new JsonObject();
            config["file_function"] = layer.Function;
            if (layer.Function == "Copper")
            {
                config["layer"] = layer.CopperIndex;
                config["layer_type"] = layer.Side;
                config["layer_details"] ??= "mixed";
            }
            else
            {
                config.Remove("layer");
                if (layer.Side.Length > 0)
                    config["layer_type"] = layer.Side;
                else
                    config.Remove("layer_type");
            }
            o["config"] = config;
            layers.Add(o);
        }
        gerber["outputs"] = layers;

        var drill = Output("drill");
        drill["filename_prefix"] = DrillPrefix;
        var drillFormat = DrillPrefix.Length > 0 && DrillPattern.StartsWith(DrillPrefix + "/", StringComparison.Ordinal)
            ? "%DRILLPREFIX" + DrillPattern[DrillPrefix.Length..] : DrillPattern;
        var drills = drill["outputs"] as JsonArray ?? new JsonArray();
        if (drills.OfType<JsonObject>().FirstOrDefault() is { } first)
            first["filename_format"] = drillFormat;
        else
            drills.Add(new JsonObject { ["name"] = "Auto Drill", ["type"] = "autodrills", ["filename_format"] = drillFormat });
        drill["outputs"] = drills;
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Eagle's usual job for a board of these copper layers, when the board has no .cam of its own.</summary>
    public static CamJob Default(IReadOnlyList<int> copper)
    {
        var layers = new List<CamLayer>();
        for (var i = 0; i < copper.Count; i++)
        {
            var l = copper[i];
            var (file, side) = l == 1 ? ("copper_top_l1", "top") : l == 16 ? ($"copper_bottom_l{copper.Count}", "bottom") : ($"copper_inner_l{i + 1}", "Inner");
            layers.Add(new CamLayer(l == 1 ? "Top Copper" : l == 16 ? "Bottom Copper" : $"Copper Layer {l}", $"CAMOutputs/GerberFiles/{file}.gbr", [l, 17, 18], "Copper", side, i + 1));
        }
        layers.Add(new("Profile", "CAMOutputs/GerberFiles/profile.gbr", [20, 46], "Profile", "", 0));
        layers.Add(new("Soldermask Top", "CAMOutputs/GerberFiles/soldermask_top.gbr", [29], "Soldermask", "top", 0));
        layers.Add(new("Soldermask Bottom", "CAMOutputs/GerberFiles/soldermask_bottom.gbr", [30], "Soldermask", "bottom", 0));
        layers.Add(new("Solderpaste Top", "CAMOutputs/GerberFiles/solderpaste_top.gbr", [31], "Paste", "top", 0));
        layers.Add(new("Solderpaste Bottom", "CAMOutputs/GerberFiles/solderpaste_bottom.gbr", [32], "Paste", "bottom", 0));
        layers.Add(new("Silkscreen Top", "CAMOutputs/GerberFiles/silkscreen_top.gbr", [21, 25], "Legend", "top", 0));
        layers.Add(new("Silkscreen Bottom", "CAMOutputs/GerberFiles/silkscreen_bottom.gbr", [22, 26], "Legend", "bottom", 0));
        return new CamJob("Default job", layers, "CAMOutputs/DrillFiles/drill_%FROM_%TO.xln", true) { GerberPrefix = "CAMOutputs/GerberFiles", DrillPrefix = "CAMOutputs/DrillFiles" };
    }
}

/// <summary>
/// Manufacturing files from a board: Gerber RS-274X (mm, 4.6, with X2 file attributes) for each layer of a CAM
/// job, and Excellon drill files for each span of layers. Polygons are poured first. Pads, SMDs and vias are
/// flashed where an aperture can make them; other shapes, poured copper and the letters of texts are regions.
/// </summary>
public static class Cam
{
    /// <summary>Writes the job's files under <paramref name="folder"/>; returns the files written (relative paths).</summary>
    public static List<string> Run(Board board, CamJob job, string folder, ITextOutliner? texts)
    {
        PolygonPour.Pour(board);
        var written = new List<string>();
        foreach (var layer in job.Layers)
        {
            var path = System.IO.Path.Combine(folder, layer.FileName);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllText(path, Gerber(board, layer, texts), new UTF8Encoding(false));
            written.Add(layer.FileName);
        }
        foreach (var (name, content) in Drills(board, job.DrillPattern))
        {
            var path = System.IO.Path.Combine(folder, name);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content, new UTF8Encoding(false));
            written.Add(name);
        }
        if (job.JobFile && job.Layers.Count > 0)
        {
            var name = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(job.Layers[0].FileName) ?? "", "gerber_job.gbrjob");
            File.WriteAllText(System.IO.Path.Combine(folder, name), JobFile(board), new UTF8Encoding(false));
            written.Add(name);
        }
        return written;
    }

    private static string N(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>The Gerber file of one CAM layer.</summary>
    public static string Gerber(Board board, CamLayer layer, ITextOutliner? texts)
    {
        var g = new GerberFile();
        var copperLayers = CopperGeometry.CopperLayers(board);
        var copper = layer.Layers.FirstOrDefault(l => l is >= 1 and <= 16 && copperLayers.Contains(l));
        if (copper != 0)
            Copper(board, g, copper, texts);
        var view = BoardView.Build(board, keepMirror: true);
        foreach (var number in layer.Layers.Where(l => l > 18))
        {
            Drawing(g, view, number, texts);
            if (number is 29 or 30)
                Mask(board, g, number == 29 ? 1 : 16);
            if (number is 31 or 32)
                Paste(board, g, number == 31 ? 1 : 16);
        }
        return g.Build(Attributes(board, layer));
    }

    private static IEnumerable<string> Attributes(Board board, CamLayer layer)
    {
        yield return "TF.GenerationSoftware,FalconEDA,FalconEDA,1.0";
        yield return $"TF.CreationDate,{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}";
        yield return $"TF.ProjectId,{Clean(board.Name)},00000000-0000-0000-0000-000000000000,1";
        var count = CopperGeometry.CopperLayers(board).Count;
        var function = layer.Function switch
        {
            "Copper" => $"Copper,L{Math.Max(layer.CopperIndex, 1)},{(layer.Side.Equals("top", StringComparison.OrdinalIgnoreCase) ? "Top" : layer.Side.Equals("bottom", StringComparison.OrdinalIgnoreCase) ? "Bot" : "Inr")}",
            "Profile" => "Profile,NP",
            "Soldermask" => $"Soldermask,{Side(layer)}",
            "Paste" => $"Paste,{Side(layer)}",
            "Legend" => $"Legend,{Side(layer)}",
            _ => "Other,Drawing",
        };
        yield return $"TF.FileFunction,{function}";
        yield return $"TF.FilePolarity,{(layer.Function == "Profile" ? "Positive" : "Positive")}";
        if (layer.Function == "Copper")
            yield return $"TF.SameCoordinates,{count}";
    }

    private static string Side(CamLayer layer) => layer.Side.Equals("bottom", StringComparison.OrdinalIgnoreCase) ? "Bot" : "Top";
    private static string Clean(string text) => new(text.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());

    // Copper of one layer: poured polygons, tracks, pads, SMDs, vias, and copper drawn in packages and on the board.
    private static void Copper(Board board, GerberFile g, int layer, ITextOutliner? texts)
    {
        var rules = board.Rules;
        foreach (var signal in board.Signals)
        {
            foreach (var polygon in signal.Polygons.Where(p => p.Layer == layer))
            {
                foreach (var area in board.Poured.GetValueOrDefault(polygon) ?? [])
                    g.Area(CopperGeometry.Union(CopperGeometry.Paths(area), FillRule.EvenOdd));
            }
        }
        foreach (var signal in board.Signals)
        {
            foreach (var wire in signal.Wires.Where(w => w.Layer == layer))
                g.Line(wire);
        }
        // Copper drawn in packages and on the board (an antenna, a logo), and texts on the copper layer.
        Drawing(g, BoardView.Build(board, keepMirror: true, signals: false), layer, texts);

        foreach (var element in board.Elements.Values)
        {
            if (board.PackageOf(element) is not { } package)
                continue;
            var transform = element.Transform;
            foreach (var pad in package.Pads)
            {
                var d = rules.PadDiameter(pad, layer);
                var at = transform.Apply(pad.Position);
                if (pad.Shape == PadShape.Round)
                    g.Flash($"C,{N(d)}", at);
                else if (pad.Shape == PadShape.Square && Quarter(pad.Rotation.Angle + element.Rotation.Angle))
                    g.Flash($"R,{N(d)}X{N(d)}", at);
                else
                    g.Area(CopperGeometry.PadShape(board, element, pad, layer));
            }
            foreach (var smd in package.Smds)
            {
                if ((element.IsBottom ? Board.Flip(smd.Layer) : smd.Layer) != layer)
                    continue;
                Smd(g, element, smd, 0);
            }
        }
        foreach (var signal in board.Signals)
        {
            foreach (var via in signal.Vias.Where(v => v.Joins(layer)))
            {
                if (via.Shape == PadShape.Round)
                    g.Flash($"C,{N(rules.ViaDiameter(via, layer))}", via.Position);
                else
                    g.Area(CopperGeometry.ViaShape(via, rules.ViaDiameter(via, layer)));
            }
        }
    }

    private static bool Quarter(double angle) => Math.Abs(GeometryMath.NormalizeAngle(angle) % 90) < 1e-6;

    // An SMD grown (mask) or shrunk (paste) by this much on each side: a rectangle or circle aperture where it
    // fits, else a region.
    private static void Smd(GerberFile g, Element element, Smd smd, double grow)
    {
        var at = element.Transform.Apply(smd.Position);
        var (w, h) = (smd.Width + 2 * grow, smd.Height + 2 * grow);
        if (w <= 0 || h <= 0)
            return;
        var angle = GeometryMath.NormalizeAngle(smd.Rotation.Angle + element.Rotation.Angle);
        if (smd.Roundness == 0 && Quarter(angle))
        {
            if (Math.Abs(angle - 90) < 1e-6 || Math.Abs(angle - 270) < 1e-6)
                (w, h) = (h, w);
            g.Flash($"R,{N(w)}X{N(h)}", at);
            return;
        }
        if (smd.Roundness >= 100 && Math.Abs(w - h) < 1e-6)
        {
            g.Flash($"C,{N(w)}", at);
            return;
        }
        var sized = smd.Clone();
        sized.Width = w;
        sized.Height = h;
        g.Area(CopperGeometry.SmdShape(element, sized));
    }

    // Solder mask openings: pads and SMDs (unless stop is off) grown by the stop frame, and vias above the limit.
    private static void Mask(Board board, GerberFile g, int side)
    {
        var rules = board.Rules;
        foreach (var element in board.Elements.Values)
        {
            if (board.PackageOf(element) is not { } package)
                continue;
            foreach (var pad in package.Pads.Where(p => p.Stop))
            {
                var d = rules.PadDiameter(pad, side);
                var shape = CopperGeometry.PadShape(board, element, pad, side);
                g.Area(CopperGeometry.Inflate(shape, rules.StopFrame(d)));
            }
            foreach (var smd in package.Smds.Where(s => s.Stop && (element.IsBottom ? Board.Flip(s.Layer) : s.Layer) == side))
                Smd(g, element, smd, rules.StopFrame(Math.Min(smd.Width, smd.Height)));
        }
        // Holes (not plated) are left free of mask too.
        foreach (var hole in Drc.Drills(board).Where(d => !d.Plated))
            g.Flash($"C,{N(hole.Diameter + 2 * rules.StopFrame(hole.Diameter))}", hole.At);
        foreach (var via in board.Signals.SelectMany(s => s.Vias).Where(v => v.Drill > rules.ViaStopLimit && v.Joins(side)))
        {
            var d = rules.ViaDiameter(via, side);
            g.Flash($"C,{N(d + 2 * rules.StopFrame(d))}", via.Position);
        }
    }

    // Solder paste: SMDs that take it, shrunk by the cream frame.
    private static void Paste(Board board, GerberFile g, int side)
    {
        var rules = board.Rules;
        foreach (var element in board.Elements.Values)
        {
            if (board.PackageOf(element) is not { } package)
                continue;
            foreach (var smd in package.Smds.Where(s => s.Cream && (element.IsBottom ? Board.Flip(s.Layer) : s.Layer) == side))
                Smd(g, element, smd, -rules.CreamFrame(Math.Min(smd.Width, smd.Height)));
        }
    }

    // What is drawn on a layer (packages placed, the board's drawing, texts): lines, circles, areas and letters.
    private static void Drawing(GerberFile g, Graphics view, int layer, ITextOutliner? texts)
    {
        foreach (var polygon in view.Polygons.Where(p => p.Layer == layer && p.Vertices.Count >= 3 && p.Holes.Count == 0))
        {
            g.Area(CopperGeometry.Solid(polygon.Vertices));
            if (polygon.Width > 0)
                g.Stroke([.. polygon.Vertices, polygon.Vertices[0]], polygon.Width);
        }
        foreach (var wire in view.Wires.Where(w => w.Layer == layer))
            g.Line(wire);
        foreach (var circle in view.Circles.Where(c => c.Layer == layer))
        {
            if (circle.Width == 0 && layer != 20)
                g.Flash($"C,{N(circle.Radius * 2)}", circle.Center);
            else
                g.Circle(circle.Center, circle.Radius, circle.Width);
        }
        // The board's profile shows its holes (not plated) too, as Eagle's does.
        if (layer == 20)
        {
            foreach (var hole in view.Circles.Where(c => c.Layer == Package.HoleFillLayer))
                g.Circle(hole.Center, hole.Radius, 0);
        }
        if (texts is null)
            return;
        foreach (var text in view.Texts.Where(t => t.Layer == layer && !string.IsNullOrWhiteSpace(t.Value)))
            g.Area(texts.Outline(text));
    }

    /// <summary>The drill files: one per span of layers (through holes, with pads and holes, are 1-16).</summary>
    public static List<(string Name, string Content)> Drills(Board board, string pattern)
    {
        var files = new List<(string, string)>();
        foreach (var span in Drc.Drills(board).GroupBy(d => (d.From, d.To)).OrderBy(g => g.Key.From).ThenBy(g => g.Key.To))
        {
            var name = pattern.Replace("%FROM", span.Key.From.ToString(CultureInfo.InvariantCulture)).Replace("%TO", span.Key.To.ToString(CultureInfo.InvariantCulture));
            var tools = span.GroupBy(d => Math.Round(d.Diameter, 3)).OrderByDescending(t => t.Key).ToList();
            var sb = new StringBuilder();
            sb.Append("M48\n");
            sb.Append($";GenerationSoftware,FalconEDA\n;CreationDate,{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}\n");
            sb.Append($";TF.FileFunction,{(span.All(d => !d.Plated) ? "NonPlated" : "Plated")},{span.Key.From},{span.Key.To},{(span.Key.From == 1 && span.Key.To == 16 ? "PTH" : "Blind")}\n");
            sb.Append("FMAT,2\nICI,OFF\nMETRIC,TZ,000.000\n");
            for (var i = 0; i < tools.Count; i++)
                sb.Append($"T{i + 1}C{tools[i].Key.ToString("0.000", CultureInfo.InvariantCulture)}\n");
            sb.Append("%\nG90\nM71\n");
            for (var i = 0; i < tools.Count; i++)
            {
                sb.Append($"T{i + 1}\n");
                foreach (var drill in tools[i])
                    sb.Append($"X{Math.Round(drill.At.X * 1000):0}Y{Math.Round(drill.At.Y * 1000):0}\n");
            }
            sb.Append("M30\n");
            files.Add((name, sb.ToString()));
        }
        return files;
    }

    private static string JobFile(Board board)
    {
        var outline = CopperGeometry.Outline(board);
        var b = outline is null ? new RectD(0, 0, 0, 0) : Clipper.GetBounds(outline);
        var job = new
        {
            Header = new { Comment = "All values are metric (mm)", CreationDate = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"), GenerationSoftware = new { Application = "FalconEDA", Vendor = "FalconEDA", Version = "1.0" }, Part = "Single" },
            Overall = new { LayerNumber = CopperGeometry.CopperLayers(board).Count, Name = new { ProjectId = board.Name }, Size = new { X = Math.Round(b.right - b.left, 3), Y = Math.Round(b.bottom - b.top, 3) } },
        };
        return JsonSerializer.Serialize(job, new JsonSerializerOptions { WriteIndented = true });
    }
}

/// <summary>A Gerber RS-274X file being written: apertures as they are needed, then the drawing.</summary>
public sealed class GerberFile
{
    private readonly Dictionary<string, int> _apertures = new();
    private readonly StringBuilder _body = new();
    private int _current = -1;

    private static string C(double mm) => Math.Round(mm * 1_000_000).ToString("0", CultureInfo.InvariantCulture);
    private static string XY(Point p) => $"X{C(p.X)}Y{C(p.Y)}";

    // An aperture by its definition ("C,0.25" or "R,1X0.5"), defined the first time it is used.
    private void Use(string definition)
    {
        if (!_apertures.TryGetValue(definition, out var number))
            _apertures[definition] = number = 10 + _apertures.Count;
        if (_current == number)
            return;
        _body.Append($"D{number}*\n");
        _current = number;
    }

    /// <summary>A wire: a straight line, or a true arc (G02/G03) when it is curved.</summary>
    public void Line(Wire wire)
    {
        if (Math.Abs(wire.Curve) < 1e-6)
        {
            Stroke([wire.From, wire.To], wire.Width);
            return;
        }
        var chord = wire.To - wire.From;
        var length = Math.Sqrt(chord.X * chord.X + chord.Y * chord.Y);
        if (length < 1e-9)
            return;
        var angle = wire.Curve * Math.PI / 180;
        var mid = new Point((wire.From.X + wire.To.X) / 2, (wire.From.Y + wire.To.Y) / 2);
        var offset = length / 2 / Math.Tan(angle / 2);
        var centre = new Point(mid.X - chord.Y / length * offset, mid.Y + chord.X / length * offset);
        Use($"C,{Math.Max(wire.Width, 0.0001).ToString("0.######", CultureInfo.InvariantCulture)}");
        _body.Append($"{XY(wire.From)}D02*\n");
        _body.Append(wire.Curve > 0 ? "G03*\n" : "G02*\n");
        _body.Append($"{XY(wire.To)}I{C(centre.X - wire.From.X)}J{C(centre.Y - wire.From.Y)}D01*\n");
        _body.Append("G01*\n");
    }

    /// <summary>A circle's line (a full arc).</summary>
    public void Circle(Point centre, double radius, double width)
    {
        Use($"C,{Math.Max(width, 0.0001).ToString("0.######", CultureInfo.InvariantCulture)}");
        var start = new Point(centre.X + radius, centre.Y);
        _body.Append($"{XY(start)}D02*\nG03*\n{XY(start)}I{C(-radius)}J0D01*\nG01*\n");
    }

    public void Flash(string aperture, Point at)
    {
        Use(aperture);
        _body.Append($"{XY(at)}D03*\n");
    }

    /// <summary>A line through the points, drawn with a round aperture of this width (0: the thinnest).</summary>
    public void Stroke(IReadOnlyList<Point> points, double width)
    {
        if (points.Count < 2)
            return;
        Use($"C,{Math.Max(width, 0.0001).ToString("0.######", CultureInfo.InvariantCulture)}");
        _body.Append($"{XY(points[0])}D02*\n");
        foreach (var p in points.Skip(1))
            _body.Append($"{XY(p)}D01*\n");
    }

    /// <summary>
    /// A filled area, holes and all. Gerber regions have no holes, so an area with holes is cut through each hole
    /// into pieces without, which together cover exactly the area.
    /// </summary>
    public void Area(PathsD area)
    {
        foreach (var piece in CopperGeometry.Areas(area, 0))
        {
            foreach (var outline in WithoutHoles(piece))
                Region(outline);
        }
    }

    private void Region(PathD outline)
    {
        if (outline.Count < 3)
            return;
        _body.Append("G36*\n");
        _body.Append($"X{C(outline[0].x)}Y{C(outline[0].y)}D02*\n");
        foreach (var p in outline.Skip(1))
            _body.Append($"X{C(p.x)}Y{C(p.y)}D01*\n");
        _body.Append($"X{C(outline[0].x)}Y{C(outline[0].y)}D01*\n");
        _body.Append("G37*\n");
    }

    // An area with holes cut by a vertical line through its first hole, again and again, until no piece has one.
    private static IEnumerable<PathD> WithoutHoles(Polygon area)
    {
        if (area.Holes.Count == 0)
        {
            yield return CopperGeometry.Path(area.Vertices);
            yield break;
        }
        var hole = area.Holes[0];
        var x = (hole.Min(p => p.X) + hole.Max(p => p.X)) / 2;
        var paths = CopperGeometry.Paths(area);
        var bounds = Clipper.GetBounds(paths);
        foreach (var (left, right) in new[] { (bounds.left - 1, x), (x, bounds.right + 1) })
        {
            var half = new PathsD { Clipper.MakePath(new[] { left, bounds.top - 1, right, bounds.top - 1, right, bounds.bottom + 1, left, bounds.bottom + 1 }) };
            var cut = Clipper.Intersect(Clipper.Union(paths, FillRule.EvenOdd), half, FillRule.NonZero, CopperGeometry.Precision);
            foreach (var piece in CopperGeometry.Areas(cut, 0))
            {
                foreach (var outline in WithoutHoles(piece))
                    yield return outline;
            }
        }
    }

    public string Build(IEnumerable<string> attributes)
    {
        var sb = new StringBuilder();
        sb.Append("G04 FalconEDA Gerber RS-274X export*\n");
        foreach (var attribute in attributes)
            sb.Append($"%{attribute}*%\n");
        sb.Append("%MOMM*%\n%FSLAX46Y46*%\n%LPD*%\nG75*\nG01*\n");
        foreach (var (definition, number) in _apertures.OrderBy(a => a.Value))
        {
            var parts = definition.Split(',');
            sb.Append($"%ADD{number}{parts[0]},{parts[1]}*%\n");
        }
        sb.Append(_body);
        sb.Append("M02*\n");
        return sb.ToString();
    }
}
