using System.Globalization;

namespace FalconEDA.Core;

/// <summary>A point in board/sheet space. Units are millimetres.</summary>
public readonly record struct Point(double X, double Y)
{
    public static Point operator +(Point a, Point b) => new(a.X + b.X, a.Y + b.Y);
    public static Point operator -(Point a, Point b) => new(a.X - b.X, a.Y - b.Y);
    public static Point operator *(Point a, double f) => new(a.X * f, a.Y * f);

    public double DistanceTo(Point other) => Math.Sqrt((X - other.X) * (X - other.X) + (Y - other.Y) * (Y - other.Y));

    /// <summary>Unit vector at <paramref name="degrees"/>, exact for multiples of 90.</summary>
    public static Point Direction(double degrees)
    {
        var a = ((degrees % 360) + 360) % 360;
        return a switch
        {
            0 => new Point(1, 0),
            90 => new Point(0, 1),
            180 => new Point(-1, 0),
            270 => new Point(0, -1),
            _ => new Point(Math.Cos(a * Math.PI / 180), Math.Sin(a * Math.PI / 180)),
        };
    }
}

public readonly record struct Rect(Point Min, Point Max)
{
    public double Width => Max.X - Min.X;
    public double Height => Max.Y - Min.Y;
}

/// <summary>
/// An Eagle-style orientation such as R90 or MR180: an angle in degrees,
/// an optional mirror (applied after the rotation, flips X) and the "spin" flag that keeps text upside down.
/// </summary>
public readonly record struct Rotation(double Angle, bool Mirror = false, bool Spin = false)
{
    public static Rotation Parse(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return default;

        var mirror = false;
        var spin = false;
        var i = 0;
        for (; i < text.Length && char.IsLetter(text[i]); i++)
        {
            if (text[i] == 'M') mirror = true;
            else if (text[i] == 'S') spin = true;
        }
        var angle = i < text.Length ? double.Parse(text[i..], CultureInfo.InvariantCulture) : 0;
        return new Rotation(angle, mirror, spin);
    }

    public override string ToString() =>
        $"{(Spin ? "S" : "")}{(Mirror ? "M" : "")}R{Angle.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    /// The orientation after turning the object 90 degrees counter-clockwise on the sheet.
    /// Because the mirror is applied after the rotation, a mirrored object's own angle turns the other way.
    /// </summary>
    public Rotation Rotated90() => this with { Angle = GeometryMath.NormalizeAngle(Mirror ? Angle - 90 : Angle + 90) };

    /// <summary>The orientation after mirroring the object left-to-right on the sheet.</summary>
    public Rotation Mirrored() => this with { Mirror = !Mirror };
}

/// <summary>Places local coordinates (a symbol) into the sheet: rotate, mirror, then move.</summary>
public readonly record struct Transform(Point Offset, Rotation Rotation)
{
    public static Transform Identity => new(new Point(0, 0), default);

    public Point Apply(Point p)
    {
        var d = Point.Direction(Rotation.Angle);
        var x = p.X * d.X - p.Y * d.Y;
        var y = p.X * d.Y + p.Y * d.X;
        return new Point(Offset.X + (Rotation.Mirror ? -x : x), Offset.Y + y);
    }
}

public static class GeometryMath
{
    /// <summary>Distances below this are treated as zero.</summary>
    public const double Epsilon = 1e-6;

    public static double DistanceToSegment(Point p, Point a, Point b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var lengthSquared = dx * dx + dy * dy;
        if (lengthSquared < Epsilon * Epsilon)
            return p.DistanceTo(a);

        var t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lengthSquared, 0, 1);
        return p.DistanceTo(new Point(a.X + t * dx, a.Y + t * dy));
    }

    public static bool SamePoint(Point a, Point b) => a.DistanceTo(b) < Epsilon;

    public static double NormalizeAngle(double degrees) => ((degrees % 360) + 360) % 360;

    /// <summary>Whether <paramref name="p"/> is inside the polygon (even-odd rule).</summary>
    public static bool InsidePolygon(Point p, IReadOnlyList<Point> vertices)
    {
        var inside = false;
        for (int i = 0, j = vertices.Count - 1; i < vertices.Count; j = i++)
        {
            var a = vertices[i];
            var b = vertices[j];
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X)
                inside = !inside;
        }
        return inside;
    }

    /// <summary>
    /// The arc angle (Eagle's curve, counter-clockwise positive) of the arc from <paramref name="from"/> to
    /// <paramref name="to"/> that passes through <paramref name="through"/>; 0 when the three points are in line.
    /// </summary>
    public static double ArcCurve(Point from, Point to, Point through)
    {
        var cross = (to.X - from.X) * (through.Y - from.Y) - (to.Y - from.Y) * (through.X - from.X);
        if (Math.Abs(cross) < 1e-9 || SamePoint(from, to))
            return 0;
        // The angle at the point on the arc is half of the arc not containing it (inscribed angle).
        var a = from - through;
        var b = to - through;
        var angle = Math.Acos(Math.Clamp((a.X * b.X + a.Y * b.Y) / (a.DistanceTo(new Point(0, 0)) * b.DistanceTo(new Point(0, 0))), -1, 1)) * 180 / Math.PI;
        var curve = Math.Min(359.9, 360 - 2 * angle);
        return Math.Round(-Math.Sign(cross) * curve, 4);
    }

    /// <summary>Turns <paramref name="p"/> 90 degrees counter-clockwise around <paramref name="pivot"/>.</summary>
    public static Point Rotate90(Point p, Point pivot) => new(pivot.X - (p.Y - pivot.Y), pivot.Y + (p.X - pivot.X));

    /// <summary>Mirrors <paramref name="p"/> left-to-right about the vertical line through <paramref name="pivot"/>.</summary>
    public static Point MirrorX(Point p, Point pivot) => new(2 * pivot.X - p.X, p.Y);
}
