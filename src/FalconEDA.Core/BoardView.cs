namespace FalconEDA.Core;

/// <summary>An unrouted connection of a signal: two points the ratsnest says should be joined.</summary>
public sealed record Airwire(string Signal, Point From, Point To);

/// <summary>
/// The board as drawing: the outline and plain drawing, every element's package (bottom ones mirrored onto the
/// bottom layers), the signals' tracks, vias and polygons (as outlines until they are poured), and the airwires.
/// </summary>
public static class BoardView
{
    public const int UnroutedLayer = 19;
    public const int ViasLayer = 18;

    /// <summary>The silkscreen layers: placement outline, names and values, top and bottom.</summary>
    public static bool Silkscreen(int layer) => layer is 21 or 22 or 25 or 26 or 27 or 28;

    /// <summary>Half the size of the cross marking an element's origin.</summary>
    public const double OriginArm = 0.635;

    /// <summary>Drawing only: the pad name and signal written in the pads of copper layer <paramref name="layer"/> (17: through-hole pads).</summary>
    public static int PadLabelLayer(int layer) => -200 - layer;

    /// <summary>Drawing only: the signal names written along the tracks of copper layer <paramref name="layer"/>.</summary>
    public static int TrackLabelLayer(int layer) => -100 - layer;

    /// <param name="keepMirror">Texts of bottom parts keep their mirroring (for manufacturing files); on screen they read normally.</param>
    /// <param name="signals">Draw the signals' tracks, vias and polygons and the pad labels (off: packages and the board's drawing only).</param>
    /// <param name="marks">Which of the on-screen marks to draw: names in pads and tracks, via spans, drilled holes.</param>
    public static Graphics Build(Board board, IReadOnlyList<Airwire>? airwires = null, bool keepMirror = false, bool signals = true,
        BoardMarks marks = BoardMarks.All)
    {
        var g = new Graphics();
        Add(g, board.Plain, Transform.Identity, l => l, null, keepMirror);
        foreach (var hole in board.Holes)
        {
            g.Circles.Add(new Circle { Center = hole.Position, Radius = hole.Drill / 2, Layer = Package.HoleFillLayer });
            g.Circles.Add(new Circle { Center = hole.Position, Radius = hole.Drill / 2, Width = 0.1, Layer = Package.HolesLayer });
        }

        foreach (var element in board.Elements.Values)
        {
            if (board.PackageOf(element) is not { } package)
                continue;
            var drawing = Package.Draw(package.Graphics, package.Pads, package.Smds, package.Holes, names: false,
                pad => board.Rules.PadDiameter(pad, element.IsBottom ? 16 : 1));
            if (!marks.HasFlag(BoardMarks.Drills))
                drawing.Circles.RemoveAll(c => c.Layer == Package.DrillLayer);
            // Not fitted in the assembly variant: its silkscreen (outline, name, value) is left out, as in Eagle.
            if (!element.Populate)
            {
                drawing.Wires.RemoveAll(w => Silkscreen(w.Layer));
                drawing.Circles.RemoveAll(c => Silkscreen(c.Layer));
                drawing.Rectangles.RemoveAll(r => Silkscreen(r.Layer));
                drawing.Polygons.RemoveAll(p => Silkscreen(p.Layer));
                drawing.Texts.RemoveAll(t => Silkscreen(t.Layer));
            }
            Func<int, int> layer = element.IsBottom ? Board.Flip : l => l;
            // Unsmashed, the package's >NAME and >VALUE show the element's; smashed, its own placed texts do.
            Add(g, drawing, element.Transform, layer, keepMirror: keepMirror, text: text => element.Smashed && text.StartsWith('>') ? null : text switch
            {
                ">NAME" => element.Name,
                ">VALUE" => element.Value,
                _ => text,
            });
            foreach (var attribute in element.Attributes.Where(a => a.Position is not null && a.Display != AttributeDisplay.Off && element.Smashed
                && (element.Populate || !Silkscreen(a.Layer))))
            {
                var value = attribute.Name switch { "NAME" => element.Name, "VALUE" => element.Value, _ => null };
                if (value is null)
                    continue;
                g.Texts.Add(new Text
                {
                    Value = attribute.Display switch { AttributeDisplay.Name => attribute.Name, AttributeDisplay.Both => $"{attribute.Name}={value}", _ => value },
                    Position = attribute.Position!.Value,
                    Size = attribute.Size,
                    Layer = attribute.Layer,
                    Rotation = attribute.Rotation,
                    Align = attribute.Align,
                    Font = attribute.Font,
                    Ratio = attribute.Ratio,
                });
            }
        }

        foreach (var signal in signals ? board.Signals : [])
        {
            g.Wires.AddRange(signal.Wires);
            // A via as Eagle shows it: its copper ring, the drilled hole, and in the hole the layers it joins.
            foreach (var via in signal.Vias)
            {
                if (via.Shape == PadShape.Round)
                    g.Circles.Add(new Circle { Center = via.Position, Radius = board.Rules.ViaDiameter(via, 1) / 2, Layer = ViasLayer });
                else
                    g.Polygons.Add(new Polygon { Vertices = CopperGeometry.ViaShape(via, board.Rules.ViaDiameter(via, 1))[0].Select(CopperGeometry.P).ToList(), Layer = ViasLayer });
                if (marks.HasFlag(BoardMarks.Drills))
                    g.Circles.Add(new Circle { Center = via.Position, Radius = via.Drill / 2, Layer = Package.DrillLayer });
                if (marks.HasFlag(BoardMarks.ViaSpans))
                    g.Texts.Add(new Text
                    {
                        Value = $"{via.From}-{via.To}",
                        Position = via.Position,
                        Size = via.Drill * 0.38,
                        Layer = Package.ViaTextLayer,
                        Align = new Align(HAlign.Center, VAlign.Center),
                        Font = "vector",
                        Ratio = 12,
                    });
            }
            // A polygon is shown by its outline, dashed, as Eagle shows one not poured yet.
            foreach (var polygon in signal.Polygons)
            {
                // Poured: the copper as it is; not poured yet: the outline, dashed, as Eagle shows it.
                if (board.Poured.TryGetValue(polygon, out var areas))
                {
                    g.Polygons.AddRange(areas);
                    continue;
                }
                for (var i = 0; i < polygon.Vertices.Count; i++)
                    g.Wires.Add(new Wire { From = polygon.Vertices[i], To = polygon.Vertices[(i + 1) % polygon.Vertices.Count], Width = Math.Max(polygon.Width, 0.1), Layer = polygon.Layer, Style = "shortdash" });
            }
        }

        // Each element's origin: a small cross on tOrigins, or bOrigins for the bottom; a locked one's is an x.
        foreach (var element in board.Elements.Values)
        {
            var layer = element.IsBottom ? 24 : 23;
            var (x, y) = (element.Position.X, element.Position.Y);
            var arm = element.Locked ? OriginArm * 0.7071 : 0;
            var (dx, dy) = element.Locked ? (arm, arm) : (OriginArm, 0.0);
            g.Wires.Add(new Wire { From = new Point(x - dx, y - dy), To = new Point(x + dx, y + dy), Width = 0, Layer = layer });
            g.Wires.Add(new Wire { From = new Point(x - dy, y + dx), To = new Point(x + dy, y - dx), Width = 0, Layer = layer });
        }

        if (signals)
            AddLabels(g, board, marks);

        foreach (var airwire in airwires ?? [])
            g.Wires.Add(new Wire { From = airwire.From, To = airwire.To, Width = 0, Layer = UnroutedLayer });
        return g;
    }

    // As Eagle writes them when zoomed in: in each pad its name and, below it, its signal; along each straight
    // track its signal. The canvas leaves out what would be too small to read.
    private static void AddLabels(Graphics g, Board board, BoardMarks marks)
    {
        var (names, signalNames) = (marks.HasFlag(BoardMarks.PadNames), marks.HasFlag(BoardMarks.PadSignals));
        var signalOf = new Dictionary<(string, string), string>();
        foreach (var signal in board.Signals)
        {
            foreach (var contact in signal.Contacts)
                signalOf[contact] = signal.Name;
        }
        var centred = new Align(HAlign.Center, VAlign.Center);
        foreach (var element in board.Elements.Values.Where(_ => names || signalNames))
        {
            if (board.PackageOf(element) is not { } package)
                continue;
            var transform = element.Transform;
            // The direction of a pad's long side on the board, from its own turn and the element's.
            double Along(double own) => (element.Rotation.Mirror ? -1 : 1) * (own + element.Rotation.Angle);
            foreach (var pad in package.Pads)
            {
                var d = pad.ShownDiameter;
                var (length, angle) = pad.Shape is PadShape.Long or PadShape.Offset ? (2 * d, Along(pad.Rotation.Angle)) : (d, 0.0);
                Label(element.Name, pad.Name, transform.Apply(pad.Position), length, d, angle, Package.PadsLayer);
            }
            foreach (var smd in package.Smds)
            {
                var wide = smd.Width >= smd.Height;
                Label(element.Name, smd.Name, transform.Apply(smd.Position), Math.Max(smd.Width, smd.Height), Math.Min(smd.Width, smd.Height),
                    Along(smd.Rotation.Angle + (wide ? 0 : 90)), element.IsBottom ? Board.Flip(smd.Layer) : smd.Layer);
            }
        }

        // A pad's name and, under it, its signal: written along the pad's long side and sized so both fit in it.
        void Label(string element, string pad, Point at, double length, double width, double angle, int layer)
        {
            string? name = null;
            var hasSignal = signalNames && signalOf.TryGetValue((element, pad), out name);
            var lines = hasSignal && names ? 2 : 1;
            var longest = Math.Max(names ? pad.Length : 0, hasSignal ? name!.Length : 0);
            var size = Math.Min(Math.Min(width / (1.35 * lines), length * 0.9 / (0.75 * Math.Max(1, longest))), 1.2);
            // Read from left to right, or from the bottom up.
            angle = GeometryMath.NormalizeAngle(angle);
            if (angle > 90.001 && angle <= 270.001)
                angle = GeometryMath.NormalizeAngle(angle - 180);
            var normal = Point.Direction(angle + 90) * (size * 0.65);
            var rotation = new Rotation(angle);
            var labelLayer = PadLabelLayer(layer);
            if (names)
                g.Texts.Add(new Text { Value = pad, Position = hasSignal ? at + normal : at, Size = size, Layer = labelLayer, Align = centred, Rotation = rotation });
            if (hasSignal)
                g.Texts.Add(new Text { Value = name!, Position = names ? at - normal : at, Size = size, Layer = labelLayer, Align = centred, Rotation = rotation });
        }

        foreach (var signal in marks.HasFlag(BoardMarks.TrackSignals) ? board.Signals : [])
        {
            foreach (var wire in signal.Wires.Where(w => w.Layer is >= 1 and <= 16 && w.Curve == 0 && w.Width > 0))
            {
                var size = wire.Width * 0.7;
                var length = wire.From.DistanceTo(wire.To);
                // Only where the name fits well inside the track's length.
                if (length < signal.Name.Length * size * 0.8 + 2 * wire.Width)
                    continue;
                var angle = Math.Atan2(wire.To.Y - wire.From.Y, wire.To.X - wire.From.X) * 180 / Math.PI;
                // Read from left to right (or bottom to top).
                if (angle > 90.001)
                    angle -= 180;
                else if (angle <= -89.999)
                    angle += 180;
                g.Texts.Add(new Text
                {
                    Value = signal.Name,
                    Position = new Point((wire.From.X + wire.To.X) / 2, (wire.From.Y + wire.To.Y) / 2),
                    Size = size,
                    Layer = TrackLabelLayer(wire.Layer),
                    Rotation = new Rotation(GeometryMath.NormalizeAngle(angle)),
                    Align = centred,
                });
            }
        }
    }

    // A package's (or the board's) drawing placed with the element's position and rotation; layers flipped for the bottom.
    private static void Add(Graphics to, Graphics from, Transform transform, Func<int, int> layer, Func<string, string?>? text, bool keepMirror)
    {
        var mirror = transform.Rotation.Mirror;
        // Dimensions as the lines, arrows and texts they are drawn with, already in place.
        if (from.Dimensions.Count > 0)
            Add(to, Dimension.Drawn(from.Dimensions, transform.Apply, mirror), Transform.Identity, layer, text, keepMirror);
        foreach (var w in from.Wires)
        {
            to.Wires.Add(new Wire
            {
                From = transform.Apply(w.From), To = transform.Apply(w.To), Width = w.Width, Layer = layer(w.Layer),
                Curve = mirror ? -w.Curve : w.Curve, Style = w.Style, Cap = w.Cap,
            });
        }
        foreach (var c in from.Circles)
            to.Circles.Add(new Circle { Center = transform.Apply(c.Center), Radius = c.Radius, Width = c.Width, Layer = layer(c.Layer) });
        foreach (var p in from.Polygons)
            to.Polygons.Add(new Polygon { Vertices = p.Vertices.Select(transform.Apply).ToList(), Width = p.Width, Layer = layer(p.Layer) });
        foreach (var r in from.Rectangles)
        {
            // A rectangle turns round its centre first (its own rot), then with the element.
            var centre = new Point((r.Min.X + r.Max.X) / 2, (r.Min.Y + r.Max.Y) / 2);
            var own = new Transform(centre, r.Rotation);
            var (hw, hh) = ((r.Max.X - r.Min.X) / 2, (r.Max.Y - r.Min.Y) / 2);
            var corners = new[] { new Point(-hw, -hh), new Point(hw, -hh), new Point(hw, hh), new Point(-hw, hh) }
                .Select(own.Apply).Select(transform.Apply).ToList();
            to.Polygons.Add(new Polygon { Vertices = corners, Layer = layer(r.Layer) });
        }
        foreach (var t in from.Texts)
        {
            var value = text is null ? t.Value : text(t.Value);
            if (value is null)
                continue;
            to.Texts.Add(new Text
            {
                Value = value,
                Position = transform.Apply(t.Position),
                Size = t.Size,
                Layer = layer(t.Layer),
                Rotation = new Rotation(GeometryMath.NormalizeAngle(t.Rotation.Angle + (mirror ? -transform.Rotation.Angle : transform.Rotation.Angle)),
                    keepMirror && (t.Rotation.Mirror ^ mirror)),
                Align = t.Align,
                Font = t.Font,
                Ratio = t.Ratio,
            });
        }
    }
}

/// <summary>
/// The ratsnest: for each signal, the pieces already joined by tracks, vias and polygons (taken as poured), and
/// the shortest connections that would join the pieces left (a minimum spanning tree between them).
/// </summary>
public static class Ratsnest
{
    private const double Touch = 0.01;

    public static IReadOnlyList<Airwire> Build(Board board)
    {
        var pads = PadLookup(board);
        var airwires = new List<Airwire>();
        foreach (var signal in board.Signals)
        {
            var (points, pieces) = Pieces(board, signal, pads);
            if (pieces.Count < 2)
                continue;
            // Prim: join the nearest piece to what is joined, until all are.
            var joined = new List<int>(pieces[0]);
            var left = pieces.Skip(1).ToList();
            while (left.Count > 0)
            {
                var best = (Piece: -1, A: 0, B: 0, D: double.MaxValue);
                for (var p = 0; p < left.Count; p++)
                {
                    foreach (var a in joined)
                    {
                        foreach (var b in left[p])
                        {
                            var d = points[a].At.DistanceTo(points[b].At);
                            if (d < best.D)
                                best = (p, a, b, d);
                        }
                    }
                }
                airwires.Add(new Airwire(signal.Name, points[best.A].At, points[best.B].At));
                joined.AddRange(left[best.Piece]);
                left.RemoveAt(best.Piece);
            }
        }
        return airwires;
    }

    /// <summary>Where each pad is, by element and pad name, for <see cref="Pieces"/>.</summary>
    public static ILookup<(string Element, string Pad), (string Element, string Pad, Point At, int Layer, double Reach)> PadLookup(Board board) =>
        board.PadPositions().ToLookup(p => (p.Element, p.Pad));

    /// <summary>
    /// A signal's points (pads, track ends, vias; layer 0: all copper layers) and the pieces they are joined into by
    /// its tracks, vias and polygons: each piece as the indexes of its points.
    /// </summary>
    public static (List<(Point At, int Layer, double Reach)> Points, List<List<int>> Pieces) Pieces(Board board, Signal signal,
        ILookup<(string Element, string Pad), (string Element, string Pad, Point At, int Layer, double Reach)> pads)
    {
        {
            // The points of the signal: each with the layers it is on (0: all copper layers).
            var points = new List<(Point At, int Layer, double Reach)>();
            foreach (var (element, pad) in signal.Contacts)
                points.AddRange(pads[(element, pad)].Select(p => (p.At, p.Layer, p.Reach)));
            var padCount = points.Count;
            foreach (var wire in signal.Wires.Where(w => w.Layer is >= 1 and <= 16))
            {
                points.Add((wire.From, wire.Layer, wire.Width / 2));
                points.Add((wire.To, wire.Layer, wire.Width / 2));
            }
            foreach (var via in signal.Vias)
                points.Add((via.Position, 0, via.ShownDiameter / 2));
            if (points.Count < 2)
                return (points, points.Count == 0 ? [] : [[0]]);

            var parent = Enumerable.Range(0, points.Count).ToArray();
            int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
            void Join(int a, int b) => parent[Find(a)] = Find(b);
            bool SameLayer(int a, int b) => points[a].Layer == 0 || points[b].Layer == 0 || points[a].Layer == points[b].Layer;

            // The two ends of a track are joined; so are points that touch on a common layer.
            var wireStart = padCount;
            var copperWires = signal.Wires.Where(w => w.Layer is >= 1 and <= 16).ToList();
            for (var i = 0; i < copperWires.Count; i++)
                Join(wireStart + 2 * i, wireStart + 2 * i + 1);
            for (var a = 0; a < points.Count; a++)
            {
                for (var b = a + 1; b < points.Count; b++)
                {
                    if (SameLayer(a, b) && points[a].At.DistanceTo(points[b].At) <= Math.Max(Touch, Math.Max(points[a].Reach, points[b].Reach)))
                        Join(a, b);
                }
                // A point on a track (a T): joined to that track.
                for (var i = 0; i < copperWires.Count; i++)
                {
                    var w = copperWires[i];
                    if ((points[a].Layer == 0 || points[a].Layer == w.Layer) && w.DistanceTo(points[a].At) <= Math.Max(Touch, w.Width / 2))
                        Join(a, wireStart + 2 * i);
                }
            }
            // A polygon (taken as poured) joins what lies in it on its layer.
            // Poured, each piece of copper joins what lies on it; not poured, the outline is taken as filled.
            var areas = signal.Polygons.Where(p => p.Vertices.Count >= 3)
                .SelectMany(p => board.Poured.TryGetValue(p, out var poured) ? poured : [p]);
            foreach (var area in areas)
            {
                var inside = Enumerable.Range(0, points.Count)
                    .Where(i => (points[i].Layer == 0 || points[i].Layer == area.Layer) && GeometryMath.InsidePolygon(points[i].At, area.Vertices)
                        && !area.Holes.Any(h => GeometryMath.InsidePolygon(points[i].At, h)))
                    .ToList();
                foreach (var i in inside.Skip(1))
                    Join(inside[0], i);
            }

            // Pieces that have a pad or a via (a stray track end alone needs no airwire).
            var pieces = Enumerable.Range(0, points.Count).GroupBy(Find).Select(g => g.ToList()).ToList();
            return (points, pieces);
        }
    }
}

/// <summary>The marks a board shows on screen besides its copper and drawing.</summary>
[Flags]
public enum BoardMarks
{
    None = 0,
    /// <summary>Each pad's name written in it.</summary>
    PadNames = 1,
    /// <summary>Each pad's signal written in it.</summary>
    PadSignals = 2,
    /// <summary>The signal's name along its tracks.</summary>
    TrackSignals = 4,
    /// <summary>The layers a via joins, written in it.</summary>
    ViaSpans = 8,
    /// <summary>The drilled holes of pads and vias.</summary>
    Drills = 16,
    All = PadNames | PadSignals | TrackSignals | ViaSpans | Drills,
}
