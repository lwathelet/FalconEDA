using System.Globalization;
using FalconEDA.Core;

namespace FalconEDA.Commands;

/// <summary>
/// CHANGE property value, as Eagle's: with a group, every object of the group the property applies to changes;
/// without one, the objects clicked next change. Numbers are in the grid's unit.
/// <list type="bullet">
/// <item>LAYER, WIDTH, STYLE: lines, arcs, circles, polygons, rectangles, texts (LAYER and WIDTH as they apply).</item>
/// <item>SIZE, TEXT, ALIGN: texts; SIZE also net labels and part texts.</item>
/// <item>CLASS: nets. XREF ON|OFF: labels. DISPLAY OFF|VALUE|NAME|BOTH: part texts.</item>
/// <item>PACKAGE, TECHNOLOGY: parts (the package variant and technology of their device).</item>
/// </list>
/// BOM, DNP and the pin and pad properties of the library editors are handled with the rest of CHANGE.
/// </summary>
public static partial class CommandExecutor
{
    public static readonly string[] LineStylesForChange = ["continuous", "longdash", "shortdash", "dashdot"];

    public static readonly string[] AlignNames =
        ["bottom-left", "bottom-center", "bottom-right", "center-left", "center", "center-right", "top-left", "top-center", "top-right"];

    // Returns null when the property is not one of these.
    private static string? ChangeGeneral(Editor editor, IReadOnlyList<Argument> arguments)
    {
        if (arguments is not [WordArgument { Value: var p }, ..])
            return null;
        var property = p.ToUpperInvariant();
        var value = arguments.Count > 1 ? arguments[1] : null;
        var unit = editor.Grid.Unit.ToMm();
        var sheet = editor.Sheet;

        double Length()
        {
            if (value is NumberArgument { Value: > 0 } n)
                return n.Value * unit;
            throw new CommandException($"CHANGE {property}: a value above 0 is needed (in {editor.Grid.Unit.Name()}).");
        }

        string Word(IEnumerable<string> allowed)
        {
            var word = value is null ? "" : ArgumentText(value).ToLowerInvariant();
            return allowed.Contains(word)
                ? word
                : throw new CommandException($"CHANGE {property}: use {string.Join(", ", allowed.Select(a => a.ToUpperInvariant()))}.");
        }

        switch (property)
        {
            case "LAYER":
            {
                var layer = LayerNumber(editor, value);
                return Apply(editor, $"LAYER {layer}",
                    GroupDrawing(editor),
                    (at, r) => sheet.PlainShapeAt(at, r) ?? (object?)sheet.Wires.FirstOrDefault(w => w.DistanceTo(at) <= r),
                    o =>
                    {
                        switch (o)
                        {
                            case Wire w: w.Layer = layer; break;
                            case Circle c: c.Layer = layer; break;
                            case Polygon g: g.Layer = layer; break;
                            case Rectangle rect: rect.Layer = layer; break;
                            case Text t: t.Layer = layer; break;
                            case Dimension d: d.Layer = layer; break;
                            default: return false;
                        }
                        return true;
                    });
            }
            case "WIDTH":
            {
                var width = Length();
                return Apply(editor, $"WIDTH {FormatMm(width)}",
                    editor.Selection.Wires.Cast<object>().Concat(editor.Selection.Shapes),
                    (at, r) => (object?)sheet.FindNearest(at, r) ?? sheet.PlainShapeAt(at, r),
                    o =>
                    {
                        switch (o)
                        {
                            case Wire w: w.Width = width; break;
                            case Circle c: c.Width = width; break;
                            case Polygon g: g.Width = width; break;
                            case Dimension d: d.Width = width; break;
                            default: return false;
                        }
                        return true;
                    });
            }
            case "STYLE":
            {
                var style = Word(LineStylesForChange);
                return Apply(editor, $"STYLE {style}", editor.Selection.Wires.Cast<object>(), (at, r) => sheet.FindNearest(at, r),
                    o => o is Wire w && Set(() => w.Style = style));
            }
            case "SIZE":
            {
                var size = Length();
                return Apply(editor, $"SIZE {FormatMm(size)}",
                    editor.Selection.Shapes.Where(s => s is Text or Dimension).Concat(editor.Selection.Labels).Concat(editor.Selection.Attributes),
                    (at, r) => sheet.TextAt(at, r) ?? (sheet.PlainShapeAt(at, r) is { } shape and (Text or Dimension) ? shape : null),
                    o =>
                    {
                        switch (o)
                        {
                            case Text t: t.Size = size; break;
                            case Dimension d: d.TextSize = size; break;
                            case Label l: l.Size = size; break;
                            case PlacedAttribute a: a.Size = size; break;
                            default: return false;
                        }
                        return true;
                    });
            }
            case "FONT":
            case "RATIO":
            {
                var isFont = property == "FONT";
                var font = isFont ? Word(["vector", "proportional", "fixed"]) : "";
                var ratio = isFont ? 0 : value is NumberArgument { Value: >= 0 and <= 31 } r
                    ? (int)r.Value
                    : throw new CommandException("CHANGE RATIO: use 0 to 31 (% of the text size).");
                return Apply(editor, isFont ? $"FONT {font}" : $"RATIO {ratio}",
                    editor.Selection.Shapes.OfType<Text>().Cast<object>().Concat(editor.Selection.Labels).Concat(editor.Selection.Attributes),
                    (at, r) => sheet.TextAt(at, r) ?? sheet.PlainShapeAt(at, r) as Text,
                    o =>
                    {
                        switch (o)
                        {
                            case Text t: if (isFont) t.Font = font; else t.Ratio = ratio; break;
                            case Label l: if (isFont) l.Font = font; else l.Ratio = ratio; break;
                            case PlacedAttribute a: if (isFont) a.Font = font; else a.Ratio = ratio; break;
                            default: return false;
                        }
                        return true;
                    });
            }
            case "TEXT":
            {
                if (value is null)
                {
                    // Without a text: click a text, then type its new text.
                    return StartTool(editor, new ClickTool(editor, "CHANGE TEXT: left-click a text to edit it. Esc ends.", false, (at, r) =>
                    {
                        if (sheet.PlainShapeAt(at, r) is not Text text)
                            return;
                        editor.RequestTextInput("CHANGE TEXT", "Text:", text.Value, typed =>
                        {
                            editor.Checkpoint();
                            text.Value = typed;
                            sheet.Modified = true;
                            editor.NotifyChanged();
                        });
                    }));
                }
                var newText = ArgumentText(value);
                return Apply(editor, $"TEXT '{newText}'", editor.Selection.Shapes.OfType<Text>(), (at, r) => sheet.PlainShapeAt(at, r) as Text,
                    o => o is Text t && Set(() => t.Value = newText));
            }
            case "ALIGN":
            {
                var align = Align.Parse(Word(AlignNames));
                return Apply(editor, $"ALIGN {ArgumentText(value!).ToLowerInvariant()}", editor.Selection.Shapes.OfType<Text>(),
                    (at, r) => sheet.PlainShapeAt(at, r) as Text, o => o is Text t && Set(() => t.Align = align));
            }
            case "CLASS":
            {
                if (value is not NumberArgument { Value: var number } || editor.Schematic.NetClasses.All(c => c.Number != (int)number))
                    throw new CommandException($"CHANGE CLASS: use one of the net classes ({string.Join(", ", editor.Schematic.NetClasses)}).");
                var netClass = (int)number;
                var nets = sheet.Nets.Where(n => n.Wires.Any(editor.Selection.Wires.Contains)).Distinct();
                return Apply(editor, $"CLASS {netClass}", nets, (at, r) => sheet.NetAt(at, r), o => o is Net n && Set(() => n.Class = netClass));
            }
            case "XREF":
            {
                var on = Word(["on", "off"]) == "on";
                return Apply(editor, $"XREF {(on ? "ON" : "OFF")}", editor.Selection.Labels, (at, r) => sheet.TextAt(at, r) as Label,
                    o => o is Label l && Set(() => l.Xref = on));
            }
            case "DISPLAY":
            {
                var display = Word(["off", "value", "name", "both"]) switch
                {
                    "off" => AttributeDisplay.Off,
                    "name" => AttributeDisplay.Name,
                    "both" => AttributeDisplay.Both,
                    _ => AttributeDisplay.Value,
                };
                return Apply(editor, $"DISPLAY {display.ToString().ToUpperInvariant()}", editor.Selection.Attributes,
                    (at, r) => sheet.TextAt(at, r) as PlacedAttribute, o => o is PlacedAttribute a && Set(() => a.Display = display));
            }
            case "PACKAGE":
            case "TECHNOLOGY":
                return ChangePartDevice(editor, property, value is null ? null : ArgumentText(value));
            case "DLINE":
            {
                // CHANGE DLINE width [extension width [extension length [gap]]].
                var lengths = arguments.Skip(1).Select(a => a is NumberArgument { Value: >= 0 } n ? n.Value * unit
                    : throw new CommandException("CHANGE DLINE wants the line width, then optionally the extension width, length and gap.")).ToList();
                if (lengths.Count == 0)
                    throw new CommandException("CHANGE DLINE wants the line width, then optionally the extension width, length and gap.");
                var style = editor.DimensionStyle;
                style.Width = lengths[0];
                if (lengths.Count > 1) style.ExtWidth = lengths[1];
                if (lengths.Count > 2) style.ExtLength = lengths[2];
                if (lengths.Count > 3) style.ExtOffset = lengths[3];
                var (w, ew, el, eo) = (style.Width, style.ExtWidth, style.ExtLength, style.ExtOffset);
                return Apply(editor, "DLINE " + string.Join(" ", lengths.Select(FormatMm)), editor.Selection.Shapes.OfType<Dimension>(),
                    (at, r) => sheet.PlainShapeAt(at, r) as Dimension,
                    o => o is Dimension d && Set(() => (d.Width, d.ExtWidth, d.ExtLength, d.ExtOffset) = (w, ew, el, eo)));
            }
            case "DUNIT":
            {
                // CHANGE DUNIT unit [ON|OFF [precision]].
                var words = arguments.Skip(1).Select(a => a is NumberArgument n ? n.Value.ToString(CultureInfo.InvariantCulture) : ArgumentText(a)).ToList();
                var style = editor.DimensionStyle;
                style.Unit = words.FirstOrDefault()?.ToLowerInvariant() switch
                {
                    "mm" or "mil" or "mic" => words[0].ToLowerInvariant(),
                    "inch" or "in" => "inch",
                    _ => throw new CommandException("CHANGE DUNIT wants MM, MIL, INCH or MIC, then optionally ON or OFF and the decimals."),
                };
                if (words.Count > 1) style.ShowUnit = words[1].ToUpperInvariant() is "ON" or "YES" or "1";
                if (words.Count > 2 && int.TryParse(words[2], out var n)) style.Precision = Math.Clamp(n, 0, 6);
                var (u, show, precision) = (style.Unit, style.ShowUnit, style.Precision);
                return Apply(editor, $"DUNIT {u}", editor.Selection.Shapes.OfType<Dimension>(), (at, r) => sheet.PlainShapeAt(at, r) as Dimension,
                    o => o is Dimension d && Set(() => (d.Unit, d.ShowUnit, d.Precision) = (u, show, precision)));
            }
            default:
                return null;
        }
    }

    private static bool Set(Action change)
    {
        change();
        return true;
    }

    private static string FormatMm(double mm) => $"{mm.ToString("0.####", CultureInfo.InvariantCulture)} mm";

    // Lines and shapes of the group (net wires do not change layer).
    private static IEnumerable<object> GroupDrawing(Editor editor) =>
        editor.Selection.WholeWires.Where(editor.Sheet.Wires.Contains).Cast<object>().Concat(editor.Selection.Shapes);

    private static int LayerNumber(Editor editor, Argument? value)
    {
        var layers = editor.Schematic.Layers;
        Layer? layer = value switch
        {
            NumberArgument n => layers.FirstOrDefault(l => l.Number == (int)n.Value),
            null => null,
            _ => layers.FirstOrDefault(l => l.Name.Equals(ArgumentText(value), StringComparison.OrdinalIgnoreCase)),
        };
        return layer?.Number ?? throw new CommandException("CHANGE LAYER: give a layer by number or name, e.g. CHANGE LAYER 94 or CHANGE LAYER Symbols.");
    }

    /// <summary>
    /// Changes the group's objects, or starts a tool changing each object clicked. <paramref name="change"/>
    /// returns false for objects the property does not apply to.
    /// </summary>
    private static string Apply<T>(Editor editor, string shown, IEnumerable<T> group, Func<Point, double, T?> pick, Func<T, bool> change)
        where T : class
    {
        bool Run(IEnumerable<T> items)
        {
            var list = items.ToList();
            if (list.Count == 0)
                return false;
            editor.Checkpoint();
            var changed = list.Count(change);
            if (changed == 0)
            {
                editor.RevertCheckpoint();
                return false;
            }
            editor.Sheet.Modified = true;
            editor.NotifyChanged();
            return true;
        }

        var selected = group.ToList();
        if (selected.Count > 0)
        {
            return Run(selected)
                ? $"CHANGE {shown} for the group"
                : $"CHANGE {shown}: nothing in the group it applies to";
        }
        return StartTool(editor, new ClickTool(editor, $"CHANGE {shown}: left-click the objects to change. Esc ends.", false, (at, radius) =>
        {
            if (pick(at, radius) is { } item)
                Run([item]);
        }));
    }

    // CHANGE PACKAGE 'variant' / CHANGE TECHNOLOGY 'name': the parts clicked (or of the group) use another package
    // variant or technology of their device. Without a name, the choices are offered after the click.
    private static string ChangePartDevice(Editor editor, string property, string? wanted)
    {
        var isPackage = property == "PACKAGE";

        IReadOnlyList<string> Choices(Part part)
        {
            var deviceSet = editor.Schematic.Libraries.GetValueOrDefault(part.LibraryKey)?.DeviceSets.GetValueOrDefault(part.DeviceSet);
            if (deviceSet is null)
                return [];
            if (isPackage)
            {
                // Only variants whose package the schematic's copy of the library has.
                var library = editor.Schematic.Libraries[part.LibraryKey];
                return deviceSet.Devices.Values.Where(d => d.Package.Length == 0 || library.Packages.ContainsKey(d.Package)).Select(d => d.Name).ToList();
            }
            return deviceSet.Devices.GetValueOrDefault(part.Device)?.Technologies.Keys.ToList() ?? [];
        }

        string Change(Part part, string choice)
        {
            if (!Choices(part).Contains(choice))
                throw new CommandException($"{part.Name} has no {(isPackage ? "package variant" : "technology")} '{choice}'; it has: {string.Join(", ", Choices(part).Select(c => c.Length == 0 ? "''" : c))}.");
            var changed = isPackage ? part.WithDevice(choice) : part.WithTechnology(choice);
            editor.Checkpoint();
            editor.Schematic.Parts[part.Name] = changed;
            editor.Schematic.PartsModified = true;
            editor.NotifyChanged();
            return $"{part.Name}: {property} {(choice.Length == 0 ? "''" : choice)}";
        }

        var groupParts = editor.Selection.Instances.Select(i => editor.Schematic.Parts[i.Part]).Distinct().ToList();
        if (wanted is not null && groupParts.Count > 0)
        {
            foreach (var part in groupParts)
                Change(part, wanted);
            return $"CHANGE {property} '{wanted}' for {groupParts.Count} part(s)";
        }

        return StartTool(editor, new PartClickTool(editor, $"CHANGE {property}{(wanted is null ? "" : $" '{wanted}'")}: left-click the parts. Esc ends.", instance =>
        {
            var part = editor.Schematic.Parts[instance.Part];
            try
            {
                if (wanted is not null)
                {
                    editor.Message = Change(part, wanted);
                    editor.NotifyChanged();
                    return;
                }
                var choices = Choices(part);
                if (choices.Count < 2)
                {
                    editor.Message = $"{part.Name} has no other {(isPackage ? "package variant" : "technology")}.";
                    editor.NotifyChanged();
                    return;
                }
                editor.RequestChoice($"CHANGE {property}", $"{(isPackage ? "Package variant" : "Technology")} for {part.Name}:",
                    choices.Select(c => c.Length == 0 ? "''" : c).ToList(),
                    choice =>
                    {
                        editor.Message = Change(editor.Schematic.Parts[part.Name], choice == "''" ? "" : choice);
                        editor.NotifyChanged();
                    });
            }
            catch (CommandException ex)
            {
                editor.Message = "Error: " + ex.Message;
                editor.NotifyChanged();
            }
        }));
    }
}
