namespace FalconEDA.Core;

public enum PadShape { Square, Round, Octagon, Long, Offset }

/// <summary>A through-hole pad of a package.</summary>
public sealed class Pad
{
    public required string Name { get; init; }
    public required Point Position { get; init; }
    public double Drill { get; init; }

    /// <summary>The copper diameter; 0 lets the design rules decide (shown here as the drill plus a ring).</summary>
    public double Diameter { get; init; }
    public PadShape Shape { get; init; } = PadShape.Round;
    public Rotation Rotation { get; init; }

    /// <summary>The diameter drawn: as given, or the drill with a ring of a quarter of it, at least 0.254 mm.</summary>
    public double ShownDiameter => Diameter > 0 ? Diameter : Drill + 2 * Math.Max(0.25 * Drill, 0.254);
}

/// <summary>A surface-mount pad of a package, on the top (1) or bottom (16) copper layer.</summary>
public sealed class Smd
{
    public required string Name { get; init; }
    public required Point Position { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public int Layer { get; init; } = 1;
    public Rotation Rotation { get; init; }

    /// <summary>Rounding of the corners in percent (100 makes a round or oval pad).</summary>
    public int Roundness { get; init; }
}

/// <summary>A housing as used on the board: copper pads, holes and drawing on the board layers.</summary>
public sealed class Package
{
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public Graphics Graphics { get; } = new();
    public List<Pad> Pads { get; } = new();
    public List<Smd> Smds { get; } = new();

    /// <summary>Mounting holes: position and drill.</summary>
    public List<(Point Position, double Drill)> Holes { get; } = new();

    public const int PadsLayer = 17;
    public const int HolesLayer = 45;

    /// <summary>
    /// Everything drawn, pads and SMDs as filled shapes on their layers (pads on Pads, 17), drills and holes as
    /// circles on Holes (45), for showing the package.
    /// </summary>
    public Graphics Drawing()
    {
        var drawing = new Graphics();
        drawing.Wires.AddRange(Graphics.Wires);
        drawing.Circles.AddRange(Graphics.Circles);
        drawing.Polygons.AddRange(Graphics.Polygons);
        drawing.Rectangles.AddRange(Graphics.Rectangles);
        drawing.Texts.AddRange(Graphics.Texts);

        foreach (var smd in Smds)
        {
            var transform = new Transform(smd.Position, smd.Rotation);
            var (w, h) = (smd.Width / 2, smd.Height / 2);
            drawing.Polygons.Add(new Polygon
            {
                Vertices = new[] { new Point(-w, -h), new Point(w, -h), new Point(w, h), new Point(-w, h) }.Select(transform.Apply).ToList(),
                Layer = smd.Layer,
            });
        }

        foreach (var pad in Pads)
        {
            var d = pad.ShownDiameter / 2;
            var transform = new Transform(pad.Position, pad.Rotation);
            IEnumerable<Point>? outline = pad.Shape switch
            {
                PadShape.Square => [new(-d, -d), new(d, -d), new(d, d), new(-d, d)],
                PadShape.Octagon => Enumerable.Range(0, 8).Select(i => Point.Direction(22.5 + 45 * i) * (d / Math.Cos(Math.PI / 8))),
                // Long and offset pads: twice as long as wide, with round ends.
                PadShape.Long => Stadium(-d, d, d),
                PadShape.Offset => Stadium(0, 2 * d, d),
                _ => null,
            };
            if (outline is null)
                drawing.Circles.Add(new Circle { Center = pad.Position, Radius = d, Layer = PadsLayer });
            else
                drawing.Polygons.Add(new Polygon { Vertices = outline.Select(transform.Apply).ToList(), Layer = PadsLayer });
            if (pad.Drill > 0)
                drawing.Circles.Add(new Circle { Center = pad.Position, Radius = pad.Drill / 2, Width = 0.05, Layer = HolesLayer });
        }

        foreach (var (position, drill) in Holes)
            drawing.Circles.Add(new Circle { Center = position, Radius = drill / 2, Width = 0.1, Layer = HolesLayer });
        return drawing;
    }

    // A pad from x1 to x2 with round ends of radius r.
    private static IEnumerable<Point> Stadium(double x1, double x2, double r)
    {
        for (var i = 0; i <= 12; i++)
            yield return new Point(x2, 0) + Point.Direction(-90 + 15 * i) * r;
        for (var i = 0; i <= 12; i++)
            yield return new Point(x1, 0) + Point.Direction(90 + 15 * i) * r;
    }
}
