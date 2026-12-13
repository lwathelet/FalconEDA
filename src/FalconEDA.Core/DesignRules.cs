using System.Globalization;

namespace FalconEDA.Core;

/// <summary>
/// A board's design rules, as Eagle keeps them (&lt;designrules&gt; &lt;param name value&gt;): clearances, minimum
/// widths and drills, the copper rings of pads and vias, mask and paste frames. A rule the board does not give
/// has Eagle's default value.
/// </summary>
public sealed class DesignRules
{
    private static readonly Dictionary<string, string> Defaults = new()
    {
        ["mdWireWire"] = "8mil", ["mdWirePad"] = "8mil", ["mdWireVia"] = "8mil", ["mdPadPad"] = "8mil", ["mdPadVia"] = "8mil",
        ["mdViaVia"] = "8mil", ["mdSmdPad"] = "8mil", ["mdSmdVia"] = "8mil", ["mdSmdSmd"] = "8mil", ["mdCopperDimension"] = "40mil",
        ["mdDrill"] = "8mil", ["msWidth"] = "6mil", ["msDrill"] = "24mil",
        ["rvPadTop"] = "0.25", ["rvPadInner"] = "0.25", ["rvPadBottom"] = "0.25", ["rvViaOuter"] = "0.25", ["rvViaInner"] = "0.25",
        ["rlMinPadTop"] = "10mil", ["rlMaxPadTop"] = "20mil", ["rlMinPadInner"] = "10mil", ["rlMaxPadInner"] = "20mil",
        ["rlMinPadBottom"] = "10mil", ["rlMaxPadBottom"] = "20mil", ["rlMinViaOuter"] = "8mil", ["rlMaxViaOuter"] = "20mil",
        ["rlMinViaInner"] = "8mil", ["rlMaxViaInner"] = "20mil",
        ["mvStopFrame"] = "1", ["mvCreamFrame"] = "0", ["mlMinStopFrame"] = "4mil", ["mlMaxStopFrame"] = "4mil",
        ["mlMinCreamFrame"] = "0mil", ["mlMaxCreamFrame"] = "0mil", ["mlViaStopLimit"] = "0mil",
        ["slThermalIsolate"] = "10mil", ["slThermalsForVias"] = "0",
        ["layerSetup"] = "(1*16)", ["mdViaViaSameLayer"] = "8mil", ["mnLayersViaInSmd"] = "2", ["mdSmdStop"] = "0mil",
        ["msMicroVia"] = "9.99mm", ["msBlindViaRatio"] = "0.5", ["rvMicroViaOuter"] = "0.25", ["rvMicroViaInner"] = "0.25",
        ["rlMinMicroViaOuter"] = "4mil", ["rlMaxMicroViaOuter"] = "20mil", ["rlMinMicroViaInner"] = "4mil", ["rlMaxMicroViaInner"] = "20mil",
        ["psTop"] = "-1", ["psBottom"] = "-1", ["psFirst"] = "-1", ["psElongationLong"] = "100", ["psElongationOffset"] = "100",
        ["srRoundness"] = "0", ["srMinRoundness"] = "0mil", ["srMaxRoundness"] = "0mil",
        ["dpMaxLengthDifference"] = "10mm", ["dpGapFactor"] = "2.5",
        ["checkAngle"] = "0", ["checkFont"] = "1", ["checkRestrict"] = "1", ["checkStop"] = "0", ["checkValues"] = "0",
        ["checkNames"] = "1", ["checkWireStubs"] = "1", ["checkPolygonWidth"] = "0", ["useDiameter"] = "13", ["maxErrors"] = "50",
    };

    /// <summary>The rule set's name (shown in the dialog, kept in the file).</summary>
    public string Name { get; set; } = "";

    /// <summary>The rule set's description by language ("en", "de", ...).</summary>
    public Dictionary<string, string> Descriptions { get; } = new(StringComparer.Ordinal);

    /// <summary>A rule's text as it stands: the board's, or the default.</summary>
    public string Get(string name) => Raw(name);

    /// <summary>Sets a rule's text; setting it back to what the board had leaves it as it was.</summary>
    public void Set(string name, string value) => Values[name] = value;

    /// <summary>A copy, for a dialog to change and give back.</summary>
    public DesignRules Clone()
    {
        var copy = new DesignRules { Name = Name };
        foreach (var (k, v) in Values)
            copy.Values[k] = v;
        foreach (var (k, v) in Descriptions)
            copy.Descriptions[k] = v;
        return copy;
    }

    /// <summary>Takes over all of another rule set.</summary>
    public void CopyFrom(DesignRules other)
    {
        Name = other.Name;
        Values.Clear();
        foreach (var (k, v) in other.Values)
            Values[k] = v;
        Descriptions.Clear();
        foreach (var (k, v) in other.Descriptions)
            Descriptions[k] = v;
    }

    /// <summary>Whether two rule sets say the same.</summary>
    public bool SameAs(DesignRules other) =>
        Name == other.Name && Values.Count == other.Values.Count && Values.All(x => other.Values.TryGetValue(x.Key, out var v) && v == x.Value)
        && Descriptions.Count == other.Descriptions.Count && Descriptions.All(x => other.Descriptions.TryGetValue(x.Key, out var v) && v == x.Value);

    /// <summary>All rule names: the board's and the defaults.</summary>
    public IEnumerable<string> Names => Values.Keys.Concat(Defaults.Keys).Distinct();

    /// <summary>
    /// Reads a rules file (.dru): lines "name = value", and "description[lang] = text". The set's name is the file's.
    /// </summary>
    public static DesignRules ReadDru(string text, string name)
    {
        var rules = new DesignRules { Name = name };
        foreach (var line in text.Split('\n'))
        {
            var at = line.IndexOf('=');
            if (at <= 0)
                continue;
            var key = line[..at].Trim();
            var value = line[(at + 1)..].Trim();
            if (key.StartsWith("description[", StringComparison.Ordinal) && key.EndsWith(']'))
                rules.Descriptions[key["description[".Length..^1]] = value.Replace("\\n", "\n");
            else if (key.Length > 0 && key.All(c => char.IsLetterOrDigit(c)))
                rules.Values[key] = value;
        }
        return rules;
    }

    /// <summary>The rules as a rules file (.dru).</summary>
    public string ToDru()
    {
        var text = new System.Text.StringBuilder();
        foreach (var (lang, description) in Descriptions)
            text.Append("description[").Append(lang).Append("] = ").Append(description.Replace("\r", "").Replace("\n", "\\n")).Append('\n');
        foreach (var name in Names)
            text.Append(name).Append(" = ").Append(Raw(name)).Append('\n');
        return text.ToString();
    }

    /// <summary>The rules as written in the file, by name.</summary>
    public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

    private string Raw(string name) => Values.GetValueOrDefault(name) ?? Defaults.GetValueOrDefault(name) ?? "0";

    /// <summary>A length rule in mm ("0.15mm", "8mil", "0.01inch", "100mic").</summary>
    public double Mm(string name) => ParseLength(Raw(name));

    /// <summary>A plain number rule (a ratio such as rvPadTop, or a flag).</summary>
    public double Number(string name) =>
        double.TryParse(Raw(name).Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;

    public static double ParseLength(string text)
    {
        text = text.Trim().Split(' ')[0];
        var (unit, factor) = text.EndsWith("mm") ? ("mm", 1.0) : text.EndsWith("mil") ? ("mil", 0.0254)
            : text.EndsWith("mic") ? ("mic", 0.001) : text.EndsWith("inch") ? ("inch", 25.4) : ("", 1.0);
        return double.TryParse(text[..^unit.Length], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v * factor : 0;
    }

    private static bool Outer(int layer) => layer is 1 or 16;

    /// <summary>What a slice of the layer stack is: copper, a core (*) or a prepreg (+) between two copper layers.</summary>
    public enum StackKind { Copper, Core, Prepreg }

    /// <summary>
    /// One slice of the stack, top to bottom: a copper layer (its number) or the insulation between two. Index is
    /// its place among the copper layers (in mtCopper) or among the insulations (in mtIsolate).
    /// </summary>
    public sealed record StackSlice(StackKind Kind, int Layer, int Index, double Thickness);

    /// <summary>The layer stack as the layer setup gives it, e.g. (1*16) or (1+2*15+16), with the thicknesses.</summary>
    public IReadOnlyList<StackSlice> Stack()
    {
        // Blind via spans ([2:...:15]) name depths, not layers: they are left out.
        var setup = System.Text.RegularExpressions.Regex.Replace(Raw("layerSetup"), @"\[\d+:|:\d+\]", "");
        var copper = Raw("mtCopper").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var isolate = Raw("mtIsolate").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        double At(string[] list, int i, double otherwise) => i < list.Length ? ParseLength(list[i]) : otherwise;
        var slices = new List<StackSlice>();
        var seen = new HashSet<int>();
        for (var i = 0; i < setup.Length; i++)
        {
            if (char.IsDigit(setup[i]))
            {
                var start = i;
                while (i + 1 < setup.Length && char.IsDigit(setup[i + 1]))
                    i++;
                var layer = int.Parse(setup[start..(i + 1)], CultureInfo.InvariantCulture);
                if (layer is < 1 or > 16 || !seen.Add(layer))
                    continue;
                var index = slices.Count(x => x.Kind == StackKind.Copper);
                slices.Add(new StackSlice(StackKind.Copper, layer, index, At(copper, index, 0.035)));
            }
            else if (setup[i] is '*' or '+' && slices.Count > 0 && slices[^1].Kind == StackKind.Copper)
            {
                var index = slices.Count(x => x.Kind != StackKind.Copper);
                slices.Add(new StackSlice(setup[i] == '*' ? StackKind.Core : StackKind.Prepreg, 0, index, At(isolate, index, 0.2)));
            }
        }
        return slices;
    }

    /// <summary>The board's thickness: its copper layers and the insulation between them.</summary>
    public double TotalThickness => Stack().Sum(s => s.Thickness);

    /// <summary>Sets one thickness in mtCopper or mtIsolate, keeping the others as written.</summary>
    public void SetThickness(StackSlice slice, string value)
    {
        var name = slice.Kind == StackKind.Copper ? "mtCopper" : "mtIsolate";
        var list = Raw(name).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (list.Count <= slice.Index)
            list.Add(slice.Kind == StackKind.Copper ? "0.035mm" : "0.2mm");
        list[slice.Index] = value;
        Set(name, string.Join(' ', list));
    }

    /// <summary>Which pads and vias take the diameter set in the library or on the via: one bit each.</summary>
    [Flags]
    public enum DiameterUse
    {
        PadsTop = 1, PadsInner = 2, PadsBottom = 4, ViasOuter = 8, ViasInner = 16,
    }

    /// <summary>Where a pad's or via's own diameter counts (useDiameter); elsewhere only the annular ring rules do.</summary>
    public DiameterUse UseDiameter => (DiameterUse)(int)Number("useDiameter");

    /// <summary>
    /// A pad's copper diameter on a layer: the drill and a ring of the drill × the layer's ratio, kept between its
    /// minimum and maximum; larger if the pad asks for more and its diameter counts on that layer.
    /// </summary>
    public double PadDiameter(Pad pad, int layer)
    {
        if (pad.Drill <= 0)
            return pad.Diameter;
        var which = layer == 1 ? "Top" : layer == 16 ? "Bottom" : "Inner";
        var ring = Math.Clamp(pad.Drill * Number("rvPad" + which), Mm("rlMinPad" + which), Mm("rlMaxPad" + which));
        var own = UseDiameter.HasFlag(layer == 1 ? DiameterUse.PadsTop : layer == 16 ? DiameterUse.PadsBottom : DiameterUse.PadsInner);
        return Math.Max(own ? pad.Diameter : 0, pad.Drill + 2 * ring);
    }

    /// <summary>A via's copper diameter on a layer, as for pads with the via rules.</summary>
    public double ViaDiameter(Via via, int layer)
    {
        var which = Outer(layer) ? "Outer" : "Inner";
        var ring = Math.Clamp(via.Drill * Number("rvVia" + which), Mm("rlMinVia" + which), Mm("rlMaxVia" + which));
        var own = UseDiameter.HasFlag(Outer(layer) ? DiameterUse.ViasOuter : DiameterUse.ViasInner);
        return Math.Max(own ? via.Diameter : 0, via.Drill + 2 * ring);
    }

    /// <summary>How much the solder mask opening is larger than a pad of this size on each side.</summary>
    public double StopFrame(double size) => Math.Clamp(size * Number("mvStopFrame"), Mm("mlMinStopFrame"), Mm("mlMaxStopFrame"));

    /// <summary>How much the paste is smaller than an SMD of this size on each side.</summary>
    public double CreamFrame(double size) => Math.Clamp(size * Number("mvCreamFrame"), Mm("mlMinCreamFrame"), Mm("mlMaxCreamFrame"));

    /// <summary>Vias with a larger drill than this get a solder mask opening; smaller ones are covered.</summary>
    public double ViaStopLimit => Mm("mlViaStopLimit");
}
