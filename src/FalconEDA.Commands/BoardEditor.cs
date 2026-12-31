using FalconEDA.Core;

namespace FalconEDA.Commands;

/// <summary>
/// Editing a board: the tools (MOVE, ROTATE, MIRROR, ROUTE, VIA, DELETE, RIPUP), the routing layer, width and
/// via drill, and undo. Every change goes through <see cref="Edit"/>, which keeps the state before it for UNDO.
/// </summary>
public sealed partial class BoardEditor
{
    private readonly Stack<BoardSnapshot> _undo = new();
    private readonly Stack<BoardSnapshot> _redo = new();

    public BoardEditor(Board board, double grid)
    {
        Board = board;
        Grid = grid > 0 ? grid : 1.27;
    }

    public BoardEditor(Board board, GridSettings grid)
    {
        Board = board;
        GridSettings = grid;
    }

    public Board Board { get; }

    /// <summary>The grid: size and unit, whether and how it is shown, the alternative grid.</summary>
    public GridSettings GridSettings { get; } = new() { Unit = Unit.Mm };

    /// <summary>The grid step in mm (the alternative one while Alt is held).</summary>
    public double Grid
    {
        get => GridSettings.SizeMm;
        set => GridSettings.Size = value / GridSettings.Unit.ToMm();
    }

    /// <summary>The board file's folder: SCRIPT and RUN look there first.</summary>
    public string? DesignFolder { get; set; }

    /// <summary>Where SCRIPT looks for scripts after the board's own folder.</summary>
    public IReadOnlyList<string> ScriptFolders { get; set; } = [];

    /// <summary>Where RUN looks for ULPs after the board's own folder.</summary>
    public IReadOnlyList<string> UlpFolders { get; set; } = [];

    /// <summary>Runs a ULP (RUN); set by the app.</summary>
    public UlpRun? RunUlp { get; set; }

    /// <summary>GRID typed alone: the window to set the grid in is wanted.</summary>
    public event Action? GridRequested;

    /// <summary>The user's settings: snap length, auto route width, optimizing.</summary>
    public EditorOptions Options { get; set; } = new();

    /// <summary>The copper layer ROUTE draws on (1 top, 16 bottom, 2-15 inner).</summary>
    public int Layer { get; set; } = 1;

    /// <summary>Track width in mm; a signal whose net class asks for more gets that.</summary>
    public double Width { get; set; } = 0.254;

    /// <summary>Drill of new vias in mm (the diameter is left to the design rules, as Eagle does).</summary>
    public double Drill { get; set; } = 0.6;

    public WireBend Bend { get; set; } = WireBend.StraightThen45;

    /// <summary>How ROUTE treats other signals' copper: go straight through it (Ignore) or find a way round (Walkaround).</summary>
    public RouteMode RouteMode { get; set; } = RouteMode.Ignore;

    /// <summary>When a route joins two points already joined, the old tracks between them are taken out.</summary>
    public bool LoopRemoval { get; set; } = true;

    /// <summary>Shape of new vias.</summary>
    public PadShape ViaShape { get; set; } = PadShape.Round;

    /// <summary>Copper diameter of new vias in mm; 0 lets the design rules decide (auto).</summary>
    public double ViaDiameter { get; set; }

    /// <summary>Radius of the rounded corners ROUTE makes, in mm; 0 for sharp corners.</summary>
    public double CornerRadius { get; set; }

    /// <summary>A via as ROUTE and VIA make it now: drill, diameter and shape as set.</summary>
    public Via NewVia(Point at) => new() { Position = at, Drill = Drill, Diameter = ViaDiameter, Shape = ViaShape };

    public ITool? Tool { get; private set; }
    public bool IsModified { get; set; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Raised after any change of the board (the ratsnest and drawing must follow).</summary>
    public event Action? Changed;

    /// <summary>A message for the status bar (what a click did, or why it did nothing).</summary>
    public event Action<string>? Message;

    public Point Snap(Point p) => new(Math.Round(p.X / Grid) * Grid, Math.Round(p.Y / Grid) * Grid);

    /// <summary>Makes a change that UNDO can take back.</summary>
    public void Edit(Action change) => Commit(Board.Capture(), change);

    /// <param name="optimize">After MOVE and SPLIT: tracks and lines the change left in one line are joined, if set so.</param>
    internal void Commit(BoardSnapshot before, Action? change = null, bool optimize = false)
    {
        change?.Invoke();
        if (optimize)
            JoinWires(before);
        _undo.Push(before);
        _redo.Clear();
        IsModified = true;
        Changed?.Invoke();
    }

    internal void Refresh() => Changed?.Invoke();
    internal void Say(string text) => Message?.Invoke(text);

    /// <summary>
    /// After the schematic changed the board (parts added, removed or renamed): earlier states no longer fit, so
    /// the board's UNDO starts afresh. Undoing in the schematic brings the board back by the same way.
    /// </summary>
    public void ChangedFromSchematic()
    {
        _undo.Clear();
        _redo.Clear();
        IsModified = true;
        Changed?.Invoke();
    }

    public void Undo()
    {
        // Nothing to take back: what the tool is in the middle of is still put back.
        if (_undo.Count == 0)
        {
            KeepingTool(null);
            return;
        }
        KeepingTool(() =>
        {
            _redo.Push(Board.Capture());
            Board.Restore(_undo.Pop());
        });
    }

    public void Redo()
    {
        if (_redo.Count == 0)
            return;
        KeepingTool(() =>
        {
            _undo.Push(Board.Capture());
            Board.Restore(_redo.Pop());
        });
    }

    // UNDO and REDO leave the tool chosen (RIPUP, ROUTE...) for the next click: what it was in the middle of
    // (a part carried, a track half laid) is abandoned first, as Esc does, but the tool stays.
    private void KeepingTool(Action? step)
    {
        var tool = Tool;
        tool?.Cancel();
        step?.Invoke();
        if (Group is not null)
            SetGroup(null);
        IsModified = true;
        if (tool is not null && Tool != tool)
            Tool = tool;
        Changed?.Invoke();
    }

    public void Use(ITool? tool)
    {
        Tool = tool;
        if (tool is not null)
            Say(tool.Prompt);
        Changed?.Invoke();
    }

    public void StartMove() => Use(new BoardMoveTool(this));
    public void StartRotate() => Use(new BoardClickTool(this, "ROTATE: click a part to turn it a quarter.", p => ElementOrSay(p) is { } e ? () => Board.Rotate(e) : null));
    public void StartMirror() => Use(new BoardClickTool(this, "MIRROR: click a part to put it on the other side.", p => ElementOrSay(p) is { } e ? () => Board.Flip(e) : null));
    public void StartRoute() => Use(new RouteTool(this));
    public void StartVia() => Use(new BoardClickTool(this, "VIA: click on a track to place a via there.", PlaceVia, snap: true));
    public void StartDelete() => Use(new BoardClickTool(this, "DELETE: click a track or a via.", Delete));
    public void StartRipup() => Use(new BoardRipupTool(this));

    /// <summary>What a RIPUP click takes up (right-click while RIPUP runs goes to the next).</summary>
    public RipupMode RipupMode
    {
        get => _ripupMode;
        set
        {
            _ripupMode = value;
            Refresh();
        }
    }

    private RipupMode _ripupMode = RipupMode.Default;

    /// <summary>Optimizing: the tracks and lines an edit changed are joined where two of them lie in one line.</summary>
    private void JoinWires(BoardSnapshot before)
    {
        if (!Options.Optimize)
            return;
        foreach (var signal in Board.Signals)
        {
            var points = WireJoin.ChangedEnds(signal.Wires, before.Signals.FirstOrDefault(s => s.Signal == signal)?.Wires ?? []);
            if (points.Count > 0)
                WireJoin.Join(signal.Wires, points, Occupied(signal));
        }
        var plain = WireJoin.ChangedEnds(Board.Plain.Wires, before.Wires);
        if (plain.Count > 0)
            WireJoin.Join(Board.Plain.Wires, plain);
    }

    /// <summary>Where tracks of <paramref name="signal"/> are not joined: at its vias and at pads.</summary>
    internal Func<Point, int, bool> Occupied(Signal signal) =>
        (p, _) => signal.Vias.Any(v => v.Position.DistanceTo(p) < 1e-4) || Board.PadAt(p, 0) is not null;

    /// <summary>
    /// Auto route width and drill: a route of <paramref name="signal"/> starts with the width and via drill of its
    /// net class, or the design rules' minimum where that is larger.
    /// </summary>
    internal void SizeFor(Signal signal)
    {
        var netClass = Board.NetClasses.FirstOrDefault(c => c.Number == signal.Class);
        Width = Math.Max(netClass?.Width ?? 0, Board.Rules.Mm("msWidth"));
        Drill = Math.Max(netClass?.Drill ?? 0, Board.Rules.Mm("msDrill"));
        SizesChanged?.Invoke();
    }

    /// <summary>The width or drill was set by ROUTE (auto route width and drill), for the boxes to show it.</summary>
    public event Action? SizesChanged;

    /// <summary>The width a track of <paramref name="signal"/> gets: the set width, or its net class's if larger.</summary>
    public double WidthFor(Signal signal) =>
        Math.Max(Width, Board.NetClasses.FirstOrDefault(c => c.Number == signal.Class)?.Width ?? 0);

    // A part to change in place (NAME, VALUE): a locked one too.
    private Element? PartOrSay(Point p)
    {
        var element = Board.ElementAt(p);
        if (element is null)
            Say("No part there.");
        return element;
    }

    /// <summary>LOCK: a click locks a part (it then stays where it is for MOVE, ROTATE and MIRROR), a click on a locked one unlocks it.</summary>
    public void StartLock() => Use(new BoardClickTool(this, "LOCK: click a part to lock it where it is (again to unlock it).", p =>
    {
        if (PartOrSay(p) is not { } element)
            return null;
        var locked = !element.Locked;
        return () =>
        {
            element.Locked = locked;
            Say($"{element.Name} {(locked ? "locked" : "unlocked")}.");
        };
    }));

    // A part to move, turn or mirror: not a locked one.
    private Element? ElementOrSay(Point p)
    {
        var element = Board.ElementAt(p);
        if (element is null)
            Say("No part there.");
        else if (element.Locked)
        {
            Say($"{element.Name} is locked.");
            return null;
        }
        return element;
    }

    private Action? PlaceVia(Point p)
    {
        var radius = Grid / 2;
        if (Board.TrackAt(p, radius) is not var (signal, _))
        {
            Say("A via goes on a track (its signal is the track's).");
            return null;
        }
        return () => signal.Vias.Add(NewVia(p));
    }

    private Action? Delete(Point p)
    {
        var radius = Grid / 2;
        if (Group is { } group && InGroup(p))
        {
            SetGroup(null);
            return () => Board.DeleteGroup(group);
        }
        if (Board.ViaAt(p, radius) is var (viaSignal, via))
            return () => viaSignal.Vias.Remove(via);
        if (Board.TrackAt(p, radius) is var (signal, wire))
            return () => signal.Wires.Remove(wire);
        // What is drawn on the board: lines, circles, rectangles, polygons (copper ones too), texts, holes.
        switch (Board.DrawingAt(p, radius))
        {
            case Wire line:
                return () => Board.Plain.Wires.Remove(line);
            case Circle circle:
                return () => Board.Plain.Circles.Remove(circle);
            case Rectangle rectangle:
                return () => Board.Plain.Rectangles.Remove(rectangle);
            case Text text:
                return () => Board.Plain.Texts.Remove(text);
            case Hole hole:
                return () => Board.Holes.Remove(hole);
            case Dimension dimension:
                return () => Board.Plain.Dimensions.Remove(dimension);
            case Polygon polygon:
                return () =>
                {
                    if (Board.SignalOf(polygon) is { } owner)
                        owner.Polygons.Remove(polygon);
                    else
                        Board.Plain.Polygons.Remove(polygon);
                    Board.Poured.Remove(polygon);
                };
        }
        Say(Board.ElementAt(p) is { } e ? $"{e.Name}: parts are deleted in the schematic." : "Nothing to delete there.");
        return null;
    }

}

/// <summary>RIPUP's modes, as in Eagle 9.</summary>
public enum RipupMode
{
    /// <summary>The track or via clicked; a polygon clicked goes back to its outline.</summary>
    Default,

    /// <summary>All tracks and vias of the signal clicked.</summary>
    Signal,

    /// <summary>The run of tracks and vias through what was clicked, up to the pads.</summary>
    Connected,

    /// <summary>As Connected, on the clicked track's layer only (vias stay).</summary>
    ConnectedLayer,

    /// <summary>Two parts clicked: the tracks between them.</summary>
    Between,
}

/// <summary>
/// RIPUP: takes tracks and vias back to airwires, how much depending on the mode (right-click goes to the next):
/// the track or via clicked, its signal, its run up to the pads (on one layer or all), or what joins two parts.
/// </summary>
public sealed class BoardRipupTool(BoardEditor editor) : ITool
{
    private Element? _first;

    public string Prompt => editor.RipupMode switch
    {
        RipupMode.Signal => "RIPUP signal: click a track, via or pad; all of its signal's tracks and vias become airwires. Right-click: next mode.",
        RipupMode.Connected => "RIPUP connected: click a track or via; its run up to the pads becomes airwires. Right-click: next mode.",
        RipupMode.ConnectedLayer => "RIPUP connected on its layer: click a track; its run on that layer up to the pads becomes airwires (vias stay). Right-click: next mode.",
        RipupMode.Between => _first is null
            ? "RIPUP between parts: click the first part. Right-click: next mode."
            : $"RIPUP between parts: {_first.Name}; click the second part.",
        _ => "RIPUP: click a track or via to take it up, or a polygon's edge to show its outline only. Right-click: next mode.",
    };

    public bool SnapToGrid => false;
    public IReadOnlyList<Wire> Preview => [];

    public void Click(Point p, double pickRadius, int clickCount)
    {
        var board = editor.Board;
        var radius = Math.Max(pickRadius, editor.Grid / 2);
        switch (editor.RipupMode)
        {
            case RipupMode.Between:
            {
                if (board.ElementAt(p) is not { } element)
                {
                    editor.Say("No part there.");
                    return;
                }
                if (_first is null || _first == element)
                {
                    _first = element;
                    editor.Say(Prompt);
                    editor.Refresh();
                    return;
                }
                var first = _first;
                _first = null;
                var count = 0;
                editor.Edit(() => count = board.RipupBetween(first, element));
                editor.Say(count == 0 ? $"No track joins {first.Name} and {element.Name}." : $"{count} tracks and vias between {first.Name} and {element.Name} taken up.");
                return;
            }
            case RipupMode.Signal:
                if (editor.SignalAt(p) is { } whole)
                    editor.Edit(() => board.RipupSignal(whole));
                else
                    editor.Say("No signal there.");
                return;
        }
        if (board.ViaAt(p, radius) is var (viaSignal, via))
        {
            editor.Edit(editor.RipupMode == RipupMode.Default ? () => viaSignal.Vias.Remove(via) : () => board.Ripup(viaSignal, via));
            return;
        }
        if (board.TrackAt(p, radius) is var (signal, wire))
        {
            editor.Edit(editor.RipupMode switch
            {
                RipupMode.Default => () => signal.Wires.Remove(wire),
                RipupMode.ConnectedLayer => () => board.RipupOnLayer(signal, wire),
                _ => () => board.Ripup(signal, wire),
            });
            return;
        }
        if (editor.RipupMode == RipupMode.Default && board.DrawingAt(p, radius) is Polygon polygon && board.Poured.ContainsKey(polygon))
        {
            editor.Edit(() => board.Poured.Remove(polygon));
            editor.Say("Polygon back to its outline (RATSNEST pours it again).");
            return;
        }
        editor.Say("No track there.");
    }

    public void RightClick(Point p)
    {
        _first = null;
        editor.RipupMode = (RipupMode)(((int)editor.RipupMode + 1) % 5);
        editor.Say(Prompt);
    }

    public void Move(Point p) { }

    public void Cancel()
    {
        if (_first is not null)
        {
            _first = null;
            editor.Refresh();
            return;
        }
        editor.Use(null);
    }
}

/// <summary>A tool that does one change per click (ROTATE, MIRROR, VIA, DELETE, RIPUP).</summary>
public sealed class BoardClickTool : ITool
{
    private readonly BoardEditor _editor;
    private readonly Func<Point, Action?> _at;

    public BoardClickTool(BoardEditor editor, string prompt, Func<Point, Action?> at, bool snap = false)
    {
        _editor = editor;
        _at = at;
        Prompt = prompt;
        SnapToGrid = snap;
    }

    public string Prompt { get; }
    public bool SnapToGrid { get; }
    public IReadOnlyList<Wire> Preview => [];

    public void Click(Point p, double pickRadius, int clickCount)
    {
        if (_at(p) is { } change)
            _editor.Edit(change);
    }

    public void Move(Point p) { }
    public void Cancel() => _editor.Use(null);
}

/// <summary>
/// MOVE: click a part to carry it (its tracks follow) and right-click to turn it; click a track near its end to
/// drag that corner, or along its middle to slide the segment (the tracks joined to it stretch); click a via to
/// carry it with its tracks. Click again to put it down; Esc puts it back.
/// </summary>
public sealed class BoardMoveTool : ITool
{
    private readonly BoardEditor _editor;
    private Element? _carried;
    // What a track or via move drags along: each wire end (From or To) and vias, moved by the same step.
    private readonly List<(Wire Wire, bool From)> _ends = new();
    private Via? _via;
    // Anything else carried (a smashed text, drawing on the board): how it moves by a step.
    private Action<Point>? _shift;
    private string? _what;
    private BoardSnapshot? _before;
    private Point _last;
    // Where the mouse pointer should go once a pick is made: onto what was grabbed, as in Eagle.
    private Point? _jump;
    // A track segment being dragged, and where it was grabbed.
    private SegmentDrag? _drag;
    private Point _grab;

    public BoardMoveTool(BoardEditor editor) => _editor = editor;

    public string Prompt => "MOVE: click a part, a track (near its end for a corner, in its middle for the segment) or a via; click to put it down. Right-click turns a part; Esc puts it back.";

    // Picking uses the exact mouse position (a thin track can lie between grid points); what is carried snaps.
    public bool SnapToGrid => false;
    public IReadOnlyList<Wire> Preview => [];
    private bool Carrying => _what is not null;

    public IReadOnlyList<Wire> Carried
    {
        get
        {
            if (!Carrying)
                return [];
            var wires = _drag?.Wires.ToList() ?? _ends.Select(e => e.Wire).Distinct().ToList();
            if (_via is not null)
                wires.Add(new Wire { From = _via.Position, To = _via.Position, Width = _via.ShownDiameter, Layer = BoardView.ViasLayer });
            return wires;
        }
    }

    public Point? TakePointerJump()
    {
        var jump = _jump;
        _jump = null;
        return jump;
    }

    public void Click(Point p, double pickRadius, int clickCount)
    {
        if (!Carrying)
        {
            Pick(p, pickRadius);
            return;
        }
        _editor.Commit(_before!, optimize: true);
        _editor.Say(_carried is { } part
            ? $"{part.Name} at ({part.Position.X:0.###} {part.Position.Y:0.###}){(part.IsBottom ? ", bottom" : "")}."
            : $"{_what} moved.");
        Drop();
    }

    private void Pick(Point p, double pickRadius)
    {
        var board = _editor.Board;
        _before = board.Capture();

        // In the group: all of it moves.
        if (_editor.Group is { } group && _editor.InGroup(p))
        {
            _shift = d => board.MoveGroup(group, d);
            _what = $"Group ({group.Count} objects)";
            _last = _editor.Snap(p);
            Begin();
            return;
        }

        // A via, then a track, then a part: the copper on top is what the click meant.
        if (board.ViaAt(p, pickRadius) is var (viaSignal, via))
        {
            _via = via;
            _ends.AddRange(EndsAt(viaSignal, via.Position, layer: 0));
            _what = $"Via of {viaSignal.Name}";
            Start(via.Position);
            return;
        }
        if (board.TrackAt(p, pickRadius) is var (signal, wire))
        {
            var length = wire.From.DistanceTo(wire.To);
            var corner = Math.Min(Math.Max(pickRadius * 2, wire.Width), length / 4);
            if (wire.From.DistanceTo(p) <= corner || wire.To.DistanceTo(p) <= corner)
            {
                var end = wire.From.DistanceTo(p) <= wire.To.DistanceTo(p) ? wire.From : wire.To;
                _ends.AddRange(EndsAt(signal, end, wire.Layer));
                _what = $"Corner of {signal.Name}";
                Start(end);
            }
            else
            {
                _what = $"Track of {signal.Name}";
                if (wire.Curve == 0 && length > 1e-6)
                    // The segment slides across; its ends slide along the tracks they join, as in Eagle.
                    _drag = new SegmentDrag(board, signal, wire, _editor.Grid);
                else
                {
                    // An arc moves whole; the tracks meeting its ends stretch with them.
                    _ends.Add((wire, true));
                    _ends.Add((wire, false));
                    _ends.AddRange(EndsAt(signal, wire.From, wire.Layer).Concat(EndsAt(signal, wire.To, wire.Layer)).Where(e => e.Wire != wire));
                }
                // The pointer snaps onto the track (the grid point nearest its centre line); the segment keeps its
                // offset to the grid and moves by whole grid steps.
                Grab(Nearest(wire, p));
                _grab = _last;
                Begin();
            }
            return;
        }
        if (board.AttributeAt(p, pickRadius) is var (owner, attribute))
        {
            _shift = d => attribute.Position = attribute.Position!.Value + d;
            _what = $"{attribute.Name} of {owner.Name}";
            Start(attribute.Position!.Value);
            return;
        }
        if (board.DrawingAt(p, pickRadius) is { } drawing && PickDrawing(drawing, p, pickRadius))
            return;
        if (board.ElementAt(p) is { } element)
        {
            if (element.Locked)
            {
                _editor.Say($"{element.Name} is locked.");
                _before = null;
                return;
            }
            _carried = element;
            _what = element.Name;
            // The part's origin snaps to the grid as it is carried, as in Eagle.
            board.Move(element, _editor.Snap(element.Position) - element.Position);
            // The pointer goes to the part's origin, so it is carried by it.
            Grab(element.Position);
            Begin();
            return;
        }
        _before = null;
    }

    // Drawing on the board: a line moves as a track does (a corner, or the segment with its neighbours); the
    // other things move whole.
    private bool PickDrawing(object drawing, Point p, double pickRadius)
    {
        var plain = _editor.Board.Plain;
        switch (drawing)
        {
            case Wire line:
                var length = line.From.DistanceTo(line.To);
                var corner = Math.Min(Math.Max(pickRadius * 2, line.Width), length / 4);
                var lines = plain.Wires.Where(w => w.Layer == line.Layer).ToList();
                IEnumerable<(Wire, bool)> At(Point at) => lines.SelectMany(w => new[] { (w, true), (w, false) }).Where(x => (x.Item2 ? x.w.From : x.w.To).DistanceTo(at) < 1e-4);
                _what = "Line";
                if (line.From.DistanceTo(p) <= corner || line.To.DistanceTo(p) <= corner)
                {
                    var end = line.From.DistanceTo(p) <= line.To.DistanceTo(p) ? line.From : line.To;
                    _ends.AddRange(At(end));
                    Start(end);
                }
                else
                {
                    _ends.Add((line, true));
                    _ends.Add((line, false));
                    _ends.AddRange(At(line.From).Concat(At(line.To)).Where(e => e.Item1 != line));
                    Grab(Nearest(line, p));
                    Begin();
                }
                return true;
            case Text text:
                _shift = d => text.Position += d;
                _what = $"Text {text.Value}";
                Start(text.Position);
                return true;
            case Hole hole:
                _shift = d => hole.Position += d;
                _what = "Hole";
                Start(hole.Position);
                return true;
            case Circle circle:
                _shift = d => circle.Center += d;
                _what = "Circle";
                Start(circle.Center);
                return true;
            case Dimension dimension:
            {
                // At one of its three points that point moves (as in Eagle); elsewhere all of it.
                var grab = Math.Max(pickRadius * 2, dimension.TextSize / 2);
                var near = dimension.Points.Select((q, i) => (Point: q, Index: i)).MinBy(x => x.Point.DistanceTo(p));
                _what = "Dimension";
                if (near.Point.DistanceTo(p) <= grab)
                {
                    _shift = near.Index switch
                    {
                        0 => d => dimension.From += d,
                        1 => d => dimension.To += d,
                        _ => d => dimension.At += d,
                    };
                    Start(near.Point);
                }
                else
                {
                    _shift = dimension.Move;
                    _last = _editor.Snap(p);
                    Begin();
                }
                return true;
            }
            case Rectangle rectangle:
                _shift = d =>
                {
                    rectangle.Min += d;
                    rectangle.Max += d;
                };
                _what = "Rectangle";
                _last = _editor.Snap(p);
                Begin();
                return true;
            case Polygon polygon:
                _shift = d => polygon.Vertices = polygon.Vertices.Select(v => v + d).ToList();
                _what = "Polygon";
                _last = _editor.Snap(p);
                Begin();
                return true;
        }
        return false;
    }

    // A corner or via: it jumps onto the grid at once and then follows the mouse.
    private void Start(Point at)
    {
        var snapped = _editor.Snap(at);
        Shift(snapped - at);
        Grab(snapped);
        Begin();
    }

    // What is carried is held at this point (snapped to the grid), and the pointer is sent there.
    private void Grab(Point at)
    {
        _last = _editor.Snap(at);
        _jump = _last;
    }

    // The point of a straight segment nearest p.
    private static Point Nearest(Wire w, Point p)
    {
        var (dx, dy) = (w.To.X - w.From.X, w.To.Y - w.From.Y);
        var length = dx * dx + dy * dy;
        var t = length < 1e-12 ? 0 : Math.Clamp(((p.X - w.From.X) * dx + (p.Y - w.From.Y) * dy) / length, 0, 1);
        return new Point(w.From.X + t * dx, w.From.Y + t * dy);
    }

    private void Begin()
    {
        _editor.Say($"Moving {_what}.");
        _editor.Refresh();
    }

    // The ends of the signal's tracks on this layer (0: any) that are at this point.
    private static IEnumerable<(Wire Wire, bool From)> EndsAt(Signal signal, Point at, int layer)
    {
        foreach (var w in signal.Wires.Where(w => layer == 0 || w.Layer == layer))
        {
            if (w.From.DistanceTo(at) < 1e-4)
                yield return (w, true);
            if (w.To.DistanceTo(at) < 1e-4)
                yield return (w, false);
        }
    }

    private void Shift(Point delta)
    {
        foreach (var (wire, from) in _ends.Distinct())
        {
            if (from)
                wire.From += delta;
            else
                wire.To += delta;
        }
        if (_via is not null)
            _via.Position += delta;
        _shift?.Invoke(delta);
    }

    public void Move(Point p)
    {
        if (!Carrying)
            return;
        var raw = p;
        p = _editor.Snap(p);
        if (_drag is not null)
        {
            // The mouse itself (not only its grid point) can bring the segment onto a track in line with it.
            if (_drag.To(p - _grab, raw - _grab))
                _editor.Refresh();
            _last = p;
            return;
        }
        if (p.DistanceTo(_last) < 1e-9)
            return;
        if (_carried is not null)
            _editor.Board.Move(_carried, p - _last);
        else
            Shift(p - _last);
        _last = p;
        _editor.Refresh();
    }

    public void RightClick(Point p)
    {
        if (_carried is null)
            return;
        _editor.Board.Rotate(_carried);
        _editor.Refresh();
    }

    public void Cancel()
    {
        if (!Carrying)
        {
            _editor.Use(null);
            return;
        }
        _editor.Board.Restore(_before!);
        Drop();
        _editor.Refresh();
    }

    private void Drop()
    {
        _carried = null;
        _drag = null;
        _via = null;
        _shift = null;
        _ends.Clear();
        _what = null;
        _before = null;
    }
}

/// <summary>How ROUTE treats the copper of other signals in its way.</summary>
public enum RouteMode
{
    /// <summary>Straight on, as bent; the DRC tells what comes too close.</summary>
    Ignore,

    /// <summary>A way round the obstacles is found, keeping the clearances.</summary>
    Walkaround,

    /// <summary>Other signals' tracks in the way are pushed aside; pads, vias and holes are walked round.</summary>
    Push,

    /// <summary>Other signals' tracks and vias in the way are pushed aside (vias with their tracks); pads and holes are walked round.</summary>
    PushVias,
}

/// <summary>
/// ROUTE: starts on a pad, via or track end of a signal; each click lays the tracks to there on the routing layer,
/// bent as set (with rounded corners if a radius is set), round the obstacles in walk-around mode, or pushing other
/// signals' tracks aside in push mode. A right-click
/// places a via at the last point and goes on on the other side. It ends by itself on copper of the same signal
/// (taking out the old tracks that made a loop, if loop removal is on), or with a double-click.
/// </summary>

/// <summary>
/// A straight track segment dragged across, as Eagle does it: only how far it moves across itself counts. Each end
/// slides along the one track it joins, so that track keeps its angle and its far end; an end on a via, a pad, a
/// branch or a track in line with it stays, and a 45° piece is laid from there to the segment's new place.
/// </summary>
public sealed class SegmentDrag
{
    private readonly Signal _signal;
    private readonly Wire _wire;
    private readonly Point _from, _to;
    private readonly Point _along, _across;
    // Per end (From, then To): the track it slides along and which end of that track moves, or null for a 45° piece.
    private readonly (Wire Wire, bool From, Point Far)?[] _slides = new (Wire, bool, Point)?[2];
    private readonly List<Wire> _pieces = new();
    // Joined tracks the slide shrank to nothing: out of the signal while they are.
    private readonly List<Wire> _gone = new();
    // How far across the signal's other tracks in line with the segment are: it snaps onto them within half a grid.
    private readonly List<(double Across, Wire Wire)> _lines;
    // The track it has snapped onto, if any: highlighted with it.
    private double? _caught;
    private readonly double _catch;
    private double? _at;

    public SegmentDrag(Board board, Signal signal, Wire wire, double grid)
    {
        _signal = signal;
        _catch = grid / 2 + 1e-9;
        _wire = wire;
        _from = wire.From;
        _to = wire.To;
        var length = _from.DistanceTo(_to);
        _along = new Point((_to.X - _from.X) / length, (_to.Y - _from.Y) / length);
        _across = new Point(-_along.Y, _along.X);
        _lines = signal.Wires
            .Where(w => w != wire && w.Layer == wire.Layer && w.Curve == 0 && w.From.DistanceTo(w.To) > 1e-6)
            .Where(w => Math.Abs((w.To.X - w.From.X) * _along.Y - (w.To.Y - w.From.Y) * _along.X) < 1e-6 * w.From.DistanceTo(w.To))
            .Select(w => (Across: Across(w.From - _from), Wire: w))
            .Where(x => Math.Abs(x.Across) > 1e-9)
            .ToList();
        var pads = board.PadPositions().Where(x => x.Layer == 0 || x.Layer == wire.Layer).Select(x => x.At).ToList();
        for (var i = 0; i < 2; i++)
        {
            var at = i == 0 ? _from : _to;
            var joined = signal.Wires.Where(w => w != wire && w.Layer == wire.Layer && (w.From.DistanceTo(at) < 1e-4 || w.To.DistanceTo(at) < 1e-4)).ToList();
            var held = signal.Vias.Any(v => v.Position.DistanceTo(at) < 1e-4) || pads.Any(x => x.DistanceTo(at) < 1e-4);
            if (held || joined.Count != 1 || joined[0].Curve != 0)
                continue;
            var other = joined[0];
            var movesFrom = other.From.DistanceTo(at) < 1e-4;
            var far = movesFrom ? other.To : other.From;
            var d = at - far;
            var cross = (d.X * _along.Y - d.Y * _along.X) / Math.Max(Math.Sqrt(d.X * d.X + d.Y * d.Y), 1e-12);
            if (Math.Abs(cross) > 1e-6)
                _slides[i] = (other, movesFrom, far);
        }
    }

    private double Across(Point d) => d.X * _across.X + d.Y * _across.Y;

    /// <summary>The segment, the 45° pieces laid for it, the tracks its ends slide along, and the tracks in line
    /// with it that it has snapped onto.</summary>
    public IEnumerable<Wire> Wires => new[] { _wire }.Concat(_pieces)
        .Concat(_slides.Where(x => x is not null).Select(x => x!.Value.Wire).Where(w => !_gone.Contains(w)))
        .Concat(_lines.Where(x => _caught is { } caught && Math.Abs(x.Across - caught) < 1e-9).Select(x => x.Wire))
        .Distinct();

    /// <summary>
    /// Puts the segment at this offset (a whole number of grid steps) from where it was picked up. It snaps onto
    /// a track of the signal in line with it when that is within half a grid of the offset, or within half a grid of
    /// where the mouse really is (<paramref name="mouse"/>), whether that track is on the grid or not.
    /// </summary>
    /// <returns>Whether the segment moved.</returns>
    public bool To(Point offset, Point mouse)
    {
        var h = Across(offset);
        var pointed = Across(mouse);
        var near = _lines.Select(x => x.Across).Where(line => Math.Abs(line - h) <= _catch || Math.Abs(line - pointed) <= _catch)
            .OrderBy(line => Math.Abs(line - pointed)).ToList();
        _caught = near.Count > 0 ? near[0] : null;
        if (_caught is { } line)
            h = line;
        if (_at is { } at && Math.Abs(at - h) < 1e-12)
            return false;
        _at = h;
        Place(h);
        return true;
    }

    private void Place(double h)
    {
        foreach (var piece in _pieces)
            _signal.Wires.Remove(piece);
        _pieces.Clear();
        _signal.Wires.AddRange(_gone);
        _gone.Clear();
        var ends = new Point[2];
        for (var i = 0; i < 2; i++)
        {
            var at = i == 0 ? _from : _to;
            var inward = i == 0 ? 1.0 : -1.0;
            var moved = new Point(at.X + h * _across.X, at.Y + h * _across.Y);
            // Where the 45° piece starts: the end itself, or the far end of a joined track slid down to nothing.
            Point? pieceFrom = Math.Abs(h) < 1e-9 ? null : at;
            ends[i] = at;
            if (pieceFrom is not null && _slides[i] is var (_, _, far))
            {
                // Where the segment's new line meets the line of the track it slides along; past that track's far
                // end the track is gone and a 45° piece starts from there.
                var v = at - far;
                var denominator = v.X * _along.Y - v.Y * _along.X;
                var t = ((moved.X - far.X) * _along.Y - (moved.Y - far.Y) * _along.X) / denominator;
                if (t > 1e-6)
                {
                    ends[i] = new Point(far.X + t * v.X, far.Y + t * v.Y);
                    pieceFrom = null;
                }
                else
                {
                    pieceFrom = far;
                    var off = Across(far - _from) ;
                    moved = new Point(far.X + (h - off) * _across.X, far.Y + (h - off) * _across.Y);
                }
            }
            if (pieceFrom is { } start)
            {
                var rise = Math.Abs(Across(moved - start));
                ends[i] = new Point(moved.X + inward * rise * _along.X, moved.Y + inward * rise * _along.Y);
                if (rise > 1e-9)
                {
                    var piece = new Wire { From = start, To = ends[i], Width = _wire.Width, Layer = _wire.Layer };
                    _pieces.Add(piece);
                    _signal.Wires.Add(piece);
                }
            }
            if (_slides[i] is var (slid, fromEnd, slidFar))
            {
                if (fromEnd)
                    slid.From = pieceFrom is null ? ends[i] : slidFar;
                else
                    slid.To = pieceFrom is null ? ends[i] : slidFar;
                if (slid.From.DistanceTo(slid.To) < 1e-6 && _signal.Wires.Remove(slid))
                    _gone.Add(slid);
            }
        }
        _wire.From = ends[0];
        _wire.To = ends[1];
    }
}

public sealed class RouteTool : ITool
{
    private readonly BoardEditor _editor;
    private readonly Dictionary<(int, bool), RoutePlanner> _planners = new();
    private (Point From, Point To, int Layer, bool Quick, Plan? Plan)? _planned;

    // While the mouse moves the search for a way is kept short, so the preview follows; a click searches fully.
    private const int QuickLimit = 150_000;

    // The board's copper (without pours), gathered once until the board changes.
    private List<CopperItem>? _items;
    private List<CopperItem> Items => _items ??= CopperGeometry.Items(_editor.Board, withPours: false);
    private readonly List<Wire> _added = new();
    private Signal? _signal;
    private Point _start;
    private Point _last;
    private Point _cursor;
    private IReadOnlyList<Wire> _preview = [];
    private IReadOnlyList<PushedTracks> _shownPushes = [];

    /// <summary>
    /// The pushes the preview shows: the board is drawn with them made (pushed tracks and vias in their new places,
    /// not in the old), and they are taken off again.
    /// </summary>
    public IReadOnlyList<PushedTracks> PreviewPushes => _signal is null ? [] : _shownPushes;

    // The width was typed while routing: it is used as typed, even below the net class's.
    private bool _typedWidth;

    public RouteTool(BoardEditor editor) => _editor = editor;

    public string Prompt => _editor.RouteMode switch
    {
        RouteMode.Walkaround => "ROUTE (walk around): click a pad or track end to start; the track finds its way round, click to lay it, right-click for a via, double-click to end.",
        RouteMode.Push => "ROUTE (push): click a pad or track end to start; other signals' tracks in the way move aside, click to lay it, right-click for a via, double-click to end.",
        RouteMode.PushVias => "ROUTE (push tracks and vias): click a pad or track end to start; other signals' tracks and vias in the way move aside, click to lay it, right-click for a via, double-click to end.",
        _ => "ROUTE: click a pad or track end to start, click to lay tracks, right-click for a via and the other side, double-click to end.",
    };
    public bool SnapToGrid => true;

    public IReadOnlyList<Wire> Preview => _signal is null ? [] : _preview;

    public void Click(Point p, double pickRadius, int clickCount)
    {
        var board = _editor.Board;
        // Pads, vias and tracks off the grid are caught within the snap length.
        var radius = Math.Max(pickRadius, _editor.Options.SnapLength);
        if (_signal is null)
        {
            if (board.SignalAt(p, _editor.Layer, radius) is not var (signal, at))
            {
                _editor.Say(board.PadAt(p, radius) is { } pad
                    ? $"{pad.Element}.{pad.Pad} is on another layer, or not on any signal."
                    : "Start on a pad, via or track end.");
                return;
            }
            _signal = signal;
            _start = _last = _cursor = at;
            _typedWidth = false;
            if (_editor.Options.AutoRouteWidth)
                _editor.SizeFor(signal);
            _added.Clear();
            _planners.Clear();
            _items = null;
            _preview = [];
            _shownPushes = [];
            _editor.Say($"Routing {signal.Name} on layer {_editor.Layer}.");
            _editor.Refresh();
            return;
        }

        if (clickCount >= 2)
        {
            End();
            return;
        }

        // Landing on the signal's own copper snaps there and ends the track; another signal's copper is refused.
        var target = p;
        var ends = false;
        // Only the signal's own copper is snapped to (within the snap distance). On or near another signal's, the
        // click is a plain point: pushed aside or walked round as the mode says, or left to the DRC.
        if (board.SignalAt(p, _editor.Layer, radius) is var (hit, hitAt) && hit == _signal)
        {
            target = hitAt;
            ends = true;
        }
        if (Pieces(_last, target) is not (var pieces, var pushes))
        {
            _editor.Say(_editor.RouteMode is RouteMode.Push or RouteMode.PushVias
                ? "No room to push the tracks there aside: try another point, or another layer with a via."
                : "No way round the obstacles to there: try another point, or another layer with a via.");
            return;
        }
        var routed = _signal;
        var (start, removed) = (_start, 0);
        if (pieces.Count > 0 || ends)
        {
            _editor.Edit(() =>
            {
                TrackPusher.Apply(pushes);
                routed.Wires.AddRange(pieces);
                _added.AddRange(pieces);
                // The new route joins two points already joined: the old run between them goes.
                if (ends && _editor.LoopRemoval)
                    removed = _editor.Board.RemoveLoop(routed, _added, start, target);
                // Optimizing: pieces laid in one line become one track. Until the route ends only its own pieces are
                // joined, so loop removal still knows them; at the end, also with the tracks it starts or ends on.
                if (_editor.Options.Optimize)
                {
                    var gone = ends
                        ? WireJoin.Join(routed.Wires, _added.SelectMany(w => new[] { w.From, w.To }).ToList(), _editor.Occupied(routed))
                        : WireJoin.Join(routed.Wires, pieces.SelectMany(w => new[] { w.From, w.To }).ToList(), _editor.Occupied(routed), _added.Contains);
                    _added.RemoveAll(gone.Contains);
                }
            });
        }
        _last = target;
        _preview = [];
        _shownPushes = [];
        // The board has changed: obstacles are looked at again.
        _planners.Clear();
        _planned = null;
        _items = null;
        if (removed > 0)
            _editor.Say($"Loop removed: {removed} old track(s) of {routed.Name} taken out.");
        else if (pushes.Count > 0)
            _editor.Say($"Pushed aside: {string.Join(", ", pushes.Select(x => x.Signal.Name).Distinct())}.");
        if (ends)
            End();
    }

    /// <summary>
    /// The width, layer, bend or corner radius changed while routing: the track being drawn takes them at once.
    /// A width typed now is used as typed, even below the net class's.
    /// </summary>
    public void Replan(bool widthTyped = false)
    {
        if (_signal is null)
            return;
        _typedWidth |= widthTyped;
        _planners.Clear();
        _planned = null;
        _preview = Shown(Pieces(_last, _cursor, quick: true));
        _editor.Refresh();
    }

    public void Move(Point p)
    {
        _cursor = p;
        if (_signal is null)
            return;
        _preview = Shown(Pieces(_last, p, quick: true));
        _editor.Refresh();
    }

    // What the preview shows: the new tracks over the board; where pushed tracks go is drawn on the board itself.
    private IReadOnlyList<Wire> Shown(Plan? plan)
    {
        _shownPushes = plan?.Pushes ?? [];
        return plan?.Pieces ?? [];
    }

    /// <summary>A via at the last point, and on to the other side (top and bottom; from an inner layer, to the top).</summary>
    public void RightClick(Point p)
    {
        if (_signal is null)
            return;
        var signal = _signal;
        var at = _last;
        if (!signal.Vias.Any(v => v.Position.DistanceTo(at) < 1e-4))
            _editor.Edit(() => signal.Vias.Add(_editor.NewVia(at)));
        _editor.Layer = _editor.Layer == 1 ? 16 : 1;
        _planners.Clear();
        _planned = null;
        _items = null;
        _preview = Shown(Pieces(_last, _cursor, quick: true));
        _editor.Say($"Via; routing {signal.Name} on layer {_editor.Layer}.");
        _editor.Refresh();
    }

    public void Cancel()
    {
        if (_signal is null)
        {
            _editor.Use(null);
            return;
        }
        End();
    }

    private void End()
    {
        _signal = null;
        _preview = [];
        _shownPushes = [];
        _planned = null;
        _items = null;
        _added.Clear();
        _editor.Refresh();
    }

    // The tracks from one point to the next: bent as set (corners rounded by the radius), round the obstacles, or
    // pushing other tracks aside (with the pushes). Null when no way is found.
    private Plan? Pieces(Point from, Point to, bool quick = false)
    {
        // A quick look that found a way is as good as a full search; one that found none is searched again on a click.
        if (_planned is { } known && known.From == from && known.To == to && known.Layer == _editor.Layer && (quick || !known.Quick || known.Plan is not null))
            return known.Plan;
        var plan = Planned(from, to, quick ? QuickLimit : RoutePlanner.MaxVisited);
        _planned = (from, to, _editor.Layer, quick, plan);
        return plan;
    }

    private Plan? Planned(Point from, Point to, int limit)
    {
        var width = _signal is null || _typedWidth ? _editor.Width : _editor.WidthFor(_signal);
        Wire Track(Point a, Point b, double curve = 0) => new() { From = a, To = b, Curve = curve, Width = width, Layer = _editor.Layer };
        List<Wire>? Around(bool ignoreTracks)
        {
            var key = (_editor.Layer, ignoreTracks);
            if (!_planners.TryGetValue(key, out var planner))
                _planners[key] = planner = new RoutePlanner(_editor.Board, _signal!, _editor.Layer, width, _editor.Grid, ignoreTracks, Items);
            if (planner.Path(from, to, limit) is not { } corners)
                return null;
            return Enumerable.Range(0, corners.Count - 1).Where(i => corners[i].DistanceTo(corners[i + 1]) > 1e-6)
                .Select(i => Track(corners[i], corners[i + 1])).ToList();
        }
        var bent = WireRouting.Route(from, to, _editor.Bend, Math.Abs(_editor.CornerRadius), _editor.CornerRadius < 0 ? MiterStyle.Straight : MiterStyle.Round)
            .Select(piece => Track(piece.From, piece.To, piece.Curve)).ToList();
        if (_signal is null || from.DistanceTo(to) < 1e-6 || _editor.RouteMode == RouteMode.Ignore)
            return new Plan(bent, []);
        if (_editor.RouteMode == RouteMode.Walkaround)
            return Around(false) is { } around ? new Plan(around, []) : null;

        // Push: as bent if only tracks (and vias, if they may move) are in the way, else round the pads, vias and
        // holes; the tracks move aside.
        var vias = _editor.RouteMode == RouteMode.PushVias;
        if (TrackPusher.Push(_editor.Board, _signal, bent, _editor.Grid, limit, Items, vias) is { } pushes)
            return new Plan(bent, pushes);
        if (Around(true) is { } path && TrackPusher.Push(_editor.Board, _signal, path, _editor.Grid, limit, Items, vias) is { } aside)
            return new Plan(path, aside);
        return null;
    }

    private sealed record Plan(List<Wire> Pieces, IReadOnlyList<PushedTracks> Pushes);
}
