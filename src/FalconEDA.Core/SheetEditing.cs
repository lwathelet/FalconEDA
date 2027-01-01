using System.Text.RegularExpressions;

namespace FalconEDA.Core;

/// <summary>Selecting, moving, rotating, mirroring, deleting, copying and pasting objects on a sheet.</summary>
public sealed partial class Sheet
{
    public Rect? Bounds(Instance instance) =>
        _owner.Resolve(instance)?.Symbol is { } symbol ? Symbols.Bounds(symbol, instance.Transform) : null;

    public IEnumerable<Wire> Outline(Instance instance) =>
        _owner.Resolve(instance)?.Symbol is { } symbol ? Symbols.Outline(symbol, instance.Transform) : [];

    /// <summary>The part under <paramref name="p"/>. Where symbols overlap (a part inside a drawing frame), the smallest wins.</summary>
    public Instance? InstanceAt(Point p, double radius) => Instances
        .Select(i => (Instance: i, Bounds: Bounds(i)))
        .Where(x => x.Bounds is { } b
            && p.X >= b.Min.X - radius && p.X <= b.Max.X + radius
            && p.Y >= b.Min.Y - radius && p.Y <= b.Max.Y + radius)
        .OrderBy(x => x.Bounds!.Value.Width * x.Bounds.Value.Height)
        .Select(x => x.Instance)
        .FirstOrDefault();

    /// <summary>The part whose origin cross is nearest <paramref name="p"/>, within three pick radii (at least 1.3 mm).</summary>
    public Instance? InstanceNearOrigin(Point p, double radius)
    {
        var tolerance = Math.Max(radius * 3, 1.3);
        return Instances.Where(i => i.Position.DistanceTo(p) <= tolerance).MinBy(i => i.Position.DistanceTo(p));
    }

    public Label? LabelAt(Point p, double radius) => Nets.Concat(Busses)
        .SelectMany(n => n.Labels)
        .Where(l => l.Position.DistanceTo(p) <= Math.Max(radius, l.Size))
        .MinBy(l => l.Position.DistanceTo(p));

    /// <summary>The single object a click on <paramref name="p"/> means: a label, a wire, or a part.</summary>
    public Selection SelectAt(Point p, double radius)
    {
        var selection = new Selection();
        var text = TextAt(p, radius);
        if (text is Label label)
            selection.Labels.Add(label);
        else if (text is PlacedAttribute attribute)
            selection.Attributes.Add(attribute);
        else if (SymbolPinAt(p, radius) is { } pin)
            selection.SymbolPins.Add(pin);
        else if (ContactAt(p, radius) is { } contact)
            selection.Contacts.Add(contact);
        else if (PlainShapeAt(p, radius) is Text plainText)
            selection.Shapes.Add(plainText);
        else if (FindNearest(p, radius) is { } wire)
            selection.AddWhole(wire);
        else if (PlainShapeAt(p, radius) is { } shape)
            selection.Shapes.Add(shape);
        else if (InstanceAt(p, radius) is { } instance)
            selection.Instances.Add(instance);
        return selection;
    }

    /// <summary>
    /// What MOVE picks up at <paramref name="p"/>. Near a wire end it takes that corner, elsewhere on a
    /// wire the whole segment; the wires joined at the moved corners follow, as in Eagle.
    /// </summary>
    public Selection SelectForMove(Point p, double radius)
    {
        var selection = new Selection();
        // Near a part's origin cross the part is meant, before texts or wires nearby; the cross need not be hit exactly.
        if (InstanceNearOrigin(p, radius) is { } near)
        {
            selection.Instances.Add(near);
            return selection;
        }
        switch (TextAt(p, radius))
        {
            case Label label:
                selection.Labels.Add(label);
                // An xref label on the end of a net wire is connected to it: the wire end moves with it.
                if (label.Xref && Nets.FirstOrDefault(n => n.Labels.Contains(label)) is { } owner)
                    foreach (var end in owner.Wires)
                    {
                        if (GeometryMath.SamePoint(end.From, label.Position))
                            selection.WireEnds.Add((end, false));
                        if (GeometryMath.SamePoint(end.To, label.Position))
                            selection.WireEnds.Add((end, true));
                    }
                return selection;
            case PlacedAttribute attribute:
                // A smashed name or value moves on its own, as in Eagle.
                selection.Attributes.Add(attribute);
                return selection;
        }
        if (SymbolPinAt(p, radius) is { } pin)
        {
            selection.SymbolPins.Add(pin);
            return selection;
        }
        if (ContactAt(p, radius) is { } contact)
        {
            selection.Contacts.Add(contact);
            return selection;
        }
        if (PlainShapeAt(p, radius) is Text plainText)
        {
            selection.Shapes.Add(plainText);
            return selection;
        }
        if (FindNearest(p, radius) is { } wire)
        {
            var corners = wire.From.DistanceTo(p) <= radius ? new[] { wire.From }
                : wire.To.DistanceTo(p) <= radius ? new[] { wire.To }
                : new[] { wire.From, wire.To };
            foreach (var w in AllWires())
            {
                if (corners.Any(c => GeometryMath.SamePoint(c, w.From)))
                    selection.WireEnds.Add((w, false));
                if (corners.Any(c => GeometryMath.SamePoint(c, w.To)))
                    selection.WireEnds.Add((w, true));
            }
            return selection;
        }
        if (PlainShapeAt(p, radius) is { } shape)
        {
            selection.Shapes.Add(shape);
            return selection;
        }
        // A part is taken only near its origin cross (above), as in Eagle: a click elsewhere on its body
        // picks nothing, so the wires and texts around it are easy to take.
        return selection;
    }

    /// <summary>The pin of the symbol being edited at <paramref name="p"/>: its connection point or its line.</summary>
    public Pin? SymbolPinAt(Point p, double radius) => SymbolPins
        .Select(pin => (Pin: pin, Distance: GeometryMath.DistanceToSegment(p, pin.Position, pin.Position + Point.Direction(pin.Rotation.Angle) * pin.LengthMm)))
        .Where(x => x.Distance <= radius)
        .OrderBy(x => x.Distance)
        .Select(x => x.Pin)
        .FirstOrDefault();

    /// <summary>The pad, SMD or hole of the package being edited under <paramref name="p"/>; the smallest where they overlap.</summary>
    public object? ContactAt(Point p, double radius)
    {
        var hits = new List<(object Contact, double Area)>();
        foreach (var smd in Smds)
        {
            if (GeometryMath.InsidePolygon(p, Package.SmdOutline(smd)) || smd.Position.DistanceTo(p) <= radius)
                hits.Add((smd, smd.Width * smd.Height));
        }
        foreach (var pad in Pads)
        {
            var d = pad.ShownDiameter;
            var inside = Package.PadOutline(pad) is { } outline ? GeometryMath.InsidePolygon(p, outline) : pad.Position.DistanceTo(p) <= d / 2;
            if (inside || pad.Position.DistanceTo(p) <= radius)
                hits.Add((pad, d * d));
        }
        foreach (var hole in Holes)
        {
            if (hole.Position.DistanceTo(p) <= Math.Max(hole.Drill / 2, radius))
                hits.Add((hole, hole.Drill * hole.Drill));
        }
        return hits.OrderBy(h => h.Area).Select(h => h.Contact).FirstOrDefault();
    }

    public static Point ContactPosition(object contact) => contact switch
    {
        Pad pad => pad.Position,
        Smd smd => smd.Position,
        Hole hole => hole.Position,
        _ => new Point(0, 0),
    };

    /// <summary>The next free pad name of the package being edited: 1, 2, 3..., as Eagle numbers new pads.</summary>
    public string NextPadName()
    {
        var used = Pads.Select(p => p.Name).Concat(Smds.Select(s => s.Name)).ToHashSet();
        for (var i = 1; ; i++)
        {
            if (!used.Contains(i.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                return i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Where a shape is taken to be when selecting with a rectangle: a circle's centre, a text's origin...</summary>
    public static Point Anchor(object shape) => shape switch
    {
        Circle c => c.Center,
        Text t => t.Position,
        Rectangle r => new Point((r.Min.X + r.Max.X) / 2, (r.Min.Y + r.Max.Y) / 2),
        Polygon p => p.Vertices.Count == 0 ? new Point(0, 0) : p.Vertices[0],
        Dimension d => d.At,
        _ => new Point(0, 0),
    };

    private IEnumerable<object> PlainShapes() =>
        Plain.Circles.Cast<object>().Concat(Plain.Rectangles).Concat(Plain.Polygons).Concat(Plain.Texts).Concat(Plain.Dimensions);

    /// <summary>Everything inside the rectangle: parts by their origin, wires by their ends, labels by position.</summary>
    public Selection SelectIn(Rect rect)
    {
        bool Inside(Point p) => p.X >= rect.Min.X && p.X <= rect.Max.X && p.Y >= rect.Min.Y && p.Y <= rect.Max.Y;

        var selection = new Selection();
        selection.Instances.UnionWith(Instances.Where(i => Inside(i.Position)));
        foreach (var wire in AllWires())
        {
            if (Inside(wire.From))
                selection.WireEnds.Add((wire, false));
            if (Inside(wire.To))
                selection.WireEnds.Add((wire, true));
        }
        selection.Labels.UnionWith(Nets.Concat(Busses).SelectMany(n => n.Labels).Where(l => Inside(l.Position)));
        selection.Shapes.UnionWith(PlainShapes().Where(s => s switch
        {
            Polygon polygon => polygon.Vertices.All(Inside),
            Dimension dimension => dimension.Points.All(Inside),
            _ => Inside(Anchor(s)),
        }));
        selection.SymbolPins.UnionWith(SymbolPins.Where(p => Inside(p.Position)));
        selection.Contacts.UnionWith(Pads.Cast<object>().Concat(Smds).Concat(Holes).Where(c => Inside(ContactPosition(c))));
        return selection;
    }

    public Selection SelectAll()
    {
        var selection = new Selection();
        selection.Instances.UnionWith(Instances);
        foreach (var wire in AllWires())
            selection.AddWhole(wire);
        selection.Labels.UnionWith(Nets.Concat(Busses).SelectMany(n => n.Labels));
        selection.Shapes.UnionWith(PlainShapes());
        selection.SymbolPins.UnionWith(SymbolPins);
        selection.Contacts.UnionWith(Pads.Cast<object>().Concat(Smds).Concat(Holes));
        return selection;
    }

    public void Move(Selection selection, Point delta) =>
        Transform(selection, p => p + delta, r => r, mirror: false);

    public void Rotate90(Selection selection, Point pivot) =>
        Transform(selection, p => GeometryMath.Rotate90(p, pivot), r => r.Rotated90(), mirror: false);

    /// <summary>
    /// Turns the selection by any angle (degrees, counter-clockwise) around <paramref name="pivot"/>, as PATTERN's
    /// circular copies need. Parts keep to steps of 90 degrees, as symbols do in Eagle; pads and texts take any angle.
    /// </summary>
    public void Rotate(Selection selection, Point pivot, double angle)
    {
        var d = Point.Direction(angle);
        Point Map(Point p) => new(pivot.X + (p.X - pivot.X) * d.X - (p.Y - pivot.Y) * d.Y, pivot.Y + (p.X - pivot.X) * d.Y + (p.Y - pivot.Y) * d.X);
        var quarter = Math.Round(angle / 90) * 90;
        Transform(selection, Map, r => r with { Angle = GeometryMath.NormalizeAngle(r.Mirror ? r.Angle - quarter : r.Angle + quarter) }, mirror: false);
    }

    public void Mirror(Selection selection, Point pivot) =>
        Transform(selection, p => GeometryMath.MirrorX(p, pivot), r => r.Mirrored(), mirror: true);

    /// <summary>
    /// Applies a move, rotation or mirror to the selection. Net wires that end on a pin of a moved part
    /// but are not selected themselves stretch to follow the pin ("rubber band"), so connections are kept.
    /// </summary>
    private void Transform(Selection selection, Func<Point, Point> map, Func<Rotation, Rotation> rotate, bool mirror)
    {
        var pinsBefore = PinsOf(selection.Instances);
        var moving = selection.Instances.Select(i => (i.Part, i.Gate)).ToHashSet();
        var stationaryPins = Pins().Where(x => !moving.Contains((x.Pin.Part, x.Pin.Gate))).ToList();

        foreach (var instance in selection.Instances)
        {
            instance.Position = map(instance.Position);
            instance.Rotation = rotate(instance.Rotation);
            foreach (var attribute in instance.Attributes.Where(a => a.Position is not null))
            {
                attribute.Position = map(attribute.Position!.Value);
                attribute.Rotation = rotate(attribute.Rotation);
            }
        }

        var movedCorners = new List<(Point Before, Point After)>();
        foreach (var (wire, end) in selection.WireEnds)
        {
            var before = end ? wire.To : wire.From;
            var after = map(before);
            movedCorners.Add((before, after));
            if (end)
                wire.To = after;
            else
                wire.From = after;
        }
        if (mirror)
        {
            // Mirroring reverses the direction an arc turns.
            foreach (var wire in selection.WholeWires)
                wire.Curve = -wire.Curve;
        }

        foreach (var label in selection.Labels)
        {
            label.Position = map(label.Position);
            label.Rotation = rotate(label.Rotation);
        }

        foreach (var shape in selection.Shapes)
        {
            switch (shape)
            {
                case Circle circle:
                    circle.Center = map(circle.Center);
                    break;
                case Text text:
                    text.Position = map(text.Position);
                    text.Rotation = rotate(text.Rotation);
                    break;
                case Polygon polygon:
                    polygon.Vertices = polygon.Vertices.Select(map).ToList();
                    break;
                case Dimension dimension:
                    dimension.Transform(map);
                    // A mirrored angle still turns counter-clockwise: its legs change places.
                    if (mirror && dimension.Type == DimensionType.Angle)
                        (dimension.To, dimension.At) = (dimension.At, dimension.To);
                    break;
                case Rectangle rectangle:
                    // Turned in steps of 90 degrees, a rectangle stays upright: its new corners give it again.
                    var a = map(rectangle.Min);
                    var b = map(rectangle.Max);
                    rectangle.Min = new Point(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y));
                    rectangle.Max = new Point(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
                    break;
            }
        }

        // Pads and SMDs turn with what they are on; a mirror reflects their angle (as a pin's).
        foreach (var contact in selection.Contacts)
        {
            Rotation Turn(Point position, Rotation rotation)
            {
                var at = map(position);
                var tip = map(position + Point.Direction(rotation.Angle));
                return new Rotation(GeometryMath.NormalizeAngle(Math.Round(Math.Atan2(tip.Y - at.Y, tip.X - at.X) * 180 / Math.PI, 3)));
            }
            switch (contact)
            {
                case Pad pad:
                    pad.Rotation = Turn(pad.Position, pad.Rotation);
                    pad.Position = map(pad.Position);
                    break;
                case Smd smd:
                    smd.Rotation = Turn(smd.Position, smd.Rotation);
                    smd.Position = map(smd.Position);
                    break;
                case Hole hole:
                    hole.Position = map(hole.Position);
                    break;
            }
        }

        // Pins point from their connection point; Eagle keeps them at 0, 90, 180 or 270 degrees without a mirror flag.
        foreach (var pin in selection.SymbolPins)
        {
            var direction = Point.Direction(pin.Rotation.Angle);
            var position = map(pin.Position);
            var tip = map(pin.Position + direction);
            pin.Position = position;
            pin.Rotation = new Rotation(GeometryMath.NormalizeAngle(Math.Round(Math.Atan2(tip.Y - position.Y, tip.X - position.X) * 180 / Math.PI)));
        }

        // Texts picked on their own; those of selected parts already moved with them.
        var ofMovedParts = selection.Instances.SelectMany(i => i.Attributes).ToHashSet();
        foreach (var attribute in selection.Attributes.Where(a => !ofMovedParts.Contains(a) && a.Position is not null))
        {
            attribute.Position = map(attribute.Position!.Value);
            attribute.Rotation = rotate(attribute.Rotation);
        }

        // Only wires of a net the pin is connected to follow it; another net's wire that merely ends there stays.
        var pinsAfter = PinsOf(selection.Instances);
        foreach (var net in Nets)
        {
            var netPins = pinsBefore.Where(p => net.PinRefs.Contains(p.Key)).ToList();
            if (netPins.Count == 0)
                continue;
            foreach (var wire in net.Wires)
            {
            foreach (var end in new[] { false, true })
            {
                if (selection.WireEnds.Contains((wire, end)))
                    continue;
                var point = end ? wire.To : wire.From;
                foreach (var (pin, before) in netPins)
                {
                    if (!GeometryMath.SamePoint(point, before) || !pinsAfter.TryGetValue(pin, out var after))
                        continue;
                    if (end)
                        wire.To = after;
                    else
                        wire.From = after;
                    movedCorners.Add((before, after));
                    break;
                }
            }
            }
        }

        // A moved pin that touched a pin staying in place (a supply symbol on a chip's pin) would lose the
        // connection; as in Eagle, a net wire is drawn from where the pins met to where the moved pin is now.
        foreach (var (pin, before) in pinsBefore)
        {
            if (!pinsAfter.TryGetValue(pin, out var after) || GeometryMath.SamePoint(before, after)
                || Nets.FirstOrDefault(n => n.PinRefs.Contains(pin)) is not { } net
                || !stationaryPins.Any(s => net.PinRefs.Contains(s.Pin) && GeometryMath.SamePoint(s.Position, before)))
                continue;
            net.Wires.Add(new Wire { From = before, To = after, Width = DefaultNetWidth, Layer = NetLayer });
        }

        // Junction dots stored in the file move with the corner they sit on, unless wires still meet where it was.
        foreach (var net in Nets)
        {
            for (var i = 0; i < net.Junctions.Count; i++)
            {
                var junction = net.Junctions[i];
                var corner = movedCorners.FirstOrDefault(c => GeometryMath.SamePoint(c.Before, junction));
                if (corner != default
                    && !net.Wires.Any(w => GeometryMath.SamePoint(w.From, junction) || GeometryMath.SamePoint(w.To, junction)))
                    net.Junctions[i] = corner.After;
            }

            // A wire shrunk to nothing (a part moved back onto the pin it came from) is gone.
            net.Wires.RemoveAll(w => GeometryMath.SamePoint(w.From, w.To));
        }

        Modified = true;
    }

    private Dictionary<PinRef, Point> PinsOf(IEnumerable<Instance> instances)
    {
        var pins = new Dictionary<PinRef, Point>();
        foreach (var instance in instances)
        {
            if (_owner.Resolve(instance)?.Symbol is not { } symbol)
                continue;
            foreach (var pin in symbol.Pins)
                pins[new PinRef(instance.Part, instance.Gate, pin.Name)] = instance.Transform.Apply(pin.Position);
        }
        return pins;
    }

    /// <summary>
    /// Brings pin connections up to date: a pin no wire touches any more is disconnected. When placing parts
    /// (ADD, PASTE), a free pin at the end of a net wire is also connected to that net; moving, rotating and
    /// mirroring do not make new connections, as in Eagle.
    /// </summary>
    public void RefreshPins(bool connectFreePins = false)
    {
        var pins = Pins().ToList();
        var position = pins.ToDictionary(p => p.Pin, p => p.Position);

        foreach (var net in Nets)
        {
            var kept = net.PinRefs.Where(r => !position.TryGetValue(r, out var p)
                || net.Touches(p)
                || net.PinRefs.Any(o => o != r && position.TryGetValue(o, out var q) && GeometryMath.SamePoint(p, q))).ToList();
            net.PinRefs.Clear();
            net.PinRefs.AddRange(kept);
        }

        if (!connectFreePins)
            return;

        var connected = Nets.SelectMany(n => n.PinRefs).ToHashSet();
        foreach (var (pin, p) in pins.Where(x => !connected.Contains(x.Pin)))
        {
            var net = Nets.FirstOrDefault(n => n.Wires.Any(w => GeometryMath.SamePoint(w.From, p) || GeometryMath.SamePoint(w.To, p)));
            net?.PinRefs.Add(pin);
        }
    }

    /// <summary>Deletes the group: parts, labels and wires with both ends selected.</summary>
    public void Delete(Selection selection)
    {
        foreach (var wire in selection.WholeWires.ToList())
            Delete(wire);

        foreach (var label in selection.Labels)
            foreach (var net in Nets.Concat(Busses))
                net.Labels.Remove(label);

        foreach (var shape in selection.Shapes)
            DeleteShape(shape);
        foreach (var pin in selection.SymbolPins)
            SymbolPins.Remove(pin);
        foreach (var contact in selection.Contacts)
        {
            switch (contact)
            {
                case Pad pad: Pads.Remove(pad); break;
                case Smd smd: Smds.Remove(smd); break;
                case Hole hole: Holes.Remove(hole); break;
            }
        }

        foreach (var instance in selection.Instances)
        {
            Instances.Remove(instance);
            foreach (var net in Nets)
                net.PinRefs.RemoveAll(r => r.Part == instance.Part && r.Gate == instance.Gate);

            // A part with no gate left on any sheet is removed from the schematic.
            if (!_owner.Sheets.Any(s => s.Instances.Any(i => i.Part == instance.Part)))
                _owner.Parts.Remove(instance.Part);
        }

        Nets.RemoveAll(n => n.Wires.Count == 0 && n.PinRefs.Count < 2);
        Modified = true;
    }

    /// <summary>Copies the parts, the wires with both ends selected and their labels and pin connections.</summary>
    public ClipboardContent Copy(Selection selection, Point reference)
    {
        var content = new ClipboardContent { Reference = reference };

        foreach (var instance in selection.Instances)
        {
            content.Instances.Add(instance.Clone());
            if (_owner.Parts.TryGetValue(instance.Part, out var part) && !content.Parts.Contains(part))
            {
                content.Parts.Add(part);
                if (_owner.Libraries.TryGetValue(part.LibraryKey, out var library))
                    content.Libraries[part.LibraryKey] = library;
            }
        }

        var whole = selection.WholeWires.ToHashSet();
        var copiedGates = selection.Instances.Select(i => (i.Part, i.Gate)).ToHashSet();
        var pinPositions = PinsOf(selection.Instances);
        // Busses are not copied yet.
        foreach (var net in Nets)
        {
            var wires = net.Wires.Where(whole.Contains).Select(w => w.Clone()).ToList();
            if (wires.Count == 0)
                continue;
            var copy = new Net { Name = net.Name, Class = net.Class };
            copy.Wires.AddRange(wires);
            copy.Labels.AddRange(net.Labels.Where(selection.Labels.Contains).Select(l => l.Clone()));
            copy.PinRefs.AddRange(net.PinRefs.Where(r => copiedGates.Contains((r.Part, r.Gate))
                && pinPositions.TryGetValue(r, out var p) && copy.Touches(p)));
            content.Nets.Add(copy);
        }

        content.Wires.AddRange(Wires.Where(whole.Contains).Select(w => w.Clone()));
        content.Shapes.AddRange(selection.Shapes.Select(CloneShape));
        content.SymbolPins.AddRange(selection.SymbolPins.Select(p => p.Clone()));
        content.Contacts.AddRange(selection.Contacts.Select(CloneContact));
        return content;
    }

    /// <summary>
    /// Pastes with the content's reference point at <paramref name="at"/> and returns what was added.
    /// Parts whose names are taken are renumbered (R1 becomes the next free R), automatic net names
    /// (N$...) get new numbers, and named nets such as GND join the net of that name.
    /// </summary>
    public Selection Paste(ClipboardContent content, Point at)
    {
        var delta = at - content.Reference;
        var pasted = new Selection();

        foreach (var (key, library) in content.Libraries)
        {
            if (!_owner.Libraries.TryAdd(key, library))
                AddMissing(_owner.Libraries[key], library, content.Parts.Where(p => p.LibraryKey == key));
        }

        var names = new Dictionary<string, string>();
        foreach (var part in content.Parts)
        {
            var name = _owner.Parts.ContainsKey(part.Name) ? NextPartName(part) : part.Name;
            names[part.Name] = name;
            _owner.Parts[name] = part.Renamed(name);
        }

        foreach (var original in content.Instances)
        {
            var instance = original.Clone();
            instance.Part = names.GetValueOrDefault(original.Part, original.Part);
            instance.Position += delta;
            foreach (var attribute in instance.Attributes.Where(a => a.Position is not null))
                attribute.Position += delta;
            Instances.Add(instance);
            pasted.Instances.Add(instance);
        }

        foreach (var original in content.Nets)
        {
            var name = original.Name.StartsWith("N$", StringComparison.Ordinal) ? _owner.NextNetName() : original.Name;
            var net = Nets.FirstOrDefault(n => n.Name == name);
            if (net is null)
            {
                net = new Net { Name = name, Class = original.Class };
                Nets.Add(net);
            }
            foreach (var wire in original.Wires.Select(w => w.Clone()))
            {
                // A copy is a new wire: it has no XML of its own yet.
                wire.Source = null;
                wire.From += delta;
                wire.To += delta;
                net.Wires.Add(wire);
                pasted.AddWhole(wire);
            }
            foreach (var label in original.Labels.Select(l => l.Clone()))
            {
                label.Source = null;
                label.Position += delta;
                net.Labels.Add(label);
                pasted.Labels.Add(label);
            }
            net.PinRefs.AddRange(original.PinRefs.Select(r => r with { Part = names.GetValueOrDefault(r.Part, r.Part) }));
        }

        foreach (var wire in content.Wires.Select(w => w.Clone()))
        {
            wire.Source = null;
            wire.From += delta;
            wire.To += delta;
            Wires.Add(wire);
            pasted.AddWhole(wire);
        }

        foreach (var original in content.Shapes)
        {
            var shape = CloneShape(original);
            switch (shape)
            {
                case Circle circle:
                    circle.Source = null;
                    circle.Center += delta;
                    Plain.Circles.Add(circle);
                    break;
                case Text text:
                    text.Source = null;
                    text.Position += delta;
                    Plain.Texts.Add(text);
                    break;
                case Polygon polygon:
                    polygon.Source = null;
                    polygon.Vertices = polygon.Vertices.Select(v => v + delta).ToList();
                    Plain.Polygons.Add(polygon);
                    break;
                case Rectangle rectangle:
                    rectangle.Source = null;
                    rectangle.Min += delta;
                    rectangle.Max += delta;
                    Plain.Rectangles.Add(rectangle);
                    break;
                case Dimension dimension:
                    dimension.Source = null;
                    dimension.Move(delta);
                    Plain.Dimensions.Add(dimension);
                    break;
            }
            pasted.Shapes.Add(shape);
        }

        // Pasted pins keep their names where free; a name already used gets the next free P$ number.
        foreach (var original in content.SymbolPins)
        {
            var pin = original.Clone();
            pin.Source = null;
            pin.Position += delta;
            if (SymbolPins.Any(p => p.Name == pin.Name))
                pin.Name = NextPinName();
            SymbolPins.Add(pin);
            pasted.SymbolPins.Add(pin);
        }

        // Pasted pads and SMDs keep their names where free, else get the next free number.
        foreach (var original in content.Contacts)
        {
            var contact = CloneContact(original);
            switch (contact)
            {
                case Pad pad:
                    pad.Source = null;
                    pad.Position += delta;
                    if (Pads.Any(p => p.Name == pad.Name) || Smds.Any(s => s.Name == pad.Name))
                        pad.Name = NextPadName();
                    Pads.Add(pad);
                    break;
                case Smd smd:
                    smd.Source = null;
                    smd.Position += delta;
                    if (Pads.Any(p => p.Name == smd.Name) || Smds.Any(s => s.Name == smd.Name))
                        smd.Name = NextPadName();
                    Smds.Add(smd);
                    break;
                case Hole hole:
                    hole.Source = null;
                    hole.Position += delta;
                    Holes.Add(hole);
                    break;
            }
            pasted.Contacts.Add(contact);
        }

        RefreshPins(connectFreePins: true);
        Modified = true;
        return pasted;
    }

    private static object CloneContact(object contact) => contact switch
    {
        Pad p => p.Clone(),
        Smd s => s.Clone(),
        Hole h => h.Clone(),
        _ => contact,
    };

    private static object CloneShape(object shape) => shape switch
    {
        Circle c => c.Clone(),
        Text t => t.Clone(),
        Polygon p => p.Clone(),
        Rectangle r => r.Clone(),
        Dimension d => d.Clone(),
        _ => shape,
    };

    /// <summary>The next pin name P$1, P$2... not used in the symbol being edited, as Eagle names new pins.</summary>
    public string NextPinName()
    {
        for (var i = 1; ; i++)
        {
            var name = $"P${i}";
            if (!SymbolPins.Any(p => p.Name == name))
                return name;
        }
    }

    /// <summary>
    /// The schematic already has a library of this name, maybe another version of it: adds the device sets
    /// and symbols the pasted parts need that it lacks. Where both have a device set, the schematic's own is kept.
    /// </summary>
    private static void AddMissing(Library target, Library source, IEnumerable<Part> parts)
    {
        foreach (var part in parts)
        {
            if (target.DeviceSets.ContainsKey(part.DeviceSet) || !source.DeviceSets.TryGetValue(part.DeviceSet, out var deviceSet))
                continue;
            target.DeviceSets[deviceSet.Name] = deviceSet;
            foreach (var gate in deviceSet.Gates.Values)
            {
                if (!target.Symbols.ContainsKey(gate.Symbol) && source.Symbols.TryGetValue(gate.Symbol, out var symbol))
                    target.Symbols[symbol.Name] = symbol;
            }
        }
    }

    private string NextPartName(Part part)
    {
        var prefix = _owner.Libraries.TryGetValue(part.LibraryKey, out var library)
            && library.DeviceSets.TryGetValue(part.DeviceSet, out var deviceSet) && deviceSet.Prefix.Length > 0
            ? deviceSet.Prefix
            : Regex.Match(part.Name, @"^\D*").Value;
        return _owner.NextPartName(prefix.Length > 0 ? prefix : part.Name + "_");
    }
}
