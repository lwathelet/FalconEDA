using FalconEDA.Core;

namespace FalconEDA.Commands;

public static partial class CommandExecutor
{
    // UPDATE: the schematic's copies of its libraries take what the library files have now (after editing a
    // library, say); UPDATE name does it for one library. Parts keep their connections, by pin name or position.
    private static string UpdateCommand(Editor editor, Command command)
    {
        var provider = editor.LibraryProvider ?? throw new CommandException("UPDATE: no library folders are set (Options, Library folders).");
        var names = command.Arguments.Count > 0
            ? command.Arguments.Select(a => Path.GetFileNameWithoutExtension(ArgumentText(a))).ToList()
            : editor.Schematic.Libraries.Values.Select(l => l.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var loaded = new List<Library>();
        var notFound = new List<string>();
        foreach (var name in names)
        {
            if (editor.Schematic.Libraries.Values.All(l => !l.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new CommandException($"UPDATE: the schematic does not use a library {name}.");
            if (provider.Load(name) is { } library)
                loaded.Add(library);
            else
                notFound.Add(name);
        }
        if (loaded.Count == 0)
            return $"UPDATE: none of the libraries is in the library folders ({string.Join(", ", notFound)}).";

        editor.Checkpoint(allSheets: true);
        var lost = new List<string>();
        var missing = new List<string>();
        foreach (var library in loaded)
        {
            var (l, m) = editor.Schematic.UpdateLibrary(library);
            lost.AddRange(l);
            missing.AddRange(m);
        }
        editor.NotifyChanged();
        var said = $"UPDATE: {string.Join(", ", loaded.Select(l => l.Name))} updated";
        if (notFound.Count > 0)
            said += $"; not in the library folders: {string.Join(", ", notFound)}";
        if (missing.Count > 0)
            said += $"; the library no longer has the device of {string.Join(", ", missing)} (left as they were)";
        if (lost.Count > 0)
            said += $"; not connected any more: {string.Join(", ", lost)}";
        return said;
    }
}
