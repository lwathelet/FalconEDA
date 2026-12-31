using System.Globalization;
using FalconEDA.Core;

namespace FalconEDA.Commands;

/// <summary>
/// The board editor's other tools: CHANGE (width, layer, drill), SPLIT, RIPUP of a signal or of everything, SHOW,
/// INFO, NAME, VALUE, SMASH, and drawing: WIRE, CIRCLE, RECT, POLYGON, TEXT and HOLE.
/// </summary>
public sealed partial class BoardEditor
{
    /// <summary>Asks for a text (title, prompt, the text to start from) and passes on the answer.</summary>
    public event Action<string, string, string, Action<string>>? TextRequested;

    /// <summary>Asks to choose one of the items (title, prompt, items) and passes on the choice.</summary>
    public event Action<string, string, IReadOnlyList<string>, Action<string>>? ChoiceRequested;

    /// <summary>Points out copper on the board (SHOW): its outlines and the layer whose colour they take; null clears.</summary>
    public event Action<IReadOnlyList<IReadOnlyList<Point>>?, int>? HighlightRequested;

    /// <summary>A part renamed or given another value here (old name, new name, value): the schematic follows.</summary>
    public event Action<string, string, string>? PartEdited;

    /// <summary>INFO: an object's properties to show, the changeable ones with how to apply them.</summary>
    public event Action<ObjectInfo>? InfoRequested;

    /// <summary>What GROUP selected, or null: MOVE started in it carries all of it, DELETE takes its tracks and drawing.</summary>
    public BoardGroup? Group { get; private set; }

    public void StartGroup() => Use(new GroupTool(this));

    /// <summary>Selects what lies between two corners, and shows it.</summary>
    public void SetGroup(BoardGroup? group)
    {
        Group = group is { Count: > 0 } ? group : null;
        HighlightRequested?.Invoke(Group is null ? null : GroupOutlines(Group), Layer);
        if (Group is not null)
            Say($"Group: {Group.Elements.Count} parts, {Group.Wires.Count} tracks and lines, {Group.Vias.Count} vias, {Group.Polygons.Count + Group.Circles.Count + Group.Rectangles.Count + Group.Texts.Count + Group.Holes.Count + Group.Dimensions.Count} other. MOVE in it to carry it, DELETE to remove its tracks and drawing.");
    }

    /// <summary>Deletes the group's tracks, vias and drawing.</summary>
    public void DeleteGroup()
    {
        if (Group is not { } group)
            return;
        Edit(() => Board.DeleteGroup(group));
        SetGroup(null);
    }

    /// <summary>Whether a point lies within the group's extent (where MOVE and DELETE take the group).</summary>
    public bool InGroup(Point p)
    {
        if (Group is null)
            return false;
        var points = GroupOutlines(Group).SelectMany(o => o).ToList();
        return points.Count > 0 && p.X >= points.Min(q => q.X) && p.X <= points.Max(q => q.X) && p.Y >= points.Min(q => q.Y) && p.Y <= points.Max(q => q.Y);
    }

    private IReadOnlyList<IReadOnlyList<Point>> GroupOutlines(BoardGroup group)
    {
        var outlines = new List<IReadOnlyList<Point>>();
        void Add(Clipper2Lib.PathsD paths) => outlines.AddRange(paths.Select(p => (IReadOnlyList<Point>)p.Select(CopperGeometry.P).ToList()));
        var names = group.Elements.Select(e => e.Name).ToHashSet();
        foreach (var item in CopperGeometry.Items(Board, withPours: false).Where(i => i.Element is not null && names.Contains(i.Element)))
            Add(item.Shape);
        foreach (var wire in group.Wires)
            Add(CopperGeometry.Stroke(CopperGeometry.WirePoints(wire), Math.Max(wire.Width, 0.1)));
        foreach (var via in group.Vias)
            Add(CopperGeometry.Circle(via.Position, Board.Rules.ViaDiameter(via, 1) / 2));
        foreach (var polygon in group.Polygons)
            outlines.Add(polygon.Vertices);
        foreach (var circle in group.Circles)
            Add(CopperGeometry.Circle(circle.Center, circle.Radius + Math.Max(circle.Width, 0.1) / 2));
        foreach (var rectangle in group.Rectangles)
            outlines.Add(CopperGeometry.RectangleCorners(rectangle));
        foreach (var text in group.Texts)
            Add(CopperGeometry.Circle(text.Position, text.Size / 2));
        foreach (var hole in group.Holes)
            Add(CopperGeometry.Circle(hole.Position, hole.Drill / 2));
        return outlines;
    }

    /// <summary>Size of new texts in mm.</summary>
    public double TextSize { get; set; } = 1.27;

    /// <summary>The kind of dimension DIMENSION draws next (a right-click changes it).</summary>
    public DimensionType DimensionType { get; set; }

    /// <summary>How new dimensions are drawn: line widths, extension lines, unit and precision (CHANGE DLINE, DUNIT).</summary>
    public Dimension DimensionStyle { get; } = new() { From = default, To = default, At = default };

    /// <summary>DIMENSION; on copper it draws on the Measures layer (47), or tDocu (51) where there is none.</summary>
    public void StartDimension()
    {
        if (Copper(Layer))
            Layer = Board.Layers.Any(l => l.Number == 47) ? 47 : 51;
        DimensionStyle.Unit = GridSettings.Unit switch { Unit.Mil => "mil", Unit.Inch => "inch", Unit.Mic => "mic", _ => "mm" };
        Use(new DimensionTool(new BoardDimensionHost(this)));
    }

    private sealed class BoardDimensionHost(BoardEditor editor) : IDimensionHost
    {
        public DimensionType DimensionType { get => editor.DimensionType; set => editor.DimensionType = value; }
        public Dimension DimensionStyle => editor.DimensionStyle;
        public int Layer => editor.Layer;
        public double TextSize => editor.TextSize;

        public object? MeasurableAt(Point p, double radius) =>
            editor.Board.DrawingAt(p, radius) is { } drawing and (Wire or Circle or Hole) ? drawing
            : editor.Board.TrackAt(p, radius) is var (_, track) ? track : null;

        public void AddDimension(Dimension dimension) => editor.Edit(() => editor.Board.Plain.Dimensions.Add(dimension));
        public void Say(string text) => editor.Say(text);
        public void Refresh() => editor.Refresh();
        public void LeaveTool() => editor.Use(null);
    }

    private double Radius => Grid / 2;

    private static bool Copper(int layer) => layer is >= 1 and <= 16;

    public void StartChangeWidth() => Use(new BoardClickTool(this, $"CHANGE WIDTH: click tracks to make them {Mm(Width)} mm wide (the Width box).", p =>
        Board.TrackAt(p, Radius) is var (_, wire) ? () => wire.Width = Width : NothingNow("No track there.")));

    public void StartChangeLayer() => Use(new BoardClickTool(this, $"CHANGE LAYER: click tracks to put them on layer {Layer} (the Layer box).", p =>
    {
        if (!Copper(Layer))
            return NothingNow("Choose a copper layer (1 to 16) in the Layer box.");
        return Board.TrackAt(p, Radius) is var (_, wire) ? () => wire.Layer = Layer : NothingNow("No track there.");
    }));

    public void StartChangeDrill() => Use(new BoardClickTool(this, $"CHANGE DRILL: click vias to give them a {Mm(Drill)} mm drill (the Drill box).", p =>
        Board.ViaAt(p, Radius) is var (_, via) ? () => via.Drill = Drill : NothingNow("No via there.")));

    public void StartSplit() => Use(new BoardSplitTool(this));

    public void StartRipupSignal()
    {
        RipupMode = RipupMode.Signal;
        StartRipup();
    }

    /// <summary>RIPUP of everything: all tracks and vias of all signals.</summary>
    public void RipupAll() => Edit(Board.RipupAll);

    /// <summary>RIPUP @ ;: every copper polygon back to its outline (RATSNEST pours them again).</summary>
    public string RipupAllPolygons()
    {
        var count = 0;
        Edit(() => count = Board.Unpour(Board.Signals));
        return count == 0 ? "No polygon is poured." : $"{count} polygon(s) back to their outline (RATSNEST pours them again).";
    }

    /// <summary>
    /// RIPUP with names, as Eagle takes it: RIPUP GND VCC (those signals), RIPUP ! GND VCC (all but those),
    /// RIPUP ; (all), and with @ first the same for the signals' polygons (back to their outline). Names may hold * and ?.
    /// </summary>
    public string RipupNamed(IReadOnlyList<string> args)
    {
        var words = args.SelectMany(a => a.Length > 1 && a[0] is '!' or '@' ? new[] { a[..1], a[1..] } : [a]).ToList();
        var polygons = words.Remove("@");
        var except = words.Remove("!");
        var names = words.Where(w => w.Length > 0).ToList();
        bool Matches(Signal s) => names.Any(n => System.Text.RegularExpressions.Regex.IsMatch(s.Name,
            "^" + System.Text.RegularExpressions.Regex.Escape(n).Replace("\\*", ".*").Replace("\\?", ".") + "$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        var unknown = except ? [] : names.Where(n => !n.Contains('*') && !n.Contains('?') && !Board.Signals.Any(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase))).ToList();
        if (unknown.Count > 0)
            throw new CommandException($"There is no signal {string.Join(", ", unknown)}.");
        var signals = Board.Signals.Where(s => names.Count == 0 || Matches(s) != except).ToList();
        if (polygons)
        {
            var count = 0;
            Edit(() => count = Board.Unpour(signals));
            return count == 0 ? "No poured polygon there." : $"{count} polygon(s) back to their outline (RATSNEST pours them again).";
        }
        var tracks = signals.Sum(s => s.Wires.Count(w => w.Layer is >= 1 and <= 16) + s.Vias.Count);
        Edit(() =>
        {
            foreach (var signal in signals)
                Board.RipupSignal(signal);
        });
        return names.Count == 0 && !except
            ? $"All tracks and vias ripped up ({tracks}; UNDO brings them back)."
            : $"{signals.Count} signal(s) ripped up ({tracks} tracks and vias).";
    }

    public void StartShow() => Use(new BoardClickTool(this, "SHOW: click a track, via, pad or part to see all of it.", Show));

    public void StartInfo() => Use(new BoardClickTool(this, "INFO: click an object to see and change its properties.", Info));

    public void StartName() => Use(new BoardClickTool(this, "NAME: click a part to rename it (the schematic follows).", p =>
    {
        if (PartOrSay(p) is not { } element)
            return null;
        TextRequested?.Invoke("Name", $"New name for {element.Name}:", element.Name, name => Rename(element, name.Trim()));
        return null;
    }));

    public void StartValue() => Use(new BoardClickTool(this, "VALUE: click a part to change its value (the schematic follows).", p =>
    {
        if (PartOrSay(p) is not { } element)
            return null;
        TextRequested?.Invoke("Value", $"Value of {element.Name}:", element.Value, value => SetValue(element, value.Trim()));
        return null;
    }));

    public void StartSmash() => Use(new BoardClickTool(this, "SMASH: click a part to make its name and value texts of their own (again to put them back).", p =>
        ElementOrSay(p) is { } element ? () => Board.Smash(element, !element.Smashed) : null));

    public void StartWire() => Use(new DrawLineTool(this));
    public void StartCircle() => Use(new CircleTool(this));
    public void StartRect() => Use(new RectTool(this));
    public void StartPolygon() => Use(new BoardPolygonTool(this));
    public void StartHole() => Use(new BoardClickTool(this, $"HOLE: click to place a {Mm(Drill)} mm hole (the Drill box).", p =>
        () => Board.Holes.Add(new Hole { Position = p, Drill = Drill }), snap: true));

    public void StartText()
    {
        TextRequested?.Invoke("Text", $"Text to place on layer {Layer}:", "", text =>
        {
            if (text.Length > 0)
                Use(new PlaceTextTool(this, text));
        });
    }

    private Action? NothingNow(string why)
    {
        Say(why);
        return null;
    }

    internal static string Mm(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>The signal of the copper at <paramref name="p"/>: a track, via or pad.</summary>
    public Signal? SignalAt(Point p) =>
        Board.ViaAt(p, Radius) is var (viaSignal, _) ? viaSignal
        : Board.TrackAt(p, Radius) is var (trackSignal, _) ? trackSignal
        : Board.PadAt(p, Radius)?.Signal;

    /// <summary>Renames a part on the board; the schematic is told so it follows.</summary>
    public void Rename(Element element, string name)
    {
        if (name.Length == 0 || name == element.Name)
            return;
        if (Board.Elements.ContainsKey(name))
        {
            Say($"There is already a part called {name}.");
            return;
        }
        var old = element.Name;
        Edit(() => Board.RenameElement(element, name));
        Say($"{old} renamed {name}.");
        PartEdited?.Invoke(old, name, element.Value);
    }

    /// <summary>Gives a part another value on the board; the schematic is told so it follows.</summary>
    public void SetValue(Element element, string value)
    {
        if (value == element.Value)
            return;
        Edit(() => element.Value = value);
        Say($"{element.Name} = {value}.");
        PartEdited?.Invoke(element.Name, element.Name, value);
    }

    // SHOW: all of a signal's copper on every layer, or a part's extent.
    private Action? Show(Point p)
    {
        if (SignalAt(p) is { } signal)
        {
            var items = CopperGeometry.Items(Board).Where(i => i.Signal == signal).ToList();
            HighlightRequested?.Invoke(items.SelectMany(i => i.Shape).Select(path => (IReadOnlyList<Point>)path.Select(CopperGeometry.P).ToList()).ToList(),
                items.FirstOrDefault()?.Layer ?? 1);
            Say($"{signal.Name}: {signal.Contacts.Count} pads ({string.Join(", ", signal.Contacts.Take(8).Select(c => $"{c.Element}.{c.Pad}"))}{(signal.Contacts.Count > 8 ? ", ..." : "")}), {signal.Wires.Count} tracks, {signal.Vias.Count} vias.");
            return null;
        }
        if (Board.ElementAt(p) is { } element && Board.PackageOf(element) is { } package)
        {
            var shapes = CopperGeometry.Items(Board).Where(i => i.Element == element.Name).SelectMany(i => i.Shape)
                .Select(path => (IReadOnlyList<Point>)path.Select(CopperGeometry.P).ToList()).ToList();
            HighlightRequested?.Invoke(shapes, element.IsBottom ? 16 : 1);
            Say($"{element.Name}  {element.Value}  ({package.Name}, {(element.IsBottom ? "bottom" : "top")}, {element.Rotation}) at ({Mm(element.Position.X)} {Mm(element.Position.Y)})");
            return null;
        }
        HighlightRequested?.Invoke(null, 0);
        Say("");
        return null;
    }

    // INFO: the properties of what was clicked; changes go through Edit so they can be undone.
    private Action? Info(Point p)
    {
        ObjectInfo? info = null;
        if (Board.ViaAt(p, Radius) is var (viaSignal, via))
        {
            info = new ObjectInfo($"Via of {viaSignal.Name}",
            [
                new("Signal", viaSignal.Name),
                new("X", Mm(via.Position.X), Apply: v => via.Position = new Point(Number(v, via.Position.X), via.Position.Y)),
                new("Y", Mm(via.Position.Y), Apply: v => via.Position = new Point(via.Position.X, Number(v, via.Position.Y))),
                new("Drill", Mm(via.Drill), Apply: v => via.Drill = Number(v, via.Drill)),
                new("Diameter (0: rules)", Mm(via.Diameter), Apply: v => via.Diameter = Number(v, via.Diameter)),
                new("Layers", $"{via.From}-{via.To}"),
            ]);
        }
        else if (Board.TrackAt(p, Radius) is var (signal, wire))
        {
            var layers = Board.Layers.Where(l => Copper(l.Number)).Select(l => $"{l.Number} {l.Name}").ToList();
            info = new ObjectInfo($"Track of {signal.Name}",
            [
                new("Signal", signal.Name),
                new("Width", Mm(wire.Width), Apply: v => wire.Width = Number(v, wire.Width)),
                new("Layer", layers.FirstOrDefault(l => l.StartsWith($"{wire.Layer} ")) ?? wire.Layer.ToString(CultureInfo.InvariantCulture), layers,
                    v => wire.Layer = int.TryParse(v.Split(' ')[0], out var n) && Copper(n) ? n : wire.Layer),
                new("From", $"{Mm(wire.From.X)} {Mm(wire.From.Y)}"),
                new("To", $"{Mm(wire.To.X)} {Mm(wire.To.Y)}"),
                new("Length", Mm(wire.From.DistanceTo(wire.To))),
            ]);
        }
        else if (Board.AttributeAt(p, Radius) is var (owner, attribute))
        {
            info = new ObjectInfo($"{attribute.Name} of {owner.Name}",
            [
                new("Size", Mm(attribute.Size), Apply: v => attribute.Size = Number(v, attribute.Size)),
                new("Ratio", attribute.Ratio.ToString(CultureInfo.InvariantCulture), Apply: v => attribute.Ratio = int.TryParse(v, out var r) ? r : attribute.Ratio),
                new("Font", attribute.Font, ["vector", "proportional", "fixed"], v => attribute.Font = v),
            ]);
        }
        else if (Board.DrawingAt(p, Radius) is { } drawing)
            info = DrawingInfo(drawing);
        else if (Board.ElementAt(p) is { } element)
        {
            info = new ObjectInfo($"Part {element.Name}",
            [
                new("Name", element.Name, Apply: v => Rename(element, v.Trim())),
                new("Value", element.Value, Apply: v => SetValue(element, v.Trim())),
                new("Package", element.Package),
                new("X", Mm(element.Position.X), Apply: v => Board.Move(element, new Point(Number(v, element.Position.X) - element.Position.X, 0))),
                new("Y", Mm(element.Position.Y), Apply: v => Board.Move(element, new Point(0, Number(v, element.Position.Y) - element.Position.Y))),
                new("Rotation", element.Rotation.ToString()),
                new("Side", element.IsBottom ? "bottom" : "top"),
                new("Locked", element.Locked ? "yes" : "no", ["yes", "no"], v => element.Locked = v == "yes"),
            ]);
        }
        if (info is null)
            return NothingNow("Nothing there.");
        InfoRequested?.Invoke(info);
        return null;
    }

    private ObjectInfo DrawingInfo(object drawing) => drawing switch
    {
        Text t => new ObjectInfo("Text",
        [
            new("Text", t.Value, Apply: v => t.Value = v),
            new("Size", Mm(t.Size), Apply: v => t.Size = Number(v, t.Size)),
            new("Ratio", t.Ratio.ToString(CultureInfo.InvariantCulture), Apply: v => t.Ratio = int.TryParse(v, out var r) ? r : t.Ratio),
            new("Font", t.Font, ["vector", "proportional", "fixed"], v => t.Font = v),
            new("Layer", t.Layer.ToString(CultureInfo.InvariantCulture), Apply: v => t.Layer = int.TryParse(v, out var l) ? l : t.Layer),
        ]),
        Hole h => new ObjectInfo("Hole", [new("Drill", Mm(h.Drill), Apply: v => h.Drill = Number(v, h.Drill))]),
        Wire w => new ObjectInfo("Line",
        [
            new("Width", Mm(w.Width), Apply: v => w.Width = Number(v, w.Width)),
            new("Layer", w.Layer.ToString(CultureInfo.InvariantCulture), Apply: v => w.Layer = int.TryParse(v, out var l) ? l : w.Layer),
        ]),
        Circle c => new ObjectInfo("Circle",
        [
            new("Radius", Mm(c.Radius)),
            new("Width (0: filled)", Mm(c.Width), Apply: v => c.Width = Number(v, c.Width)),
            new("Layer", c.Layer.ToString(CultureInfo.InvariantCulture), Apply: v => c.Layer = int.TryParse(v, out var l) ? l : c.Layer),
        ]),
        Polygon poly when Board.SignalOf(poly) is { } signal => new ObjectInfo($"Polygon of {signal.Name}",
        [
            new("Signal", signal.Name),
            new("Width", Mm(poly.Width), Apply: v => poly.Width = Number(v, poly.Width)),
            new("Isolate", Mm(poly.Isolate), Apply: v => poly.Isolate = Number(v, poly.Isolate)),
            new("Rank", poly.Rank.ToString(CultureInfo.InvariantCulture), Apply: v => poly.Rank = int.TryParse(v, out var r) ? r : poly.Rank),
            new("Thermals", poly.Thermals ? "yes" : "no", ["yes", "no"], v => poly.Thermals = v == "yes"),
            new("Orphans", poly.Orphans ? "yes" : "no", ["yes", "no"], v => poly.Orphans = v == "yes"),
        ]),
        Polygon poly => new ObjectInfo("Polygon", [new("Width", Mm(poly.Width), Apply: v => poly.Width = Number(v, poly.Width)), new("Layer", poly.Layer.ToString(CultureInfo.InvariantCulture))]),
        Rectangle r => new ObjectInfo("Rectangle", [new("Layer", r.Layer.ToString(CultureInfo.InvariantCulture), Apply: v => r.Layer = int.TryParse(v, out var l) ? l : r.Layer)]),
        Dimension d => new ObjectInfo("Dimension",
        [
            new("Measured", d.Label()),
            new("Type", Dimension.TypeName(d.Type), ["parallel", "horizontal", "vertical", "radius", "diameter", "angle", "leader"], v =>
            {
                d.Type = Dimension.ParseType(v);
                d.Normalize();
            }),
            new("Unit", d.Unit, ["mm", "mil", "inch", "mic"], v => d.Unit = v),
            new("Precision", d.Precision.ToString(CultureInfo.InvariantCulture), Apply: v => d.Precision = int.TryParse(v, out var n) ? Math.Clamp(n, 0, 6) : d.Precision),
            new("Show unit", d.ShowUnit ? "yes" : "no", ["yes", "no"], v => d.ShowUnit = v == "yes"),
            new("Text size", Mm(d.TextSize), Apply: v => d.TextSize = Number(v, d.TextSize)),
            new("Width", Mm(d.Width), Apply: v => d.Width = Number(v, d.Width)),
            new("Extension width (0: as the line)", Mm(d.ExtWidth), Apply: v => d.ExtWidth = Number(v, d.ExtWidth)),
            new("Extension past the line", Mm(d.ExtLength), Apply: v => d.ExtLength = Number(v, d.ExtLength)),
            new("Gap at the points", Mm(d.ExtOffset), Apply: v => d.ExtOffset = Number(v, d.ExtOffset)),
            new("Layer", d.Layer.ToString(CultureInfo.InvariantCulture), Apply: v => d.Layer = int.TryParse(v, out var l) ? l : d.Layer),
        ]),
        _ => new ObjectInfo("Object", []),
    };

    private static double Number(string text, double fallback) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    /// <summary>INFO's changes: the fields whose value changed, applied as one change that UNDO takes back.</summary>
    public void ApplyInfo(IReadOnlyList<(InfoField Field, string Value)> changes)
    {
        var changed = changes.Where(c => c.Field.Apply is not null && c.Value != c.Field.Value).ToList();
        if (changed.Count == 0)
            return;
        // Name and value go through their own edits (and tell the schematic); the rest is one change.
        var own = changed.Where(c => c.Field.Name is "Name" or "Value").ToList();
        var rest = changed.Except(own).ToList();
        if (rest.Count > 0)
        {
            Edit(() =>
            {
                foreach (var (field, value) in rest)
                    field.Apply!(value);
            });
        }
        foreach (var (field, value) in own)
            field.Apply!(value);
    }

    /// <summary>A new copper polygon needs a signal: asks which (the signals, the likeliest first), then adds it.</summary>
    internal void AddPolygon(Polygon polygon)
    {
        if (!Copper(polygon.Layer))
        {
            Edit(() => Board.Plain.Polygons.Add(polygon));
            return;
        }
        // Named in the command (POLYGON 'GND' (...)): that signal, made if it is new.
        if (_pendingPolygonSignal is { Length: > 0 } named)
        {
            Edit(() =>
            {
                var owner = Board.Signals.FirstOrDefault(s => s.Name.Equals(named, StringComparison.OrdinalIgnoreCase));
                if (owner is null)
                    Board.Signals.Add(owner = new Signal { Name = named });
                owner.Polygons.Add(polygon);
            });
            return;
        }
        var names = Board.Signals.Select(s => s.Name).OrderBy(n => n is "GND" ? 0 : 1).ThenBy(n => n, NaturalOrder.Instance).ToList();
        ChoiceRequested?.Invoke("Polygon", "Signal of the copper polygon:", names, name =>
        {
            if (Board.Signals.FirstOrDefault(s => s.Name == name) is not { } signal)
                return;
            Edit(() => signal.Polygons.Add(polygon));
            Say($"Polygon of {name} on layer {polygon.Layer}: pour it to see the copper.");
        });
    }
}

/// <summary>GROUP: click one corner, then the opposite corner; what lies between is selected.</summary>
public sealed class GroupTool : ITool
{
    private readonly BoardEditor _editor;
    private Point? _first;
    private Point _cursor;

    public GroupTool(BoardEditor editor) => _editor = editor;

    public string Prompt => "GROUP: click one corner, then the opposite one; what lies between is selected.";
    public bool SnapToGrid => false;

    public IReadOnlyList<Wire> Preview
    {
        get
        {
            if (_first is not { } a)
                return [];
            var corners = new[] { a, new Point(_cursor.X, a.Y), _cursor, new Point(a.X, _cursor.Y) };
            return Enumerable.Range(0, 4).Select(i => new Wire { From = corners[i], To = corners[(i + 1) % 4], Width = 0, Layer = 23, Style = "shortdash" }).ToList();
        }
    }

    public void Click(Point p, double pickRadius, int clickCount)
    {
        if (_first is not { } a)
        {
            _first = p;
            return;
        }
        _editor.SetGroup(_editor.Board.GroupIn(a, p));
        _first = null;
        _editor.Use(null);
    }

    public void Move(Point p) => _cursor = p;

    public void Cancel()
    {
        if (_first is null)
        {
            _editor.SetGroup(null);
            _editor.Use(null);
        }
        _first = null;
        _editor.Refresh();
    }
}

/// <summary>SPLIT: click a track to cut it in two there; the new corner follows the mouse until the next click.</summary>
public sealed class BoardSplitTool : ITool
{
    private readonly BoardEditor _editor;
    private (Wire First, Wire Second)? _corner;
    private BoardSnapshot? _before;

    public BoardSplitTool(BoardEditor editor) => _editor = editor;

    public string Prompt => "SPLIT: click a track to put a corner in it, move the corner, click to put it down.";
    public bool SnapToGrid => false;
    public IReadOnlyList<Wire> Preview => [];

    public void Click(Point p, double pickRadius, int clickCount)
    {
        if (_corner is not null)
        {
            _editor.Commit(_before!, optimize: true);
            _corner = null;
            return;
        }
        if (_editor.Board.TrackAt(p, Math.Max(pickRadius, _editor.Grid / 2)) is not var (signal, wire))
            return;
        _before = _editor.Board.Capture();
        var at = _editor.Snap(p);
        var second = _editor.Board.Split(signal, wire, at);
        _corner = (wire, second);
        _editor.Refresh();
    }

    public void Move(Point p)
    {
        if (_corner is not var (first, second))
            return;
        var at = _editor.Snap(p);
        first.To = at;
        second.From = at;
        _editor.Refresh();
    }

    public void Cancel()
    {
        if (_corner is null)
        {
            _editor.Use(null);
            return;
        }
        _editor.Board.Restore(_before!);
        _corner = null;
        _editor.Refresh();
    }
}

/// <summary>WIRE: lines drawn click by click on the chosen layer (the board's outline on Dimension, silkscreen...).</summary>
public sealed class DrawLineTool : ITool
{
    private readonly BoardEditor _editor;
    private Point? _last;
    private Point _cursor;

    public DrawLineTool(BoardEditor editor) => _editor = editor;

    public string Prompt => $"WIRE: click to start, click to bend, double-click to end (layer {_editor.Layer}, width {BoardEditor.Mm(_editor.Width)} mm).";
    public bool SnapToGrid => true;
    public IReadOnlyList<Wire> Preview => _last is { } last ? Pieces(last, _cursor).ToList() : [];

    public void Click(Point p, double pickRadius, int clickCount)
    {
        if (clickCount >= 2)
        {
            _last = null;
            _editor.Refresh();
            return;
        }
        if (_last is { } last)
        {
            var pieces = Pieces(last, p).ToList();
            if (pieces.Count > 0)
                _editor.Edit(() => _editor.Board.Plain.Wires.AddRange(pieces));
        }
        _last = p;
    }

    public void Move(Point p) => _cursor = p;

    public void Cancel()
    {
        if (_last is null)
            _editor.Use(null);
        _last = null;
        _editor.Refresh();
    }

    private IEnumerable<Wire> Pieces(Point from, Point to) =>
        WireRouting.Route(from, to, _editor.Bend).Select(piece => new Wire
        {
            From = piece.From, To = piece.To, Curve = piece.Curve, Width = _editor.Width, Layer = _editor.Layer,
        });
}

/// <summary>CIRCLE: click the centre, then a point of the circle.</summary>
public sealed class CircleTool : ITool
{
    private readonly BoardEditor _editor;
    private Point? _centre;
    private Point _cursor;

    public CircleTool(BoardEditor editor) => _editor = editor;

    public string Prompt => "CIRCLE: click the centre, then a point on the circle.";
    public bool SnapToGrid => true;

    public IReadOnlyList<Wire> Preview => _centre is { } c
        ? Enumerable.Range(0, 72).Select(i => new Wire
        {
            From = c + Point.Direction(i * 5) * c.DistanceTo(_cursor), To = c + Point.Direction(i * 5 + 5) * c.DistanceTo(_cursor),
            Width = _editor.Width, Layer = _editor.Layer,
        }).ToList()
        : [];

    public void Click(Point p, double pickRadius, int clickCount)
    {
        if (_centre is not { } c)
        {
            _centre = p;
            return;
        }
        var radius = c.DistanceTo(p);
        if (radius > 0)
            _editor.Edit(() => _editor.Board.Plain.Circles.Add(new Circle { Center = c, Radius = radius, Width = _editor.Width, Layer = _editor.Layer }));
        _centre = null;
    }

    public void Move(Point p) => _cursor = p;

    public void Cancel()
    {
        if (_centre is null)
            _editor.Use(null);
        _centre = null;
        _editor.Refresh();
    }
}

/// <summary>RECT: click two corners of a filled rectangle.</summary>
public sealed class RectTool : ITool
{
    private readonly BoardEditor _editor;
    private Point? _first;
    private Point _cursor;

    public RectTool(BoardEditor editor) => _editor = editor;

    public string Prompt => "RECT: click one corner, then the opposite corner.";
    public bool SnapToGrid => true;

    public IReadOnlyList<Wire> Preview
    {
        get
        {
            if (_first is not { } a)
                return [];
            var corners = new[] { a, new Point(_cursor.X, a.Y), _cursor, new Point(a.X, _cursor.Y) };
            return Enumerable.Range(0, 4).Select(i => new Wire { From = corners[i], To = corners[(i + 1) % 4], Width = 0, Layer = _editor.Layer }).ToList();
        }
    }

    public void Click(Point p, double pickRadius, int clickCount)
    {
        if (_first is not { } a)
        {
            _first = p;
            return;
        }
        if (Math.Abs(p.X - a.X) > 1e-6 && Math.Abs(p.Y - a.Y) > 1e-6)
        {
            _editor.Edit(() => _editor.Board.Plain.Rectangles.Add(new Rectangle
            {
                Min = new Point(Math.Min(a.X, p.X), Math.Min(a.Y, p.Y)), Max = new Point(Math.Max(a.X, p.X), Math.Max(a.Y, p.Y)), Layer = _editor.Layer,
            }));
        }
        _first = null;
    }

    public void Move(Point p) => _cursor = p;

    public void Cancel()
    {
        if (_first is null)
            _editor.Use(null);
        _first = null;
        _editor.Refresh();
    }
}

/// <summary>
/// POLYGON: click the corners, double-click to close it. On a copper layer it belongs to a signal (asked for) and
/// is poured with the others; on other layers it is a filled shape.
/// </summary>
public sealed class BoardPolygonTool : ITool
{
    private readonly BoardEditor _editor;
    private readonly List<Point> _points = new();
    private Point _cursor;

    public BoardPolygonTool(BoardEditor editor) => _editor = editor;

    public string Prompt => $"POLYGON: click the corners, double-click to close (layer {_editor.Layer}, width {BoardEditor.Mm(_editor.Width)} mm).";
    public bool SnapToGrid => true;

    public IReadOnlyList<Wire> Preview
    {
        get
        {
            if (_points.Count == 0)
                return [];
            var all = _points.Append(_cursor).ToList();
            return Enumerable.Range(0, all.Count - 1).Select(i => new Wire { From = all[i], To = all[i + 1], Width = _editor.Width, Layer = _editor.Layer, Style = "shortdash" })
                .Append(new Wire { From = _cursor, To = _points[0], Width = 0, Layer = _editor.Layer, Style = "shortdash" }).ToList();
        }
    }

    public void Click(Point p, double pickRadius, int clickCount)
    {
        if (clickCount >= 2 || _points.Count >= 3 && p.DistanceTo(_points[0]) < 1e-6)
        {
            if (_points.Count >= 3)
                _editor.AddPolygon(new Polygon { Vertices = _points.ToList(), Width = _editor.Width, Layer = _editor.Layer });
            _points.Clear();
            _editor.Refresh();
            return;
        }
        if (_points.Count == 0 || p.DistanceTo(_points[^1]) > 1e-6)
            _points.Add(p);
    }

    public void Move(Point p) => _cursor = p;

    public void Cancel()
    {
        if (_points.Count == 0)
            _editor.Use(null);
        _points.Clear();
        _editor.Refresh();
    }
}

/// <summary>TEXT: the text follows the mouse; right-click turns it a quarter, click places it.</summary>
public sealed class PlaceTextTool : ITool
{
    private readonly BoardEditor _editor;
    private readonly string _text;
    private Point _cursor;
    private double _angle;

    public PlaceTextTool(BoardEditor editor, string text)
    {
        _editor = editor;
        _text = text;
    }

    public string Prompt => $"TEXT: click to place \"{_text}\" on layer {_editor.Layer}; right-click turns it.";
    public bool SnapToGrid => true;

    // Its extent as a frame, while it is being placed.
    public IReadOnlyList<Wire> Preview
    {
        get
        {
            var size = _editor.TextSize;
            var width = size * 0.8 * _text.Length;
            var t = new Transform(_cursor, new Rotation(_angle));
            var corners = new[] { new Point(0, 0), new Point(width, 0), new Point(width, size), new Point(0, size) }.Select(t.Apply).ToArray();
            return Enumerable.Range(0, 4).Select(i => new Wire { From = corners[i], To = corners[(i + 1) % 4], Width = 0, Layer = _editor.Layer }).ToList();
        }
    }

    public void Click(Point p, double pickRadius, int clickCount)
    {
        var text = new Text { Value = _text, Position = p, Size = _editor.TextSize, Layer = _editor.Layer, Rotation = new Rotation(_angle), Font = "vector", Ratio = 8 };
        _editor.Edit(() => _editor.Board.Plain.Texts.Add(text));
    }

    public void Move(Point p) => _cursor = p;

    public void RightClick(Point p)
    {
        _angle = GeometryMath.NormalizeAngle(_angle + 90);
        _editor.Refresh();
    }

    public void Cancel() => _editor.Use(null);
}
