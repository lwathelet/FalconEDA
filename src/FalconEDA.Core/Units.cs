namespace FalconEDA.Core;

public enum Unit
{
    Mic,
    Mm,
    Mil,
    Inch,
}

public static class Units
{
    public static double ToMm(this Unit unit) => unit switch
    {
        Unit.Mic => 0.001,
        Unit.Mm => 1,
        Unit.Mil => 0.0254,
        Unit.Inch => 25.4,
        _ => throw new ArgumentOutOfRangeException(nameof(unit)),
    };

    public static string Name(this Unit unit) => unit.ToString().ToLowerInvariant();
}

public enum GridStyle
{
    Lines,
    Dots,
}

public sealed class GridSettings
{
    /// <summary>Grid size, expressed in <see cref="Unit"/>.</summary>
    public double Size { get; set; } = 0.1;
    public Unit Unit { get; set; } = Unit.Inch;
    public bool Visible { get; set; } = true;
    public GridStyle Style { get; set; } = GridStyle.Lines;

    /// <summary>Only every so many grid steps is drawn; snapping is still to every step.</summary>
    public int Multiple { get; set; } = 1;

    /// <summary>The alternative grid, used while Alt is held.</summary>
    public double AltSize { get; set; } = 0.01;
    public Unit AltUnit { get; set; } = Unit.Inch;

    /// <summary>Set while Alt is held: snapping uses the alternative grid.</summary>
    public bool UseAlt { get; set; }

    public double SizeMm => UseAlt ? AltSize * AltUnit.ToMm() : Size * Unit.ToMm();

    /// <summary>The finest size worth setting in a unit.</summary>
    public static double Finest(Unit unit) => unit switch
    {
        Unit.Mic => 0.1,
        Unit.Mm => 0.0001,
        Unit.Mil => 0.01,
        _ => 0.00001,
    };

    /// <summary>The usual grid of a schematic: 0.1 inch, 0.01 inch with Alt.</summary>
    public static GridSettings SchematicDefault() => new();

    /// <summary>The usual grid of a board: 50 mil, 25 mil with Alt.</summary>
    public static GridSettings BoardDefault() => new() { Size = 50, Unit = Unit.Mil, AltSize = 25, AltUnit = Unit.Mil };

    public GridSettings Clone() => (GridSettings)MemberwiseClone();

    public void CopyFrom(GridSettings other)
    {
        Size = other.Size;
        Unit = other.Unit;
        Visible = other.Visible;
        Style = other.Style;
        Multiple = other.Multiple;
        AltSize = other.AltSize;
        AltUnit = other.AltUnit;
    }

    public Point Snap(Point p)
    {
        var s = SizeMm;
        return new Point(Math.Round(p.X / s) * s, Math.Round(p.Y / s) * s);
    }
}
