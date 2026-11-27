using System.Globalization;
using System.Xml.Linq;
using FalconEDA.Core;

namespace FalconEDA.IO;

/// <summary>
/// Writes an edited board back into the XML it was read from: each element's name, value, package, place,
/// orientation and smashed texts; elements and signals added or removed (by the schematic's forward annotation);
/// packages the board's libraries did not have; and each signal's pads, tracks and vias. Only what changed is
/// touched, so the rest stays as Eagle wrote it.
/// </summary>
public static class EagleBoardWriter
{
    public static void Update(XDocument document, Board board)
    {
        var xml = document.Root?.Element("drawing")?.Element("board") ?? throw new InvalidDataException("Not an Eagle board.");
        WriteLibraries(Child(xml, "libraries", before: "attributes", "variantdefs", "classes", "designrules", "autorouter", "elements", "signals"), board);
        WriteElements(Child(xml, "elements", before: "signals"), board);
        WriteSignals(Child(xml, "signals", before: null), board);
    }

    // A child of <board>, made in Eagle's order when the file has none.
    private static XElement Child(XElement board, string name, string? before, params string[] more)
    {
        if (board.Element(name) is { } have)
            return have;
        var made = new XElement(name);
        var next = new[] { before }.Concat(more).Where(n => n is not null).Select(n => board.Element(n!)).FirstOrDefault(e => e is not null);
        if (next is not null)
            next.AddBeforeSelf(made);
        else
            board.Add(made);
        return made;
    }

    private static void WriteLibraries(XElement libraries, Board board)
    {
        foreach (var library in board.Libraries.Values)
        {
            var xml = libraries.Elements("library").FirstOrDefault(l => (string?)l.Attribute("name") == library.Name && ((string?)l.Attribute("urn") ?? "") == library.Urn);
            foreach (var package in library.Packages.Values)
            {
                if (xml?.Element("packages")?.Elements("package").Any(p => (string?)p.Attribute("name") == package.Name) == true)
                    continue;
                if (package.Source is not XElement source)
                    continue;
                if (xml is null)
                {
                    xml = new XElement("library", new XAttribute("name", library.Name), library.Urn.Length > 0 ? new XAttribute("urn", library.Urn) : null);
                    libraries.Add(xml);
                }
                var packages = xml.Element("packages");
                if (packages is null)
                {
                    packages = new XElement("packages");
                    if (xml.Element("description") is { } description)
                        description.AddAfterSelf(packages);
                    else
                        xml.AddFirst(packages);
                }
                packages.Add(new XElement(source));
            }
        }
    }

    private static void WriteElements(XElement elements, Board board)
    {
        var kept = board.Elements.Values.Select(e => e.Source).OfType<XElement>().ToHashSet();
        foreach (var gone in elements.Elements("element").Where(e => !kept.Contains(e)).ToList())
            gone.Remove();

        foreach (var element in board.Elements.Values)
        {
            var library = board.Libraries.GetValueOrDefault(element.LibraryKey);
            if (element.Source is not XElement e)
            {
                e = new XElement("element", new XAttribute("name", element.Name), new XAttribute("library", library?.Name ?? element.LibraryKey),
                    library is { Urn.Length: > 0 } ? new XAttribute("library_urn", library.Urn) : null,
                    new XAttribute("package", element.Package), new XAttribute("value", element.Value),
                    new XAttribute("x", Number(element.Position.X)), new XAttribute("y", Number(element.Position.Y)),
                    element.Rotation == default ? null : new XAttribute("rot", element.Rotation.ToString()));
                elements.Add(e);
                element.Source = e;
                continue;
            }
            SetText(e, "name", element.Name);
            SetText(e, "value", element.Value);
            SetText(e, "package", element.Package);
            if (library is not null)
            {
                SetText(e, "library", library.Name);
                if (((string?)e.Attribute("library_urn") ?? "") != library.Urn)
                    e.SetAttributeValue("library_urn", library.Urn.Length > 0 ? library.Urn : null);
            }
            SetNumber(e, "x", element.Position.X);
            SetNumber(e, "y", element.Position.Y);
            SetRotation(e, element.Rotation);
            foreach (var attribute in element.Attributes)
            {
                if (e.Elements("attribute").FirstOrDefault(a => (string?)a.Attribute("name") == attribute.Name) is not { } child)
                    continue;
                if (attribute.Position is { } p && child.Attribute("x") is not null)
                {
                    SetNumber(child, "x", p.X);
                    SetNumber(child, "y", p.Y);
                }
                SetRotation(child, attribute.Rotation);
                if ((string?)child.Attribute("layer") is { } layer && layer != attribute.Layer.ToString(CultureInfo.InvariantCulture))
                    child.SetAttributeValue("layer", attribute.Layer.ToString(CultureInfo.InvariantCulture));
            }
        }
    }

    private static void WriteSignals(XElement signals, Board board)
    {
        var kept = board.Signals.Select(s => s.Source).OfType<XElement>().ToHashSet();
        foreach (var gone in signals.Elements("signal").Where(s => !kept.Contains(s)).ToList())
            gone.Remove();

        foreach (var signal in board.Signals)
        {
            if (signal.Source is not XElement s)
            {
                s = new XElement("signal", new XAttribute("name", signal.Name), signal.Class != 0 ? new XAttribute("class", signal.Class) : null);
                signals.Add(s);
                signal.Source = s;
            }
            SetText(s, "name", signal.Name);
            var netClass = signal.Class.ToString(CultureInfo.InvariantCulture);
            if (((string?)s.Attribute("class") ?? "0") != netClass)
                s.SetAttributeValue("class", signal.Class == 0 ? null : netClass);

            // Pads: those still on the signal keep their element (and its route attributes); new ones follow them.
            var wanted = signal.Contacts.ToHashSet();
            var present = new HashSet<(string, string)>();
            foreach (var contact in s.Elements("contactref").ToList())
            {
                var key = ((string?)contact.Attribute("element") ?? "", (string?)contact.Attribute("pad") ?? "");
                if (!wanted.Contains(key) || !present.Add(key))
                    contact.Remove();
            }
            foreach (var (element, pad) in signal.Contacts.Where(c => !present.Contains(c)))
            {
                var fresh = new XElement("contactref", new XAttribute("element", element), new XAttribute("pad", pad));
                if (s.Elements("contactref").LastOrDefault() is { } last)
                    last.AddAfterSelf(fresh);
                else
                    s.AddFirst(fresh);
            }
            SymbolWriter.WriteSignal(s, signal.Wires, signal.Vias, signal.Polygons);
        }
    }

    private static string Number(double value) => (Math.Round(value, 6) + 0.0).ToString("0.######", CultureInfo.InvariantCulture);

    private static void SetText(XElement element, string name, string value)
    {
        if ((string?)element.Attribute(name) is { } have && EagleXml.Unprotect(have) == value)
            return;
        element.SetAttributeValue(name, value);
    }

    private static void SetNumber(XElement element, string name, double value)
    {
        if ((string?)element.Attribute(name) is { } text
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var old)
            && Math.Abs(old - value) < 1e-6)
            return;
        element.SetAttributeValue(name, Number(value));
    }

    private static void SetRotation(XElement element, Rotation rotation)
    {
        if (Rotation.Parse((string?)element.Attribute("rot")) == rotation)
            return;
        element.SetAttributeValue("rot", rotation == default ? null : rotation.ToString());
    }
}
