using System.Xml.Linq;
using FalconEDA.Core;

namespace FalconEDA.IO;

/// <summary>
/// Assembly variants in Eagle's XML: &lt;variantdefs&gt; with one &lt;variantdef name current&gt; each, and a part's
/// (or element's) &lt;variant name populate value technology&gt; children. Written only where they changed.
/// </summary>
internal static class VariantXml
{
    public static (List<string> Names, string Current) ReadDefs(XElement? container)
    {
        var names = new List<string>();
        var current = "";
        foreach (var def in container?.Element("variantdefs")?.Elements("variantdef") ?? [])
        {
            var name = (string?)def.Attribute("name") ?? "";
            if (name.Length == 0)
                continue;
            names.Add(name);
            if ((string?)def.Attribute("current") == "yes")
                current = name;
        }
        return (names, current);
    }

    public static Dictionary<string, PartVariant> ReadPart(XElement part)
    {
        var variants = new Dictionary<string, PartVariant>(StringComparer.Ordinal);
        foreach (var v in part.Elements("variant"))
        {
            var name = (string?)v.Attribute("name") ?? "";
            if (name.Length > 0)
                variants[name] = new PartVariant((string?)v.Attribute("populate") != "no", (string?)v.Attribute("value"), (string?)v.Attribute("technology"));
        }
        return variants;
    }

    /// <summary>The variant list of a schematic or board, made only when there are variants or the file had the element.</summary>
    public static void WriteDefs(XElement container, IReadOnlyList<string> names, string current, Func<XElement> create)
    {
        var existing = container.Element("variantdefs");
        var (had, hadCurrent) = ReadDefs(container);
        if (had.SequenceEqual(names) && hadCurrent == current)
            return;
        if (existing is null)
        {
            if (names.Count == 0)
                return;
            existing = create();
        }
        existing.RemoveNodes();
        foreach (var name in names)
            existing.Add(new XElement("variantdef", new XAttribute("name", name), name == current ? new XAttribute("current", "yes") : null));
    }

    public static XElement Element(string name, PartVariant v) => new("variant",
        new XAttribute("name", name),
        v.Populate ? null : new XAttribute("populate", "no"),
        v.Value is null ? null : new XAttribute("value", v.Value),
        v.Technology is null ? null : new XAttribute("technology", v.Technology));

    /// <summary>A part's variant children as the part has them, after its attributes; untouched when they already match.</summary>
    public static void WritePart(XElement part, IReadOnlyDictionary<string, PartVariant> variants, IReadOnlyList<string> order)
    {
        var existing = part.Elements("variant").ToList();
        var wanted = variants.OrderBy(v => order.ToList().IndexOf(v.Key) is var i && i < 0 ? int.MaxValue : i).ThenBy(v => v.Key, StringComparer.Ordinal).ToList();
        var have = ReadPart(part);
        if (have.Count == variants.Count && have.All(h => variants.TryGetValue(h.Key, out var v) && v == h.Value))
            return;
        foreach (var e in existing)
            e.Remove();
        var after = part.Elements("attribute").LastOrDefault();
        var fresh = wanted.Select(v => Element(v.Key, v.Value)).ToList();
        if (after is not null)
            after.AddAfterSelf(fresh);
        else if (part.Elements().FirstOrDefault() is { } first)
            first.AddBeforeSelf(fresh);
        else
            part.Add(fresh);
    }
}
