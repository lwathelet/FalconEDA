namespace FalconEDA.Core;

/// <summary>
/// MITER on tracks already laid: the corner where two straight tracks meet is cut, by an arc (a positive radius) or a
/// straight piece (a negative one), as ROUTE does with its corner radius. A miter piece can be taken out again: its
/// neighbours then meet where their lines cross.
/// </summary>
public static class Miter
{
    private static bool EndsAt(Wire w, Point p) => GeometryMath.SamePoint(w.From, p) || GeometryMath.SamePoint(w.To, p);

    /// <summary>The corner at <paramref name="joint"/>: exactly two straight tracks of one layer and width ending there.</summary>
    public static (Wire In, Wire Out)? Corner(IEnumerable<Wire> wires, Point joint)
    {
        foreach (var group in wires.Where(w => EndsAt(w, joint)).GroupBy(w => w.Layer))
        {
            var pair = group.ToList();
            if (pair.Count != 2 || pair.Any(w => Math.Abs(w.Curve) > 1e-9) || Math.Abs(pair[0].Width - pair[1].Width) > 1e-9)
                continue;
            return (pair[0], pair[1]);
        }
        return null;
    }

    /// <summary>
    /// Mitres the corner at <paramref name="joint"/> in <paramref name="wires"/> (a signal's or the plain drawing's).
    /// The cut reaches no further than the shorter track. Returns the new piece, or null when there is no corner there
    /// (a straight run, a branch, a pad or via where <paramref name="occupied"/> says so).
    /// </summary>
    public static Wire? Cut(List<Wire> wires, Point joint, double radius, Func<Point, int, bool>? occupied = null)
    {
        if (Math.Abs(radius) < 1e-9 || Corner(wires, joint) is not var (first, second))
            return null;
        if (occupied?.Invoke(joint, first.Layer) == true)
            return null;
        // Incoming along 'a' (from its far end to the joint), outgoing along 'b'.
        var farA = GeometryMath.SamePoint(first.To, joint) ? first.From : first.To;
        var farB = GeometryMath.SamePoint(second.From, joint) ? second.To : second.From;
        var lengthA = farA.DistanceTo(joint);
        var lengthB = joint.DistanceTo(farB);
        if (lengthA < 1e-9 || lengthB < 1e-9)
            return null;
        var u = new Point((joint.X - farA.X) / lengthA, (joint.Y - farA.Y) / lengthA);
        var v = new Point((farB.X - joint.X) / lengthB, (farB.Y - joint.Y) / lengthB);
        var cross = u.X * v.Y - u.Y * v.X;
        var dot = u.X * v.X + u.Y * v.Y;
        if (Math.Abs(cross) < 1e-9)
            return null;
        var turn = Math.Atan2(cross, dot);
        var trim = Math.Min(Math.Abs(radius) * Math.Tan(Math.Abs(turn) / 2), Math.Min(lengthA, lengthB));
        var p1 = new Point(Math.Round(joint.X - u.X * trim, 6), Math.Round(joint.Y - u.Y * trim, 6));
        var p2 = new Point(Math.Round(joint.X + v.X * trim, 6), Math.Round(joint.Y + v.Y * trim, 6));
        SetEnd(first, joint, p1);
        SetEnd(second, joint, p2);
        var piece = first.Clone();
        piece.Source = null;
        piece.From = p1;
        piece.To = p2;
        piece.Curve = radius > 0 ? Math.Round(turn * 180 / Math.PI, 6) : 0;
        wires.Insert(wires.IndexOf(first) + 1, piece);
        // A track cut down to nothing goes.
        foreach (var w in new[] { first, second })
        {
            if (w.From.DistanceTo(w.To) < 1e-6)
                wires.Remove(w);
        }
        return piece;
    }

    /// <summary>
    /// Takes a miter out: <paramref name="piece"/> goes and the tracks on either side run on to where their lines cross.
    /// False when it is not a piece between two tracks that meet that way.
    /// </summary>
    public static bool Uncut(List<Wire> wires, Wire piece, Func<Point, int, bool>? occupied = null)
    {
        Wire? Other(Point end) => wires.Where(w => w != piece && w.Layer == piece.Layer && EndsAt(w, end)).ToList() is [var only] ? only : null;
        if (Other(piece.From) is not { } a || Other(piece.To) is not { } b || Math.Abs(a.Curve) > 1e-9 || Math.Abs(b.Curve) > 1e-9)
            return false;
        if (occupied?.Invoke(piece.From, piece.Layer) == true || occupied?.Invoke(piece.To, piece.Layer) == true)
            return false;
        var farA = GeometryMath.SamePoint(a.To, piece.From) ? a.From : a.To;
        var farB = GeometryMath.SamePoint(b.From, piece.To) ? b.To : b.From;
        // Where the line through a meets the line through b.
        var d1 = piece.From - farA;
        var d2 = piece.To - farB;
        var denominator = d1.X * d2.Y - d1.Y * d2.X;
        if (Math.Abs(denominator) < 1e-12)
            return false;
        var t = ((farB.X - farA.X) * d2.Y - (farB.Y - farA.Y) * d2.X) / denominator;
        var corner = new Point(Math.Round(farA.X + d1.X * t, 6), Math.Round(farA.Y + d1.Y * t, 6));
        // Only a real corner beyond both ends (not one behind a track).
        if (t < 1 - 1e-6)
            return false;
        SetEnd(a, piece.From, corner);
        SetEnd(b, piece.To, corner);
        wires.Remove(piece);
        return true;
    }

    /// <summary>Every corner of the wires mitred (each one met once); how many.</summary>
    public static int CutAll(List<Wire> wires, double radius, Func<Point, int, bool>? occupied = null)
    {
        var joints = wires
            .SelectMany(w => new[] { w.From, w.To })
            .DistinctBy(p => (Math.Round(p.X, 6), Math.Round(p.Y, 6))).ToList();
        return joints.Count(joint => Cut(wires, joint, radius, occupied) is not null);
    }

    private static void SetEnd(Wire w, Point at, Point to)
    {
        if (GeometryMath.SamePoint(w.From, at))
            w.From = to;
        else
            w.To = to;
    }
}
