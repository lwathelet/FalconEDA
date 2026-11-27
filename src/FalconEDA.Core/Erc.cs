namespace FalconEDA.Core;

public enum ErcSeverity { Error, Warning }

/// <summary>One finding of the electrical rule check, with the sheet (0-based) and the point to show.</summary>
public sealed record ErcIssue(ErcSeverity Severity, string Message, int Sheet, Point Location, bool Approved = false)
{
    /// <summary>How an approval of this finding is stored in the file.</summary>
    public string Key => "FalconEDA," + Message;

    public override string ToString() => $"{(Severity == ErcSeverity.Error ? "Error" : "Warning")}: {Message} (sheet {Sheet + 1})";
}

/// <summary>
/// ERC: checks the schematic's connections using the pin directions of the library symbols.
/// A signal is all nets of one name, on every sheet. Power pins (pwr) left unconnected join the signal named
/// after the pin, as Eagle's implicit power connections do.
/// <list type="bullet">
/// <item>Errors: outputs driving each other or a supply, unconnected inputs, connected nc pins,
/// parts or gates missing from their library, "must" gates not placed.</item>
/// <item>Warnings: inputs with nothing driving them, power pins with no supply, nets with one pin or none,
/// pins lying on a net without being connected to it, different nets touching, parts needing a value.</item>
/// </list>
/// </summary>
public static class Erc
{
    private sealed record PinInfo(PinRef Ref, Pin Pin, Point Position, int Sheet)
    {
        public string Name => $"{Ref.Part}{(Ref.Gate.Contains('$') ? "" : Ref.Gate)}.{Pin.DisplayName}";
    }

    // Pin directions that put a level on a net.
    private static readonly HashSet<string> Drivers = ["out", "io", "oc", "pwr", "sup", "pas", "hiz"];

    public static IReadOnlyList<ErcIssue> Check(Schematic schematic)
    {
        var issues = new List<ErcIssue>();
        void Error(string message, int sheet, Point at) => issues.Add(new ErcIssue(ErcSeverity.Error, message, sheet, at));
        void Warning(string message, int sheet, Point at) => issues.Add(new ErcIssue(ErcSeverity.Warning, message, sheet, at));

        var pins = new Dictionary<PinRef, PinInfo>();
        var placedGates = new HashSet<(string Part, string Gate)>();
        for (var s = 0; s < schematic.Sheets.Count; s++)
        {
            foreach (var instance in schematic.Sheets[s].Instances)
            {
                placedGates.Add((instance.Part, instance.Gate));
                if (schematic.Resolve(instance) is not { } resolved)
                {
                    Error($"{instance.Part} gate {instance.Gate}: its device or symbol is missing from the library", s, instance.Position);
                    continue;
                }
                foreach (var pin in resolved.Symbol.Pins)
                {
                    var pinRef = new PinRef(instance.Part, instance.Gate, pin.Name);
                    pins[pinRef] = new PinInfo(pinRef, pin, instance.Transform.Apply(pin.Position), s);
                }
            }
        }

        // Signals: every net of one name, with the pins connected to it.
        var signals = new Dictionary<string, List<PinInfo>>(StringComparer.Ordinal);
        var netSheets = new Dictionary<string, List<(int Sheet, Net Net)>>(StringComparer.Ordinal);
        var connected = new HashSet<PinRef>();
        for (var s = 0; s < schematic.Sheets.Count; s++)
        {
            foreach (var net in schematic.Sheets[s].Nets)
            {
                Add(netSheets, net.Name, (s, net));
                var list = signals.TryGetValue(net.Name, out var l) ? l : signals[net.Name] = [];
                foreach (var pinRef in net.PinRefs)
                {
                    if (pins.TryGetValue(pinRef, out var info) && connected.Add(pinRef))
                        list.Add(info);
                }
            }
        }

        // Unconnected pins.
        foreach (var info in pins.Values.Where(p => !connected.Contains(p.Ref)))
        {
            switch (info.Pin.Direction)
            {
                case "in":
                    Error($"Input pin {info.Name} is not connected", info.Sheet, info.Position);
                    break;
                case "pwr":
                    // Implicitly connected to the supply net of its name.
                    Add(signals, info.Pin.DisplayName, info);
                    break;
                case "sup":
                    Warning($"Supply {info.Pin.DisplayName} ({info.Ref.Part}) is not connected to a net", info.Sheet, info.Position);
                    Add(signals, info.Pin.DisplayName, info);
                    break;
            }
        }

        foreach (var (name, members) in signals)
        {
            var at = members.FirstOrDefault() is { } first
                ? (first.Sheet, first.Position)
                : netSheets.TryGetValue(name, out var nets) && nets[0].Net.Wires.FirstOrDefault() is { } wire ? (nets[0].Sheet, wire.From) : (0, new Point(0, 0));
            int count(string direction) => members.Count(m => m.Pin.Direction == direction);

            foreach (var nc in members.Where(m => m.Pin.Direction == "nc" && connected.Contains(m.Ref)))
                Error($"Pin {nc.Name} is marked not to be connected (nc) but is on net {name}", nc.Sheet, nc.Position);

            var outputs = members.Where(m => m.Pin.Direction == "out").ToList();
            if (outputs.Count > 1)
                Error($"Net {name}: outputs drive each other ({string.Join(", ", outputs.Select(o => o.Name))})", outputs[1].Sheet, outputs[1].Position);
            if (outputs.Count > 0 && count("sup") > 0)
                Error($"Net {name}: output {outputs[0].Name} is connected to a supply", outputs[0].Sheet, outputs[0].Position);

            var inputs = members.Where(m => m.Pin.Direction == "in").ToList();
            if (inputs.Count > 0 && !members.Any(m => Drivers.Contains(m.Pin.Direction)))
                Warning($"Net {name}: only inputs, nothing drives it ({string.Join(", ", inputs.Select(i => i.Name))})", inputs[0].Sheet, inputs[0].Position);

            var power = members.Where(m => m.Pin.Direction == "pwr").ToList();
            if (power.Count > 0 && count("sup") == 0 && count("out") == 0)
                Warning($"Net {name}: power pins ({string.Join(", ", power.Select(p => p.Name).Distinct().Take(5))}{(power.Select(p => p.Name).Distinct().Count() > 5 ? ", ..." : "")}) but no supply symbol", power[0].Sheet, power[0].Position);

            var hasNet = netSheets.ContainsKey(name);
            if (hasNet && members.Count == 0)
                Warning($"Net {name} connects no pins", at.Item1, at.Item2);
            else if (hasNet && members.Count == 1 && members[0].Pin.Direction != "sup")
                Warning($"Net {name} has only one pin ({members[0].Name})", at.Item1, at.Item2);
        }

        for (var s = 0; s < schematic.Sheets.Count; s++)
        {
            var sheet = schematic.Sheets[s];

            // A pin on a net wire that is not connected to that net looks connected but is not.
            foreach (var info in pins.Values.Where(p => p.Sheet == s))
            {
                foreach (var net in sheet.Nets.Where(n => !n.PinRefs.Contains(info.Ref) && n.Touches(info.Position)))
                    Warning($"Pin {info.Name} lies on net {net.Name} but is not connected to it", s, info.Position);
            }

            CheckNetNames(schematic, s, Warning);

            // The end of a wire of one net on a wire of another: two nets that look joined.
            for (var i = 0; i < sheet.Nets.Count; i++)
            {
                foreach (var end in sheet.Nets[i].Wires.SelectMany(w => new[] { w.From, w.To }).Distinct())
                {
                    if (sheet.Nets.FirstOrDefault(o => o != sheet.Nets[i] && o.Name != sheet.Nets[i].Name && o.Touches(end)) is { } other
                        && string.CompareOrdinal(sheet.Nets[i].Name, other.Name) < 0)
                        Warning($"Nets {sheet.Nets[i].Name} and {other.Name} touch but are not connected", s, end);
                }
            }
        }

        // Parts: gates that must be placed, and values the library asks for.
        foreach (var part in schematic.Parts.Values)
        {
            if (!schematic.Libraries.TryGetValue(part.LibraryKey, out var library)
                || !library.DeviceSets.TryGetValue(part.DeviceSet, out var deviceSet))
                continue;
            var where = FirstPlacement(schematic, part.Name);
            foreach (var gate in deviceSet.Gates.Values.Where(g => g.AddLevel is "must" or "always" && !placedGates.Contains((part.Name, g.Name))))
                Error($"Gate {gate.Name} of {part.Name} must be placed (INVOKE)", where.Sheet, where.Position);
            // Only for parts with pins (a frame needs no value), and not when the library gives one (VAL).
            var hasPins = deviceSet.Gates.Values.Any(g => library.Symbols.TryGetValue(g.Symbol, out var symbol) && symbol.Pins.Count > 0);
            if (deviceSet.UserValue && hasPins && string.IsNullOrWhiteSpace(part.Value) && where.Sheet >= 0
                && !(part.Attributes.ContainsKey("VAL") || schematic.TechnologyAttributes(part).TryGetValue("VAL", out var val) && val.Length > 0))
                Warning($"{part.Name} has no value", where.Sheet, where.Position);
        }

        var approved = schematic.ApprovedErc.ToHashSet();
        return issues
            .Select(i => i with { Sheet = Math.Max(i.Sheet, 0) })
            .Distinct()
            .Select(i => i with { Approved = approved.Contains(i.Key) })
            .OrderBy(i => i.Approved)
            .ThenBy(i => i.Severity)
            .ThenBy(i => i.Sheet)
            .ToList();
    }

    /// <summary>Approves a finding so ERC no longer counts it, or takes the approval back. Saved with the file.</summary>
    public static void SetApproved(Schematic schematic, ErcIssue issue, bool approved)
    {
        var has = schematic.ApprovedErc.Contains(issue.Key);
        if (has == approved)
            return;
        if (approved)
            schematic.ApprovedErc.Add(issue.Key);
        else
            schematic.ApprovedErc.Remove(issue.Key);
        schematic.PartsModified = true;
    }

    /// <summary>What the net name check confirms when it finds nothing, as Eagle's "Board and schematic are consistent".</summary>
    public const string NetNamesReadable = "Net names and pins are not superimposed and readable";

    /// <summary>Whether a finding comes from the net name check.</summary>
    public static bool IsNetNameIssue(ErcIssue issue) => issue.Message.StartsWith("Net name ", StringComparison.Ordinal);

    /// <summary>The smallest net name (label) that stays readable on paper: 1.27 mm (0.05 inch).</summary>
    public const double MinimumLabelSize = 1.27;

    // Net names must be readable: not on top of pins, pin names, part texts or other net names, and not too small.
    private static void CheckNetNames(Schematic schematic, int sheetIndex, Action<string, int, Point> warning)
    {
        var view = SheetView.Build(schematic, sheetIndex);
        var sheet = schematic.Sheets[sheetIndex];
        // Pin information (layer 93) is hidden; its texts do not count.
        var texts = view.Texts.Where(t => t.Layer != 93).ToList();
        // A little smaller than the estimated box, so texts that only touch are not reported.
        var labels = texts.Where(t => t.Owner is Label).ToList();
        var symbolLines = view.Wires.Where(w => w.Layer == Sheet.SymbolLayer).ToList();

        foreach (var label in labels)
        {
            var at = label.Position;
            if (label.Size < MinimumLabelSize - 1e-6)
                warning($"Net name {label.Value} is too small to read ({label.Size:0.###} mm, at least {MinimumLabelSize} mm)", sheetIndex, at);

            var box = label.Corners(label.Size * 0.15);
            var other = texts.FirstOrDefault(t => !ReferenceEquals(t, label) && Overlap(box, t.Corners(t.Size * 0.15))
                && !(t.Owner is Label && string.CompareOrdinal(t.Value + t.Position, label.Value + label.Position) < 0));
            if (other is not null)
            {
                var what = other.Owner is Label ? $"net name {other.Value}" : $"the text {other.Value}";
                var part = sheet.InstanceAt(other.Position, 0.5) is { } instance ? $" of {instance.Part}" : "";
                warning($"Net name {label.Value} overlaps {what}{(other.Owner is Label ? "" : part)}", sheetIndex, at);
                continue;
            }

            if (symbolLines.FirstOrDefault(w => Crosses(box, w.From, w.To)) is { } line)
            {
                var part = sheet.InstanceAt(new Point((line.From.X + line.To.X) / 2, (line.From.Y + line.To.Y) / 2), 0.5);
                warning($"Net name {label.Value} lies over {(part is null ? "a part" : part.Part)} (its pins or drawing)", sheetIndex, at);
            }
        }
    }

    // Two convex boxes overlap when no edge direction of either separates them.
    private static bool Overlap(IReadOnlyList<Point> a, IReadOnlyList<Point> b)
    {
        foreach (var box in new[] { a, b })
        {
            for (var i = 0; i < box.Count; i++)
            {
                var p = box[i];
                var q = box[(i + 1) % box.Count];
                var normal = new Point(q.Y - p.Y, p.X - q.X);
                double Project(Point v) => v.X * normal.X + v.Y * normal.Y;
                var (minA, maxA) = (a.Min(Project), a.Max(Project));
                var (minB, maxB) = (b.Min(Project), b.Max(Project));
                if (maxA <= minB || maxB <= minA)
                    return false;
            }
        }
        return true;
    }

    private static bool Crosses(IReadOnlyList<Point> box, Point from, Point to) =>
        Overlap(box, GeometryMath.SamePoint(from, to) ? [from, from, from, from] : [from, to]);

    private static (int Sheet, Point Position) FirstPlacement(Schematic schematic, string part)
    {
        for (var s = 0; s < schematic.Sheets.Count; s++)
        {
            if (schematic.Sheets[s].Instances.FirstOrDefault(i => i.Part == part) is { } instance)
                return (s, instance.Position);
        }
        return (-1, new Point(0, 0));
    }

    private static void Add<T>(Dictionary<string, List<T>> map, string key, T item)
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = [];
        list.Add(item);
    }
}
