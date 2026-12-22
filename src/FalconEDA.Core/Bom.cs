using System.Text;
using System.Text.RegularExpressions;

namespace FalconEDA.Core;

/// <summary>One line of the bill of materials: identical parts together.</summary>
public sealed record BomRow(string Value, string Device, string Package, string Mnf, string Ref, bool Dnp, IReadOnlyList<string> Parts)
{
    public int Quantity => Parts.Count;
}

/// <summary>
/// BOM: the bill of materials. Parts with the same value, device, package, manufacturer number, reference
/// and DNP state make one line. Parts without a package (frames, supply symbols) and parts set out of the BOM
/// (CHANGE BOM OFF) are left out; DNP parts are listed on lines of their own, marked DNP.
/// </summary>
public static class Bom
{
    public static readonly string[] Columns = ["Qty", "Value", "Device", "Package", "MNF", "REF", "DNP", "Parts"];

    public static IReadOnlyList<BomRow> Build(Schematic schematic, bool includeDnp = true)
    {
        var lines = new List<(string Value, string Device, string Package, string Mnf, string Ref, bool Dnp, string Part)>();
        foreach (var part in schematic.Parts.Values)
        {
            // Not fitted in the current assembly variant counts as DNP.
            var dnp = Values.IsDnp(part) || !schematic.Populated(part);
            if (Values.IsNoBom(part) || !includeDnp && dnp)
                continue;
            if (!schematic.Libraries.TryGetValue(part.LibraryKey, out var library)
                || !library.DeviceSets.TryGetValue(part.DeviceSet, out var deviceSet)
                || !deviceSet.Devices.TryGetValue(part.Device, out var device))
                continue;

            var fromLibrary = schematic.TechnologyAttributes(part);
            string Attribute(string name) =>
                (part.Attributes.TryGetValue(name, out var own) ? own : fromLibrary.GetValueOrDefault(name, "")).Trim();

            var package = device.Package.Length > 0 ? device.Package : Attribute("PACKAGE");
            if (package.Length == 0)
                continue;

            var value = (schematic.VariantOf(part)?.Value ?? part.Value) is { Length: > 0 } v ? v.Trim() : Attribute(Values.Val);
            var deviceName = deviceSet.Name.Replace("*", schematic.TechnologyOf(part)) + device.Name;
            lines.Add((value, deviceName, package, Attribute(Values.Mnf), Attribute(Values.Ref), dnp, part.Name));
        }

        return lines
            .GroupBy(l => (l.Value, l.Device, l.Package, l.Mnf, l.Ref, l.Dnp))
            .Select(g => new BomRow(g.Key.Value, g.Key.Device, g.Key.Package, g.Key.Mnf, g.Key.Ref, g.Key.Dnp,
                g.Select(l => l.Part).OrderBy(p => p, NaturalOrder.Instance).ToList()))
            .OrderBy(r => r.Dnp)
            .ThenBy(r => r.Parts[0], NaturalOrder.Instance)
            .ToList();
    }

    /// <summary>The BOM as CSV with ";" between fields (what Excel expects in most of Europe), quoted where needed.</summary>
    public static string ToCsv(IReadOnlyList<BomRow> rows, char separator = ';')
    {
        var text = new StringBuilder();
        void Line(IEnumerable<string> fields) => text.Append(string.Join(separator, fields.Select(f => Quote(f, separator)))).Append("\r\n");
        Line(Columns);
        foreach (var row in rows)
            Line(Fields(row));
        return text.ToString();
    }

    /// <summary>Tab-separated, for pasting into a spreadsheet.</summary>
    public static string ToTabs(IReadOnlyList<BomRow> rows) =>
        string.Join("\r\n", new[] { Columns }.Concat(rows.Select(Fields)).Select(f => string.Join('\t', f))) + "\r\n";

    public static string[] Fields(BomRow row) =>
        [row.Quantity.ToString(), row.Value, row.Device, row.Package, row.Mnf, row.Ref, row.Dnp ? "DNP" : "", string.Join(", ", row.Parts)];

    private static string Quote(string field, char separator) =>
        field.IndexOfAny([separator, '"', '\r', '\n']) >= 0 ? "\"" + field.Replace("\"", "\"\"") + "\"" : field;
}

/// <summary>Orders names as people do: R2 before R10.</summary>
public sealed class NaturalOrder : IComparer<string>
{
    public static readonly NaturalOrder Instance = new();

    public int Compare(string? x, string? y)
    {
        var a = Regex.Split(x ?? "", "([0-9]+)");
        var b = Regex.Split(y ?? "", "([0-9]+)");
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            var c = i % 2 == 1 && a[i].Length > 0 && b[i].Length > 0
                ? decimal.Parse(a[i]).CompareTo(decimal.Parse(b[i]))
                : string.Compare(a[i], b[i], StringComparison.OrdinalIgnoreCase);
            if (c != 0)
                return c;
        }
        return a.Length.CompareTo(b.Length);
    }
}
