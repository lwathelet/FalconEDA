using System.Globalization;
using System.Xml.Linq;
using FalconEDA.Core;
using static FalconEDA.IO.EagleSchematicReader;

namespace FalconEDA.IO;

/// <summary>Reads Eagle board files (.brd): layers, drawing and outline, the packages' libraries, elements and signals.</summary>
public static class EagleBoardReader
{
    public static Board Read(XDocument document, string name)
    {
        var drawing = document.Root?.Element("drawing") ?? throw new InvalidDataException("Not an Eagle file: no <drawing> element.");
        var element = drawing.Element("board") ?? throw new InvalidDataException("Not an Eagle board: no <board> element.");
        var board = new Board { Name = name };
        board.Layers.AddRange(ReadLayers(drawing));

        if (element.Element("plain") is { } plain)
        {
            ReadGraphics(plain, board.Plain);
            foreach (var hole in plain.Elements("hole"))
                board.Holes.Add(new Hole { Position = Pt(hole, "x", "y"), Drill = Dbl(hole, "drill"), Source = hole });
        }

        foreach (var library in element.Element("libraries")?.Elements("library") ?? [])
        {
            var read = ReadLibrary(library);
            board.Libraries[Library.Key(read.Name, read.Urn)] = read;
        }

        if (element.Element("designrules") is { } designrules)
        {
            board.Rules.Name = Str(designrules, "name");
            foreach (var description in designrules.Elements("description"))
                board.Rules.Descriptions[Str(description, "language", "en")] = description.Value;
            foreach (var param in designrules.Elements("param"))
                board.Rules.Values[Str(param, "name")] = Str(param, "value");
        }
        foreach (var approved in element.Element("errors")?.Elements("approved") ?? [])
            board.ApprovedErrors.Add(Str(approved, "hash"));

        foreach (var attribute in element.Element("attributes")?.Elements("attribute") ?? [])
            board.Attributes[Str(attribute, "name")] = Str(attribute, "value");

        var classes = (element.Element("classes")?.Elements("class") ?? [])
            .Select(c => new NetClass(Int(c, "number"), Str(c, "name"), Dbl(c, "width"), Dbl(c, "drill"))).ToList();
        if (classes.Count > 0)
        {
            board.NetClasses.Clear();
            board.NetClasses.AddRange(classes);
        }

        var (variants, current) = VariantXml.ReadDefs(element);
        board.Variants.AddRange(variants);
        board.CurrentVariant = current;
        foreach (var e in element.Element("elements")?.Elements("element") ?? [])
        {
            var placed = new Element
            {
                Name = Str(e, "name"),
                LibraryKey = Library.Key(Str(e, "library"), Str(e, "library_urn")),
                Package = Str(e, "package"),
                Value = Str(e, "value"),
                Position = Pt(e, "x", "y"),
                Rotation = Rotation.Parse((string?)e.Attribute("rot")),
                Locked = Bool(e, "locked", false),
                Smashed = Bool(e, "smashed", false),
                Populate = Bool(e, "populate", true),
                Source = e,
            };
            foreach (var a in e.Elements("attribute"))
            {
                placed.Attributes.Add(new PlacedAttribute
                {
                    Name = Str(a, "name"),
                    Position = a.Attribute("x") is null ? null : Pt(a, "x", "y"),
                    Size = Dbl(a, "size", 1.778),
                    Layer = Int(a, "layer", 25),
                    Rotation = Rotation.Parse((string?)a.Attribute("rot")),
                    Align = Align.Parse((string?)a.Attribute("align")),
                    Font = Str(a, "font", "proportional"),
                    Ratio = Int(a, "ratio", 8),
                    Display = Str(a, "display", "value") switch
                    {
                        "off" => AttributeDisplay.Off,
                        "name" => AttributeDisplay.Name,
                        "both" => AttributeDisplay.Both,
                        _ => AttributeDisplay.Value,
                    },
                });
            }
            board.Elements[placed.Name] = placed;
        }

        foreach (var s in element.Element("signals")?.Elements("signal") ?? [])
        {
            var signal = new Signal { Name = Str(s, "name"), Class = Int(s, "class"), Source = s };
            foreach (var c in s.Elements("contactref"))
                signal.Contacts.Add((Str(c, "element"), Str(c, "pad")));
            signal.Wires.AddRange(s.Elements("wire").Select(ReadWire));
            foreach (var v in s.Elements("via"))
            {
                var extent = Str(v, "extent", "1-16").Split('-');
                signal.Vias.Add(new Via
                {
                    Position = Pt(v, "x", "y"),
                    Drill = Dbl(v, "drill"),
                    Diameter = Dbl(v, "diameter"),
                    Shape = Str(v, "shape", "round") switch { "square" => PadShape.Square, "octagon" => PadShape.Octagon, _ => PadShape.Round },
                    From = int.TryParse(extent[0], out var from) ? from : 1,
                    To = extent.Length > 1 && int.TryParse(extent[1], out var to) ? to : 16,
                    Source = v,
                });
            }
            foreach (var p in s.Elements("polygon"))
            {
                signal.Polygons.Add(new Polygon
                {
                    Vertices = p.Elements("vertex").Select(v => Pt(v, "x", "y")).ToList(),
                    Width = Dbl(p, "width"),
                    Layer = Int(p, "layer"),
                    Isolate = Dbl(p, "isolate"),
                    Rank = Int(p, "rank", 1),
                    Thermals = Bool(p, "thermals", true),
                    Orphans = Bool(p, "orphans", false),
                    Source = p,
                });
            }
            board.Signals.Add(signal);
        }
        return board;
    }
}

/// <summary>A board file open in FalconEDA. While nothing is changed it is saved exactly as it was read.</summary>
public sealed class BoardDocument
{
    private readonly byte[] _original;

    private BoardDocument(XDocument document, Board board, string path, byte[] original)
    {
        Document = document;
        Board = board;
        Path = path;
        _original = original;
    }

    public XDocument Document { get; }
    public Board Board { get; }
    public string Path { get; private set; }
    public bool IsModified { get; set; }

    public static BoardDocument Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.SkipWhile(b => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or 0xEF or 0xBB or 0xBF).FirstOrDefault() != '<')
            throw new InvalidDataException("This is a board in Eagle's old binary format (before Eagle 6). Open it in Eagle and save it once to convert it to XML.");
        using var stream = new MemoryStream(bytes);
        var document = EagleXml.Load(stream);
        var board = EagleBoardReader.Read(document, System.IO.Path.GetFileNameWithoutExtension(path));
        return new BoardDocument(document, board, path, bytes);
    }

    /// <summary>
    /// Saves the board. Unchanged, it is written byte for byte as read; edited, the parts, tracks and vias that
    /// changed are written into the XML read, and the file it replaces is kept as a backup (.b#1).
    /// </summary>
    public void Save(string? path = null)
    {
        path ??= Path;
        if (IsModified)
        {
            EagleBoardWriter.Update(Document, Board);
            SafeFile.Write(path, 'b', stream => EagleXml.Save(Document, stream));
        }
        else if (!string.Equals(System.IO.Path.GetFullPath(path), System.IO.Path.GetFullPath(Path), StringComparison.OrdinalIgnoreCase) && File.Exists(path))
            SafeFile.Write(path, 'b', stream => stream.Write(_original));
        else
            File.WriteAllBytes(path, _original);
        Path = path;
    }

    /// <summary>The board's grid as the file keeps it (Eagle's &lt;grid&gt;), or the usual board grid if it has none.</summary>
    public GridSettings GridSettings
    {
        get
        {
            var grid = Document.Root?.Element("drawing")?.Element("grid");
            var settings = GridSettings.BoardDefault();
            if (grid is null)
                return settings;
            static Unit? UnitOf(string? name) => name switch { "inch" => Unit.Inch, "mil" => Unit.Mil, "mic" => Unit.Mic, "mm" => Unit.Mm, _ => null };
            static double? NumberOf(string? text) =>
                double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;
            if (NumberOf((string?)grid.Attribute("distance")) is { } size)
            {
                settings.Size = size;
                settings.Unit = UnitOf((string?)grid.Attribute("unitdist")) ?? Unit.Mm;
            }
            if (NumberOf((string?)grid.Attribute("altdistance")) is { } alt)
            {
                settings.AltSize = alt;
                settings.AltUnit = UnitOf((string?)grid.Attribute("altunitdist")) ?? Unit.Mm;
            }
            if (int.TryParse((string?)grid.Attribute("multiple"), out var multiple) && multiple > 0)
                settings.Multiple = multiple;
            settings.Visible = (string?)grid.Attribute("display") != "no";
            settings.Style = (string?)grid.Attribute("style") == "dots" ? GridStyle.Dots : GridStyle.Lines;
            return settings;
        }
    }

    /// <summary>The board's grid in mm (Eagle's &lt;grid distance unitdist&gt;), or 0 if it has none.</summary>
    public double Grid
    {
        get
        {
            var grid = Document.Root?.Element("drawing")?.Element("grid");
            if (grid is null || !double.TryParse((string?)grid.Attribute("distance"), NumberStyles.Float, CultureInfo.InvariantCulture, out var distance))
                return 0;
            return distance * ((string?)grid.Attribute("unitdist") switch
            {
                "inch" => 25.4,
                "mil" => 0.0254,
                "mic" => 0.001,
                _ => 1,
            });
        }
    }
}
