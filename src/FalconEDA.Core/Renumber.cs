using System.Globalization;
using System.Text.RegularExpressions;

namespace FalconEDA.Core;

/// <summary>How RENUMBER orders and numbers the parts.</summary>
public sealed record RenumberOptions
{
    /// <summary>Rows top to bottom, left to right in a row (false: columns left to right, top to bottom in a column).</summary>
    public bool Rows { get; init; } = true;

    /// <summary>0 numbers on across sheets; 100 or 1000 starts sheet n at n×100+1 (R101 on sheet 1, R201 on sheet 2).</summary>
    public int SheetStep { get; init; }

    /// <summary>The first number (after the sheet's start when <see cref="SheetStep"/> is set).</summary>
    public int Start { get; init; } = 1;

    /// <summary>Parts closer than this (mm) across the reading direction count as one row (or column).</summary>
    public double Band { get; init; } = 5.08;

    /// <summary>Only these prefixes (R, C...), or all when empty.</summary>
    public IReadOnlyCollection<string> Prefixes { get; init; } = [];
}

/// <summary>
/// RENUMBER, as the CMD_renumber ULP: parts get new numbers in order of where they are, per prefix, sheet by sheet.
/// Only parts named prefix + number (R12, C3, U9) with a package are renumbered, so supply symbols and frames stay.
/// </summary>
public static partial class Renumber
{
    [GeneratedRegex(@"^(.*?[^0-9])([0-9]+)$")]
    private static partial Regex PrefixAndNumber();

    /// <summary>The new names, old name to new, for the parts whose name changes.</summary>
    public static IReadOnlyDictionary<string, string> Plan(Schematic schematic, RenumberOptions options)
    {
        // Each part is placed where its first gate is: its sheet and position.
        var places = new List<(Part Part, string Prefix, int Sheet, Point At)>();
        foreach (var part in schematic.Parts.Values)
        {
            var match = PrefixAndNumber().Match(part.Name);
            if (!match.Success)
                continue;
            var prefix = match.Groups[1].Value;
            if (options.Prefixes.Count > 0 && !options.Prefixes.Contains(prefix, StringComparer.OrdinalIgnoreCase))
                continue;
            if (schematic.Libraries.GetValueOrDefault(part.LibraryKey)?.DeviceSets.GetValueOrDefault(part.DeviceSet)?.Devices.GetValueOrDefault(part.Device) is not { Package.Length: > 0 })
                continue;
            for (var s = 0; s < schematic.Sheets.Count; s++)
            {
                if (schematic.Sheets[s].Instances.FirstOrDefault(i => i.Part == part.Name) is { } instance)
                {
                    places.Add((part, prefix, s, instance.Position));
                    break;
                }
            }
        }

        var names = new Dictionary<string, string>();
        foreach (var group in places.GroupBy(p => p.Prefix, StringComparer.Ordinal))
        {
            var number = options.Start;
            foreach (var sheet in group.GroupBy(p => p.Sheet).OrderBy(g => g.Key))
            {
                if (options.SheetStep > 0)
                    number = (sheet.Key + 1) * options.SheetStep + options.Start;
                foreach (var place in Ordered(sheet.ToList(), options))
                    names[place.Part.Name] = group.Key + (number++).ToString(CultureInfo.InvariantCulture);
            }
        }
        return names.Where(n => n.Key != n.Value).ToDictionary(n => n.Key, n => n.Value);
    }

    // Reading order: rows from the top (y falls), left to right within a row; or columns from the left.
    private static IEnumerable<(Part Part, string Prefix, int Sheet, Point At)> Ordered(List<(Part Part, string Prefix, int Sheet, Point At)> parts, RenumberOptions options)
    {
        double Across(Point p) => options.Rows ? -p.Y : p.X;
        double Along(Point p) => options.Rows ? p.X : -p.Y;
        var bands = new List<List<(Part Part, string Prefix, int Sheet, Point At)>>();
        foreach (var part in parts.OrderBy(p => Across(p.At)))
        {
            if (bands.Count > 0 && Across(part.At) - Across(bands[^1][0].At) <= options.Band)
                bands[^1].Add(part);
            else
                bands.Add([part]);
        }
        return bands.SelectMany(b => b.OrderBy(p => Along(p.At)));
    }

    /// <summary>Renames the parts as planned, in two steps so names that swap do not collide. Returns how many changed.</summary>
    public static int Apply(Schematic schematic, IReadOnlyDictionary<string, string> names)
    {
        var clash = names.Values.Where(n => schematic.Parts.ContainsKey(n) && !names.ContainsKey(n)).ToList();
        if (clash.Count > 0)
            throw new InvalidOperationException($"{string.Join(", ", clash.Take(5))} would be taken twice: those parts are not renumbered (no package or another prefix). Rename them first.");
        var temporary = names.Keys.ToDictionary(k => k, k => $"\u0001RENUMBER\u0001{k}");
        foreach (var (old, temp) in temporary)
            schematic.RenamePart(old, temp);
        foreach (var (old, temp) in temporary)
            schematic.RenamePart(temp, names[old]);
        return names.Count;
    }
}
