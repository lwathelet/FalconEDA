using System.Globalization;
using System.Xml.Linq;
using FalconEDA.Core;

namespace FalconEDA.IO;

/// <summary>
/// Writes an edited symbol back into its &lt;symbol&gt; element. Objects that did not change keep their XML
/// exactly; a changed one gets new values for what FalconEDA edits and keeps the rest (a text's font, say);
/// deleted ones go, and new ones are added after the last element of their kind.
/// </summary>
public static class SymbolWriter
{
    // What FalconEDA edits on each element, and the value Eagle leaves out because it is the default.
    private static readonly Dictionary<string, Dictionary<string, string?>> Modelled = new()
    {
        ["wire"] = new() { ["x1"] = null, ["y1"] = null, ["x2"] = null, ["y2"] = null, ["width"] = null, ["layer"] = null, ["curve"] = "0", ["style"] = "continuous", ["cap"] = "round" },
        ["circle"] = new() { ["x"] = null, ["y"] = null, ["radius"] = null, ["width"] = null, ["layer"] = null },
        ["rectangle"] = new() { ["x1"] = null, ["y1"] = null, ["x2"] = null, ["y2"] = null, ["layer"] = null, ["rot"] = "R0" },
        ["polygon"] = new() { ["width"] = null, ["layer"] = null },
        ["text"] = new() { ["x"] = null, ["y"] = null, ["size"] = null, ["layer"] = null, ["rot"] = "R0", ["align"] = "bottom-left", ["font"] = "proportional", ["ratio"] = "8", ["distance"] = "50" },
        ["pin"] = new() { ["name"] = null, ["x"] = null, ["y"] = null, ["visible"] = "both", ["length"] = "long", ["direction"] = "io", ["function"] = "none", ["swaplevel"] = "0", ["rot"] = "R0" },
        // Pads keep stop, thermals and first, which FalconEDA does not edit.
        ["pad"] = new() { ["name"] = null, ["x"] = null, ["y"] = null, ["drill"] = null, ["diameter"] = "0", ["shape"] = "round", ["rot"] = "R0" },
        ["smd"] = new() { ["name"] = null, ["x"] = null, ["y"] = null, ["dx"] = null, ["dy"] = null, ["layer"] = null, ["roundness"] = "0", ["rot"] = "R0" },
        ["hole"] = new() { ["x"] = null, ["y"] = null, ["drill"] = null },
        ["dimension"] = new()
        {
            ["x1"] = null, ["y1"] = null, ["x2"] = null, ["y2"] = null, ["x3"] = null, ["y3"] = null, ["layer"] = null, ["dtype"] = "parallel",
            ["width"] = "0.13", ["extwidth"] = "0", ["extlength"] = "0", ["extoffset"] = "0", ["textsize"] = null, ["textratio"] = "8",
            ["unit"] = "mm", ["precision"] = "2", ["visible"] = "no",
        },
        // Vias keep shape and alwaysstop.
        ["via"] = new() { ["x"] = null, ["y"] = null, ["extent"] = null, ["drill"] = null, ["diameter"] = "0", ["shape"] = "round" },
    };

    public static void Write(XElement symbol, Graphics graphics, IReadOnlyList<Pin> pins) =>
        WriteElement(symbol, graphics, pins);

    /// <summary>Writes an edited package back into its &lt;package&gt; element, as <see cref="Write"/> does for symbols.</summary>
    public static void WritePackage(XElement package, Graphics graphics, IEnumerable<Pad> pads, IEnumerable<Smd> smds, IEnumerable<Hole> holes) =>
        WriteElement(package, graphics, pads.Cast<object>().Concat(smds).Concat(holes));

    /// <summary>Writes a board signal's tracks, vias and polygons back into its &lt;signal&gt; element (contactrefs are kept).</summary>
    public static void WriteSignal(XElement signal, IEnumerable<Wire> wires, IEnumerable<Via> vias, IEnumerable<Polygon> polygons)
    {
        var graphics = new Graphics();
        graphics.Wires.AddRange(wires);
        graphics.Polygons.AddRange(polygons);
        WriteElement(signal, graphics, vias);
    }

    public static XElement ViaElement(Via via) =>
        new("via", new XAttribute("x", N(via.Position.X)), new XAttribute("y", N(via.Position.Y)),
            new XAttribute("extent", $"{via.From}-{via.To}"), new XAttribute("drill", N(via.Drill)),
            via.Diameter > 0 ? new XAttribute("diameter", N(via.Diameter)) : null,
            via.Shape == PadShape.Round ? null : new XAttribute("shape", via.Shape == PadShape.Square ? "square" : "octagon"));

    /// <summary>Writes a board's drawing (lines, circles, rectangles, polygons, texts) and holes back into its &lt;plain&gt;.</summary>
    public static void WritePlain(XElement plain, Graphics graphics, IEnumerable<Hole> holes) =>
        WriteElement(plain, graphics, holes);

    private static void WriteElement(XElement symbol, Graphics graphics, IEnumerable<object> contents)
    {
        var objects = graphics.Wires.Cast<object>()
            .Concat(graphics.Polygons).Concat(graphics.Texts).Concat(contents).Concat(graphics.Circles).Concat(graphics.Rectangles).Concat(graphics.Dimensions)
            .ToList();
        var bySource = new Dictionary<XElement, object>();
        foreach (var o in objects)
        {
            // Two objects from one element (a copy that kept it) cannot both own it: the second is new.
            if (SourceOf(o) is XElement e && e.Parent == symbol && !bySource.ContainsKey(e))
                bySource[e] = o;
            else
                SetSource(o, null);
        }

        foreach (var element in symbol.Elements().Where(e => Modelled.ContainsKey(e.Name.LocalName)).ToList())
        {
            if (!bySource.TryGetValue(element, out var o))
                element.Remove();
            else
                Update(element, ElementOf(o));
        }

        foreach (var o in objects.Where(o => SourceOf(o) is null))
        {
            var fresh = ElementOf(o);
            var last = symbol.Elements(fresh.Name).LastOrDefault();
            if (last is not null)
                last.AddAfterSelf(fresh);
            else
                symbol.Add(fresh);
            SetSource(o, fresh);
        }
    }

    /// <summary>A pin as Eagle writes it: defaults (both, long, io, none, 0, R0) left out.</summary>
    public static XElement PinElement(Pin pin)
    {
        var element = new XElement("pin", new XAttribute("name", pin.Name), new XAttribute("x", N(pin.Position.X)), new XAttribute("y", N(pin.Position.Y)));
        if (pin.Visible != PinVisible.Both)
            element.Add(new XAttribute("visible", pin.Visible.ToString().ToLowerInvariant()));
        if (pin.Length != PinLength.Long)
            element.Add(new XAttribute("length", pin.Length.ToString().ToLowerInvariant()));
        if (pin.Direction != "io")
            element.Add(new XAttribute("direction", pin.Direction));
        if (pin.Function != PinFunction.None)
            element.Add(new XAttribute("function", pin.Function switch { PinFunction.Dot => "dot", PinFunction.Clock => "clk", _ => "dotclk" }));
        if (pin.SwapLevel != 0)
            element.Add(new XAttribute("swaplevel", pin.SwapLevel));
        if (pin.Rotation.Angle != 0)
            element.Add(new XAttribute("rot", pin.Rotation.ToString()));
        return element;
    }

    private static string N(double v) => (Math.Round(v, 6) + 0.0).ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>A pad as Eagle writes it: diameter, shape and angle left out when they are the defaults.</summary>
    public static XElement PadElement(Pad pad)
    {
        var element = new XElement("pad", new XAttribute("name", pad.Name), new XAttribute("x", N(pad.Position.X)), new XAttribute("y", N(pad.Position.Y)),
            new XAttribute("drill", N(pad.Drill)));
        if (pad.Diameter != 0)
            element.Add(new XAttribute("diameter", N(pad.Diameter)));
        if (pad.Shape != PadShape.Round)
            element.Add(new XAttribute("shape", pad.Shape.ToString().ToLowerInvariant()));
        if (pad.Rotation.Angle != 0)
            element.Add(new XAttribute("rot", pad.Rotation.ToString()));
        return element;
    }

    public static XElement SmdElement(Smd smd)
    {
        var element = new XElement("smd", new XAttribute("name", smd.Name), new XAttribute("x", N(smd.Position.X)), new XAttribute("y", N(smd.Position.Y)),
            new XAttribute("dx", N(smd.Width)), new XAttribute("dy", N(smd.Height)), new XAttribute("layer", smd.Layer));
        if (smd.Roundness != 0)
            element.Add(new XAttribute("roundness", smd.Roundness));
        if (smd.Rotation.Angle != 0)
            element.Add(new XAttribute("rot", smd.Rotation.ToString()));
        return element;
    }

    public static XElement HoleElement(Hole hole) =>
        new("hole", new XAttribute("x", N(hole.Position.X)), new XAttribute("y", N(hole.Position.Y)), new XAttribute("drill", N(hole.Drill)));

    private static XElement ElementOf(object o) => o switch
    {
        Pad pad => PadElement(pad),
        Smd smd => SmdElement(smd),
        Hole hole => HoleElement(hole),
        Via via => ViaElement(via),
        Wire w => EagleSchematicWriter.WireElement(w),
        Circle c => EagleSchematicWriter.CircleElement(c),
        Rectangle r => EagleSchematicWriter.RectangleElement(r),
        Polygon p => EagleSchematicWriter.PolygonElement(p),
        Text t => EagleSchematicWriter.TextElement(t),
        Dimension d => EagleSchematicWriter.DimensionElement(d),
        Pin p => PinElement(p),
        _ => throw new ArgumentException("Not a symbol object.", nameof(o)),
    };

    private static object? SourceOf(object o) => o switch
    {
        Wire w => w.Source,
        Circle c => c.Source,
        Rectangle r => r.Source,
        Polygon p => p.Source,
        Text t => t.Source,
        Dimension d => d.Source,
        Pin p => p.Source,
        Pad pad => pad.Source,
        Smd smd => smd.Source,
        Hole hole => hole.Source,
        Via via => via.Source,
        _ => null,
    };

    private static void SetSource(object o, object? source)
    {
        switch (o)
        {
            case Wire w: w.Source = source; break;
            case Circle c: c.Source = source; break;
            case Rectangle r: r.Source = source; break;
            case Polygon p: p.Source = source; break;
            case Text t: t.Source = source; break;
            case Dimension d: d.Source = source; break;
            case Pin p: p.Source = source; break;
            case Pad pad: pad.Source = source; break;
            case Smd smd: smd.Source = source; break;
            case Hole hole: hole.Source = source; break;
            case Via via: via.Source = source; break;
        }
    }

    // Brings an element up to what it should be, touching only what differs.
    internal static void Update(XElement existing, XElement wanted)
    {
        var modelled = Modelled[existing.Name.LocalName];
        foreach (var (name, defaultValue) in modelled)
        {
            var have = (string?)existing.Attribute(name);
            var want = (string?)wanted.Attribute(name);
            if (Same(have ?? defaultValue, want ?? defaultValue))
                continue;
            existing.SetAttributeValue(name, want);
        }

        if (existing.Name.LocalName == "text" && existing.Value != wanted.Value)
            existing.Value = wanted.Value;

        if (existing.Name.LocalName == "polygon")
        {
            var have = existing.Elements("vertex").Select(v => ((string?)v.Attribute("x"), (string?)v.Attribute("y"))).ToList();
            var want = wanted.Elements("vertex").Select(v => ((string?)v.Attribute("x"), (string?)v.Attribute("y"))).ToList();
            if (have.Count != want.Count || have.Zip(want).Any(p => !Same(p.First.Item1, p.Second.Item1) || !Same(p.First.Item2, p.Second.Item2)))
            {
                existing.Elements("vertex").Remove();
                existing.Add(wanted.Elements("vertex"));
            }
        }
    }

    // Equal as written, or as numbers (2.540 and 2.54), to the 6 decimals FalconEDA writes: a file with more
    // (755.533009375) is not rewritten just because the value was read and written again.
    private static bool Same(string? a, string? b) =>
        a == b
        || a is not null && b is not null
           && double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
           && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
           && Math.Abs(x - y) < 1e-6;
}
