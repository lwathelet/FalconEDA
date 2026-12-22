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

    // How many tracks deep one push may pass on to the next.
    private const int MaxDepth = 8;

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
        // A pushed track is laid again round what is fixed (the new tracks, those already pushed, pads, vias and
        // holes) and round the tracks not yet pushed, except for the band next to what pushes it, one track wide:
        // the tracks it takes there are pushed in turn, so a bus of tracks moves aside together.
        var wireWire = rules.Mm("mdWireWire");
        bool Pushable(CopperItem i) => i.Kind == CopperKind.Track && i.Signal is { } s && s != signal && i.Source is Wire;
        var tracks = items.Where(Pushable).ToList();
        // How many tracks of a signal meet at each point of a layer: 2 is a corner a push may move, else a run ends there.
        var corners = new Dictionary<(Signal, int, (long, long)), int>();
        foreach (var item in tracks)
        {
            var w = (Wire)item.Source!;
            foreach (var end in new[] { w.From, w.To })
                corners[(item.Signal!, w.Layer, Key(end))] = corners.GetValueOrDefault((item.Signal!, w.Layer, Key(end))) + 1;
        }
        var added = new List<Wire>(route);
        signal.Wires.AddRange(added);
        var fixedItems = items.Where(i => !Pushable(i)).Concat(added.Select(w => CopperGeometry.TrackItem(signal, w))).ToList();
        try
        {
            var done = new HashSet<Wire>();
            var queue = new Queue<(Dictionary<int, PathsD> Shapes, IReadOnlyList<Wire> Wires, int Depth, Signal By)>();
            queue.Enqueue((shapes, route, 0, signal));
            var copperLayers = tracks.Select(i => i.Layer).Append(1).Append(16).Distinct().ToList();

            // Vias of other signals a pushed track (along these corners) comes too close to step out of its way,
            // their tracks following; the via and those tracks push on in turn. False if one cannot.
            bool MoveVias(List<Point> line, Wire wire, Signal other, int depth)
            {
                var wires = line.Zip(line.Skip(1), (a, b) => new Wire { From = a, To = b, Width = wire.Width, Layer = wire.Layer }).ToList();
                var shape = CopperGeometry.Union(CopperGeometry.Stroke(line, wire.Width));
                var inWay = fixedItems.Where(i => i.Kind == CopperKind.Via && i.Signal is { } s && s != other && s != signal && i.Source is Via
                    && Touches(i.Shape, i.Bounds, shape, rules.Mm("mdWireVia") - Margin)).ToList();
                if (inWay.Count == 0 || depth + 1 >= MaxDepth)
                    return false;
                foreach (var item in inWay)
                {
                    if (PushVia(board, item, wires, new Dictionary<int, PathsD> { [wire.Layer] = shape }, fixedItems) is not { } move
                        || move.Moved is not var (via, from, to))
                        return false;
                    Do(move);
                    changes.Add(move);
                    var delta = to - from;
                    fixedItems.Remove(item);
                    fixedItems.Add(new CopperItem(item.Kind, item.Signal, item.Layer, Clipper.TranslatePaths(item.Shape, delta.X, delta.Y), to, item.What));
                    done.UnionWith(move.Removed);
                    fixedItems.RemoveAll(i => i.Source is Wire w && move.Removed.Contains(w));
                    fixedItems.AddRange(move.Added.Select(w => CopperGeometry.TrackItem(move.Signal, w)));
                    // On each layer, the via (as a dot of its size) and its stretched tracks push on.
                    var size = rules.ViaDiameter(via, 1);
                    foreach (var layer in copperLayers)
                    {
                        var pushers = move.Added.Where(w => w.Layer == layer)
                            .Append(new Wire { From = to, To = to, Width = size, Layer = layer }).ToList();
                        queue.Enqueue((new Dictionary<int, PathsD> { [layer] = CopperGeometry.Union(new PathsD(pushers
                            .SelectMany(w => CopperGeometry.Stroke(CopperGeometry.WirePoints(w), w.Width)))) }, pushers, depth + 1, move.Signal));
                    }
                }
                return true;
            }

            while (queue.Count > 0)
            {
                var (pusher, pushing, depth, by) = queue.Dequeue();
                var hit = tracks.Where(i => i.Signal != by && !done.Contains((Wire)i.Source!) && pusher.TryGetValue(i.Layer, out var shape)
                        && Touches(i.Shape, i.Bounds, shape, wireWire - Margin))
                    .Select(i => ((Wire)i.Source!, i.Signal!)).ToList();
                foreach (var (wire, other) in hit)
                {
                    if (done.Contains(wire))
                        continue;
                    if (depth >= MaxDepth)
                    {
                        Undo(changes);
                        return null;
                    }
                    var run = Run(board, other, wire);
                    var hull = CopperGeometry.Inflate(pusher[wire.Layer], wireWire + wire.Width / 2 + 2 * Margin + Math.Clamp(step, 0.025, 0.127));
                    var touched = run.Wires.Select((w, i) => (w, i)).Where(x => hit.Any(h => h.Item1 == x.w)).Select(x => x.i).ToList();
                    var (first, last) = (touched.Min(), touched.Max());
                    // Back to a corner clear of what pushes it (or the run's end), on both sides.
                    while (first > 0 && Inside(hull, run.Points[first]))
                        first--;
                    while (last < run.Wires.Count - 1 && Inside(hull, run.Points[last + 1]))
                        last++;
                    var section = run.Wires.Skip(first).Take(last - first + 1).ToList();
                    done.UnionWith(section);
                    var (from, to) = (run.Points[first], run.Points[last + 1]);

                    other.Wires.RemoveAll(section.Contains);
                    // First as the track lies, wrapped round what pushes it where they meet (45° sides); only the
                    // wrapped part pushes on. If that comes too close to what is fixed, a way is searched.
                    IReadOnlyList<Point>? path = null;
                    var detour = new List<(int From, int To)>();
                    if (Hug(run.Points.Skip(first).Take(last - first + 2).ToList(), pushing.Where(w => w.Layer == wire.Layer), wire.Width, wireWire) is var (hugged, ranges)
                        && (Clear(rules, other, hugged, wire.Width, wire.Layer, fixedItems)
                            || vias && MoveVias(hugged, wire, other, depth) && Clear(rules, other, hugged, wire.Width, wire.Layer, fixedItems)))
                        (path, detour) = (hugged, ranges);
                    // The band is widened step by step until the track finds its way: the narrowest band moves the fewest.
                    foreach (var widen in path is null ? new[] { 1.0, 2, 4, double.PositiveInfinity } : [])
                    {
                        // Last, every track not yet pushed may be taken (where its run ends still stays).
                        var all = double.IsInfinity(widen);
                        var band = all ? [] : CopperGeometry.Inflate(pusher[wire.Layer], widen * (3 * wireWire + 2 * wire.Width + 2 * Math.Clamp(step, 0.025, 0.127)));
                        var bandBounds = all ? new RectD(double.MinValue, double.MinValue, double.MaxValue, double.MaxValue) : Clipper.GetBounds(band);
                        var obstacles = new List<CopperItem>(fixedItems);
                        foreach (var item in tracks)
                        {
                            if (done.Contains((Wire)item.Source!) || item.Signal == other)
                                continue;
                            var b = item.Bounds;
                            if (item.Layer != wire.Layer || b.left > bandBounds.right || b.right < bandBounds.left || b.top > bandBounds.bottom || b.bottom < bandBounds.top)
                            {
                                obstacles.Add(item);
                                continue;
                            }
                            if (!all && CopperGeometry.Difference(item.Shape, band) is { Count: > 0 } rest)
                                obstacles.Add(item with { Shape = rest });
                            // Where its run ends (a branch or a loose end) the track cannot be pushed: that stays.
                            var w = (Wire)item.Source!;
                            foreach (var end in new[] { w.From, w.To })
                            {
                                if (corners.GetValueOrDefault((item.Signal!, w.Layer, Key(end))) != 2)
                                    obstacles.Add(CopperGeometry.TrackItem(item.Signal!, new Wire { From = end, To = end, Width = w.Width, Layer = w.Layer }));
                            }
                        }
                        // A pushed track only steps aside nearby: its search is kept short, and a way much longer than
                        // it was is no push.
                        path = new RoutePlanner(board, other, wire.Layer, wire.Width, step, items: obstacles).Path(from, to, limit / 5);
                        if (path is not null && Length(path) > 1.2 * section.Sum(w => w.From.DistanceTo(w.To)) + 1)
                            path = null;
                        if (path is not null)
                            break;
                    }
                    if (path is null)
                    {
                        other.Wires.AddRange(section);
                        Undo(changes);
                        return null;
                    }
                    var steps = Enumerable.Range(0, path.Count - 1).Where(i => path[i].DistanceTo(path[i + 1]) > 1e-6).ToList();
                    var pieces = steps.Select(i => new Wire { From = path[i], To = path[i + 1], Width = wire.Width, Layer = wire.Layer }).ToList();
                    var laid = Straighten(pieces);
                    other.Wires.AddRange(laid);
                    fixedItems.AddRange(laid.Select(w => CopperGeometry.TrackItem(other, w)));
                    changes.Add(new PushedTracks(other, section, laid));
                    // What pushes on: the wrapped part only (the rest lies where it was), or all of a searched way.
                    var moved = detour.Count == 0 ? laid
                        : steps.Select((i, k) => (i, k)).Where(x => detour.Any(d => x.i >= d.From && x.i < d.To)).Select(x => pieces[x.k]).ToList();
                    if (moved.Count > 0)
                        queue.Enqueue((new Dictionary<int, PathsD> { [wire.Layer] = CopperGeometry.Union(new PathsD(moved
                            .SelectMany(w => CopperGeometry.Stroke(CopperGeometry.WirePoints(w), w.Width)))) }, moved, depth + 1, other));
                }
            }
            Undo(changes);
            return changes;
        }
        finally
        {
            signal.Wires.RemoveAll(added.Contains);
        }
    }

    /// <summary>
    /// A pushed track's corners wrapped round the pushing tracks: where the line goes into the outline that keeps the
    /// clearance round them (octagons at their ends, so its sides go at 0°, 45° and 90°), it follows that outline the
    /// shorter way round instead. With the stretches of the result that follow an outline. Null when the line starts
    /// or ends inside an outline.
    /// </summary>
    private static (List<Point> Path, List<(int From, int To)> Detours)? Hug(List<Point> line, IEnumerable<Wire> pushing, double width, double clearance)
    {
        var hulls = new PathsD();
        foreach (var w in pushing)
        {
            var r = clearance + w.Width / 2 + width / 2 + 2 * Margin;
            var points = CopperGeometry.WirePoints(w);
            for (var i = 0; i + 1 < points.Count; i++)
                hulls.Add(ConvexHull(Octagon(points[i], r).Concat(Octagon(points[i + 1], r)).ToList()));
        }
        var outlines = Clipper.Union(hulls, FillRule.NonZero).Where(Clipper.IsPositive).ToList();
        var detours = new List<(int, int)>();
        foreach (var outline in outlines)
        {
            if (Around(line, outline, detours) is not { } next)
                return null;
            line = next;
        }
        return (line, detours);
    }

    // The line round one outline; the stretches already following an outline are shifted along as points are added.
    private static List<Point>? Around(List<Point> line, PathD outline, List<(int From, int To)> detours)
    {
        bool InsideOutline(Point p) => Clipper.PointInPolygon(CopperGeometry.P(p), outline) == PointInPolygonResult.IsInside;
        if (InsideOutline(line[0]) || InsideOutline(line[^1]))
            return null;
        var n = outline.Count;
        var hits = new List<(double At, Point P, int Edge)>();
        for (var k = 0; k + 1 < line.Count; k++)
        {
            for (var e = 0; e < n; e++)
            {
                var (c, d) = (new Point(outline[e].x, outline[e].y), new Point(outline[(e + 1) % n].x, outline[(e + 1) % n].y));
                if (Cross(line[k], line[k + 1], c, d) is { } t)
                    hits.Add((k + t, line[k] + (line[k + 1] - line[k]) * t, e));
            }
        }
        hits.Sort((a, b) => a.At.CompareTo(b.At));
        // The same crossing found on two edges (at a corner of the outline) counts once.
        for (var i = hits.Count - 1; i > 0; i--)
        {
            if (hits[i].P.DistanceTo(hits[i - 1].P) < 1e-7)
                hits.RemoveAt(i);
        }
        if (hits.Count == 0)
            return line;
        if (hits.Count % 2 != 0)
            return null;
        var result = new List<Point>();
        var shifted = new List<(int From, int To)>();
        var next = 0;
        void Add(Point p)
        {
            if (result.Count == 0 || result[^1].DistanceTo(p) > 1e-7)
                result.Add(p);
        }
        for (var h = 0; h < hits.Count; h += 2)
        {
            var (entry, exit) = (hits[h], hits[h + 1]);
            for (; next <= (int)Math.Floor(entry.At); next++)
                Add(line[next]);
            Add(entry.P);
            var start = result.Count - 1;
            // Round the outline both ways; the shorter wins.
            var forward = new List<Point>();
            for (var e = entry.Edge; e != exit.Edge; e = (e + 1) % n)
                forward.Add(new Point(outline[(e + 1) % n].x, outline[(e + 1) % n].y));
            var backward = new List<Point>();
            for (var e = entry.Edge; e != exit.Edge; e = (e - 1 + n) % n)
                backward.Add(new Point(outline[e].x, outline[e].y));
            double Length(List<Point> way) => way.Prepend(entry.P).Append(exit.P).Zip(way.Append(exit.P), (a, b) => a.DistanceTo(b)).Sum();
            foreach (var p in Length(forward) <= Length(backward) ? forward : backward)
                Add(p);
            Add(exit.P);
            shifted.Add((start, result.Count - 1));
            next = (int)Math.Floor(exit.At) + 1;
        }
        for (; next < line.Count; next++)
            Add(line[next]);
        // Stretches found round earlier outlines: kept where their points still are.
        foreach (var (from, to) in detours.ToList())
        {
            var (a, b) = (result.FindIndex(p => p.DistanceTo(line[from]) < 1e-7), result.FindIndex(p => p.DistanceTo(line[to]) < 1e-7));
            if (a >= 0 && b > a)
                shifted.Add((a, b));
        }
        detours.Clear();
        detours.AddRange(shifted);
        return result;
    }

    private static double Length(IReadOnlyList<Point> path) => path.Zip(path.Skip(1), (a, b) => a.DistanceTo(b)).Sum();

    // Tracks one after the other, those going on in the same direction made one.
    private static List<Wire> Straighten(List<Wire> wires)
    {
        var result = new List<Wire>();
        foreach (var w in wires)
        {
            if (result.Count > 0 && result[^1] is var last && last.To.DistanceTo(w.From) < 1e-7
                && Math.Abs((last.To.X - last.From.X) * (w.To.Y - w.From.Y) - (last.To.Y - last.From.Y) * (w.To.X - w.From.X)) < 1e-9 * Math.Max(1, last.From.DistanceTo(last.To) * w.From.DistanceTo(w.To))
                && (last.To.X - last.From.X) * (w.To.X - w.From.X) + (last.To.Y - last.From.Y) * (w.To.Y - w.From.Y) > 0)
                result[^1] = new Wire { From = last.From, To = w.To, Width = last.Width, Layer = last.Layer };
            else
                result.Add(w);
        }
        return result;
    }

    // Where segment a-b crosses segment c-d, as a fraction along a-b; null if they do not cross.
    private static double? Cross(Point a, Point b, Point c, Point d)
    {
        var (r, s) = (b - a, d - c);
        var denominator = r.X * s.Y - r.Y * s.X;
        if (Math.Abs(denominator) < 1e-12)
            return null;
        var t = ((c.X - a.X) * s.Y - (c.Y - a.Y) * s.X) / denominator;
        var u = ((c.X - a.X) * r.Y - (c.Y - a.Y) * r.X) / denominator;
        return t is >= 0 and <= 1 && u is >= 0 and <= 1 ? t : null;
    }

    // An octagon round a point, its sides at distance r.
    private static IEnumerable<Point> Octagon(Point p, double r)
    {
        var radius = r / Math.Cos(Math.PI / 8);
        for (var k = 0; k < 8; k++)
        {
            var angle = Math.PI / 8 + k * Math.PI / 4;
            yield return new Point(p.X + radius * Math.Cos(angle), p.Y + radius * Math.Sin(angle));
        }
    }

    // The convex hull, counter-clockwise.
    private static PathD ConvexHull(List<Point> points)
    {
        points = points.OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        static double Turn(Point o, Point a, Point b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        var hull = new List<Point>();
        foreach (var pass in new[] { points, Enumerable.Reverse(points).ToList() })
        {
            var start = hull.Count;
            foreach (var p in pass)
            {
                while (hull.Count >= start + 2 && Turn(hull[^2], hull[^1], p) <= 0)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            hull.RemoveAt(hull.Count - 1);
        }
        return new PathD(hull.Select(CopperGeometry.P));
    }

    // The track along these corners keeps its clearances to what is fixed (not the tracks still to be pushed).
    private static bool Clear(DesignRules rules, Signal signal, List<Point> path, double width, int layer, IEnumerable<CopperItem> items)
    {
        var shape = CopperGeometry.Union(CopperGeometry.Stroke(path, width));
        var bounds = Clipper.GetBounds(shape);
        foreach (var item in items)
        {
            if (item.Signal == signal && item.Kind != CopperKind.Hole || item.Layer != layer && item.Layer != 0)
                continue;
            var clearance = item.Kind switch
            {
                CopperKind.Pad or CopperKind.Smd => rules.Mm("mdWirePad"),
                CopperKind.Via => rules.Mm("mdWireVia"),
                CopperKind.Hole => rules.Mm("mdCopperDimension"),
                _ => rules.Mm("mdWireWire"),
            };
            if (Touches(item.Shape, item.Bounds, shape, clearance - Margin))
                return false;
        }
        return true;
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
