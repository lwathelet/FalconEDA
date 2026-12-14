using Clipper2Lib;

namespace FalconEDA.Core;

/// <summary>One signal's tracks changed by pushing: the old ones out, the new ones in, and a via moved aside.</summary>
public sealed record PushedTracks(Signal Signal, IReadOnlyList<Wire> Removed, IReadOnlyList<Wire> Added)
{
    /// <summary>A via of this signal pushed aside: from where to where (its tracks follow, in Removed and Added).</summary>
    public (Via Via, Point From, Point To)? Moved { get; init; }
}

/// <summary>
/// Push routing: new tracks of one signal go where they are laid, and the tracks of other signals in their way on
/// that layer are moved aside. The part of the other track that comes too close (from the last corner clear of the
/// new tracks to the next one) is laid again round them, keeping the clearances. Pads, holes and drawn copper are
/// not pushed: when the new tracks come too close to them, there is no push. Vias of other signals are pushed only
/// when asked: then a via in the way steps straight out of it, where there is room, and its tracks follow.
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
    /// <param name="vias">Other signals' vias in the way are pushed aside too.</param>
    public static IReadOnlyList<PushedTracks>? Push(Board board, Signal signal, IReadOnlyList<Wire> route, double step,
        int limit = RoutePlanner.MaxVisited, IReadOnlyList<CopperItem>? items = null, bool vias = false)
    {
        if (route.Count == 0)
            return [];
        var rules = board.Rules;
        var layers = route.Select(w => w.Layer).Distinct().ToList();
        var shapes = layers.ToDictionary(l => l, l => CopperGeometry.Union(new PathsD(route.Where(w => w.Layer == l)
            .SelectMany(w => CopperGeometry.Stroke(CopperGeometry.WirePoints(w), w.Width)))));
        items ??= CopperGeometry.Items(board, withPours: false);

        // Too close to what cannot be pushed: no push. Vias in the way, when they may be pushed, are gathered.
        var blocking = new List<CopperItem>();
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
                if (!Touches(item.Shape, item.Bounds, shape, clearance - Margin))
                    continue;
                if (!vias || item.Kind != CopperKind.Via || item.Signal is null || item.Source is not Via)
                    return null;
                if (!blocking.Contains(item))
                    blocking.Add(item);
            }
        }

        var changes = new List<PushedTracks>();
        if (blocking.Count > 0)
        {
            foreach (var item in blocking)
            {
                if (PushVia(board, item, route, shapes, items) is not { } moved)
                {
                    Undo(changes);
                    return null;
                }
                changes.Add(moved);
                Do(moved);
            }
            // The copper as it now stands, with the vias moved and their tracks stretched.
            items = CopperGeometry.Items(board, withPours: false);
        }

        // The other signals' tracks too close, a run (corner to corner, between pads, vias and branches) at a time.
        var wireWire = rules.Mm("mdWireWire");
        var hit = items.Where(i => i.Kind == CopperKind.Track && i.Signal is { } s && s != signal && shapes.TryGetValue(i.Layer, out var shape)
                && Touches(i.Shape, i.Bounds, shape, wireWire - Margin))
            .Select(i => ((Wire)i.Source!, i.Signal!)).ToList();
        if (hit.Count == 0)
        {
            Undo(changes);
            return changes;
        }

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
            Do(change);
    }

    private static void Do(PushedTracks change)
    {
        change.Signal.Wires.RemoveAll(change.Removed.Contains);
        change.Signal.Wires.AddRange(change.Added);
        if (change.Moved is var (via, _, to))
            via.Position = to;
    }

    // Takes the pushes made while searching off the board again, last first.
    private static void Undo(List<PushedTracks> changes)
    {
        for (var i = changes.Count - 1; i >= 0; i--)
        {
            var change = changes[i];
            change.Signal.Wires.RemoveAll(change.Added.Contains);
            change.Signal.Wires.AddRange(change.Removed);
            if (change.Moved is var (via, from, _))
                via.Position = from;
        }
    }

    /// <summary>
    /// A via in the way of the route, moved straight out of it (away from the nearest point of the route's tracks)
    /// to the clearance, with the tracks ending on it stretched to the new place. Null when the new place is too
    /// close to the route or to copper of other signals, or the via sits on a pad of its own signal.
    /// </summary>
    private static PushedTracks? PushVia(Board board, CopperItem item, IReadOnlyList<Wire> route, Dictionary<int, PathsD> shapes,
        IReadOnlyList<CopperItem> items)
    {
        var via = (Via)item.Source!;
        var owner = item.Signal!;
        var rules = board.Rules;
        var radius = rules.ViaDiameter(via, 1) / 2;
        if (board.PadPositions().Any(p => owner.Contacts.Contains((p.Element, p.Pad)) && p.At.DistanceTo(via.Position) < 1e-3))
            return null;
        var wireVia = rules.Mm("mdWireVia");
        var at = via.Position;
        // A few steps: out of the nearest track, then out of any other the first step brought it near.
        for (var round = 0; round < 4; round++)
        {
            var (nearest, track) = route.Select(w => (Point: Nearest(w, at), Wire: w)).MinBy(x => x.Point.DistanceTo(at));
            var need = wireVia + radius + track.Width / 2 + 2 * Margin;
            var gap = nearest.DistanceTo(at);
            if (gap >= need - 1e-6)
                break;
            var direction = gap > 1e-6
                ? (at - nearest) * (1 / gap)
                : Point.Direction(Math.Atan2(track.To.Y - track.From.Y, track.To.X - track.From.X) * 180 / Math.PI + 90);
            at = nearest + direction * need;
        }
        var delta = at - via.Position;
        var moved = Clipper.TranslatePaths(item.Shape, delta.X, delta.Y);
        var bounds = Clipper.GetBounds(moved);
        foreach (var (_, shape) in shapes)
        {
            if (Touches(moved, bounds, shape, wireVia - Margin))
                return null;
        }
        foreach (var other in items)
        {
            if (other.Signal == owner || other == item || other.Kind == CopperKind.Pour)
                continue;
            var clearance = other.Kind switch
            {
                CopperKind.Pad => rules.Mm("mdPadVia"),
                CopperKind.Smd => rules.Mm("mdSmdVia"),
                CopperKind.Via => rules.Mm("mdViaVia"),
                CopperKind.Hole => rules.Mm("mdCopperDimension"),
                _ => wireVia,
            };
            if (Touches(other.Shape, other.Bounds, moved, clearance - Margin))
                return null;
        }
        var removed = owner.Wires.Where(w => w.Layer is >= 1 and <= 16
            && (w.From.DistanceTo(via.Position) < 1e-4 || w.To.DistanceTo(via.Position) < 1e-4)).ToList();
        var added = removed.Select(w =>
        {
            var copy = w.Clone();
            copy.Source = null;
            if (copy.From.DistanceTo(via.Position) < 1e-4)
                copy.From = at;
            else
                copy.To = at;
            return copy;
        }).ToList();
        return new PushedTracks(owner, removed, added) { Moved = (via, via.Position, at) };
    }

    private static Point Nearest(Wire w, Point p)
    {
        var (dx, dy) = (w.To.X - w.From.X, w.To.Y - w.From.Y);
        var length = dx * dx + dy * dy;
        var t = length < 1e-12 ? 0 : Math.Clamp(((p.X - w.From.X) * dx + (p.Y - w.From.Y) * dy) / length, 0, 1);
        return new Point(w.From.X + t * dx, w.From.Y + t * dy);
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
