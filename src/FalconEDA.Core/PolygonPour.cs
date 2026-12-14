using Clipper2Lib;

namespace FalconEDA.Core;

/// <summary>
/// Pouring the board's copper polygons (Eagle's RATSNEST): each polygon fills its outline, within the board less
/// the copper-to-edge distance, keeps its clearance from the other signals' copper, holes and restrict areas,
/// joins its own pads with thermal bars (or solidly), loses what is thinner than its width, and drops pieces that
/// touch nothing of its signal unless it keeps orphans. Polygons are poured by rank; later ones keep away from
/// earlier ones of other signals.
/// </summary>
public static class PolygonPour
{
    // Arcs are cut into short straight pieces, which lie a little inside the true circle: a few µm more
    // clearance keeps the pour clear of what it avoids in the DRC.
    private const double Margin = 0.012;

    public static void Pour(Board board)
    {
        board.Poured.Clear();
        var rules = board.Rules;
        var items = CopperGeometry.Items(board, withPours: false);
        var outline = CopperGeometry.Outline(board);
        var inside = outline is null ? null : CopperGeometry.Inflate(outline, -rules.Mm("mdCopperDimension"));
        var poured = new List<(Signal Signal, Polygon Polygon, PathsD Copper, double Isolate)>();

        var polygons = board.Signals.SelectMany(s => s.Polygons.Select(p => (Signal: s, Polygon: p)))
            .Where(x => x.Polygon.Vertices.Count >= 3)
            .Select((x, i) => (x.Signal, x.Polygon, Order: i))
            .OrderBy(x => x.Polygon.Rank).ThenBy(x => x.Order);
        foreach (var (signal, polygon, _) in polygons)
        {
            var copper = PourOne(board, signal, polygon, items, inside, poured);
            board.Poured[polygon] = CopperGeometry.Areas(copper, polygon.Layer);
            poured.Add((signal, polygon, copper, polygon.Isolate));
        }
    }

    private static PathsD PourOne(Board board, Signal signal, Polygon polygon, List<CopperItem> items, PathsD? inside,
        List<(Signal Signal, Polygon Polygon, PathsD Copper, double Isolate)> poured)
    {
        var rules = board.Rules;
        var layer = polygon.Layer;
        var width = Math.Max(polygon.Width, 0.001);
        var isolate = polygon.Isolate;

        // The outline is the middle of the polygon's border line: the copper reaches half its width beyond it.
        var area = CopperGeometry.Inflate(CopperGeometry.Union(new PathsD { CopperGeometry.Path(polygon.Vertices) }, FillRule.EvenOdd), width / 2);
        if (inside is not null)
            area = CopperGeometry.Intersect(area, inside);
        var restrict = RestrictAreas(board, layer);
        if (restrict.Count > 0)
            area = CopperGeometry.Difference(area, restrict);
        if (area.Count == 0)
            return [];
        var bounds = Clipper.GetBounds(area);

        // What the polygon keeps away from: other signals' copper, holes, copper without a signal, and the
        // pads of its own signal it joins by thermal bars (their gap).
        var thermals = polygon.Thermals;
        var thermalGap = Math.Max(rules.Mm("slThermalIsolate"), 0);
        var keepAway = new PathsD();
        var anchors = new PathsD();
        var spokes = new PathsD();
        foreach (var item in items)
        {
            if (item.Layer != layer && item.Layer != 0)
                continue;
            if (!Near(item.Bounds, bounds, 2))
                continue;
            var own = item.Signal == signal && item.Kind != CopperKind.Hole && item.Kind != CopperKind.Drawing;
            if (own)
            {
                anchors.AddRange(item.Shape);
                if (thermals && item.Thermals && item.Kind is CopperKind.Pad or CopperKind.Smd or CopperKind.Via)
                {
                    keepAway.AddRange(CopperGeometry.Inflate(item.Shape, Math.Max(thermalGap, 0.05)));
                    spokes.AddRange(Spokes(item, thermalGap, width));
                }
                continue;
            }
            var clearance = item.Kind switch
            {
                CopperKind.Track or CopperKind.Drawing => rules.Mm("mdWireWire"),
                CopperKind.Pad or CopperKind.Smd => rules.Mm("mdWirePad"),
                CopperKind.Via => rules.Mm("mdWireVia"),
                CopperKind.Hole => rules.Mm("mdCopperDimension"),
                _ => rules.Mm("mdWireWire"),
            };
            keepAway.AddRange(CopperGeometry.Inflate(item.Shape, Math.Max(clearance, isolate) + Margin));
        }
        foreach (var (otherSignal, other, copper, otherIsolate) in poured)
        {
            if (other.Layer != layer || otherSignal == signal)
                continue;
            keepAway.AddRange(CopperGeometry.Inflate(copper, Math.Max(Math.Max(isolate, otherIsolate), rules.Mm("mdWireWire")) + Margin));
        }

        var fill = keepAway.Count > 0 ? CopperGeometry.Difference(area, CopperGeometry.Union(keepAway)) : area;
        // Nothing thinner than the polygon's width: shrink by half of it and grow back.
        fill = CopperGeometry.Inflate(CopperGeometry.Inflate(fill, -width / 2), width / 2);
        if (spokes.Count > 0)
        {
            // Thermal bars only where copper may go: inside the area and clear of the other signals.
            var others = keepAway.Count > 0 ? CopperGeometry.Difference(area, OthersOnly(board, signal, layer, items, isolate, bounds, poured)) : area;
            fill = CopperGeometry.Union(new PathsD(fill.Concat(CopperGeometry.Intersect(spokes, others))));
        }

        if (polygon.Orphans || fill.Count == 0)
            return fill;
        // Drop the pieces that touch nothing of the signal.
        var anchorsUnion = CopperGeometry.Union(anchors);
        var kept = new PathsD();
        foreach (var piece in CopperGeometry.Areas(fill, layer))
        {
            var paths = CopperGeometry.Paths(piece);
            var region = CopperGeometry.Union(paths, FillRule.EvenOdd);
            if (Clipper.Area(CopperGeometry.Intersect(region, anchorsUnion)) > 1e-6)
                kept.AddRange(paths);
        }
        return kept.Count == 0 ? [] : CopperGeometry.Union(kept, FillRule.EvenOdd);
    }

    // The other signals' copper with its clearance (for where thermal bars may go).
    private static PathsD OthersOnly(Board board, Signal signal, int layer, List<CopperItem> items, double isolate, RectD bounds,
        List<(Signal Signal, Polygon Polygon, PathsD Copper, double Isolate)> poured)
    {
        var rules = board.Rules;
        var others = new PathsD();
        foreach (var item in items.Where(i => (i.Layer == layer || i.Layer == 0) && i.Signal != signal && Near(i.Bounds, bounds, 2)))
            others.AddRange(CopperGeometry.Inflate(item.Shape, Math.Max(isolate, rules.Mm("mdWirePad")) + Margin));
        foreach (var (otherSignal, other, copper, _) in poured.Where(p => p.Polygon.Layer == layer && p.Signal != signal))
            others.AddRange(CopperGeometry.Inflate(copper, Math.Max(isolate, rules.Mm("mdWireWire")) + Margin));
        return CopperGeometry.Union(others);
    }

    // Four bars from a pad's middle, left, right, up and down, across the thermal gap into the polygon.
    private static PathsD Spokes(CopperItem item, double gap, double width)
    {
        var b = item.Bounds;
        var half = Math.Max(b.Width, b.Height) / 2;
        var reach = half + gap + width * 2;
        var bar = Math.Min(Math.Max(width, item.Size * 0.5), Math.Max(item.Size, width));
        var c = item.At;
        var spokes = new PathsD();
        spokes.AddRange(CopperGeometry.Stroke([new Point(c.X - reach, c.Y), new Point(c.X + reach, c.Y)], bar));
        spokes.AddRange(CopperGeometry.Stroke([new Point(c.X, c.Y - reach), new Point(c.X, c.Y + reach)], bar));
        return spokes;
    }

    // Areas a polygon may not fill: tRestrict (41) on top, bRestrict (42) on the bottom, from packages and the board.
    private static PathsD RestrictAreas(Board board, int layer)
    {
        var restrict = layer == 1 ? 41 : layer == 16 ? 42 : 0;
        var areas = restrict == 0 ? [] : RestrictShapes(board, restrict);
        return areas.Count == 0 ? [] : CopperGeometry.Union(new PathsD(areas.SelectMany(a => a.Area)));
    }

    /// <summary>
    /// The areas drawn on a restrict layer (41 tRestrict, 42 bRestrict, 43 vRestrict), by whom: each part's (its own
    /// bottom side's when it is on the bottom) and the board's (no owner).
    /// </summary>
    public static List<(string? Owner, PathsD Area, RectD Bounds)> RestrictShapes(Board board, int restrict)
    {
        var result = new List<(string?, PathsD, RectD)>();
        void Collect(string? owner, Graphics graphics, Transform transform, Func<int, int> flip)
        {
            var areas = new PathsD();
            foreach (var p in graphics.Polygons.Where(p => flip(p.Layer) == restrict && p.Vertices.Count >= 3))
                areas.AddRange(CopperGeometry.Inflate(CopperGeometry.Solid(p.Vertices.Select(transform.Apply)), p.Width / 2));
            foreach (var r in graphics.Rectangles.Where(r => flip(r.Layer) == restrict))
                areas.AddRange(CopperGeometry.Solid(CopperGeometry.RectangleCorners(r).Select(transform.Apply)));
            foreach (var c in graphics.Circles.Where(c => flip(c.Layer) == restrict))
                areas.AddRange(CopperGeometry.Circle(transform.Apply(c.Center), c.Radius + c.Width / 2));
            foreach (var w in graphics.Wires.Where(w => flip(w.Layer) == restrict))
                areas.AddRange(CopperGeometry.Stroke(CopperGeometry.WirePoints(w).Select(transform.Apply).ToList(), w.Width));
            if (areas.Count == 0)
                return;
            var union = CopperGeometry.Union(areas);
            result.Add((owner, union, Clipper.GetBounds(union)));
        }
        Collect(null, board.Plain, Transform.Identity, l => l);
        foreach (var element in board.Elements.Values)
        {
            if (board.PackageOf(element) is { } package)
                Collect(element.Name, package.Graphics, element.Transform, element.IsBottom ? Board.Flip : l => l);
        }
        return result;
    }

    private static bool Near(RectD a, RectD b, double margin) =>
        a.left <= b.right + margin && a.right >= b.left - margin && a.top <= b.bottom + margin && a.bottom >= b.top - margin;
}
