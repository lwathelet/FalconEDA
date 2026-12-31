using System.Globalization;
using FalconEDA.Core;

namespace FalconEDA.Commands;

/// <summary>One property INFO shows: its value, the choices when it has a fixed set, and how to change it (null: read-only).</summary>
public sealed record InfoField(string Name, string Value, IReadOnlyList<string>? Choices = null, Action<string>? Apply = null);

/// <summary>What INFO shows about an object: a title and its properties.</summary>
public sealed record ObjectInfo(string Title, IReadOnlyList<InfoField> Fields);

public static partial class CommandExecutor
{
    // INFO: click an object (or INFO R1 for a part) to see and change its properties.
    private static string InfoCommand(Editor editor, Command command)
    {
        if (command.Arguments is [var name])
        {
            var part = FindPart(editor, ArgumentText(name));
            var instance = editor.Sheet.Instances.FirstOrDefault(i => i.Part == part.Name);
            editor.RequestInfo(PartInfo(editor, part, instance));
            return "";
        }
        return StartTool(editor, new ClickTool(editor, "INFO: left-click an object to see its properties. Esc ends.", false, (p, radius) =>
        {
            if (InfoAt(editor, p, radius) is { } info)
                editor.RequestInfo(info);
        }));
    }

    private static string Mm(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);

    private static double ParseMm(string text) =>
        double.TryParse(text.Replace(',', '.').Replace("mm", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0
            ? v : throw new CommandException($"{text} is not a length in mm.");

    private static string PointText(Point p) => $"({Mm(p.X)} {Mm(p.Y)}) mm";

    /// <summary>The properties of what is under <paramref name="p"/>: a pin or pad, a text, a label, a line or shape, a net, a part.</summary>
    public static ObjectInfo? InfoAt(Editor editor, Point p, double radius)
    {
        var sheet = editor.Sheet;
        var layers = editor.Schematic.Layers.Select(l => l.ToString()).ToList();
        int LayerOf(string text) => int.Parse(text.Split(' ')[0], CultureInfo.InvariantCulture);
        string LayerText(int number) => editor.Schematic.Layers.FirstOrDefault(l => l.Number == number)?.ToString() ?? number.ToString(CultureInfo.InvariantCulture);
        void Changed() => sheet.Modified = true;

        if (sheet.SymbolPinAt(p, radius) is { } pin)
        {
            return new ObjectInfo($"Pin {pin.Name}",
            [
                new("Name", pin.Name, null, v => { pin.Name = v; Changed(); }),
                new("Position", PointText(pin.Position)),
                new("Direction", pin.Direction, PinOptions.Directions, v => { pin.Direction = v; Changed(); }),
                new("Function", PinOptions.Name(pin.Function), PinOptions.Functions, v => { pin.Function = (PinFunction)Array.IndexOf(PinOptions.Functions, v); Changed(); }),
                new("Length", PinOptions.Name(pin.Length), PinOptions.Lengths, v => { pin.Length = (PinLength)Array.IndexOf(PinOptions.Lengths, v); Changed(); }),
                new("Visible", PinOptions.Name(pin.Visible), PinOptions.Visibles, v => { pin.Visible = (PinVisible)Array.IndexOf(PinOptions.Visibles, v); Changed(); }),
                new("Swap level", pin.SwapLevel.ToString(CultureInfo.InvariantCulture), null, v => { pin.SwapLevel = int.Parse(v, CultureInfo.InvariantCulture); Changed(); }),
                new("Angle", pin.Rotation.ToString()),
            ]);
        }
        switch (sheet.ContactAt(p, radius))
        {
            case Pad pad:
                return new ObjectInfo($"Pad {pad.Name}",
                [
                    new("Name", pad.Name, null, v => { pad.Name = v; Changed(); }),
                    new("Position", PointText(pad.Position)),
                    new("Drill (mm)", Mm(pad.Drill), null, v => { pad.Drill = ParseMm(v); Changed(); }),
                    new("Diameter (mm, 0 auto)", Mm(pad.Diameter), null, v => { pad.Diameter = ParseMm(v); Changed(); }),
                    new("Shape", PadOptions.Name(pad.Shape), PadOptions.Shapes, v => { pad.Shape = (PadShape)Array.IndexOf(PadOptions.Shapes, v); Changed(); }),
                    new("Angle", pad.Rotation.ToString()),
                ]);
            case Smd smd:
                return new ObjectInfo($"SMD {smd.Name}",
                [
                    new("Name", smd.Name, null, v => { smd.Name = v; Changed(); }),
                    new("Position", PointText(smd.Position)),
                    new("Width (mm)", Mm(smd.Width), null, v => { smd.Width = ParseMm(v); Changed(); }),
                    new("Height (mm)", Mm(smd.Height), null, v => { smd.Height = ParseMm(v); Changed(); }),
                    new("Roundness %", smd.Roundness.ToString(CultureInfo.InvariantCulture), null, v => { smd.Roundness = Math.Clamp(int.Parse(v, CultureInfo.InvariantCulture), 0, 100); Changed(); }),
                    new("Layer", smd.Layer == 16 ? "16 Bottom" : "1 Top", ["1 Top", "16 Bottom"], v => { smd.Layer = v.StartsWith("16") ? 16 : 1; Changed(); }),
                    new("Angle", smd.Rotation.ToString()),
                ]);
            case Hole hole:
                return new ObjectInfo("Hole",
                [
                    new("Position", PointText(hole.Position)),
                    new("Drill (mm)", Mm(hole.Drill), null, v => { hole.Drill = ParseMm(v); Changed(); }),
                ]);
        }

        switch (sheet.TextAt(p, radius))
        {
            case Label label:
            {
                var net = sheet.Nets.Concat(sheet.Busses).First(n => n.Labels.Contains(label));
                return new ObjectInfo($"Label of {net.Name}",
                [
                    new("Net", net.Name),
                    new("Position", PointText(label.Position)),
                    new("Size (mm)", Mm(label.Size), null, v => { label.Size = ParseMm(v); Changed(); }),
                    new("Xref", label.Xref ? "on" : "off", ["on", "off"], v => { label.Xref = v == "on"; Changed(); }),
                    new("Font", label.Font, ["vector", "proportional", "fixed"], v => { label.Font = v; Changed(); }),
                    new("Ratio %", label.Ratio.ToString(CultureInfo.InvariantCulture), null, v => { label.Ratio = int.Parse(v, CultureInfo.InvariantCulture); Changed(); }),
                    new("Layer", LayerText(label.Layer)),
                ]);
            }
            case PlacedAttribute attribute:
            {
                var owner = sheet.Instances.First(i => i.Attributes.Contains(attribute));
                return new ObjectInfo($"{attribute.Name} of {owner.Part}",
                [
                    new("Size (mm)", Mm(attribute.Size), null, v => { attribute.Size = ParseMm(v); Changed(); }),
                    new("Display", attribute.Display.ToString().ToLowerInvariant(), ["off", "value", "name", "both"],
                        v => { attribute.Display = Enum.Parse<AttributeDisplay>(v, ignoreCase: true); Changed(); }),
                    new("Font", attribute.Font, ["vector", "proportional", "fixed"], v => { attribute.Font = v; Changed(); }),
                    new("Ratio %", attribute.Ratio.ToString(CultureInfo.InvariantCulture), null, v => { attribute.Ratio = int.Parse(v, CultureInfo.InvariantCulture); Changed(); }),
                    new("Layer", LayerText(attribute.Layer)),
                ]);
            }
        }

        switch (sheet.PlainShapeAt(p, radius))
        {
            case Text text:
                return new ObjectInfo("Text",
                [
                    new("Text", text.Value, null, v => { text.Value = v; Changed(); }),
                    new("Position", PointText(text.Position)),
                    new("Size (mm)", Mm(text.Size), null, v => { text.Size = ParseMm(v); Changed(); }),
                    new("Layer", LayerText(text.Layer), layers, v => { text.Layer = LayerOf(v); Changed(); }),
                    new("Font", text.Font, ["vector", "proportional", "fixed"], v => { text.Font = v; Changed(); }),
                    new("Ratio %", text.Ratio.ToString(CultureInfo.InvariantCulture), null, v => { text.Ratio = int.Parse(v, CultureInfo.InvariantCulture); Changed(); }),
                    new("Align", AlignNames.FirstOrDefault(a => Align.Parse(a) == text.Align) ?? "bottom-left", AlignNames, v => { text.Align = Align.Parse(v); Changed(); }),
                    new("Angle", text.Rotation.ToString()),
                ]);
        }

        if (sheet.FindNearest(p, radius) is { } wire)
        {
            var net = sheet.Nets.FirstOrDefault(n => n.Wires.Contains(wire));
            var fields = new List<InfoField>();
            if (net is not null)
            {
                var classes = editor.Schematic.NetClasses.Select(c => c.ToString()).ToList();
                fields.Add(new("Net", net.Name, null, v => { if (v != net.Name) editor.Schematic.RenameNet(net.Name, v, null); }));
                fields.Add(new("Class", editor.Schematic.NetClasses.FirstOrDefault(c => c.Number == net.Class)?.ToString() ?? net.Class.ToString(CultureInfo.InvariantCulture),
                    classes, v => { net.Class = int.Parse(v.Split(' ')[0], CultureInfo.InvariantCulture); Changed(); }));
                fields.Add(new("Pins", string.Join(", ", editor.Schematic.Sheets.SelectMany(s => s.Nets).Where(n => n.Name == net.Name).SelectMany(n => n.PinRefs).Select(r => $"{r.Part}.{r.Pin}").Distinct())));
            }
            fields.Add(new("From", PointText(wire.From)));
            fields.Add(new("To", PointText(wire.To)));
            fields.Add(new("Width (mm)", Mm(wire.Width), null, v => { wire.Width = ParseMm(v); Changed(); }));
            fields.Add(new("Style", wire.Style, LineStylesForChange, v => { wire.Style = v; Changed(); }));
            if (net is null)
                fields.Add(new("Layer", LayerText(wire.Layer), layers, v => { wire.Layer = LayerOf(v); Changed(); }));
            if (wire.Curve != 0)
                fields.Add(new("Curve", $"{wire.Curve:0.##}°"));
            return new ObjectInfo(net is null ? "Line" : $"Net {net.Name}", fields);
        }

        switch (sheet.PlainShapeAt(p, radius))
        {
            case Circle circle:
                return new ObjectInfo("Circle",
                [
                    new("Centre", PointText(circle.Center)),
                    new("Radius (mm)", Mm(circle.Radius)),
                    new("Width (mm, 0 filled)", Mm(circle.Width), null, v => { circle.Width = ParseMm(v); Changed(); }),
                    new("Layer", LayerText(circle.Layer), layers, v => { circle.Layer = LayerOf(v); Changed(); }),
                ]);
            case Rectangle rectangle:
                return new ObjectInfo("Rectangle",
                [
                    new("Corners", $"{PointText(rectangle.Min)} to {PointText(rectangle.Max)}"),
                    new("Layer", LayerText(rectangle.Layer), layers, v => { rectangle.Layer = LayerOf(v); Changed(); }),
                ]);
            case Dimension d:
                return new ObjectInfo("Dimension",
                [
                    new("Measured", d.Label()),
                    new("Type", Dimension.TypeName(d.Type), ["parallel", "horizontal", "vertical", "radius", "diameter", "angle", "leader"],
                        v => { d.Type = Dimension.ParseType(v); d.Normalize(); Changed(); }),
                    new("Unit", d.Unit, ["mm", "mil", "inch", "mic"], v => { d.Unit = v; Changed(); }),
                    new("Precision", d.Precision.ToString(CultureInfo.InvariantCulture), null, v => { d.Precision = Math.Clamp(int.Parse(v, CultureInfo.InvariantCulture), 0, 6); Changed(); }),
                    new("Show unit", d.ShowUnit ? "yes" : "no", ["yes", "no"], v => { d.ShowUnit = v == "yes"; Changed(); }),
                    new("Text size (mm)", Mm(d.TextSize), null, v => { d.TextSize = ParseMm(v); Changed(); }),
                    new("Width (mm)", Mm(d.Width), null, v => { d.Width = ParseMm(v); Changed(); }),
                    new("Extension width (mm, 0 as the line)", Mm(d.ExtWidth), null, v => { d.ExtWidth = ParseMm(v); Changed(); }),
                    new("Extension past the line (mm)", Mm(d.ExtLength), null, v => { d.ExtLength = ParseMm(v); Changed(); }),
                    new("Gap at the points (mm)", Mm(d.ExtOffset), null, v => { d.ExtOffset = ParseMm(v); Changed(); }),
                    new("Layer", LayerText(d.Layer), layers, v => { d.Layer = LayerOf(v); Changed(); }),
                ]);
            case Polygon polygon:
                return new ObjectInfo("Polygon",
                [
                    new("Corners", polygon.Vertices.Count.ToString(CultureInfo.InvariantCulture)),
                    new("Width (mm)", Mm(polygon.Width), null, v => { polygon.Width = ParseMm(v); Changed(); }),
                    new("Layer", LayerText(polygon.Layer), layers, v => { polygon.Layer = LayerOf(v); Changed(); }),
                ]);
        }

        return sheet.InstanceAt(p, radius) is { } instance && editor.Schematic.Parts.TryGetValue(instance.Part, out var found)
            ? PartInfo(editor, found, instance)
            : null;
    }

    private static ObjectInfo PartInfo(Editor editor, Part part, Instance? instance)
    {
        var schematic = editor.Schematic;
        var library = schematic.Libraries.GetValueOrDefault(part.LibraryKey);
        var device = DeviceOf(schematic, part);
        var deviceSet = library?.DeviceSets.GetValueOrDefault(part.DeviceSet);
        // A rename and a new value in one go: the value goes to the part under its new name.
        var current = part.Name;
        var fields = new List<InfoField>
        {
            new("Name", part.Name, null, v =>
            {
                if (v == current)
                    return;
                if (schematic.Parts.ContainsKey(v))
                    throw new CommandException($"There is already a part called {v}.");
                schematic.RenamePart(current, v);
                current = v;
            }),
            new("Value", schematic.ValueOf(part), null, v =>
            {
                if (v != schematic.ValueOf(schematic.Parts[current]))
                {
                    schematic.Parts[current] = schematic.Parts[current].WithValue(v);
                    schematic.PartsModified = true;
                }
            }),
            new("Device", $"{part.DeviceSet}{part.Device}"),
            new("Package", device?.Package is { Length: > 0 } package ? package : "(none)"),
            new("Technology", part.Technology.Length == 0 ? "''" : part.Technology),
            new("Library", library?.Name ?? part.LibraryKey),
            new("Gates", deviceSet is null ? "" : string.Join(", ", deviceSet.Gates.Keys)),
        };
        if (instance is not null)
        {
            fields.Add(new("Position", PointText(instance.Position)));
            fields.Add(new("Angle", instance.Rotation.ToString()));
        }
        foreach (var (name, value) in part.Attributes)
            fields.Add(new($"Attribute {name}", value));
        return new ObjectInfo($"Part {part.Name}", fields);
    }

    /// <summary>Applies the fields INFO's window changed, as one step to undo.</summary>
    public static string ApplyInfo(Editor editor, IReadOnlyList<(InfoField Field, string Value)> changes)
    {
        var real = changes.Where(c => c.Field.Apply is not null && c.Value != c.Field.Value).ToList();
        if (real.Count == 0)
            return "Nothing changed";
        editor.Checkpoint(allSheets: true);
        try
        {
            foreach (var (field, value) in real)
                field.Apply!(value.Trim());
        }
        catch (Exception ex) when (ex is CommandException or FormatException or ArgumentException or OverflowException)
        {
            editor.RevertCheckpoint();
            throw new CommandException(ex.Message);
        }
        editor.Sheet.Modified = true;
        editor.NotifyChanged();
        return $"{string.Join(", ", real.Select(c => c.Field.Name))} changed";
    }
}
