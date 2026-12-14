using System.Globalization;
using System.Text.RegularExpressions;
using FalconEDA.Core;

namespace FalconEDA.Commands;

/// <summary>
/// The board's command line: a command alone starts its tool (MOVE, ROUTE, WIRE...); with names and coordinates
/// it acts at once (MOVE R1 (10 20), NAME R1 R5, VALUE R1 10k, RIPUP GND, CHANGE WIDTH 0.3, GRID 0.635...).
/// Commands for the window (RATSNEST, DRC, CAM, WRITE, WINDOW FIT) are passed on.
/// </summary>
public sealed partial class BoardEditor
{
    /// <summary>A command for the window: RATSNEST, DRC, CAM, WRITE, FIT, ZOOMIN, ZOOMOUT.</summary>
    public event Action<string>? WindowCommand;

    private static readonly Regex Coordinate = new(@"\(\s*(-?[\d.,]+)\s+(-?[\d.,]+)\s*\)");

    /// <summary>
    /// ASSIGN: with no key the window to edit the keys; with a key and a command in quotes that key runs it
    /// (an empty command clears the key). The window keeps the list.
    /// </summary>
    public event Action<string?, string?>? AssignRequested;

    private static readonly Regex AssignLine = new(@"^\s*ASSIGN(?:\s+(\S+)\s+'([^']*)')?\s*;?\s*$", RegexOptions.IgnoreCase);

    /// <summary>Runs one command line (several separated by ';'); returns what it did, for the status line.</summary>
    public string Execute(string line)
    {
        // ASSIGN first: the assigned command may hold ';' of its own.
        if (line.TrimStart().StartsWith("ASSIGN", StringComparison.OrdinalIgnoreCase))
        {
            var match = AssignLine.Match(line);
            if (!match.Success)
                throw new CommandException("ASSIGN: use ASSIGN, or ASSIGN key 'command' (e.g. ASSIGN F7 'MOVE').");
            if (!match.Groups[1].Success)
            {
                AssignRequested?.Invoke(null, null);
                return "ASSIGN: the key assignments.";
            }
            var key = CommandExecutor.KeyName(match.Groups[1].Value);
            var assigned = match.Groups[2].Value.Trim().TrimEnd(';').Trim();
            AssignRequested?.Invoke(key, assigned);
            return assigned.Length == 0 ? $"{key} cleared" : $"{key}: {assigned}";
        }
        var said = "";
        var ended = line.TrimEnd().EndsWith(';');
        foreach (var command in line.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            said = ExecuteOne(command, ended);
        return said;
    }

    private string ExecuteOne(string command, bool ended)
    {
        var points = Coordinate.Matches(command).Select(m => new Point(Num(m.Groups[1].Value), Num(m.Groups[2].Value))).ToList();
        var words = Coordinate.Replace(command, " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return "";
        var verb = words[0].ToUpperInvariant();
        var args = words.Skip(1).ToList();
        Element Part(string name) => Board.Elements.GetValueOrDefault(name)
            ?? Board.Elements.Values.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new CommandException($"There is no part {name}.");

        switch (verb)
        {
            case "MOVE" when args.Count >= 1 && points.Count >= 1:
            {
                var e = Part(args[0]);
                Edit(() => Board.Move(e, points[0] - e.Position));
                return $"{e.Name} at ({Mm(points[0].X)} {Mm(points[0].Y)}).";
            }
            case "ROTATE" when args.Count >= 1:
            {
                var e = Part(args[^1]);
                var turns = args.Count >= 2 && int.TryParse(args[0].TrimStart('R', 'r'), out var angle) ? angle / 90 : 1;
                Edit(() =>
                {
                    for (var i = 0; i < ((turns % 4) + 4) % 4; i++)
                        Board.Rotate(e);
                });
                return $"{e.Name} turned to {e.Rotation}.";
            }
            case "MIRROR" when args.Count >= 1:
            {
                var e = Part(args[0]);
                Edit(() => Board.Flip(e));
                return $"{e.Name} on the {(e.IsBottom ? "bottom" : "top")}.";
            }
            case "NAME" when args.Count >= 2:
                Rename(Part(args[0]), args[1]);
                return "";
            case "VALUE" when args.Count >= 2:
                SetValue(Part(args[0]), string.Join(' ', args.Skip(1)));
                return "";
            case "SMASH" when args.Count >= 1:
            {
                var e = Part(args[0]);
                Edit(() => Board.Smash(e, !e.Smashed));
                return $"{e.Name} {(e.Smashed ? "smashed" : "unsmashed")}.";
            }
            case "SHOW" when args.Count >= 1:
                return ShowNamed(args[0]);
            case "INFO" when args.Count >= 1:
                Info(Part(args[0]).Position);
                return "";
            case "RIPUP" when args.Count >= 1:
            {
                var signal = Board.Signals.FirstOrDefault(s => s.Name.Equals(args[0], StringComparison.OrdinalIgnoreCase))
                    ?? throw new CommandException($"There is no signal {args[0]}.");
                Edit(() => Board.RipupSignal(signal));
                return $"{signal.Name} ripped up.";
            }
            case "RIPUP" when ended:
                RipupAll();
                return "All tracks and vias ripped up (UNDO brings them back).";
            case "CHANGE" when args.Count >= 2:
                return Change(args[0].ToUpperInvariant(), args[1]);
            case "GRID" when args.Count >= 1:
            {
                var unit = args.Count >= 2 ? args[1].ToLowerInvariant() switch { "mil" => 0.0254, "inch" => 25.4, "mic" => 0.001, _ => 1.0 } : 1.0;
                var size = Num(args[0]) * unit;
                if (size <= 0)
                    throw new CommandException("GRID wants a size, e.g. GRID 0.635 or GRID 25 mil.");
                Grid = size;
                return $"Grid {Mm(size)} mm.";
            }
            case "LAYER" when args.Count >= 1:
                Layer = int.TryParse(args[0], out var layer) ? layer
                    : Board.Layers.FirstOrDefault(l => l.Name.Equals(args[0], StringComparison.OrdinalIgnoreCase))?.Number ?? Layer;
                Refresh();
                return $"Layer {Layer}.";
            case "HOLE" when args.Count >= 1 && points.Count >= 1:
            {
                var drill = Num(args[0]);
                Edit(() => Board.Holes.Add(new Hole { Position = points[0], Drill = drill }));
                return $"Hole of {Mm(drill)} mm.";
            }
            case "VIA" when points.Count >= 1:
                if (PlaceVia(points[0]) is not { } via)
                    return "";
                Edit(via);
                return "Via placed.";
            case "UNDO":
                Undo();
                return "";
            case "REDO":
                Redo();
                return "";
            case "RATSNEST" or "DRC" or "CAM" or "WRITE" or "SAVE":
                WindowCommand?.Invoke(verb == "SAVE" ? "WRITE" : verb);
                return "";
            case "WINDOW":
                var how = args.FirstOrDefault()?.ToUpperInvariant();
                WindowCommand?.Invoke(how is null or "FIT" ? "FIT" : Num(how) > 1 ? "ZOOMIN" : "ZOOMOUT");
                return "";
        }

        // A command alone: its tool.
        Action? start = verb switch
        {
            "MOVE" => StartMove, "ROTATE" => StartRotate, "MIRROR" => StartMirror, "DELETE" => StartDelete, "SPLIT" => StartSplit,
            "RIPUP" => StartRipup, "ROUTE" => StartRoute, "VIA" => StartVia, "NAME" => StartName, "VALUE" => StartValue,
            "SMASH" => StartSmash, "INFO" => StartInfo, "SHOW" => StartShow, "WIRE" => StartWire, "POLYGON" => StartPolygon,
            "RECT" => StartRect, "CIRCLE" => StartCircle, "TEXT" => StartText, "HOLE" => StartHole, "GROUP" => StartGroup,
            _ => null,
        };
        if (start is null)
            throw new CommandException($"Unknown command {words[0]}.");
        start();
        return Tool?.Prompt ?? "";
    }

    private string Change(string what, string value)
    {
        switch (what)
        {
            case "WIDTH":
                Width = Num(value);
                StartChangeWidth();
                return Tool!.Prompt;
            case "LAYER":
                Layer = int.TryParse(value, out var l) ? l : Layer;
                StartChangeLayer();
                return Tool!.Prompt;
            case "DRILL":
                Drill = Num(value);
                StartChangeDrill();
                return Tool!.Prompt;
            default:
                throw new CommandException($"CHANGE {what} is not known on the board (WIDTH, LAYER or DRILL).");
        }
    }

    // SHOW by name: a signal (all its copper) or a part.
    private string ShowNamed(string name)
    {
        if (Board.Signals.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } signal)
        {
            var items = CopperGeometry.Items(Board).Where(i => i.Signal == signal).ToList();
            HighlightRequested?.Invoke(items.SelectMany(i => i.Shape).Select(p => (IReadOnlyList<Point>)p.Select(CopperGeometry.P).ToList()).ToList(),
                items.FirstOrDefault()?.Layer ?? 1);
            return $"{signal.Name}: {signal.Contacts.Count} pads, {signal.Wires.Count} tracks, {signal.Vias.Count} vias.";
        }
        if (Board.Elements.Values.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } element)
        {
            Show(element.Position);
            return "";
        }
        throw new CommandException($"There is no signal or part {name}.");
    }

    private static double Num(string text) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v
            : throw new CommandException($"{text} is not a number.");
}
