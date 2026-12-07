using Clipper2Lib;

namespace FalconEDA.Core;

/// <summary>
/// Walk-around routing: a path for a track of one signal on one layer that keeps its clearance from the other
/// signals' copper, holes and the board's edge. It is searched on the routing grid in straight and 45° steps
/// (A*), preferring few bends, and given back as the corners of the track.
/// </summary>
public sealed class RoutePlanner
{
    /// <summary>How many search states a path may take before it is given up.</summary>
    public const int MaxVisited = 400_000;
    private readonly double _step;
    // The obstacles, grown by the clearance and half the width only when the search first comes near them.
    private readonly List<(RectD Bounds, CopperItem Item, double Grow)> _obstacles = new();
    private readonly Dictionary<int, PathsD> _grown = new();
    private readonly Dictionary<(int, int), List<int>> _buckets = new();
    private readonly PathsD? _inside;
    private readonly Dictionary<(int, int), bool> _blocked = new();
    private readonly Dictionary<(int, int), bool> _midBlocked = new();
    private readonly List<PathsD> _own = new();
    private Point _origin;
    private const double Bucket = 1.0;
    private const double Greed = 1.2;

    /// <param name="ignoreTracks">Other signals' tracks are no obstacles (push routing moves them out of the way).</param>
    /// <param name="items">The board's copper without pours, if already at hand (it takes a while to gather).</param>
    public RoutePlanner(Board board, Signal signal, int layer, double width, double step, bool ignoreTracks = false, IEnumerable<CopperItem>? items = null)
    {
        // Fine-pitch pins leave narrow ways out: the search grid is at most 0.127 mm.
        _step = Math.Clamp(step, 0.025, 0.127);
        var rules = board.Rules;
        // Polygons are no obstacles: they are poured again round the new tracks.
        foreach (var item in items ?? CopperGeometry.Items(board, withPours: false))
        {
            if (item.Layer != layer && item.Layer != 0 || ignoreTracks && item.Kind == CopperKind.Track && item.Signal != signal)
                continue;
            if (item.Signal == signal && item.Kind != CopperKind.Hole)
            {
                _own.Add(item.Shape);
                continue;
            }
            var clearance = item.Kind switch
            {
                CopperKind.Pad or CopperKind.Smd => rules.Mm("mdWirePad"),
                CopperKind.Via => rules.Mm("mdWireVia"),
                CopperKind.Hole => rules.Mm("mdCopperDimension"),
                _ => rules.Mm("mdWireWire"),
            };
            // Exactly the clearance, as the DRC allows: a way at the minimum distance stays open.
            var grow = clearance + width / 2;
            var raw = item.Bounds;
            var bounds = new RectD(raw.left - grow, raw.top - grow, raw.right + grow, raw.bottom + grow);
            var index = _obstacles.Count;
            _obstacles.Add((bounds, item, grow));
            for (var x = (int)Math.Floor(bounds.left / Bucket); x <= (int)Math.Floor(bounds.right / Bucket); x++)
            {
                for (var y = (int)Math.Floor(bounds.top / Bucket); y <= (int)Math.Floor(bounds.bottom / Bucket); y++)
                {
                    if (!_buckets.TryGetValue((x, y), out var list))
                        _buckets[(x, y)] = list = new List<int>();
                    list.Add(index);
                }
            }
        }
        if (CopperGeometry.Outline(board) is { } outline)
            _inside = CopperGeometry.Inflate(outline, -(rules.Mm("mdCopperDimension") + width / 2));
    }

    /// <summary>Whether a track's middle line may pass through this point.</summary>
    public bool Free(Point p)
    {
        var pd = CopperGeometry.P(p);
        if (_inside is not null && Inside(_inside, pd) == false)
            return false;
        if (!_buckets.TryGetValue(((int)Math.Floor(p.X / Bucket), (int)Math.Floor(p.Y / Bucket)), out var near))
            return true;
        foreach (var i in near)
        {
            var (b, item, grow) = _obstacles[i];
            if (p.X < b.left || p.X > b.right || p.Y < b.top || p.Y > b.bottom)
                continue;
            if (!_grown.TryGetValue(i, out var shape))
                _grown[i] = shape = CopperGeometry.Inflate(item.Shape, grow);
            if (Inside(shape, pd))
                return false;
        }
        return true;
    }

    // Inside an area with holes: inside an odd number of its outlines.
    private static bool Inside(PathsD shape, PointD p)
    {
        var count = 0;
        foreach (var path in shape)
        {
            if (Clipper.PointInPolygon(p, path) != PointInPolygonResult.IsOutside)
                count++;
        }
        return count % 2 == 1;
    }

    // Cells are counted from the start point, so the way out of a fine-pitch pin lies on them.
    private Point At(int x, int y, double scale = 1) => new(_origin.X + x * _step * scale, _origin.Y + y * _step * scale);

    private bool Blocked(int x, int y)
    {
        if (!_blocked.TryGetValue((x, y), out var blocked))
            _blocked[(x, y)] = blocked = !Free(At(x, y));
        return blocked;
    }

    // The middle of a step, on the half grid.
    private bool MidBlocked(int x2, int y2)
    {
        if (!_midBlocked.TryGetValue((x2, y2), out var blocked))
            _midBlocked[(x2, y2)] = blocked = !Free(At(x2, y2, 0.5));
        return blocked;
    }

    private static readonly (int X, int Y)[] Directions = [(1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1)];

    /// <summary>The corners of a track from <paramref name="from"/> to <paramref name="to"/> around the obstacles, or null if there is none.</summary>
    /// <param name="limit">Search states before giving up: smaller for a quick look while the mouse moves.</param>
    public IReadOnlyList<Point>? Path(Point from, Point to, int limit = MaxVisited)
    {
        if (_origin != from)
        {
            _origin = from;
            _blocked.Clear();
            _midBlocked.Clear();
        }
        var start = (0, 0);
        var goal = ((int)Math.Round((to.X - from.X) / _step), (int)Math.Round((to.Y - from.Y) / _step));
        if (start == goal)
            return [from, to];
        // Arriving in the signal's own copper there (the pad, via or track aimed at) is arriving: the last piece
        // goes straight on to the point, within that copper.
        var target = _own.Where(shape => shape.Any(path => Clipper.PointInPolygon(CopperGeometry.P(to), path) != PointInPolygonResult.IsOutside)).ToList();
        var arrived = new Dictionary<(int, int), bool>();
        bool Arrived((int, int) cell)
        {
            if (cell == goal)
                return true;
            if (target.Count == 0)
                return false;
            if (!arrived.TryGetValue(cell, out var yes))
                arrived[cell] = yes = !Blocked(cell.Item1, cell.Item2) && target.Any(shape => shape.Any(path => Clipper.PointInPolygon(CopperGeometry.P(At(cell.Item1, cell.Item2)), path) == PointInPolygonResult.IsInside));
            return yes;
        }
        if (target.Count == 0 && Blocked(goal.Item1, goal.Item2))
            return null;
        // The search stays near the two ends (with room to go round), so a far detour does not take long.
        var margin = (int)Math.Ceiling(6 / _step);
        var (minX, maxX) = (Math.Min(start.Item1, goal.Item1) - margin, Math.Max(start.Item1, goal.Item1) + margin);
        var (minY, maxY) = (Math.Min(start.Item2, goal.Item2) - margin, Math.Max(start.Item2, goal.Item2) + margin);

        static double Octile(int dx, int dy)
        {
            (dx, dy) = (Math.Abs(dx), Math.Abs(dy));
            return Math.Max(dx, dy) + (Math.Sqrt(2) - 1) * Math.Min(dx, dy);
        }
        // States are a cell and the direction it was entered from, so bends can cost a little.
        var open = new PriorityQueue<((int, int) Cell, int Dir), double>();
        var cost = new Dictionary<((int, int), int), double>();
        var came = new Dictionary<((int, int), int), ((int, int), int)>();
        open.Enqueue((start, -1), Octile(goal.Item1 - start.Item1, goal.Item2 - start.Item2));
        cost[(start, -1)] = 0;
        var visited = 0;
        ((int, int), int)? reached = null;
        while (open.TryDequeue(out var state, out _))
        {
            if (Arrived(state.Cell))
            {
                reached = state;
                break;
            }
            if (++visited > limit)
                return null;
            var here = cost[state];
            for (var d = 0; d < 8; d++)
            {
                // No turning back on itself, and no sharp (more than 90°) bends.
                if (state.Dir >= 0 && Math.Min((d - state.Dir + 8) % 8, (state.Dir - d + 8) % 8) > 2)
                    continue;
                var (dx, dy) = Directions[d];
                var next = (state.Cell.Item1 + dx, state.Cell.Item2 + dy);
                if (next.Item1 < minX || next.Item1 > maxX || next.Item2 < minY || next.Item2 > maxY)
                    continue;
                if (next != goal && Blocked(next.Item1, next.Item2) && !Arrived(next))
                    continue;
                // A diagonal step may not cut a corner of an obstacle, and no step may clip a round one (its middle is free).
                if (dx != 0 && dy != 0 && (Blocked(state.Cell.Item1 + dx, state.Cell.Item2) || Blocked(state.Cell.Item1, state.Cell.Item2 + dy)))
                    continue;
                if (next != goal && MidBlocked(state.Cell.Item1 * 2 + dx, state.Cell.Item2 * 2 + dy) && !Arrived(next))
                    continue;
                var step = dx != 0 && dy != 0 ? Math.Sqrt(2) : 1;
                var bend = state.Dir >= 0 && state.Dir != d ? 2.0 : 0;
                var total = here + step + bend;
                var key = (next, d);
                if (cost.TryGetValue(key, out var known) && known <= total)
                    continue;
                cost[key] = total;
                came[key] = state;
                // The distance still to go weighs a little more than what was gone: far quicker, hardly longer.
                open.Enqueue(key, total + Greed * Octile(goal.Item1 - next.Item1, goal.Item2 - next.Item2));
            }
        }
        if (reached is not { } end)
            return null;

        var cells = new List<(int, int)>();
        for (var s = end; ; s = came[s])
        {
            cells.Add(s.Item1);
            if (!came.ContainsKey(s))
                break;
        }
        cells.Reverse();
        // Corners only: where the direction changes.
        var points = new List<Point> { from };
        for (var i = 1; i < cells.Count - 1; i++)
        {
            var (a, b, c) = (cells[i - 1], cells[i], cells[i + 1]);
            if ((b.Item1 - a.Item1, b.Item2 - a.Item2) != (c.Item1 - b.Item1, c.Item2 - b.Item2))
                points.Add(At(b.Item1, b.Item2));
        }
        // Where it arrived in the target's copper, then on to the point.
        if (cells.Count > 1 && cells[^1] != goal)
            points.Add(At(cells[^1].Item1, cells[^1].Item2));
        points.Add(to);
        return points;
    }
}

public sealed partial class Board
{
    /// <summary>
    /// Loop removal: a new route has joined <paramref name="start"/> and <paramref name="end"/>; the old tracks
    /// and vias that already joined them (a plain run, with no branch on the way and passing no pad) are taken
    /// out, as Eagle's loop removal does. Returns how many tracks went.
    /// </summary>
    public int RemoveLoop(Signal signal, IReadOnlyCollection<Wire> added, Point start, Point end)
    {
        if (start.DistanceTo(end) < 1e-3)
            return 0;
        static (long, long) Key(Point p) => ((long)Math.Round(p.X * 1000), (long)Math.Round(p.Y * 1000));
        var wires = signal.Wires.Where(w => w.Layer is >= 1 and <= 16 && !added.Contains(w)).ToList();
        var pads = PadPositions().Where(p => signal.Contacts.Contains((p.Element, p.Pad))).Select(p => Key(p.At)).ToHashSet();
        var vias = signal.Vias.ToDictionary(v => Key(v.Position), v => v);

        // Nodes: a point on a layer, or a via (layer 0) joining its layers.
        var edges = new Dictionary<((long, long), int), List<(((long, long), int) To, Wire? Wire)>>();
        void Link(((long, long), int) a, ((long, long), int) b, Wire? wire)
        {
            if (!edges.TryGetValue(a, out var la))
                edges[a] = la = new();
            if (!edges.TryGetValue(b, out var lb))
                edges[b] = lb = new();
            la.Add((b, wire));
            lb.Add((a, wire));
        }
        foreach (var w in wires)
            Link((Key(w.From), w.Layer), (Key(w.To), w.Layer), w);
        foreach (var (at, via) in vias)
        {
            foreach (var layer in wires.Select(w => w.Layer).Distinct().Where(via.Joins))
                Link((at, 0), (at, layer), null);
        }

        var (s, e) = (Key(start), Key(end));
        var starts = edges.Keys.Where(k => k.Item1 == s).ToList();
        var queue = new Queue<((long, long), int)>(starts);
        var back = new Dictionary<((long, long), int), (((long, long), int)? Prev, Wire? Wire)>();
        foreach (var k in starts)
            back[k] = (null, null);
        ((long, long), int)? found = null;
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (node.Item1 == e)
            {
                found = node;
                break;
            }
            // Through a pad or a branch the old run does not go on: it is no plain loop there.
            if (node.Item1 != s && (pads.Contains(node.Item1) || node.Item2 != 0 && edges[node].Count(x => x.Wire is not null) > 2))
                continue;
            foreach (var (next, wire) in edges[node])
            {
                if (back.ContainsKey(next))
                    continue;
                back[next] = (node, wire);
                queue.Enqueue(next);
            }
        }
        if (found is not { } at0)
            return 0;
        var removed = new List<Wire>();
        var passed = new List<(long, long)>();
        for (var at = at0; back[at].Prev is { } prev; at = prev)
        {
            if (back[at].Wire is { } wire)
                removed.Add(wire);
            passed.Add(at.Item1);
        }
        if (removed.Count == 0)
            return 0;
        signal.Wires.RemoveAll(removed.Contains);
        // A via the old run went through, now joined to nothing, goes too.
        foreach (var key in passed.Distinct())
        {
            if (vias.TryGetValue(key, out var via) && key != s && key != e
                && !signal.Wires.Any(w => Key(w.From) == key || Key(w.To) == key))
                signal.Vias.Remove(via);
        }
        return removed.Count;
    }
}
