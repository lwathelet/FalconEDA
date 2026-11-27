using System.Globalization;
using FalconEDA.Core;

namespace FalconEDA.Commands;

/// <summary>PATTERN's settings: how many copies, and in a line (spacing in mm) or round a centre (angle step).</summary>
public sealed record PatternOptions(int Count, bool Circular, double Dx, double Dy, double Angle);

public static partial class CommandExecutor
{
    // PATTERN LINEAR count dx dy / PATTERN CIRCULAR count angle (dx, dy in the grid's unit), as Eagle's: then click
    // the object (or the group), for circular the centre, and where the first copy goes; the others follow.
    // PATTERN alone opens the window.
    private static string PatternCommand(Editor editor, Command command)
    {
        if (command.Arguments.Count == 0)
        {
            editor.RequestPatternDialog();
            return "PATTERN: choose the copies.";
        }
        double Number(int i) => command.Arguments.Count > i && command.Arguments[i] is NumberArgument n
            ? n.Value : throw new CommandException("PATTERN: use PATTERN LINEAR count dx dy, or PATTERN CIRCULAR count angle.");
        var unit = editor.Grid.Unit.ToMm();
        var options = ArgumentText(command.Arguments[0]).ToUpperInvariant() switch
        {
            "LINEAR" => new PatternOptions((int)Number(1), false, Number(2) * unit, Number(3) * unit, 0),
            "CIRCULAR" => new PatternOptions((int)Number(1), true, 0, 0, Number(2)),
            _ => throw new CommandException("PATTERN: use PATTERN LINEAR count dx dy, or PATTERN CIRCULAR count angle."),
        };
        return StartPattern(editor, options);
    }

    public static string StartPattern(Editor editor, PatternOptions options)
    {
        if (options.Count is < 1 or > 500)
            throw new CommandException("PATTERN: between 1 and 500 copies.");
        return StartTool(editor, new PatternTool(editor, options));
    }
}

/// <summary>
/// PATTERN: the object clicked (or the group) is copied <see cref="PatternOptions.Count"/> times, the first copy
/// where clicked, the others along the spacing or turned round the centre. Copied parts, pins and pads get the
/// next free names. All copies are one step to undo.
/// </summary>
public sealed class PatternTool(Editor editor, PatternOptions options) : ITool
{
    private ClipboardContent? _content;
    private Point? _center;
    private Point _cursor;

    public string Prompt => _content is null
        ? editor.Selection.IsEmpty ? "PATTERN: left-click the object to copy. Esc ends." : "PATTERN: left-click the reference point of the group. Esc ends."
        : options.Circular && _center is null
            ? "PATTERN: left-click the centre of the circle. Esc cancels."
            : $"PATTERN: left-click where the first of {options.Count} copies goes. Esc cancels.";

    public bool SnapToGrid => true;

    public IReadOnlyList<Wire> Preview
    {
        get
        {
            if (_content is null || options.Circular && _center is null)
                return Array.Empty<Wire>();
            var wires = new List<Wire>();
            for (var i = 0; i < options.Count; i++)
            {
                var at = Place(i, _cursor);
                wires.AddRange(_content.Outline(at));
            }
            return wires;
        }
    }

    // Where copy i goes, the first at "first".
    private Point Place(int i, Point first) => options.Circular && _center is { } c
        ? c + Rotate(first - c, options.Angle * i)
        : first + new Point(options.Dx * i, options.Dy * i);

    private static Point Rotate(Point v, double angle)
    {
        var d = Point.Direction(angle);
        return new Point(v.X * d.X - v.Y * d.Y, v.X * d.Y + v.Y * d.X);
    }

    public void Click(Point p, double pickRadius, int clickCount)
    {
        if (_content is null)
        {
            var selection = editor.Selection.IsEmpty ? editor.Sheet.SelectAt(p, pickRadius) : editor.Selection;
            if (selection.IsEmpty)
                return;
            _content = editor.Sheet.Copy(selection, p);
            _cursor = p;
            editor.NotifyChanged();
            return;
        }
        if (options.Circular && _center is null)
        {
            _center = p;
            editor.NotifyChanged();
            return;
        }

        editor.Checkpoint();
        for (var i = 0; i < options.Count; i++)
        {
            var at = Place(i, p);
            var pasted = editor.Sheet.Paste(_content, at);
            if (options.Circular && _center is { } center && i > 0)
                editor.Sheet.Rotate(pasted, at, options.Angle * i);
        }
        editor.Sheet.RefreshPins(connectFreePins: true);
        editor.Selection.Clear();
        editor.Message = $"PATTERN: {options.Count} copies placed";
        _content = null;
        _center = null;
        editor.NotifyChanged();
    }

    public void Move(Point p)
    {
        _cursor = p;
        if (_content is not null)
            editor.NotifyChanged();
    }

    public void Cancel()
    {
        if (_content is null)
            editor.SetTool(null);
        _content = null;
        _center = null;
        editor.NotifyChanged();
    }
}
