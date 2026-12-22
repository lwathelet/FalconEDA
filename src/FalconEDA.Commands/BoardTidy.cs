using System.Globalization;
using FalconEDA.Core;

namespace FalconEDA.Commands;

/// <summary>MITER and OPTIMIZE on tracks already laid (and on lines drawn on the board).</summary>
public sealed partial class BoardEditor
{
    public void StartMiter() => Use(new BoardClickTool(this, MiterPrompt, MiterAt));

    public void StartOptimize() => Use(new BoardClickTool(this,
        "OPTIMIZE: click a track; its signal's tracks that lie in one line are joined (OPTIMIZE; for all).", OptimizeAt));

    private string MiterPrompt => CornerRadius switch
    {
        > 0 => $"MITER: click a corner (or a track, for both its ends) to round it, radius {Mm(CornerRadius)} mm (the Radius box; negative cuts straight, 0 takes a miter out).",
        < 0 => $"MITER: click a corner (or a track, for both its ends) to cut it straight, {Mm(-CornerRadius)} mm (the Radius box; positive rounds, 0 takes a miter out).",
        _ => "MITER: radius 0, click a miter to take it out (set a radius in the Radius box to cut corners).",
    };

    // The wires a click is about, and what may not be joined: a signal's (pads and vias stay corners) or the drawing's.
    private (List<Wire> Wires, Func<Point, int, bool>? Occupied, Wire Wire)? WireListAt(Point p)
    {
        if (Board.TrackAt(p, Radius) is var (signal, wire))
            return (signal.Wires, Occupied(signal), wire);
        if (Board.DrawingAt(p, Radius) is Wire line && Board.Plain.Wires.Contains(line))
            return (Board.Plain.Wires, null, line);
        return null;
    }

    private Action? MiterAt(Point p)
    {
        if (WireListAt(p) is not var (wires, occupied, wire))
            return NothingNow("No track there.");
        var radius = CornerRadius;
        if (Math.Abs(radius) < 1e-9)
        {
            // Radius 0: the miter clicked comes out.
            return () =>
            {
                if (!Miter.Uncut(wires, wire, occupied))
                    Say("That is not a miter between two tracks.");
            };
        }
        // Near an end: that corner; elsewhere: both ends of the track.
        var near = new[] { wire.From, wire.To }.MinBy(e => e.DistanceTo(p));
        var corners = near.DistanceTo(p) <= Math.Max(Radius * 2, wire.Width) ? [near] : new[] { wire.From, wire.To };
        if (!corners.Any(c => Miter.Corner(wires, c) is not null))
            return NothingNow("No corner there: two tracks have to meet there and nothing else.");
        return () =>
        {
            var done = corners.Count(c => Miter.Cut(wires, c, radius, occupied) is not null);
            Say(done == 0 ? "No corner there could be cut." : $"{done} corner{(done == 1 ? "" : "s")} cut.");
        };
    }

    private Action? OptimizeAt(Point p)
    {
        if (WireListAt(p) is not var (wires, occupied, _))
            return NothingNow("No track there.");
        return () =>
        {
            var joined = Optimize(wires, occupied);
            Say(joined == 0 ? "Nothing to join there." : $"{joined} piece{(joined == 1 ? "" : "s")} joined.");
        };
    }

    // Joins every pair of pieces that run on in one line (nothing else at their meeting point), again until none is left.
    private static int Optimize(List<Wire> wires, Func<Point, int, bool>? occupied)
    {
        var total = 0;
        while (true)
        {
            var points = wires.SelectMany(w => new[] { w.From, w.To }).ToList();
            var removed = WireJoin.Join(wires, points, occupied).Count;
            if (removed == 0)
                return total;
            total += removed;
        }
    }

    // OPTIMIZE [names] / OPTIMIZE; : the signals named, or all (and the board's drawn lines).
    private string OptimizeNamed(IReadOnlyList<string> names)
    {
        var signals = names.Count == 0 ? Board.Signals.ToList() : NamedSignals(names);
        var joined = 0;
        Edit(() =>
        {
            foreach (var signal in signals)
                joined += Optimize(signal.Wires, Occupied(signal));
            if (names.Count == 0)
                joined += Optimize(Board.Plain.Wires, null);
        });
        return joined == 0 ? "Nothing to join." : $"{joined} piece{(joined == 1 ? "" : "s")} joined.";
    }

    // MITER radius names: every corner of those signals.
    private string MiterNamed(IReadOnlyList<string> names)
    {
        var signals = NamedSignals(names);
        var radius = CornerRadius;
        if (Math.Abs(radius) < 1e-9)
            throw new CommandException("MITER wants a radius for the corners of signals (MITER 0.5 GND; negative cuts straight).");
        var cut = 0;
        Edit(() =>
        {
            foreach (var signal in signals)
                cut += Miter.CutAll(signal.Wires, radius, Occupied(signal));
        });
        return $"{cut} corner{(cut == 1 ? "" : "s")} cut.";
    }

    private List<Signal> NamedSignals(IReadOnlyList<string> names)
    {
        var except = names.Count > 0 && names[0] == "!";
        var wanted = except ? names.Skip(1).ToList() : names.ToList();
        bool Matches(Signal s) => wanted.Any(n => System.Text.RegularExpressions.Regex.IsMatch(s.Name,
            "^" + System.Text.RegularExpressions.Regex.Escape(n).Replace("\\*", ".*").Replace("\\?", ".") + "$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        var unknown = except ? [] : wanted.Where(n => !n.Contains('*') && !n.Contains('?') && !Board.Signals.Any(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase))).ToList();
        if (unknown.Count > 0)
            throw new CommandException($"There is no signal {string.Join(", ", unknown)}.");
        return Board.Signals.Where(s => Matches(s) != except).ToList();
    }
}
