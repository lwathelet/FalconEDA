using FalconEDA.Core;

namespace FalconEDA.Commands;

/// <summary>A command waiting for mouse input, such as NET without coordinates.</summary>
public interface ITool
{
    /// <summary>Hint shown in the status bar.</summary>
    string Prompt { get; }

    bool SnapToGrid { get; }

    /// <summary>Rubber-band segments to draw while the tool is in progress.</summary>
    IReadOnlyList<Wire> Preview { get; }

    void Click(Point p, double pickRadius, int clickCount);
    void Move(Point p);

    /// <summary>Esc: abandon the current operation, or leave the tool if nothing is in progress.</summary>
    void Cancel();

    /// <summary>Right mouse button; MOVE uses it to rotate what it carries, as in Eagle.</summary>
    void RightClick(Point p) { }

    /// <summary>Junction dots to show at the mouse while the tool runs (JUNCTION).</summary>
    IReadOnlyList<Point> PreviewJunctions => Array.Empty<Point>();

    /// <summary>Shapes to draw at the mouse while the tool runs (a circle or text being placed).</summary>
    Graphics? PreviewShapes => null;

    /// <summary>An area being spanned with the mouse (GROUP), shown as a see-through box.</summary>
    (Point A, Point B)? PreviewArea => null;

    /// <summary>After a click: where the mouse pointer should jump to (MOVE puts it on what it picked up), once.</summary>
    Point? TakePointerJump() => null;

    /// <summary>What the tool is carrying (MOVE), drawn highlighted; a via is a wire of no length as wide as the via.</summary>
    IReadOnlyList<Wire> Carried => Array.Empty<Wire>();
}

/// <summary>
/// Draws a net or wire click by click, bending between clicks as set by <see cref="Editor.Bend"/>,
/// with the editor's corner radius and line style. The right mouse button steps to the next bend.
/// Used by NET and WIRE.
/// </summary>
public sealed class PolylineTool : ITool
{
    private readonly Editor _editor;
    private readonly int _layer;
    private readonly double _width;
    private readonly Action<IReadOnlyList<Wire>> _commit;
    private readonly bool _endOnNet;
    private readonly List<Wire> _wires = new();
    private Point? _last;
    private Point _cursor;

    public PolylineTool(Editor editor, string name, int layer, double width,
        Action<IReadOnlyList<Wire>> commit, bool endOnNet)
    {
        _editor = editor;
        _layer = layer;
        _width = width;
        _commit = commit;
        _endOnNet = endOnNet;
        Prompt = $"{name}: left-click to start, click to bend, double-click to end. Right-click changes the bend. Esc cancels.";
    }

    public string Prompt { get; }
    public bool SnapToGrid => true;

    /// <summary>True for NET, which has a net class; false for WIRE.</summary>
    public bool IsNet => _endOnNet;

    public IReadOnlyList<Wire> Preview => _last is { } last ? [.. _wires, .. Route(last, _cursor)] : _wires;

    public void Click(Point p, double pickRadius, int clickCount)
    {
        if (clickCount >= 2)
        {
            Finish();
            return;
        }

        if (_last is { } last)
            _wires.AddRange(Route(last, p));
        _last = p;

        // Like Eagle, a net ends by itself when it lands on another net or on a pin.
        if (_endOnNet && _editor.Options.AutoEndNet && _wires.Count > 0 && (_editor.Sheet.Nets.Any(n => n.Touches(p)) || _editor.Sheet.PinsAt(p).Any()))
            Finish();

        _editor.NotifyChanged();
    }

    public void Move(Point p) => _cursor = p;

    public void RightClick(Point p)
    {
        _editor.Bend = WireRouting.Next(_editor.Bend);
        _editor.NotifyChanged();
    }

    public void Cancel()
    {
        if (_last is not null)
        {
            _wires.Clear();
            _last = null;
            _editor.NotifyChanged();
        }
        else
        {
            _editor.SetTool(null);
        }
    }

    private void Finish()
    {
        if (_wires.Count > 0)
            _commit(_wires.ToList());
        _wires.Clear();
        _last = null;
        _editor.NotifyChanged();
    }

    private IEnumerable<Wire> Route(Point from, Point to) =>
        WireRouting.Route(from, to, _editor.Bend, _editor.MiterRadius, _editor.Miter).Select(piece => new Wire
        {
            From = piece.From, To = piece.To, Curve = piece.Curve,
            Width = _width, Layer = _layer, Style = _editor.LineStyle,
        });
}

public sealed class DeleteTool : ITool
{
    private readonly Editor _editor;

    public DeleteTool(Editor editor) => _editor = editor;

    public string Prompt => "DELETE: left-click an object to delete it. Esc ends.";
    public bool SnapToGrid => false;
    public IReadOnlyList<Wire> Preview => Array.Empty<Wire>();

    public void Click(Point p, double pickRadius, int clickCount)
    {
        if (_editor.Sheet.ContactAt(p, pickRadius) is { } contact)
        {
            _editor.Checkpoint();
            var selection = new Selection();
            selection.Contacts.Add(contact);
            _editor.Sheet.Delete(selection);
        }
        else if (_editor.Sheet.SymbolPinAt(p, pickRadius) is { } pin)
        {
            _editor.Checkpoint();
            _editor.Sheet.SymbolPins.Remove(pin);
            _editor.Sheet.Modified = true;
        }
        // A smashed name, value or other part text: hidden, not removed (REPOSITION shows it again).
        else if (_editor.Sheet.TextAt(p, pickRadius) is PlacedAttribute { Display: not AttributeDisplay.Off } attribute)
        {
            _editor.Checkpoint();
            attribute.Display = AttributeDisplay.Off;
            _editor.Sheet.Modified = true;
        }
        else if (_editor.Sheet.FindNearest(p, pickRadius) is { } wire)
        {
            _editor.Checkpoint();
            _editor.Sheet.Delete(wire);
        }
        else if (_editor.Sheet.PlainShapeAt(p, pickRadius) is { } shape)
        {
            _editor.Checkpoint();
            _editor.Sheet.DeleteShape(shape);
        }
        else if (_editor.Sheet.InstanceAt(p, pickRadius) is { } instance)
        {
            var part = new Selection();
            part.Instances.Add(instance);
            _editor.Checkpoint();
            _editor.Sheet.Delete(part);
        }
        else
        {
            return;
        }
        _editor.NotifyChanged();
    }

    public void Move(Point p) { }

    public void Cancel() => _editor.SetTool(null);
}
