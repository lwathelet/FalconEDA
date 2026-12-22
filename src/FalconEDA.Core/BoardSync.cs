namespace FalconEDA.Core;

/// <summary>One way the board differs from its schematic.</summary>
public sealed record SyncDifference(string Kind, string Name, string Text)
{
    public override string ToString() => Text;
}

/// <summary>What the schematic says the board should have: its parts with a package, and its nets' pads.</summary>
public sealed record BoardExpectation(
    IReadOnlyDictionary<string, (string LibraryKey, string Package, string Value)> Elements,
    IReadOnlyDictionary<string, (int Class, IReadOnlySet<(string Element, string Pad)> Contacts)> Signals)
{
    /// <summary>The parts not fitted in the schematic's current assembly variant.</summary>
    public IReadOnlySet<string> Unfitted { get; init; } = new HashSet<string>();

    /// <summary>The schematic's assembly variants and the current one, which the board follows.</summary>
    public IReadOnlyList<string> Variants { get; init; } = [];
    public string CurrentVariant { get; init; } = "";
}

/// <summary>
/// Keeping a board in step with its schematic (Eagle's forward annotation). The schematic leads: parts and values,
/// package variants and nets go to the board. A part or net renamed in the schematic is recognised by what it
/// connects, so the board keeps its place and tracks instead of losing one element and getting another.
/// </summary>
public static class BoardSync
{
    public static BoardExpectation Expect(Schematic schematic)
    {
        var elements = new Dictionary<string, (string, string, string)>(StringComparer.Ordinal);
        var devices = new Dictionary<string, Device>(StringComparer.Ordinal);
        foreach (var part in schematic.Parts.Values)
        {
            if (DeviceOf(schematic, part) is not { Package.Length: > 0 } device)
                continue;
            // On the board, a part without a value of its own has none if the device set asks for one (user
            // value), else the device name; that is what Eagle writes.
            var userValue = schematic.Libraries.GetValueOrDefault(part.LibraryKey)?.DeviceSets.GetValueOrDefault(part.DeviceSet)?.UserValue == true;
            // The current assembly variant's value goes to the board, as Eagle saves it.
            elements[part.Name] = (part.LibraryKey, device.Package, schematic.VariantOf(part)?.Value ?? part.Value ?? (userValue ? "" : Schematic.DeviceName(part)));
            devices[part.Name] = device;
        }

        var signals = new Dictionary<string, (int Class, HashSet<(string, string)> Contacts)>(StringComparer.Ordinal);
        foreach (var net in schematic.Sheets.SelectMany(s => s.Nets))
        {
            foreach (var pin in net.PinRefs)
            {
                if (!devices.TryGetValue(pin.Part, out var device) || !device.Connects.TryGetValue((pin.Gate, pin.Pin), out var pads))
                    continue;
                if (!signals.TryGetValue(net.Name, out var signal))
                    signals[net.Name] = signal = (net.Class, new HashSet<(string, string)>());
                // One pin may go to several pads ("1 2 3").
                foreach (var pad in pads.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    signal.Contacts.Add((pin.Part, pad));
            }
        }

        // Eagle's implicit supply: a power pin wired to no net (often on a hidden power gate) is on the net named
        // as the pin (GND, VCC...).
        var wired = schematic.Sheets.SelectMany(s => s.Nets).SelectMany(n => n.PinRefs).ToHashSet();
        foreach (var (name, device) in devices)
        {
            var part = schematic.Parts[name];
            var library = schematic.Libraries.GetValueOrDefault(part.LibraryKey);
            if (library?.DeviceSets.GetValueOrDefault(part.DeviceSet) is not { } deviceSet)
                continue;
            foreach (var gate in deviceSet.Gates.Values)
            {
                foreach (var pin in library.Symbols.GetValueOrDefault(gate.Symbol)?.Pins ?? [])
                {
                    if (pin.Direction != "pwr" || wired.Contains(new PinRef(name, gate.Name, pin.Name))
                        || !device.Connects.TryGetValue((gate.Name, pin.Name), out var pads))
                        continue;
                    // A pin name such as "GND@2" stands for the net GND.
                    var net = pin.Name.Split('@')[0];
                    if (!signals.TryGetValue(net, out var signal))
                        signals[net] = signal = (0, new HashSet<(string, string)>());
                    foreach (var pad in pads.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                        signal.Contacts.Add((name, pad));
                }
            }
        }
        return new BoardExpectation(elements,
            signals.ToDictionary(s => s.Key, s => (s.Value.Class, (IReadOnlySet<(string, string)>)s.Value.Contacts), StringComparer.Ordinal))
        {
            Unfitted = schematic.Parts.Values.Where(p => !schematic.Populated(p)).Select(p => p.Name).ToHashSet(StringComparer.Ordinal),
            Variants = schematic.Variants.ToList(),
            CurrentVariant = schematic.CurrentVariant,
        };
    }

    /// <summary>
    /// An element that may be on the board alone, as Eagle allows: a package without pads (a logo, a mark) that
    /// the schematic does not know.
    /// </summary>
    public static bool BoardOnly(Board board, Element element) =>
        board.PackageOf(element) is { } package && package.Pads.Count == 0 && package.Smds.Count == 0;

    private static Device? DeviceOf(Schematic schematic, Part part) =>
        schematic.Libraries.GetValueOrDefault(part.LibraryKey)?.DeviceSets.GetValueOrDefault(part.DeviceSet)?.Devices.GetValueOrDefault(part.Device);

    /// <summary>How the board differs from the schematic (empty when they agree).</summary>
    public static IReadOnlyList<SyncDifference> Compare(Schematic schematic, Board board)
    {
        var expect = Expect(schematic);
        var list = new List<SyncDifference>();
        foreach (var (name, (library, package, value)) in expect.Elements.OrderBy(e => e.Key, NaturalOrder.Instance))
        {
            if (!board.Elements.TryGetValue(name, out var element))
                list.Add(new("missing", name, $"{name} ({package}) is in the schematic, not on the board."));
            else if (element.Package != package || element.LibraryKey != library)
                list.Add(new("package", name, $"{name}: package {element.Package} on the board, {package} in the schematic."));
            else if (element.Value != value)
                list.Add(new("value", name, $"{name}: value {element.Value} on the board, {value} in the schematic."));
            else if (element.Populate == expect.Unfitted.Contains(name))
                list.Add(new("populate", name, $"{name} is {(element.Populate ? "fitted" : "not fitted")} on the board, {(element.Populate ? "not fitted" : "fitted")} in the variant."));
        }
        foreach (var name in board.Elements.Values.Where(e => !expect.Elements.ContainsKey(e.Name) && !BoardOnly(board, e)).Select(e => e.Name).OrderBy(n => n, NaturalOrder.Instance))
            list.Add(new("extra", name, $"{name} is on the board, not in the schematic."));

        if (!board.Variants.SequenceEqual(expect.Variants) || board.CurrentVariant != expect.CurrentVariant)
            list.Add(new("variant", expect.CurrentVariant, expect.CurrentVariant.Length == 0
                ? "The board is not in the default assembly variant."
                : $"The board is not in assembly variant {expect.CurrentVariant}."));

        var signals = board.Signals.GroupBy(s => s.Name).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var (name, (_, contacts)) in expect.Signals.OrderBy(s => s.Key, NaturalOrder.Instance))
        {
            var have = signals.TryGetValue(name, out var signal) ? signal.Contacts.ToHashSet() : [];
            if (have.SetEquals(contacts))
                continue;
            var missing = contacts.Except(have).Select(c => $"{c.Element}.{c.Pad}").ToList();
            var extra = have.Except(contacts).Select(c => $"{c.Element}.{c.Pad}").ToList();
            list.Add(new("net", name, signal is null
                ? $"Net {name} ({string.Join(", ", missing.Take(6))}{(missing.Count > 6 ? ", ..." : "")}) is not on the board."
                : $"Net {name}: " + string.Join("; ", new[]
                {
                    missing.Count > 0 ? $"{string.Join(", ", missing.Take(6))}{(missing.Count > 6 ? ", ..." : "")} not connected on the board" : null,
                    extra.Count > 0 ? $"{string.Join(", ", extra.Take(6))}{(extra.Count > 6 ? ", ..." : "")} connected only on the board" : null,
                }.Where(t => t is not null)) + "."));
        }
        foreach (var signal in board.Signals.Where(s => s.Contacts.Count > 0 && !expect.Signals.ContainsKey(s.Name)).OrderBy(s => s.Name, NaturalOrder.Instance))
            list.Add(new("net", signal.Name, $"Signal {signal.Name} is on the board, not in the schematic."));
        return list;
    }

    /// <summary>
    /// Brings the board in line with the schematic: renames, adds (to the left of the board), removes and updates
    /// elements, and gives the signals the schematic's pads. Tracks stay where they are; what they no longer join
    /// shows in the ratsnest. Returns what was done, for the status line.
    /// </summary>
    public static IReadOnlyList<string> Forward(Schematic schematic, Board board)
    {
        var expect = Expect(schematic);
        var done = new List<string>();
        RenameElements(board, expect, done);
        // The board keeps the schematic's variant list and is saved in its current variant.
        if (!board.Variants.SequenceEqual(expect.Variants) || board.CurrentVariant != expect.CurrentVariant)
        {
            board.Variants.Clear();
            board.Variants.AddRange(expect.Variants);
            board.CurrentVariant = expect.CurrentVariant;
            done.Add(expect.CurrentVariant.Length == 0 ? "default variant" : $"variant {expect.CurrentVariant}");
        }

        foreach (var name in board.Elements.Values.Where(e => !expect.Elements.ContainsKey(e.Name) && !BoardOnly(board, e)).Select(e => e.Name).ToList())
        {
            board.Removed[name] = board.Elements[name];
            board.Elements.Remove(name);
            foreach (var signal in board.Signals)
                signal.Contacts.RemoveAll(c => c.Element == name);
            done.Add($"{name} removed");
        }

        var place = PlaceLeftOf(board);
        foreach (var (name, (library, package, value)) in expect.Elements.OrderBy(e => e.Key, NaturalOrder.Instance))
        {
            if (board.Elements.TryGetValue(name, out var element))
            {
                if (element.Package != package || element.LibraryKey != library)
                {
                    CopyPackage(schematic, board, library, package);
                    element.LibraryKey = library;
                    element.Package = package;
                    done.Add($"{name} package {package}");
                }
                if (element.Value != value)
                {
                    element.Value = value;
                    done.Add($"{name} = {value}");
                }
                if (element.Populate == expect.Unfitted.Contains(name))
                {
                    element.Populate = !expect.Unfitted.Contains(name);
                    done.Add($"{name} {(element.Populate ? "fitted" : "not fitted")}");
                }
                continue;
            }
            var copied = CopyPackage(schematic, board, library, package);
            // A part taken off earlier comes back as it was: its place, side, texts and file entry.
            if (board.Removed.Remove(name, out var earlier) && earlier.Package == package && earlier.LibraryKey == library)
            {
                earlier.Value = value;
                board.Elements[name] = earlier;
                done.Add($"{name} back");
                continue;
            }
            board.Elements[name] = new Element
            {
                Name = name, LibraryKey = library, Package = package, Value = value, Position = place(copied),
            };
            done.Add($"{name} added");
        }

        RenameSignals(board, expect, done);
        var byName = board.Signals.GroupBy(s => s.Name).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var (name, (netClass, contacts)) in expect.Signals)
        {
            if (!byName.TryGetValue(name, out var signal))
            {
                board.Signals.Add(signal = new Signal { Name = name, Class = netClass });
                done.Add($"net {name} added");
            }
            if (!signal.Contacts.ToHashSet().SetEquals(contacts))
            {
                var keep = signal.Contacts.Where(contacts.Contains).ToList();
                signal.Contacts.Clear();
                signal.Contacts.AddRange(keep.Concat(contacts.Except(keep).OrderBy(c => c.Element, NaturalOrder.Instance).ThenBy(c => c.Pad, NaturalOrder.Instance)));
                if (!done.Contains($"net {name} added"))
                    done.Add($"net {name} changed");
            }
            signal.Class = netClass;
        }
        // Nets gone from the schematic: their tracks stay (to be ripped up or reused); empty ones go.
        foreach (var signal in board.Signals.Where(s => !expect.Signals.ContainsKey(s.Name)).ToList())
        {
            if (signal.Contacts.Count > 0)
            {
                signal.Contacts.Clear();
                done.Add($"net {signal.Name} no longer connects anything");
            }
            if (signal.Wires.Count == 0 && signal.Vias.Count == 0 && signal.Polygons.Count == 0)
                board.Signals.Remove(signal);
        }
        return done;
    }

    // A part renamed in the schematic: the board element that has the same package and connects the same pads to
    // the same nets, among those whose name the schematic no longer has or whose connections no longer fit their
    // name (names exchanged, as RENUMBER does). Otherwise, alone of its package, the only candidate.
    private static void RenameElements(Board board, BoardExpectation expect, List<string> done)
    {
        HashSet<(string Pad, string Net)> BoardPads(string name) =>
            board.Signals.SelectMany(s => s.Contacts.Where(c => c.Element == name).Select(c => (c.Pad, s.Name))).ToHashSet();
        HashSet<(string Pad, string Net)> SchematicPads(string part) =>
            expect.Signals.SelectMany(s => s.Value.Contacts.Where(c => c.Element == part).Select(c => (c.Pad, s.Key))).ToHashSet();
        bool SamePackage(Element e, string part) => expect.Elements[part].Package == e.Package && expect.Elements[part].LibraryKey == e.LibraryKey;

        var missing = expect.Elements.Keys.Where(n => !board.Elements.ContainsKey(n)).ToList();
        var extra = board.Elements.Values.Where(e => !expect.Elements.ContainsKey(e.Name) && !BoardOnly(board, e)).ToList();
        var boardPads = board.Elements.Keys.ToDictionary(n => n, BoardPads);
        var misfits = board.Elements.Values
            .Where(e => expect.Elements.ContainsKey(e.Name) && boardPads[e.Name].Count > 0
                && (!boardPads[e.Name].SetEquals(SchematicPads(e.Name)) || expect.Elements[e.Name].Value != e.Value))
            .ToList();
        if (missing.Count + misfits.Count == 0 || extra.Count + misfits.Count == 0)
            return;

        // Best matches first: most pads on the same nets (at least half of them, so a net renamed at the same time
        // does not stop it), then the same value (parallel capacitors connect alike), then the same name.
        var pairs = new List<(Element Element, string Part)>();
        var from = extra.Concat(misfits).ToList();
        var to = missing.Concat(misfits.Select(e => e.Name)).ToList();
        var schematicPads = to.ToDictionary(m => m, SchematicPads);
        var candidates = (
            from element in @from
            let pads = boardPads[element.Name]
            where pads.Count > 0
            from part in to
            where SamePackage(element, part)
            let shared = pads.Count(schematicPads[part].Contains)
            where shared > 0 && shared * 2 >= Math.Max(pads.Count, schematicPads[part].Count)
            orderby shared descending, expect.Elements[part].Value == element.Value descending, part == element.Name descending
            select (Element: element, Part: part)).ToList();
        var taken = new HashSet<string>(StringComparer.Ordinal);
        var placed = new HashSet<Element>();
        foreach (var (element, part) in candidates)
        {
            if (placed.Contains(element) || taken.Contains(part))
                continue;
            placed.Add(element);
            taken.Add(part);
            if (part == element.Name)
                continue;
            pairs.Add((element, part));
            missing.Remove(part);
            extra.Remove(element);
        }
        // A misfit whose name went to another element and that found no new name of its own cannot keep it.
        foreach (var element in misfits.Where(e => pairs.Any(p => p.Part == e.Name) && pairs.All(p => p.Element != e)))
        {
            if (missing.FirstOrDefault(m => SamePackage(element, m)) is { } free)
            {
                pairs.Add((element, free));
                missing.Remove(free);
            }
            else
                extra.Add(element);
        }
        // What is left: the same package and value, or the only one of its package on each side.
        foreach (var element in extra.ToList())
        {
            var same = missing.Where(m => SamePackage(element, m)).ToList();
            var match = same.FirstOrDefault(m => expect.Elements[m].Value == element.Value)
                ?? (same.Count == 1 && extra.Count(e => same.Any(m => SamePackage(e, m))) == 1 ? same[0] : null);
            if (match is null)
                continue;
            pairs.Add((element, match));
            missing.Remove(match);
            extra.Remove(element);
        }

        if (pairs.Count == 0)
            return;
        // All at once, so that exchanged names (R1 and R2) do not clash: pads first, in one pass, then the names.
        var map = pairs.ToDictionary(p => p.Element.Name, p => p.Part, StringComparer.Ordinal);
        var renamed = pairs.Select(p => p.Element).ToHashSet();
        foreach (var signal in board.Signals)
        {
            for (var i = 0; i < signal.Contacts.Count; i++)
            {
                if (map.TryGetValue(signal.Contacts[i].Element, out var part))
                    signal.Contacts[i] = (part, signal.Contacts[i].Pad);
            }
        }
        foreach (var (element, _) in pairs)
            board.Elements.Remove(element.Name);
        // An element left with a name another one now takes (its own part is gone from the schematic): it goes.
        foreach (var (_, part) in pairs)
        {
            if (board.Elements.TryGetValue(part, out var left) && !renamed.Contains(left))
            {
                board.Elements.Remove(part);
                done.Add($"{part} removed");
            }
        }
        foreach (var (element, part) in pairs)
        {
            done.Add($"{element.Name} renamed {part}");
            element.Name = part;
            board.Elements[part] = element;
        }
    }

    // A net renamed in the schematic: the board signal no longer named there that shares the most pads with it.
    private static void RenameSignals(Board board, BoardExpectation expect, List<string> done)
    {
        var names = board.Signals.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        var free = board.Signals.Where(s => !expect.Signals.ContainsKey(s.Name) && s.Contacts.Count > 0).ToList();
        foreach (var (name, (_, contacts)) in expect.Signals.Where(s => !names.Contains(s.Key)))
        {
            var best = free
                .Select(s => (Signal: s, Shared: s.Contacts.Count(contacts.Contains)))
                .Where(x => x.Shared * 2 >= Math.Max(contacts.Count, x.Signal.Contacts.Count) && x.Shared > 0)
                .OrderByDescending(x => x.Shared)
                .Select(x => x.Signal)
                .FirstOrDefault();
            if (best is null)
                continue;
            done.Add($"net {best.Name} renamed {name}");
            best.Name = name;
            free.Remove(best);
        }
    }

    // The board's copy of a package, taken from the schematic's library when the board does not have it yet.
    private static Package? CopyPackage(Schematic schematic, Board board, string libraryKey, string package)
    {
        if (board.Libraries.GetValueOrDefault(libraryKey)?.Packages.GetValueOrDefault(package) is { } have)
            return have;
        if (schematic.Libraries.GetValueOrDefault(libraryKey) is not { } from || from.Packages.GetValueOrDefault(package) is not { } wanted)
            return null;
        if (!board.Libraries.TryGetValue(libraryKey, out var library))
            board.Libraries[libraryKey] = library = new Library { Name = from.Name, Urn = from.Urn };
        library.Packages[package] = wanted;
        return wanted;
    }

    // New elements go in a column to the left of the board, as Eagle puts them, each below the last.
    private static Func<Package?, Point> PlaceLeftOf(Board board)
    {
        var outline = board.Plain.Wires.Where(w => w.Layer == 20).SelectMany(w => new[] { w.From, w.To }).ToList();
        var all = outline.Count > 0 ? outline : board.Elements.Values.Select(e => e.Position).ToList();
        var left = all.Count > 0 ? all.Min(p => p.X) : 0;
        var top = all.Count > 0 ? all.Max(p => p.Y) : 0;
        var y = top;
        return package =>
        {
            var bounds = package is null ? null : SheetView.OfGraphics(package.Drawing()).Bounds();
            var height = bounds is { } b ? b.Max.Y - b.Min.Y : 2.54;
            var width = bounds is { } c ? c.Max.X : 1.27;
            var at = new Point(Math.Round((left - 5 - width) / 1.27) * 1.27, Math.Round((y - (bounds?.Max.Y ?? 1.27)) / 1.27) * 1.27);
            y -= height + 2.54;
            return at;
        };
    }
}
