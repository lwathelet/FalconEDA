namespace FalconEDA.Core;

public enum PadShape { Square, Round, Octagon, Long, Offset }

/// <summary>A through-hole pad of a package.</summary>
public sealed class Pad
{
    public required string Name { get; set; }
    public required Point Position { get; set; }
    public double Drill { get; set; }

    /// <summary>The copper diameter; 0 lets the design rules decide (shown here as the drill plus a ring).</summary>
    public double Diameter { get; set; }
    public PadShape Shape { get; set; } = PadShape.Round;
    public Rotation Rotation { get; set; }

    /// <summary>Whether the solder mask is opened over it (Eagle's stop).</summary>
    public bool Stop { get; set; } = true;

    /// <summary>Whether a copper polygon of its signal joins it with thermal bars (else solid).</summary>
    public bool Thermals { get; set; } = true;

    /// <summary>What this pad was read from (the library's XML), so an edited package keeps it where unchanged.</summary>
    public object? Source { get; set; }

    /// <summary>The diameter drawn: as given, or the drill with a ring of a quarter of it, at least 0.254 mm.</summary>
    public double ShownDiameter => Diameter > 0 ? Diameter : Drill + 2 * Math.Max(0.25 * Drill, 0.254);

    public Pad Clone() => (Pad)MemberwiseClone();
}

/// <summary>A surface-mount pad of a package, on the top (1) or bottom (16) copper layer.</summary>
public sealed class Smd
{
    public required string Name { get; set; }
    public required Point Position { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public int Layer { get; set; } = 1;
    public Rotation Rotation { get; set; }

    /// <summary>Rounding of the corners in percent (100 makes a round or oval pad).</summary>
    public int Roundness { get; set; }

    /// <summary>Whether the solder mask is opened over it.</summary>
    public bool Stop { get; set; } = true;

    /// <summary>Whether it gets solder paste (Eagle's cream).</summary>
    public bool Cream { get; set; } = true;

    /// <summary>Whether a copper polygon of its signal joins it with thermal bars (else solid).</summary>
    public bool Thermals { get; set; } = true;

    /// <summary>What this SMD was read from (the library's XML).</summary>
    public object? Source { get; set; }

    public Smd Clone() => (Smd)MemberwiseClone();
}

/// <summary>A mounting hole (not plated, no copper).</summary>
public sealed class Hole
{
    public required Point Position { get; set; }
    public double Drill { get; set; }

    /// <summary>What this hole was read from (the library's XML).</summary>
    public object? Source { get; set; }

    public Hole Clone() => (Hole)MemberwiseClone();
}

/// <summary>A housing as used on the board: copper pads, holes and drawing on the board layers.</summary>
public sealed class Package
{
    public required string Name { get; init; }
    public string Description { get; init; } = "";

    /// <summary>What this package was read from (the library's XML), so it can be copied into a schematic.</summary>
    public object? Source { get; set; }
    public Graphics Graphics { get; } = new();
    public List<Pad> Pads { get; } = new();
    public List<Smd> Smds { get; } = new();
    public List<Hole> Holes { get; } = new();

    public const int PadsLayer = 17;
    public const int HolesLayer = 45;

    /// <summary>
    /// Not a real layer: the pad and SMD names the package editor writes over the copper, drawn in black so they
    /// read on pads, SMDs and the white lines running into them.
    /// </summary>
    public const int PadNamesLayer = -1;

    /// <summary>Drawing only: a drilled hole of a pad or via, shown in the background colour over the copper.</summary>
    public const int DrillLayer = -2;

    /// <summary>Drawing only: the layers a via joins ("1-16"), written in its hole.</summary>
    public const int ViaTextLayer = -3;

    /// <summary>Drawing only: a hole (not plated), shown in grey whether or not the Holes layer is, as Eagle does.</summary>
    public const int HoleFillLayer = -4;

    /// <summary>
    /// Everything drawn, pads and SMDs as filled shapes on their layers (pads on Pads, 17), drills and holes as
    /// circles on Holes (45), for showing the package. With <paramref name="names"/>, the pad and SMD names too.
    /// </summary>
    public Graphics Drawing(bool names = false) => Draw(Graphics, Pads, Smds, Holes, names);

    public static Graphics Draw(Graphics graphics, IEnumerable<Pad> pads, IEnumerable<Smd> smds, IEnumerable<Hole> holes, bool names,
        Func<Pad, double>? padDiameter = null)
    {
        var drawing = new Graphics();
        drawing.Wires.AddRange(graphics.Wires);
        drawing.Circles.AddRange(graphics.Circles);
        drawing.Polygons.AddRange(graphics.Polygons);
        drawing.Rectangles.AddRange(graphics.Rectangles);
        drawing.Texts.AddRange(graphics.Texts);
        drawing.Dimensions.AddRange(graphics.Dimensions);

        foreach (var smd in smds)
        {
            drawing.Polygons.Add(new Polygon { Vertices = SmdOutline(smd), Layer = smd.Layer });
            if (names)
                drawing.Texts.Add(NameText(smd.Name, smd.Position, Math.Min(smd.Width, smd.Height)));
        }

        foreach (var pad in pads)
        {
            // On a board the design rules size the pad; in the library it is shown as given.
            var sized = pad;
            if (padDiameter is not null)
            {
                sized = pad.Clone();
                sized.Diameter = padDiameter(pad);
            }
            var outline = PadOutline(sized);
            if (outline is null)
                drawing.Circles.Add(new Circle { Center = pad.Position, Radius = sized.ShownDiameter / 2, Layer = PadsLayer });
            else
                drawing.Polygons.Add(new Polygon { Vertices = outline, Layer = PadsLayer });
            if (pad.Drill > 0)
                drawing.Circles.Add(new Circle { Center = pad.Position, Radius = pad.Drill / 2, Layer = DrillLayer });
            if (names)
                drawing.Texts.Add(NameText(pad.Name, pad.Position, pad.ShownDiameter));
        }

        foreach (var hole in holes)
        {
            drawing.Circles.Add(new Circle { Center = hole.Position, Radius = hole.Drill / 2, Layer = HoleFillLayer });
            drawing.Circles.Add(new Circle { Center = hole.Position, Radius = hole.Drill / 2, Width = 0.1, Layer = HolesLayer });
        }
        return drawing;
    }

    // A pad's name in its middle, sized to fit it.
    private static Text NameText(string name, Point at, double size) => new()
    {
        Value = name,
        Position = at,
        Size = Math.Clamp(size * 0.5, 0.2, 1.5),
        Layer = PadNamesLayer,
        Align = new Align(HAlign.Center, VAlign.Center),
    };

    public static IReadOnlyList<Point> SmdOutline(Smd smd)
    {
        var transform = new Transform(smd.Position, smd.Rotation);
        var (w, h) = (smd.Width / 2, smd.Height / 2);
        // Roundness rounds the corners: the radius is that share of half the shorter side (100: round or oval).
        var r = Math.Clamp(smd.Roundness, 0, 100) / 100.0 * Math.Min(w, h);
        if (r < 1e-6)
            return new[] { new Point(-w, -h), new Point(w, -h), new Point(w, h), new Point(-w, h) }.Select(transform.Apply).ToList();
        var points = new List<Point>();
        foreach (var (cx, cy, start) in new[] { (w - r, -h + r, -90.0), (w - r, h - r, 0.0), (-w + r, h - r, 90.0), (-w + r, -h + r, 180.0) })
        {
            for (var i = 0; i <= 6; i++)
                points.Add(new Point(cx, cy) + Point.Direction(start + 15 * i) * r);
        }
        return points.Select(transform.Apply).ToList();
    }

    /// <summary>The outline of a pad's copper, or null for a round pad (a circle).</summary>
    public static IReadOnlyList<Point>? PadOutline(Pad pad)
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
        return outline?.Select(transform.Apply).ToList();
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
