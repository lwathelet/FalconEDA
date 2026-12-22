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
        VariantXml.WriteDefs(xml, board.Variants, board.CurrentVariant,
            () => Child(xml, "variantdefs", before: "classes", "designrules", "autorouter", "elements", "signals"));
        WriteElements(Child(xml, "elements", before: "signals"), board);
        WriteSignals(Child(xml, "signals", before: null), board);
        WriteErrors(xml, board);
        WriteRules(xml, board.Rules);
        SymbolWriter.WritePlain(Child(xml, "plain", before: "libraries", "attributes", "elements", "signals"), board.Plain, board.Holes);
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
            // A part brought back after its entry was taken out of the file (saved in between): the entry goes back.
            if (element.Source is XElement detached && detached.Parent is null)
                elements.Add(detached);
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
            if (((string?)e.Attribute("smashed") == "yes") != element.Smashed)
                e.SetAttributeValue("smashed", element.Smashed ? "yes" : null);
            if (((string?)e.Attribute("populate") != "no") != element.Populate)
                e.SetAttributeValue("populate", element.Populate ? null : "no");
            // Placed name and value texts no longer there (unsmashed) go; new ones (smashed here) are added.
            foreach (var child in e.Elements("attribute").Where(c => c.Attribute("x") is not null && (string?)c.Attribute("name") is "NAME" or "VALUE"
                && !element.Attributes.Any(a => a.Name == (string?)c.Attribute("name") && a.Position is not null)).ToList())
                child.Remove();
            // A text may be shown twice (NAME on two layers): same-named ones are matched in order.
            var children = e.Elements("attribute").GroupBy(c => (string?)c.Attribute("name") ?? "").ToDictionary(g => g.Key, g => new Queue<XElement>(g));
            foreach (var attribute in element.Attributes)
            {
                var child = children.TryGetValue(attribute.Name, out var queue) && queue.Count > 0 ? queue.Dequeue() : null;
                if (child is null && attribute.Position is { } at)
                {
                    child = new XElement("attribute", new XAttribute("name", attribute.Name), new XAttribute("x", Number(at.X)), new XAttribute("y", Number(at.Y)),
                        new XAttribute("size", Number(attribute.Size)), new XAttribute("layer", attribute.Layer.ToString(CultureInfo.InvariantCulture)));
                    if (attribute.Font != "proportional")
                        child.Add(new XAttribute("font", attribute.Font));
                    if (attribute.Ratio != 8)
                        child.Add(new XAttribute("ratio", attribute.Ratio));
                    if (attribute.Rotation != default)
                        child.Add(new XAttribute("rot", attribute.Rotation.ToString()));
                    e.Add(child);
                    continue;
                }
                if (child is null)
                    continue;
                SetNumber(child, "size", attribute.Size);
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
            if (signal.Source is XElement detachedSignal && detachedSignal.Parent is null)
                signals.Add(detachedSignal);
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
            // A pad listed more than once (some files have it twice) stays so, as many times as the signal has it.
            var wanted = new Dictionary<(string, string), int>();
            foreach (var contact in signal.Contacts)
                wanted[contact] = wanted.GetValueOrDefault(contact) + 1;
            foreach (var contact in s.Elements("contactref").ToList())
            {
                var key = ((string?)contact.Attribute("element") ?? "", (string?)contact.Attribute("pad") ?? "");
                if (wanted.GetValueOrDefault(key) > 0)
                    wanted[key]--;
                else
                    contact.Remove();
            }
            foreach (var (element, pad) in wanted.SelectMany(x => Enumerable.Repeat(x.Key, x.Value)))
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

    // The design rules: only the values, name and descriptions that changed are written.
    private static void WriteRules(XElement board, DesignRules rules)
    {
        var xml = board.Element("designrules");
        if (xml is null)
        {
            if (rules.Values.Count == 0 && rules.Name.Length == 0)
                return;
            xml = new XElement("designrules", new XAttribute("name", rules.Name));
            var next = new[] { "autorouter", "elements", "signals" }.Select(n => board.Element(n)).FirstOrDefault(e => e is not null);
            if (next is not null)
                next.AddBeforeSelf(xml);
            else
                board.Add(xml);
        }
        if (xml.Attribute("name") is not null || rules.Name.Length > 0)
            SetText(xml, "name", rules.Name);
        var descriptions = xml.Elements("description").ToList();
        foreach (var (language, text) in rules.Descriptions)
        {
            var have = descriptions.FirstOrDefault(d => ((string?)d.Attribute("language") ?? "en") == language);
            if (have is null)
            {
                var made = new XElement("description", new XAttribute("language", language), text);
                if (descriptions.LastOrDefault() is { } last)
                    last.AddAfterSelf(made);
                else
                    xml.AddFirst(made);
                descriptions.Add(made);
            }
            else if (have.Value != text)
                have.Value = text;
        }
        foreach (var gone in descriptions.Where(d => !rules.Descriptions.ContainsKey((string?)d.Attribute("language") ?? "en")).ToList())
            gone.Remove();
        var parameters = xml.Elements("param").ToList();
        foreach (var (name, value) in rules.Values)
        {
            var have = parameters.FirstOrDefault(p => (string?)p.Attribute("name") == name);
            if (have is null)
            {
                var made = new XElement("param", new XAttribute("name", name), new XAttribute("value", value));
                if (parameters.LastOrDefault() is { } last)
                    last.AddAfterSelf(made);
                else
                    xml.Add(made);
                parameters.Add(made);
            }
            else
                SetText(have, "value", value);
        }
    }

    // The approved DRC findings, rewritten only when they changed.
    private static void WriteErrors(XElement board, Board model)
    {
        var errors = board.Element("errors");
        var have = errors?.Elements("approved").Select(a => (string?)a.Attribute("hash") ?? "").ToList() ?? [];
        if (have.SequenceEqual(model.ApprovedErrors))
            return;
        if (model.ApprovedErrors.Count == 0)
        {
            errors?.Remove();
            return;
        }
        if (errors is null)
        {
            errors = new XElement("errors");
            board.Add(errors);
        }
        errors.RemoveNodes();
        foreach (var hash in model.ApprovedErrors)
            errors.Add(new XElement("approved", new XAttribute("hash", hash)));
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
