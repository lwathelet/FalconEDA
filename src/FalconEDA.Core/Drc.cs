using Clipper2Lib;

namespace FalconEDA.Core;

/// <summary>One design rule violation: what, where, and on which layer (0: not one layer).</summary>
public sealed record DrcIssue(string Kind, string Text, Point At, int Layer)
{
    /// <summary>The copper concerned, to show hatched on the board: the track too thin, where copper comes too close, what overlaps.</summary>
    public IReadOnlyList<IReadOnlyList<Point>> Outline { get; init; } = [];

    /// <summary>Accepted as intended: approved here, or among the findings approved in Eagle.</summary>
    public bool Approved { get; set; }

    /// <summary>Approved in Eagle (matched by kind and layer, as Eagle's own checksums cannot be recomputed).</summary>
    public bool ApprovedImported { get; set; }

    /// <summary>Eagle's code for the kind of finding, as in its approved list (3 width, 5 clearance, 19 overlap); 100 and up are FalconEDA's own.</summary>
    public int Code => Kind switch
    {
        "Width" => 3,
        "Clearance" => 5,
        "Overlap" => 19,
        "Drill" => 102,
        "Dimension" => 103,
        "Drill distance" => 104,
        "Between pins" => 106,
        "Angle" => 107,
        "Font" => 108,
        "Restrict" => 109,
        "Stop mask" => 110,
        "Wire stub" => 111,
        _ => 105,
    };

    /// <summary>
    /// How FalconEDA records its own approval, in Eagle's form "code,layer,checksum": the checksum is of the kind,
    /// layer, place (to 0.01 mm) and text, so the same finding is recognised in the next check.
    /// </summary>
    public string Hash
    {
        get
        {
            var key = $"{Kind}|{Layer}|{Math.Round(At.X, 2):0.00}|{Math.Round(At.Y, 2):0.00}|{Text}";
            var hash = 14695981039346656037UL;
            foreach (var b in System.Text.Encoding.UTF8.GetBytes(key))
                hash = (hash ^ b) * 1099511628211UL;
            return $"{Code},{Layer},{hash:x16}";
        }
    }

    public override string ToString() => Text;
}

/// <summary>
/// The design rule check: the board's copper against its design rules, with the polygons poured first. Clearance
/// between signals (wire, pad, SMD and via pairs as Eagle names them), minimum width and drill, copper near the
/// board's edge, drills too close together, connections not routed yet, and the checks the rules turn on one by
/// one (<see cref="Misc"/>).
/// </summary>
public static partial class Drc
{
    // Measuring tolerance, as Eagle's DRC has one: copper placed exactly at a distance is not an error, and arcs
    // are cut into short straight pieces a couple of µm inside the true circle.
    private const double Tolerance = 0.003;

    /// <param name="texts">Gives the letters of texts, for checking silkscreen texts on mask openings (left out without it).</param>
    public static List<DrcIssue> Check(Board board, int maxIssues = 1000, ITextOutliner? texts = null)
    {
        PolygonPour.Pour(board);
        var rules = board.Rules;
        var issues = new List<DrcIssue>();
        var items = CopperGeometry.Items(board);

        // Width and drill.
        var minWidth = rules.Mm("msWidth");
        foreach (var signal in board.Signals)
        {
            // The larger of the board's minimum and the signal's net class width, as Eagle checks.
            var netClass = board.NetClasses.FirstOrDefault(c => c.Number == signal.Class);
            var classWidth = netClass?.Width ?? 0;
            var least = Math.Max(minWidth, classWidth);
            var why = classWidth > minWidth ? $" (net class {netClass!.Name})" : "";
            foreach (var wire in signal.Wires.Where(w => w.Layer is >= 1 and <= 16 && w.Width > 0 && w.Width < least - 1e-6))
                issues.Add(new("Width", $"Track of {signal.Name} is {wire.Width:0.###} mm wide, less than {least:0.###} mm{why}.", Mid(wire), wire.Layer)
                {
                    Outline = Outline(CopperGeometry.Stroke(CopperGeometry.WirePoints(wire), wire.Width)),
                });
        }
        var minDrill = rules.Mm("msDrill");
        foreach (var drill in Drills(board).Where(d => d.Diameter < minDrill - 1e-6))
            issues.Add(new("Drill", $"{drill.What} has a {drill.Diameter:0.###} mm drill, less than {minDrill:0.###} mm.", drill.At, 0));

        Clearances(board, items, issues, maxIssues);
        Dimension(board, items, issues);
        DrillDistances(board, issues);
        BetweenPins(board, items, issues);
        Misc(board, items, issues, texts);

        foreach (var airwire in Ratsnest.Build(board))
        {
            issues.Add(new("Airwire", $"{airwire.Signal} is not routed between ({airwire.From.X:0.###} {airwire.From.Y:0.###}) and ({airwire.To.X:0.###} {airwire.To.Y:0.###}).",
                new Point((airwire.From.X + airwire.To.X) / 2, (airwire.From.Y + airwire.To.Y) / 2), 0));
        }
        MarkApproved(board, issues);
        return issues.Take(maxIssues).OrderBy(i => i.Approved).ToList();
    }

    /// <summary>
    /// Live DRC: only the copper changed since <paramref name="before"/> (tracks and vias added or moved, parts
    /// moved, turned or flipped): its width, and its clearance and overlap with all other copper. Polygons are
    /// left out, as their pour is redone only by RATSNEST; the full check is <see cref="Check"/>.
    /// </summary>
    public static List<DrcIssue> Live(Board board, BoardSnapshot before, int maxIssues = 200)
    {
        static (double, double, double, double, double, int) Key(Wire w) =>
            (Math.Round(w.From.X, 6), Math.Round(w.From.Y, 6), Math.Round(w.To.X, 6), Math.Round(w.To.Y, 6), Math.Round(w.Width, 6), w.Layer);
        var changed = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var signal in board.Signals)
        {
            var was = before.Signals.FirstOrDefault(s => s.Signal == signal);
            var wires = (was?.Wires ?? []).Select(Key).ToHashSet();
            var vias = (was?.Vias ?? []).Select(v => (Math.Round(v.Position.X, 6), Math.Round(v.Position.Y, 6), v.Drill)).ToHashSet();
            foreach (var wire in signal.Wires.Where(w => w.Layer is >= 1 and <= 16 && !wires.Contains(Key(w))))
                changed.Add(wire);
            foreach (var via in signal.Vias.Where(v => !vias.Contains((Math.Round(v.Position.X, 6), Math.Round(v.Position.Y, 6), v.Drill))))
                changed.Add(via);
        }
        var moved = board.Elements.Values
            .Where(e => before.Elements.FirstOrDefault(s => s.Element == e) is not { } s || s.Position != e.Position || s.Rotation != e.Rotation || s.Package != e.Package)
            .Select(e => e.Name)
            .ToHashSet();
        var issues = new List<DrcIssue>();
        if (changed.Count == 0 && moved.Count == 0)
            return issues;

        var minWidth = board.Rules.Mm("msWidth");
        foreach (var signal in board.Signals)
        {
            var netClass = board.NetClasses.FirstOrDefault(c => c.Number == signal.Class);
            var least = Math.Max(minWidth, netClass?.Width ?? 0);
            foreach (var wire in signal.Wires.Where(w => changed.Contains(w) && w.Width > 0 && w.Width < least - 1e-6))
                issues.Add(new("Width", $"Track of {signal.Name} is {wire.Width:0.###} mm wide, less than {least:0.###} mm.", Mid(wire), wire.Layer)
                {
                    Outline = Outline(CopperGeometry.Stroke(CopperGeometry.WirePoints(wire), wire.Width)),
                });
        }
        var items = CopperGeometry.Items(board, withPours: false);
        Clearances(board, items, issues, maxIssues,
            i => i.Source is { } source && changed.Contains(source) || i.Element is { } element && moved.Contains(element));
        MarkApproved(board, issues);
        return issues.Where(i => !i.Approved).Take(maxIssues).ToList();
    }

    /// <summary>
    /// Marks what is approved: findings approved here (by their checksum), and those approved in Eagle. Eagle's
    /// checksums cannot be recomputed, so a kind of finding on a layer counts as approved in Eagle when there are
    /// no more of them than Eagle approved there.
    /// </summary>
    public static void MarkApproved(Board board, IReadOnlyList<DrcIssue> issues)
    {
        var approved = board.ApprovedErrors.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var issue in issues)
            issue.Approved = approved.Contains(issue.Hash);
        var eagle = board.ApprovedErrors
            .Select(h => h.Split(','))
            .Where(p => p.Length == 3 && int.TryParse(p[0], out var code) && code < 100)
            .GroupBy(p => (Code: int.Parse(p[0]), Layer: int.TryParse(p[1], out var l) ? l : 0))
            .ToDictionary(g => g.Key, g => g.Count());
        // As many as Eagle approved of that kind on that layer; where we count more, findings on pads first (a
        // track counted apart from its pad is the likelier extra), and the rest stay errors.
        foreach (var group in issues.Where(i => !i.Approved).GroupBy(i => (i.Code, i.Layer)))
        {
            if (!eagle.TryGetValue(group.Key, out var count))
                continue;
            foreach (var issue in group.OrderBy(i => i.Text.StartsWith("Track") || i.Text.StartsWith("Via") ? 1 : 0).Take(count))
                issue.Approved = issue.ApprovedImported = true;
        }
    }

    /// <summary>
    /// Tracks of another signal that run between two neighbouring pins of an IC (a part with at least
    /// <see cref="IcPins"/> SMD pins): through the channel between two pads lying side by side, less than
    /// <see cref="PinGap"/> apart. Tracks of the pins' own signals are not reported.
    /// </summary>
    private static void BetweenPins(Board board, List<CopperItem> items, List<DrcIssue> issues)
    {
        foreach (var part in items.Where(i => i.Kind == CopperKind.Smd && i.Element is not null).GroupBy(i => i.Element!))
        {
            if (part.Count() < IcPins)
                continue;
            foreach (var layerPads in part.GroupBy(p => p.Layer))
            {
                // Pins in rows, not balls: round pads (a BGA, where routing between balls is the normal way out)
                // are left out.
                var pads = layerPads.Where(p => !Round(p)).ToList();
                var allPads = CopperGeometry.Inflate(new PathsD(layerPads.SelectMany(p => p.Shape)), 0.01);
                var found = new HashSet<string>();
                var tracks = items.Where(t => t.Kind == CopperKind.Track && t.Layer == layerPads.Key && Gap(t.Bounds, Clipper.GetBounds(new PathsD(pads.SelectMany(p => p.Shape)))) < 1).ToList();
                if (tracks.Count == 0)
                    continue;
                for (var i = 0; i < pads.Count; i++)
                {
                    for (var j = i + 1; j < pads.Count; j++)
                    {
                        if (Channel(pads[i], pads[j], allPads) is not { } channel)
                            continue;
                        foreach (var track in tracks.Where(t => Gap(t.Bounds, Clipper.GetBounds(channel)) < 0.01))
                        {
                            // Only another signal's track: one of the pins' own signal (joining them) is not reported.
                            if (track.Signal is not null && (track.Signal == pads[i].Signal || track.Signal == pads[j].Signal))
                                continue;
                            if (track.Source is not Wire wire || !CentreLineIn(wire, channel) || !found.Add($"{track.Signal?.Name}|{i}|{j}"))
                                continue;
                            var names = $"{pads[i].What["SMD ".Length..]} and {pads[j].What[(pads[j].What.LastIndexOf('.') + 1)..]}";
                            issues.Add(new("Between pins", $"Track of {track.Signal?.Name} runs between pins {names}.", Centre(channel), track.Layer)
                            {
                                Outline = Outline(CopperGeometry.Intersect(track.Shape, channel)),
                            });
                        }
                    }
                }
            }
        }
    }

    public const int IcPins = 6;
    public const double PinGap = 0.8;

    // A pad as wide as high with fully rounded corners: a BGA ball.
    private static bool Round(CopperItem pad)
    {
        var b = pad.Bounds;
        return Math.Abs(b.Width - b.Height) < 0.02 && Clipper.Area(pad.Shape) > 0.9 * Math.PI * b.Width * b.Width / 4;
    }

    // The space between two neighbouring pins of a row: alike in size, side by side; their joint outline less every
    // pad of the part (so a pin in between makes them no neighbours), kept a little off the pads.
    private static PathsD? Channel(CopperItem a, CopperItem b, PathsD allPads)
    {
        var (ra, rb) = (a.Bounds, b.Bounds);
        if (Gap(ra, rb) > PinGap || Gap(ra, rb) <= 0)
            return null;
        static bool Alike(double x, double y) => Math.Abs(x - y) <= 0.1 * Math.Max(x, y) + 0.01;
        if (!Alike(ra.Width, rb.Width) || !Alike(ra.Height, rb.Height))
            return null;
        // Side by side: they overlap at least half the smaller pad across the gap.
        var overlapX = Math.Min(ra.right, rb.right) - Math.Max(ra.left, rb.left);
        var overlapY = Math.Min(ra.bottom, rb.bottom) - Math.Max(ra.top, rb.top);
        var sideBySide = overlapY >= 0.5 * Math.Min(ra.Height, rb.Height) && overlapX < 0
            || overlapX >= 0.5 * Math.Min(ra.Width, rb.Width) && overlapY < 0;
        if (!sideBySide)
            return null;
        var points = a.Shape.Concat(b.Shape).SelectMany(p => p).Select(CopperGeometry.P).ToList();
        var hull = CopperGeometry.Path(ConvexHull(points));
        var channel = CopperGeometry.Difference(new PathsD { hull }, allPads);
        // Another pin in between leaves the channel in pieces, or none: then these two are not neighbours.
        var pieces = CopperGeometry.Areas(channel, 0);
        return pieces.Count == 1 && pieces[0].Holes.Count == 0 && Clipper.Area(channel) > 1e-6 ? channel : null;
    }

    // Whether a track's centre line passes through the channel (tested in short steps along it).
    private static bool CentreLineIn(Wire wire, PathsD channel)
    {
        var points = CopperGeometry.WirePoints(wire);
        for (var k = 1; k < points.Count; k++)
        {
            var (from, to) = (points[k - 1], points[k]);
            var steps = Math.Max(1, (int)(from.DistanceTo(to) / 0.02));
            for (var s = 0; s <= steps; s++)
            {
                var p = new Point(from.X + (to.X - from.X) * s / steps, from.Y + (to.Y - from.Y) * s / steps);
                if (channel.Any(c => Clipper.PointInPolygon(CopperGeometry.P(p), c) == PointInPolygonResult.IsInside))
                    return true;
            }
        }
        return false;
    }

    private static List<Point> ConvexHull(List<Point> points)
    {
        var sorted = points.Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        if (sorted.Count < 3)
            return sorted;
        static double Cross(Point o, Point a, Point b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        var hull = new List<Point>();
        foreach (var pass in new[] { sorted, Enumerable.Reverse(sorted).ToList() })
        {
            var start = hull.Count;
            foreach (var p in pass)
            {
                while (hull.Count >= start + 2 && Cross(hull[^2], hull[^1], p) <= 0)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            hull.RemoveAt(hull.Count - 1);
        }
        return hull;
    }

    private static IReadOnlyList<IReadOnlyList<Point>> Outline(PathsD paths) =>
        paths.Where(p => p.Count >= 3).Select(p => (IReadOnlyList<Point>)p.Select(CopperGeometry.P).ToList()).ToList();

    private static Point Mid(Wire w) => new((w.From.X + w.To.X) / 2, (w.From.Y + w.To.Y) / 2);

    /// <summary>Every drilled hole: pads and vias (plated) and holes (not plated), with where and what.</summary>
    public static IEnumerable<(Point At, double Diameter, bool Plated, string What, int From, int To)> Drills(Board board)
    {
        foreach (var signal in board.Signals)
        {
            foreach (var via in signal.Vias)
                yield return (via.Position, via.Drill, true, $"Via of {signal.Name}", via.From, via.To);
        }
        foreach (var element in board.Elements.Values)
        {
            if (board.PackageOf(element) is not { } package)
                continue;
            foreach (var pad in package.Pads.Where(p => p.Drill > 0))
                yield return (element.Transform.Apply(pad.Position), pad.Drill, true, $"Pad {element.Name}.{pad.Name}", 1, 16);
            foreach (var hole in package.Holes)
                yield return (element.Transform.Apply(hole.Position), hole.Drill, false, $"Hole of {element.Name}", 1, 16);
        }
        foreach (var hole in board.Holes)
            yield return (hole.Position, hole.Drill, false, "Hole", 1, 16);
    }

    // The distance asked between two kinds of copper of different signals. SMDs count as pads here.
    private static double Required(DesignRules rules, CopperKind a, CopperKind b)
    {
        static int Rank(CopperKind k) => k switch
        {
            CopperKind.Smd or CopperKind.Pad => 1, CopperKind.Via => 2, _ => 3,
        };
        if (Rank(a) > Rank(b))
            (a, b) = (b, a);
        return (Rank(a), Rank(b)) switch
        {
            (1, 1) => rules.Mm("mdPadPad"),
            (1, 2) => rules.Mm("mdPadVia"),
            (2, 2) => rules.Mm("mdViaVia"),
            (1, _) => rules.Mm("mdWirePad"),
            (2, _) => rules.Mm("mdWireVia"),
            _ => rules.Mm("mdWireWire"),
        };
    }

    // The distance asked between an SMD and a pad, SMD or via of its own signal (0: not checked). An SMD and an SMD
    // or pad of the same part are not measured, nor an SMD and a micro via.
    private static double SameSignal(DesignRules rules, CopperItem a, CopperItem b)
    {
        if (b.Kind == CopperKind.Smd && a.Kind != CopperKind.Smd)
            (a, b) = (b, a);
        if (a.Kind != CopperKind.Smd)
            return 0;
        var microVia = rules.Mm("msMicroVia");
        return b.Kind switch
        {
            CopperKind.Smd when a.Element != b.Element => rules.Mm("mdSmdSmd"),
            CopperKind.Pad when a.Element != b.Element => rules.Mm("mdSmdPad"),
            CopperKind.Via when !(microVia < rules.Mm("msDrill") && b.Source is Via via && via.Drill < microVia) => rules.Mm("mdSmdVia"),
            _ => 0,
        };
    }

    // Copper of different signals (or of a signal and copper without one) closer than the rules allow.
    /// <param name="only">When given, only pairs with at least one of these items are measured (live DRC).</param>
    private static void Clearances(Board board, List<CopperItem> items, List<DrcIssue> issues, int maxIssues, Func<CopperItem, bool>? only = null)
    {
        var rules = board.Rules;
        var largest = new[] { "mdWireWire", "mdWirePad", "mdWireVia", "mdPadPad", "mdPadVia", "mdViaVia", "mdSmdPad", "mdSmdVia", "mdSmdSmd" }.Max(rules.Mm);
        const double cell = 2.0;
        var grown = new Dictionary<(CopperItem, double), PathsD>(ReferenceEqualityComparer2.Instance);
        PathsD Grown(CopperItem item, double d)
        {
            if (!grown.TryGetValue((item, d), out var g))
                grown[(item, d)] = g = CopperGeometry.Inflate(item.Shape, d);
            return g;
        }

        foreach (var layerItems in items.Where(i => i.Layer != 0).GroupBy(i => i.Layer))
        {
            // A grid of cells, so each piece is measured only against its neighbours.
            var grid = new Dictionary<(int, int), List<int>>();
            var list = layerItems.ToList();
            for (var i = 0; i < list.Count; i++)
            {
                var b = list[i].Bounds;
                for (var x = (int)Math.Floor((b.left - largest) / cell); x <= (int)Math.Floor((b.right + largest) / cell); x++)
                {
                    for (var y = (int)Math.Floor((b.top - largest) / cell); y <= (int)Math.Floor((b.bottom + largest) / cell); y++)
                    {
                        if (!grid.TryGetValue((x, y), out var bucket))
                            grid[(x, y)] = bucket = new List<int>();
                        bucket.Add(i);
                    }
                }
            }
            var seen = new HashSet<(int, int)>();
            var reported = new Dictionary<string, int>();
            foreach (var bucket in grid.Values)
            {
                for (var m = 0; m < bucket.Count; m++)
                {
                    for (var n = m + 1; n < bucket.Count; n++)
                    {
                        var (i, j) = (Math.Min(bucket[m], bucket[n]), Math.Max(bucket[m], bucket[n]));
                        if (!seen.Add((i, j)))
                            continue;
                        var (a, b) = (list[i], list[j]);
                        if (only is not null && !only(a) && !only(b))
                            continue;
                        // Copper drawn in a package belongs to no signal for the DRC, as in Eagle: any pad, track or
                        // via it touches is an overlap (a printed coil on its pads, an antenna on its feed), even
                        // its own part's. Two pieces of drawn copper are not measured against each other.
                        var drawnA = a.Kind == CopperKind.Drawing;
                        var drawnB = b.Kind == CopperKind.Drawing;
                        if (drawnA && drawnB)
                            continue;
                        if (!drawnA && !drawnB && a.Signal is null && b.Signal is null)
                            continue;
                        var same = !drawnA && !drawnB && a.Signal == b.Signal;
                        var d = same ? SameSignal(rules, a, b) : Required(rules, a.Kind, b.Kind);
                        if (d <= 0)
                            continue;
                        if (Gap(a.Bounds, b.Bounds) >= d)
                            continue;
                        // A large piece (a poured polygon) is cut to the neighbourhood first.
                        var near = new RectD(b.Bounds.left - d - 0.01, b.Bounds.top - d - 0.01, b.Bounds.right + d + 0.01, b.Bounds.bottom + d + 0.01);
                        var aGrown = Grown(a, Math.Max(d - Tolerance, 0));
                        if (a.Kind == CopperKind.Pour)
                            aGrown = Clipper.RectClip(near, aGrown, CopperGeometry.Precision);
                        var overlap = CopperGeometry.Intersect(aGrown, b.Kind == CopperKind.Pour ? Clipper.RectClip(Grow(a.Bounds, d + 0.01), b.Shape, CopperGeometry.Precision) : b.Shape);
                        if (Clipper.Area(overlap) < 1e-7)
                            continue;
                        var at = Centre(overlap);
                        // Of one signal, copper touching is joined, not an overlap: only the clearance is measured.
                        var touching = !same && Clipper.Area(CopperGeometry.Intersect(a.Shape, b.Shape)) > 1e-7;
                        // Package copper is drawn in many pieces: one finding per joined piece and what it meets.
                        // Against drawn copper, a signal's tracks and vias count once, each pad once.
                        var drawn = drawnA || drawnB;
                        string Key(CopperItem x) => x.Piece != 0 ? $"piece {x.Piece}"
                            : drawn && x.Kind is CopperKind.Track or CopperKind.Via or CopperKind.Pour && x.Signal is not null ? $"signal {x.Signal.Name}"
                            : $"{x.What}@{x.At.X:0.###},{x.At.Y:0.###}";
                        // One finding per pair; an overlap says more than a clearance and takes its place.
                        var pairKey = string.Join("|", new[] { Key(a), Key(b) }.Order()) + $"|{a.Layer}";
                        var shape = touching ? CopperGeometry.Intersect(a.Shape, b.Shape) : overlap;
                        var finding = new DrcIssue(touching ? "Overlap" : "Clearance",
                            touching ? $"{Cap(a.What)} overlaps {b.What}." : $"{Cap(a.What)} is closer than {d:0.###} mm to {b.What}{(same ? " (same signal)" : "")}.", touching ? Centre(shape) : at, a.Layer)
                        {
                            Outline = Outline(shape),
                        };
                        if (reported.TryGetValue(pairKey, out var earlier))
                        {
                            if (touching && issues[earlier].Kind == "Clearance")
                                issues[earlier] = finding;
                            continue;
                        }
                        reported[pairKey] = issues.Count;
                        issues.Add(finding);
                        if (issues.Count >= maxIssues)
                            return;
                    }
                }
            }
        }
    }

    // Copper closer to the board's edge (or a cut-out) than the copper/dimension rule; holes count as edge too.
    private static void Dimension(Board board, List<CopperItem> items, List<DrcIssue> issues)
    {
        var outline = CopperGeometry.Outline(board);
        if (outline is null)
            return;
        var distance = board.Rules.Mm("mdCopperDimension");
        var inside = CopperGeometry.Inflate(outline, -(distance - Tolerance));
        var holes = items.Where(i => i.Kind == CopperKind.Hole).ToList();
        var reported = new HashSet<string>();
        foreach (var item in items.Where(i => i.Kind is not (CopperKind.Hole or CopperKind.Pour)))
        {
            var outside = CopperGeometry.Difference(item.Shape, inside);
            if (Clipper.Area(outside) > 1e-7 && reported.Add($"{item.What}/{item.Layer}/{item.At}"))
                issues.Add(new("Dimension", $"{Cap(item.What)} is closer than {distance:0.###} mm to the board's edge.", Centre(outside), item.Layer) { Outline = Outline(item.Shape) });
        }
        foreach (var hole in holes)
        {
            foreach (var item in items.Where(i => i.Kind is not (CopperKind.Hole or CopperKind.Pour) && Gap(i.Bounds, hole.Bounds) < distance))
            {
                var overlap = CopperGeometry.Intersect(CopperGeometry.Inflate(hole.Shape, distance - Tolerance), item.Shape);
                if (Clipper.Area(overlap) > 1e-7 && reported.Add($"{item.What}/{item.Layer}/{hole.At}"))
                    issues.Add(new("Dimension", $"{Cap(item.What)} is closer than {distance:0.###} mm to {hole.What}.", Centre(overlap), item.Layer) { Outline = Outline(item.Shape) });
            }
        }
    }

    // Holes closer together than the drill distance rule (a via in a pad of its own signal is not counted).
    private static void DrillDistances(Board board, List<DrcIssue> issues)
    {
        var distance = board.Rules.Mm("mdDrill");
        var drills = Drills(board).ToList();
        for (var i = 0; i < drills.Count; i++)
        {
            for (var j = i + 1; j < drills.Count; j++)
            {
                var (a, b) = (drills[i], drills[j]);
                var gap = a.At.DistanceTo(b.At) - a.Diameter / 2 - b.Diameter / 2;
                if (gap < distance - 1e-6)
                    issues.Add(new("Drill distance", $"{a.What} and {b.What}: drills {Math.Max(gap, 0):0.###} mm apart, less than {distance:0.###} mm.",
                        new Point((a.At.X + b.At.X) / 2, (a.At.Y + b.At.Y) / 2), 0));
            }
        }
    }

    private static double Gap(RectD a, RectD b)
    {
        var dx = Math.Max(0, Math.Max(a.left - b.right, b.left - a.right));
        var dy = Math.Max(0, Math.Max(a.top - b.bottom, b.top - a.bottom));
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static RectD Grow(RectD r, double d) => new(r.left - d, r.top - d, r.right + d, r.bottom + d);

    private static Point Centre(PathsD paths)
    {
        var b = Clipper.GetBounds(paths);
        return new Point((b.left + b.right) / 2, (b.top + b.bottom) / 2);
    }

    private static string Cap(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    // Items are records (compared by value); the cache must tell two equal-looking pieces apart.
    private sealed class ReferenceEqualityComparer2 : IEqualityComparer<(CopperItem, double)>
    {
        public static readonly ReferenceEqualityComparer2 Instance = new();
        public bool Equals((CopperItem, double) x, (CopperItem, double) y) => ReferenceEquals(x.Item1, y.Item1) && x.Item2 == y.Item2;
        public int GetHashCode((CopperItem, double) obj) => System.HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Item1), obj.Item2);
    }
}
