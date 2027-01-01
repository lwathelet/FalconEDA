using System.Globalization;
using System.Xml.Linq;

namespace FalconEDA.IO;

/// <summary>A gate of a device set: the symbol it places, where it sits in the device editor, how it is added.</summary>
public sealed record GateInfo(string Name, string Symbol, double X, double Y, int SwapLevel, string AddLevel);

/// <summary>A pin connected to one or more pads (Eagle writes several pads separated by spaces).</summary>
public sealed record ConnectInfo(string Gate, string Pin, string Pads);

/// <summary>An attribute of a technology; a constant one cannot be changed in a schematic.</summary>
public sealed record TechnologyAttribute(string Name, string Value, bool Constant);

public sealed record TechnologyInfo(string Name, IReadOnlyList<TechnologyAttribute> Attributes);

/// <summary>A package variant of a device set (Eagle's &lt;device&gt;): its package, connections and technologies.</summary>
public sealed record VariantInfo(string Name, string Package, IReadOnlyList<ConnectInfo> Connects, IReadOnlyList<TechnologyInfo> Technologies);

public sealed record DeviceSetInfo(string Name, string Prefix, bool UserValue, IReadOnlyList<GateInfo> Gates, IReadOnlyList<VariantInfo> Variants);

/// <summary>
/// The device editor's changes to a device set: gates, package variants, pin-to-pad connections, technologies
/// with their attributes, prefix and value. Each one is made in the library's XML and can be undone.
/// </summary>
public sealed partial class LibraryDocument
{
    public static readonly string[] AddLevels = ["next", "must", "always", "can", "request"];

    private XElement DeviceSetElement(string name) =>
        Find(Library, LibraryKind.DeviceSet, name) ?? throw new InvalidOperationException($"There is no device {name}.");

    private static string Attr(XElement e, string name, string fallback = "") => (string?)e.Attribute(name) ?? fallback;

    private static double Number(XElement e, string name) =>
        double.TryParse(Attr(e, name, "0"), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static string N(double v) => (Math.Round(v, 6) + 0.0).ToString("0.######", CultureInfo.InvariantCulture);

    public DeviceSetInfo DeviceSet(string name)
    {
        var ds = DeviceSetElement(name);
        var gates = (ds.Element("gates")?.Elements("gate") ?? []).Select(g => new GateInfo(
            Attr(g, "name"), Attr(g, "symbol"), Number(g, "x"), Number(g, "y"),
            int.TryParse(Attr(g, "swaplevel", "0"), out var swap) ? swap : 0, Attr(g, "addlevel", "next"))).ToList();
        var variants = (ds.Element("devices")?.Elements("device") ?? []).Select(d => new VariantInfo(
            Attr(d, "name"), Attr(d, "package"),
            (d.Element("connects")?.Elements("connect") ?? []).Select(c => new ConnectInfo(Attr(c, "gate"), Attr(c, "pin"), Attr(c, "pad"))).ToList(),
            (d.Element("technologies")?.Elements("technology") ?? []).Select(t => new TechnologyInfo(Attr(t, "name"),
                t.Elements("attribute").Select(a => new TechnologyAttribute(Attr(a, "name"), EagleXml.Unprotect(Attr(a, "value")), Attr(a, "constant", "yes") != "no")).ToList())).ToList()))
            .ToList();
        return new DeviceSetInfo(name, Attr(ds, "prefix"), Attr(ds, "uservalue", "no") == "yes", gates, variants);
    }

    /// <summary>A new device set with no gates or variants yet.</summary>
    public void AddDeviceSet(string name)
    {
        name = name.Trim();
        if (name.Length == 0 || Contains(LibraryKind.DeviceSet, name))
            throw new InvalidOperationException($"There is already a device named {name}.");
        Checkpoint();
        InsertSorted(Library, LibraryKind.DeviceSet, new XElement("deviceset", new XAttribute("name", name),
            new XElement("gates"), new XElement("devices")));
    }

    public void SetPrefix(string deviceSet, string prefix)
    {
        var ds = DeviceSetElement(deviceSet);
        prefix = prefix.Trim();
        if (Attr(ds, "prefix") == prefix)
            return;
        Checkpoint();
        ds.SetAttributeValue("prefix", prefix.Length == 0 ? null : prefix);
    }

    /// <summary>Value On: the value is typed in the schematic (a resistor); Off: the device name is the value.</summary>
    public void SetUserValue(string deviceSet, bool on)
    {
        var ds = DeviceSetElement(deviceSet);
        if ((Attr(ds, "uservalue", "no") == "yes") == on)
            return;
        Checkpoint();
        ds.SetAttributeValue("uservalue", on ? "yes" : null);
    }

    // ---- Gates ----

    /// <summary>The next gate name: G$1, G$2..., as Eagle names them.</summary>
    public string NextGateName(string deviceSet)
    {
        var used = DeviceSet(deviceSet).Gates.Select(g => g.Name).ToHashSet();
        for (var i = 1; ; i++)
        {
            if (!used.Contains($"G${i}"))
                return $"G${i}";
        }
    }

    /// <summary>Adds a gate placing <paramref name="symbol"/>; placed to the right of the gates already there.</summary>
    public string AddGate(string deviceSet, string symbol, string? name = null)
    {
        if (!Contains(LibraryKind.Symbol, symbol))
            throw new InvalidOperationException($"There is no symbol {symbol}.");
        var info = DeviceSet(deviceSet);
        name = string.IsNullOrWhiteSpace(name) ? NextGateName(deviceSet) : name.Trim();
        if (info.Gates.Any(g => g.Name == name))
            throw new InvalidOperationException($"There is already a gate {name}.");
        var x = info.Gates.Count == 0 ? 0 : info.Gates.Max(g => g.X) + 25.4;
        Checkpoint();
        var gates = GetOrAdd(DeviceSetElement(deviceSet), "gates", "description");
        gates.Add(new XElement("gate", new XAttribute("name", name), new XAttribute("symbol", symbol), new XAttribute("x", N(x)), new XAttribute("y", "0")));
        return name;
    }

    /// <summary>Removes a gate and its pins' connections in every variant.</summary>
    public void RemoveGate(string deviceSet, string gate)
    {
        var ds = DeviceSetElement(deviceSet);
        if (ds.Element("gates")?.Elements("gate").FirstOrDefault(g => Attr(g, "name") == gate) is not { } element)
            return;
        Checkpoint();
        element.Remove();
        ds.Descendants("connect").Where(c => Attr(c, "gate") == gate).Remove();
    }

    /// <summary>Renames a gate, in its connections too.</summary>
    public void RenameGate(string deviceSet, string gate, string newName)
    {
        newName = newName.Trim();
        var ds = DeviceSetElement(deviceSet);
        if (newName.Length == 0 || newName == gate)
            return;
        if (ds.Element("gates")?.Elements("gate").Any(g => Attr(g, "name") == newName) == true)
            throw new InvalidOperationException($"There is already a gate {newName}.");
        Checkpoint();
        foreach (var g in ds.Descendants("gate").Where(g => Attr(g, "name") == gate))
            g.SetAttributeValue("name", newName);
        foreach (var c in ds.Descendants("connect").Where(c => Attr(c, "gate") == gate))
            c.SetAttributeValue("gate", newName);
    }

    /// <summary>Changes a gate's position (mm), swap level and add level; values left null stay.</summary>
    public void ChangeGate(string deviceSet, string gate, double? x = null, double? y = null, int? swapLevel = null, string? addLevel = null)
    {
        var element = DeviceSetElement(deviceSet).Element("gates")?.Elements("gate").FirstOrDefault(g => Attr(g, "name") == gate)
            ?? throw new InvalidOperationException($"There is no gate {gate}.");
        var changes = new List<(string Name, string? Value)>();
        if (x is { } nx && Math.Abs(Number(element, "x") - nx) > 1e-9) changes.Add(("x", N(nx)));
        if (y is { } ny && Math.Abs(Number(element, "y") - ny) > 1e-9) changes.Add(("y", N(ny)));
        if (swapLevel is { } s && Attr(element, "swaplevel", "0") != s.ToString(CultureInfo.InvariantCulture))
            changes.Add(("swaplevel", s == 0 ? null : s.ToString(CultureInfo.InvariantCulture)));
        if (addLevel is { } a && Attr(element, "addlevel", "next") != a)
            changes.Add(("addlevel", a == "next" ? null : a));
        if (changes.Count == 0)
            return;
        Checkpoint();
        foreach (var (name, value) in changes)
            element.SetAttributeValue(name, value);
    }

    // ---- Package variants ----

    private XElement VariantElement(string deviceSet, string variant) =>
        DeviceSetElement(deviceSet).Element("devices")?.Elements("device").FirstOrDefault(d => Attr(d, "name") == variant)
        ?? throw new InvalidOperationException($"There is no package variant '{variant}'.");

    /// <summary>
    /// Adds a package variant using <paramref name="package"/>. It gets the technologies the other variants have
    /// (with their attributes), so values stay available, and no connections yet.
    /// </summary>
    public void AddVariant(string deviceSet, string package, string variant)
    {
        if (!Contains(LibraryKind.Package, package))
            throw new InvalidOperationException($"There is no package {package}.");
        var ds = DeviceSetElement(deviceSet);
        var devices = ds.Element("devices");
        if (devices?.Elements("device").Any(d => Attr(d, "name") == variant) == true)
            throw new InvalidOperationException($"There is already a variant '{variant}'.");
        Checkpoint();
        devices = GetOrAdd(ds, "devices", "description", "gates");
        var technologies = devices.Elements("device").FirstOrDefault()?.Element("technologies") is { } existing
            ? new XElement(existing)
            : new XElement("technologies", new XElement("technology", new XAttribute("name", "")));
        // The PACKAGE attribute some libraries keep follows the package.
        foreach (var attribute in technologies.Descendants("attribute").Where(a => Attr(a, "name").Equals("PACKAGE", StringComparison.OrdinalIgnoreCase)))
            attribute.SetAttributeValue("value", package);
        devices.Add(new XElement("device", new XAttribute("name", variant), new XAttribute("package", package),
            new XElement("connects"), technologies));
    }

    public void RemoveVariant(string deviceSet, string variant)
    {
        var element = VariantElement(deviceSet, variant);
        Checkpoint();
        element.Remove();
    }

    public void RenameVariant(string deviceSet, string variant, string newName)
    {
        var element = VariantElement(deviceSet, variant);
        if (newName == variant)
            return;
        if (DeviceSet(deviceSet).Variants.Any(v => v.Name == newName))
            throw new InvalidOperationException($"There is already a variant '{newName}'.");
        Checkpoint();
        element.SetAttributeValue("name", newName);
    }

    /// <summary>Replaces a variant's connections (Eagle's CONNECT): pins with the pads they go to.</summary>
    public void SetConnects(string deviceSet, string variant, IEnumerable<ConnectInfo> connects)
    {
        var element = VariantElement(deviceSet, variant);
        var wanted = connects.Where(c => c.Pads.Trim().Length > 0).ToList();
        var current = (element.Element("connects")?.Elements("connect") ?? []).ToList();
        if (current.Count == wanted.Count && current.Zip(wanted).All(p => Attr(p.First, "gate") == p.Second.Gate && Attr(p.First, "pin") == p.Second.Pin && Attr(p.First, "pad") == p.Second.Pads))
            return;
        Checkpoint();
        var container = GetOrAdd(element, "connects");
        // Connections that stay keep their XML (a route="any", say); the others go or are added.
        var keep = new List<XElement>();
        foreach (var c in wanted)
        {
            var existing = current.FirstOrDefault(e => Attr(e, "gate") == c.Gate && Attr(e, "pin") == c.Pin);
            if (existing is not null)
            {
                if (Attr(existing, "pad") != c.Pads)
                    existing.SetAttributeValue("pad", c.Pads);
                keep.Add(existing);
            }
            else
            {
                keep.Add(new XElement("connect", new XAttribute("gate", c.Gate), new XAttribute("pin", c.Pin), new XAttribute("pad", c.Pads)));
            }
        }
        container.RemoveNodes();
        container.Add(keep);
    }

    // ---- Technologies ----

    /// <summary>Adds a technology to the variants (all of them when <paramref name="variants"/> is null), with the attributes the first technology has, empty.</summary>
    public void AddTechnology(string deviceSet, string name, IEnumerable<string>? variants = null)
    {
        // Technology names are always in capitals, as Eagle keeps them.
        name = name.ToUpperInvariant();
        var targets = Targets(deviceSet, variants).Where(d => !(d.Element("technologies")?.Elements("technology").Any(t => Attr(t, "name") == name) ?? false)).ToList();
        if (targets.Count == 0)
            throw new InvalidOperationException($"The technology '{name}' is already there.");
        Checkpoint();
        foreach (var device in targets)
        {
            var technologies = GetOrAdd(device, "technologies", "connects", "package3dinstances");
            var template = technologies.Elements("technology").FirstOrDefault();
            var technology = new XElement("technology", new XAttribute("name", name));
            foreach (var attribute in template?.Elements("attribute") ?? [])
            {
                var copy = new XElement(attribute);
                if (!Attr(copy, "name").Equals("PACKAGE", StringComparison.OrdinalIgnoreCase))
                    copy.SetAttributeValue("value", "");
                technology.Add(copy);
            }
            var next = technologies.Elements("technology").FirstOrDefault(t => string.CompareOrdinal(Attr(t, "name"), name) > 0);
            if (next is null)
                technologies.Add(technology);
            else
                next.AddBeforeSelf(technology);
        }
    }

    public void RemoveTechnology(string deviceSet, string name, IEnumerable<string>? variants = null)
    {
        var elements = Targets(deviceSet, variants).SelectMany(d => d.Element("technologies")?.Elements("technology") ?? []).Where(t => Attr(t, "name") == name).ToList();
        if (elements.Count == 0)
            return;
        Checkpoint();
        elements.Remove();
    }

    /// <summary>Replaces the attributes of one technology of one variant. Unchanged attributes keep their XML.</summary>
    public void SetTechnologyAttributes(string deviceSet, string variant, string technology, IReadOnlyList<TechnologyAttribute> attributes)
    {
        var element = VariantElement(deviceSet, variant).Element("technologies")?.Elements("technology").FirstOrDefault(t => Attr(t, "name") == technology)
            ?? throw new InvalidOperationException($"There is no technology '{technology}'.");
        var current = element.Elements("attribute").ToList();
        bool Same(XElement e, TechnologyAttribute a) =>
            Attr(e, "name") == a.Name && EagleXml.Unprotect(Attr(e, "value")) == a.Value && (Attr(e, "constant", "yes") != "no") == a.Constant;
        if (current.Count == attributes.Count && current.Zip(attributes).All(p => Same(p.First, p.Second)))
            return;
        Checkpoint();
        var kept = attributes.Select(a => current.FirstOrDefault(e => Same(e, a))
            ?? new XElement("attribute", new XAttribute("name", a.Name), new XAttribute("value", a.Value), a.Constant ? null : new XAttribute("constant", "no"))).ToList();
        element.RemoveNodes();
        element.Add(kept);
    }

    private IEnumerable<XElement> Targets(string deviceSet, IEnumerable<string>? variants)
    {
        var names = variants?.ToHashSet();
        return (DeviceSetElement(deviceSet).Element("devices")?.Elements("device") ?? []).Where(d => names is null || names.Contains(Attr(d, "name")));
    }
}
