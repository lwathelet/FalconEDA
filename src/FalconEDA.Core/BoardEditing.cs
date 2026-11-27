namespace FalconEDA.Core;

/// <summary>A board's editable state, for undo: where the elements are and the signals' tracks and vias.</summary>
public sealed record BoardSnapshot(
    IReadOnlyDictionary<string, (Point Position, Rotation Rotation, IReadOnlyList<PlacedAttribute> Attributes)> Elements,
    IReadOnlyList<(Signal Signal, IReadOnlyList<Wire> Wires, IReadOnlyList<Via> Vias)> Signals);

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
    /// RIPUP takes back to an airwire.
    /// </summary>
    public (List<Wire> Wires, List<Via> Vias) Run(Signal signal, object start)
    {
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
            if (vias.Contains(v))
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
            foreach (var w in signal.Wires.Where(w => (layer == 0 || w.Layer == layer) && (w.From.DistanceTo(at) < 1e-4 || w.To.DistanceTo(at) < 1e-4)).ToList())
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

    public BoardSnapshot Capture() => new(
        Elements.Values.ToDictionary(e => e.Name, e => (e.Position, e.Rotation, (IReadOnlyList<PlacedAttribute>)e.Attributes.Select(a => a.Clone()).ToList())),
        Signals.Select(s => (s, (IReadOnlyList<Wire>)s.Wires.Select(w => w.Clone()).ToList(), (IReadOnlyList<Via>)s.Vias.Select(v => v.Clone()).ToList())).ToList());

    public void Restore(BoardSnapshot snapshot)
    {
        foreach (var (name, (position, rotation, attributes)) in snapshot.Elements)
        {
            if (!Elements.TryGetValue(name, out var element))
                continue;
            element.Position = position;
            element.Rotation = rotation;
            element.Attributes.Clear();
            element.Attributes.AddRange(attributes.Select(a => a.Clone()));
        }
        foreach (var (signal, wires, vias) in snapshot.Signals)
        {
            signal.Wires.Clear();
            signal.Wires.AddRange(wires.Select(w => w.Clone()));
            signal.Vias.Clear();
            signal.Vias.AddRange(vias.Select(v => v.Clone()));
        }
    }
}
