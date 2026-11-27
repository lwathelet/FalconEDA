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

    public static Graphics Build(Board board, IReadOnlyList<Airwire>? airwires = null)
    {
        var g = new Graphics();
        Add(g, board.Plain, Transform.Identity, l => l, null);
        foreach (var hole in board.Holes)
            g.Circles.Add(new Circle { Center = hole.Position, Radius = hole.Drill / 2, Width = 0.1, Layer = Package.HolesLayer });

        foreach (var element in board.Elements.Values)
        {
            if (board.PackageOf(element) is not { } package)
                continue;
            var drawing = Package.Draw(package.Graphics, package.Pads, package.Smds, package.Holes, names: false);
            Func<int, int> layer = element.IsBottom ? Board.Flip : l => l;
            // Unsmashed, the package's >NAME and >VALUE show the element's; smashed, its own placed texts do.
            Add(g, drawing, element.Transform, layer, text => element.Smashed && text.StartsWith('>') ? null : text switch
            {
                ">NAME" => element.Name,
                ">VALUE" => element.Value,
                _ => text,
            });
            foreach (var attribute in element.Attributes.Where(a => a.Position is not null && a.Display != AttributeDisplay.Off && element.Smashed))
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

        foreach (var signal in board.Signals)
        {
            g.Wires.AddRange(signal.Wires);
            foreach (var via in signal.Vias)
            {
                g.Circles.Add(new Circle { Center = via.Position, Radius = via.ShownDiameter / 2, Layer = ViasLayer });
                g.Circles.Add(new Circle { Center = via.Position, Radius = via.Drill / 2, Width = 0.05, Layer = Package.HolesLayer });
            }
            // A polygon is shown by its outline, dashed, as Eagle shows one not poured yet.
            foreach (var polygon in signal.Polygons)
            {
                for (var i = 0; i < polygon.Vertices.Count; i++)
                    g.Wires.Add(new Wire { From = polygon.Vertices[i], To = polygon.Vertices[(i + 1) % polygon.Vertices.Count], Width = Math.Max(polygon.Width, 0.1), Layer = polygon.Layer, Style = "shortdash" });
            }
        }

        foreach (var airwire in airwires ?? [])
            g.Wires.Add(new Wire { From = airwire.From, To = airwire.To, Width = 0, Layer = UnroutedLayer });
        return g;
    }

    // A package's (or the board's) drawing placed with the element's position and rotation; layers flipped for the bottom.
    private static void Add(Graphics to, Graphics from, Transform transform, Func<int, int> layer, Func<string, string?>? text)
    {
        var mirror = transform.Rotation.Mirror;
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
                Rotation = new Rotation(GeometryMath.NormalizeAngle(t.Rotation.Angle + (mirror ? -transform.Rotation.Angle : transform.Rotation.Angle))),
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
        var pads = board.PadPositions().ToLookup(p => (p.Element, p.Pad));
        var airwires = new List<Airwire>();
        foreach (var signal in board.Signals)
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
                continue;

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
            foreach (var polygon in signal.Polygons.Where(p => p.Vertices.Count >= 3))
            {
                var inside = Enumerable.Range(0, points.Count)
                    .Where(i => (points[i].Layer == 0 || points[i].Layer == polygon.Layer) && GeometryMath.InsidePolygon(points[i].At, polygon.Vertices))
                    .ToList();
                foreach (var i in inside.Skip(1))
                    Join(inside[0], i);
            }

            // Pieces that have a pad or a via (a stray track end alone needs no airwire).
            var pieces = Enumerable.Range(0, points.Count).GroupBy(Find).Select(g => g.ToList()).ToList();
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
}
