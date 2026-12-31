namespace FalconEDA.Core;

/// <summary>Plain drawing on a sheet: lines, arcs, texts, circles, rectangles and polygons that belong to no net.</summary>
public sealed partial class Sheet
{
    public void AddCircle(Circle circle)
    {
        Plain.Circles.Add(circle);
        Modified = true;
    }

    public void AddRectangle(Rectangle rectangle)
    {
        Plain.Rectangles.Add(rectangle);
        Modified = true;
    }

    public void AddPolygon(Polygon polygon)
    {
        Plain.Polygons.Add(polygon);
        Modified = true;
    }

    public void AddDimension(Dimension dimension)
    {
        Plain.Dimensions.Add(dimension);
        Modified = true;
    }

    public void AddText(Text text)
    {
        Plain.Texts.Add(text);
        Modified = true;
    }

    /// <summary>The plain text, circle, rectangle or polygon at <paramref name="p"/>, if any (texts first, as they sit on top).</summary>
    public object? PlainShapeAt(Point p, double radius)
    {
        foreach (var text in Plain.Texts)
        {
            var shown = new TextPrimitive(text.Value, text.Position, text.Size, text.Rotation.Angle, text.Align, text.Layer);
            if (shown.Contains(p, radius))
                return text;
        }
        foreach (var dimension in Plain.Dimensions)
        {
            if (dimension.DistanceTo(p) <= radius)
                return dimension;
        }
        foreach (var circle in Plain.Circles)
        {
            var d = circle.Center.DistanceTo(p);
            if (Math.Abs(d - circle.Radius) <= radius + circle.Width / 2 || (circle.Width == 0 && d <= circle.Radius))
                return circle;
        }
        foreach (var rectangle in Plain.Rectangles)
        {
            if (p.X >= rectangle.Min.X - radius && p.X <= rectangle.Max.X + radius && p.Y >= rectangle.Min.Y - radius && p.Y <= rectangle.Max.Y + radius)
                return rectangle;
        }
        foreach (var polygon in Plain.Polygons)
        {
            if (GeometryMath.InsidePolygon(p, polygon.Vertices) || polygon.Vertices.Select((v, i) => GeometryMath.DistanceToSegment(p, v, polygon.Vertices[(i + 1) % polygon.Vertices.Count])).Min() <= radius)
                return polygon;
        }
        return null;
    }

    /// <summary>Deletes a plain text, circle, rectangle or polygon.</summary>
    public bool DeleteShape(object shape)
    {
        var removed = shape switch
        {
            Text t => Plain.Texts.Remove(t),
            Circle c => Plain.Circles.Remove(c),
            Rectangle r => Plain.Rectangles.Remove(r),
            Polygon p => Plain.Polygons.Remove(p),
            Dimension d => Plain.Dimensions.Remove(d),
            _ => false,
        };
        Modified |= removed;
        return removed;
    }

    /// <summary>
    /// SPLIT: cuts <paramref name="wire"/> at <paramref name="p"/> into two wires that meet there, so the new corner
    /// can be moved. The wire keeps its start and gets <paramref name="p"/> as its end; the returned new wire runs on to
    /// the old end. An arc becomes two straight wires.
    /// </summary>
    public Wire SplitWire(Wire wire, Point p)
    {
        var second = wire.Clone();
        second.Source = null;
        second.From = p;
        second.Curve = 0;
        wire.To = p;
        wire.Curve = 0;

        var list = Wires.Contains(wire) ? Wires
            : Nets.Concat(Busses).FirstOrDefault(n => n.Wires.Contains(wire))?.Wires
            ?? throw new ArgumentException("The wire is not on this sheet.", nameof(wire));
        list.Insert(list.IndexOf(wire) + 1, second);
        Modified = true;
        return second;
    }
}
