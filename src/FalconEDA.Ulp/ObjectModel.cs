using System.Globalization;
using System.Xml.Linq;
using FalconEDA.Core;
using CoreLibrary = FalconEDA.Core.Library;
using CorePackage = FalconEDA.Core.Package;
using CoreSymbol = FalconEDA.Core.Symbol;
using Board = FalconEDA.Core.Board;

namespace FalconEDA.Ulp;

/// <summary>
/// The design as a ULP sees it: FalconEDA's board, schematic and library objects as Eagle's UL_ object types, with
/// coordinates and sizes in Eagle's internal unit (1/320000 mm).
/// </summary>
public static class UlpModel
{
    public static int U(double mm) => (int)Math.Round(mm * Interpreter.UnitsPerMm);

    private static object?[] Items<T>(IEnumerable<T> items) => items.Select(i => (object?)i).ToArray();

    private static string Xml(object? source, string element) =>
        source is XElement e ? (string?)e.Element(element) ?? "" : "";

    // The first line of a description, as Eagle's headline.
    private static string Headline(string description)
    {
        var plain = System.Text.RegularExpressions.Regex.Replace(description, "<[^>]+>", "\n");
        return plain.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
    }

    private static UlpObject VariantDef(string name) => new UlpRecord("UL_VARIANTDEF").Member("name", () => name);

    public static UlpObject Area(double x1, double y1, double x2, double y2) => new UlpRecord("UL_AREA")
        .Member("x1", () => U(x1)).Member("y1", () => U(y1)).Member("x2", () => U(x2)).Member("y2", () => U(y2));

    private static UlpObject AreaOf(IEnumerable<Point> points)
    {
        var list = points.ToList();
        if (list.Count == 0)
            return Area(0, 0, 0, 0);
        return Area(list.Min(p => p.X), list.Min(p => p.Y), list.Max(p => p.X), list.Max(p => p.Y));
    }

    private static IEnumerable<Point> PointsOf(Graphics g) =>
        g.Wires.SelectMany(w => new[] { w.From, w.To })
            .Concat(g.Circles.SelectMany(c => new[] { c.Center - new Point(c.Radius, c.Radius), c.Center + new Point(c.Radius, c.Radius) }))
            .Concat(g.Rectangles.SelectMany(r => new[] { r.Min, r.Max }))
            .Concat(g.Polygons.SelectMany(p => p.Vertices))
            .Concat(g.Texts.Select(t => t.Position))
            .Concat(g.Frames.SelectMany(f => new[] { f.Min, f.Max }));

    private static UlpObject Grid(GridSettings? grid)
    {
        grid ??= new GridSettings();
        int Unit(Unit unit) => unit switch { Core.Unit.Mic => 0, Core.Unit.Mm => 1, Core.Unit.Mil => 2, _ => 3 };
        return new UlpRecord("UL_GRID")
            .Member("distance", () => grid.Size)
            .Member("dots", () => grid.Style == GridStyle.Dots ? 1 : 0)
            .Member("multiple", () => grid.Multiple)
            .Member("on", () => grid.Visible ? 1 : 0)
            .Member("unit", () => Unit(grid.Unit))
            .Member("unitdist", () => Unit(grid.Unit));
    }

    // ----- Shapes -----

    /// <summary>A dimension, with the lines and texts it is drawn with as its wires() and texts().</summary>
    public static UlpObject Dimension(Core.Dimension d, Transform? t = null)
    {
        var placed = d.Clone();
        if (t is { } transform)
            placed.Transform(transform.Apply);
        var drawn = Core.Dimension.Drawn([placed], p => p, false);
        return new UlpRecord("UL_DIMENSION", d)
            .Member("x1", () => U(placed.From.X)).Member("y1", () => U(placed.From.Y))
            .Member("x2", () => U(placed.To.X)).Member("y2", () => U(placed.To.Y))
            .Member("x3", () => U(placed.At.X)).Member("y3", () => U(placed.At.Y))
            .Member("layer", () => t is { Rotation.Mirror: true } ? Core.Board.Flip(d.Layer) : d.Layer)
            .Member("dtype", () => (int)d.Type)
            .Member("width", () => U(d.Width)).Member("extwidth", () => U(d.ExtWidth))
            .Member("extlength", () => U(d.ExtLength)).Member("extoffset", () => U(d.ExtOffset))
            .Member("size", () => U(d.TextSize)).Member("ratio", () => d.TextRatio)
            .Member("unit", () => d.Unit switch { "mic" => 0, "mil" => 2, "inch" => 3, _ => 1 })
            .Member("precision", () => d.Precision)
            .Member("visible", () => d.ShowUnit ? 1 : 0)
            .LoopMember("wires", () => drawn.Wires.Select(w => (object?)Wire(w)))
            .LoopMember("texts", () => drawn.Texts.Select(x => (object?)Text(x)));
    }

    public static UlpObject Wire(Wire w, Transform? t = null)
    {
        var from = t?.Apply(w.From) ?? w.From;
        var to = t?.Apply(w.To) ?? w.To;
        var layer = t is { Rotation.Mirror: true } ? Core.Board.Flip(w.Layer) : w.Layer;
        var curve = t is { Rotation.Mirror: true } ? -w.Curve : w.Curve;
        UlpRecord? record = null;
        record = new UlpRecord("UL_WIRE", w)
            .Member("x1", () => U(from.X)).Member("y1", () => U(from.Y)).Member("x2", () => U(to.X)).Member("y2", () => U(to.Y))
            .Member("width", () => U(w.Width))
            .Member("layer", () => layer)
            .Member("curve", () => curve)
            .Member("cap", () => w.Cap == "flat" ? 0 : 1)
            .Member("style", () => w.Style switch { "longdash" => 1, "shortdash" => 2, "dashdot" => 3, _ => 0 })
            .Member("arc", () => curve == 0 ? null : Arc(from, to, curve, w.Width, layer, w.Cap))
            .LoopMember("pieces", () => new object?[] { record });
        return record;
    }

    private static UlpObject Arc(Point from, Point to, double curve, double width, int layer, string cap)
    {
        // The centre: on the chord's middle normal, so the arc from 'from' to 'to' turns through 'curve' degrees.
        var chord = from.DistanceTo(to);
        var half = curve * Math.PI / 360;
        var radius = chord / (2 * Math.Sin(Math.Abs(half)));
        var mid = new Point((from.X + to.X) / 2, (from.Y + to.Y) / 2);
        var d = Math.Sqrt(Math.Max(0, radius * radius - chord * chord / 4));
        var nx = -(to.Y - from.Y) / chord;
        var ny = (to.X - from.X) / chord;
        var sign = Math.Abs(curve) > 180 ? -Math.Sign(curve) : Math.Sign(curve);
        var center = new Point(mid.X + sign * nx * d, mid.Y + sign * ny * d);
        double Angle(Point p) => (Math.Atan2(p.Y - center.Y, p.X - center.X) * 180 / Math.PI + 360) % 360;
        var (a1, a2) = curve > 0 ? (Angle(from), Angle(to)) : (Angle(to), Angle(from));
        if (a2 <= a1)
            a2 += 360;
        var (start, end) = curve > 0 ? (from, to) : (to, from);
        return new UlpRecord("UL_ARC")
            .Member("angle1", () => a1).Member("angle2", () => a2)
            .Member("cap", () => cap == "flat" ? 0 : 1)
            .Member("layer", () => layer)
            .Member("radius", () => U(radius))
            .Member("width", () => U(width))
            .Member("x1", () => U(start.X)).Member("y1", () => U(start.Y)).Member("x2", () => U(end.X)).Member("y2", () => U(end.Y))
            .Member("xc", () => U(center.X)).Member("yc", () => U(center.Y));
    }

    public static UlpObject Circle(Circle c, Transform? t = null)
    {
        var center = t?.Apply(c.Center) ?? c.Center;
        var layer = t is { Rotation.Mirror: true } ? Core.Board.Flip(c.Layer) : c.Layer;
        return new UlpRecord("UL_CIRCLE", c)
            .Member("x", () => U(center.X)).Member("y", () => U(center.Y))
            .Member("radius", () => U(c.Radius)).Member("width", () => U(c.Width)).Member("layer", () => layer);
    }

    public static UlpObject Rectangle(Rectangle r, Transform? t = null)
    {
        var a = t?.Apply(r.Min) ?? r.Min;
        var b = t?.Apply(r.Max) ?? r.Max;
        var layer = t is { Rotation.Mirror: true } ? Core.Board.Flip(r.Layer) : r.Layer;
        return new UlpRecord("UL_RECTANGLE", r)
            .Member("x1", () => U(Math.Min(a.X, b.X))).Member("y1", () => U(Math.Min(a.Y, b.Y)))
            .Member("x2", () => U(Math.Max(a.X, b.X))).Member("y2", () => U(Math.Max(a.Y, b.Y)))
            .Member("angle", () => r.Rotation.Angle).Member("layer", () => layer);
    }

    public static UlpObject Polygon(Polygon p, Transform? t = null)
    {
        var layer = t is { Rotation.Mirror: true } ? Core.Board.Flip(p.Layer) : p.Layer;
        IEnumerable<object?> Edges()
        {
            var v = p.Vertices.Select(x => t?.Apply(x) ?? x).ToList();
            for (var i = 0; i < v.Count; i++)
                yield return Wire(new Wire { From = v[i], To = v[(i + 1) % v.Count], Width = p.Width, Layer = layer });
        }
        return new UlpRecord("UL_POLYGON", p)
            .Member("layer", () => layer).Member("width", () => U(p.Width)).Member("isolate", () => U(p.Isolate))
            .Member("rank", () => p.Rank).Member("pour", () => 0).Member("spacing", () => U(Math.Max(p.Width, 0.1)))
            .Member("thermals", () => p.Thermals ? 1 : 0).Member("orphans", () => p.Orphans ? 1 : 0)
            .LoopMember("wires", Edges).LoopMember("contours", Edges).LoopMember("fillings", () => []);
    }

    public static UlpObject Text(Text x, Transform? t = null)
    {
        var at = t?.Apply(x.Position) ?? x.Position;
        var rotation = t is { } tr ? Combine(tr.Rotation, x.Rotation) : x.Rotation;
        var layer = t is { Rotation.Mirror: true } ? Core.Board.Flip(x.Layer) : x.Layer;
        return TextRecord(x.Value, at, x.Size, layer, rotation, x.Ratio, x.Font, x.Align, x);
    }

    private static UlpObject TextRecord(string value, Point at, double size, int layer, Rotation rotation, int ratio, string font, Align align, object? source) =>
        new UlpRecord("UL_TEXT", source)
            .Member("value", () => value)
            .Member("x", () => U(at.X)).Member("y", () => U(at.Y))
            .Member("size", () => U(size)).Member("layer", () => layer)
            .Member("angle", () => rotation.Angle).Member("mirror", () => rotation.Mirror ? 1 : 0).Member("spin", () => rotation.Spin ? 1 : 0)
            .Member("ratio", () => ratio).Member("font", () => font switch { "vector" => 0, "fixed" => 2, _ => 1 })
            .Member("align", () => AlignCode(align)).Member("linedistance", () => 50)
            .LoopMember("wires", () => []);

    private static int AlignCode(Align a) => (a.V switch { VAlign.Bottom => 0, VAlign.Center => 3, _ => 6 }) + (a.H switch { HAlign.Left => 0, HAlign.Center => 1, _ => 2 });

    private static Rotation Combine(Rotation outer, Rotation inner) =>
        new((outer.Angle + (outer.Mirror ? -inner.Angle : inner.Angle) + 720) % 360, outer.Mirror != inner.Mirror, inner.Spin);

    public static UlpObject Frame(Frame f, Transform? t = null) => new UlpRecord("UL_FRAME", f)
        .Member("x1", () => U(f.Min.X)).Member("y1", () => U(f.Min.Y)).Member("x2", () => U(f.Max.X)).Member("y2", () => U(f.Max.Y))
        .Member("columns", () => f.Columns).Member("rows", () => f.Rows).Member("border", () => 15).Member("layer", () => f.Layer)
        .LoopMember("texts", () => []).LoopMember("wires", () => []);

    public static UlpObject Hole(Hole h, Transform? t = null)
    {
        var at = t?.Apply(h.Position) ?? h.Position;
        return new UlpRecord("UL_HOLE", h)
            .Member("x", () => U(at.X)).Member("y", () => U(at.Y))
            .Member("drill", () => U(h.Drill)).Member("drillsymbol", () => 0)
            .IndexedMember("diameter", _ => U(h.Drill));
    }

    public static UlpObject Layer(Layer l, Func<int, bool>? used = null) => new UlpRecord("UL_LAYER", l)
        .Member("number", () => l.Number).Member("name", () => l.Name).Member("color", () => l.Color).Member("fill", () => l.Fill)
        .Member("visible", () => l.Visible ? 1 : 0).Member("used", () => used?.Invoke(l.Number) == true ? 1 : 0);

    public static UlpObject Class(NetClass c) => new UlpRecord("UL_CLASS", c)
        .Member("number", () => c.Number).Member("name", () => c.Name).Member("width", () => U(c.Width)).Member("drill", () => U(c.Drill))
        .IndexedMember("clearance", _ => 0);

    private static UlpObject Attribute(string name, string value, int display = 1, Text? text = null) => new UlpRecord("UL_ATTRIBUTE")
        .Member("name", () => name).Member("value", () => value).Member("defaultvalue", () => value)
        .Member("constant", () => 0).Member("display", () => display)
        .Member("text", () => text is null ? null : Text(text));

    private static IEnumerable<object?> GraphicsLoop(Graphics g, string member, Transform? t) => member switch
    {
        "wires" => g.Wires.Select(w => (object?)Wire(w, t)),
        "circles" => g.Circles.Select(c => (object?)Circle(c, t)),
        "rectangles" => g.Rectangles.Select(r => (object?)Rectangle(r, t)),
        "polygons" => g.Polygons.Select(p => (object?)Polygon(p, t)),
        "texts" => g.Texts.Select(x => (object?)Text(x, t)),
        "frames" => g.Frames.Select(f => (object?)Frame(f, t)),
        _ => [],
    };

    private static UlpRecord WithGraphics(this UlpRecord r, Graphics g, Transform? t = null)
    {
        foreach (var member in new[] { "wires", "circles", "rectangles", "polygons", "texts", "frames" })
            r.LoopMember(member, () => GraphicsLoop(g, member, t));
        r.LoopMember("dimensions", () => g.Dimensions.Select(d => (object?)Dimension(d, t)));
        return r;
    }

    // ----- Packages and contacts -----

    /// <summary>A package; in an element it is placed (coordinates on the board, mirrored on the bottom).</summary>
    public static UlpObject Package(CorePackage p, string library, Transform? t = null, Func<string, string>? signalOf = null)
    {
        var record = new UlpRecord("UL_PACKAGE", p)
            .Member("name", () => p.Name)
            .Member("description", () => p.Description)
            .Member("headline", () => Headline(p.Description))
            .Member("library", () => library)
            .Member("libraryurn", () => "").Member("libraryversion", () => 0).Member("urn", () => "")
            .Member("locallymodified", () => 0).Member("librarylocallymodified", () => 0)
            .Member("area", () => AreaOf(PointsOf(p.Graphics).Concat(p.Pads.Select(x => x.Position)).Concat(p.Smds.Select(x => x.Position))
                .Select(x => t?.Apply(x) ?? x)))
            .LoopMember("contacts", () => p.Pads.Select(x => (object?)Contact(x, null, t, signalOf))
                .Concat(p.Smds.Select(x => (object?)Contact(null, x, t, signalOf))))
            .LoopMember("holes", () => p.Holes.Select(h => (object?)Hole(h, t)))
            .WithGraphics(p.Graphics, t);
        return record;
    }

    private static UlpObject Contact(Pad? pad, Smd? smd, Transform? t, Func<string, string>? signalOf)
    {
        var name = pad?.Name ?? smd!.Name;
        var local = pad?.Position ?? smd!.Position;
        var at = t?.Apply(local) ?? local;
        return new UlpRecord("UL_CONTACT", (object?)pad ?? smd)
            .Member("name", () => name)
            .Member("x", () => U(at.X)).Member("y", () => U(at.Y))
            .Member("signal", () => signalOf?.Invoke(name) ?? "")
            .Member("pad", () => pad is null ? null : Pad(pad, t, signalOf))
            .Member("smd", () => smd is null ? null : Smd(smd, t, signalOf))
            .LoopMember("polygons", () => []).LoopMember("wires", () => []);
    }

    private static int PadShape(PadShape s) => s switch
    {
        Core.PadShape.Square => 0,
        Core.PadShape.Round => 1,
        Core.PadShape.Octagon => 2,
        Core.PadShape.Long => 3,
        _ => 4,
    };

    private static UlpObject Pad(Pad pad, Transform? t, Func<string, string>? signalOf)
    {
        var at = t?.Apply(pad.Position) ?? pad.Position;
        var angle = t is { } tr ? Combine(tr.Rotation, pad.Rotation).Angle : pad.Rotation.Angle;
        return new UlpRecord("UL_PAD", pad)
            .Member("name", () => pad.Name)
            .Member("x", () => U(at.X)).Member("y", () => U(at.Y))
            .Member("angle", () => angle)
            .Member("drill", () => U(pad.Drill)).Member("drillsymbol", () => 0)
            .Member("elongation", () => pad.Shape is Core.PadShape.Long or Core.PadShape.Offset ? 100 : 0)
            .Member("flags", () => (pad.Stop ? 1 : 0) | (pad.Thermals ? 4 : 0))
            .Member("signal", () => signalOf?.Invoke(pad.Name) ?? "")
            .IndexedMember("diameter", _ => U(pad.ShownDiameter))
            .IndexedMember("shape", _ => PadShape(pad.Shape));
    }

    private static UlpObject Smd(Smd smd, Transform? t, Func<string, string>? signalOf)
    {
        var at = t?.Apply(smd.Position) ?? smd.Position;
        var angle = t is { } tr ? Combine(tr.Rotation, smd.Rotation).Angle : smd.Rotation.Angle;
        var layer = t is { Rotation.Mirror: true } ? Core.Board.Flip(smd.Layer) : smd.Layer;
        return new UlpRecord("UL_SMD", smd)
            .Member("name", () => smd.Name)
            .Member("x", () => U(at.X)).Member("y", () => U(at.Y))
            .Member("angle", () => angle)
            .Member("layer", () => layer)
            .Member("roundness", () => smd.Roundness)
            .Member("flags", () => (smd.Stop ? 1 : 0) | (smd.Cream ? 2 : 0) | (smd.Thermals ? 4 : 0))
            .Member("signal", () => signalOf?.Invoke(smd.Name) ?? "")
            .IndexedMember("dx", _ => U(smd.Width))
            .IndexedMember("dy", _ => U(smd.Height));
    }

    // ----- Board -----

    /// <summary>A board as UL_BOARD; <paramref name="path"/> is its file (B.name), <paramref name="grid"/> its grid.</summary>
    public static UlpObject Board(Board board, string path, GridSettings? grid = null)
    {
        var elements = new Dictionary<string, UlpObject>();
        string SignalOf(string element, string pad) =>
            board.Signals.FirstOrDefault(s => s.Contacts.Contains((element, pad)))?.Name ?? "";
        UlpObject ElementOf(Element e)
        {
            if (!elements.TryGetValue(e.Name, out var wrapped))
                elements[e.Name] = wrapped = Element(board, e, pad => SignalOf(e.Name, pad));
            return wrapped;
        }
        var signals = board.Signals.Select(s => (object?)Signal(board, s, ElementOf)).ToList();
        bool Used(int layer) =>
            board.Signals.Any(s => s.Wires.Any(w => w.Layer == layer) || s.Polygons.Any(p => p.Layer == layer))
            || board.Plain.Wires.Any(w => w.Layer == layer) || board.Plain.Texts.Any(t => t.Layer == layer);
        var description = board.Attributes.GetValueOrDefault("description", "");
        return new UlpRecord("UL_BOARD", board)
            .Member("name", () => path.Replace('\\', '/'))
            .Member("area", () => AreaOf(PointsOf(board.Plain).Concat(board.Elements.Values.Select(e => e.Position))
                .Concat(board.Signals.SelectMany(s => s.Wires.SelectMany(w => new[] { w.From, w.To })))))
            .Member("grid", () => Grid(grid))
            .Member("description", () => description)
            .Member("headline", () => Headline(description))
            .Member("alwaysvectorfont", () => 0).Member("verticaltext", () => 0).Member("checked", () => 1)
            .LoopMember("attributes", () => board.Attributes.Select(a => (object?)Attribute(a.Key, a.Value)))
            .LoopMember("classes", () => board.NetClasses.Select(c => (object?)Class(c)))
            .LoopMember("elements", () => board.Elements.Values.Select(e => (object?)ElementOf(e)))
            .LoopMember("errors", () => []).LoopMember("variantdefs", () => board.Variants.Select(v => (object?)VariantDef(v)))
            .LoopMember("holes", () => board.Holes.Select(h => (object?)Hole(h)))
            .LoopMember("layers", () => board.Layers.Select(l => (object?)Layer(l, Used)))
            .LoopMember("libraries", () => board.Libraries.Values.Select(l => (object?)Library(l)))
            .LoopMember("signals", () => signals)
            .WithGraphics(board.Plain);
    }

    private static UlpObject Element(Board board, Element e, Func<string, string> signalOf)
    {
        var library = board.Libraries.TryGetValue(e.LibraryKey, out var l) ? l : null;
        var package = board.PackageOf(e);
        var transform = e.Transform;
        var attributes = (e.Source as XElement)?.Elements("attribute")
            .Select(a => ((string?)a.Attribute("name") ?? "", (string?)a.Attribute("value") ?? ""))
            .Where(a => a.Item2.Length > 0 || true)
            .GroupBy(a => a.Item1, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Item2, StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string AttributeValue(string name) => name.ToUpperInvariant() switch
        {
            "NAME" => e.Name,
            "VALUE" => e.Value,
            _ => attributes.GetValueOrDefault(name, ""),
        };
        return new UlpRecord("UL_ELEMENT", e)
            .Member("name", () => e.Name)
            .Member("value", () => e.Value)
            .Member("x", () => U(e.Position.X)).Member("y", () => U(e.Position.Y))
            .Member("angle", () => e.Rotation.Angle)
            .Member("mirror", () => e.Rotation.Mirror ? 1 : 0)
            .Member("spin", () => e.Rotation.Spin ? 1 : 0)
            .Member("locked", () => e.Locked ? 1 : 0)
            .Member("smashed", () => e.Smashed ? 1 : 0)
            .Member("populate", () => e.Populate ? 1 : 0)
            .Member("column", () => "").Member("row", () => "")
            .Member("package", () => package is null ? null : Package(package, library?.Name ?? "", transform, signalOf))
            .Member("footprint", () => package is null ? null : Package(package, library?.Name ?? "", transform, signalOf))
            .Member("package3d", () => null)
            .IndexedMember("attribute", key => AttributeValue(Values.ToText(key)))
            .LoopMember("attributes", () => attributes.Select(a => (object?)Attribute(a.Key, a.Value)))
            .LoopMember("texts", () => e.Smashed
                ? e.Attributes.Where(a => a.Position is not null && a.Display != AttributeDisplay.Off).Select(a => (object?)TextRecord(
                    a.Display == AttributeDisplay.Name ? a.Name : AttributeValue(a.Name), a.Position!.Value, a.Size, a.Layer, a.Rotation, a.Ratio, a.Font, a.Align, a))
                : []);
    }

    private static UlpObject Signal(Board board, Signal s, Func<Element, UlpObject> elementOf)
    {
        var netClass = board.NetClasses.FirstOrDefault(c => c.Number == s.Class) ?? board.NetClasses[0];
        return new UlpRecord("UL_SIGNAL", s)
            .Member("name", () => s.Name)
            .Member("class", () => Class(netClass))
            .LoopMember("wires", () => s.Wires.Select(w => (object?)Wire(w)))
            .LoopMember("vias", () => s.Vias.Select(v => (object?)Via(v)))
            .LoopMember("polygons", () => s.Polygons.Select(p => (object?)Polygon(p)))
            .LoopMember("contactrefs", () => s.Contacts
                .Where(c => board.Elements.ContainsKey(c.Element))
                .Select(c =>
                {
                    var element = elementOf(board.Elements[c.Element]);
                    return (object?)new UlpRecord("UL_CONTACTREF")
                        .Member("element", () => element)
                        .Member("contact", () => ((UlpObject?)element.Get("package"))?.Loop("contacts", []).OfType<UlpObject>()
                            .FirstOrDefault(x => (string?)x.Get("name") == c.Pad))
                        .Member("route", () => 1).Member("routetag", () => "");
                }));
    }

    private static UlpObject Via(Via v) => new UlpRecord("UL_VIA", v)
        .Member("x", () => U(v.Position.X)).Member("y", () => U(v.Position.Y))
        .Member("drill", () => U(v.Drill)).Member("drillsymbol", () => 0)
        .Member("start", () => v.From).Member("end", () => v.To)
        .Member("flags", () => 0)
        .IndexedMember("diameter", _ => U(v.ShownDiameter))
        .IndexedMember("shape", _ => PadShape(v.Shape));

    // ----- Libraries -----

    public static UlpObject Library(CoreLibrary library, string? path = null, GridSettings? grid = null)
    {
        var description = Xml(library.Source, "description");
        return new UlpRecord("UL_LIBRARY", library)
            .Member("name", () => (path ?? library.Name).Replace('\\', '/'))
            .Member("description", () => description)
            .Member("headline", () => Headline(description))
            .Member("editable", () => 1).Member("id", () => library.Urn)
            .Member("grid", () => Grid(grid))
            .LoopMember("devicesets", () => library.DeviceSets.Values.Select(d => (object?)DeviceSet(library, d)))
            .LoopMember("devices", () => library.DeviceSets.Values.SelectMany(d => d.Devices.Values.Select(v => (object?)Device(library, d, v, ""))))
            .LoopMember("packages", () => library.Packages.Values.Select(p => (object?)Package(p, library.Name)))
            .LoopMember("footprints", () => library.Packages.Values.Select(p => (object?)Package(p, library.Name)))
            .LoopMember("packages3d", () => [])
            .LoopMember("symbols", () => library.Symbols.Values.Select(s => (object?)Symbol(library, s, null)))
            .LoopMember("layers", () => library.Layers.Select(l => (object?)Layer(l)));
    }

    public static UlpObject DeviceSet(CoreLibrary library, DeviceSet d)
    {
        var description = Xml(d.Source, "description");
        return new UlpRecord("UL_DEVICESET", d)
            .Member("name", () => d.Name)
            .Member("prefix", () => d.Prefix)
            .Member("value", () => d.UserValue ? "On" : "Off")
            .Member("description", () => description)
            .Member("headline", () => Headline(description))
            .Member("library", () => library.Name)
            .Member("libraryurn", () => library.Urn).Member("libraryversion", () => 0).Member("urn", () => "")
            .Member("locallymodified", () => 0).Member("librarylocallymodified", () => 0)
            .Member("activedevice", () => d.Devices.Values.FirstOrDefault() is { } first ? Device(library, d, first, "") : null)
            .Member("area", () => Area(0, 0, 0, 0))
            .LoopMember("devices", () => d.Devices.Values.Select(v => (object?)Device(library, d, v, "")))
            .LoopMember("gates", () => d.Gates.Values.Select(g => (object?)Gate(library, d, g, null)));
    }

    public static UlpObject Device(CoreLibrary library, DeviceSet d, Device v, string technology, IReadOnlyDictionary<string, string>? partAttributes = null)
    {
        var description = Xml(d.Source, "description");
        var package = library.Packages.GetValueOrDefault(v.Package);
        var technologies = string.Join(" ", v.Technologies.Keys.Select(k => k.Length == 0 ? "''" : k).Order(StringComparer.Ordinal));
        IEnumerable<object?> Attributes(string? tech)
        {
            var key = tech ?? technology;
            var attributes = v.Technologies.TryGetValue(key, out var a) ? a : v.Technologies.Values.FirstOrDefault() ?? new Dictionary<string, string>();
            return attributes.Select(x => (object?)Attribute(x.Key, partAttributes?.GetValueOrDefault(x.Key) ?? x.Value));
        }
        return new UlpRecord("UL_DEVICE", v)
            // As Eagle gives it: the device set's name with the package variant's (C-EU_ + C0402).
            .Member("name", () => d.Name + v.Name)
            .Member("prefix", () => d.Prefix)
            .Member("value", () => d.UserValue ? "On" : "Off")
            .Member("description", () => description)
            .Member("headline", () => Headline(description))
            .Member("library", () => library.Name)
            .Member("libraryurn", () => library.Urn).Member("libraryversion", () => 0)
            .Member("technologies", () => technologies)
            .Member("activetechnology", () => technology)
            .Member("area", () => Area(0, 0, 0, 0))
            .Member("package", () => package is null ? null : Package(package, library.Name))
            .Member("footprint", () => package is null ? null : Package(package, library.Name))
            .LoopMember("attributes", args => Attributes(args.Count > 0 ? Values.ToText(args[0]) : null))
            .LoopMember("gates", () => d.Gates.Values.Select(g => (object?)Gate(library, d, g, v)))
            .LoopMember("packages3d", () => []);
    }

    private static UlpObject Gate(CoreLibrary library, DeviceSet d, Gate g, Device? device)
    {
        var symbol = library.Symbols.GetValueOrDefault(g.Symbol);
        return new UlpRecord("UL_GATE", g)
            .Member("name", () => g.Name)
            .Member("symbol", () => symbol is null ? null : Symbol(library, symbol, null, device, g.Name))
            .Member("addlevel", () => g.AddLevel switch { "must" => 0, "can" => 1, "next" => 2, "request" => 3, _ => 4 })
            .Member("swaplevel", () => 0)
            .Member("x", () => 0).Member("y", () => 0);
    }

    /// <summary>A symbol; in an instance it is placed (pins and drawing where they are on the sheet).</summary>
    public static UlpObject Symbol(CoreLibrary library, CoreSymbol s, Transform? t, Device? device = null, string? gate = null,
        Func<Pin, UlpObject>? pinOf = null) =>
        new UlpRecord("UL_SYMBOL", s)
            .Member("name", () => s.Name)
            .Member("description", () => Xml(s.Source, "description"))
            .Member("headline", () => Headline(Xml(s.Source, "description")))
            .Member("library", () => library.Name)
            .Member("libraryurn", () => library.Urn).Member("libraryversion", () => 0).Member("urn", () => "")
            .Member("locallymodified", () => 0).Member("librarylocallymodified", () => 0)
            .Member("area", () => AreaOf(PointsOf(s.Graphics).Concat(s.Pins.Select(p => p.Position)).Select(p => t?.Apply(p) ?? p)))
            .LoopMember("pins", () => s.Pins.Select(p => (object?)(pinOf?.Invoke(p) ?? Pin(library, p, t, device, gate, null))))
            .WithGraphics(s.Graphics, t);

    private static int Direction(string d) => d switch
    {
        "nc" => 0, "in" => 1, "out" => 2, "io" => 3, "oc" => 4, "pwr" => 5, "pas" => 6, "hiz" => 7, "sup" => 8, _ => 3,
    };

    private static UlpObject Pin(CoreLibrary library, Pin p, Transform? t, Device? device, string? gate, string? net)
    {
        var at = t?.Apply(p.Position) ?? p.Position;
        var angle = t is { } tr ? Combine(tr.Rotation, p.Rotation).Angle : p.Rotation.Angle;
        var pads = device is not null && gate is not null && device.Connects.TryGetValue((gate, p.Name), out var names)
            ? names.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            : [];
        var package = device is not null ? library.Packages.GetValueOrDefault(device.Package) : null;
        IEnumerable<object?> Contacts() => package is null ? [] : pads.Select(name =>
            package.Pads.FirstOrDefault(x => x.Name == name) is { } pad ? Contact(pad, null, null, null)
            : package.Smds.FirstOrDefault(x => x.Name == name) is { } smd ? Contact(null, smd, null, null)
            : (object?)null).Where(x => x is not null);
        return new UlpRecord("UL_PIN", p)
            .Member("name", () => p.Name)
            .Member("x", () => U(at.X)).Member("y", () => U(at.Y))
            .Member("angle", () => angle)
            .Member("direction", () => Direction(p.Direction))
            .Member("function", () => (int)p.Function)
            .Member("length", () => (int)p.Length)
            .Member("visible", () => (int)p.Visible)
            .Member("swaplevel", () => p.SwapLevel)
            .Member("route", () => 1)
            .Member("net", () => net ?? "")
            .Member("contact", () => Contacts().FirstOrDefault())
            .LoopMember("contacts", Contacts)
            .LoopMember("circles", () => []).LoopMember("texts", () => []).LoopMember("wires", () => []);
    }

    // ----- Schematic -----

    /// <summary>A schematic as UL_SCHEMATIC; <paramref name="path"/> is its file (S.name).</summary>
    public static SchematicModel Schematic(Schematic schematic, string path, GridSettings? grid = null) => new(schematic, path, grid);

    /// <summary>The objects of one schematic, made once and shared, so parts, instances and nets refer to each other.</summary>
    public sealed class SchematicModel
    {
        private readonly Schematic _s;
        private readonly Dictionary<string, UlpObject> _parts = new();
        private readonly Dictionary<Instance, UlpObject> _instances = new();

        public SchematicModel(Schematic s, string path, GridSettings? grid)
        {
            _s = s;
            Object = new UlpRecord("UL_SCHEMATIC", s)
                .Member("name", () => path.Replace('\\', '/'))
                .Member("grid", () => Grid(grid))
                .Member("description", () => s.Description)
                .Member("headline", () => Headline(s.Description))
                .Member("alwaysvectorfont", () => 0).Member("verticaltext", () => 0).Member("checked", () => 1)
                .LoopMember("parts", () => s.Parts.Values.Select(p => (object?)Part(p)))
                .LoopMember("allparts", () => s.Parts.Values.Select(p => (object?)Part(p)))
                .LoopMember("sheets", () => s.Sheets.Select((sh, i) => (object?)Sheet(i)))
                .LoopMember("nets", () => Nets(null))
                .LoopMember("allnets", () => Nets(null))
                .LoopMember("layers", () => s.Layers.Select(l => (object?)Layer(l)))
                .LoopMember("libraries", () => s.Libraries.Values.Select(l => (object?)Library(l)))
                .LoopMember("classes", () => s.NetClasses.Select(c => (object?)Class(c)))
                .LoopMember("attributes", () => s.Attributes.Select(a => (object?)Attribute(a.Key, a.Value)))
                .LoopMember("errors", () => []).LoopMember("modules", () => [])
                .LoopMember("variantdefs", () => s.Variants.Select(v => (object?)VariantDef(v)));
        }

        public UlpObject Object { get; }

        public UlpObject Part(Part p)
        {
            if (_parts.TryGetValue(p.Name, out var made))
                return made;
            var library = _s.Libraries.GetValueOrDefault(p.LibraryKey);
            var deviceSet = library?.DeviceSets.GetValueOrDefault(p.DeviceSet);
            var device = deviceSet?.Devices.GetValueOrDefault(p.Device);
            var attributes = new Dictionary<string, string>(_s.TechnologyAttributes(p), StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in p.Attributes)
                attributes[key] = value;
            string AttributeValue(string name) => name.ToUpperInvariant() switch
            {
                "NAME" => p.Name,
                "VALUE" => _s.ValueOf(p),
                _ => attributes.GetValueOrDefault(name, ""),
            };
            var record = new UlpRecord("UL_PART", p)
                .Member("name", () => p.Name)
                .Member("value", () => _s.ValueOf(p))
                .Member("device", () => library is null || deviceSet is null || device is null ? null : Device(library, deviceSet, device, p.Technology, attributes))
                .Member("deviceset", () => library is null || deviceSet is null ? null : DeviceSet(library, deviceSet))
                .Member("populate", () => _s.Populated(p) ? 1 : 0)
                .Member("module", () => null).Member("modulepart", () => null).Member("modulepath", () => "")
                .Member("package3d", () => null)
                .IndexedMember("attribute", key => AttributeValue(Values.ToText(key)))
                .LoopMember("attributes", () => attributes.Select(a => (object?)Attribute(a.Key, a.Value)))
                .LoopMember("instances", () => _s.Sheets.SelectMany((sh, i) => sh.Instances.Where(x => x.Part == p.Name).Select(x => (object?)Instance(x, i))))
                .LoopMember("variants", () => _s.Variants.Where(p.Variants.ContainsKey).Select(v => (object?)new UlpRecord("UL_VARIANT")
                    .Member("populate", () => p.Variants[v].Populate ? 1 : 0)
                    .Member("value", () => p.Variants[v].Value ?? _s.ValueOf(p))
                    .Member("technology", () => p.Variants[v].Technology ?? p.Technology)
                    .Member("variantdef", () => VariantDef(v))));
            _parts[p.Name] = record;
            return record;
        }

        private UlpObject? Instance(Instance x, int sheet)
        {
            if (_instances.TryGetValue(x, out var made))
                return made;
            if (!_s.Parts.TryGetValue(x.Part, out var part) || _s.Resolve(x) is not var (_, deviceSet, gate, symbol, device))
                return null;
            var library = _s.Libraries[part.LibraryKey];
            var transform = new Transform(x.Position, x.Rotation);
            var gates = deviceSet.Gates.Count;
            var pins = new Dictionary<Pin, UlpObject>();
            UlpObject PinOf(Pin p)
            {
                if (!pins.TryGetValue(p, out var made2))
                    pins[p] = made2 = Pin(library, p, transform, device, gate.Name, NetOf(sheet, new PinRef(x.Part, x.Gate, p.Name)));
                return made2;
            }
            var record = new UlpRecord("UL_INSTANCE", x)
                .Member("name", () => gates > 1 ? x.Part + x.Gate : x.Part)
                .Member("part", () => Part(part))
                .Member("gate", () => new UlpRecord("UL_GATE", gate)
                    .Member("name", () => gate.Name)
                    .Member("symbol", () => Symbol(library, symbol, transform, device, gate.Name, PinOf))
                    .Member("addlevel", () => gate.AddLevel switch { "must" => 0, "can" => 1, "next" => 2, "request" => 3, _ => 4 })
                    .Member("swaplevel", () => 0)
                    .Member("x", () => U(x.Position.X)).Member("y", () => U(x.Position.Y)))
                .Member("x", () => U(x.Position.X)).Member("y", () => U(x.Position.Y))
                .Member("angle", () => x.Rotation.Angle)
                .Member("mirror", () => x.Rotation.Mirror ? 1 : 0)
                .Member("sheet", () => sheet + 1)
                .Member("smashed", () => x.Smashed ? 1 : 0)
                .Member("value", () => _s.ValueOf(part))
                .Member("column", () => "").Member("row", () => "")
                .LoopMember("attributes", () => x.Attributes.Select(a => (object?)Attribute(a.Name, ((UlpRecord)Part(part)).TryGetIndexed("attribute", a.Name, out var v) ? Values.ToText(v) : "")))
                .LoopMember("texts", () => [])
                .LoopMember("xrefs", () => []);
            _instances[x] = record;
            return record;
        }

        private string NetOf(int sheet, PinRef pin) =>
            _s.Sheets[sheet].Nets.FirstOrDefault(n => n.PinRefs.Contains(pin))?.Name ?? "";

        public UlpObject Sheet(int index)
        {
            var sheet = _s.Sheets[index];
            return new UlpRecord("UL_SHEET", sheet)
                .Member("number", () => index + 1)
                .Member("description", () => sheet.Description)
                .Member("headline", () => sheet.Title)
                .Member("area", () => AreaOf(PointsOf(sheet.Plain).Concat(sheet.Instances.Select(i => i.Position))))
                .LoopMember("instances", () => sheet.Instances.Select(x => (object?)Instance(x, index)).Where(x => x is not null))
                // Not in the manual, but ULPs use it: the parts with a gate on this sheet.
                .LoopMember("parts", () => sheet.Instances.Select(x => x.Part).Distinct()
                    .Where(_s.Parts.ContainsKey).Select(name => (object?)Part(_s.Parts[name])))
                .LoopMember("nets", () => Nets(index))
                .LoopMember("busses", () => sheet.Busses.Select(b => (object?)new UlpRecord("UL_BUS", b)
                    .Member("name", () => b.Name)
                    .LoopMember("segments", () => Segments(new[] { (index, b) }))))
                .LoopMember("moduleinsts", () => [])
                .WithGraphics(sheet.Plain);
        }

        // The nets of one sheet, or of all (one per name, with every sheet's pieces).
        private IEnumerable<object?> Nets(int? sheet)
        {
            var pieces = _s.Sheets.SelectMany((sh, i) => sh.Nets.Select(n => (Sheet: i, Net: n)))
                .Where(x => sheet is null || x.Sheet == sheet)
                .GroupBy(x => x.Net.Name, StringComparer.Ordinal);
            foreach (var group in pieces)
            {
                var list = group.Select(g => (g.Sheet, g.Net)).ToList();
                var first = list[0].Net;
                var netClass = _s.NetClasses.FirstOrDefault(c => c.Number == first.Class) ?? _s.NetClasses[0];
                yield return new UlpRecord("UL_NET", first)
                    .Member("name", () => first.Name)
                    .Member("class", () => Class(netClass))
                    .Member("column", () => "").Member("row", () => "")
                    .LoopMember("segments", () => Segments(list))
                    .LoopMember("pinrefs", () => list.SelectMany(x => x.Net.PinRefs.Select(p => PinRefObject(x.Sheet, p))).Where(p => p is not null))
                    .LoopMember("portrefs", () => []);
            }
        }

        private object? PinRefObject(int sheet, PinRef p)
        {
            var instance = _s.Sheets[sheet].Instances.FirstOrDefault(x => x.Part == p.Part && x.Gate == p.Gate)
                ?? _s.Sheets.SelectMany(s => s.Instances).FirstOrDefault(x => x.Part == p.Part && x.Gate == p.Gate);
            if (instance is null || !_s.Parts.TryGetValue(p.Part, out var part))
                return null;
            var owner = _s.Sheets.FindIndex(s => s.Instances.Contains(instance));
            var wrapped = Instance(instance, owner);
            if (wrapped is null)
                return null;
            var symbol = (UlpObject?)((UlpObject?)wrapped.Get("gate"))?.Get("symbol");
            var pin = symbol?.Loop("pins", []).OfType<UlpObject>().FirstOrDefault(x => (string?)x.Get("name") == p.Pin);
            return new UlpRecord("UL_PINREF")
                .Member("part", () => Part(part))
                .Member("instance", () => wrapped)
                .Member("pin", () => pin);
        }

        // A net's pieces on a sheet, one segment for each group of wires joined together.
        private IEnumerable<object?> Segments(IEnumerable<(int Sheet, Net Net)> pieces)
        {
            foreach (var (sheet, net) in pieces)
            {
                foreach (var group in Groups(net.Wires))
                {
                    bool On(Point p) => group.Any(w => w.DistanceTo(p) < 1e-4);
                    yield return new UlpRecord("UL_SEGMENT", net)
                        .LoopMember("wires", () => group.Select(w => (object?)Wire(w)))
                        .LoopMember("junctions", () => net.Junctions.Where(On).Select(j => (object?)new UlpRecord("UL_JUNCTION")
                            .Member("x", () => U(j.X)).Member("y", () => U(j.Y)).Member("diameter", () => U(1.0))))
                        .LoopMember("labels", () => net.Labels.Where(l => On(l.Position)).Select(l => (object?)new UlpRecord("UL_LABEL", l)
                            .Member("x", () => U(l.Position.X)).Member("y", () => U(l.Position.Y))
                            .Member("angle", () => l.Rotation.Angle).Member("mirror", () => l.Rotation.Mirror ? 1 : 0).Member("spin", () => l.Rotation.Spin ? 1 : 0)
                            .Member("layer", () => l.Layer).Member("xref", () => l.Xref ? 1 : 0)
                            .Member("text", () => TextRecord(net.Name, l.Position, l.Size, l.Layer, l.Rotation, l.Ratio, l.Font, l.Align, l))
                            .LoopMember("wires", () => [])))
                        .LoopMember("pinrefs", () => net.PinRefs
                            .Where(p => _s.PinPosition(_s.Sheets[sheet], p) is { } at && On(at))
                            .Select(p => PinRefObject(sheet, p)).Where(p => p is not null))
                        .LoopMember("portrefs", () => [])
                        .LoopMember("texts", () => []);
                }
            }
        }

        private static List<List<Wire>> Groups(List<Wire> wires)
        {
            var groups = new List<List<Wire>>();
            var left = new List<Wire>(wires);
            while (left.Count > 0)
            {
                var group = new List<Wire> { left[0] };
                left.RemoveAt(0);
                for (var i = 0; i < group.Count; i++)
                {
                    var w = group[i];
                    var joined = left.Where(o => Touch(w, o)).ToList();
                    foreach (var o in joined)
                    {
                        left.Remove(o);
                        group.Add(o);
                    }
                }
                groups.Add(group);
            }
            return groups;
        }

        private static bool Touch(Wire a, Wire b) =>
            a.DistanceTo(b.From) < 1e-4 || a.DistanceTo(b.To) < 1e-4 || b.DistanceTo(a.From) < 1e-4 || b.DistanceTo(a.To) < 1e-4;
    }
}
