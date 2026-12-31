namespace FalconEDA.Core;

/// <summary>What GROUP selected on a board.</summary>
public sealed class BoardGroup
{
    public List<Element> Elements { get; } = new();
    public List<Wire> Wires { get; } = new();
    public List<Via> Vias { get; } = new();
    public List<Polygon> Polygons { get; } = new();
    public List<Circle> Circles { get; } = new();
    public List<Rectangle> Rectangles { get; } = new();
    public List<Text> Texts { get; } = new();
    public List<Hole> Holes { get; } = new();
    public List<Dimension> Dimensions { get; } = new();

    public int Count => Elements.Count + Wires.Count + Vias.Count + Polygons.Count + Circles.Count + Rectangles.Count + Texts.Count + Holes.Count + Dimensions.Count;
}

/// <summary>One element as it was: everything about it that can be edited.</summary>
public sealed record ElementState(Element Element, string Name, string Value, string LibraryKey, string Package, Point Position,
    Rotation Rotation, bool Smashed, bool Locked, IReadOnlyList<PlacedAttribute> Attributes)
{
    public bool Populate { get; init; } = true;
}

/// <summary>One signal as it was: its name, class, pads, tracks, vias and polygons (the polygons kept as objects).</summary>
public sealed record SignalState(Signal Signal, string Name, int Class, IReadOnlyList<(string Element, string Pad)> Contacts,
    IReadOnlyList<Wire> Wires, IReadOnlyList<Via> Vias, IReadOnlyList<(Polygon Polygon, Polygon Was)> Polygons);

/// <summary>
/// A board's editable state, for undo: its elements, signals, drawing and holes, so that any change (a move, a
/// route, a rename, a drawn polygon, an element added from the schematic) can be taken back.
/// </summary>
public sealed record BoardSnapshot(
    IReadOnlyList<ElementState> Elements,
    IReadOnlyList<SignalState> Signals,
    IReadOnlyList<Wire> Wires, IReadOnlyList<Circle> Circles, IReadOnlyList<(Polygon Polygon, Polygon Was)> Polygons,
    IReadOnlyList<Rectangle> Rectangles, IReadOnlyList<Text> Texts, IReadOnlyList<Hole> Holes)
{
    /// <summary>The design rules as they were.</summary>
    public DesignRules? Rules { get; init; }

    /// <summary>The copper polygons poured then (RIPUP @ takes them back to their outline).</summary>
    public IReadOnlyDictionary<Polygon, IReadOnlyList<Polygon>>? Poured { get; init; }

    public IReadOnlyList<Dimension> Dimensions { get; init; } = [];
}

/// <summary>Picking and changing what is on a board: elements, tracks, vias.</summary>
public sealed partial class Board
{
    /// <summary>The element whose package covers <paramref name="p"/>; the smallest where several do.</summary>
    public Element? ElementAt(Point p) => Elements.Values
        .Select(e => (Element: e, Bounds: PackageOf(e) is { } package ? SheetView.OfGraphics(package.Drawing()).Bounds() : null))
        .Where(x => x.Bounds is { } b && Contains(x.Element, b, p))
        .OrderBy(x => x.Bounds!.Value.Width * x.Bounds.Value.Height)
        .Select(x => x.Element)
        .FirstOrDefault();

    // Whether p lies in the package's extent, taken back into the package's own coordinates.
    private static bool Contains(Element element, Rect bounds, Point p)
    {
        // Transform.Apply turns, then mirrors: undone the other way round.
        var d = p - element.Position;
        if (element.Rotation.Mirror)
            d = new Point(-d.X, d.Y);
        var a = -element.Rotation.Angle * Math.PI / 180;
        var local = new Point(d.X * Math.Cos(a) - d.Y * Math.Sin(a), d.X * Math.Sin(a) + d.Y * Math.Cos(a));
        return local.X >= bounds.Min.X && local.X <= bounds.Max.X && local.Y >= bounds.Min.Y && local.Y <= bounds.Max.Y;
    }

    /// <summary>The pad or SMD under <paramref name="p"/>, with the signal it is connected to (if any).</summary>
    public (string Element, string Pad, Point At, int Layer, Signal? Signal)? PadAt(Point p, double radius)
    {
        var hit = PadPositions()
            .Where(x => x.At.DistanceTo(p) <= Math.Max(radius, x.Reach))
            .OrderBy(x => x.At.DistanceTo(p))
            .Select(x => ((string, string, Point, int, double)?)x)
            .FirstOrDefault();
        if (hit is not var (element, pad, at, layer, _))
            return null;
        return (element, pad, at, layer, Signals.FirstOrDefault(s => s.Contacts.Contains((element, pad))));
    }

    /// <summary>The copper track nearest <paramref name="p"/> (within its width or the radius), with its signal.</summary>
    public (Signal Signal, Wire Wire)? TrackAt(Point p, double radius) => Signals
        .SelectMany(s => s.Wires.Where(w => w.Layer is >= 1 and <= 16).Select(w => (Signal: s, Wire: w)))
        .Where(x => x.Wire.DistanceTo(p) <= Math.Max(radius, x.Wire.Width / 2))
        .OrderBy(x => x.Wire.DistanceTo(p))
        .Select(x => ((Signal, Wire)?)x)
        .FirstOrDefault();

    public (Signal Signal, Via Via)? ViaAt(Point p, double radius) => Signals
        .SelectMany(s => s.Vias.Select(v => (Signal: s, Via: v)))
        .Where(x => x.Via.Position.DistanceTo(p) <= Math.Max(radius, x.Via.ShownDiameter / 2))
        .OrderBy(x => x.Via.Position.DistanceTo(p))
        .Select(x => ((Signal, Via)?)x)
        .FirstOrDefault();

    /// <summary>Moves an element and its placed texts.</summary>
    public void Move(Element element, Point delta) => Follow(element, () =>
    {
        element.Position += delta;
        foreach (var attribute in element.Attributes.Where(a => a.Position is not null))
            attribute.Position += delta;
    });

    /// <summary>Turns an element a quarter counter-clockwise round its origin, its placed texts with it.</summary>
    public void Rotate(Element element) => Follow(element, () =>
    {
        element.Rotation = element.Rotation.Rotated90();
        foreach (var attribute in element.Attributes.Where(a => a.Position is not null))
        {
            attribute.Position = GeometryMath.Rotate90(attribute.Position!.Value, element.Position);
            attribute.Rotation = attribute.Rotation.Rotated90();
        }
    });

    /// <summary>Turns an element by any angle (counter-clockwise, degrees) round its origin, its placed texts with it.</summary>
    public void Turn(Element element, double degrees) => Follow(element, () =>
    {
        var r = element.Rotation;
        element.Rotation = r with { Angle = GeometryMath.NormalizeAngle(r.Angle + degrees) };
        var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
        foreach (var attribute in element.Attributes.Where(a => a.Position is not null))
        {
            var d = attribute.Position!.Value - element.Position;
            attribute.Position = element.Position + new Point(d.X * cos - d.Y * sin, d.X * sin + d.Y * cos);
            attribute.Rotation = attribute.Rotation with { Angle = GeometryMath.NormalizeAngle(attribute.Rotation.Angle + degrees) };
        }
    });

    /// <summary>Sets an element's rotation as Eagle writes it (=MR90): the side first, then the angle, then spin.</summary>
    public void SetRotation(Element element, Rotation rotation)
    {
        if (element.Rotation.Mirror != rotation.Mirror)
            Flip(element);
        var turn = GeometryMath.NormalizeAngle(rotation.Angle - element.Rotation.Angle);
        if (Math.Abs(turn) > 1e-9)
            Turn(element, turn);
        element.Rotation = element.Rotation with { Spin = rotation.Spin };
    }

    /// <summary>Puts an element on the other side (Eagle's MIRROR): mirrored left to right round its origin, its texts to the other side's layers.</summary>
    public void Flip(Element element) => Follow(element, () =>
    {
        element.Rotation = element.Rotation.Mirrored();
        foreach (var attribute in element.Attributes.Where(a => a.Position is not null))
        {
            attribute.Position = GeometryMath.MirrorX(attribute.Position!.Value, element.Position);
            attribute.Rotation = attribute.Rotation.Mirrored();
            attribute.Layer = Flip(attribute.Layer);
        }
    });

    /// <summary>
    /// Makes a change to an element and lets the tracks that end on its pads follow (Eagle's rubber band): each
    /// track end that was on a pad moves to where that pad is now; on an SMD that changed side, it goes to that layer.
    /// </summary>
    private void Follow(Element element, Action change)
    {
        var before = PadPositions().Where(x => x.Element == element.Name).ToList();
        change();
        var after = PadPositions().Where(x => x.Element == element.Name).ToDictionary(x => x.Pad);
        foreach (var signal in Signals)
        {
            foreach (var wire in signal.Wires.Where(w => w.Layer is >= 1 and <= 16))
            {
                foreach (var pad in before)
                {
                    if ((pad.Layer != 0 && pad.Layer != wire.Layer) || !after.TryGetValue(pad.Pad, out var now))
                        continue;
                    var from = wire.From.DistanceTo(pad.At) < 1e-4;
                    var to = wire.To.DistanceTo(pad.At) < 1e-4;
                    if (!from && !to)
                        continue;
                    if (from)
                        wire.From = now.At;
                    if (to)
                        wire.To = now.At;
                    if (now.Layer != 0)
                        wire.Layer = now.Layer;
                }
            }
        }
    }

    /// <summary>
    /// The tracks and vias joined to <paramref name="wire"/> (or the via) on its signal, up to the pads: what
    /// RIPUP takes back to an airwire. With <paramref name="sameLayer"/> it keeps to the clicked track's layer: vias
    /// stay, and the run goes on only along tracks of that layer.
    /// </summary>
    public (List<Wire> Wires, List<Via> Vias) Run(Signal signal, object start, bool sameLayer = false)
    {
        var onlyLayer = sameLayer && start is Wire startWire ? startWire.Layer : 0;
        var pads = PadPositions().Where(p => signal.Contacts.Contains((p.Element, p.Pad))).ToList();
        bool OnPad(Point at, int layer) => pads.Any(p => (p.Layer == 0 || p.Layer == layer) && p.At.DistanceTo(at) <= Math.Max(1e-3, p.Reach * 0.5));
        var wires = new List<Wire>();
        var vias = new List<Via>();
        var ends = new Queue<(Point At, int Layer)>();
        void AddWire(Wire w)
        {
            if (wires.Contains(w))
                return;
            wires.Add(w);
            foreach (var end in new[] { w.From, w.To })
            {
                if (!OnPad(end, w.Layer))
                    ends.Enqueue((end, w.Layer));
            }
        }
        void AddVia(Via v)
        {
            if (vias.Contains(v) || onlyLayer != 0)
                return;
            vias.Add(v);
            ends.Enqueue((v.Position, 0));
        }
        if (start is Wire first)
            AddWire(first);
        else if (start is Via via)
            AddVia(via);
        while (ends.Count > 0)
        {
            var (at, layer) = ends.Dequeue();
            foreach (var w in signal.Wires.Where(w => (layer == 0 || w.Layer == layer) && (onlyLayer == 0 || w.Layer == onlyLayer)
                && (w.From.DistanceTo(at) < 1e-4 || w.To.DistanceTo(at) < 1e-4)).ToList())
                AddWire(w);
            foreach (var v in signal.Vias.Where(v => v.Position.DistanceTo(at) < 1e-4).ToList())
                AddVia(v);
        }
        return (wires, vias);
    }

    /// <summary>RIPUP: removes the run of tracks and vias through what was clicked; the ratsnest shows the airwire again.</summary>
    public void Ripup(Signal signal, object start)
    {
        var (wires, vias) = Run(signal, start);
        signal.Wires.RemoveAll(wires.Contains);
        signal.Vias.RemoveAll(vias.Contains);
    }

    /// <summary>The signal whose copper is at <paramref name="p"/> on <paramref name="layer"/> (a pad, a track end or a via), for ROUTE to start or end on.</summary>
    public (Signal Signal, Point At)? SignalAt(Point p, int layer, double radius)
    {
        if (PadAt(p, radius) is { Signal: { } padSignal } pad && (pad.Layer == 0 || pad.Layer == layer))
            return (padSignal, pad.At);
        if (ViaAt(p, radius) is var (viaSignal, via))
            return (viaSignal, via.Position);
        if (TrackAt(p, radius) is var (trackSignal, wire) && wire.Layer == layer)
        {
            var end = wire.From.DistanceTo(p) <= wire.To.DistanceTo(p) ? wire.From : wire.To;
            return (trackSignal, end.DistanceTo(p) <= Math.Max(radius, wire.Width) ? end : p);
        }
        return null;
    }

    /// <summary>SPLIT: a track cut in two at <paramref name="at"/> (on it), giving a corner that can be moved.</summary>
    public Wire Split(Signal signal, Wire wire, Point at)
    {
        var second = wire.Clone();
        second.Source = null;
        second.From = at;
        second.Curve = 0;
        wire.To = at;
        wire.Curve = 0;
        signal.Wires.Insert(signal.Wires.IndexOf(wire) + 1, second);
        return second;
    }

    /// <summary>RIPUP on one layer: the run through a track, along that layer only (its vias stay).</summary>
    public void RipupOnLayer(Signal signal, Wire start)
    {
        var (wires, _) = Run(signal, start, sameLayer: true);
        signal.Wires.RemoveAll(wires.Contains);
    }

    /// <summary>
    /// RIPUP between two parts: in every signal joining them, each run of tracks and vias that reaches a pad of
    /// both. Returns how many tracks and vias went.
    /// </summary>
    public int RipupBetween(Element a, Element b)
    {
        var removed = 0;
        var pads = PadPositions().ToList();
        foreach (var signal in Signals.Where(s => s.Contacts.Any(c => c.Element == a.Name) && s.Contacts.Any(c => c.Element == b.Name)))
        {
            var seen = new HashSet<object>();
            var take = new List<(List<Wire> Wires, List<Via> Vias)>();
            foreach (var start in signal.Wires.Where(w => w.Layer is >= 1 and <= 16).Cast<object>().Concat(signal.Vias).ToList())
            {
                if (seen.Contains(start))
                    continue;
                var run = Run(signal, start);
                foreach (var item in run.Wires.Cast<object>().Concat(run.Vias))
                    seen.Add(item);
                // The pads of this signal the run reaches, by their element.
                var reached = pads.Where(p => signal.Contacts.Contains((p.Element, p.Pad))
                        && (run.Wires.Any(w => (p.Layer == 0 || p.Layer == w.Layer) && (w.From.DistanceTo(p.At) <= Math.Max(1e-3, p.Reach * 0.5) || w.To.DistanceTo(p.At) <= Math.Max(1e-3, p.Reach * 0.5)))
                            || run.Vias.Any(v => v.Position.DistanceTo(p.At) <= Math.Max(1e-3, p.Reach * 0.5))))
                    .Select(p => p.Element).ToHashSet();
                if (reached.Contains(a.Name) && reached.Contains(b.Name))
                    take.Add(run);
            }
            foreach (var (wires, vias) in take)
            {
                removed += signal.Wires.RemoveAll(wires.Contains) + signal.Vias.RemoveAll(vias.Contains);
            }
        }
        return removed;
    }

    /// <summary>RIPUP @: copper polygons back to their outline (not poured) until the next RATSNEST.</summary>
    public int Unpour(IEnumerable<Signal> signals)
    {
        var polygons = signals.SelectMany(s => s.Polygons).Where(Poured.ContainsKey).ToList();
        foreach (var polygon in polygons)
            Poured.Remove(polygon);
        return polygons.Count;
    }

    /// <summary>RIPUP of a whole signal: all its tracks and vias go; its pads show airwires again.</summary>
    public void RipupSignal(Signal signal)
    {
        signal.Wires.RemoveAll(w => w.Layer is >= 1 and <= 16);
        signal.Vias.Clear();
    }

    /// <summary>RIPUP of everything: every signal's tracks and vias.</summary>
    public void RipupAll()
    {
        foreach (var signal in Signals)
            RipupSignal(signal);
    }

    /// <summary>Renames an element, its pads' places in the signals following.</summary>
    public void RenameElement(Element element, string name)
    {
        if (Elements.ContainsKey(name))
            throw new ArgumentException($"There is already a part called {name}.", nameof(name));
        Elements.Remove(element.Name);
        foreach (var signal in Signals)
        {
            for (var i = 0; i < signal.Contacts.Count; i++)
            {
                if (signal.Contacts[i].Element == element.Name)
                    signal.Contacts[i] = (name, signal.Contacts[i].Pad);
            }
        }
        element.Name = name;
        Elements[name] = element;
    }

    /// <summary>
    /// SMASH: the element's name and value become texts of their own, placed where the package draws them, to be
    /// moved apart from the part. Smashed again, they go back into the package's places.
    /// </summary>
    public void Smash(Element element, bool smash)
    {
        element.Attributes.RemoveAll(a => a.Position is not null && a.Name is "NAME" or "VALUE");
        element.Smashed = smash;
        if (!smash || PackageOf(element) is not { } package)
            return;
        var transform = element.Transform;
        foreach (var text in package.Graphics.Texts.Where(t => t.Value is ">NAME" or ">VALUE"))
        {
            var rotation = new Rotation(GeometryMath.NormalizeAngle(text.Rotation.Angle + (element.IsBottom ? -1 : 1) * element.Rotation.Angle),
                text.Rotation.Mirror ^ element.IsBottom);
            element.Attributes.Add(new PlacedAttribute
            {
                Name = text.Value[1..],
                Position = transform.Apply(text.Position),
                Size = text.Size,
                Layer = element.IsBottom ? Flip(text.Layer) : text.Layer,
                Rotation = rotation,
                Align = text.Align,
                Font = text.Font,
                Ratio = text.Ratio,
            });
        }
    }

    /// <summary>A smashed name or value text near <paramref name="p"/>, for MOVE and DELETE.</summary>
    public (Element Element, PlacedAttribute Attribute)? AttributeAt(Point p, double radius) => Elements.Values
        .Where(e => e.Smashed)
        .SelectMany(e => e.Attributes.Where(a => a.Position is not null && a.Display != AttributeDisplay.Off).Select(a => (Element: e, Attribute: a)))
        .Where(x => x.Attribute.Position!.Value.DistanceTo(p) <= Math.Max(radius, x.Attribute.Size))
        .OrderBy(x => x.Attribute.Position!.Value.DistanceTo(p))
        .Select(x => ((Element, PlacedAttribute)?)x)
        .FirstOrDefault();

    /// <summary>What is drawn on the board itself (not in a package) near <paramref name="p"/>: a line, circle, rectangle, polygon, text or hole.</summary>
    public object? DrawingAt(Point p, double radius)
    {
        var best = (Item: (object?)null, Distance: double.MaxValue);
        void Consider(object item, double distance)
        {
            if (distance <= radius && distance < best.Distance)
                best = (item, distance);
        }
        foreach (var w in Plain.Wires)
            Consider(w, Math.Max(0, w.DistanceTo(p) - w.Width / 2));
        foreach (var c in Plain.Circles)
            Consider(c, c.Width == 0 ? Math.Max(0, c.Center.DistanceTo(p) - c.Radius) : Math.Abs(c.Center.DistanceTo(p) - c.Radius));
        foreach (var t in Plain.Texts)
            Consider(t, Math.Max(0, t.Position.DistanceTo(p) - t.Size));
        foreach (var h in Holes)
            Consider(h, Math.Max(0, h.Position.DistanceTo(p) - h.Drill / 2));
        foreach (var d in Plain.Dimensions)
            Consider(d, d.DistanceTo(p));
        foreach (var r in Plain.Rectangles)
        {
            var inside = p.X >= r.Min.X && p.X <= r.Max.X && p.Y >= r.Min.Y && p.Y <= r.Max.Y;
            Consider(r, inside ? 0 : double.MaxValue);
        }
        foreach (var poly in Plain.Polygons.Concat(Signals.SelectMany(s => s.Polygons)))
        {
            var edge = Enumerable.Range(0, poly.Vertices.Count)
                .Min(i => new Wire { From = poly.Vertices[i], To = poly.Vertices[(i + 1) % poly.Vertices.Count] }.DistanceTo(p));
            Consider(poly, edge);
        }
        return best.Item;
    }

    /// <summary>The signal a polygon belongs to, if it is a copper polygon of one.</summary>
    public Signal? SignalOf(Polygon polygon) => Signals.FirstOrDefault(s => s.Polygons.Contains(polygon));

    /// <summary>GROUP: what lies in the rectangle: parts (by origin), tracks and lines (both ends), vias, drawing, texts and holes.</summary>
    public BoardGroup GroupIn(Point a, Point b)
    {
        var (min, max) = (new Point(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)), new Point(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)));
        bool In(Point p) => p.X >= min.X && p.X <= max.X && p.Y >= min.Y && p.Y <= max.Y;
        var group = new BoardGroup();
        group.Elements.AddRange(Elements.Values.Where(e => In(e.Position) && !e.Locked));
        foreach (var signal in Signals)
        {
            group.Wires.AddRange(signal.Wires.Where(w => In(w.From) && In(w.To)));
            group.Vias.AddRange(signal.Vias.Where(v => In(v.Position)));
            group.Polygons.AddRange(signal.Polygons.Where(p => p.Vertices.All(In)));
        }
        group.Wires.AddRange(Plain.Wires.Where(w => In(w.From) && In(w.To)));
        group.Polygons.AddRange(Plain.Polygons.Where(p => p.Vertices.All(In)));
        group.Circles.AddRange(Plain.Circles.Where(c => In(c.Center)));
        group.Rectangles.AddRange(Plain.Rectangles.Where(r => In(r.Min) && In(r.Max)));
        group.Texts.AddRange(Plain.Texts.Where(t => In(t.Position)));
        group.Holes.AddRange(Holes.Where(h => In(h.Position)));
        group.Dimensions.AddRange(Plain.Dimensions.Where(d => d.Points.All(In)));
        return group;
    }

    /// <summary>
    /// Moves a group: its parts (with their texts), tracks, vias and drawing. Tracks outside the group that end on
    /// what moves (a pad, a via, a track end of the group) stretch to follow, as with one part.
    /// </summary>
    public void MoveGroup(BoardGroup group, Point delta)
    {
        var moving = new List<(Point At, int Layer)>();
        var names = group.Elements.Select(e => e.Name).ToHashSet();
        moving.AddRange(PadPositions().Where(p => names.Contains(p.Element)).Select(p => (p.At, p.Layer)));
        moving.AddRange(group.Vias.Select(v => (v.Position, 0)));
        moving.AddRange(group.Wires.SelectMany(w => new[] { (w.From, w.Layer), (w.To, w.Layer) }));
        bool Moves(Point p, int layer) => moving.Any(m => (m.Layer == 0 || m.Layer == layer) && m.At.DistanceTo(p) < 1e-4);

        var inGroup = group.Wires.ToHashSet();
        foreach (var wire in Signals.SelectMany(s => s.Wires).Concat(Plain.Wires).Where(w => !inGroup.Contains(w)))
        {
            var (from, to) = (Moves(wire.From, wire.Layer), Moves(wire.To, wire.Layer));
            if (from)
                wire.From += delta;
            if (to)
                wire.To += delta;
        }
        foreach (var element in group.Elements)
        {
            element.Position += delta;
            foreach (var attribute in element.Attributes.Where(a => a.Position is not null))
                attribute.Position += delta;
        }
        foreach (var wire in group.Wires)
        {
            wire.From += delta;
            wire.To += delta;
        }
        foreach (var via in group.Vias)
            via.Position += delta;
        foreach (var polygon in group.Polygons)
            polygon.Vertices = polygon.Vertices.Select(v => v + delta).ToList();
        foreach (var circle in group.Circles)
            circle.Center += delta;
        foreach (var rectangle in group.Rectangles)
        {
            rectangle.Min += delta;
            rectangle.Max += delta;
        }
        foreach (var text in group.Texts)
            text.Position += delta;
        foreach (var hole in group.Holes)
            hole.Position += delta;
        foreach (var dimension in group.Dimensions)
            dimension.Move(delta);
    }

    /// <summary>Deletes a group's tracks, vias and drawing (parts are deleted in the schematic).</summary>
    public void DeleteGroup(BoardGroup group)
    {
        foreach (var signal in Signals)
        {
            signal.Wires.RemoveAll(group.Wires.Contains);
            signal.Vias.RemoveAll(group.Vias.Contains);
            signal.Polygons.RemoveAll(group.Polygons.Contains);
        }
        Plain.Wires.RemoveAll(group.Wires.Contains);
        Plain.Polygons.RemoveAll(group.Polygons.Contains);
        Plain.Circles.RemoveAll(group.Circles.Contains);
        Plain.Rectangles.RemoveAll(group.Rectangles.Contains);
        Plain.Texts.RemoveAll(group.Texts.Contains);
        Holes.RemoveAll(group.Holes.Contains);
        Plain.Dimensions.RemoveAll(group.Dimensions.Contains);
        foreach (var polygon in group.Polygons)
            Poured.Remove(polygon);
    }

    public BoardSnapshot Capture() => new(
        Elements.Values.Select(e => new ElementState(e, e.Name, e.Value, e.LibraryKey, e.Package, e.Position, e.Rotation, e.Smashed, e.Locked,
            e.Attributes.Select(a => a.Clone()).ToList()) { Populate = e.Populate }).ToList(),
        Signals.Select(s => new SignalState(s, s.Name, s.Class, s.Contacts.ToList(), s.Wires.Select(w => w.Clone()).ToList(),
            s.Vias.Select(v => v.Clone()).ToList(), s.Polygons.Select(p => (p, p.Clone())).ToList())).ToList(),
        Plain.Wires.Select(w => w.Clone()).ToList(), Plain.Circles.Select(c => c.Clone()).ToList(),
        Plain.Polygons.Select(p => (p, p.Clone())).ToList(), Plain.Rectangles.Select(r => r.Clone()).ToList(),
        Plain.Texts.Select(t => t.Clone()).ToList(), Holes.Select(h => h.Clone()).ToList())
        {
            Rules = Rules.Clone(),
            Poured = new Dictionary<Polygon, IReadOnlyList<Polygon>>(Poured),
            Dimensions = Plain.Dimensions.Select(d => d.Clone()).ToList(),
        };

    public void Restore(BoardSnapshot snapshot)
    {
        Elements.Clear();
        foreach (var state in snapshot.Elements)
        {
            var e = state.Element;
            e.Name = state.Name;
            e.Value = state.Value;
            e.LibraryKey = state.LibraryKey;
            e.Package = state.Package;
            e.Position = state.Position;
            e.Rotation = state.Rotation;
            e.Smashed = state.Smashed;
            e.Locked = state.Locked;
            e.Populate = state.Populate;
            e.Attributes.Clear();
            e.Attributes.AddRange(state.Attributes.Select(a => a.Clone()));
            Elements[e.Name] = e;
        }
        Signals.Clear();
        foreach (var state in snapshot.Signals)
        {
            var s = state.Signal;
            s.Name = state.Name;
            s.Class = state.Class;
            s.Contacts.Clear();
            s.Contacts.AddRange(state.Contacts);
            s.Wires.Clear();
            s.Wires.AddRange(state.Wires.Select(w => w.Clone()));
            s.Vias.Clear();
            s.Vias.AddRange(state.Vias.Select(v => v.Clone()));
            s.Polygons.Clear();
            s.Polygons.AddRange(state.Polygons.Select(p => Back(p.Polygon, p.Was)));
            Signals.Add(s);
        }
        Plain.Wires.Clear();
        Plain.Wires.AddRange(snapshot.Wires.Select(w => w.Clone()));
        Plain.Circles.Clear();
        Plain.Circles.AddRange(snapshot.Circles.Select(c => c.Clone()));
        Plain.Polygons.Clear();
        Plain.Polygons.AddRange(snapshot.Polygons.Select(p => Back(p.Polygon, p.Was)));
        Plain.Rectangles.Clear();
        Plain.Rectangles.AddRange(snapshot.Rectangles.Select(r => r.Clone()));
        Plain.Texts.Clear();
        Plain.Texts.AddRange(snapshot.Texts.Select(t => t.Clone()));
        Holes.Clear();
        Holes.AddRange(snapshot.Holes.Select(h => h.Clone()));
        Plain.Dimensions.Clear();
        Plain.Dimensions.AddRange(snapshot.Dimensions.Select(d => d.Clone()));
        if (snapshot.Rules is { } rules)
            Rules.CopyFrom(rules);
        // A pour no longer of this board's polygons is dropped.
        if (snapshot.Poured is { } poured)
        {
            Poured.Clear();
            foreach (var (polygon, fill) in poured)
                Poured[polygon] = fill;
        }
        foreach (var gone in Poured.Keys.Where(p => !Signals.Any(s => s.Polygons.Contains(p))).ToList())
            Poured.Remove(gone);
    }

    // A polygon brought back as it was, keeping the object (its pour stays with it).
    private static Polygon Back(Polygon polygon, Polygon was)
    {
        polygon.Vertices = was.Vertices;
        polygon.Width = was.Width;
        polygon.Layer = was.Layer;
        polygon.Isolate = was.Isolate;
        polygon.Rank = was.Rank;
        polygon.Thermals = was.Thermals;
        polygon.Orphans = was.Orphans;
        return polygon;
    }
}
