using FalconEDA.Core;

namespace FalconEDA.Commands;

public static partial class CommandExecutor
{
    // VARIANT: the assembly variants (see Eagle's).
    //   VARIANT                        the window to edit them
    //   VARIANT name                   that variant current (made if it is new); VARIANT '' the default
    //   VARIANT name = new             renamed
    //   VARIANT name DELETE            taken out
    //   VARIANT name part POPULATE|NOPOPULATE [value [technology]]   the part in that variant
    private static string VariantCommand(Editor editor, Command command)
    {
        var words = command.Arguments.Select(a => a switch
        {
            WordArgument w => w.Value,
            TextArgument t => t.Value,
            NumberArgument n => n.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => throw Unexpected("VARIANT", a),
        }).ToList();
        var schematic = editor.Schematic;
        if (words.Count == 0)
        {
            editor.RequestVariants();
            return "Assembly variants";
        }
        var name = words[0];
        if (words.Count == 1)
        {
            if (name.Length > 0 && !schematic.Variants.Contains(name))
            {
                if (!ValidName(name))
                    throw new CommandException($"VARIANT: '{name}' cannot be a variant's name.");
                editor.Checkpoint();
                schematic.Variants.Add(name);
            }
            else
                editor.Checkpoint();
            schematic.CurrentVariant = name;
            schematic.PartsModified = true;
            editor.NotifyChanged();
            return name.Length == 0 ? "The default assembly variant." : $"Assembly variant {name}.";
        }
        if (!schematic.Variants.Contains(name))
            throw new CommandException($"There is no assembly variant {name}.");
        if (words.Count == 3 && words[1] == "=")
        {
            RenameVariant(editor, name, words[2]);
            return $"Variant {name} is now {words[2]}.";
        }
        if (words.Count == 2 && words[1].Equals("DELETE", StringComparison.OrdinalIgnoreCase))
        {
            editor.Checkpoint();
            schematic.Variants.Remove(name);
            if (schematic.CurrentVariant == name)
                schematic.CurrentVariant = "";
            foreach (var part in schematic.Parts.Values.Where(p => p.Variants.ContainsKey(name)).ToList())
                schematic.Parts[part.Name] = part.WithVariantRenamed(name, null);
            schematic.PartsModified = true;
            editor.NotifyChanged();
            return $"Variant {name} deleted.";
        }
        if (words.Count >= 3)
        {
            var part = FindPart(editor, words[1]);
            var populate = words[2].ToUpperInvariant() switch
            {
                "POPULATE" => true,
                "NOPOPULATE" => false,
                _ => throw new CommandException("VARIANT name part POPULATE or NOPOPULATE [value [technology]]."),
            };
            var value = words.Count > 3 && words[3].Length > 0 ? words[3] : null;
            var technology = words.Count > 4 ? words[4] : null;
            editor.Checkpoint();
            schematic.Parts[part.Name] = part.WithVariant(name, new PartVariant(populate, value, technology));
            schematic.PartsModified = true;
            editor.NotifyChanged();
            return $"{part.Name} in {name}: {(populate ? "fitted" : "not fitted")}{(value is null ? "" : $", {value}")}.";
        }
        throw new CommandException("VARIANT: VARIANT name, VARIANT name = new, VARIANT name DELETE, or VARIANT name part POPULATE|NOPOPULATE [value [technology]].");
    }

    private static bool ValidName(string name) => name.Length > 0 && name.All(c => !char.IsWhiteSpace(c) && c != '\'' && c != ';');

    private static void RenameVariant(Editor editor, string old, string name)
    {
        var schematic = editor.Schematic;
        if (!ValidName(name) || schematic.Variants.Contains(name))
            throw new CommandException($"VARIANT: '{name}' cannot be the new name (taken, or not a name).");
        editor.Checkpoint();
        schematic.Variants[schematic.Variants.IndexOf(old)] = name;
        if (schematic.CurrentVariant == old)
            schematic.CurrentVariant = name;
        foreach (var part in schematic.Parts.Values.Where(p => p.Variants.ContainsKey(old)).ToList())
            schematic.Parts[part.Name] = part.WithVariantRenamed(old, name);
        schematic.PartsModified = true;
        editor.NotifyChanged();
    }

    /// <summary>
    /// The variants window's result, as one undo step: the variants in order, the current one, and for each part what
    /// each variant changes (parts not in <paramref name="changes"/> lose their variant changes).
    /// </summary>
    public static void SetVariants(Editor editor, IReadOnlyList<string> variants, string current,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, PartVariant>> changes)
    {
        var schematic = editor.Schematic;
        editor.Checkpoint();
        schematic.Variants.Clear();
        schematic.Variants.AddRange(variants);
        schematic.CurrentVariant = variants.Contains(current) ? current : "";
        foreach (var part in schematic.Parts.Values.ToList())
        {
            var wanted = changes.GetValueOrDefault(part.Name) ?? new Dictionary<string, PartVariant>();
            var updated = part;
            foreach (var variant in part.Variants.Keys.Where(k => !wanted.ContainsKey(k)).ToList())
                updated = updated.WithVariantRenamed(variant, null);
            foreach (var (variant, change) in wanted)
            {
                if (!updated.Variants.TryGetValue(variant, out var had) || had != change)
                    updated = updated.WithVariant(variant, change);
            }
            if (!ReferenceEquals(updated, part))
                schematic.Parts[part.Name] = updated;
        }
        schematic.PartsModified = true;
        editor.NotifyChanged();
    }
}
