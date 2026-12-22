namespace FalconEDA.Core;

/// <summary>A meander worked out for a track: the pieces that take its place, and the lengths it gives.</summary>
/// <param name="Pieces">The track's replacement: straight in, the loops, straight out.</param>
/// <param name="Added">How much longer the track gets.</param>
public sealed record MeanderShape(IReadOnlyList<Wire> Pieces, double Added);

/// <summary>
/// MEANDER: loops put into a straight track to make its signal longer, to a target length (that of the longer track of a
/// differential pair, or one typed). The loops stand across the track, a pitch apart; symmetric ones swing to both sides,
/// one-sided ones to the side asked for.
/// </summary>
public static class Meander
{
    /// <summary>A track's length along its middle (an arc's along the arc).</summary>
    public static double Length(Wire w)
    {
        var chord = w.From.DistanceTo(w.To);
        if (Math.Abs(w.Curve) < 1e-9 || chord < 1e-12)
            return chord;
        var angle = Math.Abs(w.Curve) * Math.PI / 180;
        return chord / (2 * Math.Sin(angle / 2)) * angle;
    }

    /// <summary>The length of a signal's run through a track: its tracks up to the pads (what MEANDER balances).</summary>
    public static double RunLength(Board board, Signal signal, Wire through) =>
        board.Run(signal, through).Wires.Where(w => w.Layer is >= 1 and <= 16).Sum(Length);

    /// <summary>The other signal of a differential pair (CLK_P and CLK_N), if the board has it.</summary>
    public static Signal? Partner(Board board, Signal signal)
    {
        var name = signal.Name;
        if (name.Length < 3 || name[^2] != '_')
            return null;
        var other = char.ToUpperInvariant(name[^1]) switch
        {
            'P' => name[..^1] + (char.IsUpper(name[^1]) ? "N" : "n"),
            'N' => name[..^1] + (char.IsUpper(name[^1]) ? "P" : "p"),
            _ => null,
        };
        return other is null ? null : board.Signals.FirstOrDefault(s => s.Name.Equals(other, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The run of <paramref name="signal"/> nearest to <paramref name="near"/>, its length (0 if it has no tracks).</summary>
    public static double NearestRunLength(Board board, Signal signal, Point near)
    {
        var wire = signal.Wires.Where(w => w.Layer is >= 1 and <= 16).MinBy(w => w.DistanceTo(near));
        return wire is null ? 0 : RunLength(board, signal, wire);
    }

    /// <summary>
    /// The meander for a straight track picked at <paramref name="pick"/>, shaped by the mouse at <paramref name="mouse"/>:
    /// along the track it sets how wide the meandered part may be (as far each way from the pick), across it how high the
    /// loops may stand. With <paramref name="needed"/> only that much is added (fewer, lower loops); without it the
    /// room is filled. Null when there is no room for a loop.
    /// </summary>
    /// <param name="pitch">From one leg of a loop to the next (track width and gap).</param>
    /// <param name="symmetric">Loops to both sides; else to the mouse's side only.</param>
    public static MeanderShape? Make(Wire wire, Point pick, Point mouse, double pitch, bool symmetric, double? needed)
    {
        if (Math.Abs(wire.Curve) > 1e-9)
            return null;
        var a = wire.From;
        var length = a.DistanceTo(wire.To);
        if (length < 1e-9 || pitch <= 0)
            return null;
        var along = new Point((wire.To.X - a.X) / length, (wire.To.Y - a.Y) / length);
        var across = new Point(-along.Y, along.X);
        double Along(Point p) => (p.X - a.X) * along.X + (p.Y - a.Y) * along.Y;
        double Across(Point p) => (p.X - a.X) * across.X + (p.Y - a.Y) * across.Y;

        var centre = Math.Clamp(Along(pick), 0, length);
        var half = Math.Abs(Along(mouse) - centre);
        var side = Across(mouse);
        var height = Math.Abs(side);
        if (height < wire.Width)
            return null;
        // The ends of the track stay straight for at least a pitch.
        var start = Math.Max(centre - half, pitch);
        var end = Math.Min(centre + half, length - pitch);
        if (end - start < pitch)
            return null;
        var maxLegs = (int)Math.Floor((end - start) / pitch) + 1;
        if (!symmetric && maxLegs % 2 == 1)
            maxLegs--;
        if (maxLegs < 2)
            return null;

        // Symmetric: the first and last legs go out and back (height each), the others cross (twice the height).
        // One-sided: every leg is one height, in pairs.
        double PerHeight(int legs) => symmetric ? 2 * legs - 2 : legs;
        var count = maxLegs;
        var h = height;
        if (needed is { } want)
        {
            if (want <= 1e-9)
                return null;
            if (PerHeight(maxLegs) * height > want)
            {
                count = symmetric ? 2 : 2;
                while (count < maxLegs && PerHeight(count) * height < want)
                    count += symmetric ? 1 : 2;
                h = want / PerHeight(count);
            }
        }
        if (h < wire.Width * 0.5)
            return null;

        // The loops centred on the pick (kept inside the room).
        var span = (count - 1) * pitch;
        var first = Math.Clamp(centre - span / 2, start, end - span);
        var sign = symmetric ? 1.0 : Math.Sign(side);
        Point At(double s, double o) => new(a.X + along.X * s + across.X * o * sign, a.Y + along.Y * s + across.Y * o * sign);

        var points = new List<Point> { a };
        if (symmetric)
        {
            // Out to one side, across to the other at each leg, back to the track at the last.
            var y = h;
            points.Add(At(first, 0));
            points.Add(At(first, y));
            for (var k = 1; k < count; k++)
            {
                var s = first + k * pitch;
                points.Add(At(s, y));
                if (k == count - 1)
                    points.Add(At(s, 0));
                else
                {
                    y = -y;
                    points.Add(At(s, y));
                }
            }
        }
        else
        {
            // Up and along the top, down and along the track, in turn.
            var y = 0.0;
            for (var k = 0; k < count; k++)
            {
                var s = first + k * pitch;
                points.Add(At(s, y));
                y = y == 0 ? h : 0;
                points.Add(At(s, y));
            }
        }
        points.Add(wire.To);
        var pieces = new List<Wire>();
        for (var i = 0; i + 1 < points.Count; i++)
        {
            if (points[i].DistanceTo(points[i + 1]) < 1e-9)
                continue;
            var piece = wire.Clone();
            piece.Source = null;
            piece.From = points[i];
            piece.To = points[i + 1];
            pieces.Add(piece);
        }
        var added = pieces.Sum(Length) - length;
        return new MeanderShape(pieces, added);
    }
}
