using Clipper2Lib;

namespace FalconEDA.Core;

/// <summary>
/// The checks the rules turn on one by one: track angles, the font of texts in copper, copper in restricted areas,
/// silkscreen on solder mask openings (with or without the names and values layers), track ends joining nothing,
/// and the outline width of polygons.
/// </summary>
public static partial class Drc
{
    private static void Misc(Board board, List<CopperItem> items, List<DrcIssue> issues, ITextOutliner? texts)
    {
        var rules = board.Rules;
        bool On(string name) => rules.Number(name) != 0;
        if (On("checkAngle"))
            Angles(board, issues);
        if (On("checkFont"))
            Fonts(board, issues, texts);
        if (On("checkRestrict"))
            Restricted(board, items, issues);
        if (On("checkStop"))
            SilkOnMask(board, issues, texts, On("checkNames"), On("checkValues"));
        if (On("checkWireStubs"))
            Stubs(board, items, issues);
        if (On("checkPolygonWidth"))
            PolygonWidths(board, issues);
    }

    // Straight tracks at 0°, 45°, 90° and so on (to a µm); arcs are not checked.
    private static void Angles(Board board, List<DrcIssue> issues)
    {
        foreach (var signal in board.Signals)
        {
            foreach (var wire in signal.Wires.Where(w => w.Layer is >= 1 and <= 16 && w.Curve == 0))
            {
                var (dx, dy) = (Math.Abs(wire.To.X - wire.From.X), Math.Abs(wire.To.Y - wire.From.Y));
                if (Math.Min(Math.Min(dx, dy), Math.Abs(dx - dy) / Math.Sqrt(2)) < 0.001)
                    continue;
                var angle = Math.Atan2(wire.To.Y - wire.From.Y, wire.To.X - wire.From.X) * 180 / Math.PI;
                issues.Add(new("Angle", $"Track of {signal.Name} runs at {GeometryMath.NormalizeAngle(angle) % 180:0.#}°, not a multiple of 45°.", Mid(wire), wire.Layer)
                {
                    Outline = Outline(CopperGeometry.Stroke(CopperGeometry.WirePoints(wire), wire.Width)),
                });
            }
        }
    }

    // Texts in copper not in the vector font: the copper made from them depends on the font a computer has.
    private static void Fonts(Board board, List<DrcIssue> issues, ITextOutliner? texts)
    {
        foreach (var text in BoardView.Build(board, keepMirror: true, signals: false).Texts
                     .Where(t => t.Layer is >= 1 and <= 16 && t.Font != "vector" && !string.IsNullOrWhiteSpace(t.Value)))
        {
            issues.Add(new("Font", $"Text \"{text.Value}\" in copper is not in the vector font.", text.Position, text.Layer)
            {
                Outline = texts is null ? [] : Outline(texts.Outline(text)),
            });
        }
    }

    // Copper on the top in a tRestrict area, on the bottom in a bRestrict one, vias in a vRestrict one. A part's
    // own restricted areas leave its own copper alone.
    private static void Restricted(Board board, List<CopperItem> items, List<DrcIssue> issues)
    {
        foreach (var (restrict, layer) in new[] { (41, 1), (42, 16), (43, 0) })
        {
            var areas = PolygonPour.RestrictShapes(board, restrict);
            if (areas.Count == 0)
                continue;
            var name = restrict switch { 41 => "tRestrict", 42 => "bRestrict", _ => "vRestrict" };
            var copper = layer == 0
                ? items.Where(i => i.Kind == CopperKind.Via).GroupBy(i => i.Source).Select(g => g.First())
                : items.Where(i => i.Layer == layer && i.Kind is CopperKind.Track or CopperKind.Pad or CopperKind.Smd or CopperKind.Via or CopperKind.Drawing);
            foreach (var item in copper)
            {
                foreach (var (owner, area, bounds) in areas)
                {
                    if (owner is not null && owner == item.Element || Gap(item.Bounds, bounds) > 0)
                        continue;
                    var overlap = CopperGeometry.Intersect(item.Shape, area);
                    if (Clipper.Area(overlap) < 1e-6)
                        continue;
                    var what = char.ToUpperInvariant(item.What[0]) + item.What[1..];
                    issues.Add(new("Restrict", $"{what} lies in a restricted area ({name}{(owner is null ? "" : $" of {owner}")}).", Centre(overlap), layer)
                    {
                        Outline = Outline(overlap),
                    });
                }
            }
        }
    }

    // Silkscreen (place, and the names and values layers when asked) over a solder mask opening: it would be printed
    // on the copper to be soldered.
    private static void SilkOnMask(Board board, List<DrcIssue> issues, ITextOutliner? texts, bool names, bool values)
    {
        var view = BoardView.Build(board, keepMirror: true, signals: false);
        foreach (var (side, stop, silk) in new[] { (1, 29, new[] { 21, 25, 27 }), (16, 30, new[] { 22, 26, 28 }) })
        {
            var openings = MaskOpenings(board, side).Concat(Drawn(view, stop, texts).Select(d => (What: "solder mask area", d.Shape)))
                .Where(o => o.Shape.Count > 0).Select(o => (o.What, o.Shape, Bounds: Clipper.GetBounds(o.Shape))).ToList();
            var layers = silk.Where(l => l is 21 or 22 || names && l is 25 or 26 || values && l is 27 or 28).ToHashSet();
            foreach (var layer in layers)
            {
                var layerName = layer switch { 21 => "tPlace", 22 => "bPlace", 25 => "tNames", 26 => "bNames", 27 => "tValues", _ => "bValues" };
                foreach (var (what, shape) in Drawn(view, layer, texts))
                {
                    var bounds = Clipper.GetBounds(shape);
                    foreach (var opening in openings.Where(o => Gap(o.Bounds, bounds) <= 0))
                    {
                        var overlap = CopperGeometry.Intersect(shape, opening.Shape);
                        if (Clipper.Area(overlap) < 1e-6)
                            continue;
                        issues.Add(new("Stop mask", $"{what} on {layerName} lies in the solder mask opening of {opening.What}.", Centre(overlap), layer)
                        {
                            Outline = Outline(overlap),
                        });
                    }
                }
            }
        }
    }

    // The openings in the solder mask of one side, as the manufacturing files have them.
    private static IEnumerable<(string What, PathsD Shape)> MaskOpenings(Board board, int side)
    {
        var rules = board.Rules;
        foreach (var element in board.Elements.Values)
        {
            if (board.PackageOf(element) is not { } package)
                continue;
            foreach (var pad in package.Pads.Where(p => p.Stop))
                yield return ($"pad {element.Name}.{pad.Name}", CopperGeometry.Inflate(CopperGeometry.PadShape(board, element, pad, side), rules.StopFrame(rules.PadDiameter(pad, side))));
            foreach (var smd in package.Smds.Where(s => s.Stop && (element.IsBottom ? Board.Flip(s.Layer) : s.Layer) == side))
            {
                var grow = rules.StopFrame(Math.Min(smd.Width, smd.Height));
                var sized = smd.Clone();
                sized.Width += 2 * grow;
                sized.Height += 2 * grow;
                yield return ($"SMD {element.Name}.{smd.Name}", CopperGeometry.SmdShape(element, sized));
            }
        }
        foreach (var hole in Drills(board).Where(d => !d.Plated))
            yield return (hole.What == "Hole" ? "a hole" : "the h" + hole.What[1..], CopperGeometry.Circle(hole.At, hole.Diameter / 2 + rules.StopFrame(hole.Diameter)));
        foreach (var signal in board.Signals)
        {
            foreach (var via in signal.Vias.Where(v => v.Drill > rules.ViaStopLimit && v.Joins(side)))
            {
                var d = rules.ViaDiameter(via, side);
                yield return ($"a via of {signal.Name}", CopperGeometry.Circle(via.Position, d / 2 + rules.StopFrame(d)));
            }
        }
    }

    // What is drawn on a layer, piece by piece, as areas: lines, circles, rectangles, polygons and texts (texts only
    // with an outliner to give their letters).
    private static IEnumerable<(string What, PathsD Shape)> Drawn(Graphics view, int layer, ITextOutliner? texts)
    {
        foreach (var w in view.Wires.Where(w => w.Layer == layer))
            yield return ("A line", CopperGeometry.Stroke(CopperGeometry.WirePoints(w), Math.Max(w.Width, 0.001)));
        foreach (var c in view.Circles.Where(c => c.Layer == layer))
        {
            yield return ("A circle", c.Width <= 0
                ? CopperGeometry.Circle(c.Center, c.Radius)
                : CopperGeometry.Difference(CopperGeometry.Circle(c.Center, c.Radius + c.Width / 2), CopperGeometry.Circle(c.Center, Math.Max(c.Radius - c.Width / 2, 0))));
        }
        foreach (var r in view.Rectangles.Where(r => r.Layer == layer))
            yield return ("A rectangle", CopperGeometry.Solid(CopperGeometry.RectangleCorners(r)));
        foreach (var p in view.Polygons.Where(p => p.Layer == layer && p.Vertices.Count >= 3))
            yield return ("An area", p.Width > 0 ? CopperGeometry.Inflate(CopperGeometry.Solid(p.Vertices), p.Width / 2) : CopperGeometry.Solid(p.Vertices));
        if (texts is null)
            yield break;
        foreach (var t in view.Texts.Where(t => t.Layer == layer && !string.IsNullOrWhiteSpace(t.Value)))
            yield return ($"Text \"{t.Value}\"", CopperGeometry.Union(texts.Outline(t)));
    }

    // Track ends that join nothing of their signal: no other track, pad, SMD, via or polygon of it there.
    private static void Stubs(Board board, List<CopperItem> items, List<DrcIssue> issues)
    {
        var bySignal = items.Where(i => i.Signal is not null).ToLookup(i => (i.Signal, i.Layer));
        foreach (var signal in board.Signals)
        {
            foreach (var wire in signal.Wires.Where(w => w.Layer is >= 1 and <= 16 && w.From.DistanceTo(w.To) > 1e-6))
            {
                foreach (var end in new[] { wire.From, wire.To })
                {
                    var joined = bySignal[(signal, wire.Layer)].Any(i => !ReferenceEquals(i.Source, wire) && Covers(i, end));
                    if (joined)
                        continue;
                    issues.Add(new("Wire stub", $"Track of {signal.Name} ends at ({end.X:0.###} {end.Y:0.###}) without joining anything.", end, wire.Layer)
                    {
                        Outline = Outline(CopperGeometry.Circle(end, Math.Max(wire.Width, 0.1))),
                    });
                }
            }
        }
    }

    // Whether a point lies in (or on the edge of) a piece of copper, holes left out.
    private static bool Covers(CopperItem item, Point point)
    {
        var b = item.Bounds;
        if (point.X < b.left - 1e-6 || point.X > b.right + 1e-6 || point.Y < b.top - 1e-6 || point.Y > b.bottom + 1e-6)
            return false;
        var p = CopperGeometry.P(point);
        var inside = 0;
        foreach (var path in item.Shape)
        {
            var result = Clipper.PointInPolygon(p, path);
            if (result == PointInPolygonResult.IsOn)
                return true;
            if (result == PointInPolygonResult.IsInside)
                inside++;
        }
        return inside % 2 == 1;
    }

    // Polygons drawn with an outline thinner than the least track width (of the board or the signal's net class).
    private static void PolygonWidths(Board board, List<DrcIssue> issues)
    {
        var minWidth = board.Rules.Mm("msWidth");
        foreach (var signal in board.Signals)
        {
            var least = Math.Max(minWidth, board.NetClasses.FirstOrDefault(c => c.Number == signal.Class)?.Width ?? 0);
            foreach (var polygon in signal.Polygons.Where(p => p.Layer is >= 1 and <= 16 && p.Width < least - 1e-6 && p.Vertices.Count > 0))
                issues.Add(new("Width", $"Polygon of {signal.Name} has a {polygon.Width:0.###} mm outline, less than {least:0.###} mm.", polygon.Vertices[0], polygon.Layer));
        }
    }
}
