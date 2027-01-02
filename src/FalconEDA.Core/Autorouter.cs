using System.Diagnostics;
using Clipper2Lib;

namespace FalconEDA.Core;

/// <summary>The preferred direction of tracks on a layer, as the autorouter weighs it.</summary>
public enum RouteDirection { Any, Horizontal, Vertical, Off }

/// <summary>How the autorouter works: layers, grid, costs and limits.</summary>
public sealed class AutorouteOptions
{
    /// <summary>The copper layers tracks may run on, with their preferred direction; null: top and bottom, any direction.</summary>
    public Dictionary<int, RouteDirection>? Layers { get; set; }

    /// <summary>The routing grid in mm; 0: a quarter of the smallest track width plus clearance (0.05 to 0.15 mm).</summary>
    public double Grid { get; set; }

    /// <summary>What a via costs, as a length of track in mm.</summary>
    public double ViaCost { get; set; } = 2.0;

    /// <summary>How much dearer a step against a layer's preferred direction is (1: no difference).</summary>
    public double WrongDirection { get; set; } = 1.6;

    /// <summary>A track wider than a pad it goes to narrows to the smallest width (the design rules') round that pad.</summary>
    public bool NarrowIntoPads { get; set; } = true;

    /// <summary>The signals to route; null: all of them.</summary>
    public IReadOnlyCollection<string>? Signals { get; set; }

    /// <summary>At most this many rounds of ripping up and routing again the signals that still cross others.</summary>
    public int MaxPasses { get; set; } = 300;

    /// <summary>At most this long in all; what is not routed by then is left as airwires.</summary>
    public TimeSpan TimeLimit { get; set; } = TimeSpan.FromMinutes(3);

    public CancellationToken Cancel { get; set; }
    public IProgress<string>? Progress { get; set; }
}

/// <summary>The autorouter's tracks and vias for each signal, not yet on the board, and how it went.</summary>
public sealed class AutoroutePlan
{
    public required AutorouteResult Result { get; init; }
    public List<(Signal Signal, List<Wire> Wires, List<Via> Vias)> Additions { get; } = new();

    /// <summary>Adds the tracks and vias to their signals.</summary>
    public void Apply()
    {
        foreach (var (signal, wires, vias) in Additions)
        {
            signal.Wires.AddRange(wires);
            signal.Vias.AddRange(vias);
        }
    }
}

/// <summary>What the autorouter did.</summary>
public sealed record AutorouteResult(int Connections, int Routed, int Vias, double Length, int Passes, TimeSpan Time, IReadOnlyList<string> Unrouted)
{
    public double Completion => Connections == 0 ? 1 : (double)Routed / Connections;

    public override string ToString() =>
        $"{Routed} of {Connections} connections routed ({Completion:P1}), {Vias} vias, {Length:0} mm of track, {Passes} passes, {Time.TotalSeconds:0.0} s";
}

/// <summary>
/// The autorouter: every connection of the ratsnest routed on a grid over the chosen layers, with vias where they
/// help. Signals are first routed freely, crossing each other if they must; then those that cross are ripped up
/// and routed again, round after round, with crowded places growing dearer each time (negotiated congestion), until
/// no signal crosses another. Tracks keep the design rules' clearances, from the board's edge too.
/// </summary>
public static class Autorouter
{
    /// <summary>Routes the board: <see cref="Plan"/> and then <see cref="AutoroutePlan.Apply"/>.</summary>
    public static AutorouteResult Route(Board board, AutorouteOptions? options = null)
    {
        var plan = Plan(board, options);
        plan.Apply();
        return plan.Result;
    }

    /// <summary>
    /// Works out the tracks and vias without changing the board (it may run on another thread while the board
    /// is left alone); <see cref="AutoroutePlan.Apply"/> then adds them.
    /// </summary>
    public static AutoroutePlan Plan(Board board, AutorouteOptions? options = null) => new Run(board, options ?? new AutorouteOptions()).Go();

    private sealed class Net
    {
        public required Signal Signal { get; init; }
        public int Id { get; init; }
        public double Width { get; set; }
        public double ViaDrill { get; set; }
        public double ViaRadius { get; set; }
        public int Group { get; set; }
        /// <summary>Round pads too narrow for its width: there the track narrows to the smallest width (2D cells).</summary>
        public HashSet<int>? Neck { get; set; }
        /// <summary>The copper already there, in pieces that are joined (a pad, the tracks on it...): cells on every layer.</summary>
        public List<HashSet<int>> Pieces { get; } = new();
        /// <summary>Where a via joins a piece on a layer tracks do not run on (a plane): 2D cells, by piece.</summary>
        public List<HashSet<int>> ViaTargets { get; } = new();
        public List<Point> Anchors { get; } = new();
        /// <summary>The routed paths: cells (3D) from one piece to another.</summary>
        public List<List<int>> Paths { get; } = new();
        /// <summary>What its tracks and vias keep clear, for each width of track (cells counted in the usage maps).</summary>
        public List<int>[] Stamped { get; set; } = [];
        public List<int>[] ViaStamped { get; set; } = [];
        public int Connections { get; set; }
        public int Failed { get; set; }
        public double Length { get; set; }
    }

    private sealed class Run
    {
        private readonly Board _board;
        private readonly AutorouteOptions _options;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly DesignRules _rules;

        // The grid: all copper layers (tracks run only on those routed), columns and rows.
        private readonly List<int> _copper;
        private readonly bool[] _routed;
        private readonly RouteDirection[] _direction;
        private int _nx, _ny, _nl, _plane;
        private double _x0, _y0, _pitch;

        // Fixed obstacles by track width group: per layer who may be there (0 anyone, n the signal n, -1 nobody).
        private readonly List<double> _widths = new();
        private readonly List<int[][]> _trackOwner = new();
        private readonly List<int[]> _viaOwner = new();

        // What the routed tracks and vias of the signals keep clear, counted (3D and 2D), and the history of crowding.
        private short[][] _usage = [];
        private short[][] _viaUsage = [];
        private float[] _history = [];

        private readonly List<Net> _nets = new();
        private double _clearance, _wireWire;
        private double _maxWidth, _maxViaRadius, _minViaRadius;
        private int _narrow = -1;
        private double[] _groupViaRadius = [];

        // The search's arrays, reused.
        private float[] _cost = [];
        private int[] _parent = [];
        private int[] _seen = [];
        private int[] _target = [];
        private int _stamp, _targetStamp;

        public Run(Board board, AutorouteOptions options)
        {
            _board = board;
            _options = options;
            _rules = board.Rules;
            _copper = CopperGeometry.CopperLayers(board).ToList();
            var layers = options.Layers ?? new Dictionary<int, RouteDirection> { [1] = RouteDirection.Any, [16] = RouteDirection.Any };
            _routed = _copper.Select(l => layers.TryGetValue(l, out var d) && d != RouteDirection.Off).ToArray();
            _direction = _copper.Select(l => layers.GetValueOrDefault(l, RouteDirection.Off)).ToArray();
        }

        // Negotiated congestion: the first rounds route every signal again, later only those crossing; a crossing
        // gets dearer by this much each round, and the places crossed keep a growing cost (history).
        private const int AllRounds = 12;
        private const int Plateau = 15;
        private const double Growth = 1.35;
        private const float HistoryStep = 1f;

        private void Say(string text) => _options.Progress?.Report(text);

        public AutoroutePlan Go()
        {
            Say("Preparing the grid...");
            var items = CopperGeometry.Items(_board, withPours: false);
            _clearance = new[] { "mdWireWire", "mdWirePad", "mdWireVia" }.Max(_rules.Mm);
            _wireWire = _rules.Mm("mdWireWire");
            PrepareNets();
            if (_nets.Count == 0 || !_routed.Any(r => r))
                return new AutoroutePlan { Result = Result(0) };
            PrepareGrid(items);
            PrepareObstacles(items);
            PreparePieces(items);

            _usage = _widths.Select(_ => new short[_nl * _plane]).ToArray();
            _viaUsage = _widths.Select(_ => new short[_plane]).ToArray();
            _groupViaRadius = _widths.Select((_, g) => _nets.Where(n => n.Group == g).Select(n => n.ViaRadius).DefaultIfEmpty(_minViaRadius).Max()).ToArray();
            foreach (var net in _nets)
            {
                net.Stamped = _widths.Select(_ => new List<int>()).ToArray();
                net.ViaStamped = _widths.Select(_ => new List<int>()).ToArray();
            }
            _history = new float[_nl * _plane];
            _cost = new float[_nl * _plane];
            _parent = new int[_nl * _plane];
            _seen = new int[_nl * _plane];
            _target = new int[_nl * _plane];

            // Short signals first: they have the fewest ways round.
            var order = _nets.OrderBy(n => n.Anchors.Count < 2 ? 0 : Spread(n)).ToList();
            var presence = 0.5;
            var passes = 0;
            var conflicted = order;
            var best = int.MaxValue;
            var since = 0;
            // The rounds get at most part of the time: the rest is for ripping up and retrying what is left.
            while (passes < _options.MaxPasses && conflicted.Count > 0 && !OutOfTime() && _clock.Elapsed < _options.TimeLimit * 0.6)
            {
                passes++;
                // The first rounds route every signal again, so those not crossing can make room too; later only those crossing.
                var round = passes <= AllRounds ? order : conflicted;
                _windowed = passes <= AllRounds;
                Say($"Pass {passes}: routing {round.Count} signal(s), {conflicted.Count} crossing...");
                foreach (var net in round)
                {
                    if (OutOfTime())
                        break;
                    RipUp(net);
                    RouteNet(net, presence, hard: false);
                    Stamp(net);
                }
                conflicted = order.Where(Conflicts).ToList();
                foreach (var net in conflicted)
                    AddHistory(net);
                presence = Math.Min(presence * Growth, 1e5);
                // Stop when the rounds no longer bring the crossings down.
                if (conflicted.Count < best)
                    (best, since) = (conflicted.Count, 0);
                else if (passes > AllRounds && ++since >= Plateau)
                    break;
            }

            // What still crosses others is routed once more, now only where it is free; what cannot be is left unrouted.
            conflicted = order.Where(Conflicts).ToList();
            if (conflicted.Count > 0)
            {
                Say($"Clearing {conflicted.Count} signal(s) that still cross...");
                foreach (var net in conflicted)
                    RipUp(net);
                foreach (var net in conflicted)
                {
                    RouteNet(net, presence, hard: true);
                    Stamp(net);
                }
            }

            Improve(order);

            Say("Writing the tracks...");
            var vias = 0;
            var additions = new List<(Signal, List<Wire>, List<Via>)>();
            foreach (var net in _nets)
            {
                var wires = new List<Wire>();
                var netVias = new List<Via>();
                vias += Write(net, wires, netVias);
                if (wires.Count + netVias.Count > 0)
                    additions.Add((net.Signal, wires, netVias));
            }
            var plan = new AutoroutePlan { Result = Result(passes, vias) };
            plan.Additions.AddRange(additions);
            return plan;
        }

        // Each connection still open: routed crossing what it must, the signals it crosses ripped up, then all of them
        // routed again where it is free; kept when fewer connections are left open, undone otherwise.
        private void Improve(List<Net> order)
        {
            for (var round = 0; round < 4 && !OutOfTime(); round++)
            {
                var improved = false;
                foreach (var net in order.Where(n => n.Failed > 0).ToList())
                {
                    if (OutOfTime())
                        break;
                    Say($"Retrying {net.Signal.Name}...");
                    var before = _nets.Sum(n => n.Failed);
                    var saved = _nets.ToDictionary(n => n, n => (Paths: n.Paths.Select(p => p.ToList()).ToList(), n.Failed));
                    RipUp(net);
                    RouteNet(net, 2, hard: false);
                    Stamp(net);
                    var victims = _nets.Where(n => n != net && Conflicts(n)).OrderBy(n => n.Pieces.Count).ToList();
                    foreach (var victim in victims)
                        RipUp(victim);
                    RipUp(net);
                    RouteNet(net, 2, hard: true);
                    Stamp(net);
                    foreach (var victim in victims)
                    {
                        RouteNet(victim, 2, hard: true);
                        Stamp(victim);
                    }
                    if (_nets.Sum(n => n.Failed) < before)
                    {
                        improved = true;
                        continue;
                    }
                    foreach (var n in victims.Append(net))
                    {
                        RipUp(n);
                        n.Paths.Clear();
                        n.Paths.AddRange(saved[n].Paths);
                        n.Failed = saved[n].Failed;
                        Stamp(n);
                    }
                }
                if (!improved)
                    break;
            }
        }

        private bool OutOfTime() => _clock.Elapsed > _options.TimeLimit || _options.Cancel.IsCancellationRequested;

        private AutorouteResult Result(int passes, int vias = 0)
        {
            var connections = _nets.Sum(n => n.Connections);
            var failed = _nets.Sum(n => n.Failed);
            var unrouted = _nets.Where(n => n.Failed > 0).Select(n => n.Signal.Name).ToList();
            return new AutorouteResult(connections, connections - failed, vias, _nets.Sum(n => n.Length), passes, _clock.Elapsed, unrouted);
        }

        private static double Spread(Net net)
        {
            var xs = net.Anchors.Select(a => a.X).ToList();
            var ys = net.Anchors.Select(a => a.Y).ToList();
            return xs.Max() - xs.Min() + ys.Max() - ys.Min();
        }

        // ---- Setting up ----

        private void PrepareNets()
        {
            var wanted = _options.Signals is null ? null : new HashSet<string>(_options.Signals, StringComparer.OrdinalIgnoreCase);
            var airwires = Ratsnest.Build(_board).GroupBy(a => a.Signal).ToDictionary(g => g.Key, g => g.Count());
            var minWidth = _rules.Mm("msWidth");
            var minDrill = _rules.Mm("msDrill");
            var id = 0;
            foreach (var signal in _board.Signals)
            {
                id++;
                if (wanted is not null && !wanted.Contains(signal.Name) || !airwires.ContainsKey(signal.Name))
                    continue;
                var netClass = _board.NetClasses.FirstOrDefault(c => c.Number == signal.Class);
                var width = Math.Max(minWidth, netClass?.Width ?? 0);
                var drill = Math.Max(minDrill, netClass?.Drill ?? 0);
                var probe = new Via { Position = default, Drill = drill };
                var radius = _copper.Max(l => _rules.ViaDiameter(probe, l)) / 2;
                var group = _widths.FindIndex(w => Math.Abs(w - width) < 1e-6);
                if (group < 0)
                {
                    group = _widths.Count;
                    _widths.Add(width);
                }
                _nets.Add(new Net { Signal = signal, Id = id, Width = width, ViaDrill = drill, ViaRadius = radius, Group = group });
            }
            if (_nets.Count > 0)
            {
                _maxWidth = _nets.Max(n => n.Width);
                _maxViaRadius = _nets.Max(n => n.ViaRadius);
                _minViaRadius = _nets.Min(n => n.ViaRadius);
                // Wide tracks narrow to the smallest width into small pads: that width needs its obstacles too.
                _narrow = _widths.FindIndex(w => Math.Abs(w - minWidth) < 1e-6);
                if (_narrow < 0 && _nets.Any(n => n.Width > minWidth))
                {
                    _narrow = _widths.Count;
                    _widths.Add(minWidth);
                }
            }
        }

        private void PrepareGrid(List<CopperItem> items)
        {
            var smallest = _nets.Min(n => n.Width);
            _pitch = _options.Grid > 0 ? _options.Grid : Math.Clamp((smallest + _wireWire) / 4, 0.05, 0.15);
            var outline = CopperGeometry.Outline(_board);
            RectD bounds;
            if (outline is { Count: > 0 })
                bounds = Clipper.GetBounds(outline);
            else
            {
                bounds = items.Select(i => i.Bounds).Aggregate((a, b) => new RectD(Math.Min(a.left, b.left), Math.Min(a.top, b.top), Math.Max(a.right, b.right), Math.Max(a.bottom, b.bottom)));
                bounds = new RectD(bounds.left - 2, bounds.top - 2, bounds.right + 2, bounds.bottom + 2);
            }
            _x0 = bounds.left;
            _y0 = bounds.top;
            _nx = (int)Math.Ceiling((bounds.right - bounds.left) / _pitch) + 1;
            _ny = (int)Math.Ceiling((bounds.bottom - bounds.top) / _pitch) + 1;
            _nl = _copper.Count;
            _plane = _nx * _ny;
        }

        private double X(int i) => _x0 + (i % _nx) * _pitch;
        private double Y(int i) => _y0 + (i / _nx) * _pitch;
        private Point At(int cell2d) => new(X(cell2d), Y(cell2d));

        private int Cell(Point p)
        {
            var x = Math.Clamp((int)Math.Round((p.X - _x0) / _pitch), 0, _nx - 1);
            var y = Math.Clamp((int)Math.Round((p.Y - _y0) / _pitch), 0, _ny - 1);
            return y * _nx + x;
        }

        // Every cell whose centre lies inside the shape (non-zero winding), row by row.
        private void Fill(PathsD shape, Action<int> cell)
        {
            if (shape.Count == 0)
                return;
            var b = Clipper.GetBounds(shape);
            var y1 = Math.Max(0, (int)Math.Ceiling((b.top - _y0) / _pitch));
            var y2 = Math.Min(_ny - 1, (int)Math.Floor((b.bottom - _y0) / _pitch));
            var crossings = new List<(double X, int Winding)>();
            for (var row = y1; row <= y2; row++)
            {
                var y = _y0 + row * _pitch;
                crossings.Clear();
                foreach (var path in shape)
                {
                    for (var k = 0; k < path.Count; k++)
                    {
                        var a = path[k];
                        var c = path[(k + 1) % path.Count];
                        if (a.y <= y && c.y > y || c.y <= y && a.y > y)
                        {
                            var x = a.x + (y - a.y) / (c.y - a.y) * (c.x - a.x);
                            crossings.Add((x, c.y > a.y ? 1 : -1));
                        }
                    }
                }
                crossings.Sort((p, q) => p.X.CompareTo(q.X));
                var winding = 0;
                for (var k = 0; k < crossings.Count - 1; k++)
                {
                    winding += crossings[k].Winding;
                    if (winding == 0)
                        continue;
                    var x1 = Math.Max(0, (int)Math.Ceiling((crossings[k].X - _x0) / _pitch));
                    var x2 = Math.Min(_nx - 1, (int)Math.Floor((crossings[k + 1].X - _x0) / _pitch));
                    for (var col = x1; col <= x2; col++)
                        cell(row * _nx + col);
                }
            }
        }

        private static void Own(int[] map, int cell, int owner) =>
            map[cell] = map[cell] == 0 || map[cell] == owner ? owner : -1;

        // As the DRC asks between different signals: SMDs count as pads.
        private double Clearance(CopperKind kind, bool via) => kind switch
        {
            CopperKind.Pad or CopperKind.Smd => _rules.Mm(via ? "mdPadVia" : "mdWirePad"),
            CopperKind.Via => _rules.Mm(via ? "mdViaVia" : "mdWireVia"),
            CopperKind.Hole => _rules.Mm("mdCopperDimension"),
            _ => _rules.Mm(via ? "mdWireVia" : "mdWireWire"),
        };

        private void PrepareObstacles(List<CopperItem> items)
        {
            var ids = new Dictionary<Signal, int>();
            for (var i = 0; i < _board.Signals.Count; i++)
                ids[_board.Signals[i]] = i + 1;
            var outline = CopperGeometry.Outline(_board);
            var edge = _rules.Mm("mdCopperDimension");
            var restrict = new[] { 41, 42, 43 }.SelectMany(l => PolygonPour.RestrictShapes(_board, l).Select(a => (l, a.Item2))).ToList();
            // Drills keep their distance from every other drill, of their own signal too.
            var drills = new List<(Point At, double Radius)>();
            foreach (var element in _board.Elements.Values)
                if (_board.PackageOf(element) is { } package)
                {
                    drills.AddRange(package.Pads.Where(p => p.Drill > 0).Select(p => (element.Transform.Apply(p.Position), p.Drill / 2)));
                    drills.AddRange(package.Holes.Select(h => (element.Transform.Apply(h.Position), h.Drill / 2)));
                }
            drills.AddRange(_board.Holes.Select(h => (h.Position, h.Drill / 2)));
            drills.AddRange(_board.Signals.SelectMany(s => s.Vias).Select(v => (v.Position, v.Drill / 2)));

            for (var g = 0; g < _widths.Count; g++)
            {
                Say($"Preparing the obstacles ({g + 1} of {_widths.Count})...");
                var half = _widths[g] / 2;
                var viaRadius = _nets.Where(n => n.Group == g).Select(n => n.ViaRadius).DefaultIfEmpty(_minViaRadius).Max();
                var track = new int[_nl][];
                for (var l = 0; l < _nl; l++)
                    track[l] = new int[_plane];
                var via = new int[_plane];
                // A diagonal step passes between cells: a little more room keeps it clear too.
                var margin = 0.25 * _pitch;
                // Restrict areas: tracks kept out on top (41) and bottom (42), vias (43).
                foreach (var (layer, shape) in restrict)
                {
                    // A via is copper on the top and bottom too.
                    Fill(CopperGeometry.Inflate(shape, viaRadius), c => via[c] = -1);
                    if (layer == 43)
                        continue;
                    var l = _copper.IndexOf(layer == 41 ? 1 : 16);
                    if (l >= 0 && _routed[l])
                    {
                        var map = track[l];
                        Fill(CopperGeometry.Inflate(shape, half), c => map[c] = -1);
                    }
                }
                var smdVia = _rules.Mm("mdSmdVia");
                var viaDrill = _nets.Where(n => n.Group == g).Select(n => n.ViaDrill).DefaultIfEmpty(_nets.Min(n => n.ViaDrill)).Max();
                foreach (var (at, radius) in drills)
                    Fill(CopperGeometry.Circle(at, radius + _rules.Mm("mdDrill") + viaDrill / 2), c => via[c] = -1);
                foreach (var item in items)
                {
                    if (item.Kind == CopperKind.Pour)
                        continue;
                    var owner = item.Signal is { } s ? ids[s] : -1;
                    var layers = item.Layer == 0 ? Enumerable.Range(0, _nl) : [_copper.IndexOf(item.Layer)];
                    foreach (var l in layers.Where(l => l >= 0))
                    {
                        if (_routed[l])
                        {
                            var map = track[l];
                            Fill(CopperGeometry.Inflate(item.Shape, Clearance(item.Kind, false) + half + margin), c => Own(map, c, owner));
                        }
                    }
                    Fill(CopperGeometry.Inflate(item.Shape, Clearance(item.Kind, true) + viaRadius), c => Own(via, c, owner));
                    // A via keeps its distance from SMDs of its own signal too (no via in or at a pad).
                    if (item.Kind == CopperKind.Smd && smdVia > 0)
                        Fill(CopperGeometry.Inflate(item.Shape, smdVia + viaRadius), c => via[c] = -1);
                }
                // Outside the board, and too near its edge: nobody.
                if (outline is { Count: > 0 })
                {
                    var inside = new bool[_plane];
                    Fill(CopperGeometry.Inflate(outline, -(edge + half)), c => inside[c] = true);
                    var viaInside = new bool[_plane];
                    Fill(CopperGeometry.Inflate(outline, -(edge + viaRadius)), c => viaInside[c] = true);
                    for (var c = 0; c < _plane; c++)
                    {
                        if (!inside[c])
                            for (var l = 0; l < _nl; l++)
                                track[l][c] = -1;
                        if (!viaInside[c])
                            via[c] = -1;
                    }
                }
                _trackOwner.Add(track);
                _viaOwner.Add(via);
            }
        }

        // The copper each signal has already, in the pieces the ratsnest sees: a connection joins two of them.
        private void PreparePieces(List<CopperItem> items)
        {
            var byNet = _nets.ToDictionary(n => n.Signal);
            var pads = Ratsnest.PadLookup(_board);
            var ownItems = items.Where(i => i.Signal is not null && byNet.ContainsKey(i.Signal) && i.Kind is CopperKind.Pad or CopperKind.Smd or CopperKind.Track or CopperKind.Via)
                .GroupBy(i => i.Signal!).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var net in _nets)
            {
                var (points, pieces) = Ratsnest.Pieces(_board, net.Signal, pads);
                var pieceOf = new Dictionary<(long, long, int), int>();
                static (long, long, int) Key(Point p, int layer) => ((long)Math.Round(p.X * 1e5), (long)Math.Round(p.Y * 1e5), layer);
                for (var p = 0; p < pieces.Count; p++)
                {
                    foreach (var i in pieces[p])
                        pieceOf.TryAdd(Key(points[i].At, points[i].Layer), p);
                    net.Pieces.Add(new HashSet<int>());
                    net.ViaTargets.Add(new HashSet<int>());
                    net.Anchors.Add(points[pieces[p][0]].At);
                }

                int? Find(Point at, int layer) =>
                    pieceOf.TryGetValue(Key(at, layer), out var p) || pieceOf.TryGetValue(Key(at, 0), out p) ? p : null;

                foreach (var item in ownItems.GetValueOrDefault(net.Signal) ?? [])
                {
                    var piece = item.Source switch
                    {
                        Wire wire => Find(wire.From, wire.Layer),
                        Via via => Find(via.Position, 0),
                        _ => Find(item.At, item.Kind == CopperKind.Smd ? item.Layer : 0),
                    };
                    var layer = _copper.IndexOf(item.Layer);
                    if (piece is not { } p || layer < 0)
                        continue;
                    // On a layer tracks do not run on (an inner layer's track): a via on it joins it.
                    if (!_routed[layer])
                    {
                        var targets = net.ViaTargets[p];
                        Fill(item.Shape, c => targets.Add(c));
                        continue;
                    }
                    // Deep enough inside its own pad a track end adds nothing near others: always allowed there.
                    if (item.Kind is CopperKind.Pad or CopperKind.Smd)
                    {
                        var map = _trackOwner[net.Group][layer];
                        var inside = 0;
                        Fill(CopperGeometry.Inflate(item.Shape, -net.Width / 2), c => { map[c] = net.Id; inside++; });
                        // A pad narrower than the track: round it the track narrows to the smallest width.
                        if (inside == 0 && _options.NarrowIntoPads && _narrow >= 0 && _narrow != net.Group)
                        {
                            var narrowMap = _trackOwner[_narrow][layer];
                            Fill(CopperGeometry.Inflate(item.Shape, -_widths[_narrow] / 2), c => narrowMap[c] = net.Id);
                            var reach = Math.Max(item.Bounds.right - item.Bounds.left, item.Bounds.bottom - item.Bounds.top) / 2;
                            net.Neck ??= new HashSet<int>();
                            Fill(CopperGeometry.Circle(item.At, reach + 0.6), c => net.Neck.Add(c));
                        }
                    }
                    var cells = net.Pieces[p];
                    var before = cells.Count;
                    Fill(item.Shape, c => cells.Add(layer * _plane + c));
                    if (cells.Count == before)
                        cells.Add(layer * _plane + Cell(item.At));
                }

                // A polygon joins what lies in it: on a layer tracks run on, its area can be joined on;
                // on another (a plane), a via in it joins it.
                foreach (var polygon in net.Signal.Polygons.Where(p => p.Vertices.Count >= 3))
                {
                    var layer = _copper.IndexOf(polygon.Layer);
                    if (layer < 0)
                        continue;
                    var areas = _board.Poured.TryGetValue(polygon, out var poured) ? poured : [polygon];
                    foreach (var area in areas)
                    {
                        var inside = Enumerable.Range(0, points.Count).FirstOrDefault(i =>
                            (points[i].Layer == 0 || points[i].Layer == area.Layer) && GeometryMath.InsidePolygon(points[i].At, area.Vertices)
                            && !area.Holes.Any(h => GeometryMath.InsidePolygon(points[i].At, h)), -1);
                        if (inside < 0)
                            continue;
                        var piece = pieces.FindIndex(p => p.Contains(inside));
                        // Kept a little inside, so a via or track end there is surely in the copper.
                        var shape = CopperGeometry.Inflate(CopperGeometry.Solid(area.Vertices), -(_maxViaRadius + _pitch));
                        foreach (var hole in area.Holes.Where(h => h.Count >= 3))
                            shape = CopperGeometry.Difference(shape, CopperGeometry.Inflate(CopperGeometry.Solid(hole), _maxViaRadius + _pitch));
                        if (_routed[layer])
                            Fill(shape, c => net.Pieces[piece].Add(layer * _plane + c));
                        else
                            Fill(shape, c => net.ViaTargets[piece].Add(c));
                    }
                }
                net.Connections = Math.Max(0, net.Pieces.Count - 1);
            }
            _nets.RemoveAll(n => n.Pieces.Count < 2);
        }

        // ---- Routing ----

        private static readonly int[] Dx = [1, 1, 0, -1, -1, -1, 0, 1];
        private static readonly int[] Dy = [0, 1, 1, 1, 0, -1, -1, -1];

        private int GroupAt(Net net, int cell2d) => net.Neck is { } neck && neck.Contains(cell2d) ? _narrow : net.Group;

        private bool TrackFree(Net net, int cell) =>
            _trackOwner[GroupAt(net, cell % _plane)][cell / _plane][cell % _plane] is var o && (o == 0 || o == net.Id);

        private bool ViaFree(Net net, int cell2d)
        {
            if (_viaOwner[net.Group][cell2d] is var o && o != 0 && o != net.Id)
                return false;
            // The vias this signal has already: drills keep their distance.
            if (_ownVias.Count > 0)
            {
                var at = At(cell2d);
                var apart = _rules.Mm("mdDrill") + net.ViaDrill;
                foreach (var v in _ownVias)
                    if (v != cell2d && At(v).DistanceTo(at) < apart)
                        return false;
            }
            return true;
        }

        private readonly List<int> _ownVias = new();
        private bool _windowed;

        private IEnumerable<int> ViaCells(List<int> path)
        {
            for (var i = 0; i < path.Count; i++)
            {
                if (path[i] < 0)
                    yield return -1 - path[i];
                else if (i > 0 && path[i - 1] >= 0 && path[i - 1] / _plane != path[i] / _plane)
                    yield return path[i] % _plane;
            }
        }

        private void RouteNet(Net net, double presence, bool hard)
        {
            net.Paths.Clear();
            net.Failed = 0;
            _ownVias.Clear();
            var joined = new HashSet<int>(net.Pieces[0]);
            var joinedVia = new HashSet<int>(net.ViaTargets[0]);
            var left = Enumerable.Range(1, net.Pieces.Count - 1).ToList();
            var anchorsJoined = new List<Point> { net.Anchors[0] };
            while (left.Count > 0)
            {
                // The piece nearest to what is joined.
                var next = left.OrderBy(p => anchorsJoined.Min(a => a.DistanceTo(net.Anchors[p]))).First();
                left.Remove(next);
                // First within a window round the connection (much faster), then anywhere.
                var path = (_windowed ? Search(net, joined, joinedVia, net.Pieces[next], net.ViaTargets[next], presence, hard, window: true) : null)
                    ?? Search(net, joined, joinedVia, net.Pieces[next], net.ViaTargets[next], presence, hard, window: false);
                if (path is null)
                {
                    net.Failed++;
                    continue;
                }
                net.Paths.Add(path);
                _ownVias.AddRange(ViaCells(path));
                joined.UnionWith(net.Pieces[next]);
                joinedVia.UnionWith(net.ViaTargets[next]);
                joined.UnionWith(path.Where(c => c >= 0));
                // A via joins every layer there.
                foreach (var v in ViaCells(path))
                    for (var l = 0; l < _nl; l++)
                        if (_routed[l])
                            joined.Add(l * _plane + v);
                anchorsJoined.Add(net.Anchors[next]);
            }
        }

        // A* from the pieces joined to the piece wanted, on the routed layers, with vias between them.
        private List<int>? Search(Net net, HashSet<int> from, HashSet<int> fromVia, HashSet<int> to, HashSet<int> toVia, double presence, bool hard, bool window)
        {
            _stamp++;
            _targetStamp += 2;
            var viaUsage = _viaUsage[net.Group];
            int Use(int c) => _usage[GroupAt(net, c % _plane)][c];
            var targetPlain = _targetStamp;
            var targetVia = _targetStamp + 1;
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            void Bound(int c2)
            {
                var x = X(c2);
                var y = Y(c2);
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
            }
            // Only cells a track may be on: an old track or a pad can come closer to others than a new track may.
            foreach (var c in to)
            {
                if (!TrackFree(net, c) || hard && Use(c) > 0)
                    continue;
                _target[c] = targetPlain;
                Bound(c % _plane);
            }
            foreach (var c2 in toVia)
            {
                if (!ViaFree(net, c2) || hard && viaUsage[c2] > 0)
                    continue;
                for (var l = 0; l < _nl; l++)
                    if (_routed[l] && _target[l * _plane + c2] != targetPlain)
                        _target[l * _plane + c2] = targetVia;
                Bound(c2);
            }
            if (minX > maxX)
                return null;
            // The window: the target and the nearest start cells, with room round them.
            int wx1 = 0, wy1 = 0, wx2 = _nx - 1, wy2 = _ny - 1;
            if (window)
            {
                var near = from.Select(c => c % _plane).Concat(fromVia)
                    .MinBy(c => Math.Max(Math.Max(minX - X(c), X(c) - maxX), Math.Max(minY - Y(c), Y(c) - maxY)));
                var (ax, ay) = (X(near), Y(near));
                var span = Math.Max(Math.Max(maxX, ax) - Math.Min(minX, ax), Math.Max(maxY, ay) - Math.Min(minY, ay));
                var room = 3 + 0.3 * span;
                wx1 = Math.Max(0, (int)((Math.Min(minX, ax) - room - _x0) / _pitch));
                wx2 = Math.Min(_nx - 1, (int)((Math.Max(maxX, ax) + room - _x0) / _pitch));
                wy1 = Math.Max(0, (int)((Math.Min(minY, ay) - room - _y0) / _pitch));
                wy2 = Math.Min(_ny - 1, (int)((Math.Max(maxY, ay) + room - _y0) / _pitch));
            }

            double Heuristic(int c)
            {
                var c2 = c % _plane;
                var dx = Math.Max(0, Math.Max(minX - X(c2), X(c2) - maxX));
                var dy = Math.Max(0, Math.Max(minY - Y(c2), Y(c2) - maxY));
                return Math.Max(dx, dy) + (Math.Sqrt(2) - 1) * Math.Min(dx, dy);
            }

            var open = new PriorityQueue<int, double>();
            void Start(int c, double cost, int mark)
            {
                if (_seen[c] == _stamp && _cost[c] <= cost)
                    return;
                _seen[c] = _stamp;
                _cost[c] = (float)cost;
                _parent[c] = mark;
                open.Enqueue(c, cost + Heuristic(c));
            }
            foreach (var c in from)
                if (TrackFree(net, c) && !(hard && Use(c) > 0))
                    Start(c, 0, -1);
            // A plane already joined: a via anywhere in it starts a way (-2 marks it).
            foreach (var c2 in fromVia)
            {
                if (!ViaFree(net, c2) || hard && viaUsage[c2] > 0)
                    continue;
                for (var l = 0; l < _nl; l++)
                    if (_routed[l] && TrackFree(net, l * _plane + c2))
                        Start(l * _plane + c2, _options.ViaCost, -2);
            }

            var viaCost = _options.ViaCost;
            var step = _pitch;
            var diagonal = _pitch * Math.Sqrt(2);
            const double Greed = 1.15;
            var limit = 6_000_000;
            while (open.Count > 0 && limit-- > 0)
            {
                var c = open.Dequeue();
                if (_seen[c] == -_stamp)
                    continue;
                if (_target[c] == targetPlain || _target[c] == targetVia)
                    return Trace(c, _target[c] == targetVia);
                _seen[c] = -_stamp;
                var layer = c / _plane;
                var c2 = c % _plane;
                var x = c2 % _nx;
                var y = c2 / _nx;
                var here = _cost[c];
                var came = _parent[c] >= 0 && _parent[c] / _plane == layer ? Direction(_parent[c] % _plane, c2) : -1;
                for (var d = 0; d < 8; d++)
                {
                    var nx = x + Dx[d];
                    var ny = y + Dy[d];
                    if (nx < wx1 || ny < wy1 || nx > wx2 || ny > wy2)
                        continue;
                    var n = layer * _plane + ny * _nx + nx;
                    if (_seen[n] == -_stamp || !TrackFree(net, n))
                        continue;
                    // A diagonal step must not cut a corner past an obstacle.
                    if ((d & 1) == 1 && (!TrackFree(net, layer * _plane + y * _nx + nx) || !TrackFree(net, layer * _plane + ny * _nx + x)))
                        continue;
                    var usage = Use(n);
                    // A diagonal step passes between two cells: what those keep clear counts too.
                    if ((d & 1) == 1)
                        usage += Math.Max(Use(layer * _plane + y * _nx + nx), Use(layer * _plane + ny * _nx + x));
                    if (hard && usage > 0)
                        continue;
                    var length = (d & 1) == 1 ? diagonal : step;
                    var stepCost = length * DirectionFactor(layer, d);
                    if (came >= 0 && came != d)
                    {
                        var turn = Math.Min((d - came + 8) % 8, (came - d + 8) % 8);
                        stepCost += turn == 1 ? 0.2 * step : 1.5 * step * turn;
                    }
                    stepCost = stepCost * (1 + presence * usage) + _history[n] * step;
                    if (_target[n] == targetVia)
                        stepCost += viaCost;
                    Relax(n, c, here + stepCost);
                }
                // A via to each other routed layer.
                if (ViaFree(net, c2) && !(hard && viaUsage[c2] > 0))
                {
                    var cost = viaCost * (1 + presence * viaUsage[c2]) + _history[c] * step;
                    for (var l = 0; l < _nl; l++)
                    {
                        if (l == layer || !_routed[l])
                            continue;
                        var n = l * _plane + c2;
                        if (_seen[n] == -_stamp || !TrackFree(net, n) || hard && Use(n) > 0)
                            continue;
                        Relax(n, c, here + cost);
                    }
                }
            }
            return null;

            void Relax(int n, int from, double cost)
            {
                if (_seen[n] == _stamp && _cost[n] <= cost)
                    return;
                _seen[n] = _stamp;
                _cost[n] = (float)cost;
                _parent[n] = from;
                open.Enqueue(n, cost + Greed * Heuristic(n));
            }
        }

        private double DirectionFactor(int layer, int d)
        {
            var wrong = _direction[layer] switch
            {
                RouteDirection.Horizontal => d is 2 or 6,
                RouteDirection.Vertical => d is 0 or 4,
                _ => false,
            };
            return wrong ? _options.WrongDirection : (d & 1) == 1 && _direction[layer] is RouteDirection.Horizontal or RouteDirection.Vertical ? 1.2 : 1;
        }

        private int Direction(int from2d, int to2d)
        {
            var dx = to2d % _nx - from2d % _nx;
            var dy = to2d / _nx - from2d / _nx;
            for (var d = 0; d < 8; d++)
                if (Dx[d] == dx && Dy[d] == dy)
                    return d;
            return -1;
        }

        // The path back to where it started; a target reached through a via gets the via as a last step (-1 marks it).
        private List<int> Trace(int end, bool endsInVia)
        {
            var path = new List<int>();
            var c = end;
            for (; _parent[c] >= 0; c = _parent[c])
                path.Add(c);
            path.Add(c);
            if (_parent[c] == -2)
                path.Add(-1 - c % _plane);
            path.Reverse();
            if (endsInVia)
                path.Add(-1 - end % _plane);
            return path;
        }

        // ---- What routed signals keep clear ----

        private void RipUp(Net net)
        {
            for (var g = 0; g < _widths.Count; g++)
            {
                foreach (var c in net.Stamped[g])
                    _usage[g][c]--;
                foreach (var c in net.ViaStamped[g])
                    _viaUsage[g][c]--;
                net.Stamped[g].Clear();
                net.ViaStamped[g].Clear();
            }
        }

        // The pieces of a net's routing: straight steps on a layer (two cells) and vias (one cell).
        private IEnumerable<(int Layer, int From, int To, bool Via)> Pieces(Net net)
        {
            foreach (var path in net.Paths)
            {
                for (var i = 0; i < path.Count; i++)
                {
                    if (path[i] < 0)
                    {
                        yield return (-1, -1 - path[i], -1 - path[i], true);
                        continue;
                    }
                    var layer = path[i] / _plane;
                    var previous = i > 0 && path[i - 1] >= 0 ? path[i - 1] : -1;
                    if (previous >= 0 && previous / _plane != layer)
                        yield return (-1, path[i] % _plane, path[i] % _plane, true);
                    var from = previous >= 0 && previous / _plane == layer ? previous % _plane : path[i] % _plane;
                    yield return (layer, from, path[i] % _plane, false);
                }
            }
        }

        private void Stamp(Net net)
        {
            var half = net.Width / 2;
            for (var g = 0; g < _widths.Count; g++)
            {
                var track = new HashSet<int>();
                var via = new HashSet<int>();
                var otherHalf = _widths[g] / 2;
                var otherVia = _groupViaRadius[g];
                foreach (var (layer, from, to, isVia) in Pieces(net))
                {
                    if (isVia)
                    {
                        for (var l = 0; l < _nl; l++)
                            if (_routed[l])
                                Capsule(from, to, net.ViaRadius + _rules.Mm("mdWireVia") + otherHalf, c => track.Add(l * _plane + c));
                        Capsule(from, to, net.ViaRadius + _rules.Mm("mdViaVia") + otherVia, c => via.Add(c));
                        continue;
                    }
                    var own = net.Neck is { } neck && neck.Contains(from) && neck.Contains(to) ? _widths[_narrow] / 2 : half;
                    Capsule(from, to, own + _wireWire + otherHalf, c => track.Add(layer * _plane + c));
                    Capsule(from, to, own + _rules.Mm("mdWireVia") + otherVia, c => via.Add(c));
                }
                foreach (var c in track)
                    _usage[g][c]++;
                foreach (var c in via)
                    _viaUsage[g][c]++;
                net.Stamped[g].AddRange(track);
                net.ViaStamped[g].AddRange(via);
            }
        }

        // The cells closer than r to the segment between two cells' centres (strictly: exactly at the clearance is allowed).
        private void Capsule(int a2d, int b2d, double r, Action<int> add)
        {
            double ax = a2d % _nx, ay = a2d / _nx, bx = b2d % _nx, by = b2d / _nx;
            var rr = r / _pitch;
            var limit = rr * rr - 1e-9;
            var k = (int)Math.Ceiling(rr);
            var x1 = Math.Max(0, (int)Math.Min(ax, bx) - k);
            var x2 = Math.Min(_nx - 1, (int)Math.Max(ax, bx) + k);
            var y1 = Math.Max(0, (int)Math.Min(ay, by) - k);
            var y2 = Math.Min(_ny - 1, (int)Math.Max(ay, by) + k);
            double vx = bx - ax, vy = by - ay;
            var len2 = vx * vx + vy * vy;
            for (var y = y1; y <= y2; y++)
            {
                for (var x = x1; x <= x2; x++)
                {
                    var t = len2 == 0 ? 0 : Math.Clamp(((x - ax) * vx + (y - ay) * vy) / len2, 0, 1);
                    var dx = x - (ax + t * vx);
                    var dy = y - (ay + t * vy);
                    if (dx * dx + dy * dy < limit)
                        add(y * _nx + x);
                }
            }
        }

        private bool Conflicts(Net net) => CrossingCells(net).Any();

        // The cells where a net's tracks or vias come too near another's: the crowded places.
        private IEnumerable<int> CrossingCells(Net net)
        {
            var g = net.Group;
            var owns = new Dictionary<int, HashSet<int>>();
            HashSet<int> Own(int group) => owns.TryGetValue(group, out var s) ? s : owns[group] = new HashSet<int>(net.Stamped[group]);
            var ownVia = new HashSet<int>(net.ViaStamped[g]);
            foreach (var (layer, from, to, isVia) in Pieces(net))
            {
                if (isVia)
                {
                    if (_viaUsage[g][to] - (ownVia.Contains(to) ? 1 : 0) > 0)
                        for (var l = 0; l < _nl; l++)
                            if (_routed[l])
                                yield return l * _plane + to;
                    continue;
                }
                int tx = to % _nx, ty = to / _nx, fx = from % _nx, fy = from / _nx;
                foreach (var (x, y) in tx != fx && ty != fy ? [(tx, ty), (tx, fy), (fx, ty)] : new[] { (tx, ty) })
                {
                    var c = layer * _plane + y * _nx + x;
                    var at = GroupAt(net, y * _nx + x);
                    if (_usage[at][c] - (Own(at).Contains(c) ? 1 : 0) > 0)
                        yield return c;
                }
            }
        }

        private void AddHistory(Net net)
        {
            foreach (var c in CrossingCells(net).Distinct().ToList())
                _history[c] += HistoryStep;
        }

        // ---- Into the board ----

        private int Write(Net net, List<Wire> wires, List<Via> vias2)
        {
            var vias = 0;
            net.Length = 0;
            var contacts = net.Signal.Contacts.ToHashSet();
            var ownPads = _board.PadPositions().Where(p => contacts.Contains((p.Element, p.Pad))).ToList();

            // A track ending in a pad but not near enough to its centre for the ratsnest is taken on to the centre.
            Point? PadCentre(int cell)
            {
                var layer = _copper[cell / _plane];
                var at = At(cell % _plane);
                var pad = ownPads.Where(p => (p.Layer == 0 || p.Layer == layer) && p.At.DistanceTo(at) <= p.Reach * 1.5 + 2 * _pitch)
                    .OrderBy(p => p.At.DistanceTo(at)).FirstOrDefault();
                return pad.Element is null || pad.At.DistanceTo(at) <= pad.Reach * 0.95 ? null : pad.At;
            }

            var placed = new HashSet<Point>();
            foreach (var path in net.Paths)
            {
                var runs = new List<(int Layer, List<Point> Points)>();
                var viaAt = new List<Point>();
                var last = -1;
                foreach (var entry in path)
                {
                    if (entry < 0)
                    {
                        viaAt.Add(At(-1 - entry));
                        continue;
                    }
                    var layer = entry / _plane;
                    var at = At(entry % _plane);
                    if (runs.Count == 0 || layer != runs[^1].Layer)
                    {
                        if (runs.Count > 0)
                            viaAt.Add(at);
                        runs.Add((layer, [at]));
                    }
                    else
                        runs[^1].Points.Add(at);
                    last = entry;
                }
                if (runs.Count == 0)
                    continue;
                var first = path.First(e => e >= 0);
                if (path[0] >= 0 && PadCentre(first) is { } startPad)
                    runs[0].Points.Insert(0, startPad);
                if (path[^1] >= 0 && PadCentre(last) is { } endPad && !(runs.Count == 1 && runs[0].Points[0] == endPad))
                    runs[^1].Points.Add(endPad);

                foreach (var (layer, points) in runs)
                {
                    // Split where the track narrows, so the narrow part is a wire of its own.
                    var corners = Corners(points, net.Neck is { } zone ? p => zone.Contains(Cell(p)) : null);
                    for (var i = 1; i < corners.Count; i++)
                    {
                        var narrow = net.Neck is { } neck && neck.Contains(Cell(corners[i - 1])) && neck.Contains(Cell(corners[i]));
                        wires.Add(new Wire { From = corners[i - 1], To = corners[i], Width = narrow ? _widths[_narrow] : net.Width, Layer = _copper[layer] });
                        net.Length += corners[i - 1].DistanceTo(corners[i]);
                    }
                }
                foreach (var at in viaAt.Where(placed.Add))
                {
                    vias2.Add(new Via { Position = at, Drill = net.ViaDrill });
                    vias++;
                }
            }
            return vias;
        }

        // The points where a run changes direction.
        private static List<Point> Corners(List<Point> points, Func<Point, bool>? narrow = null)
        {
            var corners = new List<Point> { points[0] };
            for (var i = 1; i < points.Count - 1; i++)
            {
                var a = corners[^1];
                var b = points[i];
                var c = points[i + 1];
                var cross = (b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X);
                var dot = (b.X - a.X) * (c.X - b.X) + (b.Y - a.Y) * (c.Y - b.Y);
                if (Math.Abs(cross) > 1e-9 || dot < 0 || narrow is not null && narrow(b) != narrow(c))
                    corners.Add(b);
            }
            if (points.Count > 1)
                corners.Add(points[^1]);
            return corners;
        }
    }
}
