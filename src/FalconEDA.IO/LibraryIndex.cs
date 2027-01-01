using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace FalconEDA.IO;

/// <summary>One device in a library file: what ADD and the library browser search.</summary>
public sealed record DeviceEntry(
    string Library,
    string LibraryPath,
    string DeviceSet,
    string Device,
    string Package,
    string Prefix,
    string Description,
    int Gates,
    string Attributes = "",
    string Technology = "")
{
    /// <summary>
    /// The name ADD takes before the @: device set, technology and package variant, e.g. R-EU_R0402 or L-EU_15N_L0402;
    /// a * in the device set name is where the technology goes (74*00N).
    /// </summary>
    public string FullName => FullNameOf(DeviceSet, Technology, Device);

    public static string FullNameOf(string deviceSet, string technology, string device) => FalconEDA.Core.DeviceNames.FullName(deviceSet, technology, device);

    /// <summary>The argument for ADD, e.g. R-EU_R0402@rcl.</summary>
    public string AddName => $"{FullName}@{Library}";
}

/// <summary>
/// The devices of all library files in the library folders. Reading hundreds of megabytes of libraries
/// takes a while, so what was found is kept in a cache file and only changed files are read again.
/// </summary>
public sealed class LibraryIndex
{
    private const int CacheVersion = 5;

    private LibraryIndex(IReadOnlyList<DeviceEntry> entries, IReadOnlyDictionary<string, string> paths)
    {
        Entries = entries;
        Paths = paths;
    }

    public static LibraryIndex Empty { get; } = new(Array.Empty<DeviceEntry>(), new Dictionary<string, string>());

    public IReadOnlyList<DeviceEntry> Entries { get; }

    /// <summary>Library file by library name (the file name without .lbr). Where two folders have the same name, the first folder wins.</summary>
    public IReadOnlyDictionary<string, string> Paths { get; }

    /// <summary>Indexes every .lbr in <paramref name="folders"/>, using and updating the cache file.</summary>
    public static LibraryIndex Build(IEnumerable<string> folders, string cacheFile, IProgress<(int Done, int Total)>? progress = null)
    {
        var cache = LoadCache(cacheFile);
        var files = folders.Where(Directory.Exists)
            .SelectMany(f => Directory.EnumerateFiles(f, "*.lbr"))
            .ToList();

        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<DeviceEntry>();
        var newCache = new Dictionary<string, CachedFile>();
        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            var library = Path.GetFileNameWithoutExtension(file);
            if (!paths.TryAdd(library, file))
                continue;

            var info = new FileInfo(file);
            if (!cache.TryGetValue(file, out var cached) || cached.Size != info.Length || cached.Modified != info.LastWriteTimeUtc.Ticks)
                cached = new CachedFile(info.Length, info.LastWriteTimeUtc.Ticks, ReadDevices(file, library));
            newCache[file] = cached;
            entries.AddRange(cached.Entries);
            progress?.Report((i + 1, files.Count));
        }

        SaveCache(cacheFile, newCache);
        return new LibraryIndex(entries, paths);
    }

    /// <summary>Devices whose name, library, package or description contain every word of <paramref name="text"/>.</summary>
    public IEnumerable<DeviceEntry> Search(string text, bool inAttributes = false)
    {
        // Each word must be found in the name, library, package or description. A word with * (any text) or
        // ? (one character) is a pattern for a whole field: R-EU* starts with R-EU, *0402 ends with 0402.
        var tests = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Matcher).ToList();
        return Entries.Where(e => tests.All(test => test(e.FullName) || test(e.Library) || test(e.Package) || test(e.Description)
            || inAttributes && e.Attributes.Split('\n').Any(test)));
    }

    private static Func<string, bool> Matcher(string word)
    {
        if (word.IndexOfAny(['*', '?']) < 0)
            return field => field.Contains(word, StringComparison.OrdinalIgnoreCase);
        var pattern = "^" + System.Text.RegularExpressions.Regex.Escape(word).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        var regex = new System.Text.RegularExpressions.Regex(pattern,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        return regex.IsMatch;
    }

    /// <summary>Reads only the device sets of a library file, skipping symbols and packages.</summary>
    private static List<DeviceEntry> ReadDevices(string path, string library)
    {
        var entries = new List<DeviceEntry>();
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, IgnoreWhitespace = true };
            // Old binary libraries are turned into XML first.
            using var binary = File.OpenRead(path);
            using var reader = EagleBinaryLibrary.IsBinary(binary)
                ? EagleBinaryLibrary.Read(binary).CreateReader()
                : XmlReader.Create(path, settings);
            // Skip and ReadFrom leave the reader on the next node already, so it is only moved on by hand otherwise.
            reader.Read();
            while (!reader.EOF)
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    reader.Read();
                    continue;
                }
                if (reader.Name is "packages" or "symbols" or "packages3d")
                {
                    reader.Skip();
                    continue;
                }
                if (reader.Name != "deviceset")
                {
                    reader.Read();
                    continue;
                }

                var deviceSet = (XElement)XNode.ReadFrom(reader);
                var name = (string?)deviceSet.Attribute("name") ?? "";
                var prefix = (string?)deviceSet.Attribute("prefix") ?? "";
                var description = PlainText((string?)deviceSet.Element("description") ?? "");
                var gates = deviceSet.Element("gates")?.Elements("gate").Count() ?? 0;
                foreach (var device in deviceSet.Element("devices")?.Elements("device") ?? [])
                {
                    // One entry per technology, with its attribute values (part numbers, values...) for searching.
                    var technologies = device.Element("technologies")?.Elements("technology").ToList() ?? [];
                    if (technologies.Count == 0)
                        technologies = [new XElement("technology", new XAttribute("name", ""))];
                    foreach (var technology in technologies)
                    {
                        var attributes = string.Join("\n", technology.Elements("attribute")
                            .Select(a => (string?)a.Attribute("value") ?? "").Where(v => v.Length > 0).Distinct());
                        entries.Add(new DeviceEntry(library, path, name, (string?)device.Attribute("name") ?? "",
                            (string?)device.Attribute("package") ?? "", prefix, description, gates, attributes,
                            (string?)technology.Attribute("name") ?? ""));
                    }
                }
            }
        }
        catch (Exception e) when (e is XmlException or InvalidDataException or IOException or ArgumentException)
        {
            // Broken files are left out of the index.
        }
        return entries;
    }

    /// <summary>Eagle descriptions are small HTML documents; the index keeps a short plain-text version.</summary>
    private static string PlainText(string html)
    {
        var text = Regex.Replace(html, "<[^>]+>", " ");
        text = System.Net.WebUtility.HtmlDecode(text);
        text = Regex.Replace(text, @"\s+", " ").Trim();
        return text.Length > 300 ? text[..300] : text;
    }

    private sealed record CachedFile(long Size, long Modified, List<DeviceEntry> Entries);

    private sealed record CacheContent(int Version, Dictionary<string, CachedFile> Files);

    private static Dictionary<string, CachedFile> LoadCache(string cacheFile)
    {
        try
        {
            if (File.Exists(cacheFile)
                && JsonSerializer.Deserialize<CacheContent>(File.ReadAllText(cacheFile)) is { Version: CacheVersion } content)
                return content.Files;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // A damaged cache is simply rebuilt.
        }
        return new Dictionary<string, CachedFile>();
    }

    private static void SaveCache(string cacheFile, Dictionary<string, CachedFile> files)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
            File.WriteAllText(cacheFile, JsonSerializer.Serialize(new CacheContent(CacheVersion, files)));
        }
        catch (IOException)
        {
            // Without a cache the next start only takes longer.
        }
    }
}
