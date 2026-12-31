namespace FalconEDA.Core;

public sealed partial class Sheet
{
    public const int NetLayer = 91;
    public const int BusLayer = 92;
    public const int SymbolLayer = 94;
    public const double DefaultNetWidth = 0.1524;

    private readonly Schematic _owner;

    internal Sheet(Schematic owner) => _owner = owner;

    public Graphics Plain { get; } = new();
    public List<Instance> Instances { get; } = new();
    public List<Net> Nets { get; } = new();
    public List<Net> Busses { get; } = new();

    /// <summary>The sheet's description as stored in the file (Eagle allows HTML in it); DESCRIPTION edits it.</summary>
    public string Description { get; set; } = "";

    /// <summary>The description without HTML, shown in the sheet list (e.g. "PROCESSOR").</summary>
    public string Title => Schematic.PlainDescription(Description);

    /// <summary>What this sheet was read from (the file's XML), so sheets can be added and removed without touching the others.</summary>
    public object? Source { get; set; }

    /// <summary>
    /// A sheet that is a symbol being edited (library editor): its plain drawing is the symbol's, texts such as
    /// &gt;NAME are shown as they are, and it has <see cref="SymbolPins"/>.
    /// </summary>
    public bool IsSymbol { get; set; }

    /// <summary>The pins of the symbol being edited.</summary>
    public List<Pin> SymbolPins { get; } = new();

    /// <summary>A sheet that is a package being edited: board layers, with <see cref="Pads"/>, <see cref="Smds"/> and <see cref="Holes"/>.</summary>
    public bool IsPackage { get; set; }

    public List<Pad> Pads { get; } = new();
    public List<Smd> Smds { get; } = new();
    public List<Hole> Holes { get; } = new();

    /// <summary>A symbol or a package being edited in the library editor.</summary>
    public bool IsLibraryElement => IsSymbol || IsPackage;

    /// <summary>True once the drawing on this sheet has changed; unchanged sheets are saved exactly as they were read.</summary>
    public bool Modified { get; set; }

    /// <summary>Graphic wires that are not part of a net.</summary>
    public List<Wire> Wires => Plain.Wires;

    public IEnumerable<Wire> AllWires() =>
        Wires.Concat(Nets.SelectMany(n => n.Wires)).Concat(Busses.SelectMany(b => b.Wires));

    /// <summary>Every pin of every part on this sheet, with where it connects.</summary>
    public IEnumerable<(PinRef Pin, Point Position)> Pins()
    {
        foreach (var instance in Instances)
        {
            if (_owner.Resolve(instance)?.Symbol is not { } symbol)
                continue;
            foreach (var pin in symbol.Pins)
                yield return (new PinRef(instance.Part, instance.Gate, pin.Name), instance.Transform.Apply(pin.Position));
        }
    }

    public IEnumerable<PinRef> PinsAt(Point p) =>
        Pins().Where(x => GeometryMath.SamePoint(x.Position, p)).Select(x => x.Pin);

    /// <summary>
    /// Adds a net polyline. If either end lands on an existing net, the new
    /// segments join that net, and nets touched at both ends are merged.
    /// Pins under any corner of the polyline are connected to the net.
    /// </summary>
    public Net AddNet(IReadOnlyList<Point> points, double width = DefaultNetWidth, string? name = null)
    {
        if (points.Count < 2)
            throw new ArgumentException("A net needs at least two points.", nameof(points));
        return AddNet(Segments(points, width, NetLayer).ToList(), name);
    }

    /// <summary>
    /// Adds net wires drawn one after the other (straight pieces and arcs). A new net gets
    /// <paramref name="netClass"/>; joining an existing net keeps that net's class, as in Eagle.
    /// </summary>
    public Net AddNet(IReadOnlyList<Wire> wires, string? name = null, int netClass = 0)
    {
        if (wires.Count == 0)
            throw new ArgumentException("A net needs at least one wire.", nameof(wires));

        var first = wires[0].From;
        var last = wires[^1].To;
        var pins = wires.SelectMany(w => new[] { w.From, w.To }).SelectMany(PinsAt).Distinct().ToList();

        // A pin that is already on a net brings that net in too, even where no wire touches.
        var touched = Nets.Where(n => n.Touches(first) || n.Touches(last) || n.PinRefs.Any(pins.Contains)).ToList();
        var target = (name is null ? null : Nets.FirstOrDefault(n => n.Name == name)) ?? touched.FirstOrDefault();
        if (target is null)
        {
            target = new Net { Name = name ?? _owner.NextNetName(), Class = netClass };
            Nets.Add(target);
        }

        foreach (var other in touched.Where(n => n != target))
        {
            target.Wires.AddRange(other.Wires);
            target.Labels.AddRange(other.Labels);
            target.Junctions.AddRange(other.Junctions);
            target.PinRefs.AddRange(other.PinRefs);
            Nets.Remove(other);
        }

        target.Wires.AddRange(wires);
        target.PinRefs.AddRange(pins.Where(p => !target.PinRefs.Contains(p)));
        Modified = true;
        return target;
    }

    public void AddWire(IReadOnlyList<Point> points, double width, int layer)
    {
        if (points.Count < 2)
            throw new ArgumentException("A wire needs at least two points.", nameof(points));
        // Eagle rejects a file with plain wires on the Nets or Busses layer; those layers belong to nets and busses.
        if (layer is NetLayer or BusLayer)
            throw new ArgumentException($"Layer {layer} is only for nets and busses.", nameof(layer));
        AddWire(Segments(points, width, layer).ToList());
    }

    /// <summary>Adds plain wires (straight pieces and arcs) that are not on a net.</summary>
    public void AddWire(IReadOnlyList<Wire> wires)
    {
        if (wires.Any(w => w.Layer is NetLayer or BusLayer))
            throw new ArgumentException("Layers 91 and 92 are only for nets and busses.", nameof(wires));
        Wires.AddRange(wires);
        Modified = true;
    }

    /// <summary>The wire segment nearest to <paramref name="p"/> within <paramref name="radius"/>, if any.</summary>
    public Wire? FindNearest(Point p, double radius) => AllWires()
        .Select(w => (Wire: w, Distance: w.DistanceTo(p)))
        .Where(x => x.Distance <= radius)
        .OrderBy(x => x.Distance)
        .Select(x => x.Wire)
        .FirstOrDefault();

    /// <summary>
    /// Deletes a wire. If that cuts a net in two, the largest piece keeps the
    /// name and the others become new nets, so they are no longer connected.
    /// Pins follow the piece they touch; a pin left without a wire is disconnected.
    /// </summary>
    public void Delete(Wire wire)
    {
        Modified = true;
        if (Wires.Remove(wire))
            return;

        var list = Busses.Any(b => b.Wires.Contains(wire)) ? Busses : Nets;
        var net = list.First(n => n.Wires.Contains(wire));
        var groups = Net.ConnectedGroups(net.Wires);
        var piece = groups.First(g => g.Contains(wire));
        // The labels of this segment: those nearest to its wires.
        var pieceLabels = net.Labels.Where(l => groups.MinBy(g => g.Min(w => w.DistanceTo(l.Position))) == piece).ToList();
        net.Wires.Remove(wire);
        piece.Remove(wire);

        // A segment deleted entirely takes its labels along, as in Eagle: they would name nothing any more.
        if (piece.Count == 0)
            net.Labels.RemoveAll(pieceLabels.Contains);

        var newNets = new List<Net>();
        if (list == Nets)
        {
            foreach (var group in Net.ConnectedGroups(piece).OrderByDescending(g => g.Count).Skip(1))
            {
                var newNet = new Net { Name = _owner.NextNetName(), Class = net.Class };
                foreach (var w in group)
                    net.Wires.Remove(w);
                newNet.Wires.AddRange(group);
                newNet.Labels.AddRange(net.Labels.Where(l => NearestGroupIs(group, net.Wires, l.Position)));
                net.Labels.RemoveAll(newNet.Labels.Contains);
                Nets.Add(newNet);
                newNets.Add(newNet);
            }
            ReassignPins(net, newNets);
        }

        // Two pins joined directly still make a net without any wire.
        if (net.Wires.Count == 0 && net.PinRefs.Count < 2)
            list.Remove(net);
    }

    private void ReassignPins(Net net, List<Net> newNets)
    {
        var pins = net.PinRefs.Select(r => (Ref: r, Position: _owner.PinPosition(this, r))).ToList();
        net.PinRefs.Clear();
        var candidates = newNets.Prepend(net).ToList();

        foreach (var (pinRef, position) in pins)
        {
            if (position is not { } p)
            {
                net.PinRefs.Add(pinRef);
                continue;
            }

            if (candidates.FirstOrDefault(n => n.Touches(p)) is { } owner)
                owner.PinRefs.Add(pinRef);
            else if (pins.Any(o => o.Ref != pinRef && o.Position is { } q && GeometryMath.SamePoint(p, q)))
                net.PinRefs.Add(pinRef);
        }
    }

    public bool DeleteNearest(Point p, double radius)
    {
        var wire = FindNearest(p, radius);
        if (wire is null)
            return false;
        Delete(wire);
        return true;
    }

    public SheetSnapshot Capture() => new(
        Nets.Select(n => n.Clone()).ToList(),
        Busses.Select(b => b.Clone()).ToList(),
        Wires.Select(w => w.Clone()).ToList(),
        Instances.Select(i => i.Clone()).ToList(),
        _owner.Parts.Values.ToList(),
        _owner.Libraries.ToList(),
        Plain.Circles.Select(c => c.Clone()).ToList(),
        Plain.Polygons.Select(p => p.Clone()).ToList(),
        Plain.Rectangles.Select(r => r.Clone()).ToList(),
        Plain.Texts.Select(t => t.Clone()).ToList(),
        Description,
        _owner.Description,
        SymbolPins.Select(p => p.Clone()).ToList(),
        Pads.Select(p => p.Clone()).ToList(),
        Smds.Select(s => s.Clone()).ToList(),
        Holes.Select(h => h.Clone()).ToList())
    {
        Variants = _owner.Variants.ToList(),
        CurrentVariant = _owner.CurrentVariant,
        Dimensions = Plain.Dimensions.Select(d => d.Clone()).ToList(),
    };

    public void Restore(SheetSnapshot snapshot)
    {
        Modified = true;
        Nets.Clear();
        Nets.AddRange(snapshot.Nets.Select(n => n.Clone()));
        Busses.Clear();
        Busses.AddRange(snapshot.Busses.Select(b => b.Clone()));
        Wires.Clear();
        Wires.AddRange(snapshot.Wires.Select(w => w.Clone()));
        Instances.Clear();
        Instances.AddRange(snapshot.Instances.Select(i => i.Clone()));
        Plain.Circles.Clear();
        Plain.Circles.AddRange(snapshot.Circles.Select(c => c.Clone()));
        Plain.Polygons.Clear();
        Plain.Polygons.AddRange(snapshot.Polygons.Select(p => p.Clone()));
        Plain.Rectangles.Clear();
        Plain.Rectangles.AddRange(snapshot.Rectangles.Select(r => r.Clone()));
        Plain.Texts.Clear();
        Plain.Texts.AddRange(snapshot.Texts.Select(t => t.Clone()));
        if (snapshot.Dimensions is { } dimensions)
        {
            Plain.Dimensions.Clear();
            Plain.Dimensions.AddRange(dimensions.Select(d => d.Clone()));
        }
        SymbolPins.Clear();
        SymbolPins.AddRange(snapshot.SymbolPins.Select(p => p.Clone()));
        Pads.Clear();
        Pads.AddRange(snapshot.Pads.Select(p => p.Clone()));
        Smds.Clear();
        Smds.AddRange(snapshot.Smds.Select(s => s.Clone()));
        Holes.Clear();
        Holes.AddRange(snapshot.Holes.Select(h => h.Clone()));
        Description = snapshot.Description;
        if (_owner.Description != snapshot.SchematicDescription)
        {
            _owner.Description = snapshot.SchematicDescription;
            _owner.PartsModified = true;
        }

        // Parts and libraries belong to the whole schematic, but only change together with the sheet being edited.
        _owner.Parts.Clear();
        foreach (var part in snapshot.Parts)
            _owner.Parts[part.Name] = part;
        _owner.Libraries.Clear();
        foreach (var (key, library) in snapshot.Libraries)
            _owner.Libraries[key] = library;
        if (snapshot.Variants is { } variants)
        {
            _owner.Variants.Clear();
            _owner.Variants.AddRange(variants);
            _owner.CurrentVariant = snapshot.CurrentVariant ?? "";
        }
    }

    private static bool NearestGroupIs(List<Wire> group, List<Wire> others, Point p) =>
        group.Min(w => w.DistanceTo(p)) < others.Min(w => w.DistanceTo(p));

    private static IEnumerable<Wire> Segments(IReadOnlyList<Point> points, double width, int layer)
    {
        for (var i = 1; i < points.Count; i++)
        {
            if (!GeometryMath.SamePoint(points[i - 1], points[i]))
                yield return new Wire { From = points[i - 1], To = points[i], Width = width, Layer = layer };
        }
    }
}

/// <summary>The editable content of a sheet, for undo.</summary>
public sealed record SheetSnapshot(
    IReadOnlyList<Net> Nets,
    IReadOnlyList<Net> Busses,
    IReadOnlyList<Wire> Wires,
    IReadOnlyList<Instance> Instances,
    IReadOnlyList<Part> Parts,
    IReadOnlyList<KeyValuePair<string, Library>> Libraries,
    IReadOnlyList<Circle> Circles,
    IReadOnlyList<Polygon> Polygons,
    IReadOnlyList<Rectangle> Rectangles,
    IReadOnlyList<Text> Texts,
    string Description,
    string SchematicDescription,
    IReadOnlyList<Pin> SymbolPins,
    IReadOnlyList<Pad> Pads,
    IReadOnlyList<Smd> Smds,
    IReadOnlyList<Hole> Holes)
{
    /// <summary>The assembly variants then, and the current one.</summary>
    public IReadOnlyList<string>? Variants { get; init; }
    public string? CurrentVariant { get; init; }

    public IReadOnlyList<Dimension>? Dimensions { get; init; }
}
