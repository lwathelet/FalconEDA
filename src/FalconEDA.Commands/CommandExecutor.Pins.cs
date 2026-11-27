using System.Globalization;
using FalconEDA.Core;

namespace FalconEDA.Commands;

/// <summary>The pin options used by PIN for new pins and changed with CHANGE, as Eagle's parameter toolbar.</summary>
public sealed class PinOptions
{
    public static readonly string[] Directions = ["nc", "in", "out", "io", "oc", "pwr", "pas", "hiz", "sup"];
    public static readonly string[] Functions = ["none", "dot", "clk", "dotclk"];
    public static readonly string[] Lengths = ["point", "short", "middle", "long"];
    public static readonly string[] Visibles = ["off", "pad", "pin", "both"];

    public string Direction { get; set; } = "io";
    public PinFunction Function { get; set; }
    public PinLength Length { get; set; } = PinLength.Long;
    public PinVisible Visible { get; set; } = PinVisible.Both;
    public int SwapLevel { get; set; }
    public Rotation Rotation { get; set; }

    public static string Name(PinFunction f) => Functions[(int)f];
    public static string Name(PinLength l) => Lengths[(int)l];
    public static string Name(PinVisible v) => Visibles[(int)v];

    /// <summary>Reads one PIN or CHANGE word into these options; false when it is none of them.</summary>
    public bool Apply(string word)
    {
        var w = word.ToLowerInvariant();
        if (Directions.Contains(w))
            Direction = w;
        else if (Functions.Contains(w))
            Function = (PinFunction)Array.IndexOf(Functions, w);
        else if (Lengths.Contains(w))
            Length = (PinLength)Array.IndexOf(Lengths, w);
        else if (Visibles.Contains(w))
            Visible = (PinVisible)Array.IndexOf(Visibles, w);
        else if (w.Length > 1 && w[0] == 'r' && double.TryParse(w[1..], NumberStyles.Float, CultureInfo.InvariantCulture, out var angle))
            Rotation = new Rotation(GeometryMath.NormalizeAngle(Math.Round(angle / 90) * 90));
        else
            return false;
        return true;
    }

    public Pin NewPin(string name, Point position) => new()
    {
        Name = name,
        Position = position,
        Rotation = Rotation,
        Direction = Direction,
        Function = Function,
        Length = Length,
        Visible = Visible,
        SwapLevel = SwapLevel,
    };
}

public static partial class CommandExecutor
{
    private static void RequireSymbol(Editor editor, string command)
    {
        if (!editor.Sheet.IsSymbol)
            throw new CommandException($"{command} works in the symbol editor (open a library, then a symbol).");
    }

    // PIN ['name'] [direction] [function] [length] [visible] [swaplevel] [R90] [(x y)...], as in Eagle.
    // Without coordinates the pin follows the mouse; a click places it, the right button turns it.
    private static string PinCommand(Editor editor, Command command)
    {
        RequireSymbol(editor, "PIN");
        var options = editor.PinOptions;
        string? name = null;
        var points = new List<Point>();
        foreach (var argument in command.Arguments)
        {
            switch (argument)
            {
                case TextArgument text:
                    name = text.Value;
                    break;
                case NumberArgument number:
                    options.SwapLevel = (int)number.Value;
                    break;
                case CoordinateArgument c:
                    points.Add(ToMm(editor, c.Value));
                    break;
                case WordArgument word when !options.Apply(word.Value):
                    name = word.Value;
                    break;
            }
        }

        if (points.Count == 0)
            return StartTool(editor, new PinTool(editor, name));

        editor.Checkpoint();
        foreach (var point in points)
        {
            editor.Sheet.SymbolPins.Add(options.NewPin(UniquePinName(editor, name), point));
            name = null;
        }
        editor.Sheet.Modified = true;
        editor.NotifyChanged();
        return $"{points.Count} pin(s) placed";
    }

    /// <summary>
    /// Adds a symbol made from a pinout (pinout from a picture): a body with the pins on the sides of the drawing,
    /// &gt;NAME and &gt;VALUE, as one step to undo. A symbol that already has a drawing gets it to the right.
    /// Returns what was done.
    /// </summary>
    public static string AddPinout(Editor editor, IReadOnlyList<PinoutPin> pinout)
    {
        RequireSymbol(editor, "Pinout");
        var (pins, drawing) = Pinout.MakeSymbol(pinout);
        var sheet = editor.Sheet;
        var offset = new Point(0, 0);
        if (SheetView.Build(editor.Schematic, editor.SheetIndex).Bounds() is { } used && (sheet.SymbolPins.Count > 0 || sheet.Plain.Wires.Count > 0))
        {
            var made = SheetView.OfGraphics(drawing).Bounds()!.Value;
            offset = new Point(Math.Ceiling((used.Max.X - made.Min.X + 15.24) / 2.54) * 2.54, 0);
        }
        editor.Checkpoint();
        foreach (var wire in drawing.Wires)
        {
            wire.From += offset;
            wire.To += offset;
            sheet.Plain.Wires.Add(wire);
        }
        foreach (var text in drawing.Texts)
        {
            text.Position += offset;
            sheet.Plain.Texts.Add(text);
        }
        foreach (var pin in pins)
        {
            pin.Position += offset;
            if (sheet.SymbolPins.Any(p => p.Name == pin.Name))
                pin.Name = sheet.NextPinName();
            sheet.SymbolPins.Add(pin);
        }
        sheet.Modified = true;
        editor.NotifyChanged();
        return $"{pins.Count} pins placed from the pinout; the device's Connect can link them to the pads by number (From pinout).";
    }

    internal static string UniquePinName(Editor editor, string? wanted) =>
        wanted is { Length: > 0 } && !editor.Sheet.SymbolPins.Any(p => p.Name == wanted) ? wanted : editor.Sheet.NextPinName();

    // CHANGE DIRECTION|FUNCTION|LENGTH|VISIBLE|SWAPLEVEL value: the pins of the group, or the pins clicked next;
    // also what new pins get. CHANGE SIZE n: the size of the texts of the group, or texts clicked.
    private static string? ChangeSymbol(Editor editor, string property, string value)
    {
        var options = editor.PinOptions;
        Action<Pin>? change = property switch
        {
            "DIRECTION" when PinOptions.Directions.Contains(value.ToLowerInvariant()) => pin => pin.Direction = value.ToLowerInvariant(),
            "FUNCTION" when PinOptions.Functions.Contains(value.ToLowerInvariant()) => pin => pin.Function = (PinFunction)Array.IndexOf(PinOptions.Functions, value.ToLowerInvariant()),
            "LENGTH" when PinOptions.Lengths.Contains(value.ToLowerInvariant()) => pin => pin.Length = (PinLength)Array.IndexOf(PinOptions.Lengths, value.ToLowerInvariant()),
            "VISIBLE" when PinOptions.Visibles.Contains(value.ToLowerInvariant()) => pin => pin.Visible = (PinVisible)Array.IndexOf(PinOptions.Visibles, value.ToLowerInvariant()),
            "SWAPLEVEL" when int.TryParse(value, out var level) => pin => pin.SwapLevel = level,
            _ => null,
        };
        if (change is null)
        {
            return property is "DIRECTION" or "FUNCTION" or "LENGTH" or "VISIBLE" or "SWAPLEVEL"
                ? throw new CommandException($"CHANGE {property}: {value} is not a valid value.")
                : null;
        }

        // New pins get it too.
        if (property == "SWAPLEVEL")
            options.SwapLevel = int.Parse(value, CultureInfo.InvariantCulture);
        else
            options.Apply(value);

        void Apply(IEnumerable<Pin> pins)
        {
            editor.Checkpoint();
            foreach (var pin in pins)
                change(pin);
            editor.Sheet.Modified = true;
            editor.NotifyChanged();
        }
        if (editor.Selection.SymbolPins.Count > 0)
        {
            Apply(editor.Selection.SymbolPins);
            return $"{property} {value} for {editor.Selection.SymbolPins.Count} pin(s)";
        }
        return StartTool(editor, new ClickTool(editor, $"CHANGE {property} {value}: left-click pins. Esc ends.", false, (p, radius) =>
        {
            if (editor.Sheet.SymbolPinAt(p, radius) is { } pin)
                Apply([pin]);
        }));
    }

    // NAME in the symbol editor: click a pin to give it another name.
    private static string NamePin(Editor editor) =>
        StartTool(editor, new ClickTool(editor, "NAME: left-click a pin to rename it. Esc ends.", false, (p, radius) =>
        {
            if (editor.Sheet.SymbolPinAt(p, radius) is not { } pin)
                return;
            editor.RequestTextInput("NAME", $"New name of pin {pin.Name}:", pin.Name, newName =>
            {
                newName = newName.Trim();
                if (newName.Length == 0 || newName == pin.Name)
                    return;
                if (editor.Sheet.SymbolPins.Any(o => o != pin && o.Name == newName))
                {
                    editor.Message = $"There is already a pin {newName}; pins sharing a name are written NAME@1, NAME@2.";
                    editor.NotifyChanged();
                    return;
                }
                editor.Checkpoint();
                pin.Name = newName;
                editor.Sheet.Modified = true;
                editor.NotifyChanged();
            });
        }));
}

/// <summary>PIN: the pin follows the mouse; a click places it (named P$1, P$2... unless named), the right button turns it.</summary>
public sealed class PinTool(Editor editor, string? name) : ITool
{
    private Point _at;
    private string? _name = name;

    public string Prompt => $"PIN {_name ?? editor.Sheet.NextPinName()}: left-click to place, right-click to turn. Esc ends.";
    public bool SnapToGrid => true;

    public IReadOnlyList<Wire> Preview
    {
        get
        {
            var pin = editor.PinOptions.NewPin("", _at);
            var end = _at + Point.Direction(pin.Rotation.Angle) * Math.Max(pin.LengthMm, 0.5);
            return [new Wire { From = _at, To = end, Width = 0.1524, Layer = Sheet.SymbolLayer }];
        }
    }

    public void Click(Point p, double pickRadius, int clickCount)
    {
        editor.Checkpoint();
        editor.Sheet.SymbolPins.Add(editor.PinOptions.NewPin(CommandExecutor.UniquePinName(editor, _name), p));
        _name = null;
        editor.Sheet.Modified = true;
        editor.NotifyChanged();
    }

    public void Move(Point p) => _at = p;

    public void RightClick(Point p)
    {
        editor.PinOptions.Rotation = new Rotation(GeometryMath.NormalizeAngle(editor.PinOptions.Rotation.Angle + 90));
        editor.NotifyChanged();
    }

    public void Cancel() => editor.SetTool(null);
}
