namespace FalconEDA.Core;

/// <summary>Where a net is on a sheet: the sheet (0-based), a point of it (a label if it has one) and the frame cell there (3B).</summary>
public sealed record NetPlace(int Sheet, Point At, string? Cell)
{
    /// <summary>As an xref shows it: 2.3B, or 2 without a frame.</summary>
    public string Reference => Cell is null ? $"{Sheet + 1}" : $"{Sheet + 1}.{Cell}";
}

public sealed partial class Schematic
{
    /// <summary>Every sheet a net is on, with a point of it there (its first label, else its first wire) and the frame cell.</summary>
    public IReadOnlyList<NetPlace> NetPlaces(string net)
    {
        var places = new List<NetPlace>();
        for (var s = 0; s < Sheets.Count; s++)
        {
            var nets = Sheets[s].Nets.Where(n => n.Name == net).ToList();
            if (nets.Count == 0)
                continue;
            var at = nets.SelectMany(n => n.Labels).Select(l => (Point?)l.Position).FirstOrDefault()
                ?? nets.SelectMany(n => n.Wires).Select(w => (Point?)w.From).FirstOrDefault();
            if (at is { } point)
                places.Add(new NetPlace(s, point, FrameCell(s, point)));
        }
        return places;
    }

    /// <summary>
    /// The frame cell a point is in (column number, then row letter from the top: 3B), from the drawing frame on the
    /// sheet, whether drawn on the sheet or part of a frame symbol; null without a frame there.
    /// </summary>
    public string? FrameCell(int sheetIndex, Point p)
    {
        var sheet = Sheets[sheetIndex];
        var frames = sheet.Plain.Frames.Select(f => (Frame: f, Transform: Transform.Identity))
            .Concat(sheet.Instances.SelectMany(i => Resolve(i)?.Symbol.Graphics.Frames.Select(f => (Frame: f, Transform: i.Transform)) ?? []));
        foreach (var (frame, transform) in frames)
        {
            var a = transform.Apply(frame.Min);
            var b = transform.Apply(frame.Max);
            var (min, max) = (new Point(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)), new Point(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)));
            if (p.X < min.X || p.X > max.X || p.Y < min.Y || p.Y > max.Y)
                continue;
            // As the frame is drawn: its cells are inside a border of 2% (2 to 5 mm).
            var border = Math.Clamp(Math.Min(max.X - min.X, max.Y - min.Y) * 0.02, 2, 5);
            var (left, right, bottom, top) = (min.X + border, max.X - border, min.Y + border, max.Y - border);
            var column = frame.Columns > 0 ? Math.Clamp((int)((p.X - left) / (right - left) * frame.Columns), 0, frame.Columns - 1) + 1 : 0;
            var row = frame.Rows > 0 ? Math.Clamp((int)((top - p.Y) / (top - bottom) * frame.Rows), 0, frame.Rows - 1) : -1;
            // As Eagle's %C%R: the column number, then the row letter (3B).
            return $"{(column > 0 ? column.ToString(System.Globalization.CultureInfo.InvariantCulture) : "")}{(row >= 0 ? ((char)('A' + row)).ToString() : "")}";
        }
        return null;
    }
}
