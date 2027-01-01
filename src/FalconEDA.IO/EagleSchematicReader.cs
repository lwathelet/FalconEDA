using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using FalconEDA.Core;

namespace FalconEDA.IO;

/// <summary>
/// Reads Eagle XML schematics (.sch), following the published Eagle DTD.
/// Elements FalconEDA does not use yet (modules, variants, SPICE data...) are skipped.
/// </summary>
public static class EagleSchematicReader
{
    public static Schematic Read(string path)
    {
        using var stream = File.OpenRead(path);
        var schematic = Read(stream);
        schematic.Name = Path.GetFileNameWithoutExtension(path);
        schematic.LastModified = File.GetLastWriteTime(path);
        return schematic;
    }

    public static Schematic Read(Stream stream)
    {
        if (IsBinaryFormat(stream))
            throw new InvalidDataException(
                "This file uses the binary format of EAGLE 5 or earlier. Open it in EAGLE 6 or later and save it to convert it to XML.");

        var document = LoadXml(stream);

        var drawing = document.Root?.Element("drawing") ?? throw new InvalidDataException("Not an Eagle file: no <drawing> element.");
        var schematicElement = drawing.Element("schematic") ?? throw new InvalidDataException("Not an Eagle schematic: no <schematic> element.");

        var schematic = new Schematic();
        schematic.Description = (string?)schematicElement.Element("description") ?? "";
        schematic.XrefFormat = (string?)schematicElement.Attribute("xreflabel") ?? schematic.XrefFormat;
        schematic.ApprovedErc.AddRange(schematicElement.Element("errors")?.Elements("approved").Select(a => Str(a, "hash")) ?? []);
        schematic.Layers.AddRange(ReadLayers(drawing));
        if (schematic.Layers.Count == 0)
            schematic.Layers.AddRange(Schematic.DefaultLayers());

        foreach (var element in schematicElement.Element("libraries")?.Elements("library") ?? [])
        {
            var library = ReadLibrary(element);
            schematic.Libraries[Library.Key(library.Name, library.Urn)] = library;
        }

        foreach (var attribute in schematicElement.Element("attributes")?.Elements("attribute") ?? [])
            schematic.Attributes[Str(attribute, "name")] = Str(attribute, "value");

        var classes = (schematicElement.Element("classes")?.Elements("class") ?? [])
            .Select(c => new NetClass(Int(c, "number"), Str(c, "name"), Dbl(c, "width"), Dbl(c, "drill"))).ToList();
        if (classes.Count > 0)
        {
            schematic.NetClasses.Clear();
            schematic.NetClasses.AddRange(classes.OrderBy(c => c.Number));
        }

        var (variants, current) = VariantXml.ReadDefs(schematicElement);
        schematic.Variants.AddRange(variants);
        schematic.CurrentVariant = current;

        foreach (var element in schematicElement.Element("parts")?.Elements("part") ?? [])
        {
            var part = new Part
            {
                Name = Str(element, "name"),
                LibraryKey = Library.Key(Str(element, "library"), Str(element, "library_urn")),
                DeviceSet = Str(element, "deviceset"),
                Device = Str(element, "device"),
                Technology = Str(element, "technology"),
                Value = (string?)element.Attribute("value"),
                Source = element,
                Variants = VariantXml.ReadPart(element),
            };
            foreach (var attribute in element.Elements("attribute"))
                part.Attributes[Str(attribute, "name")] = Str(attribute, "value");
            schematic.Parts[part.Name] = part;
        }

        foreach (var element in schematicElement.Element("sheets")?.Elements("sheet") ?? [])
            ReadSheet(element, schematic.AddSheet());
        if (schematic.Sheets.Count == 0)
            schematic.AddSheet();

        // Kept so that saving changes only what was edited.
        SourceDocuments.Set(schematic, document);

        return schematic;
    }

    /// <summary>XML files start with '&lt;' (possibly after a byte order mark or whitespace); old binary files do not.</summary>
    public static IEnumerable<Layer> ReadLayers(XElement drawing) =>
        (drawing.Element("layers")?.Elements("layer") ?? []).Select(layer => new Layer
        {
            Number = Int(layer, "number"),
            Name = Str(layer, "name"),
            Color = Int(layer, "color", 7),
            Fill = Int(layer, "fill", 1),
            Visible = Bool(layer, "visible", true),
        });

    internal static XDocument LoadXml(Stream stream) => EagleXml.Load(stream);

    internal static bool IsBinaryFormat(Stream stream)
    {
        if (!stream.CanSeek)
            return false;

        var start = stream.Position;
        var buffer = new byte[64];
        var count = stream.Read(buffer, 0, buffer.Length);
        stream.Position = start;

        var text = System.Text.Encoding.UTF8.GetString(buffer, 0, count).TrimStart('﻿', ' ', '\t', '\r', '\n');
        return text.Length > 0 && text[0] != '<';
    }

    /// <summary>Reads a library element; <paramref name="name"/> is used for library files, whose element has no name.</summary>
    public static Library ReadLibrary(XElement element, string? name = null)
    {
        var library = new Library { Name = name ?? Str(element, "name"), Urn = Str(element, "urn"), Source = element };

        foreach (var s in element.Element("symbols")?.Elements("symbol") ?? [])
        {
            var symbol = ReadSymbol(s);
            library.Symbols[symbol.Name] = symbol;
        }

        foreach (var p in element.Element("packages")?.Elements("package") ?? [])
        {
            var package = ReadPackage(p);
            library.Packages[package.Name] = package;
        }

        foreach (var ds in element.Element("devicesets")?.Elements("deviceset") ?? [])
        {
            var deviceSet = new DeviceSet
            {
                Name = Str(ds, "name"),
                Prefix = Str(ds, "prefix"),
                UserValue = Bool(ds, "uservalue", false),
                Source = ds,
            };
            foreach (var gate in ds.Element("gates")?.Elements("gate") ?? [])
                deviceSet.Gates[Str(gate, "name")] = new Gate { Name = Str(gate, "name"), Symbol = Str(gate, "symbol"), AddLevel = Str(gate, "addlevel", "next") };
            foreach (var d in ds.Element("devices")?.Elements("device") ?? [])
            {
                var device = new Device { Name = Str(d, "name"), Package = Str(d, "package") };
                foreach (var connect in d.Element("connects")?.Elements("connect") ?? [])
                    device.Connects[(Str(connect, "gate"), Str(connect, "pin"))] = Str(connect, "pad");
                foreach (var technology in d.Element("technologies")?.Elements("technology") ?? [])
                {
                    var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var attribute in technology.Elements("attribute"))
                        attributes[Str(attribute, "name")] = Str(attribute, "value");
                    device.Technologies[Str(technology, "name")] = attributes;
                }
                deviceSet.Devices[device.Name] = device;
            }
            library.DeviceSets[deviceSet.Name] = deviceSet;
        }

        return library;
    }

    /// <summary>A package element: pads, SMDs, holes and drawing.</summary>
    public static Package ReadPackage(XElement p)
    {
        var package = new Package { Name = Str(p, "name"), Description = (string?)p.Element("description") ?? "", Source = p };
        ReadGraphics(p, package.Graphics);
        foreach (var pad in p.Elements("pad"))
        {
            package.Pads.Add(new Pad
            {
                Name = Str(pad, "name"),
                Source = pad,
                Position = Pt(pad, "x", "y"),
                Drill = Dbl(pad, "drill"),
                Diameter = Dbl(pad, "diameter"),
                Rotation = Rotation.Parse((string?)pad.Attribute("rot")),
                Stop = Bool(pad, "stop", true),
                Thermals = Bool(pad, "thermals", true),
                Shape = Str(pad, "shape", "round") switch
                {
                    "square" => PadShape.Square,
                    "octagon" => PadShape.Octagon,
                    "long" => PadShape.Long,
                    "offset" => PadShape.Offset,
                    _ => PadShape.Round,
                },
            });
        }
        foreach (var smd in p.Elements("smd"))
        {
            package.Smds.Add(new Smd
            {
                Name = Str(smd, "name"),
                Source = smd,
                Position = Pt(smd, "x", "y"),
                Width = Dbl(smd, "dx"),
                Height = Dbl(smd, "dy"),
                Layer = Int(smd, "layer", 1),
                Rotation = Rotation.Parse((string?)smd.Attribute("rot")),
                Roundness = Int(smd, "roundness"),
                Stop = Bool(smd, "stop", true),
                Cream = Bool(smd, "cream", true),
                Thermals = Bool(smd, "thermals", true),
            });
        }
        foreach (var hole in p.Elements("hole"))
            package.Holes.Add(new Hole { Position = Pt(hole, "x", "y"), Drill = Dbl(hole, "drill"), Source = hole });
        return package;
    }

    /// <summary>A symbol element: drawing and pins.</summary>
    public static Symbol ReadSymbol(XElement s)
    {
        var symbol = new Symbol { Name = Str(s, "name"), Source = s };
        ReadGraphics(s, symbol.Graphics);
        foreach (var pin in s.Elements("pin"))
            symbol.Pins.Add(ReadPin(pin));
        return symbol;
    }

    private static void ReadSheet(XElement element, Sheet sheet)
    {
        sheet.Source = element;
        sheet.Description = (string?)element.Element("description") ?? "";
        if (element.Element("plain") is { } plain)
            ReadGraphics(plain, sheet.Plain);

        foreach (var i in element.Element("instances")?.Elements("instance") ?? [])
        {
            var instance = new Instance
            {
                Part = Str(i, "part"),
                Gate = Str(i, "gate"),
                Position = Pt(i, "x", "y"),
                Rotation = Rotation.Parse((string?)i.Attribute("rot")),
                Smashed = Bool(i, "smashed", false),
                Source = i,
            };
            foreach (var a in i.Elements("attribute"))
            {
                instance.Attributes.Add(new PlacedAttribute
                {
                    Name = Str(a, "name"),
                    Position = a.Attribute("x") is null ? null : Pt(a, "x", "y"),
                    Size = Dbl(a, "size", 1.778),
                    Layer = Int(a, "layer", 95),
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
            sheet.Instances.Add(instance);
        }

        foreach (var n in element.Element("nets")?.Elements("net") ?? [])
            sheet.Nets.Add(ReadNet(n));
        foreach (var b in element.Element("busses")?.Elements("bus") ?? [])
            sheet.Busses.Add(ReadNet(b));
    }

    internal static Net ReadNet(XElement element)
    {
        var net = new Net { Name = Str(element, "name"), Class = Int(element, "class"), Source = element };
        foreach (var segment in element.Elements("segment"))
        {
            net.Wires.AddRange(segment.Elements("wire").Select(ReadWire));
            net.Junctions.AddRange(segment.Elements("junction").Select(j => Pt(j, "x", "y")));
            net.PinRefs.AddRange(segment.Elements("pinref").Select(p => new PinRef(Str(p, "part"), Str(p, "gate"), Str(p, "pin"))));
            foreach (var label in segment.Elements("label"))
            {
                net.Labels.Add(new Label
                {
                    Position = Pt(label, "x", "y"),
                    Size = Dbl(label, "size", 1.778),
                    Layer = Int(label, "layer", 95),
                    Rotation = Rotation.Parse((string?)label.Attribute("rot")),
                    Align = Align.Parse((string?)label.Attribute("align")),
                    Xref = Bool(label, "xref", false),
                    Font = Str(label, "font", "proportional"),
                    Ratio = Int(label, "ratio", 8),
                    Source = label,
                });
            }
        }
        return net;
    }

    internal static void ReadGraphics(XElement element, Graphics graphics)
    {
        graphics.Wires.AddRange(element.Elements("wire").Select(ReadWire));
        graphics.Dimensions.AddRange(element.Elements("dimension").Select(ReadDimension));

        foreach (var c in element.Elements("circle"))
            graphics.Circles.Add(new Circle { Center = Pt(c, "x", "y"), Radius = Dbl(c, "radius"), Width = Dbl(c, "width"), Layer = Int(c, "layer"), Source = c });

        foreach (var p in element.Elements("polygon"))
        {
            graphics.Polygons.Add(new Polygon
            {
                Vertices = p.Elements("vertex").Select(v => Pt(v, "x", "y")).ToList(),
                Width = Dbl(p, "width"),
                Layer = Int(p, "layer"),
                Source = p,
            });
        }

        foreach (var r in element.Elements("rectangle"))
        {
            var a = Pt(r, "x1", "y1");
            var b = Pt(r, "x2", "y2");
            graphics.Rectangles.Add(new Rectangle
            {
                Min = new Point(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)),
                Max = new Point(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)),
                Layer = Int(r, "layer"),
                Rotation = Rotation.Parse((string?)r.Attribute("rot")),
                Source = r,
            });
        }

        foreach (var t in element.Elements("text"))
        {
            graphics.Texts.Add(new Text
            {
                Value = t.Value,
                Position = Pt(t, "x", "y"),
                Size = Dbl(t, "size", 1.778),
                Layer = Int(t, "layer"),
                Rotation = Rotation.Parse((string?)t.Attribute("rot")),
                Align = Align.Parse((string?)t.Attribute("align")),
                Font = Str(t, "font", "proportional"),
                Ratio = Int(t, "ratio", 8),
                LineDistance = Int(t, "distance", 50),
                Source = t,
            });
        }

        foreach (var f in element.Elements("frame"))
        {
            var a = Pt(f, "x1", "y1");
            var b = Pt(f, "x2", "y2");
            graphics.Frames.Add(new Frame
            {
                Min = new Point(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)),
                Max = new Point(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)),
                Columns = Int(f, "columns"),
                Rows = Int(f, "rows"),
                Layer = Int(f, "layer"),
            });
        }
    }

    internal static Dimension ReadDimension(XElement d) => new()
    {
        From = Pt(d, "x1", "y1"),
        To = Pt(d, "x2", "y2"),
        At = Pt(d, "x3", "y3"),
        Layer = Int(d, "layer"),
        Type = Dimension.ParseType((string?)d.Attribute("dtype")),
        Width = Dbl(d, "width", 0.13),
        ExtWidth = Dbl(d, "extwidth"),
        ExtLength = Dbl(d, "extlength"),
        ExtOffset = Dbl(d, "extoffset"),
        TextSize = Dbl(d, "textsize", 1.27),
        TextRatio = Int(d, "textratio", 8),
        Unit = Str(d, "unit", "mm"),
        Precision = Int(d, "precision", 2),
        ShowUnit = Str(d, "visible", "no") == "yes",
        Source = d,
    };

    internal static Wire ReadWire(XElement w) => new()
    {
        From = Pt(w, "x1", "y1"),
        To = Pt(w, "x2", "y2"),
        Width = Dbl(w, "width"),
        Layer = Int(w, "layer"),
        Curve = Dbl(w, "curve"),
        Style = Str(w, "style", "continuous"),
        Cap = Str(w, "cap", "round"),
        Source = w,
    };

    private static Pin ReadPin(XElement p) => new()
    {
        Name = Str(p, "name"),
        Source = p,
        Position = Pt(p, "x", "y"),
        Rotation = Rotation.Parse((string?)p.Attribute("rot")),
        Length = Str(p, "length", "long") switch
        {
            "point" => PinLength.Point,
            "short" => PinLength.Short,
            "middle" => PinLength.Middle,
            _ => PinLength.Long,
        },
        Visible = Str(p, "visible", "both") switch
        {
            "off" => PinVisible.Off,
            "pad" => PinVisible.Pad,
            "pin" => PinVisible.Pin,
            _ => PinVisible.Both,
        },
        Direction = Str(p, "direction", "io"),
        SwapLevel = Int(p, "swaplevel"),
        Function = Str(p, "function", "none") switch
        {
            "dot" => PinFunction.Dot,
            "clk" => PinFunction.Clock,
            "dotclk" => PinFunction.DotClock,
            _ => PinFunction.None,
        },
    };

    internal static string Str(XElement e, string name, string fallback = "") =>
        (string?)e.Attribute(name) is { } value ? EagleXml.Unprotect(value) : fallback;

    internal static double Dbl(XElement e, string name, double fallback = 0) =>
        (string?)e.Attribute(name) is { } s ? double.Parse(s, CultureInfo.InvariantCulture) : fallback;

    internal static int Int(XElement e, string name, int fallback = 0) =>
        (string?)e.Attribute(name) is { } s ? int.Parse(s, CultureInfo.InvariantCulture) : fallback;

    internal static bool Bool(XElement e, string name, bool fallback) =>
        (string?)e.Attribute(name) is { } s ? s == "yes" : fallback;

    internal static Point Pt(XElement e, string x, string y) => new(Dbl(e, x), Dbl(e, y));
}
