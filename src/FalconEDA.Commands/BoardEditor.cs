using FalconEDA.Core;

namespace FalconEDA.Commands;

/// <summary>
/// Editing a board: the tools (MOVE, ROTATE, MIRROR, ROUTE, VIA, DELETE, RIPUP), the routing layer, width and
/// via drill, and undo. Every change goes through <see cref="Edit"/>, which keeps the state before it for UNDO.
/// </summary>
public sealed class BoardEditor
{
    private readonly Stack<BoardSnapshot> _undo = new();
    private readonly Stack<BoardSnapshot> _redo = new();

    public BoardEditor(Board board, double grid)
    {
        Board = board;
        Grid = grid > 0 ? grid : 1.27;
    }

    public Board Board { get; }
    public double Grid { get; set; }

    /// <summary>The copper layer ROUTE draws on (1 top, 16 bottom, 2-15 inner).</summary>
    public int Layer { get; set; } = 1;

    /// <summary>Track width in mm; a signal whose net class asks for more gets that.</summary>
    public double Width { get; set; } = 0.254;

    /// <summary>Drill of new vias in mm (the diameter is left to the design rules, as Eagle does).</summary>
    public double Drill { get; set; } = 0.6;

    public WireBend Bend { get; set; } = WireBend.StraightThen45;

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

    internal void Commit(BoardSnapshot before, Action? change = null)
    {
        change?.Invoke();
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
        if (_undo.Count == 0)
            return;
        Tool?.Cancel();
        _redo.Push(Board.Capture());
        Board.Restore(_undo.Pop());
        IsModified = true;
        Changed?.Invoke();
    }

    public void Redo()
    {
        if (_redo.Count == 0)
            return;
        _undo.Push(Board.Capture());
        Board.Restore(_redo.Pop());
        IsModified = true;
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
    public void StartRipup() => Use(new BoardClickTool(this, "RIPUP: click a track or via; its run back to the pads becomes an airwire again.", Ripup));

    /// <summary>The width a track of <paramref name="signal"/> gets: the set width, or its net class's if larger.</summary>
    public double WidthFor(Signal signal) =>
        Math.Max(Width, Board.NetClasses.FirstOrDefault(c => c.Number == signal.Class)?.Width ?? 0);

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
        return () => signal.Vias.Add(new Via { Position = p, Drill = Drill });
    }

    private Action? Delete(Point p)
    {
        var radius = Grid / 2;
        if (Board.ViaAt(p, radius) is var (viaSignal, via))
            return () => viaSignal.Vias.Remove(via);
        if (Board.TrackAt(p, radius) is var (signal, wire))
            return () => signal.Wires.Remove(wire);
        Say(Board.ElementAt(p) is { } e ? $"{e.Name}: parts are deleted in the schematic." : "Nothing to delete there.");
        return null;
    }

    private Action? Ripup(Point p)
    {
        var radius = Grid / 2;
        if (Board.ViaAt(p, radius) is var (viaSignal, via))
            return () => Board.Ripup(viaSignal, via);
        if (Board.TrackAt(p, radius) is var (signal, wire))
            return () => Board.Ripup(signal, wire);
        Say("No track there.");
        return null;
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

/// <summary>MOVE: click a part to carry it (its tracks follow), right-click turns it, click again to put it down.</summary>
public sealed class BoardMoveTool : ITool
{
    private readonly BoardEditor _editor;
    private Element? _carried;
    private BoardSnapshot? _before;
    private Point _last;

    public BoardMoveTool(BoardEditor editor) => _editor = editor;

    public string Prompt => "MOVE: click a part to carry it, right-click turns it, click to put it down. Esc puts it back.";
    public bool SnapToGrid => true;
    public IReadOnlyList<Wire> Preview => [];

    public void Click(Point p, double pickRadius, int clickCount)
    {
        if (_carried is null)
        {
            var element = _editor.Board.ElementAt(p);
            if (element is null)
                return;
            if (element.Locked)
            {
                _editor.Say($"{element.Name} is locked.");
                return;
            }
            _before = _editor.Board.Capture();
            _carried = element;
            // The part's origin snaps to the grid as it is carried, as in Eagle.
            var snapped = _editor.Snap(element.Position);
            _editor.Board.Move(element, snapped - element.Position);
            _last = p;
            _editor.Say($"Moving {element.Name}.");
            _editor.Refresh();
            return;
        }
        _editor.Commit(_before!);
        _editor.Say($"{_carried.Name} at ({_carried.Position.X:0.###} {_carried.Position.Y:0.###}){(_carried.IsBottom ? ", bottom" : "")}.");
        _carried = null;
        _before = null;
    }

    public void Move(Point p)
    {
        if (_carried is null || p.DistanceTo(_last) < 1e-9)
            return;
        _editor.Board.Move(_carried, p - _last);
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
        if (_carried is null)
        {
            _editor.Use(null);
            return;
        }
        _editor.Board.Restore(_before!);
        _carried = null;
        _before = null;
        _editor.Refresh();
    }
}

/// <summary>
/// ROUTE: starts on a pad, via or track end of a signal; each click lays the tracks to there (bent as set) on
/// the routing layer; a right-click places a via at the last point and goes on on the other side. It ends by
/// itself on copper of the same signal, or with a double-click.
/// </summary>
public sealed class RouteTool : ITool
{
    private readonly BoardEditor _editor;
    private Signal? _signal;
    private Point _last;
    private Point _cursor;

    public RouteTool(BoardEditor editor) => _editor = editor;

    public string Prompt => "ROUTE: click a pad or track end to start, click to lay tracks, right-click for a via and the other side, double-click to end.";
    public bool SnapToGrid => true;

    public IReadOnlyList<Wire> Preview => _signal is null ? [] : Pieces(_last, _cursor).ToList();

    public void Click(Point p, double pickRadius, int clickCount)
    {
        var board = _editor.Board;
        var radius = Math.Max(pickRadius, _editor.Grid / 2);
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
            _last = _cursor = at;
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
        if (board.SignalAt(p, _editor.Layer, radius) is var (hit, hitAt))
        {
            if (hit != _signal)
            {
                _editor.Say($"That is {hit.Name}, not {_signal.Name}.");
                return;
            }
            target = hitAt;
            ends = true;
        }
        var pieces = Pieces(_last, target).ToList();
        if (pieces.Count > 0)
        {
            var signal = _signal;
            _editor.Edit(() => signal.Wires.AddRange(pieces));
        }
        _last = target;
        if (ends)
            End();
    }

    // The canvas redraws the rubber band itself; the board is unchanged until a click.
    public void Move(Point p) => _cursor = p;

    /// <summary>A via at the last point, and on to the other side (top and bottom; from an inner layer, to the top).</summary>
    public void RightClick(Point p)
    {
        if (_signal is null)
            return;
        var signal = _signal;
        var at = _last;
        if (!signal.Vias.Any(v => v.Position.DistanceTo(at) < 1e-4))
            _editor.Edit(() => signal.Vias.Add(new Via { Position = at, Drill = _editor.Drill }));
        _editor.Layer = _editor.Layer == 1 ? 16 : 1;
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
        _editor.Refresh();
    }

    private IEnumerable<Wire> Pieces(Point from, Point to) =>
        WireRouting.Route(from, to, _editor.Bend).Select(piece => new Wire
        {
            From = piece.From, To = piece.To, Curve = piece.Curve,
            Width = _signal is null ? _editor.Width : _editor.WidthFor(_signal), Layer = _editor.Layer,
        });
}
