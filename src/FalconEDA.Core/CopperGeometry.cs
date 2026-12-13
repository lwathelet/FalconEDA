using Clipper2Lib;

namespace FalconEDA.Core;

public enum CopperKind { Track, Pad, Smd, Via, Pour, Drawing, Hole }

/// <summary>
/// One piece of copper (or a hole) on one layer, as an area: what the pour keeps away from, the DRC measures and
/// the CAM writes. <see cref="Layer"/> is 0 for a hole, which goes through every layer.
/// </summary>
public sealed record CopperItem(CopperKind Kind, Signal? Signal, int Layer, PathsD Shape, Point At, string What)
{
    public RectD Bounds { get; } = Clipper.GetBounds(Shape);

    /// <summary>A pad, SMD or via a polygon of its signal joins with thermal bars (when the polygon has them).</summary>
    public bool Thermals { get; init; }

    /// <summary>Width and height of a pad, SMD or via (for thermal bars and mask openings).</summary>
    public double Size { get; init; }

    /// <summary>What it was made from (the track's wire).</summary>
    public object? Source { get; init; }

    /// <summary>The element it belongs to, if any.</summary>
    public string? Element { get; init; }

    /// <summary>
    /// Package copper that joins pads of different signals (a printed coil, a net tie): the signals it may touch.
    /// </summary>
    public IReadOnlySet<Signal> Ties { get; init; } = new HashSet<Signal>();

    /// <summary>For package copper: which joined piece it is part of (the pieces of one coil share a number).</summary>
    public int Piece { get; init; }
}

/// <summary>Areas of copper on a board, with Clipper2 doing the polygon arithmetic (mm, to 0.1 µm).</summary>
public static class CopperGeometry
{
    public const int Precision = 4;
    private const double ArcTolerance = 0.002;

    public static PointD P(Point p) => new(p.X, p.Y);
    public static Point P(PointD p) => new(p.x, p.y);
    public static PathD Path(IEnumerable<Point> points) => new(points.Select(P));

    /// <summary>
    /// A closed outline as a solid area, whichever way round it was drawn: Clipper takes a clockwise outline for a
    /// hole (a part mirrored onto the bottom turns its pads round), which would shrink when grown.
    /// </summary>
    public static PathsD Solid(IEnumerable<Point> points) => Union(new PathsD { Path(points) });

    public static PathsD Inflate(PathsD paths, double delta) =>
        delta == 0 ? paths : Clipper.InflatePaths(paths, delta, JoinType.Round, EndType.Polygon, 2, Precision, ArcTolerance);

    // Clipper's union without a precision rounds to 0.01 mm: always give ours.
    public static PathsD Union(PathsD paths, FillRule rule = FillRule.NonZero) => Clipper.BooleanOp(ClipType.Union, paths, null, rule, Precision);
    public static PathsD Difference(PathsD a, PathsD b) => Clipper.Difference(a, b, FillRule.NonZero, Precision);
    public static PathsD Intersect(PathsD a, PathsD b) => Clipper.Intersect(a, b, FillRule.NonZero, Precision);

    /// <summary>A line of this width with round ends, along the given points (a track, a silkscreen line).</summary>
    public static PathsD Stroke(IReadOnlyList<Point> points, double width)
    {
        if (points.Count == 0)
            return [];
        if (width <= 0)
            width = 0.01;
        return Clipper.InflatePaths(new PathsD { Path(points) }, width / 2, JoinType.Round, EndType.Round, 2, Precision, ArcTolerance);
    }

    public static PathsD Circle(Point center, double radius) =>
        radius <= 0 ? [] : new PathsD { Clipper.Ellipse(P(center), radius, radius, Math.Clamp((int)(radius * 40), 16, 128)) };

    /// <summary>The points along a wire: its two ends, or an arc in steps when it is curved.</summary>
    public static IReadOnlyList<Point> WirePoints(Wire wire)
    {
        if (Math.Abs(wire.Curve) < 1e-6)
            return [wire.From, wire.To];
        var chord = wire.To - wire.From;
        var length = Math.Sqrt(chord.X * chord.X + chord.Y * chord.Y);
        if (length < 1e-9)
            return [wire.From, wire.To];
        var angle = wire.Curve * Math.PI / 180;
        var radius = length / 2 / Math.Sin(Math.Abs(angle) / 2);
        // The centre is on the left of the chord for a counter-clockwise arc.
        var mid = new Point((wire.From.X + wire.To.X) / 2, (wire.From.Y + wire.To.Y) / 2);
        var offset = length / 2 / Math.Tan(angle / 2);
        var centre = new Point(mid.X - chord.Y / length * offset, mid.Y + chord.X / length * offset);
        var start = Math.Atan2(wire.From.Y - centre.Y, wire.From.X - centre.X);
        var steps = Math.Clamp((int)(Math.Abs(wire.Curve) / 5), 4, 72);
        var points = new List<Point>(steps + 1);
        for (var i = 0; i <= steps; i++)
        {
            var a = start + angle * i / steps;
            points.Add(new Point(centre.X + radius * Math.Cos(a), centre.Y + radius * Math.Sin(a)));
        }
        points[^1] = wire.To;
        return points;
    }

    /// <summary>The copper layers the board is made of (from its layer setup, e.g. "(1+2*15+16)"), top to bottom.</summary>
    public static IReadOnlyList<int> CopperLayers(Board board)
    {
        var setup = board.Rules.Values.GetValueOrDefault("layerSetup") ?? "";
        var layers = System.Text.RegularExpressions.Regex.Matches(setup, @"\d+").Select(m => int.Parse(m.Value))
            .Where(n => n is >= 1 and <= 16).Distinct().OrderBy(n => n).ToList();
        return layers.Count > 0 ? layers : [1, 16];
    }

    /// <summary>A via's copper of this diameter: a circle, or a square or octagon around it.</summary>
    public static PathsD ViaShape(Via via, double diameter)
    {
        if (via.Shape == Core.PadShape.Round)
            return Circle(via.Position, diameter / 2);
        var outline = Package.PadOutline(new Pad { Name = "", Position = via.Position, Drill = via.Drill, Diameter = diameter, Shape = via.Shape })!;
        return Solid(outline);
    }

    /// <summary>A pad's copper on a layer, sized by the design rules, in the element's place.</summary>
    public static PathsD PadShape(Board board, Element element, Pad pad, int layer)
    {
        var diameter = board.Rules.PadDiameter(pad, layer);
        var sized = pad.Clone();
        sized.Diameter = diameter;
        var outline = Package.PadOutline(sized);
        var transform = element.Transform;
        return outline is null
            ? Circle(transform.Apply(pad.Position), diameter / 2)
            : Solid(outline.Select(transform.Apply));
    }

    public static PathsD SmdShape(Element element, Smd smd) => Solid(Package.SmdOutline(smd).Select(element.Transform.Apply));

    /// <summary>Every piece of copper and every hole of the board, layer by layer (poured polygons included when poured).</summary>
    /// <summary>A track's copper.</summary>
    public static CopperItem TrackItem(Signal signal, Wire wire) =>
        new(CopperKind.Track, signal, wire.Layer, Stroke(WirePoints(wire), wire.Width),
            new Point((wire.From.X + wire.To.X) / 2, (wire.From.Y + wire.To.Y) / 2), $"track of {signal.Name}") { Size = wire.Width, Source = wire };

    public static List<CopperItem> Items(Board board, bool withPours = true)
    {
        var layers = CopperLayers(board);
        var items = new List<CopperItem>();
        var signalOf = new Dictionary<(string, string), Signal>();
        foreach (var signal in board.Signals)
        {
            foreach (var contact in signal.Contacts)
                signalOf[contact] = signal;
        }

        foreach (var signal in board.Signals)
        {
            foreach (var wire in signal.Wires.Where(w => layers.Contains(w.Layer)))
                items.Add(TrackItem(signal, wire));
            foreach (var via in signal.Vias)
            {
                foreach (var layer in layers.Where(via.Joins))
                {
                    var d = board.Rules.ViaDiameter(via, layer);
                    items.Add(new CopperItem(CopperKind.Via, signal, layer, ViaShape(via, d), via.Position, $"via of {signal.Name}")
                    {
                        Thermals = board.Rules.Number("slThermalsForVias") != 0, Size = d, Source = via,
                    });
                }
            }
            if (withPours)
            {
                foreach (var polygon in signal.Polygons)
                {
                    foreach (var area in board.Poured.GetValueOrDefault(polygon) ?? [])
                    {
                        items.Add(new CopperItem(CopperKind.Pour, signal, polygon.Layer, Union(Paths(area), FillRule.EvenOdd), area.Vertices[0], $"polygon of {signal.Name}"));
                    }
                }
            }
        }

        foreach (var element in board.Elements.Values)
        {
            if (board.PackageOf(element) is not { } package)
                continue;
            var transform = element.Transform;
            Func<int, int> flip = element.IsBottom ? Board.Flip : l => l;
            foreach (var pad in package.Pads)
            {
                var signal = signalOf.GetValueOrDefault((element.Name, pad.Name));
                foreach (var layer in layers)
                {
                    items.Add(new CopperItem(CopperKind.Pad, signal, layer, PadShape(board, element, pad, layer), transform.Apply(pad.Position),
                        $"pad {element.Name}.{pad.Name}") { Thermals = pad.Thermals, Size = board.Rules.PadDiameter(pad, layer), Element = element.Name });
                }
            }
            foreach (var smd in package.Smds)
            {
                var layer = flip(smd.Layer);
                if (!layers.Contains(layer))
                    continue;
                items.Add(new CopperItem(CopperKind.Smd, signalOf.GetValueOrDefault((element.Name, smd.Name)), layer, SmdShape(element, smd),
                    transform.Apply(smd.Position), $"SMD {element.Name}.{smd.Name}") { Thermals = smd.Thermals, Size = Math.Min(smd.Width, smd.Height), Element = element.Name });
            }
            foreach (var hole in package.Holes)
                items.Add(new CopperItem(CopperKind.Hole, null, 0, Circle(transform.Apply(hole.Position), hole.Drill / 2), transform.Apply(hole.Position), $"hole of {element.Name}"));
            AddDrawing(items, package.Graphics, transform, flip, layers, element.Name, element.Name);
        }

        foreach (var hole in board.Holes)
            items.Add(new CopperItem(CopperKind.Hole, null, 0, Circle(hole.Position, hole.Drill / 2), hole.Position, "hole"));
        AddDrawing(items, board.Plain, Transform.Identity, l => l, layers, "board", null);

        JoinPackageCopper(items);
        return items;
    }

    // Copper drawn in a package belongs to the signal of the pads it touches, piece by piece through the pieces
    // it touches (an antenna on its feed pad), as in Eagle. Copper joining pads of different signals (a printed
    // coil) gets none, but may touch those signals.
    private static int _pieces;

    private static void JoinPackageCopper(List<CopperItem> items)
    {
        bool Touches(CopperItem a, CopperItem b) =>
            Touch(a.Bounds, b.Bounds) && Clipper.Area(Intersect(Inflate(a.Shape, 0.001), b.Shape)) > 0;
        foreach (var group in Enumerable.Range(0, items.Count)
            .Where(i => items[i].Kind == CopperKind.Drawing && items[i].Element is not null)
            .GroupBy(i => (items[i].Element, items[i].Layer)))
        {
            var pieces = group.ToList();
            var pads = items.Where(p => p.Element == group.Key.Element && p.Layer == group.Key.Layer && p.Kind is CopperKind.Pad or CopperKind.Smd).ToList();
            var parent = pieces.ToDictionary(i => i, i => i);
            int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
            for (var a = 0; a < pieces.Count; a++)
            {
                for (var b = a + 1; b < pieces.Count; b++)
                {
                    if (Touches(items[pieces[a]], items[pieces[b]]))
                        parent[Find(pieces[a])] = Find(pieces[b]);
                }
            }
            foreach (var piece in pieces.GroupBy(Find))
            {
                var number = ++_pieces;
                var signals = pads.Where(p => p.Signal is not null && piece.Any(i => Touches(p, items[i]))).Select(p => p.Signal!).ToHashSet();
                foreach (var i in piece)
                    items[i] = signals.Count == 1 ? items[i] with { Signal = signals.First(), Piece = number } : items[i] with { Ties = signals, Piece = number };
            }
        }
    }

    private static bool Touch(RectD a, RectD b) => a.left <= b.right && a.right >= b.left && a.top <= b.bottom && a.bottom >= b.top;

    // Copper drawn in a package or on the board without a signal (a logo, an antenna, a copper area).
    private static void AddDrawing(List<CopperItem> items, Graphics graphics, Transform transform, Func<int, int> flip, IReadOnlyList<int> layers, string owner, string? element)
    {
        foreach (var wire in graphics.Wires)
        {
            var layer = flip(wire.Layer);
            if (layers.Contains(layer))
                items.Add(new CopperItem(CopperKind.Drawing, null, layer, Stroke(WirePoints(wire).Select(transform.Apply).ToList(), wire.Width), transform.Apply(wire.From), $"copper of {owner}") { Element = element });
        }
        foreach (var polygon in graphics.Polygons.Where(p => p.Vertices.Count >= 3))
        {
            var layer = flip(polygon.Layer);
            if (layers.Contains(layer))
                items.Add(new CopperItem(CopperKind.Drawing, null, layer, Inflate(Solid(polygon.Vertices.Select(transform.Apply)), polygon.Width / 2), transform.Apply(polygon.Vertices[0]), $"copper of {owner}") { Element = element });
        }
        foreach (var circle in graphics.Circles)
        {
            var layer = flip(circle.Layer);
            if (!layers.Contains(layer))
                continue;
            var c = transform.Apply(circle.Center);
            var shape = circle.Width == 0 ? Circle(c, circle.Radius) : Difference(Circle(c, circle.Radius + circle.Width / 2), Circle(c, circle.Radius - circle.Width / 2));
            items.Add(new CopperItem(CopperKind.Drawing, null, layer, shape, c, $"copper of {owner}") { Element = element });
        }
        foreach (var r in graphics.Rectangles)
        {
            var layer = flip(r.Layer);
            if (layers.Contains(layer))
                items.Add(new CopperItem(CopperKind.Drawing, null, layer, Solid(RectangleCorners(r).Select(transform.Apply)), transform.Apply(r.Min), $"copper of {owner}") { Element = element });
        }
    }

    /// <summary>A rectangle's corners, turned round its centre by its own rotation.</summary>
    public static IReadOnlyList<Point> RectangleCorners(Rectangle r)
    {
        var centre = new Point((r.Min.X + r.Max.X) / 2, (r.Min.Y + r.Max.Y) / 2);
        var own = new Transform(centre, r.Rotation);
        var (hw, hh) = ((r.Max.X - r.Min.X) / 2, (r.Max.Y - r.Min.Y) / 2);
        return new[] { new Point(-hw, -hh), new Point(hw, -hh), new Point(hw, hh), new Point(-hw, hh) }.Select(own.Apply).ToList();
    }

    /// <summary>
    /// The board's area: the closed outlines drawn on Dimension (20), on the board and in packages, an outline
    /// inside another being a cut-out. Null when the board has no closed outline.
    /// </summary>
    public static PathsD? Outline(Board board)
    {
        var segments = new List<IReadOnlyList<Point>>();
        var circles = new PathsD();
        void Collect(Graphics graphics, Transform transform, Func<int, int> flip)
        {
            foreach (var wire in graphics.Wires.Where(w => flip(w.Layer) == 20))
                segments.Add(WirePoints(wire).Select(transform.Apply).ToList());
            foreach (var circle in graphics.Circles.Where(c => flip(c.Layer) == 20))
                circles.AddRange(Circle(transform.Apply(circle.Center), circle.Radius));
        }
        Collect(board.Plain, Transform.Identity, l => l);
        foreach (var element in board.Elements.Values)
        {
            if (board.PackageOf(element) is { } package)
                Collect(package.Graphics, element.Transform, element.IsBottom ? Board.Flip : l => l);
        }

        var loops = new PathsD(circles);
        var left = segments.ToList();
        while (left.Count > 0)
        {
            var chain = left[0].ToList();
            left.RemoveAt(0);
            for (var grew = true; grew && chain[0].DistanceTo(chain[^1]) > 0.01;)
            {
                grew = false;
                for (var i = 0; i < left.Count; i++)
                {
                    var s = left[i];
                    if (s[0].DistanceTo(chain[^1]) <= 0.01)
                        chain.AddRange(s.Skip(1));
                    else if (s[^1].DistanceTo(chain[^1]) <= 0.01)
                        chain.AddRange(s.Reverse().Skip(1));
                    else if (s[^1].DistanceTo(chain[0]) <= 0.01)
                        chain.InsertRange(0, s.Take(s.Count - 1));
                    else if (s[0].DistanceTo(chain[0]) <= 0.01)
                        chain.InsertRange(0, s.Reverse().Take(s.Count - 1));
                    else
                        continue;
                    left.RemoveAt(i);
                    grew = true;
                    break;
                }
            }
            if (chain.Count >= 3 && chain[0].DistanceTo(chain[^1]) <= 0.01)
                loops.Add(Path(chain));
        }
        return loops.Count == 0 ? null : Union(loops, FillRule.EvenOdd);
    }

    /// <summary>The areas of a Clipper result as polygons with holes (islands inside holes are areas of their own).</summary>
    public static List<Polygon> Areas(PathsD paths, int layer)
    {
        var tree = new PolyTreeD();
        var clipper = new ClipperD(Precision);
        clipper.AddSubject(paths);
        clipper.Execute(ClipType.Union, FillRule.NonZero, tree);
        var areas = new List<Polygon>();
        void Walk(PolyPathD node)
        {
            for (var i = 0; i < node.Count; i++)
            {
                var outer = node[i];
                if (outer.Polygon is null || outer.Polygon.Count < 3)
                    continue;
                var holes = new List<IReadOnlyList<Point>>();
                for (var j = 0; j < outer.Count; j++)
                {
                    if (outer[j].Polygon is { Count: >= 3 } hole)
                        holes.Add(hole.Select(P).ToList());
                    Walk(outer[j]);
                }
                areas.Add(new Polygon { Vertices = outer.Polygon.Select(P).ToList(), Holes = holes, Layer = layer });
            }
        }
        Walk(tree);
        return areas;
    }

    /// <summary>An area (with its holes) as Clipper paths.</summary>
    public static PathsD Paths(Polygon area)
    {
        var paths = new PathsD { Path(area.Vertices) };
        paths.AddRange(area.Holes.Select(h => Path(h)));
        return paths;
    }
}
