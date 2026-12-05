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
    };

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

    /// <summary>
    /// A pad's copper diameter on a layer: the drill and a ring of the drill × the layer's ratio, kept between its
    /// minimum and maximum; larger if the pad asks for more.
    /// </summary>
    public double PadDiameter(Pad pad, int layer)
    {
        if (pad.Drill <= 0)
            return pad.Diameter;
        var which = layer == 1 ? "Top" : layer == 16 ? "Bottom" : "Inner";
        var ring = Math.Clamp(pad.Drill * Number("rvPad" + which), Mm("rlMinPad" + which), Mm("rlMaxPad" + which));
        return Math.Max(pad.Diameter, pad.Drill + 2 * ring);
    }

    /// <summary>A via's copper diameter on a layer, as for pads with the via rules.</summary>
    public double ViaDiameter(Via via, int layer)
    {
        var which = Outer(layer) ? "Outer" : "Inner";
        var ring = Math.Clamp(via.Drill * Number("rvVia" + which), Mm("rlMinVia" + which), Mm("rlMaxVia" + which));
        return Math.Max(via.Diameter, via.Drill + 2 * ring);
    }

    /// <summary>How much the solder mask opening is larger than a pad of this size on each side.</summary>
    public double StopFrame(double size) => Math.Clamp(size * Number("mvStopFrame"), Mm("mlMinStopFrame"), Mm("mlMaxStopFrame"));

    /// <summary>How much the paste is smaller than an SMD of this size on each side.</summary>
    public double CreamFrame(double size) => Math.Clamp(size * Number("mvCreamFrame"), Mm("mlMinCreamFrame"), Mm("mlMaxCreamFrame"));

    /// <summary>Vias with a larger drill than this get a solder mask opening; smaller ones are covered.</summary>
    public double ViaStopLimit => Mm("mlViaStopLimit");
}
