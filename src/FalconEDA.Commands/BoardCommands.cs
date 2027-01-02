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

    // ASSIGN key 'command', or Eagle's own way, ASSIGN C+M MOVE (the command not quoted).
    private static readonly Regex AssignLine = new(@"^\s*ASSIGN(?:\s+(\S+)\s+(?:'([^']*)'|([^;']*)))?\s*;?\s*$", RegexOptions.IgnoreCase);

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
            var assigned = (match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value).Trim().TrimEnd(';').Trim();
            AssignRequested?.Invoke(key, assigned);
            return assigned.Length == 0 ? $"{key} cleared" : $"{key}: {assigned}";
        }
        // RUN: a ULP, run by the app, with the rest of the line as its arguments (a ';' in them is theirs).
        if (Regex.Match(line, @"^\s*RUN\s+(.*?);?\s*$", RegexOptions.IgnoreCase | RegexOptions.Singleline) is { Success: true } run)
        {
            var words = ScriptFile.Words(run.Groups[1].Value);
            if (words.Count == 0)
                throw new CommandException("RUN wants the name of a ULP, e.g. RUN bom.");
            if (RunUlp is not { } runUlp)
                throw new CommandException("ULPs cannot be run here.");
            return runUlp(words[0], words.Skip(1).ToList(), Execute);
        }
        // GRID alone opens the grid window; GRID; shows or hides the grid, as in Eagle.
        if (line.Trim().Equals("GRID", StringComparison.OrdinalIgnoreCase))
        {
            GridRequested?.Invoke();
            return "";
        }
        var said = "";
        var commands = SplitCommands(line);
        for (var i = 0; i < commands.Count; i++)
        {
            if (commands[i].Text.Length == 0)
                continue;
            // A command followed by ';' is ended (a line or polygon finished, RIPUP; for all).
            said = ExecuteOne(commands[i].Text, commands[i].Ended);
        }
        return said;
    }

    // Commands separated by ';' (one inside '...' is the text's own).
    private static List<(string Text, bool Ended)> SplitCommands(string line)
    {
        var result = new List<(string, bool)>();
        var start = 0;
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '\'')
                quoted = !quoted;
            else if (line[i] == ';' && !quoted)
            {
                result.Add((line[start..i].Trim(), true));
                start = i + 1;
            }
        }
        if (start < line.Length)
            result.Add((line[start..].Trim(), false));
        return result;
    }

    private string ExecuteOne(string command, bool ended)
    {
        var line = BoardLine.Read(command, this);
        if (line.Verb.Length == 0)
            return "";
        var verb = ResolveVerb(line.Verb);
        var args = line.Words;
        var points = line.Points.Select(c => c.At).ToList();
        Element Part(string name) => Board.Elements.GetValueOrDefault(name)
            ?? Board.Elements.Values.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new CommandException($"There is no part {name}.");

        switch (verb)
        {
            case "MOVE" when args.Count >= 1 && points.Count >= 1:
            {
                var e = Unlocked(Part(args[0]));
                Edit(() => Board.Move(e, points[0] - e.Position));
                return $"{e.Name} at ({Shown(points[0].X)} {Shown(points[0].Y)}).";
            }
            case "ROTATE" when args.Count >= 1 || (points.Count >= 1 && args.Count >= 1):
                return RotateNamed(args, line.Points);
            case "MIRROR" when args.Count >= 1:
            {
                var e = Unlocked(Part(args[0]));
                Edit(() => Board.Flip(e));
                return $"{e.Name} on the {(e.IsBottom ? "bottom" : "top")}.";
            }
            case "NAME" when args.Count >= 2:
                Rename(Part(args[0]), args[1]);
                return "";
            case "NAME" when args.Count == 1 && points.Count >= 1:
                Rename(ElementAtOrFail(points[0]), args[0]);
                return "";
            case "VALUE" when args.Count >= 2:
                SetValue(Part(args[0]), string.Join(' ', args.Skip(1)));
                return "";
            case "VALUE" when args.Count == 1 && points.Count >= 1:
                foreach (var p in points)
                    SetValue(ElementAtOrFail(p), args[0]);
                return "";
            case "SMASH" when args.Count >= 1:
            {
                var e = Part(args[0]);
                Edit(() => Board.Smash(e, !e.Smashed));
                return $"{e.Name} {(e.Smashed ? "smashed" : "unsmashed")}.";
            }
            case "LOCK":
                return Lock(args, line.Points);
            case "SHOW" when args.Count >= 1:
                return ShowNamed(args[0]);
            case "INFO" when args.Count >= 1:
                Info(Part(args[0]).Position);
                return "";
            case "RIPUP" when (args.Count >= 1 || ended) && points.Count == 0:
                return RipupNamed(args);
            case "CHANGE" when args.Count >= 1:
                return Change(args[0].ToUpperInvariant(), args.Skip(1).ToList(), line.Points);
            case "SET" when args.Count >= 1:
                return Set(args);
            case "DISPLAY":
                return Display(args);
            case "MARK":
                Mark = points.Count > 0 ? points[^1] : null;
                Refresh();
                return Mark is { } m ? $"Mark at ({Shown(m.X)} {Shown(m.Y)})." : "Mark removed.";
            case "SIGNAL" when args.Count >= 3:
                return SignalNamed(args);
            case "ARC" when points.Count >= 3:
                return Arc(args, points);
            case "GRID" when args.Count == 0:
                GridSettings.Visible = !GridSettings.Visible;
                Refresh();
                return GridSettings.Visible ? "Grid shown." : "Grid hidden.";
            case "GRID" when args.Count >= 1:
                return SetGrid(args);
            case "LAYER" when args.Count >= 1:
                Layer = LayerNumber(args[0]) ?? Layer;
                Refresh();
                return $"Layer {Layer}.";
            case "HOLE" when args.Count >= 1 && points.Count >= 1:
            {
                var drill = line.Length(args[0]);
                Edit(() =>
                {
                    foreach (var p in points)
                        Board.Holes.Add(new Hole { Position = p, Drill = drill });
                });
                return $"Hole of {Mm(drill)} mm.";
            }
            case "SCRIPT" when args.Count >= 1:
            {
                var name = string.Join(' ', args);
                var path = ScriptFile.Find(name, ".scr", DesignFolder, ScriptFolders)
                    ?? throw new CommandException($"There is no script {name}.");
                return ScriptFile.Run(path, "BRD", Execute);
            }
            case "OPEN":
                WindowCommand?.Invoke("OPEN " + string.Join(' ', args));
                return "";
            // AUTO alone opens the autorouter's settings; AUTO * routes every signal, AUTO GND SDA those signals.
            case "AUTO":
                WindowCommand?.Invoke("AUTO " + string.Join(' ', args));
                return "";
            case "UNDO":
                Undo();
                return "";
            case "REDO":
                Redo();
                return "";
            case "RATSNEST" or "DRC" or "CAM" or "WRITE" or "SAVE" or "ERRORS":
                WindowCommand?.Invoke(verb switch { "SAVE" => "WRITE", "ERRORS" => "DRC", _ => verb });
                return "";
            case "WINDOW":
                var how = args.FirstOrDefault()?.ToUpperInvariant();
                WindowCommand?.Invoke(how is null or "FIT" ? "FIT" : double.TryParse(how, NumberStyles.Float, CultureInfo.InvariantCulture, out var zoom) && zoom > 1 ? "ZOOMIN" : "ZOOMOUT");
                return "";
            case "MEANDER":
            {
                // MEANDER [length]: the length to meander to (0 clears it), then the tool.
                if (args.Count > 0)
                    MeanderTarget = Math.Max(0, line.Length(args[0]));
                StartMeander();
                Replay(line.Points, finish: false);
                return Tool?.Prompt ?? "";
            }
            case "MITER":
            {
                // MITER [radius] [names] [clicks]: the radius (shared with ROUTE), then the corners named or clicked.
                var rest = args.ToList();
                if (rest.Count > 0 && line.TryLength(rest[0], out var radius))
                {
                    CornerRadius = radius;
                    rest.RemoveAt(0);
                }
                if (rest.Count > 0)
                    return MiterNamed(rest);
                StartMiter();
                Replay(line.Points, finish: false);
                return Tool?.Prompt ?? "";
            }
            case "OPTIMIZE" when args.Count > 0 || (ended && points.Count == 0):
                return OptimizeNamed(args);
            case "MENU":
                return "MENU: FalconEDA has no command menu; the line is not used.";
        }

        // A command with its tool: the words before the coordinates set its options, the coordinates are clicks.
        Action? start = verb switch
        {
            "MOVE" => StartMove, "ROTATE" => StartRotate, "MIRROR" => StartMirror, "DELETE" => StartDelete, "SPLIT" => StartSplit,
            "RIPUP" => StartRipup, "ROUTE" => StartRoute, "VIA" => StartVia, "NAME" => StartName, "VALUE" => StartValue,
            "SMASH" => StartSmash, "INFO" => StartInfo, "SHOW" => StartShow, "WIRE" or "LINE" => StartWire, "POLYGON" => StartPolygon,
            "RECT" => StartRect, "CIRCLE" => StartCircle, "TEXT" => null, "HOLE" => StartHole, "GROUP" => StartGroup,
            "OPTIMIZE" => StartOptimize, "DIMENSION" => StartDimension,
            _ => throw new CommandException($"{line.Verb} is not a board command FalconEDA knows."),
        };
        ToolOptions(verb, args, line);
        if (verb == "TEXT")
        {
            var text = string.Join(' ', args);
            if (text.Length == 0)
            {
                StartText();
                return Tool?.Prompt ?? "";
            }
            Use(new PlaceTextTool(this, text));
        }
        else
            start!();
        if (line.Points.Count == 0)
            return Tool?.Prompt ?? "";
        Replay(line.Points, finish: ended || line.Points.Count > 0 && verb is "WIRE" or "LINE" or "POLYGON" or "ROUTE");
        return Tool?.Prompt ?? "";
    }

    /// <summary>MEANDER's target length in mm (0: none; a differential pair's partner sets it).</summary>
    public double MeanderTarget { get; set; }

    public void StartMeander() => Use(new MeanderTool(this));

    /// <summary>The MARK: where R and P coordinates are measured from (none: the origin).</summary>
    public Point? Mark { get; set; }

    // Typed values are in the grid's unit, unless a unit is written with them.
    private string Shown(double mm) => (mm / GridSettings.Unit.ToMm()).ToString("0.####", CultureInfo.InvariantCulture);

    private static readonly string[] Verbs =
    [
        "ARC", "ASSIGN", "AUTO", "CAM", "CHANGE", "CIRCLE", "DELETE", "DIMENSION", "DISPLAY", "DRC", "ERRORS", "GRID", "GROUP", "HOLE", "INFO", "LAYER",
        "LINE", "LOCK", "MARK", "MEANDER", "MENU", "MIRROR", "MITER", "MOVE", "NAME", "OPEN", "OPTIMIZE", "POLYGON", "RATSNEST", "RECT", "REDO", "RIPUP", "ROTATE", "ROUTE",
        "RUN", "SAVE", "SCRIPT", "SET", "SHOW", "SIGNAL", "SMASH", "SPLIT", "TEXT", "UNDO", "VALUE", "VIA", "WINDOW", "WIRE", "WRITE",
    ];

    /// <summary>The board commands, for the command line's suggestions.</summary>
    public static IReadOnlyList<string> CommandNames => Verbs;

    // A command may be shortened as far as it stays clear (WIN, DISP, POLY), as in Eagle.
    private static string ResolveVerb(string word)
    {
        var upper = word.ToUpperInvariant();
        if (Verbs.Contains(upper))
            return upper;
        var matches = Verbs.Where(v => v.StartsWith(upper, StringComparison.Ordinal)).ToList();
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new CommandException($"{word} is not a board command FalconEDA knows."),
            _ => throw new CommandException($"{word} could be {string.Join(", ", matches)}."),
        };
    }

    // A locked part stays where it is.
    private static Element Unlocked(Element e) => e.Locked ? throw new CommandException($"{e.Name} is locked (LOCK to unlock it).") : e;

    private Element ElementAtOrFail(Point p) => Board.ElementAt(p) ?? throw new CommandException($"No part at ({Shown(p.X)} {Shown(p.Y)}).");

    // The words before the clicks: a width, a drill, a signal name, a shape...
    private void ToolOptions(string verb, IReadOnlyList<string> args, BoardLine line)
    {
        _pendingPolygonSignal = null;
        foreach (var word in args)
        {
            var isNumber = line.TryLength(word, out var length);
            switch (verb)
            {
                case "WIRE" or "LINE" or "CIRCLE" or "ROUTE" or "ARC" when isNumber:
                    Width = length;
                    break;
                case "POLYGON" when isNumber:
                    Width = length;
                    break;
                case "POLYGON":
                    _pendingPolygonSignal = word;
                    break;
                case "HOLE" when isNumber:
                    Drill = length;
                    break;
                case "DIMENSION" when Enum.TryParse<DimensionType>(word, ignoreCase: true, out var dtype) && !isNumber:
                    DimensionType = dtype;
                    break;
                case "DIMENSION":
                    throw new CommandException($"DIMENSION: {word} is not PARALLEL, HORIZONTAL, VERTICAL, RADIUS, DIAMETER, ANGLE or LEADER.");
                case "VIA" when isNumber:
                    ViaDiameter = length;
                    break;
                case "VIA" when word.ToUpperInvariant() is "ROUND" or "SQUARE" or "OCTAGON":
                    ViaShape = word.ToUpperInvariant() switch { "SQUARE" => PadShape.Square, "OCTAGON" => PadShape.Octagon, _ => PadShape.Round };
                    break;
            }
        }
    }

    private string? _pendingPolygonSignal;

    // The coordinates of a command as clicks in its tool; at the command's end a line or polygon is finished.
    private void Replay(IReadOnlyList<BoardLine.Click> clicks, bool finish)
    {
        var tool = Tool;
        if (tool is null)
            return;
        var radius = Math.Max(Grid / 2, 0.05);
        foreach (var click in clicks)
        {
            if (Tool != tool)
                break;
            tool.Move(click.At);
            if (click.Right)
                tool.RightClick(click.At);
            else
                tool.Click(click.At, radius, 1);
        }
        if (finish && Tool == tool && tool is DrawLineTool or BoardPolygonTool or RouteTool)
            tool.Click(clicks[^1].At, radius, 2);
    }

    // ROTATE R90 R1, ROTATE =MR180 R1 R2, ROTATE SR0 (x y): turns by the angle, or to it with '='; M puts it on the
    // other side, S spins it. Without an angle a quarter.
    private string RotateNamed(IReadOnlyList<string> args, IReadOnlyList<BoardLine.Click> clicks)
    {
        // An angle such as R90 or =MR180 first; R1 alone is the part R1 when there is one.
        var looksLikeAngle = args.Count > 0 && System.Text.RegularExpressions.Regex.IsMatch(args[0], @"^=?[SM]*R-?[\d.]+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var isPart = args.Count == 1 && clicks.Count == 0 && Board.Elements.Keys.Any(k => k.Equals(args[0], StringComparison.OrdinalIgnoreCase));
        var spec = looksLikeAngle && !isPart ? args[0].ToUpperInvariant() : null;
        var names = spec is null ? args : args.Skip(1).ToList();
        var targets = names.Select(n => Board.Elements.Values.FirstOrDefault(e => e.Name.Equals(n, StringComparison.OrdinalIgnoreCase))
                ?? throw new CommandException($"There is no part {n}."))
            .Concat(clicks.Select(c => ElementAtOrFail(c.At))).Select(Unlocked).ToList();
        if (targets.Count == 0)
        {
            StartRotate();
            return Tool!.Prompt;
        }
        Edit(() =>
        {
            foreach (var e in targets)
            {
                if (spec is null)
                {
                    Board.Rotate(e);
                    continue;
                }
                var absolute = spec.StartsWith('=');
                var body = spec.TrimStart('=');
                var mirror = body.Contains('M');
                var spin = body.Contains('S');
                var angle = double.Parse(body[(body.IndexOf('R') + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture);
                if (absolute || angle == 0 && !mirror)
                    Board.SetRotation(e, new Rotation(GeometryMath.NormalizeAngle(angle), mirror, spin));
                else
                {
                    if (mirror)
                        Board.Flip(e);
                    if (angle != 0)
                        Board.Turn(e, angle);
                    if (spin)
                        e.Rotation = e.Rotation with { Spin = !e.Rotation.Spin };
                }
            }
        });
        return targets.Count == 1 ? $"{targets[0].Name} turned to {targets[0].Rotation}." : $"{targets.Count} parts turned.";
    }

    // LOCK R1 R2, LOCK (x y): parts locked against MOVE; a right click ((> x y)) unlocks.
    private string Lock(IReadOnlyList<string> args, IReadOnlyList<BoardLine.Click> clicks)
    {
        var changes = args.Select(n => (Element: Board.Elements.Values.FirstOrDefault(e => e.Name.Equals(n, StringComparison.OrdinalIgnoreCase))
                ?? throw new CommandException($"There is no part {n}."), Locked: true))
            .Concat(clicks.Where(c => Board.ElementAt(c.At) is not null).Select(c => (Element: Board.ElementAt(c.At)!, Locked: !c.Right))).ToList();
        if (changes.Count == 0)
        {
            StartLock();
            return Tool!.Prompt;
        }
        Edit(() =>
        {
            foreach (var (e, locked) in changes)
                e.Locked = locked;
        });
        return string.Join(", ", changes.Select(c => c.Element.Name + (c.Locked ? " locked" : " unlocked"))) + ".";
    }

    // SIGNAL name part pad part pad...: those pads joined in the signal (made if new); each leaves its old signal.
    private string SignalNamed(IReadOnlyList<string> args)
    {
        var name = args[0];
        var pairs = args.Skip(1).Chunk(2).Where(c => c.Length == 2).Select(c => (Element: c[0], Pad: c[1])).ToList();
        foreach (var (element, pad) in pairs)
        {
            if (!Board.Elements.ContainsKey(element))
                throw new CommandException($"There is no part {element}.");
            if (!Board.PadPositions().Any(x => x.Element == element && x.Pad == pad))
                throw new CommandException($"{element} has no pad {pad}.");
        }
        Edit(() =>
        {
            var signal = Board.Signals.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (signal is null)
            {
                signal = new Signal { Name = name };
                Board.Signals.Add(signal);
            }
            foreach (var contact in pairs)
            {
                foreach (var other in Board.Signals.Where(s => s != signal))
                    other.Contacts.Remove(contact);
                if (!signal.Contacts.Contains(contact))
                    signal.Contacts.Add(contact);
            }
        });
        return $"{name}: {pairs.Count} pads.";
    }

    // ARC [CW|CCW] [FLAT|ROUND] [width] (start) (other end of the diameter) (end direction), as Eagle draws it.
    private string Arc(IReadOnlyList<string> args, IReadOnlyList<Point> points)
    {
        var clockwise = args.Any(a => a.Equals("CW", StringComparison.OrdinalIgnoreCase));
        var flat = args.Any(a => a.Equals("FLAT", StringComparison.OrdinalIgnoreCase));
        var line = BoardLine.Read("", this);
        foreach (var a in args)
        {
            if (line.TryLength(a, out var width))
                Width = width;
        }
        var (a1, a2, a3) = (points[0], points[1], points[2]);
        var centre = new Point((a1.X + a2.X) / 2, (a1.Y + a2.Y) / 2);
        var radius = a1.DistanceTo(centre);
        if (radius < 1e-9)
            throw new CommandException("ARC: the first two points must differ.");
        double Angle(Point p) => Math.Atan2(p.Y - centre.Y, p.X - centre.X) * 180 / Math.PI;
        var start = Angle(a1);
        var end = a3.DistanceTo(centre) < 1e-9 ? Angle(a2) : Angle(a3);
        var sweep = clockwise ? -GeometryMath.NormalizeAngle(start - end) : GeometryMath.NormalizeAngle(end - start);
        if (Math.Abs(sweep) < 1e-9)
            sweep = clockwise ? -360 : 360;
        if (Math.Abs(sweep) >= 360)
            sweep = Math.Sign(sweep) * 359.9;
        var to = centre + Point.Direction(start + sweep) * radius;
        var wire = new Wire { From = a1, To = to, Curve = sweep, Width = Width, Layer = Layer, Cap = flat ? "flat" : "round" };
        Edit(() => Board.Plain.Wires.Add(wire));
        return $"Arc of {Math.Abs(sweep):0.#}° on layer {Layer}.";
    }

    private int? LayerNumber(string word) => int.TryParse(word, out var n) ? n
        : Board.Layers.FirstOrDefault(l => l.Name.Equals(word, StringComparison.OrdinalIgnoreCase))?.Number;

    // DISPLAY [NONE|ALL|LAST] layers, -layer hides it; a name or number. DISPLAY = 'name' ... defines a preset (not kept).
    private string Display(IReadOnlyList<string> args)
    {
        if (args.Count > 0 && args[0] == "=")
            return "DISPLAY presets are not kept by FalconEDA; the layers shown are set with DISPLAY layers.";
        var before = Board.Layers.Where(l => l.Visible).Select(l => l.Number).ToList();
        foreach (var word in args)
        {
            switch (word.ToUpperInvariant())
            {
                case "NONE":
                    Board.Layers.ForEach(l => l.Visible = false);
                    continue;
                case "ALL":
                    Board.Layers.ForEach(l => l.Visible = true);
                    continue;
                case "LAST":
                    if (_lastDisplay is { } last)
                        Board.Layers.ForEach(l => l.Visible = last.Contains(l.Number));
                    continue;
                case "?" or "??":
                    continue;
            }
            var hide = word.StartsWith('-');
            var number = LayerNumber(hide ? word[1..] : word) ?? throw new CommandException($"There is no layer {word}.");
            if (Board.Layers.FirstOrDefault(l => l.Number == number) is { } layer)
                layer.Visible = !hide;
        }
        _lastDisplay = before;
        Refresh();
        return $"Shown: {string.Join(" ", Board.Layers.Where(l => l.Visible).Select(l => l.Number))}.";
    }

    private List<int>? _lastDisplay;

    // SET: the settings FalconEDA has; others are let through (Eagle's look and behaviour settings it has no use for).
    private string Set(IReadOnlyList<string> args)
    {
        var what = args[0].ToUpperInvariant();
        var rest = args.Skip(1).ToList();
        switch (what)
        {
            case "WIRE_BEND" when rest.Count >= 1 && int.TryParse(rest[0], out var bend):
                Bend = bend switch { >= 0 and <= 5 => (WireBend)bend, _ => WireBend.Direct };
                return $"Bend {bend}.";
            case "OPTIMIZING" when rest.Count >= 1:
                Options.Optimize = rest[0].Equals("ON", StringComparison.OrdinalIgnoreCase);
                return $"Optimizing {(Options.Optimize ? "on" : "off")}.";
            case "SNAP_LENGTH" when rest.Count >= 1:
                Options.SnapLength = BoardLine.Read("", this).Length(rest[0]);
                return $"Snap length {Mm(Options.SnapLength)} mm.";
            case "COLOR_LAYER" when rest.Count >= 2 && LayerNumber(rest[0]) is { } colorLayer && int.TryParse(rest[1], out var color):
                if (Board.Layers.FirstOrDefault(l => l.Number == colorLayer) is { } coloured)
                    coloured.Color = color;
                Refresh();
                return $"Layer {colorLayer} colour {color}.";
            case "FILL_LAYER" when rest.Count >= 2 && LayerNumber(rest[0]) is { } fillLayer:
            {
                string[] fills = ["EMPTY", "SOLID", "LINE", "LTSLASH", "SLASH", "BKSLASH", "LTBKSLASH", "HATCH", "XHATCH", "INTERLEAVE", "WIDEDOT", "CLOSEDOT", "STIPPLE1", "STIPPLE2", "STIPPLE3", "STIPPLE4"];
                var fill = int.TryParse(rest[1], out var f) ? f : Array.IndexOf(fills, rest[1].ToUpperInvariant());
                if (fill < 0)
                    throw new CommandException($"SET FILL_LAYER: {rest[1]} is not a fill.");
                if (Board.Layers.FirstOrDefault(l => l.Number == fillLayer) is { } filled)
                    filled.Fill = fill;
                Refresh();
                return $"Layer {fillLayer} fill {rest[1]}.";
            }
            default:
                return $"SET {what}: not a setting FalconEDA uses; the line is let through.";
        }
    }

    // GRID: a size and unit, ON/OFF, LINES/DOTS, FINEST, DEFAULT, LAST, MULTIPLE n, ALT size.
    private string SetGrid(IReadOnlyList<string> args)
    {
        var before = GridSettings.Clone();
        double? typed = null;
        Unit? typedUnit = null;
        for (var i = 0; i < args.Count; i++)
        {
            var word = args[i].ToUpperInvariant();
            switch (word)
            {
                case "ON": GridSettings.Visible = true; continue;
                case "OFF": GridSettings.Visible = false; continue;
                case "LINES": GridSettings.Style = GridStyle.Lines; continue;
                case "DOTS": GridSettings.Style = GridStyle.Dots; continue;
                case "FINEST": typed = -1; continue;
                case "DEFAULT":
                    { var visible = GridSettings.Visible; GridSettings.CopyFrom(GridSettings.BoardDefault()); GridSettings.Visible = visible; }
                    continue;
                case "LAST":
                    if (_lastGrid is { } last)
                        GridSettings.CopyFrom(last);
                    continue;
                case "MULTIPLE" when i + 1 < args.Count && int.TryParse(args[i + 1], out var multiple):
                    GridSettings.Multiple = Math.Max(1, multiple);
                    i++;
                    continue;
                case "ALT":
                {
                    // ALT [unit] size: the grid used while Alt is held.
                    while (i + 1 < args.Count)
                    {
                        var next = args[i + 1];
                        if (double.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out var alt) && alt > 0)
                            GridSettings.AltSize = alt;
                        else if (next.Equals("IN", StringComparison.OrdinalIgnoreCase) || Enum.TryParse<Unit>(next, ignoreCase: true, out _))
                            GridSettings.AltUnit = next.Equals("IN", StringComparison.OrdinalIgnoreCase) ? Unit.Inch : Enum.Parse<Unit>(next, ignoreCase: true);
                        else
                            break;
                        i++;
                    }
                    continue;
                }
                case "IN":
                    typedUnit = Unit.Inch;
                    continue;
            }
            if (double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number > 0)
                typed = number;
            else if (Enum.TryParse<Unit>(word, ignoreCase: true, out var unit))
                typedUnit = unit;
            else
                throw new CommandException("GRID wants a size and unit (GRID 25 mil), or ON, OFF, LINES, DOTS, FINEST, DEFAULT, LAST.");
        }
        // A size is in the unit typed with it (or the grid's own); a unit alone keeps the step where it is.
        if (typedUnit is { } newUnit)
        {
            if (typed is null)
                GridSettings.Size = GridSettings.Size * GridSettings.Unit.ToMm() / newUnit.ToMm();
            GridSettings.Unit = newUnit;
        }
        if (typed is { } size)
            GridSettings.Size = size < 0 ? GridSettings.Finest(GridSettings.Unit) : size;
        _lastGrid = before;
        Refresh();
        return $"Grid {GridSettings.Size.ToString("0.#####", CultureInfo.InvariantCulture)} {GridSettings.Unit.Name()}" + (GridSettings.Visible ? "." : " (hidden).");
    }

    private GridSettings? _lastGrid;

    // CHANGE what value [clicks]: on what is at the clicks, or (without) as the value for what is clicked next.
    private static readonly string[] ChangeOptions =
        ["WIDTH", "LAYER", "DRILL", "DIAMETER", "SHAPE", "SIZE", "RATIO", "FONT", "CLASS", "ISOLATE", "RANK", "ORPHANS", "THERMALS", "ALIGN", "POUR", "SPACING",
         "DLINE", "DUNIT"];

    private string Change(string what, IReadOnlyList<string> values, IReadOnlyList<BoardLine.Click> clicks)
    {
        // Shortened as far as it stays clear (CHANGE DIA 0.6).
        if (!ChangeOptions.Contains(what) && ChangeOptions.Where(o => o.StartsWith(what, StringComparison.Ordinal)).ToList() is [var only])
            what = only;
        if (values.Count == 0)
            throw new CommandException($"CHANGE {what} wants a value.");
        var value = values[0];
        var line = BoardLine.Read("", this);
        double Length() => line.Length(value);
        bool On() => value.ToUpperInvariant() is "ON" or "YES" or "1";
        Func<Point, Action?> at;
        string label;
        switch (what)
        {
            case "WIDTH":
            {
                Width = Length();
                if (clicks.Count == 0)
                {
                    StartChangeWidth();
                    return Tool!.Prompt;
                }
                var width = Width;
                at = p => TrackOrLineAt(p) is { } w ? () => w.Width = width
                    : Board.DrawingAt(p, Radius) is Dimension d ? () => d.Width = width : null;
                label = "width";
                break;
            }
            case "LAYER":
            {
                Layer = LayerNumber(value) ?? throw new CommandException($"There is no layer {value}.");
                if (clicks.Count == 0)
                {
                    StartChangeLayer();
                    return Tool!.Prompt;
                }
                var layer = Layer;
                at = p => TrackOrLineAt(p) is { } w ? () => w.Layer = layer
                    : Board.DrawingAt(p, Radius) is Dimension d ? () => d.Layer = layer : null;
                label = "layer";
                break;
            }
            case "DRILL":
            {
                Drill = Length();
                if (clicks.Count == 0)
                {
                    StartChangeDrill();
                    return Tool!.Prompt;
                }
                var drill = Drill;
                at = p => Board.ViaAt(p, Radius) is var (_, via) ? () => via.Drill = drill
                    : Board.DrawingAt(p, Radius) is Hole hole ? () => hole.Drill = drill : null;
                label = "drill";
                break;
            }
            case "DIAMETER":
            {
                var diameter = value.Equals("AUTO", StringComparison.OrdinalIgnoreCase) ? 0 : Length();
                ViaDiameter = diameter;
                at = p => Board.ViaAt(p, Radius) is var (_, via) ? () => via.Diameter = diameter : null;
                label = "via diameter";
                break;
            }
            case "SHAPE":
            {
                var shape = value.ToUpperInvariant() switch
                {
                    "SQUARE" => PadShape.Square, "OCTAGON" => PadShape.Octagon, "ROUND" => PadShape.Round,
                    _ => throw new CommandException($"CHANGE SHAPE: {value} is not ROUND, SQUARE or OCTAGON."),
                };
                ViaShape = shape;
                at = p => Board.ViaAt(p, Radius) is var (_, via) ? () => via.Shape = shape : null;
                label = "via shape";
                break;
            }
            case "SIZE":
            {
                var size = Length();
                TextSize = size;
                at = p => TextAt(p, t => t.Size = size, a => a.Size = size)
                    ?? (Board.DrawingAt(p, Radius) is Dimension d ? () => d.TextSize = size : null);
                label = "text size";
                break;
            }
            case "RATIO":
            {
                var ratio = int.TryParse(value.TrimEnd('%'), out var r) ? Math.Clamp(r, 0, 31) : throw new CommandException($"CHANGE RATIO: {value} is not a number.");
                at = p => TextAt(p, t => t.Ratio = ratio, a => a.Ratio = ratio)
                    ?? (Board.DrawingAt(p, Radius) is Dimension d ? () => d.TextRatio = ratio : null);
                label = "text ratio";
                break;
            }
            case "FONT":
            {
                var font = value.ToLowerInvariant() switch
                {
                    "vector" or "proportional" or "fixed" => value.ToLowerInvariant(),
                    _ => throw new CommandException($"CHANGE FONT: {value} is not VECTOR, PROPORTIONAL or FIXED."),
                };
                at = p => TextAt(p, t => t.Font = font, a => a.Font = font);
                label = "font";
                break;
            }
            case "CLASS":
            {
                var netClass = Board.NetClasses.FirstOrDefault(c => c.Number.ToString(CultureInfo.InvariantCulture) == value || c.Name.Equals(value, StringComparison.OrdinalIgnoreCase))
                    ?? throw new CommandException($"There is no net class {value}.");
                at = p => SignalAt(p) is { } signal ? () => signal.Class = netClass.Number : null;
                label = "net class";
                break;
            }
            case "ISOLATE":
            {
                var isolate = Length();
                at = p => PolygonAt(p) is { } polygon ? () => polygon.Isolate = isolate : null;
                label = "polygon isolate";
                break;
            }
            case "RANK":
            {
                var rank = int.TryParse(value, out var r) ? Math.Clamp(r, 1, 6) : throw new CommandException($"CHANGE RANK: {value} is not a number.");
                at = p => PolygonAt(p) is { } polygon ? () => polygon.Rank = rank : null;
                label = "polygon rank";
                break;
            }
            case "ORPHANS":
            {
                var on = On();
                at = p => PolygonAt(p) is { } polygon ? () => polygon.Orphans = on : null;
                label = "polygon orphans";
                break;
            }
            case "THERMALS":
            {
                var on = On();
                at = p => PolygonAt(p) is { } polygon ? () => polygon.Thermals = on : null;
                label = "polygon thermals";
                break;
            }
            case "ALIGN":
            {
                // CHANGE ALIGN BOTTOM LEFT, CENTER, TOP RIGHT...: how texts sit on their origin.
                var words = values.Select(v => v.ToUpperInvariant()).ToList();
                var h = words.Contains("LEFT") ? HAlign.Left : words.Contains("RIGHT") ? HAlign.Right : HAlign.Center;
                var v = words.Contains("BOTTOM") ? VAlign.Bottom : words.Contains("TOP") ? VAlign.Top : VAlign.Center;
                if (words.Any(w => w is not ("LEFT" or "RIGHT" or "BOTTOM" or "TOP" or "CENTER")))
                    throw new CommandException("CHANGE ALIGN wants BOTTOM, CENTER or TOP and LEFT, CENTER or RIGHT.");
                var align = new Align(h, v);
                value = string.Join(" ", values);
                at = p => Board.DrawingAt(p, Radius) is Text t ? () => t.Align = align : null;
                label = "text alignment";
                break;
            }
            case "POUR" or "SPACING":
                return $"CHANGE {what}: FalconEDA pours polygons solid; the line is let through.";
            case "DLINE":
            {
                // CHANGE DLINE width [extension width [extension length [gap]]].
                var lengths = values.Select(v => line.Length(v)).ToList();
                var style = DimensionStyle;
                style.Width = lengths[0];
                if (lengths.Count > 1) style.ExtWidth = lengths[1];
                if (lengths.Count > 2) style.ExtLength = lengths[2];
                if (lengths.Count > 3) style.ExtOffset = lengths[3];
                var (w, ew, el, eo) = (style.Width, style.ExtWidth, style.ExtLength, style.ExtOffset);
                at = p => Board.DrawingAt(p, Radius) is Dimension d ? () => (d.Width, d.ExtWidth, d.ExtLength, d.ExtOffset) = (w, ew, el, eo) : null;
                label = "dimension lines";
                value = string.Join(" ", values);
                break;
            }
            case "DUNIT":
            {
                // CHANGE DUNIT unit [ON|OFF [precision]]: the unit shown, whether it is written, and the decimals.
                var style = DimensionStyle;
                var unit = values[0].ToLowerInvariant() switch
                {
                    "mm" or "mil" or "mic" => values[0].ToLowerInvariant(),
                    "inch" or "in" => "inch",
                    _ => throw new CommandException($"CHANGE DUNIT: {values[0]} is not MM, MIL, INCH or MIC."),
                };
                style.Unit = unit;
                if (values.Count > 1) style.ShowUnit = values[1].ToUpperInvariant() is "ON" or "YES" or "1";
                if (values.Count > 2) style.Precision = int.TryParse(values[2], out var n) ? Math.Clamp(n, 0, 6) : style.Precision;
                var (u, show, precision) = (style.Unit, style.ShowUnit, style.Precision);
                at = p => Board.DrawingAt(p, Radius) is Dimension d ? () => (d.Unit, d.ShowUnit, d.Precision) = (u, show, precision) : null;
                label = "dimension unit";
                value = string.Join(" ", values);
                break;
            }
            default:
                throw new CommandException($"CHANGE {what} is not known on the board (WIDTH, LAYER, DRILL, DIAMETER, SHAPE, SIZE, RATIO, FONT, CLASS, ISOLATE, RANK, ORPHANS, THERMALS).");
        }
        if (clicks.Count == 0)
        {
            Use(new BoardClickTool(this, $"CHANGE {what} {value}: click what to change.", p => at(p) ?? NothingNow($"Nothing for the {label} there.")));
            return Tool!.Prompt;
        }
        var changes = clicks.Select(c => at(c.At)).Where(a => a is not null).ToList();
        if (changes.Count == 0)
            return $"Nothing for the {label} there.";
        Edit(() =>
        {
            foreach (var change in changes)
                change!();
        });
        return $"{changes.Count} changed ({label} {value}).";
    }

    private Wire? TrackOrLineAt(Point p) =>
        Board.TrackAt(p, Radius) is var (_, wire) ? wire : Board.DrawingAt(p, Radius) as Wire;

    private Polygon? PolygonAt(Point p) => Board.DrawingAt(p, Radius) as Polygon;

    // A text at p: one drawn on the board, or a part's smashed name or value.
    private Action? TextAt(Point p, Action<Text> text, Action<PlacedAttribute> attribute)
    {
        if (Board.AttributeAt(p, Radius) is var (_, placed))
            return () => attribute(placed);
        if (Board.DrawingAt(p, Radius) is Text t)
            return () => text(t);
        return null;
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
