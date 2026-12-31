using System.Xml.Linq;
using FalconEDA.Core;

namespace FalconEDA.IO;

public enum LibraryKind { DeviceSet, Package, Symbol }

/// <summary>
/// Library elements copied (from a library, or from a schematic's embedded library): device sets with the
/// symbols and packages they use, or single symbols and packages. Kept as XML so they paste exactly.
/// </summary>
public sealed class LibraryClipboard
{
    public List<XElement> DeviceSets { get; } = new();
    public List<XElement> Packages { get; } = new();
    public List<XElement> Symbols { get; } = new();
    public List<XElement> Packages3d { get; } = new();
    public List<XElement> Layers { get; } = new();

    public bool IsEmpty => DeviceSets.Count == 0 && Packages.Count == 0 && Symbols.Count == 0;

    /// <summary>What the clipboard holds, e.g. "2 devices, 3 symbols, 2 packages".</summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (DeviceSets.Count > 0) parts.Add($"{DeviceSets.Count} device(s)");
        if (Symbols.Count > 0) parts.Add($"{Symbols.Count} symbol(s)");
        if (Packages.Count > 0) parts.Add($"{Packages.Count} package(s)");
        return string.Join(", ", parts);
    }

    /// <summary>The application-wide clipboard for library elements, shared by every library window.</summary>
    public static LibraryClipboard? Current { get; set; }

    /// <summary>
    /// Copies elements of <paramref name="library"/> (a &lt;library&gt; element). A device set takes along the symbols
    /// of its gates, the packages of its devices and their 3D packages.
    /// </summary>
    public static LibraryClipboard Copy(XElement library, IEnumerable<(LibraryKind Kind, string Name)> items, XElement? layers = null)
    {
        var clipboard = new LibraryClipboard();
        var symbols = new HashSet<string>();
        var packages = new HashSet<string>();
        var packages3d = new HashSet<string>();
        foreach (var (kind, name) in items)
        {
            switch (kind)
            {
                case LibraryKind.DeviceSet when LibraryDocument.Find(library, kind, name) is { } deviceSet:
                    clipboard.DeviceSets.Add(new XElement(deviceSet));
                    foreach (var gate in deviceSet.Descendants("gate"))
                        symbols.Add((string?)gate.Attribute("symbol") ?? "");
                    foreach (var device in deviceSet.Descendants("device"))
                    {
                        if ((string?)device.Attribute("package") is { Length: > 0 } package)
                            packages.Add(package);
                        foreach (var instance in device.Descendants("package3dinstance"))
                            packages3d.Add((string?)instance.Attribute("package3d_urn") ?? "");
                    }
                    break;
                case LibraryKind.Symbol:
                    symbols.Add(name);
                    break;
                case LibraryKind.Package:
                    packages.Add(name);
                    break;
            }
        }
        foreach (var name in symbols)
        {
            if (LibraryDocument.Find(library, LibraryKind.Symbol, name) is { } symbol)
                clipboard.Symbols.Add(new XElement(symbol));
        }
        foreach (var name in packages)
        {
            if (LibraryDocument.Find(library, LibraryKind.Package, name) is { } package)
                clipboard.Packages.Add(new XElement(package));
        }
        foreach (var urn in packages3d.Where(u => u.Length > 0))
        {
            if (library.Element("packages3d")?.Elements("package3d").FirstOrDefault(p => (string?)p.Attribute("urn") == urn) is { } package3d)
                clipboard.Packages3d.Add(new XElement(package3d));
        }
        if (layers is not null)
            clipboard.Layers.AddRange(layers.Elements("layer").Select(l => new XElement(l)));
        return clipboard;
    }
}

/// <summary>
/// An Eagle library file (.lbr) open for editing. Changes are made in the file's XML, so everything not changed
/// is saved exactly as it was read. Each change can be undone.
/// </summary>
public sealed partial class LibraryDocument
{
    private readonly Stack<XDocument> _undo = new();
    private readonly Stack<XDocument> _redo = new();

    // The file as read: saved as it is while nothing changed, so a library written by another tool in its
    // own layout (indented, say) is not rewritten just by saving it.
    private byte[]? _original;

    private LibraryDocument(XDocument document, string? path, byte[]? original = null)
    {
        Document = document;
        Path = path;
        _original = original;
    }

    public XDocument Document { get; private set; }
    public string? Path { get; private set; }
    public bool IsModified { get; private set; }

    public string Name => Path is null ? "untitled" : System.IO.Path.GetFileNameWithoutExtension(Path);

    public XElement Drawing => Document.Root!.Element("drawing")!;
    public XElement Library => Drawing.Element("library")!;

    public static LibraryDocument Load(string path)
    {
        using var stream = File.OpenRead(path);
        // Libraries saved by Eagle before version 6 are binary, not XML.
        var first = stream.ReadByte();
        while (first is ' ' or '\t' or '\r' or '\n' or 0xEF or 0xBB or 0xBF)
            first = stream.ReadByte();
        if (first != '<')
            throw new InvalidDataException("This is a library in Eagle's old binary format (before Eagle 6). Open it in Eagle and save it once to convert it to XML.");
        stream.Position = 0;
        var document = EagleXml.Load(stream);
        if (document.Root?.Element("drawing")?.Element("library") is null)
            throw new InvalidDataException("Not an Eagle library: no <library> element.");
        return new LibraryDocument(document, path, File.ReadAllBytes(path));
    }

    /// <summary>An empty library with Eagle's standard layers.</summary>
    public static LibraryDocument New()
    {
        var document = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("eagle", new XAttribute("version", "9.4.2"),
                new XElement("drawing",
                    new XElement("settings",
                        new XElement("setting", new XAttribute("alwaysvectorfont", "no")),
                        new XElement("setting", new XAttribute("verticaltext", "up"))),
                    new XElement("grid",
                        new XAttribute("distance", "0.1"), new XAttribute("unitdist", "inch"), new XAttribute("unit", "inch"),
                        new XAttribute("style", "lines"), new XAttribute("multiple", "1"), new XAttribute("display", "no"),
                        new XAttribute("altdistance", "0.01"), new XAttribute("altunitdist", "inch"), new XAttribute("altunit", "inch")),
                    new XElement("layers", Schematic.DefaultLayers().Select(l => new XElement("layer",
                        new XAttribute("number", l.Number), new XAttribute("name", l.Name),
                        new XAttribute("color", l.Color), new XAttribute("fill", l.Fill),
                        new XAttribute("visible", "yes"), new XAttribute("active", "yes")))),
                    new XElement("library",
                        new XElement("packages"),
                        new XElement("symbols"),
                        new XElement("devicesets")))));
        return new LibraryDocument(document, null) { IsModified = true };
    }

    public void Save(string? path = null)
    {
        path ??= Path ?? throw new InvalidOperationException("The library has no file name yet.");
        if (!IsModified && _original is not null)
        {
            File.WriteAllBytes(path, _original);
        }
        else
        {
            using (var stream = File.Create(path))
                EagleXml.Save(EagleXml.Copy(Document), stream);
            _original = File.ReadAllBytes(path);
        }
        Path = path;
        IsModified = false;
    }

    /// <summary>The library as a model: symbols, packages and device sets, for showing them.</summary>
    public Library Read() => EagleSchematicReader.ReadLibrary(Library, Name);

    public IReadOnlyList<Layer> Layers() => EagleSchematicReader.ReadLayers(Drawing).ToList();

    private static string Container(LibraryKind kind) => kind switch
    {
        LibraryKind.DeviceSet => "devicesets",
        LibraryKind.Package => "packages",
        _ => "symbols",
    };

    private static string ElementName(LibraryKind kind) => kind switch
    {
        LibraryKind.DeviceSet => "deviceset",
        LibraryKind.Package => "package",
        _ => "symbol",
    };

    public static XElement? Find(XElement library, LibraryKind kind, string name) =>
        library.Element(Container(kind))?.Elements(ElementName(kind)).FirstOrDefault(e => (string?)e.Attribute("name") == name);

    public IEnumerable<string> Names(LibraryKind kind) =>
        (Library.Element(Container(kind))?.Elements(ElementName(kind)) ?? []).Select(e => (string?)e.Attribute("name") ?? "");

    public bool Contains(LibraryKind kind, string name) => Find(Library, kind, name) is not null;

    /// <summary>The device sets that use a symbol (in a gate) or a package (in a device).</summary>
    public IReadOnlyList<string> UsedBy(LibraryKind kind, string name) =>
        (Library.Element("devicesets")?.Elements("deviceset") ?? [])
            .Where(ds => kind == LibraryKind.Symbol
                ? ds.Descendants("gate").Any(g => (string?)g.Attribute("symbol") == name)
                : kind == LibraryKind.Package && ds.Descendants("device").Any(d => (string?)d.Attribute("package") == name))
            .Select(ds => (string?)ds.Attribute("name") ?? "")
            .ToList();

    public string Description(LibraryKind kind, string name) =>
        (string?)Find(Library, kind, name)?.Element("description") ?? "";

    // ---- Changes. Each one can be undone. ----

    /// <summary>Call before a change: keeps a copy of the file to go back to.</summary>
    private void Checkpoint()
    {
        _undo.Push(EagleXml.Copy(Document));
        if (_undo.Count > 50)
        {
            var kept = _undo.Take(50).Reverse().ToList();
            _undo.Clear();
            foreach (var d in kept)
                _undo.Push(d);
        }
        _redo.Clear();
        IsModified = true;
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public bool Undo() => Step(_undo, _redo);
    public bool Redo() => Step(_redo, _undo);

    private bool Step(Stack<XDocument> from, Stack<XDocument> to)
    {
        if (from.Count == 0)
            return false;
        to.Push(Document);
        Document = from.Pop();
        IsModified = true;
        return true;
    }

    /// <summary>
    /// A symbol as a sheet to edit with the schematic tools: its drawing is the sheet's, with its pins; the layers
    /// are the library's. Each object keeps its XML, so <see cref="ApplySymbol"/> changes only what was edited.
    /// </summary>
    public Schematic OpenSymbol(string name)
    {
        var element = Find(Library, LibraryKind.Symbol, name) ?? throw new InvalidOperationException($"There is no symbol {name}.");
        var symbol = EagleSchematicReader.ReadSymbol(element);
        var schematic = new Schematic { Name = name };
        schematic.Layers.AddRange(Layers());
        var sheet = schematic.AddSheet();
        sheet.IsSymbol = true;
        sheet.Description = name;
        sheet.Plain.Wires.AddRange(symbol.Graphics.Wires);
        sheet.Plain.Circles.AddRange(symbol.Graphics.Circles);
        sheet.Plain.Rectangles.AddRange(symbol.Graphics.Rectangles);
        sheet.Plain.Polygons.AddRange(symbol.Graphics.Polygons);
        sheet.Plain.Texts.AddRange(symbol.Graphics.Texts);
        sheet.Plain.Dimensions.AddRange(symbol.Graphics.Dimensions);
        sheet.SymbolPins.AddRange(symbol.Pins);
        return schematic;
    }

    /// <summary>Writes an edited symbol back into the library, as one step to undo. Nothing happens when it did not change.</summary>
    public bool ApplySymbol(string name, Sheet sheet)
    {
        if (!sheet.Modified)
            return false;
        var element = Find(Library, LibraryKind.Symbol, name) ?? throw new InvalidOperationException($"There is no symbol {name}.");
        Checkpoint();
        // The copy kept for undo is a copy; the objects still refer to the elements of this document.
        SymbolWriter.Write(element, sheet.Plain, sheet.SymbolPins);
        sheet.Modified = false;
        return true;
    }

    /// <summary>A package as a sheet to edit: its drawing on the board layers, its pads, SMDs and holes.</summary>
    public Schematic OpenPackage(string name)
    {
        var element = Find(Library, LibraryKind.Package, name) ?? throw new InvalidOperationException($"There is no package {name}.");
        var package = EagleSchematicReader.ReadPackage(element);
        var schematic = new Schematic { Name = name };
        schematic.Layers.AddRange(Layers());
        var sheet = schematic.AddSheet();
        sheet.IsPackage = true;
        sheet.Description = name;
        sheet.Plain.Wires.AddRange(package.Graphics.Wires);
        sheet.Plain.Circles.AddRange(package.Graphics.Circles);
        sheet.Plain.Rectangles.AddRange(package.Graphics.Rectangles);
        sheet.Plain.Polygons.AddRange(package.Graphics.Polygons);
        sheet.Plain.Texts.AddRange(package.Graphics.Texts);
        sheet.Plain.Dimensions.AddRange(package.Graphics.Dimensions);
        sheet.Pads.AddRange(package.Pads);
        sheet.Smds.AddRange(package.Smds);
        sheet.Holes.AddRange(package.Holes);
        return schematic;
    }

    /// <summary>Opens a symbol or a package for editing.</summary>
    public Schematic Open(LibraryKind kind, string name) => kind == LibraryKind.Package ? OpenPackage(name) : OpenSymbol(name);

    /// <summary>Writes an edited symbol or package back into the library, as one step to undo.</summary>
    public bool Apply(LibraryKind kind, string name, Sheet sheet)
    {
        if (kind != LibraryKind.Package)
            return ApplySymbol(name, sheet);
        if (!sheet.Modified)
            return false;
        var element = Find(Library, LibraryKind.Package, name) ?? throw new InvalidOperationException($"There is no package {name}.");
        Checkpoint();
        SymbolWriter.WritePackage(element, sheet.Plain, sheet.Pads, sheet.Smds, sheet.Holes);
        sheet.Modified = false;
        return true;
    }

    /// <summary>A new, empty package.</summary>
    public void AddPackage(string name)
    {
        name = name.Trim();
        if (name.Length == 0 || Contains(LibraryKind.Package, name))
            throw new InvalidOperationException($"There is already a package named {name}.");
        Checkpoint();
        InsertSorted(Library, LibraryKind.Package, new XElement("package", new XAttribute("name", name)));
    }

    /// <summary>A new, empty symbol.</summary>
    public void AddSymbol(string name)
    {
        name = name.Trim();
        if (name.Length == 0 || Contains(LibraryKind.Symbol, name))
            throw new InvalidOperationException($"There is already a symbol named {name}.");
        Checkpoint();
        InsertSorted(Library, LibraryKind.Symbol, new XElement("symbol", new XAttribute("name", name)));
    }

    /// <summary>Renames an element; a renamed symbol or package is renamed where device sets use it too.</summary>
    public void Rename(LibraryKind kind, string name, string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0 || newName == name)
            return;
        if (Contains(kind, newName))
            throw new InvalidOperationException($"There is already a {ElementName(kind)} named {newName}.");
        var element = Find(Library, kind, name) ?? throw new InvalidOperationException($"There is no {ElementName(kind)} {name}.");
        Checkpoint();
        element.SetAttributeValue("name", newName);
        foreach (var reference in References(kind, name))
            reference.Value = newName;
        if (kind == LibraryKind.Package)
        {
            // 3D packages list the packages they belong to.
            foreach (var instance in Library.Descendants("packageinstance").Where(i => (string?)i.Attribute("name") == name))
                instance.SetAttributeValue("name", newName);
        }
    }

    private IEnumerable<XAttribute> References(LibraryKind kind, string name) => kind switch
    {
        LibraryKind.Symbol => Library.Descendants("gate").Select(g => g.Attribute("symbol")).OfType<XAttribute>().Where(a => a.Value == name),
        LibraryKind.Package => Library.Descendants("device").Select(d => d.Attribute("package")).OfType<XAttribute>().Where(a => a.Value == name),
        _ => [],
    };

    /// <summary>Removes an element. A symbol or package still used by a device set cannot be removed.</summary>
    public void Remove(LibraryKind kind, string name)
    {
        var users = UsedBy(kind, name);
        if (users.Count > 0)
            throw new InvalidOperationException($"{name} is used by {string.Join(", ", users.Take(5))}{(users.Count > 5 ? ", ..." : "")}.");
        if (Find(Library, kind, name) is not { } element)
            return;
        Checkpoint();
        element.Remove();
    }

    /// <summary>Copies an element under a new name (a duplicated device set uses the same symbols and packages).</summary>
    public void Duplicate(LibraryKind kind, string name, string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0 || Contains(kind, newName))
            throw new InvalidOperationException($"There is already a {ElementName(kind)} named {newName}.");
        var element = Find(Library, kind, name) ?? throw new InvalidOperationException($"There is no {ElementName(kind)} {name}.");
        Checkpoint();
        var copy = new XElement(element);
        copy.SetAttributeValue("name", newName);
        InsertSorted(Library, kind, copy);
    }

    public void SetDescription(LibraryKind kind, string name, string description)
    {
        if (Find(Library, kind, name) is not { } element || Description(kind, name) == description)
            return;
        Checkpoint();
        var existing = element.Element("description");
        if (description.Length == 0)
            existing?.Remove();
        else if (existing is null)
            element.AddFirst(new XElement("description", description));
        else
            existing.Value = description;
    }

    /// <summary>Device sets on the clipboard whose names this library already has.</summary>
    public IReadOnlyList<string> Conflicts(LibraryClipboard clipboard) =>
        clipboard.DeviceSets.Select(d => (string?)d.Attribute("name") ?? "").Where(n => Contains(LibraryKind.DeviceSet, n)).ToList();

    /// <summary>
    /// Pastes the clipboard. A symbol or package that is already here with the same name is used as it is when it
    /// is identical, and otherwise pasted under a new name (the pasted device sets then use that name). Device sets
    /// whose names are taken replace the existing ones when <paramref name="replace"/>, else get new names.
    /// Returns what was pasted and renamed, to tell the user.
    /// </summary>
    public string Paste(LibraryClipboard clipboard, bool replace)
    {
        if (clipboard.IsEmpty)
            return "Nothing to paste.";
        Checkpoint();
        var notes = new List<string>();
        var deviceSets = clipboard.DeviceSets.Select(d => new XElement(d)).ToList();

        foreach (var (kind, elements) in new[] { (LibraryKind.Symbol, clipboard.Symbols), (LibraryKind.Package, clipboard.Packages) })
        {
            foreach (var source in elements)
            {
                var name = (string?)source.Attribute("name") ?? "";
                if (Find(Library, kind, name) is { } existing)
                {
                    if (XNode.DeepEquals(existing, source))
                        continue;
                    var newName = UniqueName(kind, name);
                    notes.Add($"{ElementName(kind)} {name} pasted as {newName} (a different {name} is already here)");
                    var renamed = new XElement(source);
                    renamed.SetAttributeValue("name", newName);
                    InsertSorted(Library, kind, renamed);
                    var attribute = kind == LibraryKind.Symbol ? ("gate", "symbol") : ("device", "package");
                    foreach (var reference in deviceSets.SelectMany(d => d.Descendants(attribute.Item1)).Select(e => e.Attribute(attribute.Item2)).Where(a => a?.Value == name))
                        reference!.Value = newName;
                }
                else
                {
                    InsertSorted(Library, kind, new XElement(source));
                }
            }
        }

        foreach (var deviceSet in deviceSets)
        {
            var name = (string?)deviceSet.Attribute("name") ?? "";
            if (Find(Library, LibraryKind.DeviceSet, name) is { } existing)
            {
                if (replace)
                {
                    existing.ReplaceWith(deviceSet);
                    notes.Add($"device {name} replaced");
                    continue;
                }
                var newName = UniqueName(LibraryKind.DeviceSet, name);
                deviceSet.SetAttributeValue("name", newName);
                notes.Add($"device {name} pasted as {newName}");
            }
            InsertSorted(Library, LibraryKind.DeviceSet, deviceSet);
        }

        foreach (var package3d in clipboard.Packages3d)
        {
            var urn = (string?)package3d.Attribute("urn");
            var container = GetOrAdd(Library, "packages3d", "description", "packages");
            if (!container.Elements("package3d").Any(p => (string?)p.Attribute("urn") == urn))
                container.Add(new XElement(package3d));
        }

        // Layers the pasted elements may use and this library lacks (user layers above 100).
        var layers = Drawing.Element("layers");
        if (layers is not null)
        {
            var have = layers.Elements("layer").Select(l => (string?)l.Attribute("number")).ToHashSet();
            foreach (var layer in clipboard.Layers.Where(l => !have.Contains((string?)l.Attribute("number"))))
            {
                var number = (int?)layer.Attribute("number") ?? 0;
                var after = layers.Elements("layer").LastOrDefault(l => ((int?)l.Attribute("number") ?? 0) < number);
                if (after is null)
                    layers.AddFirst(new XElement(layer));
                else
                    after.AddAfterSelf(new XElement(layer));
            }
        }

        return $"Pasted {clipboard.Describe()}" + (notes.Count > 0 ? ": " + string.Join("; ", notes) : "");
    }

    private string UniqueName(LibraryKind kind, string name)
    {
        for (var i = 2; ; i++)
        {
            var candidate = $"{name}_{i}";
            if (!Contains(kind, candidate))
                return candidate;
        }
    }

    // New elements go in name order, as Eagle keeps them.
    private static void InsertSorted(XElement library, LibraryKind kind, XElement element)
    {
        var container = kind switch
        {
            LibraryKind.Package => GetOrAdd(library, "packages", "description"),
            LibraryKind.Symbol => GetOrAdd(library, "symbols", "description", "packages", "packages3d"),
            _ => GetOrAdd(library, "devicesets", "description", "packages", "packages3d", "symbols"),
        };
        var name = (string?)element.Attribute("name") ?? "";
        var next = container.Elements(ElementName(kind))
            .FirstOrDefault(e => string.Compare((string?)e.Attribute("name"), name, StringComparison.OrdinalIgnoreCase) > 0);
        if (next is null)
            container.Add(element);
        else
            next.AddBeforeSelf(element);
    }

    private static XElement GetOrAdd(XElement parent, string name, params string[] before)
    {
        if (parent.Element(name) is { } existing)
            return existing;
        var created = new XElement(name);
        var anchor = parent.Elements().LastOrDefault(e => before.Contains(e.Name.LocalName));
        if (anchor is null)
            parent.AddFirst(created);
        else
            anchor.AddAfterSelf(created);
        return created;
    }
}
