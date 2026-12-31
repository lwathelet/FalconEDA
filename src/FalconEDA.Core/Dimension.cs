using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace FalconEDA.Core;

/// <summary>The kinds of dimension, as the file names them.</summary>
public enum DimensionType { Parallel, Horizontal, Vertical, Radius, Diameter, Angle, Leader }

/// <summary>
/// A dimension: two reference points and an alignment point, drawn as a measured line with arrows and its value.
/// Linear ones (parallel, horizontal, vertical) measure From-To with the dimension line through At; a radius goes from
/// the centre (From) to the arc (To); a diameter across the circle (From to To); an angle turns counter-clockwise
/// around From from To to At; a leader is an arrow at From with a line bent at To ending at At.
/// </summary>
public sealed class Dimension
{
    public required Point From { get; set; }
    public required Point To { get; set; }
    public required Point At { get; set; }
    public int Layer { get; set; }
    public DimensionType Type { get; set; }

    /// <summary>The dimension line's width; extension lines use <see cref="ExtWidth"/> when it is not 0.</summary>
    public double Width { get; set; } = 0.13;
    public double ExtWidth { get; set; }

    /// <summary>How far the extension lines go past the dimension line.</summary>
    public double ExtLength { get; set; }

    /// <summary>The gap between a reference point and its extension line.</summary>
    public double ExtOffset { get; set; }

    public double TextSize { get; set; } = 1.27;
    public int TextRatio { get; set; } = 8;

    /// <summary>The unit the value is shown in: mm, mil, inch or mic.</summary>
    public string Unit { get; set; } = "mm";
    public int Precision { get; set; } = 2;

    /// <summary>Whether the unit is shown after the value.</summary>
    public bool ShowUnit { get; set; }

    /// <summary>What this dimension was read from (the file's XML), so it is written back unchanged.</summary>
    public object? Source { get; set; }

    public Dimension Clone() => (Dimension)MemberwiseClone();

    public static DimensionType ParseType(string? text) =>
        Enum.TryParse<DimensionType>(text, ignoreCase: true, out var t) ? t : DimensionType.Parallel;

    public static string TypeName(DimensionType type) => type.ToString().ToLowerInvariant();

    public IEnumerable<Point> Points => [From, To, At];

    public void Move(Point delta)
    {
        From += delta;
        To += delta;
        At += delta;
    }

    public void Transform(Func<Point, Point> f)
    {
        From = f(From);
        To = f(To);
        At = f(At);
    }

    private bool Linear => Type is DimensionType.Parallel or DimensionType.Horizontal or DimensionType.Vertical;

    // The measured direction of a linear dimension.
    private Point Direction => Type switch
    {
        DimensionType.Horizontal => new Point(1, 0),
        DimensionType.Vertical => new Point(0, 1),
        _ => UnitVector(To - From) is { } d && d != default ? d : new Point(1, 0),
    };

    /// <summary>What it measures, in mm or degrees; NaN for a leader.</summary>
    public double Measured => Type switch
    {
        DimensionType.Leader => double.NaN,
        DimensionType.Angle => Sweep(),
        DimensionType.Horizontal => Math.Abs(To.X - From.X),
        DimensionType.Vertical => Math.Abs(To.Y - From.Y),
        _ => From.DistanceTo(To),
    };

    /// <summary>The text shown: the value in its unit and precision, R or Ø before a radius or diameter, ° after an angle.</summary>
    public string Label()
    {
        if (Type == DimensionType.Leader)
            return "";
        var precision = Math.Clamp(Precision, 0, 6);
        if (Type == DimensionType.Angle)
            return Measured.ToString("F" + precision, CultureInfo.InvariantCulture) + "°";
        var value = Measured * Unit switch { "mil" => 1 / 0.0254, "inch" => 1 / 25.4, "mic" => 1000, _ => 1 };
        var text = value.ToString("F" + precision, CultureInfo.InvariantCulture) + (ShowUnit ? Unit : "");
        return Type switch { DimensionType.Radius => "R" + text, DimensionType.Diameter => "Ø" + text, _ => text };
    }

    // Counter-clockwise from To to At around From, in degrees (0-360).
    private double Sweep()
    {
        var a = Math.Atan2(To.Y - From.Y, To.X - From.X);
        var b = Math.Atan2(At.Y - From.Y, At.X - From.X);
        var d = (b - a) * 180 / Math.PI;
        return ((d % 360) + 360) % 360;
    }

    /// <summary>Puts the alignment point where it belongs after a change (as the file expects): the middle of the dimension line.</summary>
    public void Normalize()
    {
        if (Linear)
        {
            var (a, b) = DimensionLine();
            At = (a + b) * 0.5;
        }
        else if (Type == DimensionType.Angle)
        {
            // To at the same distance from the centre as At.
            var r = From.DistanceTo(At);
            if (UnitVector(To - From) is { } u && u != default)
                To = From + u * r;
        }
    }

    // The two ends of a linear dimension's line, through At.
    private (Point A, Point B) DimensionLine()
    {
        var d = Direction;
        var n = new Point(-d.Y, d.X);
        return (From + n * Dot(At - From, n), To + n * Dot(At - To, n));
    }

    /// <summary>Distance from p to the dimension (its lines), for picking.</summary>
    public double DistanceTo(Point p)
    {
        var g = new Graphics();
        Draw(g);
        var lines = g.Wires.Select(w => w.DistanceTo(p));
        var points = Points.Select(q => q.DistanceTo(p));
        return lines.Concat(points).DefaultIfEmpty(double.MaxValue).Min();
    }

    /// <summary>Adds the lines, arrows and text this dimension is drawn with.</summary>
    public void Draw(Graphics g)
    {
        var arrow = Math.Max(TextSize * 0.8, Width * 5);
        var extWidth = ExtWidth > 0 ? ExtWidth : Width;
        var label = Label();
        var textLength = label.Length * TextSize * 0.8;
        void Line(Point a, Point b, double width) => g.Wires.Add(new Wire { From = a, To = b, Width = width, Layer = Layer });
        void Arrow(Point tip, Point direction)
        {
            var n = new Point(-direction.Y, direction.X);
            var back = tip - direction * arrow;
            g.Polygons.Add(new Polygon { Vertices = [tip, back + n * (arrow / 3.5), back - n * (arrow / 3.5)], Width = 0, Layer = Layer });
        }
        void Caption(Point at, Point along, bool below = false)
        {
            var angle = Math.Atan2(along.Y, along.X) * 180 / Math.PI;
            // Readable from below or the right.
            if (angle > 90.01 || angle <= -89.99)
                angle += 180;
            angle = ((angle % 360) + 360) % 360;
            g.Texts.Add(new Text
            {
                Value = label, Position = at, Size = TextSize, Ratio = TextRatio, Layer = Layer, Font = "vector",
                Rotation = new Rotation(Math.Round(angle, 4)),
                Align = new Align(HAlign.Center, below ? VAlign.Top : VAlign.Bottom),
            });
        }
        void Cross(Point c)
        {
            var s = TextSize / 2;
            Line(c - new Point(s, 0), c + new Point(s, 0), Width);
            Line(c - new Point(0, s), c + new Point(0, s), Width);
        }
        // A measured line between a and b: arrows inside when the text fits, outside pointing in when not.
        void Measure(Point a, Point b, Point textAt)
        {
            var d = UnitVector(b - a);
            if (d == default)
                return;
            var length = a.DistanceTo(b);
            var inside = length >= 2 * arrow + textLength * 0.5;
            if (inside)
            {
                Line(a, b, Width);
                Arrow(a, d * -1);
                Arrow(b, d);
            }
            else
            {
                Line(a - d * (arrow * 2.5), b + d * (arrow * 2.5), Width);
                Arrow(a, d);
                Arrow(b, d * -1);
                // Text wider than the gap goes past the far end.
                if (length < textLength + TextSize)
                    textAt = b + d * (arrow * 2.5 + textLength / 2 + TextSize * 0.3);
            }
            Caption(textAt + new Point(-d.Y, d.X) * (Width + TextSize * 0.25) * (d.X < -1e-9 || (Math.Abs(d.X) < 1e-9 && d.Y < 0) ? -1 : 1), d);
        }

        switch (Type)
        {
            case DimensionType.Parallel or DimensionType.Horizontal or DimensionType.Vertical:
            {
                var (a, b) = DimensionLine();
                foreach (var (from, to) in new[] { (From, a), (To, b) })
                {
                    var u = UnitVector(to - from);
                    if (u == default)
                        continue;
                    if (from.DistanceTo(to) > ExtOffset)
                        Line(from + u * ExtOffset, to + u * ExtLength, extWidth);
                }
                Measure(a, b, (a + b) * 0.5);
                break;
            }
            case DimensionType.Radius:
            {
                Cross(From);
                var u = UnitVector(To - From);
                if (u == default)
                    break;
                var t = Dot(At - From, u) / From.DistanceTo(To);
                if (t > 0 && t < 1 && From.DistanceTo(To) >= arrow + textLength)
                {
                    Line(From, To, Width);
                    Arrow(To, u);
                    Caption((From + To) * 0.5 + new Point(-u.Y, u.X) * (Width + TextSize * 0.25) * (u.X < -1e-9 ? -1 : 1), u);
                }
                else
                {
                    var end = To + u * Math.Max(arrow * 2 + textLength, Math.Max(0, Dot(At - To, u)));
                    Line(To, end, Width);
                    Arrow(To, u * -1);
                    Caption((To + u * arrow + end) * 0.5 + new Point(-u.Y, u.X) * (Width + TextSize * 0.25) * (u.X < -1e-9 ? -1 : 1), u);
                }
                break;
            }
            case DimensionType.Diameter:
            {
                Cross((From + To) * 0.5);
                var u = UnitVector(To - From);
                if (u == default)
                    break;
                var n = new Point(-u.Y, u.X);
                var off = Dot(At - From, n);
                if (Math.Abs(off) < 1e-6 && From.DistanceTo(To) >= 2 * arrow + textLength)
                    Measure(From, To, (From + To) * 0.5);
                else
                {
                    // Outside: like a parallel dimension through At.
                    var (a, b) = (From + n * off, To + n * off);
                    Line(From + n * Math.Sign(off) * ExtOffset, a + n * Math.Sign(off) * ExtLength, extWidth);
                    Line(To + n * Math.Sign(off) * ExtOffset, b + n * Math.Sign(off) * ExtLength, extWidth);
                    Measure(a, b, (a + b) * 0.5);
                }
                break;
            }
            case DimensionType.Angle:
            {
                var r = From.DistanceTo(At);
                if (r < 1e-9)
                    break;
                var a0 = Math.Atan2(To.Y - From.Y, To.X - From.X);
                var sweep = Sweep();
                var start = From + new Point(Math.Cos(a0), Math.Sin(a0)) * r;
                var end = From + new Point(Math.Cos(a0 + sweep * Math.PI / 180), Math.Sin(a0 + sweep * Math.PI / 180)) * r;
                g.Wires.Add(new Wire { From = start, To = end, Width = Width, Layer = Layer, Curve = sweep });
                // Legs from the centre to the arc's ends (past the reference points when they are inside).
                Line(From, start, extWidth);
                Line(From, end, extWidth);
                Arrow(start, new Point(Math.Sin(a0), -Math.Cos(a0)));
                var b0 = a0 + sweep * Math.PI / 180;
                Arrow(end, new Point(-Math.Sin(b0), Math.Cos(b0)));
                var mid = a0 + sweep * Math.PI / 360;
                var tangent = new Point(-Math.Sin(mid), Math.Cos(mid));
                Caption(From + new Point(Math.Cos(mid), Math.Sin(mid)) * (r + Width + TextSize * 0.25), tangent, below: Math.Sin(mid) < 0);
                break;
            }
            case DimensionType.Leader:
            {
                if (UnitVector(From - To) is { } u && u != default)
                    Arrow(From, u);
                Line(From, To, Width);
                Line(To, At, Width);
                break;
            }
        }
    }

    /// <summary>
    /// What dimensions are drawn with, placed by <paramref name="place"/> (an element's or symbol's position); a mirrored
    /// angle keeps turning counter-clockwise by swapping its legs.
    /// </summary>
    public static Graphics Drawn(IEnumerable<Dimension> dimensions, Func<Point, Point> place, bool mirror)
    {
        var g = new Graphics();
        foreach (var d in dimensions)
        {
            var placed = d.Clone();
            placed.Transform(place);
            if (mirror && placed.Type == DimensionType.Angle)
            {
                var r = placed.From.DistanceTo(placed.At);
                var (to, at) = (placed.At, placed.To);
                placed.To = to;
                placed.At = placed.From + UnitVector(at - placed.From) * r;
            }
            placed.Draw(g);
        }
        return g;
    }

    private static double Dot(Point a, Point b) => a.X * b.X + a.Y * b.Y;

    private static Point UnitVector(Point v)
    {
        var length = Math.Sqrt(v.X * v.X + v.Y * v.Y);
        return length < 1e-12 ? default : new Point(v.X / length, v.Y / length);
    }
}
