using FalconEDA.Core;

namespace FalconEDA.Commands;

public static partial class CommandExecutor
{
    /// <summary>The layer for plain drawing: the active layer, but Nets and Busses belong to NET and BUS, so Symbols then.</summary>
    // Shapes and texts go on the layer chosen in the toolbar, whichever it is (a circle on Nets stays a plain circle).
    private static int DrawingLayer(Editor editor) => editor.ActiveLayer;

    private static List<Point> Coordinates(Editor editor, Command command, string name) =>
        command.Arguments.Select(a => a is CoordinateArgument c ? ToMm(editor, c.Value) : throw Unexpected(name, a)).ToList();

    // CIRCLE (centre) (point on the circle), or with the mouse.
    private static string CircleCommand(Editor editor, Command command)
    {
        var layer = DrawingLayer(editor);
        Circle Make(Point center, Point edge) =>
            new() { Center = center, Radius = center.DistanceTo(edge), Width = Sheet.DefaultNetWidth, Layer = layer };
        void Commit(Point center, Point edge)
        {
            editor.Checkpoint();
            editor.Sheet.AddCircle(Make(center, edge));
            editor.NotifyChanged();
        }

        var points = Coordinates(editor, command, "CIRCLE");
        if (points.Count >= 2)
        {
            Commit(points[0], points[1]);
            return "";
        }
        return StartTool(editor, new TwoPointTool(editor, "CIRCLE: left-click the centre, then a point on the circle. Esc cancels.",
            (a, b) => new Graphics { Circles = { Make(a, b) } }, Commit));
    }

    // DIMENSION [type] [three points], or with the mouse (a click on a line, arc, circle or hole measures it).
    private static string DimensionCommand(Editor editor, Command command)
    {
        var points = new List<Point>();
        foreach (var argument in command.Arguments)
        {
            switch (argument)
            {
                case CoordinateArgument c:
                    points.Add(ToMm(editor, c.Value));
                    break;
                case WordArgument w when Enum.TryParse<DimensionType>(w.Value, ignoreCase: true, out var type):
                    editor.DimensionType = type;
                    break;
                default:
                    throw new CommandException("DIMENSION takes PARALLEL, HORIZONTAL, VERTICAL, RADIUS, DIAMETER, ANGLE or LEADER and points.");
            }
        }
        editor.DimensionStyle.Unit = editor.Grid.Unit switch { Unit.Mil => "mil", Unit.Inch => "inch", Unit.Mic => "mic", _ => "mm" };
        var tool = new DimensionTool(new SheetDimensionHost(editor));
        StartTool(editor, tool);
        foreach (var p in points)
            tool.Click(p, editor.Grid.Size * editor.Grid.Unit.ToMm() / 2, 1);
        return points.Count > 0 && points.Count % 3 == 0 ? "" : tool.Prompt;
    }

    // RECT (corner) (opposite corner), or with the mouse.
    private static string RectCommand(Editor editor, Command command)
    {
        var layer = DrawingLayer(editor);
        Rectangle Make(Point a, Point b) => new()
        {
            Min = new Point(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)),
            Max = new Point(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)),
            Layer = layer,
        };
        void Commit(Point a, Point b)
        {
            editor.Checkpoint();
            editor.Sheet.AddRectangle(Make(a, b));
            editor.NotifyChanged();
        }

        var points = Coordinates(editor, command, "RECT");
        if (points.Count >= 2)
        {
            Commit(points[0], points[1]);
            return "";
        }
        return StartTool(editor, new TwoPointTool(editor, "RECT: left-click one corner, then the opposite corner. Esc cancels.",
            (a, b) => new Graphics { Rectangles = { Make(a, b) } }, Commit));
    }

    // POLYGON (x y) (x y) (x y)..., or click the corners with the mouse and double-click to close it.
    private static string PolygonCommand(Editor editor, Command command)
    {
        var layer = DrawingLayer(editor);
        void Commit(IReadOnlyList<Point> corners)
        {
            editor.Checkpoint();
            editor.Sheet.AddPolygon(new Polygon { Vertices = corners.ToList(), Width = Sheet.DefaultNetWidth, Layer = layer });
            editor.NotifyChanged();
        }

        var points = Coordinates(editor, command, "POLYGON");
        if (points.Count >= 3)
        {
            Commit(points);
            return "";
        }
        return StartTool(editor, new PolygonTool(editor, layer, Commit));
    }

    // ARC: start, end, then a point the arc passes through. ARC (x y) (x y) (x y) does it in one go.
    private static string ArcCommand(Editor editor, Command command)
    {
        var layer = DrawingLayer(editor);
        void Commit(Wire arc)
        {
            editor.Checkpoint();
            editor.Sheet.AddWire([arc]);
            editor.NotifyChanged();
        }

        var points = Coordinates(editor, command, "ARC");
        if (points.Count >= 3)
        {
            Commit(ArcTool.Make(points[0], points[1], points[2], layer, editor.LineStyle));
            return "";
        }
        return StartTool(editor, new ArcTool(editor, layer, Commit));
    }

    // TEXT 'some text': the text follows the mouse and each click places a copy; without the text, the app asks for it.
    /// <summary>TEXT with the text already known (it may have several lines): the text follows the mouse to be placed.</summary>
    public static void PlaceText(Editor editor, string value) => TextCommand(editor, new Command("TEXT", [new TextArgument(value)]));

    private static string TextCommand(Editor editor, Command command)
    {
        var value = command.Arguments switch
        {
            [] => null,
            [TextArgument t] => t.Value,
            [WordArgument w] => w.Value,
            _ => string.Join(" ", command.Arguments.Select(ArgumentText)),
        };
        if (value is null)
        {
            editor.RequestText();
            return "";
        }

        var layer = DrawingLayer(editor);
        // In a symbol, >NAME and >VALUE go on their own layers, as Eagle expects them.
        // In a package, on tNames (25) and tValues (27).
        if (value.Equals(">NAME", StringComparison.OrdinalIgnoreCase) && editor.Sheet.IsLibraryElement)
            layer = editor.Sheet.IsPackage ? 25 : 95;
        else if (value.Equals(">VALUE", StringComparison.OrdinalIgnoreCase) && editor.Sheet.IsLibraryElement)
            layer = editor.Sheet.IsPackage ? 27 : 96;
        return StartTool(editor, new TextTool(editor, value, layer));
    }

    // SPLIT: click a wire where it should bend; the new corner follows the mouse until the next click.
    private static string SplitCommand(Editor editor, Command command) => StartTool(editor, new SplitTool(editor));

    // REPOSITION: puts the name, value and other texts of a part back where the symbol has them.
    private static string RepositionCommand(Editor editor, Command command)
    {
        List<Instance> instances;
        if (command.Arguments.Count > 0)
            instances = command.Arguments.Select(ArgumentText).SelectMany(n => PartSelection(editor, n).Instances).ToList();
        else if (editor.Selection.Instances.Count > 0)
            instances = editor.Selection.Instances.ToList();
        else
            return StartTool(editor, new ClickTool(editor, "REPOSITION: left-click a part to put its texts back in place. Esc ends.", false, (p, radius) =>
            {
                if (editor.Sheet.InstanceAt(p, radius) is { } instance)
                {
                    editor.Checkpoint();
                    editor.Sheet.Smash(instance, true);
                    editor.NotifyChanged();
                }
            }));

        editor.Checkpoint();
        foreach (var instance in instances)
            editor.Sheet.Smash(instance, true);
        editor.NotifyChanged();
        return $"Texts put back in place for {instances.Count} part(s)";
    }

    // ATTRIBUTE R1 NAME 'value' sets an attribute of the part, ATTRIBUTE R1 NAME DELETE removes it;
    // ATTRIBUTE R1, or ATTRIBUTE and a click on a part, opens the part's attributes.
    private static string AttributeCommand(Editor editor, Command command)
    {
        switch (command.Arguments)
        {
            case []:
                return StartTool(editor, new PartClickTool(editor, "ATTRIBUTE: left-click a part to see its attributes. Esc ends.",
                    instance => editor.RequestAttributeDialog(instance.Part)));
            case [var part]:
                editor.RequestAttributeDialog(FindPart(editor, ArgumentText(part)).Name);
                return "";
            case [var part, var name, var value]:
                var target = FindPart(editor, ArgumentText(part));
                var attribute = ArgumentText(name).ToUpperInvariant();
                var text = ArgumentText(value);
                var delete = value is WordArgument { Value: var w } && w.Equals("DELETE", StringComparison.OrdinalIgnoreCase);
                var attributes = new Dictionary<string, string>(target.Attributes, StringComparer.OrdinalIgnoreCase);
                if (delete)
                    attributes.Remove(attribute);
                else
                    attributes[attribute] = text;
                SetAttributes(editor, target.Name, attributes);
                return delete ? $"{target.Name}: {attribute} removed" : $"{target.Name}: {attribute} = {text}";
            default:
                throw new CommandException("ATTRIBUTE: use ATTRIBUTE R1, ATTRIBUTE R1 NAME 'value' or ATTRIBUTE R1 NAME DELETE.");
        }
    }

    /// <summary>Replaces the attributes of a part (from the attribute window or ATTRIBUTE), as one step to undo.</summary>
    public static void SetAttributes(Editor editor, string partName, IReadOnlyDictionary<string, string> attributes)
    {
        var part = FindPart(editor, partName);
        var changed = part;
        foreach (var name in part.Attributes.Keys.Where(k => !attributes.ContainsKey(k)).ToList())
            changed = changed.WithAttribute(name, null);
        foreach (var (name, value) in attributes)
        {
            if (!changed.Attributes.TryGetValue(name, out var old) || old != value)
                changed = changed.WithAttribute(name, value);
        }
        if (changed == part)
            return;
        Change(editor, changed);
    }

    // DESCRIPTION opens the descriptions of the schematic and of the current sheet;
    // DESCRIPTION 'text' sets the current sheet's description.
    private static string DescriptionCommand(Editor editor, Command command)
    {
        switch (command.Arguments)
        {
            case []:
                editor.RequestDescriptionDialog();
                return "";
            case [var text]:
                SetDescriptions(editor, null, ArgumentText(text));
                return $"Description of sheet {editor.SheetIndex + 1} set";
            default:
                throw new CommandException("DESCRIPTION: use DESCRIPTION, or DESCRIPTION 'text' for the current sheet.");
        }
    }

    /// <summary>Changes the schematic's and/or the current sheet's description (null leaves it), as one step to undo.</summary>
    public static void SetDescriptions(Editor editor, string? schematic, string? sheet)
    {
        var changeSchematic = schematic is not null && schematic != editor.Schematic.Description;
        var changeSheet = sheet is not null && sheet != editor.Sheet.Description;
        if (!changeSchematic && !changeSheet)
            return;
        editor.Checkpoint();
        if (changeSchematic)
        {
            editor.Schematic.Description = schematic!;
            editor.Schematic.PartsModified = true;
        }
        if (changeSheet)
        {
            editor.Sheet.Description = sheet!;
            editor.Sheet.Modified = true;
        }
        editor.NotifyChanged();
    }

    // BOM shows the bill of materials; BOM 'file.csv' writes it as CSV (next to the schematic when no folder is given).
    private static string BomCommand(Editor editor, Command command)
    {
        switch (command.Arguments)
        {
            case []:
                editor.RequestBom();
                return "";
            case [var file]:
                var path = ArgumentText(file);
                if (!Path.IsPathRooted(path) && editor.FilePath is { } schematicPath)
                    path = Path.Combine(Path.GetDirectoryName(schematicPath) ?? "", path);
                if (Path.GetExtension(path).Length == 0)
                    path += ".csv";
                var rows = Bom.Build(editor.Schematic);
                if (Path.GetExtension(path).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
                {
                    using var stream = File.Create(path);
                    BomExcel.Write(rows, stream, $"Bill of materials: {editor.Schematic.Name}");
                }
                else
                {
                    File.WriteAllText(path, Bom.ToCsv(rows), new System.Text.UTF8Encoding(true));
                }
                return $"BOM: {rows.Count} line(s), {rows.Sum(r => r.Quantity)} part(s) written to {path}";
            default:
                throw new CommandException("BOM: use BOM, or BOM 'file.csv' or BOM 'file.xlsx' (Excel) to write it.");
        }
    }

    // ERC: checks the connections of the whole schematic and lists what it finds.
    private static string ErcCommand(Editor editor, Command command)
    {
        var issues = Erc.Check(editor.Schematic);
        editor.ReportErc(issues);
        var open = issues.Where(i => !i.Approved).ToList();
        var errors = open.Count(i => i.Severity == ErcSeverity.Error);
        var approved = issues.Count - open.Count;
        var text = open.Count == 0 ? "ERC: no errors, no warnings" : $"ERC: {errors} error(s), {open.Count - errors} warning(s)";
        return approved > 0 ? $"{text}, {approved} approved" : text;
    }

    // PAINT: copies the style of one object to others, like the format painter of a word processor:
    // line width and style between lines, arcs, circles and polygons, text size between texts.
    private static string PaintCommand(Editor editor, Command command) => StartTool(editor, new PaintTool(editor));
}

/// <summary>Two clicks that make one shape (CIRCLE, RECT), shown at the mouse after the first click.</summary>
public sealed class TwoPointTool(Editor editor, string prompt, Func<Point, Point, Graphics> shape, Action<Point, Point> commit) : ITool
{
    private Point? _first;
    private Point _cursor;

    public string Prompt => prompt;
    public bool SnapToGrid => true;
    public IReadOnlyList<Wire> Preview => Array.Empty<Wire>();
    public Graphics? PreviewShapes => _first is { } first && !GeometryMath.SamePoint(first, _cursor) ? shape(first, _cursor) : null;

    public void Click(Point p, double pickRadius, int clickCount)
    {
        if (_first is not { } first)
        {
            _first = p;
        }
        else if (!GeometryMath.SamePoint(first, p))
        {
            commit(first, p);
            _first = null;
        }
        editor.NotifyChanged();
    }

    public void Move(Point p) => _cursor = p;

    public void Cancel()
    {
        if (_first is null)
            editor.SetTool(null);
        _first = null;
        editor.NotifyChanged();
    }
}

/// <summary>POLYGON: click the corners, double-click to close it.</summary>
public sealed class PolygonTool(Editor editor, int layer, Action<IReadOnlyList<Point>> commit) : ITool
{
    private readonly List<Point> _corners = new();
    private Point _cursor;

    public string Prompt => "POLYGON: left-click the corners, double-click to close it. Esc cancels.";
    public bool SnapToGrid => true;

    public IReadOnlyList<Wire> Preview
    {
        get
        {
            var points = _corners.Append(_cursor).ToList();
            if (_corners.Count == 0)
                return Array.Empty<Wire>();
            var wires = new List<Wire>();
            for (var i = 0; i < points.Count; i++)
            {
                if (i == points.Count - 1 && points.Count < 3)
                    break;
                wires.Add(new Wire { From = points[i], To = points[(i + 1) % points.Count], Width = Sheet.DefaultNetWidth, Layer = layer });
            }
            return wires;
        }
    }

    public void Click(Point p, double pickRadius, int clickCount)
    {
        if (clickCount >= 2)
        {
            if (_corners.Count >= 3)
                commit(_corners.ToList());
            _corners.Clear();
        }
        else if (_corners.Count == 0 || !GeometryMath.SamePoint(_corners[^1], p))
        {
            _corners.Add(p);
        }
        editor.NotifyChanged();
    }

    public void Move(Point p) => _cursor = p;

    public void Cancel()
    {
        if (_corners.Count == 0)
            editor.SetTool(null);
        _corners.Clear();
        editor.NotifyChanged();
    }
}

/// <summary>ARC: click the start, the end, then a point the arc passes through.</summary>
public sealed class ArcTool(Editor editor, int layer, Action<Wire> commit) : ITool
{
    private readonly List<Point> _points = new();
    private Point _cursor;

    public string Prompt => _points.Count switch
    {
        0 => "ARC: left-click where the arc starts. Esc cancels.",
        1 => "ARC: left-click where the arc ends.",
        _ => "ARC: move to bend the arc, left-click to place it.",
    };

    public bool SnapToGrid => true;

    public IReadOnlyList<Wire> Preview => _points.Count switch
    {
        0 => Array.Empty<Wire>(),
        1 => [new Wire { From = _points[0], To = _cursor, Width = Sheet.DefaultNetWidth, Layer = layer, Style = editor.LineStyle }],
        _ => [Make(_points[0], _points[1], _cursor, layer, editor.LineStyle)],
    };

    public static Wire Make(Point from, Point to, Point through, int layer, string style) => new()
    {
        From = from, To = to, Curve = GeometryMath.ArcCurve(from, to, through),
        Width = Sheet.DefaultNetWidth, Layer = layer, Style = style,
    };

    public void Click(Point p, double pickRadius, int clickCount)
    {
        if (_points.Count < 2)
        {
            if (_points.Count == 0 || !GeometryMath.SamePoint(_points[0], p))
                _points.Add(p);
        }
        else
        {
            var arc = Make(_points[0], _points[1], p, layer, editor.LineStyle);
            if (arc.Curve != 0)
            {
                commit(arc);
                _points.Clear();
            }
        }
        editor.NotifyChanged();
    }

    public void Move(Point p) => _cursor = p;

    public void Cancel()
    {
        if (_points.Count == 0)
            editor.SetTool(null);
        _points.Clear();
        editor.NotifyChanged();
    }
}

/// <summary>TEXT: the text follows the mouse; a click places it, the right button turns it a quarter.</summary>
/// <summary>The style TEXT gives new texts.</summary>
public sealed class TextStyle
{
    public double Size { get; set; } = 1.778;
    public int Ratio { get; set; } = 8;
    public string Font { get; set; } = "proportional";
    public Align Align { get; set; } = Align.BottomLeft;
    public int LineDistance { get; set; } = 50;
}

public sealed class TextTool(Editor editor, string value, int layer) : ITool
{
    private Point _cursor;
    private Rotation _rotation;

    public string Prompt => "TEXT: left-click to place the text, right-click to turn it. Esc ends.";
    public bool SnapToGrid => true;
    public IReadOnlyList<Wire> Preview => Array.Empty<Wire>();
    public Graphics? PreviewShapes => new() { Texts = { Make(_cursor) } };

    private Text Make(Point p)
    {
        var style = editor.TextStyle;
        return new() { Value = value, Position = p, Layer = layer, Rotation = _rotation, Size = style.Size, Ratio = style.Ratio,
            Font = style.Font, Align = style.Align, LineDistance = style.LineDistance };
    }

    public void Click(Point p, double pickRadius, int clickCount)
    {
        if (clickCount >= 2)
            return;
        editor.Checkpoint();
        editor.Sheet.AddText(Make(p));
        editor.NotifyChanged();
    }

    public void Move(Point p) => _cursor = p;

    public void RightClick(Point p)
    {
        _rotation = _rotation.Rotated90();
        editor.NotifyChanged();
    }

    public void Cancel() => editor.SetTool(null);
}

/// <summary>
/// SPLIT: a click on a wire picks the point where it bends; the new corner then follows the mouse, and both halves
/// run from their fixed ends to it in the wire bend style (right-click changes the style). The next click places it.
/// </summary>
public sealed class SplitTool(Editor editor) : ITool
{
    private Wire? _wire;
    private Point _cursor;

    public string Prompt => _wire is null
        ? "SPLIT: left-click a wire where it should bend. Esc ends."
        : "SPLIT: left-click where the corner goes, right-click flips the bend. Esc cancels.";
    public bool SnapToGrid => true;

    public IReadOnlyList<Wire> Preview => _wire is null ? Array.Empty<Wire>() : Pieces(_wire, _cursor);

    public void Click(Point p, double pickRadius, int clickCount)
    {
        if (_wire is null)
        {
            if (editor.Sheet.FindNearest(p, Math.Max(pickRadius, editor.Grid.SizeMm / 2)) is not { } wire
                || GeometryMath.SamePoint(wire.From, p) || GeometryMath.SamePoint(wire.To, p))
                return;
            (_wire, _cursor) = (wire, p);
            editor.NotifyChanged();
            return;
        }

        var pieces = Pieces(_wire, p);
        if (pieces.Count == 0)
            return;
        editor.Checkpoint();
        // The wire keeps the first piece (and its place in the file); the others follow it.
        var rest = pieces.Skip(1).ToList();
        var last = _wire;
        (_wire.From, _wire.To, _wire.Curve) = (pieces[0].From, pieces[0].To, pieces[0].Curve);
        foreach (var piece in rest)
        {
            var next = editor.Sheet.SplitWire(last, last.To);
            (next.From, next.To, next.Curve) = (piece.From, piece.To, piece.Curve);
            last = next;
        }
        editor.Sheet.Modified = true;
        editor.JoinWires();
        _wire = null;
        editor.NotifyChanged();
    }

    /// <summary>The wire as it will be: from its start to the corner, then from the corner to its end.</summary>
    private List<Wire> Pieces(Wire wire, Point corner) =>
        WireRouting.Route(wire.From, corner, editor.Bend, editor.MiterRadius, editor.Miter)
            .Concat(WireRouting.Route(corner, wire.To, editor.Bend, editor.MiterRadius, editor.Miter))
            .Where(piece => !GeometryMath.SamePoint(piece.From, piece.To))
            .Select(piece => new Wire { From = piece.From, To = piece.To, Curve = piece.Curve, Width = wire.Width, Layer = wire.Layer, Style = wire.Style })
            .ToList();

    public void Move(Point p) => _cursor = p;

    public void RightClick(Point p)
    {
        editor.Bend = WireRouting.Flip(editor.Bend);
        editor.NotifyChanged();
    }

    public void Cancel()
    {
        if (_wire is null)
        {
            editor.SetTool(null);
            return;
        }
        _wire = null;
        editor.NotifyChanged();
    }
}

/// <summary>PAINT: the first click picks the object whose style is copied, each next click gives it to another.</summary>
public sealed class PaintTool(Editor editor) : ITool
{
    private double? _width;
    private string? _lineStyle;
    private double? _textSize;

    public string Prompt => _width is null && _textSize is null
        ? "PAINT: left-click the object whose style to copy. Esc ends."
        : $"PAINT: left-click objects to give them this style ({Describe()}). Esc picks another.";

    public bool SnapToGrid => false;
    public IReadOnlyList<Wire> Preview => Array.Empty<Wire>();

    private string Describe() => _textSize is { } size ? $"text size {size:0.###} mm" : $"width {_width:0.####} mm, {_lineStyle}";

    public void Click(Point p, double pickRadius, int clickCount)
    {
        var sheet = editor.Sheet;
        object? target = sheet.TextAt(p, pickRadius) ?? sheet.PlainShapeAt(p, pickRadius) as object ?? sheet.FindNearest(p, pickRadius);
        if (target is null)
            return;

        if (_width is null && _textSize is null)
        {
            switch (target)
            {
                case Wire w: (_width, _lineStyle) = (w.Width, w.Style); break;
                case Circle c: (_width, _lineStyle) = (c.Width, "continuous"); break;
                case Polygon g: (_width, _lineStyle) = (g.Width, "continuous"); break;
                case Text t: _textSize = t.Size; break;
                case Label l: _textSize = l.Size; break;
                case PlacedAttribute a: _textSize = a.Size; break;
                default: return;
            }
            editor.NotifyChanged();
            return;
        }

        editor.Checkpoint();
        var changed = (target, _width, _textSize) switch
        {
            (Wire w, { } width, _) => Set(() => { w.Width = width; w.Style = _lineStyle ?? w.Style; }),
            (Circle c, { } width, _) => Set(() => c.Width = width),
            (Polygon g, { } width, _) => Set(() => g.Width = width),
            (Text t, _, { } size) => Set(() => t.Size = size),
            (Label l, _, { } size) => Set(() => l.Size = size),
            (PlacedAttribute a, _, { } size) => Set(() => a.Size = size),
            _ => false,
        };
        if (changed)
        {
            sheet.Modified = true;
            editor.NotifyChanged();
        }
        else
        {
            editor.RevertCheckpoint();
        }

        static bool Set(Action change)
        {
            change();
            return true;
        }
    }

    public void Move(Point p) { }

    public void Cancel()
    {
        if (_width is null && _textSize is null)
            editor.SetTool(null);
        _width = null;
        _textSize = null;
        _lineStyle = null;
        editor.NotifyChanged();
    }
}
