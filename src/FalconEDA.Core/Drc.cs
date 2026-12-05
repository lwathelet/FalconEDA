using Clipper2Lib;

namespace FalconEDA.Core;

/// <summary>One design rule violation: what, where, and on which layer (0: not one layer).</summary>
public sealed record DrcIssue(string Kind, string Text, Point At, int Layer)
{
    public override string ToString() => Text;
}

/// <summary>
/// The design rule check: the board's copper against its design rules, with the polygons poured first. Clearance
/// between signals (wire, pad, SMD and via pairs as Eagle names them), minimum width and drill, copper near the
/// board's edge, drills too close together, and connections not routed yet.
/// </summary>
public static class Drc
{
    // Measuring tolerance: arcs are cut into short straight pieces a couple of µm inside the true circle.
    private const double Tolerance = 0.003;

    public static List<DrcIssue> Check(Board board, int maxIssues = 1000)
    {
        PolygonPour.Pour(board);
        var rules = board.Rules;
        var issues = new List<DrcIssue>();
        var items = CopperGeometry.Items(board);

        // Width and drill.
        var minWidth = rules.Mm("msWidth");
        foreach (var signal in board.Signals)
        {
            foreach (var wire in signal.Wires.Where(w => w.Layer is >= 1 and <= 16 && w.Width > 0 && w.Width < minWidth - 1e-6))
                issues.Add(new("Width", $"Track of {signal.Name} is {wire.Width:0.###} mm wide, less than {minWidth:0.###} mm.", Mid(wire), wire.Layer));
        }
        var minDrill = rules.Mm("msDrill");
        foreach (var drill in Drills(board).Where(d => d.Diameter < minDrill - 1e-6))
            issues.Add(new("Drill", $"{drill.What} has a {drill.Diameter:0.###} mm drill, less than {minDrill:0.###} mm.", drill.At, 0));

        Clearances(board, items, issues, maxIssues);
        Dimension(board, items, issues);
        DrillDistances(board, issues);

        foreach (var airwire in Ratsnest.Build(board))
        {
            issues.Add(new("Airwire", $"{airwire.Signal} is not routed between ({airwire.From.X:0.###} {airwire.From.Y:0.###}) and ({airwire.To.X:0.###} {airwire.To.Y:0.###}).",
                new Point((airwire.From.X + airwire.To.X) / 2, (airwire.From.Y + airwire.To.Y) / 2), 0));
        }
        return issues.Take(maxIssues).ToList();
    }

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

    // The distance Eagle asks between two kinds of copper.
    private static double Required(DesignRules rules, CopperKind a, CopperKind b)
    {
        static int Rank(CopperKind k) => k switch
        {
            CopperKind.Smd => 0, CopperKind.Pad => 1, CopperKind.Via => 2, _ => 3,
        };
        if (Rank(a) > Rank(b))
            (a, b) = (b, a);
        return (a, b) switch
        {
            (CopperKind.Smd, CopperKind.Smd) => rules.Mm("mdSmdSmd"),
            (CopperKind.Smd, CopperKind.Pad) => rules.Mm("mdSmdPad"),
            (CopperKind.Smd, CopperKind.Via) => rules.Mm("mdSmdVia"),
            (CopperKind.Pad, CopperKind.Pad) => rules.Mm("mdPadPad"),
            (CopperKind.Pad, CopperKind.Via) => rules.Mm("mdPadVia"),
            (CopperKind.Via, CopperKind.Via) => rules.Mm("mdViaVia"),
            (CopperKind.Smd or CopperKind.Pad, _) => rules.Mm("mdWirePad"),
            (CopperKind.Via, _) => rules.Mm("mdWireVia"),
            _ => rules.Mm("mdWireWire"),
        };
    }

    // Copper of different signals (or of a signal and copper without one) closer than the rules allow.
    private static void Clearances(Board board, List<CopperItem> items, List<DrcIssue> issues, int maxIssues)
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
                        if (a.Signal == b.Signal && a.Signal is not null || a.Signal is null && b.Signal is null)
                            continue;
                        // A part's own copper and pads, and copper joining signals on purpose (a printed coil).
                        if (a.Element is not null && a.Element == b.Element && (a.Kind == CopperKind.Drawing || b.Kind == CopperKind.Drawing))
                            continue;
                        if (b.Signal is not null && a.Ties.Contains(b.Signal) || a.Signal is not null && b.Ties.Contains(a.Signal))
                            continue;
                        var d = Required(rules, a.Kind, b.Kind);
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
                        var touching = Clipper.Area(CopperGeometry.Intersect(a.Shape, b.Shape)) > 1e-7;
                        issues.Add(new(touching ? "Overlap" : "Clearance",
                            touching ? $"{Cap(a.What)} overlaps {b.What}." : $"{Cap(a.What)} is closer than {d:0.###} mm to {b.What}.", at, a.Layer));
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
        var inside = CopperGeometry.Inflate(outline, -(distance - 0.0005));
        var holes = items.Where(i => i.Kind == CopperKind.Hole).ToList();
        var reported = new HashSet<string>();
        foreach (var item in items.Where(i => i.Kind is not (CopperKind.Hole or CopperKind.Pour)))
        {
            var outside = CopperGeometry.Difference(item.Shape, inside);
            if (Clipper.Area(outside) > 1e-7 && reported.Add($"{item.What}/{item.Layer}/{item.At}"))
                issues.Add(new("Dimension", $"{Cap(item.What)} is closer than {distance:0.###} mm to the board's edge.", Centre(outside), item.Layer));
        }
        foreach (var hole in holes)
        {
            foreach (var item in items.Where(i => i.Kind is not (CopperKind.Hole or CopperKind.Pour) && Gap(i.Bounds, hole.Bounds) < distance))
            {
                var overlap = CopperGeometry.Intersect(CopperGeometry.Inflate(hole.Shape, distance - 0.0005), item.Shape);
                if (Clipper.Area(overlap) > 1e-7 && reported.Add($"{item.What}/{item.Layer}/{hole.At}"))
                    issues.Add(new("Dimension", $"{Cap(item.What)} is closer than {distance:0.###} mm to {hole.What}.", Centre(overlap), item.Layer));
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
