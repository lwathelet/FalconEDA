using FalconEDA.Core;

namespace FalconEDA.Commands;

/// <summary>
/// PINSWAP: click a pin, then another; the nets at the two pins change places. The wires stay where they are,
/// only their names swap: the piece of net that reaches the first pin takes the second pin's net, and the other
/// way round. A pin can also be picked by clicking the net wire that reaches it. The board follows.
/// </summary>
public sealed class PinSwapTool(Editor editor) : ITool
{
    private (Net Net, List<Wire> Piece, string Pin, PinRef? Ref, Point At)? _first;

    public string Prompt => _first is { } first
        ? $"PINSWAP: left-click the pin to swap with {first.Pin} ({first.Net.Name}). Esc cancels."
        : "PINSWAP: left-click a pin (or its net wire). Esc ends.";

    public bool SnapToGrid => false;
    public IReadOnlyList<Wire> Preview => [];

    public void Click(Point p, double pickRadius, int clickCount)
    {
        var radius = Math.Max(pickRadius, editor.Grid.SizeMm / 2);
        if (PieceAt(p, radius) is not { } picked)
        {
            editor.Message = "PINSWAP: there is no connected pin there.";
            editor.NotifyChanged();
            return;
        }
        if (_first is not { } first)
        {
            _first = picked;
            Show(picked.Piece, picked.Ref, picked.At);
            editor.NotifyChanged();
            return;
        }
        _first = null;
        Show(null, null, null);
        if (first.Net == picked.Net && first.Piece.Intersect(picked.Piece).Any())
        {
            editor.Message = "PINSWAP: both pins are on the same net.";
            editor.NotifyChanged();
            return;
        }
        editor.Checkpoint(allSheets: true);
        Swap(editor, first.Piece, picked.Piece);
        editor.Message = $"{first.Pin} is now on {picked.Net.Name}, {picked.Pin} on {first.Net.Name}.";
        editor.NotifyChanged();
    }

    /// <summary>Swaps the names of two pieces of net on the editor's sheet.</summary>
    public static void Swap(Editor editor, List<Wire> a, List<Wire> b)
    {
        var sheet = editor.Sheet;
        Net Of(List<Wire> piece) => sheet.Nets.First(n => n.Wires.Contains(piece[0]));
        var nameA = Of(a).Name;
        var nameB = Of(b).Name;
        // Through a name nobody uses, so the first piece does not join the second's net on the way.
        var spare = "PINSWAP$";
        while (editor.Schematic.Sheets.Any(s => s.Nets.Any(n => n.Name == spare)))
            spare += "$";
        editor.Schematic.RenameNetPiece(sheet, Of(a), a, spare);
        editor.Schematic.RenameNetPiece(sheet, Of(b), b, nameA);
        editor.Schematic.RenameNetPiece(sheet, Of(a), a, nameB);
    }

    // The first pin, lit as SHOW lights things, with a ring at the pin, until the second is clicked.
    private void Show(List<Wire>? piece, PinRef? pin, Point? at)
    {
        editor.Highlight.Clear();
        foreach (var wire in piece ?? [])
        {
            editor.Highlight.WireEnds.Add((wire, true));
            editor.Highlight.WireEnds.Add((wire, false));
        }
        if (pin is not null)
            editor.Highlight.Pins.Add(pin);
        editor.Marker = at;
    }

    // The pin nearest the click with a net reaching it, else the net wire clicked and a pin on its piece.
    private (Net Net, List<Wire> Piece, string Pin, PinRef? Ref, Point At)? PieceAt(Point p, double radius)
    {
        var sheet = editor.Sheet;
        var pins = sheet.Nets.SelectMany(n => n.PinRefs.Select(r => (Net: n, Ref: r, At: editor.Schematic.PinPosition(sheet, r))))
            .Where(x => x.At is { } at && at.DistanceTo(p) <= radius)
            .OrderBy(x => x.At!.Value.DistanceTo(p))
            .ToList();
        foreach (var (net, pin, at) in pins)
        {
            var piece = Net.ConnectedGroups(net.Wires).FirstOrDefault(g => g.Any(w => w.DistanceTo(at!.Value) < GeometryMath.Epsilon));
            if (piece is not null)
                return (net, piece, $"{pin.Part}.{pin.Pin}", pin, at!.Value);
        }
        if (sheet.NetPieceAt(p, radius) is var (wireNet, wires))
        {
            var pin = wireNet.PinRefs.FirstOrDefault(r => editor.Schematic.PinPosition(sheet, r) is { } at && wires.Any(w => w.DistanceTo(at) < GeometryMath.Epsilon));
            var where = pin is null ? p : editor.Schematic.PinPosition(sheet, pin)!.Value;
            return (wireNet, wires, pin is null ? wireNet.Name : $"{pin.Part}.{pin.Pin}", pin, where);
        }
        return null;
    }

    public void Move(Point p) { }

    public void Cancel()
    {
        if (_first is null)
            editor.SetTool(null);
        _first = null;
        Show(null, null, null);
        editor.NotifyChanged();
    }
}
