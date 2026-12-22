using System.Globalization;
using System.Text.RegularExpressions;
using FalconEDA.Core;

namespace FalconEDA.Commands;

/// <summary>
/// One board command as Eagle writes it: the command word, its words (a '...' text is one word), and its coordinates
/// as clicks. A number is in the grid's unit unless it carries one (0.2mm, 10mil, 0.1in, 50mic). A coordinate may start
/// with '>' (a right click), S, C, A (shift, ctrl, alt), R (from the MARK) or P (polar from the MARK: distance and
/// angle): (R 1 0), (P 2.5 45), (>45mm 0mm).
/// </summary>
public sealed class BoardLine
{
    public sealed record Click(Point At, bool Right, bool Shift, bool Ctrl, bool Alt);

    private readonly Unit _unit;

    private BoardLine(Unit unit) => _unit = unit;

    public string Verb { get; private set; } = "";
    public List<string> Words { get; } = new();
    public List<Click> Points { get; } = new();

    private static readonly Regex Number = new(@"^([-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?)(mm|mil|mic|inch|in)?$", RegexOptions.IgnoreCase);

    /// <summary>A length in mm: in its own unit if written with one, else in the grid's.</summary>
    public bool TryLength(string text, out double mm)
    {
        var m = Number.Match(text.Trim().Replace(',', '.'));
        if (!m.Success)
        {
            mm = 0;
            return false;
        }
        var value = double.Parse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
        var unit = m.Groups[2].Success
            ? m.Groups[2].Value.ToLowerInvariant() switch { "mm" => Unit.Mm, "mil" => Unit.Mil, "mic" => Unit.Mic, _ => Unit.Inch }
            : _unit;
        mm = value * unit.ToMm();
        return true;
    }

    public double Length(string text) => TryLength(text, out var mm) ? mm : throw new CommandException($"{text} is not a length.");

    public static BoardLine Read(string command, BoardEditor editor)
    {
        var line = new BoardLine(editor.GridSettings.Unit);
        var mark = editor.Mark ?? new Point(0, 0);
        var i = 0;
        while (i < command.Length)
        {
            var c = command[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }
            if (c == '(')
            {
                var end = command.IndexOf(')', i + 1);
                if (end < 0)
                    throw new CommandException("A coordinate has no ')'.");
                line.Points.Add(line.ReadPoint(command[(i + 1)..end], mark));
                i = end + 1;
                continue;
            }
            if (c == '\'')
            {
                // A quoted text; '' inside it is one '.
                var text = new System.Text.StringBuilder();
                i++;
                while (i < command.Length)
                {
                    if (command[i] == '\'' && i + 1 < command.Length && command[i + 1] == '\'')
                    {
                        text.Append('\'');
                        i += 2;
                        continue;
                    }
                    if (command[i] == '\'')
                        break;
                    text.Append(command[i++]);
                }
                i++;
                line.Add(text.ToString());
                continue;
            }
            var start = i;
            while (i < command.Length && !char.IsWhiteSpace(command[i]) && command[i] != '(' && command[i] != '\'')
                i++;
            line.Add(command[start..i]);
        }
        return line;
    }

    private void Add(string word)
    {
        if (Verb.Length == 0)
            Verb = word;
        else
            Words.Add(word);
    }

    private Click ReadPoint(string inside, Point mark)
    {
        var m = Regex.Match(inside.Trim(), @"^([>@a-zA-Z]*)\s*(\S+)\s+(\S+)$");
        if (!m.Success)
            throw new CommandException($"({inside}) is not a coordinate.");
        var flags = m.Groups[1].Value.ToUpperInvariant();
        var a = Length(m.Groups[2].Value);
        var b = m.Groups[3].Value;
        Point at;
        if (flags.Contains('P'))
        {
            // Polar: a distance and an angle in degrees, from the MARK.
            var angle = double.Parse(b.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture);
            at = mark + Point.Direction(angle) * a;
        }
        else
        {
            var p = new Point(a, Length(b));
            at = flags.Contains('R') ? mark + p : p;
        }
        return new Click(at, flags.Contains('>'), flags.Contains('S'), flags.Contains('C'), flags.Contains('A'));
    }
}
