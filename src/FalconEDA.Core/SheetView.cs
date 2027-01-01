using System.Globalization;

namespace FalconEDA.Core;

/// <summary>A text ready to draw: placeholders resolved, angle normalised so it reads left-to-right or bottom-to-top.</summary>
public sealed record TextPrimitive(string Value, Point Position, double Size, double Angle, Align Align, int Layer, object? Owner = null,
    string Font = "proportional", int Ratio = 8)
{
    /// <summary>
    /// Whether <paramref name="p"/> is on the text, within <paramref name="margin"/>. The width is estimated
    /// (about 0.68 of the size per character, as on Eagle's screen), which is enough to pick it.
    /// </summary>
    public bool Contains(Point p, double margin)
    {
        var width = Math.Max(1, Overbar.Strip(Value).Length) * Size * 0.68;
        var x0 = Align.H switch { HAlign.Center => -width / 2, HAlign.Right => -width, _ => 0 };
        var y0 = Align.V switch { VAlign.Center => -Size / 2, VAlign.Top => -Size, _ => 0 };

        // Into the text's own direction.
        var d = p - Position;
        var a = -Angle * Math.PI / 180;
        var x = d.X * Math.Cos(a) - d.Y * Math.Sin(a);
        var y = d.X * Math.Sin(a) + d.Y * Math.Cos(a);
        return x >= x0 - margin && x <= x0 + width + margin && y >= y0 - margin && y <= y0 + Size + margin;
    }

    /// <summary>The corners of the text's box (estimated width, as <see cref="Contains"/>), in sheet coordinates.</summary>
    public IReadOnlyList<Point> Corners(double shrink = 0, double perLetter = 0.68)
    {
        var width = Math.Max(1, Overbar.Strip(Value).Split('\n').Max(l => l.Length)) * Size * perLetter;
        var lines = Value.Split('\n').Length;
        var height = Size * (1 + 1.5 * (lines - 1));
        var x0 = Align.H switch { HAlign.Center => -width / 2, HAlign.Right => -width, _ => 0 };
        var y0 = Align.V switch { VAlign.Center => -height / 2, VAlign.Top => -height, _ => 0 };
        var a = Angle * Math.PI / 180;
        Point Turn(double x, double y) => new(Position.X + x * Math.Cos(a) - y * Math.Sin(a), Position.Y + x * Math.Sin(a) + y * Math.Cos(a));
        return
        [
            Turn(x0 + shrink, y0 + shrink), Turn(x0 + width - shrink, y0 + shrink),
            Turn(x0 + width - shrink, y0 + height - shrink), Turn(x0 + shrink, y0 + height - shrink),
        ];
    }
}

/// <summary>
/// Everything visible on one sheet, flattened into sheet coordinates.
/// Symbols are placed, pins drawn, and text placeholders replaced.
/// </summary>
public sealed class SheetView
{
    private const double PinNameSize = 1.778;
    private const double JunctionRadius = 0.5;

    // Pin drawing, matched to Eagle's screen.
    private const double PinWidth = 0.1524;
    private const double PinDotRadius = 0.9;
    private const double PinClockDepth = 1.6;
    private const double PinClockHalfWidth = 0.8;

    // Layer 93 Pins (hidden by default): a circle on each connection point with the pin's direction and swap level.
    private const int PinsLayer = 93;
    private const double PinPointRadius = 1.0;
    private const double PinInfoSize = 0.9;
    private const int SymbolLayer = 94;
    private const int NameLayer = 95;

    private readonly Schematic _schematic;
    private readonly int _sheetIndex;

    private SheetView(Schematic schematic, int sheetIndex)
    {
        _schematic = schematic;
        _sheetIndex = sheetIndex;
    }

    public List<Wire> Wires { get; } = new();
    public List<Circle> Circles { get; } = new();
    public List<Polygon> Polygons { get; } = new();
    public List<TextPrimitive> Texts { get; } = new();

    /// <summary>
    /// Origins of parts and of their smashed texts, which Eagle marks with a small cross, with the layer they
    /// go with: a part's origin with Symbols, a name's with Names, a value's with Values. Hiding that layer hides the cross.
    /// </summary>
    public List<(Point Position, int Layer)> Origins { get; } = new();

    /// <summary>Just some drawing, e.g. what a drawing tool shows at the mouse before it is placed.</summary>
    public static SheetView OfGraphics(Graphics graphics)
    {
        var view = new SheetView(new Schematic(), 0);
        view.AddGraphics(graphics, Transform.Identity, text => text);
        return view;
    }

    /// <summary>A symbol with its pins, as the library editor shows it.</summary>
    public static SheetView OfSymbol(Symbol symbol) => OfSymbols([(symbol, Transform.Identity, null)]);

    /// <summary>A package's pads, SMDs, holes and drawing.</summary>
    public static SheetView OfPackage(Package package) => OfGraphics(package.Drawing());

    /// <summary>The gates of a device set side by side, each named above.</summary>
    public static SheetView OfDeviceSet(Library library, DeviceSet deviceSet)
    {
        var placed = new List<(Symbol, Transform, string?)>();
        var x = 0.0;
        foreach (var gate in deviceSet.Gates.Values)
        {
            if (!library.Symbols.TryGetValue(gate.Symbol, out var symbol))
                continue;
            var bounds = OfSymbol(symbol).Bounds() ?? new Rect(new Point(0, 0), new Point(0, 0));
            placed.Add((symbol, new Transform(new Point(x - bounds.Min.X, 0), default), deviceSet.Gates.Count > 1 ? gate.Name : null));
            x += bounds.Width + 7.62;
        }
        return OfSymbols(placed);
    }

    /// <summary>Symbols placed where the device's gates are (device editor), each with its gate name.</summary>
    public static SheetView OfGates(IReadOnlyList<(Symbol Symbol, Point At, string Label)> gates)
    {
        var view = OfSymbols(gates.Select(g => (g.Symbol, new Transform(g.At, default), (string?)null)).ToList());
        // Each gate's name left of its symbol, half way up, where stacked gates leave room.
        foreach (var (symbol, at, label) in gates)
        {
            var bounds = OfSymbol(symbol).Bounds() ?? new Rect(new Point(0, 0), new Point(0, 0));
            view.Texts.Add(new TextPrimitive(label, new Point(at.X + bounds.Min.X - 1.27, at.Y + (bounds.Min.Y + bounds.Max.Y) / 2), 1.778, 0,
                new Align(HAlign.Right, VAlign.Center), NameLayer));
        }
        return view;
    }

    private static SheetView OfSymbols(IReadOnlyList<(Symbol Symbol, Transform Transform, string? Label)> symbols)
    {
        var view = new SheetView(new Schematic(), 0);
        foreach (var (symbol, transform, label) in symbols)
        {
            view.AddGraphics(symbol.Graphics, transform, text => text);
            foreach (var pin in symbol.Pins)
                view.AddPin(pin, transform, null, new PinRef("", "", pin.Name));
            if (label is not null && OfGraphics(symbol.Graphics).Bounds() is { } b)
                view.Texts.Add(new TextPrimitive(label, transform.Apply(new Point((b.Min.X + b.Max.X) / 2, b.Max.Y + 2.54)), 1.778, 0, new Align(HAlign.Center, VAlign.Bottom), NameLayer));
        }
        return view;
    }

    public static SheetView Build(Schematic schematic, int sheetIndex)
    {
        var view = new SheetView(schematic, sheetIndex);
        var sheet = schematic.Sheets[sheetIndex];

        if (sheet.IsPackage)
        {
            // A package being edited: its drawing, pads and SMDs with their names, holes.
            view.AddGraphics(Package.Draw(sheet.Plain, sheet.Pads, sheet.Smds, sheet.Holes, names: true), Transform.Identity, text => text);
            return view;
        }
        if (sheet.IsSymbol)
        {
            // A symbol being edited: its texts as written (>NAME, >VALUE) and its pins.
            view.AddGraphics(sheet.Plain, Transform.Identity, text => text);
            foreach (var pin in sheet.SymbolPins)
                view.AddPin(pin, Transform.Identity, null, new PinRef("", "", pin.Name));
            return view;
        }
        view.AddGraphics(sheet.Plain, Transform.Identity, text => view.ResolvePlaceholder(text, null, null));
        foreach (var instance in sheet.Instances)
            view.AddInstance(instance);
        foreach (var net in sheet.Nets.Concat(sheet.Busses))
            view.AddNet(net);

        return view;
    }

    /// <summary>The label or placed attribute (smashed name, value...) whose text is under <paramref name="p"/>.</summary>
    public object? TextOwnerAt(Point p, double margin) =>
        Texts.Where(t => t.Owner is Label or PlacedAttribute && t.Contains(p, margin)).Select(t => t.Owner).LastOrDefault();

    public Rect? Bounds()
    {
        var points = Wires.SelectMany(w => new[] { w.From, w.To })
            .Concat(Polygons.SelectMany(p => p.Vertices))
            .Concat(Circles.Select(c => c.Center))
            // Wide capitals (>NAME) take more than the usual estimate: a generous width keeps them inside a fitted view.
            .Concat(Texts.SelectMany(t => t.Corners(perLetter: 0.95)))
            .ToList();
        if (points.Count == 0)
            return null;
        return new Rect(
            new Point(points.Min(p => p.X), points.Min(p => p.Y)),
            new Point(points.Max(p => p.X), points.Max(p => p.Y)));
    }

    private void AddInstance(Instance instance)
    {
        if (_schematic.Resolve(instance) is not var (part, _, gate, symbol, device))
            return;

        var transform = instance.Transform;
        Origins.Add((instance.Position, Sheet.SymbolLayer));
        AddGraphics(symbol.Graphics, transform, text =>
        {
            // A smashed part shows only its own placed texts, as in Eagle 9: a text variable it has no attribute
            // for (a value it never got, say) is not shown at all, not taken from the symbol.
            if (instance.Smashed && text.StartsWith('>'))
                return null;
            return ResolvePlaceholder(text, part, instance);
        });

        foreach (var pin in symbol.Pins)
            AddPin(pin, transform, device?.Connects.GetValueOrDefault((gate.Name, pin.Name)), new PinRef(instance.Part, gate.Name, pin.Name));

        // Not fitted in the current assembly variant: the symbol crossed out, as Eagle shows it.
        if (!_schematic.Populated(part))
        {
            var corners = symbol.Graphics.Wires.SelectMany(w => new[] { w.From, w.To })
                .Concat(symbol.Graphics.Rectangles.SelectMany(r => new[] { r.Min, r.Max }))
                .Concat(symbol.Graphics.Circles.SelectMany(c => new[] { c.Center - new Point(c.Radius, c.Radius), c.Center + new Point(c.Radius, c.Radius) }))
                .Concat(symbol.Graphics.Polygons.SelectMany(p => p.Vertices))
                .DefaultIfEmpty(new Point(0, 0))
                .Concat(symbol.Pins.Select(p => p.Position))
                .ToList();
            var (minX, minY, maxX, maxY) = (corners.Min(c => c.X), corners.Min(c => c.Y), corners.Max(c => c.X), corners.Max(c => c.Y));
            foreach (var (a, b) in new[] { (new Point(minX, minY), new Point(maxX, maxY)), (new Point(minX, maxY), new Point(maxX, minY)) })
                Wires.Add(new Wire { From = transform.Apply(a), To = transform.Apply(b), Width = PinWidth, Layer = SymbolLayer });
        }

        // An unsmashed part shows its texts where the symbol has them; only a smashed one uses its own.
        foreach (var attribute in instance.Smashed ? instance.Attributes : [])
        {
            if (attribute.Position is not { } position || attribute.Display == AttributeDisplay.Off)
                continue;
            Origins.Add((position, attribute.Layer));
            var value = ResolvePlaceholder(">" + attribute.Name, part, instance) ?? "";
            var shown = attribute.Display switch
            {
                AttributeDisplay.Name => attribute.Name,
                AttributeDisplay.Both => $"{attribute.Name} = {value}",
                _ => value,
            };
            AddText(shown, position, attribute.Size, attribute.Rotation, attribute.Align, attribute.Layer, Transform.Identity, attribute, attribute.Font, attribute.Ratio);
        }
    }

    /// <param name="pinRef">The pin as nets refer to it; its name text carries it, so SHOW can light up the name.</param>
    private void AddPin(Pin pin, Transform transform, string? pad, PinRef pinRef)
    {
        var direction = Point.Direction(pin.Rotation.Angle);
        var end = pin.Position + direction * pin.LengthMm;
        var inverted = pin.Function is PinFunction.Dot or PinFunction.DotClock && pin.LengthMm > 2 * PinDotRadius;

        Circles.Add(new Circle { Center = transform.Apply(pin.Position), Radius = PinPointRadius, Width = 0.1, Layer = PinsLayer });
        var up = Point.Direction(pin.Rotation.Angle + 90);
        AddText($"{pin.Direction} {pin.SwapLevel}", pin.Position + direction * 0.4 + up * 0.3, PinInfoSize, pin.Rotation,
            Align.BottomLeft, PinsLayer, transform);

        // An inverted pin ends in a small circle touching the symbol; the line stops at the circle.
        var lineEnd = inverted ? end - direction * (2 * PinDotRadius) : end;
        if (pin.LengthMm > 0)
            Wires.Add(new Wire { From = transform.Apply(pin.Position), To = transform.Apply(lineEnd), Width = PinWidth, Layer = SymbolLayer });
        if (inverted)
            Circles.Add(new Circle { Center = transform.Apply(end - direction * PinDotRadius), Radius = PinDotRadius, Width = PinWidth, Layer = SymbolLayer });

        // A clock pin has a small triangle inside the symbol, pointing in.
        if (pin.Function is PinFunction.Clock or PinFunction.DotClock && pin.LengthMm > 0)
        {
            var normal = Point.Direction(pin.Rotation.Angle + 90);
            var tip = end + direction * PinClockDepth;
            foreach (var (a, b) in new[] { (end + normal * PinClockHalfWidth, tip), (tip, end - normal * PinClockHalfWidth) })
                Wires.Add(new Wire { From = transform.Apply(a), To = transform.Apply(b), Width = PinWidth, Layer = SymbolLayer });
        }

        if (pin.Visible is PinVisible.Pin or PinVisible.Both)
        {
            var namePosition = end + direction * 2.54;
            AddText(pin.DisplayName, namePosition, PinNameSize, pin.Rotation,
                new Align(HAlign.Left, VAlign.Center), NameLayer, transform, pinRef);
        }

        if (pad is not null && pin.Visible is PinVisible.Pad or PinVisible.Both && pin.LengthMm > 0)
        {
            // Pad number sits just above the pin line, near the connection point.
            var normal = Point.Direction(pin.Rotation.Angle + 90);
            var padPosition = pin.Position + direction * 1.27 + normal * 0.3;
            AddText(pad, padPosition, PinNameSize * 0.85, pin.Rotation, Align.BottomLeft, NameLayer, transform);
        }
    }

    private void AddNet(Net net)
    {
        Wires.AddRange(net.Wires);

        // The dots stored with the net, as in the file: NET sets them (auto junction), JUNCTION too.
        var junctions = net.Junctions.DistinctBy(p => (Math.Round(p.X, 4), Math.Round(p.Y, 4)));
        foreach (var junction in junctions)
            Circles.Add(new Circle { Center = junction, Radius = JunctionRadius, Layer = Sheet.NetLayer });

        foreach (var label in net.Labels)
        {
            // A label's point gets the origin cross too: where it is picked up to move it.
            Origins.Add((label.Position, label.Layer));
            if (!label.Xref)
            {
                AddText(net.Name, label.Position, label.Size, label.Rotation, label.Align, label.Layer, Transform.Identity, label, label.Font, label.Ratio);
                continue;
            }
            // A cross-reference label, as the schematic's format says (SDA/2.3B): the next sheet the net is on.
            var (text, flag) = _schematic.XrefText(net.Name, _sheetIndex, label.Rotation.Angle);
            if (!flag)
            {
                AddText(text, label.Position, label.Size, label.Rotation, label.Align, label.Layer, Transform.Identity, label, label.Font, label.Ratio);
                continue;
            }
            // With a flag: the label's point is the flag's tip, on the wire; the flag runs out from it the way the
            // label is turned, with the text inside, centred on the line.
            var size = label.Size;
            var half = size * 0.8;
            var length = Math.Max(1, text.Length) * size * 0.8 + size * 0.9;
            var place = new Transform(label.Position, new Rotation(label.Rotation.Angle, label.Rotation.Mirror));
            var outline = new[] { new Point(0, 0), new Point(half, half), new Point(length + half, half), new Point(length + half, -half), new Point(half, -half) }
                .Select(place.Apply).ToList();
            for (var i = 0; i < outline.Count; i++)
                Wires.Add(new Wire { From = outline[i], To = outline[(i + 1) % outline.Count], Width = Math.Max(0.1524, size * label.Ratio / 100), Layer = label.Layer });
            AddText(text, place.Apply(new Point(half + length / 2, 0)), size, label.Rotation, new Align(HAlign.Center, VAlign.Center), label.Layer, Transform.Identity, label, label.Font, label.Ratio);
        }
    }

    private void AddGraphics(Graphics graphics, Transform transform, Func<string, string?> resolve)
    {
        if (graphics.Dimensions.Count > 0)
            AddGraphics(Dimension.Drawn(graphics.Dimensions, transform.Apply, transform.Rotation.Mirror), Transform.Identity, text => text);
        foreach (var w in graphics.Wires)
        {
            Wires.Add(new Wire
            {
                From = transform.Apply(w.From),
                To = transform.Apply(w.To),
                Width = w.Width,
                Layer = w.Layer,
                Style = w.Style,
                Curve = transform.Rotation.Mirror ? -w.Curve : w.Curve,
            });
        }

        foreach (var c in graphics.Circles)
            Circles.Add(new Circle { Center = transform.Apply(c.Center), Radius = c.Radius, Width = c.Width, Layer = c.Layer });

        foreach (var p in graphics.Polygons)
            Polygons.Add(new Polygon { Vertices = p.Vertices.Select(transform.Apply).ToList(), Width = p.Width, Layer = p.Layer });

        foreach (var r in graphics.Rectangles)
        {
            var center = new Point((r.Min.X + r.Max.X) / 2, (r.Min.Y + r.Max.Y) / 2);
            var own = new Transform(center, r.Rotation);
            var half = new Point(r.Max.X - center.X, r.Max.Y - center.Y);
            var corners = new[]
            {
                new Point(-half.X, -half.Y), new Point(half.X, -half.Y),
                new Point(half.X, half.Y), new Point(-half.X, half.Y),
            };
            Polygons.Add(new Polygon { Vertices = corners.Select(c => transform.Apply(own.Apply(c))).ToList(), Layer = r.Layer });
        }

        foreach (var f in graphics.Frames)
            AddFrame(f, transform);

        foreach (var t in graphics.Texts)
        {
            var value = resolve(t.Value);
            if (value is not null)
                AddText(value, t.Position, t.Size, t.Rotation, t.Align, t.Layer, transform, null, t.Font, t.Ratio, t.LineDistance);
        }
    }

    private void AddFrame(Frame frame, Transform transform)
    {
        var border = Math.Clamp(Math.Min(frame.Max.X - frame.Min.X, frame.Max.Y - frame.Min.Y) * 0.02, 2, 5);
        var outer = frame;
        var inner = (Min: outer.Min + new Point(border, border), Max: outer.Max - new Point(border, border));

        void Line(Point a, Point b) =>
            Wires.Add(new Wire { From = transform.Apply(a), To = transform.Apply(b), Width = 0.254, Layer = frame.Layer });
        void Box(Point min, Point max)
        {
            Line(min, new Point(max.X, min.Y));
            Line(new Point(max.X, min.Y), max);
            Line(max, new Point(min.X, max.Y));
            Line(new Point(min.X, max.Y), min);
        }

        Box(outer.Min, outer.Max);
        Box(inner.Min, inner.Max);

        var textSize = border * 0.5;
        var center = new Align(HAlign.Center, VAlign.Center);
        if (frame.Columns > 0)
        {
            var step = (inner.Max.X - inner.Min.X) / frame.Columns;
            for (var i = 0; i < frame.Columns; i++)
            {
                var x = inner.Min.X + step * i;
                if (i > 0)
                {
                    Line(new Point(x, outer.Min.Y), new Point(x, inner.Min.Y));
                    Line(new Point(x, inner.Max.Y), new Point(x, outer.Max.Y));
                }
                var label = (i + 1).ToString(CultureInfo.InvariantCulture);
                AddText(label, new Point(x + step / 2, outer.Min.Y + border / 2), textSize, default, center, frame.Layer, transform);
                AddText(label, new Point(x + step / 2, outer.Max.Y - border / 2), textSize, default, center, frame.Layer, transform);
            }
        }
        if (frame.Rows > 0)
        {
            var step = (inner.Max.Y - inner.Min.Y) / frame.Rows;
            for (var i = 0; i < frame.Rows; i++)
            {
                // Rows are lettered from the top.
                var y = inner.Max.Y - step * i;
                if (i > 0)
                {
                    Line(new Point(outer.Min.X, y), new Point(inner.Min.X, y));
                    Line(new Point(inner.Max.X, y), new Point(outer.Max.X, y));
                }
                var label = ((char)('A' + i)).ToString();
                AddText(label, new Point(outer.Min.X + border / 2, y - step / 2), textSize, default, center, frame.Layer, transform);
                AddText(label, new Point(outer.Max.X - border / 2, y - step / 2), textSize, default, center, frame.Layer, transform);
            }
        }
    }

    /// <summary>
    /// Places a text and keeps it readable: a mirrored symbol does not mirror its text,
    /// and text pointing left or down is turned around unless it has the spin flag.
    /// </summary>
    private void AddText(string value, Point position, double size, Rotation rotation, Align align, int layer, Transform transform, object? owner = null,
        string font = "proportional", int ratio = 8, int lineDistance = 50)
    {
        // Rotate with the symbol; a mirror then reflects the direction (angle -> -angle) and swaps left/right alignment.
        var angle = rotation.Angle + transform.Rotation.Angle;
        if (transform.Rotation.Mirror ^ rotation.Mirror)
        {
            angle = -angle;
            align = align.FlipH();
        }
        angle = GeometryMath.NormalizeAngle(angle);

        if (!rotation.Spin && angle > 90 && angle <= 270)
        {
            angle = GeometryMath.NormalizeAngle(angle - 180);
            align = align.FlipH().FlipV();
        }

        var at = transform.Apply(position);
        var lines = value.Replace("\r\n", "\n").Split('\n');
        if (lines.Length == 1)
        {
            Texts.Add(new TextPrimitive(value, at, size, angle, align, layer, owner, font, ratio));
            return;
        }
        // Several lines: one under the other, lineDistance % of the size apart; the block sits on the point
        // by its bottom, middle or top line as the text is aligned.
        var step = size * (1 + lineDistance / 100.0);
        var radians = angle * Math.PI / 180;
        var up = new Point(-Math.Sin(radians), Math.Cos(radians));
        for (var i = 0; i < lines.Length; i++)
        {
            var above = align.V switch
            {
                VAlign.Bottom => lines.Length - 1 - i,
                VAlign.Top => -i,
                _ => (lines.Length - 1) / 2.0 - i,
            } * step;
            Texts.Add(new TextPrimitive(lines[i], new Point(at.X + up.X * above, at.Y + up.Y * above), size, angle, align, layer, owner, font, ratio));
        }
    }

    /// <summary>
    /// Replaces Eagle text variables such as &gt;NAME, &gt;VALUE or &gt;SHEET. Returns the text unchanged if it is not one.
    /// A part marked DNP shows "DNP" after its value.
    /// </summary>
    private string? ResolvePlaceholder(string text, Part? part, Instance? instance)
    {
        var resolved = ResolveVariable(text, part, instance);
        if (part is not null && Values.IsDnp(part) && text.ToUpperInvariant() is ">VALUE" or ">VAL")
            return string.IsNullOrEmpty(resolved) ? Values.Dnp : $"{resolved} {Values.Dnp}";
        return resolved;
    }

    private string? ResolveVariable(string text, Part? part, Instance? instance)
    {
        if (!text.StartsWith('>') || text.Length < 2)
            return text;

        var key = text[1..].ToUpperInvariant();
        switch (key)
        {
            case "NAME" when part is not null && instance is not null:
                var deviceSet = _schematic.Resolve(instance)?.DeviceSet;
                return deviceSet is { Gates.Count: > 1 } ? part.Name + instance.Gate : part.Name;
            case "PART" when part is not null:
                return part.Name;
            case "GATE" when instance is not null:
                return instance.Gate;
            case "VALUE" when part is not null:
                return _schematic.ValueOf(part);
            case "SHEET":
                return $"{_sheetIndex + 1}/{_schematic.Sheets.Count}";
            case "SHEETNR":
                return (_sheetIndex + 1).ToString(CultureInfo.InvariantCulture);
            case "SHEETS":
                return _schematic.Sheets.Count.ToString(CultureInfo.InvariantCulture);
            case "DRAWING_NAME":
                return _schematic.Name;
            case "LAST_DATE_TIME":
                return _schematic.LastModified.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
            case "PLOT_DATE_TIME":
                return DateTime.Now.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        }

        // Attributes set on the part win over those of its device technology, then the schematic's own.
        if (part is not null && part.Attributes.TryGetValue(key, out var partValue))
            return partValue;
        if (instance is not null && _schematic.Resolve(instance)?.Device is { } device
            && device.Technologies.TryGetValue(part?.Technology ?? "", out var technology)
            && technology.TryGetValue(key, out var technologyValue))
            return technologyValue;
        if (_schematic.Attributes.TryGetValue(key, out var globalValue))
            return globalValue;

        // A part attribute nobody defined shows nothing, as in Eagle; elsewhere the text stays as written.
        return part is not null ? "" : text;
    }
}
