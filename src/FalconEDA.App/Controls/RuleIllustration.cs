using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FalconEDA.Core;
using Point = Avalonia.Point;
using Rect = Avalonia.Rect;
using Vector = Avalonia.Vector;
using Matrix = Avalonia.Matrix;

namespace FalconEDA.App.Controls;

/// <summary>
/// A small drawing of what a design rule measures: the copper concerned and the distance or size, marked with a
/// dimension. Drawn in a 200 × 200 frame, scaled to the control; pictures that depend on a setting (pad shapes,
/// elongation, the layer stack) read it from the rules shown.
/// </summary>
public sealed class RuleIllustration : Control
{
    private static readonly IBrush Paper = new SolidColorBrush(Color.Parse("#FBFAF6"));
    private static readonly IBrush Copper = new SolidColorBrush(Color.Parse("#C46A35"));
    private static readonly IBrush PadBrush = new SolidColorBrush(Color.Parse("#C9A227"));
    private static readonly IBrush Plating = new SolidColorBrush(Color.Parse("#8A4520"));
    private static readonly IBrush Laminate = new SolidColorBrush(Color.Parse("#D9CFA9"));
    private static readonly IBrush Prepreg = new SolidColorBrush(Color.Parse("#E8E1C4"));
    private static readonly IBrush Mask = new SolidColorBrush(Color.Parse("#552E8B57"));
    private static readonly IBrush Ink = new SolidColorBrush(Color.Parse("#1F4E79"));
    private static readonly IBrush Grey = new SolidColorBrush(Color.Parse("#7A7A7A"));
    private static readonly IBrush Warn = new SolidColorBrush(Color.Parse("#C92A2A"));
    private static readonly IPen Frame = new Pen(new SolidColorBrush(Color.Parse("#B8B8B8")), 1);
    private static readonly IPen Thin = new Pen(Ink, 1);
    private static readonly IPen HoleRim = new Pen(Grey, 1);
    private static readonly IPen MaskEdge = new Pen(new SolidColorBrush(Color.Parse("#2E8B57")), 1.5, new DashStyle([3, 2], 0));

    private string _rule = "";
    private DesignRules? _rules;
    private DrawingContext _g = null!;

    public RuleIllustration()
    {
        Width = 200;
        Height = 200;
    }

    /// <summary>Shows the picture for a rule (by its name in the rules), as the rules now set it.</summary>
    public void Show(string rule, DesignRules rules)
    {
        _rule = rule;
        _rules = rules;
        InvalidateVisual();
    }

    /// <summary>Draws again, after a setting the picture shows has changed.</summary>
    public void Refresh() => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(Paper, Frame, new Rect(Bounds.Size));
        var scale = Math.Min(Bounds.Width, Bounds.Height) / 200;
        _g = context;
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
            Draw(_rule);
    }

    private double Value(string name) => _rules?.Number(name) ?? 0;

    private void Draw(string rule)
    {
        switch (rule)
        {
            // Clearance between different signals.
            case "mdWireWire":
                Track(80, 35, 80, 140, 18);
                Track(120, 35, 120, 140, 18);
                DimH(89, 111, 172, 100);
                break;
            case "mdWirePad":
                Track(70, 35, 70, 150, 18);
                Pad(137, 62, 28, 11, PadShape.Octagon);
                Smd(109, 112, 169, 137);
                DimH(79, 109, 172, 62);
                break;
            case "mdWireVia":
                Track(80, 35, 80, 150, 18);
                Via(125, 92, 16, 7);
                DimH(89, 109, 172, 92);
                break;
            case "mdPadPad":
                Pad(60, 62, 30, 12, PadShape.Octagon);
                Pad(140, 62, 30, 12, PadShape.Octagon);
                Smd(30, 112, 90, 137);
                Smd(110, 112, 170, 137);
                DimH(90, 110, 172, 62);
                break;
            case "mdPadVia":
                Pad(60, 62, 30, 12, PadShape.Octagon);
                Smd(30, 112, 90, 137);
                Via(126, 92, 16, 7);
                DimH(90, 110, 172, 62);
                break;
            case "mdViaVia":
                Via(75, 92, 18, 8);
                Via(125, 92, 18, 8);
                DimH(93, 107, 172, 92);
                break;

            // Clearance within one signal.
            case "mdSmdSmd":
                Smd(20, 82, 80, 118);
                Smd(120, 82, 180, 118);
                Track(80, 100, 120, 100, 8);
                DimH(80, 120, 160, 100);
                Label(100, 40, "same signal");
                break;
            case "mdSmdPad":
                Smd(20, 82, 80, 118);
                Track(80, 100, 117, 100, 8);
                Pad(145, 100, 28, 11, PadShape.Octagon);
                DimH(80, 117, 160, 100);
                Label(100, 40, "same signal");
                break;
            case "mdSmdVia":
                Smd(30, 82, 90, 118);
                Track(90, 100, 116, 100, 8);
                Via(132, 100, 16, 7);
                DimH(90, 116, 160, 100);
                Label(100, 40, "same signal");
                break;

            // Distances.
            case "mdCopperDimension":
                _g.DrawRectangle(Laminate, null, new Rect(0, 0, 155, 200));
                _g.DrawLine(new Pen(Grey, 4), new Point(155, 15), new Point(155, 185));
                Pad(110, 50, 20, 8, PadShape.Octagon);
                Track(30, 100, 122, 100, 16); // its round end stops at the measuring line (x 130)
                Track(60, 100, 60, 145, 16);
                Smd(100, 125, 130, 150);
                DimH(130, 155, 176, 30);
                Label(78, 18, "board edge", right: 150);
                break;
            case "mdDrill":
                Pad(62, 62, 30, 14, PadShape.Octagon);
                Pad(138, 62, 30, 14, PadShape.Octagon);
                Hole(62, 128, 14);
                Hole(138, 128, 14);
                DimH(76, 124, 168, 62);
                break;

            // Sizes.
            case "msWidth":
                Track(100, 35, 100, 140, 26);
                DimH(87, 113, 172, 110);
                break;
            case "msDrill":
                Pad(100, 80, 36, 13, PadShape.Octagon);
                DimH(87, 113, 172, 80);
                break;
            case "msMicroVia":
                Section(4);
                BlindVia(100, 12, 1);
                DimH(94, 106, 20, 44);
                Label(100, 182, "one layer deep");
                break;
            case "msBlindViaRatio":
                Section(4);
                BlindVia(100, 20, 2);
                DimH(90, 110, 20, 44);
                Label(100, 14, "d", right: 126);
                DimV(64, 47, 78, 88);
                Label(52, 62, "t");
                Label(100, 182, "ratio = t / d");
                break;

            // Annular ring.
            case "rlMinPadTop" or "rlMaxPadTop" or "rlMinViaOuter" or "rlMaxViaOuter":
                Section(4);
                Through(rule.Contains("Via") ? 10 : 14, rule.Contains("Via") ? 14 : 20, rule.Contains("Via") ? 10 : 14);
                RingDim(rule.Contains("Via") ? 10 : 14, rule.Contains("Via") ? 14 : 20, top: true);
                break;
            case "rlMinPadBottom" or "rlMaxPadBottom":
                Section(4);
                Through(14, 20, 14);
                RingDim(14, 20, top: false);
                break;
            case "rlMinPadInner" or "rlMaxPadInner" or "rlMinViaInner" or "rlMaxViaInner":
            {
                Section(4);
                var via = rule.Contains("Via");
                var (drill, outer, inner) = via ? (10.0, 14.0, 10.0) : (14.0, 20.0, 14.0);
                Through(drill, outer, inner);
                DimH(100 + drill, 100 + drill + inner, 176, 78);
                Label(100, 12, "inner layers");
                break;
            }
            case "rlMinMicroViaOuter" or "rlMaxMicroViaOuter" or "rlMinMicroViaInner" or "rlMaxMicroViaInner"
                or "rvMicroViaOuter" or "rvMicroViaInner":
                Section(4);
                BlindVia(100, 12, 1);
                DimH(106, 118, 20, 44);
                Label(100, 182, "micro via");
                break;
            case "rvPadTop" or "rvPadInner" or "rvPadBottom" or "rvViaOuter" or "rvViaInner":
                Pad(100, 92, 48, 20, PadShape.Round);
                DimH(80, 120, 176, 92);
                Label(100, 188, "drill", right: 150);
                DimH(120, 148, 30, 92);
                Label(100, 14, "ring = drill × %");
                break;
            case "useDiameterPads" or "useDiameterVias":
                _g.DrawEllipse(PadBrush, null, new Point(100, 95), 62, 62);
                _g.DrawEllipse(null, new Pen(Ink, 1, new DashStyle([4, 3], 0)), new Point(100, 95), 40, 40);
                Hole(100, 95, 20);
                Label(100, 14, "library diameter, or the ring rules");
                Label(100, 182, "inner layers too");
                break;

            // Shapes.
            case "psTop" or "psBottom":
            {
                var shape = Value(rule);
                PadShape[] shapes = shape switch
                {
                    0 => [PadShape.Square, PadShape.Square, PadShape.Square],
                    1 => [PadShape.Round, PadShape.Round, PadShape.Round],
                    2 => [PadShape.Octagon, PadShape.Octagon, PadShape.Octagon],
                    _ => [PadShape.Round, PadShape.Square, PadShape.Octagon],
                };
                for (var i = 0; i < 3; i++)
                    Pad(45 + i * 55, 95, 20, 8, shapes[i]);
                Label(100, 30, rule == "psTop" ? "pads on the top" : "pads on the bottom");
                Label(100, 160, shape < 0 ? "as the library has them" : "all " + ShapeName(shapes[0]));
                break;
            }
            case "psFirst":
            {
                var outline = new Pen(Grey, 4);
                _g.DrawGeometry(null, outline, Poly((30, 40), (170, 40), (170, 160), (30, 160), (30, 112), (42, 112), (42, 88), (30, 88)));
                var first = Value(rule);
                for (var i = 0; i < 5; i++)
                {
                    Pad(52 + i * 24, 62, 9, 4, PadShape.Octagon);
                    Pad(52 + i * 24, 138, 9, 4, i == 0 && first >= 0 ? first switch { 0 => PadShape.Square, 1 => PadShape.Round, _ => PadShape.Octagon } : PadShape.Octagon);
                }
                Pointer(85, 185, 58, 146);
                Label(130, 182, "first pad");
                break;
            }
            case "psElongationLong":
            {
                var e = Math.Clamp(Value(rule), 0, 160) / 100 * 50;
                var (left, right) = (100 - 25 - e / 2, 100 + 25 + e / 2);
                _g.DrawRectangle(PadBrush, null, new Rect(left, 70, right - left, 50), 25, 25);
                _g.DrawEllipse(null, new Pen(Ink, 1, new DashStyle([4, 3], 0)), new Point(100, 95), 25, 25);
                Hole(100, 95, 10);
                DimH(75, 125, 160, 95);
                Label(100, 174, "d");
                if (e > 4)
                {
                    DimH(left, 75, 145, 95);
                    DimH(125, right, 145, 95);
                }
                Label(100, 30, "long pad: e = d × %");
                Label(100, 48, "e/2 beyond each end");
                break;
            }
            case "psElongationOffset":
            {
                var e = Math.Clamp(Value(rule), 0, 160) / 100 * 50;
                var (left, right) = (70 - 25, 70 + 25 + e);
                _g.DrawRectangle(PadBrush, null, new Rect(left, 70, right - left, 50), 25, 25);
                _g.DrawEllipse(null, new Pen(Ink, 1, new DashStyle([4, 3], 0)), new Point(70, 95), 25, 25);
                Hole(70, 95, 10);
                DimH(45, 95, 160, 95);
                Label(70, 174, "d");
                if (e > 4)
                {
                    DimH(95, right, 145, 95);
                    Label((95 + right) / 2, 130, "e");
                }
                Label(100, 30, "offset pad: e = d × %");
                break;
            }
            case "srRoundness" or "srMinRoundness" or "srMaxRoundness":
            {
                var share = Math.Clamp(Value("srRoundness"), 0, 1);
                var r = Math.Max(share * 35, rule == "srRoundness" ? 0 : 8);
                _g.DrawRectangle(Copper, null, new Rect(45, 60, 110, 70), r, r);
                Pointer(176, 30, 150, 62);
                Label(100, 160, "corner radius = shorter side × %");
                break;
            }

            // Supply.
            case "slThermalIsolate" or "slThermalsForVias":
            {
                var via = rule == "slThermalsForVias";
                var (r, gap, drill) = via ? (20.0, 14.0, 8.0) : (32.0, 14.0, 14.0);
                var area = new RectangleGeometry(new Rect(20, 20, 160, 150));
                var cut = new EllipseGeometry(new Rect(100 - r - gap, 95 - r - gap, 2 * (r + gap), 2 * (r + gap)));
                var poured = new CombinedGeometry(GeometryCombineMode.Exclude, area, cut);
                Hatched(poured, Copper);
                foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                {
                    var bar = dx != 0
                        ? new Rect(dx > 0 ? 100 + r - 2 : 100 - r - gap - 2, 95 - 6, gap + 4, 12)
                        : new Rect(100 - 6, dy > 0 ? 95 + r - 2 : 95 - r - gap - 2, 12, gap + 4);
                    _g.DrawRectangle(Copper, null, bar);
                }
                if (via)
                    Via(100, 95, r, drill);
                else
                    Pad(100, 95, r, drill, PadShape.Round);
                DimH(100 - r - gap, 100 - r, 186, 95 + 14);
                Label(100, 8, via ? "vias joined by thermal bars" : "thermal gap round a pad", right: 190);
                break;
            }

            // Masks.
            case "mlMinStopFrame" or "mvStopFrame" or "mlMaxStopFrame":
                _g.DrawRectangle(Mask, MaskEdge, new Rect(32, 52, 46, 86));
                Smd(40, 60, 70, 130);
                _g.DrawEllipse(Mask, MaskEdge, new Point(140, 95), 36, 36);
                Pad(140, 95, 28, 11, PadShape.Round);
                DimH(70, 78, 170, 95);
                DimH(168, 176, 170, 95);
                Label(100, 22, "mask opening round the copper");
                break;
            case "mlMinCreamFrame" or "mvCreamFrame" or "mlMaxCreamFrame":
                Smd(60, 50, 140, 140);
                Hatched(new RectangleGeometry(new Rect(70, 60, 60, 70)), Grey);
                DimH(130, 140, 172, 95);
                Label(100, 22, "paste inside the SMD");
                break;
            case "mlViaStopLimit":
                _g.DrawEllipse(Mask, null, new Point(60, 95), 26, 26);
                Via(60, 95, 18, 6);
                _g.DrawEllipse(Mask, null, new Point(60, 95), 18, 18);
                _g.DrawEllipse(null, MaskEdge, new Point(140, 95), 30, 30);
                Via(140, 95, 22, 12);
                DimH(128, 152, 170, 95);
                Label(60, 140, "covered");
                Label(140, 140, "opening");
                Label(100, 22, "drill larger than the limit: opening");
                break;

            // Checks.
            case "checkAngle":
                Track(25, 150, 85, 150, 12);
                Track(85, 150, 165, 60, 12);
                Marker(85, 150);
                Label(100, 30, "angles other than 0°, 45°, 90°");
                break;
            case "checkFont":
                Label(100, 85, "Abc", size: 46, brush: Copper);
                Label(100, 160, "texts on copper: vector font only");
                break;
            case "checkRestrict":
                Hatched(new RectangleGeometry(new Rect(70, 40, 60, 110)), Warn);
                Track(20, 95, 180, 95, 12);
                Label(100, 175, "copper in a restrict area");
                break;
            // Silkscreen over a solder mask opening: an outline (place), a name or a value printed across an SMD.
            case "checkStop" or "checkNames" or "checkValues":
                _g.DrawRectangle(Mask, MaskEdge, new Rect(32, 62, 52, 66));
                Smd(40, 70, 76, 120);
                _g.DrawRectangle(Mask, MaskEdge, new Rect(116, 62, 52, 66));
                Smd(124, 70, 160, 120);
                if (rule == "checkStop")
                {
                    _g.DrawRectangle(null, new Pen(Grey, 4), new Rect(66, 52, 68, 86));
                    Marker(66, 95);
                    Marker(134, 95);
                }
                else
                {
                    Label(64, 50, rule == "checkNames" ? "R12" : "4k7", size: 30, brush: Grey);
                    Marker(56, 72);
                }
                Label(100, 165, rule switch
                {
                    "checkStop" => "silkscreen on a mask opening",
                    "checkNames" => "a part name on a mask opening",
                    _ => "a part value on a mask opening",
                });
                break;
            case "checkWireStubs":
                Smd(25, 80, 60, 110);
                Track(60, 95, 140, 95, 10);
                Track(140, 95, 140, 60, 10);
                Marker(140, 60);
                Label(100, 160, "track ending nowhere");
                break;
            case "checkPolygonWidth":
                Hatched(Poly((40, 45), (160, 45), (160, 145), (40, 145)), Copper);
                _g.DrawGeometry(null, new Pen(Copper, 10), Poly((40, 45), (160, 45), (160, 145), (40, 145)));
                Label(100, 175, "polygon outline width");
                break;
            case "dpMaxLengthDifference":
                Track(25, 80, 175, 80, 10);
                Track(25, 110, 135, 110, 10);
                DimH(135, 175, 150, 110);
                Label(100, 40, "pair lengths may differ by");
                break;
            case "dpGapFactor":
                Track(25, 82, 175, 82, 14);
                Track(25, 112, 175, 112, 14);
                DimV(155, 89, 105, 182);
                Label(100, 40, "gap = track width × factor");
                break;

            case "layerSetup" or "mtCopper" or "mtIsolate" or "stack":
                StackPicture();
                break;
        }
    }

    // --- pieces ---

    private void Track(double x1, double y1, double x2, double y2, double width) =>
        _g.DrawLine(new Pen(Copper, width, lineCap: PenLineCap.Round), new Point(x1, y1), new Point(x2, y2));

    private void Smd(double x1, double y1, double x2, double y2) => _g.DrawRectangle(Copper, null, new Rect(x1, y1, x2 - x1, y2 - y1));

    private void Pad(double x, double y, double r, double drill, PadShape shape)
    {
        switch (shape)
        {
            case PadShape.Square:
                _g.DrawRectangle(PadBrush, null, new Rect(x - r, y - r, 2 * r, 2 * r));
                break;
            case PadShape.Octagon:
                _g.DrawGeometry(PadBrush, null, Octagon(x, y, r));
                break;
            default:
                _g.DrawEllipse(PadBrush, null, new Point(x, y), r, r);
                break;
        }
        Hole(x, y, drill);
    }

    private void Via(double x, double y, double r, double drill)
    {
        _g.DrawEllipse(PadBrush, null, new Point(x, y), r, r);
        Hole(x, y, drill);
    }

    private void Hole(double x, double y, double r) => _g.DrawEllipse(Paper, HoleRim, new Point(x, y), r, r);

    private static string ShapeName(PadShape shape) => shape switch { PadShape.Square => "square", PadShape.Round => "round", _ => "octagon" };

    private static Geometry Octagon(double x, double y, double r)
    {
        var k = r / Math.Cos(Math.PI / 8);
        return Poly(Enumerable.Range(0, 8).Select(i => (x + k * Math.Cos(Math.PI / 8 + i * Math.PI / 4), y + k * Math.Sin(Math.PI / 8 + i * Math.PI / 4))).ToArray());
    }

    private static Geometry Poly(params (double X, double Y)[] points)
    {
        var geometry = new StreamGeometry();
        using var c = geometry.Open();
        c.BeginFigure(new Point(points[0].X, points[0].Y), true);
        foreach (var (x, y) in points.Skip(1))
            c.LineTo(new Point(x, y));
        c.EndFigure(true);
        return geometry;
    }

    private void Hatched(Geometry area, IBrush brush)
    {
        using (_g.PushGeometryClip(area))
        {
            var pen = new Pen(brush, 1.6);
            for (var d = -200.0; d < 400; d += 7)
                _g.DrawLine(pen, new Point(d, 0), new Point(d - 200, 200));
        }
        _g.DrawGeometry(null, new Pen(brush, 1.2), area);
    }

    private void Marker(double x, double y) => _g.DrawEllipse(null, new Pen(Warn, 2), new Point(x, y), 9, 9);

    private void Pointer(double x1, double y1, double x2, double y2)
    {
        _g.DrawLine(Thin, new Point(x1, y1), new Point(x2, y2));
        Head(new Point(x2, y2), new Vector(x2 - x1, y2 - y1));
    }

    // An arrow head at a point, pointing along a direction.
    private void Head(Point tip, Vector direction)
    {
        var length = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
        if (length < 1e-9)
            return;
        var (ux, uy) = (direction.X / length, direction.Y / length);
        var back = new Point(tip.X - ux * 7, tip.Y - uy * 7);
        _g.DrawGeometry(Ink, null, Poly((tip.X, tip.Y), (back.X - uy * 3, back.Y + ux * 3), (back.X + uy * 3, back.Y - ux * 3)));
    }

    // A horizontal dimension between x1 and x2 at height y, with extension lines up (or down) to `from`.
    private void DimH(double x1, double x2, double y, double from)
    {
        var dir = from < y ? 1 : -1;
        _g.DrawLine(Thin, new Point(x1, from), new Point(x1, y + 6 * dir));
        _g.DrawLine(Thin, new Point(x2, from), new Point(x2, y + 6 * dir));
        if (x2 - x1 >= 26)
        {
            _g.DrawLine(Thin, new Point(x1, y), new Point(x2, y));
            Head(new Point(x1, y), new Vector(-1, 0));
            Head(new Point(x2, y), new Vector(1, 0));
        }
        else
        {
            _g.DrawLine(Thin, new Point(x1 - 20, y), new Point(x2 + 20, y));
            Head(new Point(x1, y), new Vector(1, 0));
            Head(new Point(x2, y), new Vector(-1, 0));
        }
    }

    // A vertical dimension between y1 and y2 at x, with extension lines across from `from`.
    private void DimV(double x, double y1, double y2, double from)
    {
        _g.DrawLine(Thin, new Point(from, y1), new Point(x - 6, y1));
        _g.DrawLine(Thin, new Point(from, y2), new Point(x - 6, y2));
        if (y2 - y1 >= 26)
        {
            _g.DrawLine(Thin, new Point(x, y1), new Point(x, y2));
            Head(new Point(x, y1), new Vector(0, -1));
            Head(new Point(x, y2), new Vector(0, 1));
        }
        else
        {
            _g.DrawLine(Thin, new Point(x, y1 - 20), new Point(x, y2 + 20));
            Head(new Point(x, y1), new Vector(0, 1));
            Head(new Point(x, y2), new Vector(0, -1));
        }
    }

    private void Label(double x, double y, string text, double size = 12, IBrush? brush = null, double right = 0)
    {
        if (text.Length == 0)
            return;
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, brush ?? Ink);
        var left = right > 0 ? Math.Min(x - formatted.Width / 2, right - formatted.Width) : x - formatted.Width / 2;
        _g.DrawText(formatted, new Point(Math.Max(2, left), y - formatted.Height / 2));
    }

    // --- cross-sections ---

    // Four copper layers seen from the side: copper at 47, 75, 115 and 143; cores and prepregs between.
    private static readonly double[] Coppers = [44, 72, 112, 140];
    private const double CopperThickness = 6;

    private void Section(int layers)
    {
        _g.DrawRectangle(Prepreg, null, new Rect(15, Coppers[0] + CopperThickness, 170, Coppers[1] - Coppers[0] - CopperThickness));
        _g.DrawRectangle(Laminate, null, new Rect(15, Coppers[1] + CopperThickness, 170, Coppers[2] - Coppers[1] - CopperThickness));
        _g.DrawRectangle(Prepreg, null, new Rect(15, Coppers[2] + CopperThickness, 170, Coppers[3] - Coppers[2] - CopperThickness));
        // Copper on each layer away from the hole.
        foreach (var y in Coppers.Take(layers))
        {
            _g.DrawRectangle(Copper, null, new Rect(15, y, 30, CopperThickness));
            _g.DrawRectangle(Copper, null, new Rect(155, y, 30, CopperThickness));
        }
    }

    // A plated hole through all layers at x 100: drill radius, outer ring and inner ring widths.
    private void Through(double drill, double outer, double inner)
    {
        foreach (var (y, i) in Coppers.Select((y, i) => (y, i)))
        {
            var ring = i is 0 or 3 ? outer : inner;
            _g.DrawRectangle(Copper, null, new Rect(100 - drill - ring, y, 2 * (drill + ring), CopperThickness));
        }
        _g.DrawRectangle(Paper, null, new Rect(100 - drill, Coppers[0] - 1, 2 * drill, Coppers[3] + CopperThickness - Coppers[0] + 2));
        _g.DrawRectangle(Plating, null, new Rect(100 - drill, Coppers[0], 3, Coppers[3] + CopperThickness - Coppers[0]));
        _g.DrawRectangle(Plating, null, new Rect(100 + drill - 3, Coppers[0], 3, Coppers[3] + CopperThickness - Coppers[0]));
    }

    // A blind via from the top through `depth` insulations: drill width, with rings on the layers it joins.
    private void BlindVia(double x, double width, int depth)
    {
        var bottom = Coppers[depth] + CopperThickness;
        foreach (var y in Coppers.Take(depth + 1))
            _g.DrawRectangle(Copper, null, new Rect(x - width / 2 - 12, y, width + 24, CopperThickness));
        _g.DrawRectangle(Paper, null, new Rect(x - width / 2, Coppers[0] - 1, width, Coppers[depth] - Coppers[0] + 1));
        _g.DrawRectangle(Plating, null, new Rect(x - width / 2, Coppers[0], 2.5, Coppers[depth] - Coppers[0]));
        _g.DrawRectangle(Plating, null, new Rect(x + width / 2 - 2.5, Coppers[0], 2.5, Coppers[depth] - Coppers[0]));
        _g.DrawRectangle(Plating, null, new Rect(x - width / 2, Coppers[depth], width, 2.5));
        _ = bottom;
    }

    // The ring on the top (or bottom) layer, from the hole's wall to the copper's edge.
    private void RingDim(double drill, double ring, bool top)
    {
        if (top)
            DimH(100 + drill, 100 + drill + ring, 20, Coppers[0]);
        else
            DimH(100 + drill, 100 + drill + ring, 176, Coppers[3] + CopperThickness);
    }

    // The board's layer stack as the setup gives it, with the total thickness.
    private void StackPicture()
    {
        if (_rules is null)
            return;
        var stack = _rules.Stack();
        if (stack.Count == 0)
        {
            Label(100, 100, "no layer setup");
            return;
        }
        double Height(DesignRules.StackSlice s) => s.Kind switch
        {
            DesignRules.StackKind.Copper => 6, DesignRules.StackKind.Core => 30, _ => 16,
        };
        var total = stack.Sum(Height);
        var scale = Math.Min(1, 150 / total);
        var y = 100 - total * scale / 2;
        foreach (var slice in stack)
        {
            var h = Height(slice) * scale;
            var brush = slice.Kind switch
            {
                DesignRules.StackKind.Copper => Copper, DesignRules.StackKind.Core => Laminate, _ => Prepreg,
            };
            _g.DrawRectangle(brush, null, new Rect(40, y, 140, Math.Max(h, 2)));
            if (slice.Kind == DesignRules.StackKind.Copper)
                Label(25, y + h / 2, slice.Layer.ToString(CultureInfo.InvariantCulture), size: 11);
            else if (h >= 12)
                Label(110, y + h / 2, slice.Kind == DesignRules.StackKind.Core ? "core" : "prepreg", size: 10, brush: Grey);
            y += h;
        }
        Label(100, 188, _rules.TotalThickness.ToString("0.####", CultureInfo.InvariantCulture) + " mm");
    }
}
