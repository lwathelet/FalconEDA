using System.Globalization;
using FalconEDA.Core;

namespace FalconEDA.Commands;

/// <summary>
/// MEANDER: click a straight track, then move the mouse: along the track it sets how wide the meander may be, across it
/// how high. Only the length wanted is added: up to the target typed (MEANDER 12.5mm), or else up to the length of the
/// other signal of a differential pair (CLK_P / CLK_N); with neither, the room is filled. A click keeps it; a right
/// click changes between loops on both sides and on the mouse's side; Esc puts the track back.
/// </summary>
public sealed class MeanderTool(BoardEditor editor) : ITool
{
    private Signal? _signal;
    private Wire? _wire;
    private int _index;
    private Point _pick;
    private Point _mouse;
    private BoardSnapshot? _before;
    private List<Wire>? _shown;
    private double _own;
    private double? _partner;
    private double? _target;
    private bool _symmetric = true;

    public string Prompt => _wire is null
        ? $"MEANDER: click a straight track{(editor.MeanderTarget > 0 ? $" (target {Mm(editor.MeanderTarget)} mm)" : "")}, then move the mouse to shape the meander. Right-click: loops on {(_symmetric ? "both sides" : "one side")}."
        : Lengths();

    public bool SnapToGrid => false;
    public IReadOnlyList<Wire> Preview => [];
    public IReadOnlyList<Wire> Carried => _shown ?? (_wire is null ? [] : [_wire]);

    private static string Mm(double mm) => mm.ToString("0.###", CultureInfo.InvariantCulture);

    public void Click(Point p, double pickRadius, int clickCount)
    {
        var board = editor.Board;
        if (_wire is null)
        {
            if (board.TrackAt(p, Math.Max(pickRadius, editor.Grid / 2)) is not var (signal, wire))
            {
                editor.Say("No track there.");
                return;
            }
            if (Math.Abs(wire.Curve) > 1e-9)
            {
                editor.Say("MEANDER works on straight tracks; this one is an arc.");
                return;
            }
            _signal = signal;
            _wire = wire;
            _index = signal.Wires.IndexOf(wire);
            _pick = p;
            _mouse = p;
            _before = board.Capture();
            _own = Meander.RunLength(board, signal, wire);
            _partner = Meander.Partner(board, signal) is { } partner ? Meander.NearestRunLength(board, partner, p) : null;
            _target = editor.MeanderTarget > 0 ? editor.MeanderTarget : _partner > _own ? _partner : null;
            editor.Say(Lengths());
            editor.Refresh();
            return;
        }
        if (_shown is null)
        {
            editor.Say("Move the mouse away from the track to shape the meander, then click.");
            return;
        }
        var before = _before!;
        var added = _shown.Sum(Meander.Length) - Meander.Length(_wire);
        Reset(keep: true);
        editor.Commit(before);
        editor.Say($"Meander of {Mm(added)} mm put in.");
    }

    public void Move(Point p)
    {
        if (_wire is null || _signal is null)
            return;
        _mouse = p;
        Show();
    }

    private void Show()
    {
        if (_wire is null || _signal is null)
            return;
        var rules = editor.Board.Rules;
        var gap = Math.Max(rules.Number("dpGapFactor") is var f && f > 0 ? f * _wire.Width : 2.5 * _wire.Width, rules.Mm("mdWireWire"));
        var pitch = gap + _wire.Width;
        double? needed = _target is { } target ? target - _own : null;
        var shape = needed is <= 0 ? null : Meander.Make(_wire, _pick, _mouse, pitch, _symmetric, needed);
        Take();
        if (shape is not null)
        {
            _signal.Wires.RemoveAt(_index);
            _signal.Wires.InsertRange(_index, shape.Pieces);
            _shown = shape.Pieces.ToList();
        }
        editor.Say(Lengths());
        editor.Refresh();
    }

    // The meander shown so far out again, the track back in its place.
    private void Take()
    {
        if (_shown is null || _signal is null || _wire is null)
            return;
        _signal.Wires.RemoveRange(_index, _shown.Count);
        _signal.Wires.Insert(_index, _wire);
        _shown = null;
    }

    private string Lengths()
    {
        if (_wire is null || _signal is null)
            return Prompt;
        var added = _shown is null ? 0 : _shown.Sum(Meander.Length) - Meander.Length(_wire);
        var now = _own + added;
        var text = $"{_signal.Name}: {Mm(now)} mm";
        if (_target is { } target)
        {
            text = $"Target {Mm(target)} mm: {text} ({100 * now / target:0.0}%)";
            if (_partner is { } partner)
                text += $", partner {Mm(partner)} mm ({100 * partner / target:0.0}%)";
            if (target <= _own)
                text += " - already long enough";
        }
        else if (_partner is { } partner)
            text += $" - its partner is shorter ({Mm(partner)} mm): meander the partner";
        return text + $". Loops on {(_symmetric ? "both sides" : "one side")} (right-click changes).";
    }

    public void RightClick(Point p)
    {
        _symmetric = !_symmetric;
        if (_wire is not null)
            Show();
        else
            editor.Say(Prompt);
    }

    private void Reset(bool keep)
    {
        if (!keep)
            Take();
        _signal = null;
        _wire = null;
        _shown = null;
        _before = null;
        _partner = null;
        _target = null;
    }

    public void Cancel()
    {
        if (_wire is null)
        {
            editor.Use(null);
            return;
        }
        Reset(keep: false);
        editor.Say(Prompt);
        editor.Refresh();
    }
}
