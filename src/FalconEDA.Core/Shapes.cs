namespace FalconEDA.Core;

public enum HAlign { Left, Center, Right }

public enum VAlign { Bottom, Center, Top }

public readonly record struct Align(HAlign H, VAlign V)
{
    public static Align BottomLeft => new(HAlign.Left, VAlign.Bottom);

    /// <summary>Parses Eagle names such as "bottom-left", "center" or "top-right".</summary>
    public static Align Parse(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return BottomLeft;
        if (text == "center")
            return new Align(HAlign.Center, VAlign.Center);

        var parts = text.Split('-');
        var v = parts[0] switch { "top" => VAlign.Top, "center" => VAlign.Center, _ => VAlign.Bottom };
        var h = parts.Length > 1 ? parts[1] switch { "right" => HAlign.Right, "center" => HAlign.Center, _ => HAlign.Left } : HAlign.Left;
        return new Align(h, v);
    }

    public Align FlipH() => this with { H = H switch { HAlign.Left => HAlign.Right, HAlign.Right => HAlign.Left, _ => H } };

    public Align FlipV() => this with { V = V switch { VAlign.Bottom => VAlign.Top, VAlign.Top => VAlign.Bottom, _ => V } };
}

public sealed class Layer
{
    public required int Number { get; init; }
    public required string Name { get; set; }

    /// <summary>Index into the 16-colour palette, as stored in Eagle files.</summary>
    public int Color { get; set; } = 7;

    /// <summary>Eagle's fill pattern number; 1 is solid.</summary>
    public int Fill { get; set; } = 1;
    public bool Visible { get; set; } = true;

    public override string ToString() => $"{Number} {Name}";
}

public sealed class Wire
{
    public required Point From { get; set; }
    public required Point To { get; set; }
    public double Width { get; set; } = 0.15;
    public int Layer { get; set; }

    /// <summary>Arc angle in degrees; positive is counter-clockwise, 0 is a straight line.</summary>
    public double Curve { get; set; }

    /// <summary>Eagle line style: continuous, longdash, shortdash or dashdot.</summary>
    public string Style { get; set; } = "continuous";

    /// <summary>End cap of an arc: round or flat.</summary>
    public string Cap { get; init; } = "round";

    /// <summary>What this wire was read from (the file reader's XML), so a moved wire can be updated in place.</summary>
    public object? Source { get; set; }

    public double DistanceTo(Point p) => GeometryMath.DistanceToSegment(p, From, To);

    public Wire Clone() => (Wire)MemberwiseClone();
}

public sealed class Circle
{
    public required Point Center { get; set; }
    public required double Radius { get; init; }

    /// <summary>Line width; 0 means filled.</summary>
    public double Width { get; set; }
    public int Layer { get; set; }

    /// <summary>What this circle was read from (the file's XML), so it is written back unchanged.</summary>
    public object? Source { get; set; }

    public Circle Clone() => (Circle)MemberwiseClone();
}

public sealed class Polygon
{
    public required IReadOnlyList<Point> Vertices { get; set; }
    public double Width { get; set; }
    public int Layer { get; set; }

    /// <summary>Drawing only: holes cut out of the area (a poured copper polygon has them around what it avoids).</summary>
    public IReadOnlyList<IReadOnlyList<Point>> Holes { get; set; } = [];

    /// <summary>A copper polygon's distance to other signals' copper (0: the design rules decide).</summary>
    public double Isolate { get; set; }

    /// <summary>The order copper polygons are poured in: a lower rank first, and the others keep away from it.</summary>
    public int Rank { get; set; } = 1;

    /// <summary>Pads of its signal joined with thermal bars (else solid).</summary>
    public bool Thermals { get; set; } = true;

    /// <summary>Keep the pieces that touch nothing of the signal (Eagle's orphans).</summary>
    public bool Orphans { get; set; }

    /// <summary>What this polygon was read from (the file's XML), so it is written back unchanged.</summary>
    public object? Source { get; set; }

    public Polygon Clone() => (Polygon)MemberwiseClone();
}

public sealed class Rectangle
{
    public required Point Min { get; set; }
    public required Point Max { get; set; }
    public int Layer { get; set; }
    public Rotation Rotation { get; set; }

    /// <summary>What this rectangle was read from (the file's XML), so it is written back unchanged.</summary>
    public object? Source { get; set; }

    public Rectangle Clone() => (Rectangle)MemberwiseClone();
}

public sealed class Text
{
    public required string Value { get; set; }
    public required Point Position { get; set; }
    public double Size { get; set; } = 1.778;
    public int Layer { get; set; }
    public Rotation Rotation { get; set; }
    public Align Align { get; set; } = Align.BottomLeft;

    /// <summary>Eagle's font: vector, proportional or fixed.</summary>
    public string Font { get; set; } = "proportional";

    /// <summary>Stroke width of the vector font, in % of the size (Eagle's ratio, 8 when not given).</summary>
    public int Ratio { get; set; } = 8;

    /// <summary>Space between the lines of a text of several lines, in % of the size (50 when not given).</summary>
    public int LineDistance { get; set; } = 50;

    /// <summary>What this text was read from (the file's XML), so it is written back unchanged.</summary>
    public object? Source { get; set; }

    public Text Clone() => (Text)MemberwiseClone();
}

public sealed class Frame
{
    public required Point Min { get; init; }
    public required Point Max { get; init; }
    public int Columns { get; init; }
    public int Rows { get; init; }
    public int Layer { get; init; }
}

public enum PinLength { Point, Short, Middle, Long }

public enum PinVisible { Off, Pad, Pin, Both }

/// <summary>Eagle's pin function: an inverting circle (dot), a clock triangle (clk), or both (dotclk).</summary>
public enum PinFunction { None, Dot, Clock, DotClock }

public sealed class Pin
{
    public required string Name { get; set; }

    /// <summary>What this pin was read from (the library's XML), so an edited symbol keeps it where unchanged.</summary>
    public object? Source { get; set; }

    public Pin Clone() => (Pin)MemberwiseClone();

    /// <summary>The connection point; the pin line runs from here in the direction of <see cref="Rotation"/>.</summary>
    public required Point Position { get; set; }
    public Rotation Rotation { get; set; }
    public PinLength Length { get; set; } = PinLength.Long;
    public PinVisible Visible { get; set; } = PinVisible.Both;
    public PinFunction Function { get; set; }

    /// <summary>Eagle's pin direction (nc, in, out, io, oc, pwr, pas, hiz, sup); io when not given.</summary>
    public string Direction { get; set; } = "io";

    /// <summary>Pins with the same swap level above 0 can be swapped.</summary>
    public int SwapLevel { get; set; }

    public double LengthMm => Length switch
    {
        PinLength.Point => 0,
        PinLength.Short => 2.54,
        PinLength.Middle => 5.08,
        _ => 7.62,
    };

    /// <summary>The name without Eagle's "@n" suffix used for pins that share a name.</summary>
    public string DisplayName => Name.Split('@')[0];
}

/// <summary>Plain graphics, as found in symbols and in a sheet's plain section.</summary>
public sealed class Graphics
{
    public List<Wire> Wires { get; } = new();
    public List<Circle> Circles { get; } = new();
    public List<Polygon> Polygons { get; } = new();
    public List<Rectangle> Rectangles { get; } = new();
    public List<Text> Texts { get; } = new();
    public List<Frame> Frames { get; } = new();
    public List<Dimension> Dimensions { get; } = new();
}
