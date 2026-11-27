using System.Text.RegularExpressions;

namespace FalconEDA.Core;

public enum PinSide { Left, Right, Top, Bottom }

/// <summary>One pin of a pinout: its number (the pad), name, the side of the drawing it is on, and its direction.</summary>
public sealed record PinoutPin(string Number, string Name, PinSide Side, string Direction);

/// <summary>A word recognised in a picture, with its box in picture pixels (y down); <paramref name="Vertical"/> when written upwards or downwards.</summary>
public sealed record OcrWord(string Text, Rect Box, bool Vertical)
{
    public Point Center => new((Box.Min.X + Box.Max.X) / 2, (Box.Min.Y + Box.Max.Y) / 2);

    /// <summary>The height of the letters: across the reading direction.</summary>
    public double LetterSize => Vertical ? Box.Width : Box.Height;
}

/// <summary>
/// Pinouts from pictures: pairs pin numbers with names from words recognised in a pinout drawing (OCR), reads
/// the answer of an AI asked with <see cref="AiPrompt"/>, and makes a symbol's pins from the list.
/// </summary>
public static partial class Pinout
{
    /// <summary>What to ask an AI, together with the picture, so its answer can be pasted back and read.</summary>
    public const string AiPrompt =
        "Read the pinout drawing in the attached picture and list every pin, one pin per line, in this exact format:\n" +
        "number;name;side;direction\n" +
        "- number: the pin number as printed (1, 2, ... or A1, B2 for grid packages).\n" +
        "- name: the pin name exactly as printed, keeping slashes (for example RB7/ICSPDAT). Write subscripts inline (VSS, VPP). " +
        "If a name or part of it has a bar over it (active low), put ! before the barred part (for example RE3/VPP/!MCLR).\n" +
        "- side: left, right, top or bottom: the side of the drawing the pin is on.\n" +
        "- direction: pwr for supply pins (VDD, VCC, VSS, GND...), in for inputs only, out for outputs only, io otherwise; nc for not connected pins.\n" +
        "Give one line for every pin, also when names repeat (several VSS pins). Reply with the lines only, no title, no explanation, no table.";

    // Supply pins get direction pwr.
    [GeneratedRegex(@"^(A|D|P)?(VDD|VCC|VSS|VEE|GND|VBAT|VDDIO|VCCIO)\d*([_@].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex SupplyName();

    [GeneratedRegex(@"^(NC|N/C|N\.C\.)$", RegexOptions.IgnoreCase)]
    private static partial Regex NotConnected();

    /// <summary>A direction from the name: pwr for supplies, nc for NC, otherwise io.</summary>
    public static string GuessDirection(string name)
    {
        var plain = name.Replace("!", "").Trim();
        if (NotConnected().IsMatch(plain))
            return "nc";
        return plain.Split('/').Any(part => SupplyName().IsMatch(part)) ? "pwr" : "io";
    }

    [GeneratedRegex(@"^\d{1,3}$")]
    private static partial Regex PinNumber();

    /// <summary>
    /// Finds the pins in words recognised in a pinout drawing. Names are taken on the side of the chip body they
    /// stand on (the body is where the pin numbers are), in the order they stand along it; the pins are numbered
    /// counter-clockwise as chips are, starting from the numbers that were read next to names. Words that touch
    /// are joined (OCR may split "VSS"), and the usual OCR slips in pin names are mended (RBI is RB1, CLKlN is CLKIN).
    /// Where the turned readings of the picture overlap, the more plausible one is kept.
    /// </summary>
    public static IReadOnlyList<PinoutPin> FromWords(IReadOnlyList<IReadOnlyList<OcrWord>> lines)
    {
        var words = new List<OcrWord>();
        foreach (var line in lines)
        {
            OcrWord? pending = null;
            foreach (var word in line)
            {
                var text = word.Text.Trim();
                if (text.Length == 0)
                    continue;
                var isNumber = PinNumber().IsMatch(text);
                if (pending is not null && !isNumber && !PinNumber().IsMatch(pending.Text) && Touch(pending, word))
                {
                    pending = new OcrWord(pending.Text + text, Union(pending.Box, word.Box), pending.Vertical);
                    continue;
                }
                if (pending is not null)
                    words.Add(pending);
                pending = word with { Text = text };
            }
            if (pending is not null)
                words.Add(pending);
        }
        // Mended first, so "vss" counts as the VSS it is.
        words = words.Select(w => PinNumber().IsMatch(w.Text) ? w : w with { Text = Mend(w.Text) }).ToList();

        // Of words that overlap, the most plausible reading wins (a turned reading of upright text is garbage).
        var kept = new List<OcrWord>();
        foreach (var word in words.OrderByDescending(Plausibility).ThenByDescending(w => w.Text.Length).ThenByDescending(w => w.Text.Any(char.IsLetter)))
        {
            if (!kept.Any(k => Overlap(k.Box, word.Box)))
                kept.Add(word);
        }

        var numbers = kept.Where(w => PinNumber().IsMatch(w.Text)).ToList();
        var names = kept.Where(w => !PinNumber().IsMatch(w.Text) && w.Text.Length >= 2 && Plausibility(w) > 0 && w.Text.Any(char.IsLetter)).ToList();
        if (numbers.Count < 2 || names.Count == 0)
            return [];

        // The chip body: where the pin numbers are.
        var body = new Rect(
            new Point(numbers.Min(n => n.Center.X), numbers.Min(n => n.Center.Y)),
            new Point(numbers.Max(n => n.Center.X), numbers.Max(n => n.Center.Y)));
        PinSide? SideOf(OcrWord name)
        {
            var c = name.Center;
            if (name.Vertical)
                return c.Y < body.Min.Y ? PinSide.Top : c.Y > body.Max.Y ? PinSide.Bottom : null;
            return c.X < body.Min.X ? PinSide.Left : c.X > body.Max.X ? PinSide.Right : null;
        }

        // Each side in the order its pins are numbered: down the left, along the bottom, up the right, back along the top.
        var sides = new[] { PinSide.Left, PinSide.Bottom, PinSide.Right, PinSide.Top };
        var ordered = new List<(OcrWord Name, PinSide Side)>();
        foreach (var side in sides)
        {
            var onSide = names.Where(n => SideOf(n) == side);
            ordered.AddRange((side switch
            {
                PinSide.Left => onSide.OrderBy(n => n.Center.Y),
                PinSide.Bottom => onSide.OrderBy(n => n.Center.X),
                PinSide.Right => onSide.OrderByDescending(n => n.Center.Y),
                _ => onSide.OrderByDescending(n => n.Center.X),
            }).Select(n => (n, side)));
        }

        // The number read in line with a name, if any.
        int? NumberOf(OcrWord name)
        {
            var size = name.LetterSize;
            return numbers
                .Where(n => (name.Vertical ? Math.Abs(n.Center.X - name.Center.X) : Math.Abs(n.Center.Y - name.Center.Y)) <= 0.7 * Math.Max(size, n.LetterSize))
                .OrderBy(n => n.Center.DistanceTo(name.Center))
                .Select(n => (int?)int.Parse(n.Text, System.Globalization.CultureInfo.InvariantCulture))
                .FirstOrDefault();
        }

        // Numbers run on from where the readings say each side starts; a few misread numbers are outvoted.
        var pins = new List<PinoutPin>();
        var position = 0;
        int? previousOffset = null;
        foreach (var side in sides)
        {
            var onSide = ordered.Where(o => o.Side == side).ToList();
            var offsets = onSide.Select((o, i) => NumberOf(o.Name) is { } n ? n - (position + i) : (int?)null).OfType<int>().ToList();
            var offset = offsets.Count > 0
                ? offsets.GroupBy(o => o).OrderByDescending(g => g.Count()).ThenBy(g => Math.Abs(g.Key - (previousOffset ?? 1))).First().Key
                : previousOffset ?? 1;
            for (var i = 0; i < onSide.Count; i++)
                pins.Add(new PinoutPin((position + i + offset).ToString(System.Globalization.CultureInfo.InvariantCulture), onSide[i].Name.Text, side, GuessDirection(onSide[i].Name.Text)));
            position += onSide.Count;
            previousOffset = offset;
        }
        return pins;
    }

    // How much a reading looks like a pin name or number: capitals, digits and / count, small letters and odd signs do not.
    private static int Plausibility(OcrWord word) =>
        word.Text.Sum(c => char.IsUpper(c) || char.IsDigit(c) || c is '/' or '_' or '+' or '-' ? 1 : char.IsLower(c) ? -3 : -4);

    private static bool Overlap(Rect a, Rect b) =>
        a.Min.X < b.Max.X && b.Min.X < a.Max.X && a.Min.Y < b.Max.Y && b.Min.Y < a.Max.Y;

    [GeneratedRegex(@"^([A-Z]{1,4})([IlO|])$")]
    private static partial Regex LettersThenDigitSlip();

    /// <summary>The usual OCR slips in pin names: vss is VSS, CLKlN is CLKIN, RBI is RB1, RBO is RB0.</summary>
    public static string Mend(string name)
    {
        var text = name.All(c => !char.IsLetter(c) || char.IsLower(c)) ? name.ToUpperInvariant() : name;
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            // A small l among capitals is a capital I.
            if (chars[i] == 'l' && (i == 0 || !char.IsLower(chars[i - 1])) && (i == chars.Length - 1 || !char.IsLower(chars[i + 1])))
                chars[i] = 'I';
        }
        return string.Join("/", new string(chars).Split('/').Select(part =>
        {
            var m = LettersThenDigitSlip().Match(part);
            return m.Success && m.Groups[1].Value.Length >= 2
                ? m.Groups[1].Value + (m.Groups[2].Value == "O" ? "0" : "1")
                : part;
        }));
    }

    private static bool Touch(OcrWord a, OcrWord b)
    {
        if (a.Vertical != b.Vertical)
            return false;
        var gap = a.Vertical
            ? Math.Max(b.Box.Min.Y - a.Box.Max.Y, a.Box.Min.Y - b.Box.Max.Y)
            : Math.Max(b.Box.Min.X - a.Box.Max.X, a.Box.Min.X - b.Box.Max.X);
        return gap < 0.35 * Math.Max(a.LetterSize, b.LetterSize);
    }

    private static Rect Union(Rect a, Rect b) => new(
        new Point(Math.Min(a.Min.X, b.Min.X), Math.Min(a.Min.Y, b.Min.Y)),
        new Point(Math.Max(a.Max.X, b.Max.X), Math.Max(a.Max.Y, b.Max.Y)));

    /// <summary>
    /// Reads an AI's answer to <see cref="AiPrompt"/>: lines "number;name;side;direction" (commas, tabs or |
    /// also work; side and direction may be missing). Other lines (a title, code fences) are skipped.
    /// </summary>
    public static IReadOnlyList<PinoutPin> ParseAnswer(string answer)
    {
        var pins = new List<PinoutPin>();
        foreach (var raw in answer.Split('\n'))
        {
            var line = raw.Trim().Trim('|').Trim();
            if (line.Length == 0 || line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("--", StringComparison.Ordinal))
                continue;
            var fields = line.Split(line.Contains(';') ? ';' : line.Contains('\t') ? '\t' : line.Contains('|') ? '|' : ',')
                .Select(f => f.Trim().Trim('`', '*')).ToArray();
            if (fields.Length < 2 || fields[0].Length == 0 || fields[0].Contains(' ') || fields[0].Equals("number", StringComparison.OrdinalIgnoreCase))
                continue;
            var side = fields.Length > 2 ? fields[2].ToLowerInvariant() switch
            {
                "right" or "r" => PinSide.Right,
                "top" or "t" => PinSide.Top,
                "bottom" or "b" => PinSide.Bottom,
                _ => PinSide.Left,
            } : PinSide.Left;
            var direction = fields.Length > 3 && new[] { "nc", "in", "out", "io", "oc", "pwr", "pas", "hiz", "sup" }.Contains(fields[3].ToLowerInvariant())
                ? fields[3].ToLowerInvariant()
                : GuessDirection(fields[1]);
            pins.Add(new PinoutPin(fields[0], fields[1].Replace(" ", ""), side, direction));
        }
        return pins;
    }

    /// <summary>
    /// A symbol from the pinout: a body with the pins on the sides they are on in the drawing, in the drawing's
    /// order (counter-clockwise from pin 1, as on the chip), on a 0.1 inch grid, with &gt;NAME and &gt;VALUE.
    /// Pins sharing a name are written NAME@1, NAME@2..., as Eagle requires.
    /// </summary>
    public static (List<Pin> Pins, Graphics Drawing) MakeSymbol(IReadOnlyList<PinoutPin> pinout)
    {
        const double step = 2.54, length = 5.08, nameWidth = 1.778 * 0.68;
        var named = UniqueNames(pinout);
        List<(PinoutPin Pin, string Name)> Side(PinSide side) => named.Where(p => p.Pin.Side == side).ToList();
        var (left, right, top, bottom) = (Side(PinSide.Left), Side(PinSide.Right), Side(PinSide.Top), Side(PinSide.Bottom));

        double Longest(List<(PinoutPin Pin, string Name)> pins) => pins.Count == 0 ? 0 : pins.Max(p => Overbar.Strip(p.Name).Split('@')[0].Length) * nameWidth;
        double Up(double v, double to) => Math.Ceiling(v / to - 1e-9) * to;
        var halfWidth = Up(Math.Max(Math.Max(Longest(left) + Longest(right) + 2 * step, (Math.Max(top.Count, bottom.Count) + 1) * step), 4 * step) / 2, step);
        var halfHeight = Up(Math.Max(Math.Max(Longest(top) + Longest(bottom) + 2 * step, (Math.Max(left.Count, right.Count) + 1) * step), 4 * step) / 2, step);

        var pins = new List<Pin>();
        Pin Make((PinoutPin Pin, string Name) p, Point at, double angle) => new()
        {
            Name = p.Name,
            Position = at,
            Rotation = new Rotation(angle),
            Length = PinLength.Middle,
            Direction = p.Pin.Direction,
        };
        // Counter-clockwise as on the chip: down the left side, along the bottom, up the right, back along the top.
        for (var i = 0; i < left.Count; i++)
            pins.Add(Make(left[i], new Point(-halfWidth - length, halfHeight - step * (i + 1)), 0));
        for (var i = 0; i < bottom.Count; i++)
            pins.Add(Make(bottom[i], new Point(-halfWidth + step * (i + 1), -halfHeight - length), 90));
        for (var i = 0; i < right.Count; i++)
            pins.Add(Make(right[i], new Point(halfWidth + length, -halfHeight + step * (i + 1)), 180));
        for (var i = 0; i < top.Count; i++)
            pins.Add(Make(top[i], new Point(halfWidth - step * (i + 1), halfHeight + length), 270));

        var drawing = new Graphics();
        var corners = new[] { new Point(-halfWidth, -halfHeight), new Point(halfWidth, -halfHeight), new Point(halfWidth, halfHeight), new Point(-halfWidth, halfHeight) };
        for (var i = 0; i < 4; i++)
            drawing.Wires.Add(new Wire { From = corners[i], To = corners[(i + 1) % 4], Width = 0.254, Layer = Sheet.SymbolLayer });
        drawing.Texts.Add(new Text { Value = ">NAME", Position = new Point(-halfWidth, halfHeight + (top.Count > 0 ? length + 6 : 1.27)), Size = 1.778, Layer = 95 });
        drawing.Texts.Add(new Text { Value = ">VALUE", Position = new Point(-halfWidth, -halfHeight - (bottom.Count > 0 ? length + 6 : 3.81)), Size = 1.778, Layer = 96 });
        return (pins, drawing);
    }

    /// <summary>The pin names as the symbol has them: repeated names numbered NAME@1, NAME@2 in pin order.</summary>
    public static List<(PinoutPin Pin, string Name)> UniqueNames(IReadOnlyList<PinoutPin> pinout)
    {
        var counts = pinout.GroupBy(p => p.Name).ToDictionary(g => g.Key, g => g.Count());
        var seen = new Dictionary<string, int>();
        return pinout.Select(p =>
        {
            if (counts[p.Name] == 1)
                return (p, p.Name);
            seen[p.Name] = seen.GetValueOrDefault(p.Name) + 1;
            return (p, $"{p.Name}@{seen[p.Name]}");
        }).ToList();
    }
}
