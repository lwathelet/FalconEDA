namespace FalconEDA.Core;

/// <summary>How a net or wire bends between two clicks (SET WIRE_BEND), numbered as in Eagle.</summary>
public enum WireBend
{
    HorizontalThenVertical = 0,
    StraightThen45 = 1,
    Direct = 2,
    Diagonal45ThenStraight = 3,
    VerticalThenHorizontal = 4,
    QuarterCircle = 5,
}

/// <summary>How a corner is cut when the corner radius is not 0: with an arc or with a straight line.</summary>
public enum MiterStyle { Round, Straight }

/// <summary>One piece of a routed wire: a straight line, or an arc when <see cref="Curve"/> is not 0.</summary>
public readonly record struct WirePiece(Point From, Point To, double Curve = 0);

public static class WireRouting
{
    /// <summary>The pieces drawn from <paramref name="from"/> to <paramref name="to"/> with the given bend and corner.</summary>
    public static IReadOnlyList<WirePiece> Route(Point from, Point to, WireBend bend, double miterRadius = 0,
        MiterStyle miter = MiterStyle.Round)
    {
        if (GeometryMath.SamePoint(from, to))
            return Array.Empty<WirePiece>();

        var dx = to.X - from.X;
        var dy = to.Y - from.Y;
        var sx = Math.Sign(dx);
        var sy = Math.Sign(dy);
        var ax = Math.Abs(dx);
        var ay = Math.Abs(dy);
        var d = Math.Min(ax, ay);

        Point? corner = bend switch
        {
            WireBend.HorizontalThenVertical => new Point(to.X, from.Y),
            WireBend.VerticalThenHorizontal => new Point(from.X, to.Y),
            WireBend.StraightThen45 => ax >= ay ? new Point(from.X + sx * (ax - d), from.Y) : new Point(from.X, from.Y + sy * (ay - d)),
            WireBend.Diagonal45ThenStraight => new Point(from.X + sx * d, from.Y + sy * d),
            _ => null,
        };

        if (bend == WireBend.QuarterCircle)
        {
            if (d < GeometryMath.Epsilon)
                return [new WirePiece(from, to)];
            // A straight piece along the longer side, then a quarter circle into the end.
            var start = ax >= ay ? new Point(from.X + sx * (ax - d), from.Y) : new Point(from.X, from.Y + sy * (ay - d));
            var curve = ax >= ay ? 90.0 * sx * sy : -90.0 * sx * sy;
            var pieces = new List<WirePiece>();
            if (!GeometryMath.SamePoint(from, start))
                pieces.Add(new WirePiece(from, start));
            pieces.Add(new WirePiece(start, to, curve));
            return pieces;
        }

        if (corner is not { } c || GeometryMath.SamePoint(c, from) || GeometryMath.SamePoint(c, to))
            return [new WirePiece(from, to)];
        return Corner(from, c, to, miterRadius, miter);
    }

    /// <summary>Two legs through a corner; with a radius the corner is cut by an arc or a straight line, as Eagle's miter.</summary>
    private static IReadOnlyList<WirePiece> Corner(Point from, Point corner, Point to, double radius, MiterStyle miter)
    {
        var (ux, uy, lengthA) = Direction(from, corner);
        var (vx, vy, lengthB) = Direction(corner, to);
        var cross = ux * vy - uy * vx;
        var dot = ux * vx + uy * vy;
        var turn = Math.Atan2(cross, dot);
        if (radius <= 0 || Math.Abs(cross) < 1e-9)
            return [new WirePiece(from, corner), new WirePiece(corner, to)];

        var trim = Math.Min(radius * Math.Tan(Math.Abs(turn) / 2), Math.Min(lengthA, lengthB));
        // Rounded to 1e-6 mm so that exact corners stay exact (10 - 8 is 2, not 1.9999999999999998).
        var p1 = new Point(Math.Round(corner.X - ux * trim, 6), Math.Round(corner.Y - uy * trim, 6));
        var p2 = new Point(Math.Round(corner.X + vx * trim, 6), Math.Round(corner.Y + vy * trim, 6));
        var pieces = new List<WirePiece>();
        if (!GeometryMath.SamePoint(from, p1))
            pieces.Add(new WirePiece(from, p1));
        pieces.Add(new WirePiece(p1, p2, miter == MiterStyle.Round ? Math.Round(turn * 180 / Math.PI, 6) : 0));
        if (!GeometryMath.SamePoint(p2, to))
            pieces.Add(new WirePiece(p2, to));
        return pieces;
    }

    private static (double X, double Y, double Length) Direction(Point a, Point b)
    {
        var length = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
        return ((b.X - a.X) / length, (b.Y - a.Y) / length, length);
    }

    /// <summary>The next bend for the right mouse button, as Eagle cycles through them.</summary>
    /// <summary>The same bend the other way round (what a right-click does while drawing): the corner on the other side.</summary>
    public static WireBend Flip(WireBend bend) => bend switch
    {
        WireBend.HorizontalThenVertical => WireBend.VerticalThenHorizontal,
        WireBend.VerticalThenHorizontal => WireBend.HorizontalThenVertical,
        WireBend.StraightThen45 => WireBend.Diagonal45ThenStraight,
        WireBend.Diagonal45ThenStraight => WireBend.StraightThen45,
        _ => bend,
    };

    public static WireBend Next(WireBend bend) => bend == WireBend.QuarterCircle ? WireBend.HorizontalThenVertical : bend + 1;
}
