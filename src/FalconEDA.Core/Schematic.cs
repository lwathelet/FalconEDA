namespace FalconEDA.Core;

public sealed partial class Schematic
{
    public string Name { get; set; } = "untitled";
    public DateTime LastModified { get; set; } = DateTime.Now;

    public List<Layer> Layers { get; } = new();

    /// <summary>
    /// Approved ERC findings, as in the file's &lt;errors&gt; section: Eagle's own entries are kept as they are,
    /// FalconEDA's are "FalconEDA," followed by the finding's text.
    /// </summary>
    public List<string> ApprovedErc { get; } = new();

    /// <summary>The schematic's description as stored in the file (may hold HTML); DESCRIPTION edits it.</summary>
    public string Description { get; set; } = "";

    /// <summary>A description without its HTML tags, for showing.</summary>
    public static string PlainDescription(string description) =>
        System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(description, "<[^>]*>", "")).Trim();

    /// <summary>True when a part changed (its value, DNP, BOM) without anything on a sheet changing.</summary>
    public bool PartsModified { get; set; }

    /// <summary>Libraries by <see cref="Library.Key"/>.</summary>
    public Dictionary<string, Library> Libraries { get; } = new();
    public Dictionary<string, Part> Parts { get; } = new();

    /// <summary>Global attributes, used by text placeholders such as &gt;AUTHOR.</summary>
    public Dictionary<string, string> Attributes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<Sheet> Sheets { get; } = new();

    /// <summary>The net classes; every schematic has at least class 0, "default".</summary>
    public List<NetClass> NetClasses { get; } = [new NetClass(0, "default")];

    public static Schematic CreateNew()
    {
        var schematic = new Schematic();
        schematic.Layers.AddRange(DefaultLayers());
        schematic.AddSheet();
        return schematic;
    }

    /// <summary>The layers a schematic is drawn on, 90 Modules to 97 Info; the only ones shown in the layer lists.</summary>
    /// <summary>The attributes a part gets from its device and technology in the library (VAL, MNF...), if found.</summary>
    public IReadOnlyDictionary<string, string> TechnologyAttributes(Part part) =>
        Libraries.TryGetValue(part.LibraryKey, out var library)
        && library.DeviceSets.TryGetValue(part.DeviceSet, out var deviceSet)
        && deviceSet.Devices.TryGetValue(part.Device, out var device)
        && device.Technologies.TryGetValue(TechnologyOf(part), out var attributes)
            ? attributes
            : new Dictionary<string, string>();

    public static bool IsSchematicLayer(Layer layer) => layer.Number is >= 90 and <= 97;

    /// <summary>
    /// The layers of a new schematic: Eagle's standard set, the board layers 1 to 52 (hidden, kept so a board made
    /// from it has them) and the schematic layers 88 to 99, with Eagle's colours and fill patterns.
    /// </summary>
    public static IEnumerable<Layer> DefaultLayers() => new[]
    {
        new Layer { Number = 1, Name = "Top", Color = 4, Fill = 1, Visible = false },
        new Layer { Number = 2, Name = "Route2", Color = 1, Fill = 3, Visible = false },
        new Layer { Number = 3, Name = "Route3", Color = 4, Fill = 3, Visible = false },
        new Layer { Number = 4, Name = "Route4", Color = 1, Fill = 4, Visible = false },
        new Layer { Number = 5, Name = "Route5", Color = 4, Fill = 4, Visible = false },
        new Layer { Number = 6, Name = "Route6", Color = 1, Fill = 8, Visible = false },
        new Layer { Number = 7, Name = "Route7", Color = 4, Fill = 8, Visible = false },
        new Layer { Number = 8, Name = "Route8", Color = 1, Fill = 2, Visible = false },
        new Layer { Number = 9, Name = "Route9", Color = 4, Fill = 2, Visible = false },
        new Layer { Number = 10, Name = "Route10", Color = 1, Fill = 7, Visible = false },
        new Layer { Number = 11, Name = "Route11", Color = 4, Fill = 7, Visible = false },
        new Layer { Number = 12, Name = "Route12", Color = 1, Fill = 5, Visible = false },
        new Layer { Number = 13, Name = "Route13", Color = 4, Fill = 5, Visible = false },
        new Layer { Number = 14, Name = "Route14", Color = 1, Fill = 6, Visible = false },
        new Layer { Number = 15, Name = "Route15", Color = 4, Fill = 6, Visible = false },
        new Layer { Number = 16, Name = "Bottom", Color = 1, Fill = 1, Visible = false },
        new Layer { Number = 17, Name = "Pads", Color = 2, Fill = 1, Visible = false },
        new Layer { Number = 18, Name = "Vias", Color = 2, Fill = 1, Visible = false },
        new Layer { Number = 19, Name = "Unrouted", Color = 6, Fill = 1, Visible = false },
        new Layer { Number = 20, Name = "Dimension", Color = 15, Fill = 1, Visible = false },
        new Layer { Number = 21, Name = "tPlace", Color = 7, Fill = 1, Visible = false },
        new Layer { Number = 22, Name = "bPlace", Color = 7, Fill = 1, Visible = false },
        new Layer { Number = 23, Name = "tOrigins", Color = 15, Fill = 1, Visible = false },
        new Layer { Number = 24, Name = "bOrigins", Color = 15, Fill = 1, Visible = false },
        new Layer { Number = 25, Name = "tNames", Color = 7, Fill = 1, Visible = false },
        new Layer { Number = 26, Name = "bNames", Color = 7, Fill = 1, Visible = false },
        new Layer { Number = 27, Name = "tValues", Color = 7, Fill = 1, Visible = false },
        new Layer { Number = 28, Name = "bValues", Color = 7, Fill = 1, Visible = false },
        new Layer { Number = 29, Name = "tStop", Color = 7, Fill = 3, Visible = false },
        new Layer { Number = 30, Name = "bStop", Color = 7, Fill = 6, Visible = false },
        new Layer { Number = 31, Name = "tCream", Color = 7, Fill = 4, Visible = false },
        new Layer { Number = 32, Name = "bCream", Color = 7, Fill = 5, Visible = false },
        new Layer { Number = 33, Name = "tFinish", Color = 6, Fill = 3, Visible = false },
        new Layer { Number = 34, Name = "bFinish", Color = 6, Fill = 6, Visible = false },
        new Layer { Number = 35, Name = "tGlue", Color = 7, Fill = 4, Visible = false },
        new Layer { Number = 36, Name = "bGlue", Color = 7, Fill = 5, Visible = false },
        new Layer { Number = 37, Name = "tTest", Color = 7, Fill = 1, Visible = false },
        new Layer { Number = 38, Name = "bTest", Color = 7, Fill = 1, Visible = false },
        new Layer { Number = 39, Name = "tKeepout", Color = 4, Fill = 11, Visible = false },
        new Layer { Number = 40, Name = "bKeepout", Color = 1, Fill = 11, Visible = false },
        new Layer { Number = 41, Name = "tRestrict", Color = 4, Fill = 10, Visible = false },
        new Layer { Number = 42, Name = "bRestrict", Color = 1, Fill = 10, Visible = false },
        new Layer { Number = 43, Name = "vRestrict", Color = 2, Fill = 10, Visible = false },
        new Layer { Number = 44, Name = "Drills", Color = 7, Fill = 1, Visible = false },
        new Layer { Number = 45, Name = "Holes", Color = 7, Fill = 1, Visible = false },
        new Layer { Number = 46, Name = "Milling", Color = 3, Fill = 1, Visible = false },
        new Layer { Number = 47, Name = "Measures", Color = 7, Fill = 1, Visible = false },
        new Layer { Number = 48, Name = "Document", Color = 7, Fill = 1, Visible = false },
        new Layer { Number = 49, Name = "Reference", Color = 7, Fill = 1, Visible = false },
        new Layer { Number = 50, Name = "dxf", Color = 7, Fill = 1, Visible = false },
        new Layer { Number = 51, Name = "tDocu", Color = 7, Fill = 1, Visible = false },
        new Layer { Number = 52, Name = "bDocu", Color = 7, Fill = 1, Visible = false },
        new Layer { Number = 88, Name = "SimResults", Color = 9 },
        new Layer { Number = 89, Name = "SimProbes", Color = 9 },
        new Layer { Number = 90, Name = "Modules", Color = 5 },
        new Layer { Number = 91, Name = "Nets", Color = 2 },
        new Layer { Number = 92, Name = "Busses", Color = 1 },
        new Layer { Number = 93, Name = "Pins", Color = 2, Visible = false },
        new Layer { Number = 94, Name = "Symbols", Color = 4 },
        new Layer { Number = 95, Name = "Names", Color = 7 },
        new Layer { Number = 96, Name = "Values", Color = 7 },
        new Layer { Number = 97, Name = "Info", Color = 7 },
        new Layer { Number = 98, Name = "Guide", Color = 6 },
        new Layer { Number = 99, Name = "SpiceOrder", Color = 7 },
    };

    public Sheet AddSheet()
    {
        var sheet = new Sheet(this);
        Sheets.Add(sheet);
        return sheet;
    }

    /// <summary>
    /// Removes a sheet with everything on it, as Eagle's REMOVE .s2. Parts that were only on that sheet go too;
    /// a part with gates on other sheets stays. The last sheet cannot be removed.
    /// </summary>
    public void RemoveSheet(int index)
    {
        if (Sheets.Count <= 1)
            throw new InvalidOperationException("A schematic needs at least one sheet.");
        var removed = Sheets[index];
        Sheets.RemoveAt(index);
        var stillUsed = Sheets.SelectMany(s => s.Instances).Select(i => i.Part).ToHashSet();
        foreach (var part in removed.Instances.Select(i => i.Part).Distinct().Where(p => !stillUsed.Contains(p)))
            Parts.Remove(part);
        PartsModified = true;
    }

    /// <summary>The next free automatic net name (N$1, N$2...), unique across all sheets.</summary>
    public string NextNetName()
    {
        var used = Sheets.SelectMany(s => s.Nets).Select(n => n.Name).ToHashSet();
        var i = 1;
        while (used.Contains($"N${i}"))
            i++;
        return $"N${i}";
    }

    /// <summary>Finds the library objects behind an instance, or null if the file references something missing.</summary>
    public (Part Part, DeviceSet DeviceSet, Gate Gate, Symbol Symbol, Device? Device)? Resolve(Instance instance)
    {
        if (!Parts.TryGetValue(instance.Part, out var part)
            || !Libraries.TryGetValue(part.LibraryKey, out var library)
            || !library.DeviceSets.TryGetValue(part.DeviceSet, out var deviceSet)
            || !deviceSet.Gates.TryGetValue(instance.Gate, out var gate)
            || !library.Symbols.TryGetValue(gate.Symbol, out var symbol))
            return null;

        return (part, deviceSet, gate, symbol, deviceSet.Devices.GetValueOrDefault(part.Device));
    }

    /// <summary>Where a pin connects on the given sheet, or null if its instance is not on that sheet.</summary>
    public Point? PinPosition(Sheet sheet, PinRef pinRef)
    {
        var instance = sheet.Instances.FirstOrDefault(i => i.Part == pinRef.Part && i.Gate == pinRef.Gate);
        if (instance is null || Resolve(instance)?.Symbol is not { } symbol)
            return null;
        var pin = symbol.Pins.FirstOrDefault(p => p.Name == pinRef.Pin);
        return pin is null ? null : instance.Transform.Apply(pin.Position);
    }

    /// <summary>
    /// Adds a new part using <paramref name="deviceSet"/> from a library file. Only the device set and its
    /// symbols are copied into the schematic's library of that name, as Eagle does; if the schematic already has
    /// that device set, its own version is used. Layers the library defines and the schematic lacks are added.
    /// </summary>
    public Part AddPart(Library from, DeviceSet deviceSet, string device, string technology, string? name = null)
    {
        var key = ImportDeviceSet(from, deviceSet);
        var library = Libraries[key];

        if (name is not null && Parts.ContainsKey(name))
            throw new ArgumentException($"There is already a part called {name}.", nameof(name));
        var part = new Part
        {
            Name = name ?? NextPartName(library.DeviceSets[deviceSet.Name].Prefix),
            LibraryKey = key,
            DeviceSet = deviceSet.Name,
            Device = device,
            Technology = technology,
        };
        Parts[part.Name] = part;
        return part;
    }

    /// <summary>
    /// Brings a device set from a library file into the schematic's copy of that library, with its symbols and the
    /// layers it needs, as ADD and REPLACE do. Returns the library's key.
    /// </summary>
    public string ImportDeviceSet(Library from, DeviceSet deviceSet)
    {
        var key = Library.Key(from.Name, from.Urn);
        if (!Libraries.TryGetValue(key, out var library))
        {
            library = new Library { Name = from.Name, Urn = from.Urn };
            Libraries[key] = library;
        }
        if (!library.DeviceSets.ContainsKey(deviceSet.Name))
        {
            library.DeviceSets[deviceSet.Name] = deviceSet;
            foreach (var gate in deviceSet.Gates.Values)
            {
                if (!library.Symbols.ContainsKey(gate.Symbol) && from.Symbols.TryGetValue(gate.Symbol, out var symbol))
                    library.Symbols[symbol.Name] = symbol;
            }
        }

        foreach (var layer in from.Layers.Where(l => Layers.All(o => o.Number != l.Number)))
        {
            // Modules, Pins, Guide and SpiceOrder are hidden in schematics, whatever the library file says.
            var copy = new Layer { Number = layer.Number, Name = layer.Name, Color = layer.Color, Fill = layer.Fill, Visible = layer.Visible && layer.Number is not (90 or 93 or 98 or 99) };
            var index = Layers.FindIndex(o => o.Number > layer.Number);
            Layers.Insert(index < 0 ? Layers.Count : index, copy);
        }
        return key;
    }

    /// <summary>
    /// REPLACE: the part uses another device, keeping its name, place and connections. Its gates are swapped for
    /// the new device's in order (a gate of the same name first); each connected pin goes to the new pin of the same
    /// name, or else to the one in the same place. A value the new device cannot take is dropped (its name becomes
    /// the value), as are gates the new device does not have. Returns the pins that lost their connection.
    /// </summary>
    public IReadOnlyList<string> ReplaceDevice(string partName, Library from, DeviceSet deviceSet, string device, string technology)
    {
        var before = Capture([partName]);
        var key = ImportDeviceSet(from, deviceSet);
        return Rebuild(before, partName, key, deviceSet.Name, device, technology);
    }

    /// <summary>
    /// UPDATE: the schematic's copy of a library takes the file's device sets, symbols and packages for the parts
    /// that use it; each part keeps its connections as with REPLACE. Parts whose device the file no longer has are
    /// left as they are. Returns the pins that lost their connection and the parts left out.
    /// </summary>
    public (IReadOnlyList<string> Lost, IReadOnlyList<string> Missing) UpdateLibrary(Library from)
    {
        var key = Libraries.Keys.FirstOrDefault(k => Libraries[k].Name.Equals(from.Name, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"The schematic does not use the library {from.Name}.", nameof(from));
        // A fresh copy of the library is changed, so UNDO (which keeps the old one) can bring it back.
        var old = Libraries[key];
        var library = new Library { Name = old.Name, Urn = old.Urn, Source = old.Source };
        foreach (var (name, item) in old.DeviceSets) library.DeviceSets[name] = item;
        foreach (var (name, item) in old.Symbols) library.Symbols[name] = item;
        foreach (var (name, item) in old.Packages) library.Packages[name] = item;
        library.Layers.AddRange(old.Layers);
        library.Updated.UnionWith(old.Updated);
        var parts = Parts.Values.Where(p => p.LibraryKey == key).ToList();
        var missing = parts.Where(p => !from.DeviceSets.TryGetValue(p.DeviceSet, out var ds) || !ds.Devices.ContainsKey(p.Device)).Select(p => p.Name).ToList();
        var updating = parts.Where(p => !missing.Contains(p.Name)).ToList();
        var before = Capture(updating.Select(p => p.Name).ToList());
        Libraries[key] = library;

        foreach (var name in updating.Select(p => p.DeviceSet).Distinct())
        {
            var deviceSet = from.DeviceSets[name];
            library.DeviceSets[name] = deviceSet;
            library.Updated.Add(("deviceset", name));
            foreach (var gate in deviceSet.Gates.Values.Where(g => from.Symbols.ContainsKey(g.Symbol)))
            {
                library.Symbols[gate.Symbol] = from.Symbols[gate.Symbol];
                library.Updated.Add(("symbol", gate.Symbol));
            }
            foreach (var package in deviceSet.Devices.Values.Select(d => d.Package).Where(p => p.Length > 0 && from.Packages.ContainsKey(p)))
            {
                library.Packages[package] = from.Packages[package];
                library.Updated.Add(("package", package));
            }
        }

        var lost = new List<string>();
        foreach (var part in updating)
            lost.AddRange(Rebuild(before, part.Name, key, part.DeviceSet, part.Device, part.Technology).Select(l => $"{part.Name} {l}"));
        PartsModified = true;
        return (lost, missing);
    }

    // Where the pins of these parts are on each sheet, and the nets they are on: taken before their device changes.
    private Dictionary<(int Sheet, string Part), List<(PinRef Ref, Point At, Net? Net)>> Capture(IReadOnlyList<string> parts)
    {
        var captured = new Dictionary<(int, string), List<(PinRef, Point, Net?)>>();
        for (var s = 0; s < Sheets.Count; s++)
        {
            var sheet = Sheets[s];
            foreach (var part in parts)
            {
                captured[(s, part)] = sheet.Instances.Where(i => i.Part == part)
                    .SelectMany(i => Resolve(i) is { Symbol: var symbol }
                        ? symbol.Pins.Select(p => new PinRef(part, i.Gate, p.Name))
                            .Select(r => (r, i.Transform.Apply(symbol.Pins.First(p => p.Name == r.Pin).Position), sheet.Nets.FirstOrDefault(n => n.PinRefs.Contains(r))))
                        : [])
                    .ToList();
            }
        }
        return captured;
    }

    // Places the part's gates anew with its device from the library under key, and connects its pins again.
    private List<string> Rebuild(Dictionary<(int Sheet, string Part), List<(PinRef Ref, Point At, Net? Net)>> before,
        string partName, string key, string deviceSetName, string device, string technology)
    {
        var old = Parts[partName];
        var target = Libraries[key].DeviceSets[deviceSetName];
        var replaced = new Part
        {
            Name = old.Name,
            LibraryKey = key,
            DeviceSet = target.Name,
            Device = device,
            Technology = technology,
            Value = target.UserValue ? old.Value : null,
            // Updating within the same library keeps the part's XML; another device makes a new one.
            Source = old.LibraryKey == key && old.DeviceSet == deviceSetName ? old.Source : null,
            Variants = old.Variants,
        };
        foreach (var (name, value) in old.Attributes)
            replaced.Attributes[name] = value;
        Parts[partName] = replaced;

        var lost = new List<string>();
        for (var s = 0; s < Sheets.Count; s++)
        {
            var sheet = Sheets[s];
            var instances = sheet.Instances.Where(i => i.Part == partName).ToList();
            if (instances.Count == 0)
                continue;
            var freeGates = target.Gates.Values.ToList();
            var placed = new List<Instance>();
            foreach (var instance in instances)
            {
                var gate = freeGates.FirstOrDefault(g => g.Name == instance.Gate) ?? freeGates.FirstOrDefault();
                if (gate is null)
                {
                    sheet.Instances.Remove(instance);
                    continue;
                }
                freeGates.Remove(gate);
                if (gate.Name == instance.Gate)
                {
                    placed.Add(instance);
                    continue;
                }
                sheet.Instances.Remove(instance);
                var copy = new Instance { Part = partName, Gate = gate.Name, Position = instance.Position, Rotation = instance.Rotation };
                sheet.Instances.Add(copy);
                placed.Add(copy);
            }

            var after = placed.SelectMany(i => Resolve(i) is { Symbol: var symbol }
                ? symbol.Pins.Select(p => (Ref: new PinRef(partName, i.Gate, p.Name), At: i.Transform.Apply(p.Position)))
                : []).ToList();
            foreach (var net in sheet.Nets)
                net.PinRefs.RemoveAll(r => r.Part == partName);
            var taken = new HashSet<PinRef>();
            foreach (var (pin, at, net) in before.GetValueOrDefault((s, partName)) ?? [])
            {
                if (net is null)
                    continue;
                var match = after.FirstOrDefault(a => !taken.Contains(a.Ref) && a.Ref.Pin == pin.Pin && a.Ref.Gate == pin.Gate);
                if (match.Ref is null)
                    match = after.FirstOrDefault(a => !taken.Contains(a.Ref) && a.Ref.Pin == pin.Pin);
                if (match.Ref is null)
                    match = after.FirstOrDefault(a => !taken.Contains(a.Ref) && GeometryMath.SamePoint(a.At, at));
                if (match.Ref is null)
                {
                    lost.Add($"{pin.Gate}.{pin.Pin} ({net.Name})");
                    continue;
                }
                taken.Add(match.Ref);
                net.PinRefs.Add(match.Ref);
                // A pin that moved keeps its connection with a wire to where it is now.
                if (!GeometryMath.SamePoint(match.At, at))
                    net.Wires.Add(new Wire { From = at, To = match.At, Width = Sheet.DefaultNetWidth, Layer = Sheet.NetLayer });
            }
            sheet.Modified = true;
        }
        PartsModified = true;
        return lost;
    }

    /// <summary>The first free name with this prefix: R1, R2... Without a prefix, U$1, U$2...</summary>
    public string NextPartName(string prefix)
    {
        if (prefix.Length == 0)
            prefix = "U$";
        var i = 1;
        while (Parts.ContainsKey($"{prefix}{i}"))
            i++;
        return $"{prefix}{i}";
    }

    /// <summary>The assembly variants, in order (the default one, "", is not in the list).</summary>
    public List<string> Variants { get; } = new();

    /// <summary>The variant shown and used for values and the parts list ("": the default).</summary>
    public string CurrentVariant { get; set; } = "";

    /// <summary>What the current variant changes for a part, if anything.</summary>
    public PartVariant? VariantOf(Part part) =>
        CurrentVariant.Length > 0 && part.Variants.TryGetValue(CurrentVariant, out var change) ? change : null;

    /// <summary>Whether a part is fitted in the current variant.</summary>
    public bool Populated(Part part) => VariantOf(part)?.Populate ?? true;

    /// <summary>The part's technology in the current variant.</summary>
    public string TechnologyOf(Part part) => VariantOf(part)?.Technology is { } technology ? technology : part.Technology;

    /// <summary>The part value shown on the sheet (the current variant's, if it gives one); without a user value Eagle shows the device name.</summary>
    public string ValueOf(Part part) => VariantOf(part)?.Value ?? part.Value ?? DeviceName(part);

    /// <summary>
    /// The full device name, as Eagle makes it: the technology in place of '*' in the device set's name (or after
    /// it), then the package variant in place of '?' (or after that).
    /// </summary>
    public static string DeviceName(Part part)
    {
        var name = part.DeviceSet.Contains('*') ? part.DeviceSet.Replace("*", part.Technology) : part.DeviceSet + part.Technology;
        return name.Contains('?') ? name.Replace("?", part.Device) : name + part.Device;
    }
}
