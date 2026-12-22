using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace FalconEDA.Core;

/// <summary>One part for the placement machine: where its centre is (mm), its angle and side.</summary>
public sealed record PlacementRow(string Part, string Value, string Package, double X, double Y, double Angle, bool Bottom, bool Smd);

/// <summary>
/// Pick-and-place (centroid) data from a board: every fitted part with copper, with the centre of its pads, or its
/// origin, measured from the drawing origin or the board's lower-left corner. Parts left out of the assembly variant
/// the board is in (not populated) are not listed.
/// </summary>
public static class PickAndPlace
{
    public static readonly string[] Columns = ["Designator", "Value", "Package", "X (mm)", "Y (mm)", "Rotation", "Side", "Type"];

    /// <param name="padCentre">The middle of the pad centres (what most machines want); otherwise the part's origin.</param>
    /// <param name="fromBoardCorner">Measured from the lower-left corner of the board outline instead of 0 0.</param>
    /// <param name="throughHole">List parts with only through-hole pads too.</param>
    public static IReadOnlyList<PlacementRow> Build(Board board, bool padCentre = true, bool fromBoardCorner = false, bool throughHole = true)
    {
        var origin = fromBoardCorner ? Corner(board) : new Point(0, 0);
        var rows = new List<PlacementRow>();
        foreach (var element in board.Elements.Values)
        {
            if (!element.Populate || board.PackageOf(element) is not { } package)
                continue;
            var smd = package.Smds.Count > 0;
            if (!smd && (package.Pads.Count == 0 || !throughHole))
                continue;
            var at = element.Position;
            if (padCentre)
            {
                var transform = element.Transform;
                // The middle of the pad centres' extent: SMDs when there are any, else the through-hole pads.
                var points = package.Smds.Count > 0 ? package.Smds.Select(s => s.Position) : package.Pads.Select(p => p.Position);
                var placed = points.Select(transform.Apply).ToList();
                at = new Point((placed.Min(p => p.X) + placed.Max(p => p.X)) / 2, (placed.Min(p => p.Y) + placed.Max(p => p.Y)) / 2);
            }
            rows.Add(new PlacementRow(element.Name, element.Value, element.Package,
                at.X - origin.X, at.Y - origin.Y, Normal(element.Rotation.Angle), element.IsBottom, smd));
        }
        return rows.OrderBy(r => r.Bottom).ThenBy(r => r.Part, NaturalOrder.Instance).ToList();
    }

    /// <summary>The lower-left corner of the board outline (layer 20); 0 0 when there is none.</summary>
    public static Point Corner(Board board)
    {
        var points = board.Plain.Wires.Where(w => w.Layer == 20).SelectMany(w => new[] { w.From, w.To })
            .Concat(board.Plain.Circles.Where(c => c.Layer == 20).SelectMany(c => new[] { new Point(c.Center.X - c.Radius, c.Center.Y - c.Radius) }))
            .ToList();
        return points.Count == 0 ? new Point(0, 0) : new Point(points.Min(p => p.X), points.Min(p => p.Y));
    }

    private static double Normal(double angle) => ((angle % 360) + 360) % 360;

    /// <summary>The list as CSV (";" between fields, "." in numbers), as the BOM is saved.</summary>
    public static string ToCsv(IEnumerable<PlacementRow> rows, char separator = ';')
    {
        var text = new StringBuilder();
        void Line(IEnumerable<string> fields) => text.Append(string.Join(separator, fields.Select(f => Quote(f, separator)))).Append("\r\n");
        Line(Columns);
        foreach (var row in rows)
            Line(Fields(row));
        return text.ToString();
    }

    /// <summary>One side as the classic mount file (.mnt top, .mnb bottom): name, x, y, angle, value, package, spaces between.</summary>
    public static string ToMount(IEnumerable<PlacementRow> rows, bool bottom)
    {
        var text = new StringBuilder();
        foreach (var row in rows.Where(r => r.Bottom == bottom))
            text.Append(CultureInfo.InvariantCulture, $"{row.Part} {row.X:0.00} {row.Y:0.00} {row.Angle:0} {Word(row.Value)} {Word(row.Package)}\n");
        return text.ToString();
    }

    public static string[] Fields(PlacementRow row) =>
    [
        row.Part, row.Value, row.Package,
        row.X.ToString("0.0000", CultureInfo.InvariantCulture), row.Y.ToString("0.0000", CultureInfo.InvariantCulture),
        row.Angle.ToString("0.##", CultureInfo.InvariantCulture), row.Bottom ? "Bottom" : "Top", row.Smd ? "SMD" : "THT",
    ];

    private static string Word(string text) => text.Length == 0 ? "-" : text.Replace(' ', '_');

    private static string Quote(string field, char separator) =>
        field.IndexOfAny([separator, '"', '\r', '\n']) >= 0 ? "\"" + field.Replace("\"", "\"\"") + "\"" : field;
}
