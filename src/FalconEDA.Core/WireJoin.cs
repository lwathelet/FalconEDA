namespace FalconEDA.Core;

/// <summary>
/// Optimizing: two straight wires that meet end to end in one line, with nothing else at that point, become one
/// wire, so a corner put in by SPLIT and moved back into line leaves no mark.
/// </summary>
public static class WireJoin
{
    /// <summary>
    /// Joins wires of <paramref name="wires"/> at <paramref name="points"/>: where exactly two wires of one layer
    /// end there, both straight and of the same width, style and cap, on opposite sides in one line, and
    /// <paramref name="occupied"/> finds nothing else there (a pad, a via, a pin, a junction...). The wire read
    /// from the file is kept and takes the other's far end; the other goes.
    /// </summary>
    /// <param name="may">Which wires may be joined (all if null).</param>
    /// <returns>The wires taken out.</returns>
    public static List<Wire> Join(List<Wire> wires, IEnumerable<Point> points, Func<Point, int, bool>? occupied = null,
        Func<Wire, bool>? may = null)
    {
        var removed = new List<Wire>();
        foreach (var p in points.DistinctBy(p => (Math.Round(p.X, 6), Math.Round(p.Y, 6))).ToList())
        {
            var here = wires.Where(w => w.DistanceTo(p) < GeometryMath.Epsilon).ToList();
            foreach (var group in here.GroupBy(w => w.Layer))
            {
                if (group.Count() != 2)
                    continue;
                var (a, b) = (group.First(), group.Last());
                if (!EndsAt(a, p) || !EndsAt(b, p) || a.Curve != 0 || b.Curve != 0 || Math.Abs(a.Width - b.Width) > 1e-9
                    || a.Style != b.Style || a.Cap != b.Cap)
                    continue;
                if (occupied?.Invoke(p, group.Key) == true || (may is not null && (!may(a) || !may(b))))
                    continue;
                var (farA, farB) = (Far(a, p), Far(b, p));
                var (da, db) = (farA - p, farB - p);
                var (la, lb) = (farA.DistanceTo(p), farB.DistanceTo(p));
                if (la < GeometryMath.Epsilon || lb < GeometryMath.Epsilon)
                    continue;
                // In one line, and on opposite sides of the point.
                if (Math.Abs(da.X * db.Y - da.Y * db.X) > 1e-9 * la * lb || da.X * db.X + da.Y * db.Y >= 0)
                    continue;
                if (a.Source is null && b.Source is not null)
                    (a, b, farB) = (b, a, farA);
                if (GeometryMath.SamePoint(a.From, p))
                    a.From = farB;
                else
                    a.To = farB;
                wires.Remove(b);
                removed.Add(b);
            }
        }
        return removed;
    }

    private static bool EndsAt(Wire w, Point p) => GeometryMath.SamePoint(w.From, p) || GeometryMath.SamePoint(w.To, p);

    private static Point Far(Wire w, Point p) => GeometryMath.SamePoint(w.From, p) ? w.To : w.From;

    /// <summary>The end points of the wires of <paramref name="now"/> that are not in <paramref name="before"/>: what an edit changed.</summary>
    public static List<Point> ChangedEnds(IEnumerable<Wire> now, IEnumerable<Wire> before)
    {
        static (double, double, double, double, double, int) Key(Wire w) =>
            (Math.Round(w.From.X, 6), Math.Round(w.From.Y, 6), Math.Round(w.To.X, 6), Math.Round(w.To.Y, 6), Math.Round(w.Width, 6), w.Layer);
        var old = before.Select(Key).ToHashSet();
        return now.Where(w => !old.Contains(Key(w))).SelectMany(w => new[] { w.From, w.To }).ToList();
    }
}
