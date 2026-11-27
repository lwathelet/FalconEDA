using System.Globalization;
using FalconEDA.Core;

namespace FalconEDA.Commands;

/// <summary>What PAD, SMD and HOLE give new contacts (package editor), as Eagle's parameter toolbar.</summary>
public sealed class PadOptions
{
    public static readonly string[] Shapes = ["square", "round", "octagon", "long", "offset"];

    public PadShape Shape { get; set; } = PadShape.Round;

    /// <summary>Copper diameter of pads in mm; 0 leaves it to the design rules ("auto").</summary>
    public double Diameter { get; set; }

    /// <summary>Drill of pads and holes in mm.</summary>
    public double Drill { get; set; } = 0.8;

    public double SmdWidth { get; set; } = 1.27;
    public double SmdHeight { get; set; } = 1.27;
    public int Roundness { get; set; }

    /// <summary>1 (Top) or 16 (Bottom).</summary>
    public int SmdLayer { get; set; } = 1;
    public Rotation Rotation { get; set; }

    public static string Name(PadShape shape) => Shapes[(int)shape];

    public bool ApplyShape(string word)
    {
        var index = Array.IndexOf(Shapes, word.ToLowerInvariant());
        if (index < 0)
            return false;
        Shape = (PadShape)index;
        return true;
    }

    public bool ApplyRotation(string word)
    {
        var w = word.ToUpperInvariant();
        if (w.Length < 2 || w[0] != 'R' || !double.TryParse(w[1..], NumberStyles.Float, CultureInfo.InvariantCulture, out var angle))
            return false;
        Rotation = new Rotation(GeometryMath.NormalizeAngle(angle));
        return true;
    }

    public Pad NewPad(string name, Point at) => new() { Name = name, Position = at, Shape = Shape, Diameter = Diameter, Drill = Drill, Rotation = Rotation };

    public Smd NewSmd(string name, Point at) => new()
    {
        Name = name, Position = at, Width = SmdWidth, Height = SmdHeight, Roundness = Roundness, Layer = SmdLayer, Rotation = Rotation,
    };

    public Hole NewHole(Point at) => new() { Position = at, Drill = Drill };
}

public enum ContactKind { Pad, Smd, Hole }

public static partial class CommandExecutor
{
    private static void RequirePackage(Editor editor, string command)
    {
        if (!editor.Sheet.IsPackage)
            throw new CommandException($"{command} works in the package editor (open a library, then a package).");
    }

    // PAD [diameter] [shape] [R90] ['name'] [(x y)...], SMD [width height] [-roundness] [R90] ['name'] [(x y)...],
    // HOLE [drill] [(x y)...]: as Eagle. Without coordinates the contact follows the mouse.
    private static string PadCommand(Editor editor, Command command) => Contact(editor, command, ContactKind.Pad);
    private static string SmdCommand(Editor editor, Command command) => Contact(editor, command, ContactKind.Smd);
    private static string HoleCommand(Editor editor, Command command) => Contact(editor, command, ContactKind.Hole);

    private static string Contact(Editor editor, Command command, ContactKind kind)
    {
        RequirePackage(editor, kind.ToString().ToUpperInvariant());
        var options = editor.PadOptions;
        var unit = editor.Grid.Unit.ToMm();
        string? name = null;
        var numbers = new List<double>();
        var points = new List<Point>();
        foreach (var argument in command.Arguments)
        {
            switch (argument)
            {
                case NumberArgument { Value: < 0 } negative when kind == ContactKind.Smd:
                    options.Roundness = (int)Math.Min(100, -negative.Value);
                    break;
                case NumberArgument number:
                    numbers.Add(number.Value * unit);
                    break;
                case TextArgument text:
                    name = text.Value;
                    break;
                case CoordinateArgument c:
                    points.Add(ToMm(editor, c.Value));
                    break;
                case WordArgument word when options.ApplyShape(word.Value) || options.ApplyRotation(word.Value):
                    break;
                case WordArgument word:
                    name = word.Value;
                    break;
            }
        }
        switch (kind)
        {
            case ContactKind.Pad when numbers.Count > 0:
                options.Diameter = numbers[0];
                break;
            case ContactKind.Smd when numbers.Count >= 2:
                (options.SmdWidth, options.SmdHeight) = (numbers[0], numbers[1]);
                break;
            case ContactKind.Hole when numbers.Count > 0:
                options.Drill = numbers[0];
                break;
        }

        if (points.Count == 0)
            return StartTool(editor, new ContactTool(editor, kind, name));

        editor.Checkpoint();
        foreach (var point in points)
        {
            AddContact(editor, kind, name, point);
            name = null;
        }
        editor.NotifyChanged();
        return $"{points.Count} {kind.ToString().ToLowerInvariant()}(s) placed";
    }

    internal static void AddContact(Editor editor, ContactKind kind, string? name, Point at)
    {
        var sheet = editor.Sheet;
        var free = name is { Length: > 0 } && !sheet.Pads.Any(p => p.Name == name) && !sheet.Smds.Any(s => s.Name == name) ? name : sheet.NextPadName();
        switch (kind)
        {
            case ContactKind.Pad:
                sheet.Pads.Add(editor.PadOptions.NewPad(free, at));
                break;
            case ContactKind.Smd:
                sheet.Smds.Add(editor.PadOptions.NewSmd(free, at));
                break;
            default:
                sheet.Holes.Add(editor.PadOptions.NewHole(at));
                break;
        }
        sheet.Modified = true;
    }

    // CHANGE SHAPE|DIAMETER|DRILL|ROUNDNESS value, CHANGE SMD width height: the pads and SMDs of the group, or the
    // ones clicked next; also what new ones get. Returns null for properties that are not about pads.
    private static string? ChangePackage(Editor editor, IReadOnlyList<Argument> arguments)
    {
        if (arguments is not [WordArgument { Value: var p }, ..])
            return null;
        var property = p.ToUpperInvariant();
        var options = editor.PadOptions;
        var unit = editor.Grid.Unit.ToMm();
        double Number(int i) => arguments.Count > i && arguments[i] is NumberArgument n
            ? n.Value
            : throw new CommandException($"CHANGE {property}: a number is needed.");

        Action<object>? change;
        string shown;
        switch (property)
        {
            case "SHAPE":
                if (arguments.Count < 2 || !options.ApplyShape(ArgumentText(arguments[1])))
                    throw new CommandException("CHANGE SHAPE: use SQUARE, ROUND, OCTAGON, LONG or OFFSET.");
                var shape = options.Shape;
                change = c => { if (c is Pad pad) pad.Shape = shape; };
                shown = $"SHAPE {PadOptions.Name(shape)}";
                break;
            case "DIAMETER":
                var diameter = options.Diameter = arguments.Count > 1 && arguments[1] is WordArgument { Value: var auto } && auto.Equals("AUTO", StringComparison.OrdinalIgnoreCase) ? 0 : Number(1) * unit;
                change = c => { if (c is Pad pad) pad.Diameter = diameter; };
                shown = $"DIAMETER {(diameter == 0 ? "auto" : diameter.ToString("0.###", CultureInfo.InvariantCulture) + " mm")}";
                break;
            case "DRILL":
                var drill = options.Drill = Number(1) * unit;
                change = c =>
                {
                    if (c is Pad pad) pad.Drill = drill;
                    else if (c is Hole hole) hole.Drill = drill;
                };
                shown = $"DRILL {drill.ToString("0.###", CultureInfo.InvariantCulture)} mm";
                break;
            case "SMD":
                var (w, h) = (options.SmdWidth, options.SmdHeight) = (Number(1) * unit, Number(2) * unit);
                change = c => { if (c is Smd smd) (smd.Width, smd.Height) = (w, h); };
                shown = $"SMD {w.ToString("0.###", CultureInfo.InvariantCulture)} x {h.ToString("0.###", CultureInfo.InvariantCulture)} mm";
                break;
            case "ROUNDNESS":
                var roundness = options.Roundness = (int)Math.Clamp(Number(1), 0, 100);
                change = c => { if (c is Smd smd) smd.Roundness = roundness; };
                shown = $"ROUNDNESS {roundness}";
                break;
            default:
                return null;
        }

        void Apply(IEnumerable<object> contacts)
        {
            editor.Checkpoint();
            foreach (var contact in contacts)
                change(contact);
            editor.Sheet.Modified = true;
            editor.NotifyChanged();
        }
        if (editor.Selection.Contacts.Count > 0)
        {
            Apply(editor.Selection.Contacts);
            return $"{shown} for {editor.Selection.Contacts.Count} pad(s)";
        }
        return StartTool(editor, new ClickTool(editor, $"CHANGE {shown}: left-click pads or SMDs. Esc ends.", false, (at, radius) =>
        {
            if (editor.Sheet.ContactAt(at, radius) is { } contact)
                Apply([contact]);
        }));
    }

    // NAME in the package editor: click a pad or SMD to give it another name.
    private static string NamePad(Editor editor) =>
        StartTool(editor, new ClickTool(editor, "NAME: left-click a pad or SMD to rename it. Esc ends.", false, (p, radius) =>
        {
            var contact = editor.Sheet.ContactAt(p, radius);
            var current = contact switch { Pad pad => pad.Name, Smd smd => smd.Name, _ => null };
            if (current is null)
                return;
            editor.RequestTextInput("NAME", $"New name of pad {current}:", current, newName =>
            {
                newName = newName.Trim();
                if (newName.Length == 0 || newName == current)
                    return;
                if (editor.Sheet.Pads.Any(o => o.Name == newName) || editor.Sheet.Smds.Any(o => o.Name == newName))
                {
                    editor.Message = $"There is already a pad {newName}.";
                    editor.NotifyChanged();
                    return;
                }
                editor.Checkpoint();
                if (contact is Pad pad)
                    pad.Name = newName;
                else if (contact is Smd smd)
                    smd.Name = newName;
                editor.Sheet.Modified = true;
                editor.NotifyChanged();
            });
        }));
}

/// <summary>PAD, SMD, HOLE: the contact follows the mouse; a click places it (numbered 1, 2, 3...), the right button turns it.</summary>
public sealed class ContactTool(Editor editor, ContactKind kind, string? name) : ITool
{
    private Point _at;
    private string? _name = name;

    public string Prompt => kind == ContactKind.Hole
        ? "HOLE: left-click to place. Esc ends."
        : $"{kind.ToString().ToUpperInvariant()} {_name ?? editor.Sheet.NextPadName()}: left-click to place, right-click to turn. Esc ends.";

    public bool SnapToGrid => true;
    public IReadOnlyList<Wire> Preview => Array.Empty<Wire>();

    public Graphics? PreviewShapes
    {
        get
        {
            var options = editor.PadOptions;
            return kind switch
            {
                ContactKind.Pad => Package.Draw(new Graphics(), [options.NewPad(_name ?? editor.Sheet.NextPadName(), _at)], [], [], names: true),
                ContactKind.Smd => Package.Draw(new Graphics(), [], [options.NewSmd(_name ?? editor.Sheet.NextPadName(), _at)], [], names: true),
                _ => Package.Draw(new Graphics(), [], [], [options.NewHole(_at)], names: false),
            };
        }
    }

    public void Click(Point p, double pickRadius, int clickCount)
    {
        editor.Checkpoint();
        CommandExecutor.AddContact(editor, kind, _name, p);
        _name = null;
        editor.NotifyChanged();
    }

    public void Move(Point p) => _at = p;

    public void RightClick(Point p)
    {
        editor.PadOptions.Rotation = new Rotation(GeometryMath.NormalizeAngle(editor.PadOptions.Rotation.Angle + 90));
        editor.NotifyChanged();
    }

    public void Cancel() => editor.SetTool(null);
}
