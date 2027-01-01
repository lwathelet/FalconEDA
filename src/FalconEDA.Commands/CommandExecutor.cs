using System.Globalization;
using FalconEDA.Core;

namespace FalconEDA.Commands;

public sealed class CommandException(string message) : Exception(message);

/// <summary>Runs parsed commands against an <see cref="Editor"/>.</summary>
public static partial class CommandExecutor
{
    private static readonly Dictionary<string, Func<Editor, Command, string>> Handlers = new()
    {
        ["ADD"] = Add,
        ["ARC"] = ArcCommand,
        ["ASSIGN"] = AssignCommand,
        ["ATTRIBUTE"] = AttributeCommand,
        ["BOM"] = BomCommand,
        ["CHANGE"] = ChangeCommand,
        ["CLASS"] = ClassCommand,
        ["CIRCLE"] = CircleCommand,
        ["DIMENSION"] = DimensionCommand,
        ["COPY"] = Copy,
        ["CUT"] = Cut,
        ["DELETE"] = Delete,
        ["DESCRIPTION"] = DescriptionCommand,
        ["DISPLAY"] = Display,
        ["ERC"] = ErcCommand,
        ["EDIT"] = Edit,
        ["OPEN"] = Open,
        ["GRID"] = Grid,
        ["GROUP"] = Group,
        ["INFO"] = InfoCommand,
        ["INVOKE"] = InvokeCommand,
        ["JUNCTION"] = JunctionCommand,
        ["LAYER"] = LayerCommand,
        ["LABEL"] = LabelCommand,
        ["MARK"] = MarkCommand,
        ["MIRROR"] = Mirror,
        ["MOVE"] = Move,
        ["NAME"] = Name,
        ["PINSWAP"] = (editor, _) => StartTool(editor, new PinSwapTool(editor)),
        ["NET"] = Net,
        ["PAD"] = PadCommand,
        ["SCRIPT"] = Script,
        ["RUN"] = RunCommand,
        ["VARIANT"] = VariantCommand,
        ["HOLE"] = HoleCommand,
        ["SMD"] = SmdCommand,
        ["PAINT"] = PaintCommand,
        ["PATTERN"] = PatternCommand,
        ["PIN"] = PinCommand,
        ["PASTE"] = Paste,
        ["POLYGON"] = PolygonCommand,
        ["RECT"] = RectCommand,
        ["PRINT"] = (editor, _) => { editor.RequestPrint(); return ""; },
        ["REDO"] = Redo,
        ["REMOVE"] = Remove,
        ["RENUMBER"] = RenumberCommand,
        ["REPLACE"] = Replace,
        ["REPOSITION"] = RepositionCommand,
        ["ROTATE"] = Rotate,
        ["SET"] = Set,
        ["SHOW"] = Show,
        ["SMASH"] = Smash,
        ["SPLIT"] = SplitCommand,
        ["TEXT"] = TextCommand,
        ["UNDO"] = Undo,
        ["UPDATE"] = UpdateCommand,
        ["VALUE"] = Value,
        ["WINDOW"] = Window,
        ["WIRE"] = Wire,
        ["WRITE"] = Write,
    };

    /// <summary>Runs one command and returns the message for the status bar.</summary>
    public static string Execute(Editor editor, Command command)
    {
        var name = Resolve(command.Name);

        // What SHOW pointed out stays until the next command.
        if (name != "SHOW")
            editor.ClearHighlight();
        var before = editor.Tool;
        var result = Handlers[name](editor, Absolute(editor, command));
        // A command that started a tool: its button shows pressed until the tool ends.
        if (editor.Tool is null)
            editor.ToolCommand = null;
        else if (!ReferenceEquals(editor.Tool, before))
        {
            editor.ToolCommand = name;
            editor.NotifyChanged();
        }
        return result;
    }

    /// <summary>The full command for a typed word (DEL: DELETE), or null when it is none or could be several.</summary>
    public static string? FullName(string word)
    {
        var upper = word.ToUpperInvariant();
        if (Handlers.ContainsKey(upper))
            return upper;
        return Handlers.Keys.Where(k => k.StartsWith(upper, StringComparison.Ordinal)).ToList() is [var only] ? only : null;
    }

    // SCRIPT name: the commands of a script file, the ones for schematics (SCH:) or for every editor.
    // OPEN rcl, OPEN C:\lbr\my.lbr, or OPEN alone to choose the file: a library in the library editor.
    private static string Open(Editor editor, Command command)
    {
        var name = string.Join(" ", command.Arguments.Select(a => a switch
        {
            WordArgument w => w.Value,
            TextArgument t => t.Value,
            _ => "",
        }).Where(s => s.Length > 0));
        editor.RequestOpenLibrary(name.Length == 0 ? null : name);
        return "";
    }

    private static string Script(Editor editor, Command command)
    {
        var name = command.Arguments switch
        {
            [WordArgument w, ..] => w.Value,
            [TextArgument t, ..] => t.Value,
            _ => throw new CommandException("SCRIPT wants a file name, e.g. SCRIPT mysettings.scr."),
        };
        var path = ScriptFile.Find(name, ".scr", editor.FilePath is { } file ? Path.GetDirectoryName(file) : null, editor.ScriptFolders)
            ?? throw new CommandException($"There is no script {name}.");
        return ScriptFile.Run(path, "SCH", line =>
        {
            var said = "";
            foreach (var each in CommandParser.Parse(line))
                said = Execute(editor, each);
            return said;
        });
    }

    // RUN name arguments: a ULP, run by the app.
    private static string RunCommand(Editor editor, Command command)
    {
        var words = command.Arguments.Select(a => a switch
        {
            WordArgument w => w.Value,
            TextArgument t => t.Value,
            NumberArgument n => n.Value.ToString(CultureInfo.InvariantCulture),
            CoordinateArgument c => $"({c.Value.X.ToString(CultureInfo.InvariantCulture)} {c.Value.Y.ToString(CultureInfo.InvariantCulture)})",
            _ => "",
        }).ToList();
        if (words.Count == 0)
            throw new CommandException("RUN wants the name of a ULP, e.g. RUN bom.");
        if (editor.RunUlp is not { } run)
            throw new CommandException("ULPs cannot be run here.");
        return run(words[0], words.Skip(1).ToList(), line =>
        {
            var said = "";
            foreach (var each in CommandParser.Parse(line))
                said = Execute(editor, each);
            return said;
        });
    }

    // Relative (R dx dy) and polar (P distance angle) coordinates become plain ones, from the MARK, in the grid's unit.
    private static Command Absolute(Editor editor, Command command)
    {
        if (command.Arguments.All(a => a is not CoordinateArgument { Mode: not CoordinateMode.Absolute }))
            return command;
        var mark = editor.Mark ?? throw new CommandException("Relative (R) and polar (P) coordinates need a reference point: set one with MARK first.");
        var unit = editor.Grid.Unit.ToMm();
        var origin = new Point(mark.X / unit, mark.Y / unit);
        return command with
        {
            Arguments = command.Arguments.Select(a => a switch
            {
                CoordinateArgument { Mode: CoordinateMode.Relative } c => new CoordinateArgument(origin + c.Value),
                CoordinateArgument { Mode: CoordinateMode.Polar } c => new CoordinateArgument(origin + Point.Direction(c.Value.Y) * c.Value.X),
                _ => a,
            }).ToList(),
        };
    }

    /// <summary>The sheet commands, for the command line's suggestions.</summary>
    public static IReadOnlyList<string> CommandNames => Handlers.Keys.Order().ToList();

    // Like Eagle, a command can be shortened to any unique prefix: DEL for DELETE.
    private static string Resolve(string name)
    {
        if (Handlers.ContainsKey(name))
            return name;

        var matches = Handlers.Keys.Where(k => k.StartsWith(name, StringComparison.Ordinal)).ToList();
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new CommandException($"Unknown command: {name}"),
            _ => throw new CommandException($"Ambiguous command {name}: {string.Join(", ", matches)}"),
        };
    }

    private static string Grid(Editor editor, Command command)
    {
        var grid = editor.Grid;
        if (command.Arguments.Count == 0)
            grid.Visible = !grid.Visible;

        foreach (var argument in command.Arguments)
        {
            switch (argument)
            {
                case NumberArgument { Value: > 0 } n:
                    grid.Size = n.Value;
                    break;
                case WordArgument w when w.Value.Equals("ON", StringComparison.OrdinalIgnoreCase):
                    grid.Visible = true;
                    break;
                case WordArgument w when w.Value.Equals("OFF", StringComparison.OrdinalIgnoreCase):
                    grid.Visible = false;
                    break;
                case WordArgument w when Enum.TryParse<Unit>(w.Value, ignoreCase: true, out var unit):
                    // Keep the physical grid size; a number after the unit overrides it.
                    grid.Size = grid.SizeMm / unit.ToMm();
                    grid.Unit = unit;
                    break;
                default:
                    throw Unexpected("GRID", argument);
            }
        }

        editor.NotifyChanged();
        return $"Grid {grid.Size.ToString("0.####", CultureInfo.InvariantCulture)} {grid.Unit.Name()}" + (grid.Visible ? "" : " (hidden)");
    }

    private static string Net(Editor editor, Command command)
    {
        string? name = null;
        var points = new List<Point>();
        foreach (var argument in command.Arguments)
        {
            switch (argument)
            {
                case TextArgument t: name = t.Value; break;
                case WordArgument w: name = w.Value; break;
                case CoordinateArgument c: points.Add(ToMm(editor, c.Value)); break;
                default: throw Unexpected("NET", argument);
            }
        }

        // Coordinates typed on the command line are joined straight, as given.
        void CommitPoints(IReadOnlyList<Point> p)
        {
            editor.Checkpoint();
            var dots = AutoJunctions(editor, p[0], p[^1]);
            SetJunctions(editor.Sheet.AddNet(p, name: name), dots);
        }
        void Commit(IReadOnlyList<Wire> wires)
        {
            editor.Checkpoint();
            var dots = AutoJunctions(editor, wires[0].From, wires[^1].To);
            SetJunctions(editor.Sheet.AddNet(wires, name, editor.NetClass), dots);
        }
        var tool = new PolylineTool(editor, "NET", Sheet.NetLayer, Sheet.DefaultNetWidth, Commit, endOnNet: true);
        return Polyline(editor, points, CommitPoints, tool);
    }

    // Auto junction: where a new net ends on a point that has two or more net wires or pins already (a wire
    // passing through counts as two), a dot is set.
    private static List<Point> AutoJunctions(Editor editor, params Point[] ends)
    {
        if (!editor.Options.AutoJunction)
            return [];
        int Count(Point p) => editor.Sheet.Nets.SelectMany(n => n.Wires).Sum(w =>
            GeometryMath.SamePoint(w.From, p) || GeometryMath.SamePoint(w.To, p) ? 1 : w.DistanceTo(p) < GeometryMath.Epsilon ? 2 : 0)
            + editor.Sheet.PinsAt(p).Count();
        return ends.Where(p => Count(p) >= 2).ToList();
    }

    private static void SetJunctions(Net net, List<Point> dots)
    {
        foreach (var dot in dots.Where(d => !net.Junctions.Any(j => GeometryMath.SamePoint(j, d))))
            net.Junctions.Add(dot);
    }

    private static string Wire(Editor editor, Command command)
    {
        var width = Sheet.DefaultNetWidth;
        var points = new List<Point>();
        foreach (var argument in command.Arguments)
        {
            switch (argument)
            {
                case NumberArgument { Value: > 0 } n: width = n.Value * editor.Grid.Unit.ToMm(); break;
                case CoordinateArgument c: points.Add(ToMm(editor, c.Value)); break;
                default: throw Unexpected("WIRE", argument);
            }
        }

        // A plain line on the layer chosen, Nets and Busses included (it is drawn there, not connected).
        var layer = editor.ActiveLayer;
        void CommitPoints(IReadOnlyList<Point> p)
        {
            editor.Checkpoint();
            editor.Sheet.AddWire(p, width, layer);
        }
        void Commit(IReadOnlyList<Wire> wires)
        {
            editor.Checkpoint();
            editor.Sheet.AddWire(wires);
        }
        var tool = new PolylineTool(editor, $"WIRE on layer {layer}", layer, width, Commit, endOnNet: false);
        return Polyline(editor, points, CommitPoints, tool);
    }

    private static string Delete(Editor editor, Command command)
    {
        if (command.Arguments.Count == 0)
        {
            var tool = new DeleteTool(editor);
            editor.SetTool(tool);
            return tool.Prompt;
        }

        var deleted = 0;
        foreach (var argument in command.Arguments)
        {
            if (argument is not CoordinateArgument c)
                throw Unexpected("DELETE", argument);
            if (editor.Sheet.FindNearest(ToMm(editor, c.Value), editor.Grid.SizeMm / 2) is not { } wire)
                continue;
            editor.Checkpoint();
            editor.Sheet.Delete(wire);
            deleted++;
        }

        editor.NotifyChanged();
        return $"Deleted {deleted} object(s)";
    }

    // EDIT .s2 switches to sheet 2, as in Eagle; .s+ and .s- go to the next and previous sheet,
    // and the number after the last sheet adds a new one.
    private static string Edit(Editor editor, Command command)
    {
        var count = editor.Schematic.Sheets.Count;
        var number = command.Arguments is [WordArgument { Value: var target }] && target.StartsWith(".s", StringComparison.OrdinalIgnoreCase)
            ? target[2..] switch
            {
                "+" => Math.Min(editor.SheetIndex + 2, count),
                "-" => Math.Max(editor.SheetIndex, 1),
                var n when int.TryParse(n, out var i) => i,
                _ => 0,
            }
            : 0;
        if (number < 1)
            throw new CommandException("EDIT: use EDIT .s2 to go to sheet 2, EDIT .s+ or .s-. Opening files is in the File menu.");

        if (number == count + 1)
            editor.AddSheet();
        else
            editor.ShowSheet(number - 1);
        return $"Sheet {number}/{editor.Schematic.Sheets.Count}";
    }

    // REMOVE .s2 removes sheet 2 with everything on it, as in Eagle.
    private static string Remove(Editor editor, Command command)
    {
        if (command.Arguments is not [WordArgument { Value: var target }]
            || !target.StartsWith(".s", StringComparison.OrdinalIgnoreCase)
            || !int.TryParse(target[2..], out var number))
            throw new CommandException("REMOVE: use REMOVE .s2 to remove sheet 2.");

        editor.RemoveSheet(number - 1);
        return $"Removed sheet {number}; {editor.Schematic.Sheets.Count} sheet(s) left";
    }

    // WRITE saves; WRITE name (or WRITE @name) saves under another name, as in Eagle.
    private static string Write(Editor editor, Command command)
    {
        var path = command.Arguments switch
        {
            [] => null,
            [WordArgument w] => w.Value,
            [TextArgument t] => t.Value,
            _ => throw new CommandException("WRITE: use WRITE or WRITE name.sch"),
        };
        editor.RequestSave(path?.TrimStart('@'));
        return "";
    }

    private static string Undo(Editor editor, Command command) => editor.Undo() ? "" : "Nothing to undo";

    private static string Redo(Editor editor, Command command) => editor.Redo() ? "" : "Nothing to redo";

    private static string Window(Editor editor, Command command)
    {
        foreach (var argument in command.Arguments)
        {
            switch (argument)
            {
                case WordArgument w when w.Value.Equals("FIT", StringComparison.OrdinalIgnoreCase):
                    editor.RequestZoom(null);
                    break;
                case NumberArgument { Value: > 0 } n:
                    editor.RequestZoom(n.Value);
                    break;
                default:
                    throw Unexpected("WINDOW", argument);
            }
        }
        return "";
    }

    /// <summary>Adds the polyline now if it is complete, otherwise starts the tool to finish it with the mouse.</summary>
    private static string Polyline(Editor editor, List<Point> points, Action<IReadOnlyList<Point>> commit, PolylineTool tool)
    {
        if (points.Count >= 2)
        {
            commit(points);
            editor.NotifyChanged();
            return "";
        }

        editor.SetTool(tool);
        if (points.Count == 1)
            tool.Click(points[0], 0, 1);
        return tool.Prompt;
    }

    // Coordinates on the command line are in the current grid unit.
    private static Point ToMm(Editor editor, Point p)
    {
        var factor = editor.Grid.Unit.ToMm();
        return new Point(p.X * factor, p.Y * factor);
    }

    private static CommandException Unexpected(string command, Argument argument) => new(
        $"{command}: unexpected argument {argument switch
        {
            WordArgument w => w.Value,
            NumberArgument n => n.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            TextArgument t => $"'{t.Value}'",
            CoordinateArgument c => $"({c.Value.X} {c.Value.Y})",
            _ => argument.ToString(),
        }}");
}
