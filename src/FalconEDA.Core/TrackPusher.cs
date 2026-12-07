using Clipper2Lib;

namespace FalconEDA.Core;

/// <summary>One signal's tracks changed by pushing: the old ones out, the new ones in.</summary>
public sealed record PushedTracks(Signal Signal, IReadOnlyList<Wire> Removed, IReadOnlyList<Wire> Added);

/// <summary>
/// Push routing: new tracks of one signal go where they are laid, and the tracks of other signals in their way on
/// that layer are moved aside. The part of the other track that comes too close (from the last corner clear of the
/// new tracks to the next one) is laid again round them, keeping the clearances. Pads, vias, holes and drawn copper
/// are not pushed: when the new tracks come too close to them, there is no push.
/// </summary>
public static class TrackPusher
{
    private const double Margin = 0.003;

    /// <summary>
    /// The changes that make room for <paramref name="route"/> (tracks of <paramref name="signal"/>, not yet on the
    /// board), or null when something that cannot be pushed is in the way or a pushed track finds no way round.
    /// The board is left as it was.
    /// </summary>
    /// <param name="items">The board's copper without pours, if already at hand (it takes a while to gather).</param>
    public static IReadOnlyList<PushedTracks>? Push(Board board, Signal signal, IReadOnlyList<Wire> route, double step,
        int limit = RoutePlanner.MaxVisited, IReadOnlyList<CopperItem>? items = null)
    {
        if (route.Count == 0)
            return [];
        var rules = board.Rules;
        var layers = route.Select(w => w.Layer).Distinct().ToList();
        var shapes = layers.ToDictionary(l => l, l => CopperGeometry.Union(new PathsD(route.Where(w => w.Layer == l)
            .SelectMany(w => CopperGeometry.Stroke(CopperGeometry.WirePoints(w), w.Width)))));
        items ??= CopperGeometry.Items(board, withPours: false);

        // Too close to what cannot be pushed: no push.
        foreach (var item in items)
        {
            if (item.Kind is CopperKind.Track or CopperKind.Pour || item.Signal == signal && item.Kind != CopperKind.Hole)
                continue;
            foreach (var (layer, shape) in shapes)
            {
                if (item.Layer != layer && item.Layer != 0)
                    continue;
                var clearance = item.Kind switch
                {
                    CopperKind.Pad or CopperKind.Smd => rules.Mm("mdWirePad"),
                    CopperKind.Via => rules.Mm("mdWireVia"),
                    CopperKind.Hole => rules.Mm("mdCopperDimension"),
                    _ => rules.Mm("mdWireWire"),
                };
                if (Touches(item.Shape, item.Bounds, shape, clearance - Margin))
                    return null;
            }
        }

        // The other signals' tracks too close, a run (corner to corner, between pads, vias and branches) at a time.
        var wireWire = rules.Mm("mdWireWire");
        var hit = items.Where(i => i.Kind == CopperKind.Track && i.Signal is { } s && s != signal && shapes.TryGetValue(i.Layer, out var shape)
                && Touches(i.Shape, i.Bounds, shape, wireWire - Margin))
            .Select(i => ((Wire)i.Source!, i.Signal!)).ToList();
        if (hit.Count == 0)
            return [];

        var changes = new List<PushedTracks>();
        var added = new List<Wire>(route);
        signal.Wires.AddRange(added);
        // The copper as it stands while pushing: with the new tracks, and the pushed ones where they now go.
        var current = items.Concat(added.Select(w => CopperGeometry.TrackItem(signal, w))).ToList();
        try
        {
            var done = new HashSet<Wire>();
            foreach (var (wire, other) in hit)
            {
                if (done.Contains(wire))
                    continue;
                var run = Run(board, other, wire);
                var shape = shapes[wire.Layer];
                var hull = CopperGeometry.Inflate(shape, wireWire + wire.Width / 2 + 2 * Margin + Math.Clamp(step, 0.025, 0.127));
                var touched = run.Wires.Select((w, i) => (w, i)).Where(x => hit.Any(h => h.Item1 == x.w)).Select(x => x.i).ToList();
                var (first, last) = (touched.Min(), touched.Max());
                // Back to a corner clear of the new tracks (or the run's end), on both sides.
                while (first > 0 && Inside(hull, run.Points[first]))
                    first--;
                while (last < run.Wires.Count - 1 && Inside(hull, run.Points[last + 1]))
                    last++;
                var section = run.Wires.Skip(first).Take(last - first + 1).ToList();
                done.UnionWith(section);
                var (from, to) = (run.Points[first], run.Points[last + 1]);

                other.Wires.RemoveAll(section.Contains);
                var gone = section.ToHashSet();
                current.RemoveAll(i => i.Source is Wire w && gone.Contains(w));
                var planner = new RoutePlanner(board, other, wire.Layer, wire.Width, step, items: current);
                // A pushed track only steps aside nearby: its search is kept short.
                if (planner.Path(from, to, limit / 5) is not { } corners)
                {
                    other.Wires.AddRange(section);
                    Undo(changes);
                    return null;
                }
                var laid = Enumerable.Range(0, corners.Count - 1).Where(i => corners[i].DistanceTo(corners[i + 1]) > 1e-6)
                    .Select(i => new Wire { From = corners[i], To = corners[i + 1], Width = wire.Width, Layer = wire.Layer }).ToList();
                other.Wires.AddRange(laid);
                current.AddRange(laid.Select(w => CopperGeometry.TrackItem(other, w)));
                changes.Add(new PushedTracks(other, section, laid));
            }
            Undo(changes);
            return changes;
        }
        finally
        {
            signal.Wires.RemoveAll(added.Contains);
        }
    }

    /// <summary>Makes the pushes on the board.</summary>
    public static void Apply(IEnumerable<PushedTracks> changes)
    {
        foreach (var change in changes)
        {
            change.Signal.Wires.RemoveAll(change.Removed.Contains);
            change.Signal.Wires.AddRange(change.Added);
        }
    }

    // Takes the pushes made while searching off the board again, last first.
    private static void Undo(List<PushedTracks> changes)
    {
        for (var i = changes.Count - 1; i >= 0; i--)
        {
            var change = changes[i];
            change.Signal.Wires.RemoveAll(change.Added.Contains);
            change.Signal.Wires.AddRange(change.Removed);
        }
    }

    private static bool Touches(PathsD item, RectD bounds, PathsD shape, double clearance)
    {
        var b = Clipper.GetBounds(shape);
        if (bounds.left - clearance > b.right || bounds.right + clearance < b.left || bounds.top - clearance > b.bottom || bounds.bottom + clearance < b.top)
            return false;
        return CopperGeometry.Intersect(CopperGeometry.Inflate(item, clearance), shape).Any(p => Math.Abs(Clipper.Area(p)) > 1e-8);
    }

    private static bool Inside(PathsD shape, Point p)
    {
        var count = shape.Count(path => Clipper.PointInPolygon(CopperGeometry.P(p), path) != PointInPolygonResult.IsOutside);
        return count % 2 == 1;
    }

    private static (long, long) Key(Point p) => ((long)Math.Round(p.X * 1000), (long)Math.Round(p.Y * 1000));

    /// <summary>
    /// The run a track is in: the tracks of the signal on its layer joined end to end, up to a pad, a via, a branch
    /// or a loose end. Its points are the corners, one more than the tracks, in order.
    /// </summary>
    private static (List<Wire> Wires, List<Point> Points) Run(Board board, Signal signal, Wire wire)
    {
        var wires = signal.Wires.Where(w => w.Layer == wire.Layer).ToList();
        var ends = new Dictionary<(long, long), List<Wire>>();
        foreach (var w in wires)
        {
            foreach (var p in new[] { w.From, w.To })
            {
                if (!ends.TryGetValue(Key(p), out var list))
                    ends[Key(p)] = list = new();
                list.Add(w);
            }
        }
        var stops = board.PadPositions().Where(p => signal.Contacts.Contains((p.Element, p.Pad))).Select(p => Key(p.At))
            .Concat(signal.Vias.Select(v => Key(v.Position))).ToHashSet();

        // From one end of the track, along the run until it stops.
        List<(Wire, Point)> Walk(Wire start, Point at)
        {
            var steps = new List<(Wire, Point)>();
            var (w, p) = (start, at);
            while (!stops.Contains(Key(p)) && ends[Key(p)].Count == 2)
            {
                var next = ends[Key(p)].First(x => x != w);
                if (next == wire)
                    break;
                var far = Key(next.From) == Key(p) ? next.To : next.From;
                steps.Add((next, far));
                (w, p) = (next, far);
            }
            return steps;
        }
        var back = Walk(wire, wire.From);
        var on = Walk(wire, wire.To);
        var result = new List<Wire>();
        var points = new List<Point>();
        back.Reverse();
        points.Add(back.Count > 0 ? back[0].Item2 : wire.From);
        foreach (var (w, _) in back)
            result.Add(w);
        result.Add(wire);
        points.AddRange(back.Select((_, i) => i + 1 < back.Count ? back[i + 1].Item2 : wire.From).Take(back.Count));
        points.Add(wire.To);
        foreach (var (w, p) in on)
        {
            result.Add(w);
            points.Add(p);
        }
        return (result, points);
    }
}
