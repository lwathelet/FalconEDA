using System;
using System.Collections.Generic;
using Clipper2Lib;
using FalconEDA.Core;
using SkiaSharp;

namespace FalconEDA.App.Services;

/// <summary>
/// Letters of board texts as filled outlines for the Gerber files, from the same fonts and placed the same way as
/// on screen: font size 1.15 × the text size, capitals about 0.74 of it high, Eagle's alignment, turned and mirrored.
/// </summary>
public sealed class SkiaTextOutliner : ITextOutliner
{
    // Skia works in points; the outline is made at this many units per mm and scaled back.
    private const float Scale = 100;
    private readonly Dictionary<(string, int), SKTypeface> _faces = new();

    private SKTypeface Face(string font, int ratio)
    {
        if (_faces.TryGetValue((font, ratio), out var face))
            return face;
        face = font switch
        {
            "fixed" => SKTypeface.FromFamilyName("Consolas"),
            "vector" => SKTypeface.FromFamilyName("Arial", ratio switch
            {
                <= 5 => SKFontStyleWeight.Light,
                <= 10 => SKFontStyleWeight.Normal,
                <= 14 => SKFontStyleWeight.SemiBold,
                _ => SKFontStyleWeight.Bold,
            }, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright),
            _ => SKTypeface.FromFamilyName("Arial"),
        } ?? SKTypeface.Default;
        _faces[(font, ratio)] = face;
        return face;
    }

    public PathsD Outline(Text text)
    {
        var size = text.Size;
        using var font = new SKFont(Face(text.Font, text.Ratio), (float)(size * 1.15 * Scale));
        var lines = Overbar.Parse(text.Value).Text.Split('\n');
        var lineStep = size * 1.15 * 1.2;
        var capHeight = size * 0.74;
        var result = new PathsD();
        var transform = new Transform(text.Position, text.Rotation);
        for (var i = 0; i < lines.Length; i++)
        {
            using var path = font.GetTextPath(lines[i], new SKPoint(0, 0));
            if (path.IsEmpty)
                continue;
            var width = font.MeasureText(lines[i]) / Scale;
            var dx = text.Align.H switch
            {
                HAlign.Center => -width / 2,
                HAlign.Right => -width,
                _ => 0,
            };
            // Baseline of this line, upwards from the anchor: bottom puts the last line on it, top hangs the
            // capitals of the first line from it, centre puts the block's middle on it.
            var block = (lines.Length - 1) * lineStep;
            var baseline = text.Align.V switch
            {
                VAlign.Top => -capHeight,
                VAlign.Center => block / 2 - capHeight / 2,
                _ => block,
            } - i * lineStep;
            foreach (var contour in Flatten(path))
            {
                var outline = new PathD(contour.Count);
                foreach (var p in contour)
                    outline.Add(CopperGeometry.P(transform.Apply(new Point(dx + p.X / Scale, baseline - p.Y / Scale))));
                result.Add(outline);
            }
        }
        return result.Count == 0 ? result : Clipper.Union(result, FillRule.NonZero);
    }

    // The contours of a path as points, curves cut into short straight pieces.
    private static List<List<SKPoint>> Flatten(SKPath path)
    {
        var contours = new List<List<SKPoint>>();
        List<SKPoint>? current = null;
        using var iterator = path.CreateIterator(true);
        var points = new SKPoint[4];
        SKPathVerb verb;
        while ((verb = iterator.Next(points)) != SKPathVerb.Done)
        {
            switch (verb)
            {
                case SKPathVerb.Move:
                    current = new List<SKPoint> { points[0] };
                    contours.Add(current);
                    break;
                case SKPathVerb.Line:
                    current?.Add(points[1]);
                    break;
                case SKPathVerb.Quad:
                    for (var t = 1; t <= 6; t++)
                        current?.Add(Quad(points[0], points[1], points[2], t / 6f));
                    break;
                case SKPathVerb.Conic:
                    var w = iterator.ConicWeight();
                    for (var t = 1; t <= 8; t++)
                        current?.Add(Conic(points[0], points[1], points[2], w, t / 8f));
                    break;
                case SKPathVerb.Cubic:
                    for (var t = 1; t <= 8; t++)
                        current?.Add(Cubic(points[0], points[1], points[2], points[3], t / 8f));
                    break;
                case SKPathVerb.Close:
                    current = null;
                    break;
            }
        }
        contours.RemoveAll(c => c.Count < 3);
        return contours;
    }

    private static SKPoint Quad(SKPoint a, SKPoint b, SKPoint c, float t)
    {
        var u = 1 - t;
        return new SKPoint(u * u * a.X + 2 * u * t * b.X + t * t * c.X, u * u * a.Y + 2 * u * t * b.Y + t * t * c.Y);
    }

    private static SKPoint Conic(SKPoint a, SKPoint b, SKPoint c, float w, float t)
    {
        var u = 1 - t;
        var d = u * u + 2 * w * u * t + t * t;
        return new SKPoint((u * u * a.X + 2 * w * u * t * b.X + t * t * c.X) / d, (u * u * a.Y + 2 * w * u * t * b.Y + t * t * c.Y) / d);
    }

    private static SKPoint Cubic(SKPoint a, SKPoint b, SKPoint c, SKPoint d, float t)
    {
        var u = 1 - t;
        return new SKPoint(u * u * u * a.X + 3 * u * u * t * b.X + 3 * u * t * t * c.X + t * t * t * d.X,
            u * u * u * a.Y + 3 * u * u * t * b.Y + 3 * u * t * t * c.Y + t * t * t * d.Y);
    }
}
