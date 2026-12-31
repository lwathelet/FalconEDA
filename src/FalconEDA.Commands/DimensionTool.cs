using System;
using System.Collections.Generic;
using System.Linq;
using FalconEDA.Core;

namespace FalconEDA.Commands;

/// <summary>
/// DIMENSION: measures. A click on a straight line measures its length, on an arc its radius, on a circle or hole its
/// diameter; the next click places the dimension line. Elsewhere it takes the type's points: the two ends and where the
/// line goes (linear), centre, arc and where (radius), across a circle and where (diameter), centre and two legs
/// (angle), or arrow, bend and end (leader). A right-click changes the type.
/// </summary>
/// <summary>Where DIMENSION draws: the board, or a schematic sheet, symbol or package.</summary>
public interface IDimensionHost
{
    DimensionType DimensionType { get; set; }
    Dimension DimensionStyle { get; }
    int Layer { get; }
    double TextSize { get; }

    /// <summary>A line, arc, circle or hole at the point, to measure.</summary>
    object? MeasurableAt(Point p, double radius);

    void AddDimension(Dimension dimension);
    void Say(string text);
    void Refresh();
    void LeaveTool();
}

public sealed class DimensionTool : ITool
{
    private static readonly DimensionType[] Order =
    [
        DimensionType.Parallel, DimensionType.Horizontal, DimensionType.Vertical, DimensionType.Radius,
        DimensionType.Diameter, DimensionType.Angle, DimensionType.Leader,
    ];

    private readonly IDimensionHost _editor;
    private readonly List<Point> _points = [];
    private Point _cursor;

    public DimensionTool(IDimensionHost editor) => _editor = editor;

    private DimensionType Type
    {
        get => _editor.DimensionType;
        set => _editor.DimensionType = value;
    }

    public string Prompt => $"DIMENSION ({Dimension.TypeName(Type)}): " + (_points.Count switch
    {
        0 => Type switch
        {
            DimensionType.Radius => "click an arc, or the centre",
            DimensionType.Diameter => "click a circle or hole, or one side",
            DimensionType.Angle => "click the centre",
            DimensionType.Leader => "click where the arrow points",
            _ => "click a line, or the first point",
        },
        1 => Type switch
        {
            DimensionType.Radius => "click a point on the arc",
            DimensionType.Diameter => "click the other side",
            DimensionType.Angle => "click the first leg",
            DimensionType.Leader => "click the bend",
            _ => "click the second point",
        },
        _ => Type switch
        {
            DimensionType.Angle => "click the second leg (counter-clockwise)",
            DimensionType.Leader => "click the end",
            _ => "click where the dimension goes",
        },
    }) + ". Right-click changes the type.";

    public bool SnapToGrid => true;

    public IReadOnlyList<Wire> Preview => _points.Count == 1
        ? [new Wire { From = _points[0], To = _cursor, Width = 0, Layer = _editor.Layer }]
        : [];

    public Graphics? PreviewShapes => _points.Count == 2 ? Dimension.Drawn([Make(_points[0], _points[1], _cursor)], p => p, false) : null;

    public void Click(Point p, double pickRadius, int clickCount)
    {
        if (_points.Count == 0 && Measure(p, pickRadius))
        {
            _editor.Refresh();
            return;
        }
        _points.Add(p);
        if (_points.Count == 3)
        {
            var dimension = Make(_points[0], _points[1], _points[2]);
            _points.Clear();
            if (dimension.From.DistanceTo(dimension.To) > 1e-6 || dimension.Type == DimensionType.Leader)
            {
                dimension.Normalize();
                _editor.AddDimension(dimension);
                _editor.Say($"Dimension {dimension.Label()}".TrimEnd() + ".");
            }
        }
        _editor.Refresh();
    }

    // A click on an object: its two reference points at once, and the type that suits it.
    private bool Measure(Point p, double radius)
    {
        var found = _editor.MeasurableAt(p, radius);
        if (found is Wire line)
        {
            var nearEnd = Math.Min(line.From.DistanceTo(p), line.To.DistanceTo(p)) <= Math.Max(radius * 2, line.Width);
            if (line.Curve != 0)
            {
                var centre = ArcCentre(line);
                Type = DimensionType.Radius;
                _points.AddRange([centre, centre + Direction(p - centre) * centre.DistanceTo(line.From)]);
                return true;
            }
            // At an end a line is not measured: the end is the first point.
            if (nearEnd)
                return false;
            if (Type is not (DimensionType.Parallel or DimensionType.Horizontal or DimensionType.Vertical))
                Type = DimensionType.Parallel;
            _points.AddRange([line.From, line.To]);
            return true;
        }
        var (centreOf, r) = found switch
        {
            Circle c => (c.Center, c.Radius),
            Hole h => (h.Position, h.Drill / 2),
            _ => (default(Point), 0.0),
        };
        if (r <= 0)
            return false;
        var u = Direction(p - centreOf);
        if (u == default)
            u = new Point(1, 0);
        Type = DimensionType.Diameter;
        _points.AddRange([centreOf - u * r, centreOf + u * r]);
        return true;
    }

    private Dimension Make(Point a, Point b, Point at) => new()
    {
        From = a, To = b, At = at, Type = Type, Layer = _editor.Layer, TextSize = _editor.TextSize,
        Width = _editor.DimensionStyle.Width, ExtWidth = _editor.DimensionStyle.ExtWidth, ExtLength = _editor.DimensionStyle.ExtLength,
        ExtOffset = _editor.DimensionStyle.ExtOffset, Unit = _editor.DimensionStyle.Unit, Precision = _editor.DimensionStyle.Precision,
        ShowUnit = _editor.DimensionStyle.ShowUnit,
    };

    // The centre of an arc drawn as a wire with a curve (counter-clockwise when positive).
    internal static Point ArcCentre(Wire w)
    {
        var chord = w.From.DistanceTo(w.To);
        var mid = (w.From + w.To) * 0.5;
        var u = Direction(w.To - w.From);
        var half = w.Curve * Math.PI / 360;
        return mid + new Point(-u.Y, u.X) * (chord / 2 / Math.Tan(half));
    }

    private static Point Direction(Point v)
    {
        var length = Math.Sqrt(v.X * v.X + v.Y * v.Y);
        return length < 1e-12 ? default : new Point(v.X / length, v.Y / length);
    }

    public void Move(Point p) => _cursor = p;

    public void RightClick(Point p)
    {
        Type = Order[(Array.IndexOf(Order, Type) + 1) % Order.Length];
        _editor.Say(Prompt);
        _editor.Refresh();
    }

    public void Cancel()
    {
        if (_points.Count == 0)
            _editor.LeaveTool();
        _points.Clear();
        _editor.Refresh();
    }
}

/// <summary>DIMENSION in a schematic sheet, symbol or package: on the drawing layer (tDocu in a package rather than copper).</summary>
public sealed class SheetDimensionHost(Editor editor) : IDimensionHost
{
    public DimensionType DimensionType { get => editor.DimensionType; set => editor.DimensionType = value; }
    public Dimension DimensionStyle => editor.DimensionStyle;

    public int Layer => editor.ActiveLayer switch
    {
        Sheet.NetLayer or Sheet.BusLayer => Sheet.SymbolLayer,
        >= 1 and <= 16 => 51,
        var layer => layer,
    };

    public double TextSize => editor.Sheet.IsPackage ? 0.6 : 1.778;

    public object? MeasurableAt(Point p, double radius)
    {
        var sheet = editor.Sheet;
        if (sheet.Wires.Where(w => w.DistanceTo(p) <= radius + w.Width / 2).MinBy(w => w.DistanceTo(p)) is { } wire)
            return wire;
        return sheet.PlainShapeAt(p, radius) is Circle circle ? circle
            : sheet.Holes.FirstOrDefault(h => Math.Abs(h.Position.DistanceTo(p) - h.Drill / 2) <= radius);
    }

    public void AddDimension(Dimension dimension)
    {
        editor.Checkpoint();
        editor.Sheet.AddDimension(dimension);
        editor.NotifyChanged();
    }

    public void Say(string text) => editor.Message = text;
    public void Refresh() => editor.NotifyChanged();
    public void LeaveTool() => editor.SetTool(null);
}
