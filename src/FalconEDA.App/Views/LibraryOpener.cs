using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace FalconEDA.App.Views;

/// <summary>
/// OPEN and the menus: a library file in the library editor. One window per file, shared by the schematic and
/// board windows, so a library already open is brought to the front instead of being opened twice.
/// </summary>
public static class LibraryOpener
{
    private static readonly Dictionary<string, LibraryWindow> Windows = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The library window of this file, opened if it is not yet, and brought to the front.</summary>
    public static LibraryWindow Show(string path)
    {
        path = Path.GetFullPath(path);
        if (!Windows.TryGetValue(path, out var window))
        {
            window = new LibraryWindow(FalconEDA.IO.LibraryDocument.Load(path));
            Windows[path] = window;
            window.Closed += (_, _) => Windows.Remove(path);
            window.Show();
        }
        window.Activate();
        return window;
    }

    /// <summary>
    /// The file OPEN means: a path (with or without .lbr, from the design's folder), else a library of that name
    /// in the library folders.
    /// </summary>
    public static string? Find(string name, IEnumerable<string> libraryFolders, string? designFolder)
    {
        name = name.Trim().Trim('\'', '"');
        var file = name.EndsWith(".lbr", StringComparison.OrdinalIgnoreCase) ? name : name + ".lbr";
        foreach (var candidate in new[] { file, designFolder is null ? null : Path.Combine(designFolder, file) })
            if (candidate is not null && File.Exists(candidate))
                return Path.GetFullPath(candidate);
        var plain = Path.GetFileName(file);
        foreach (var folder in libraryFolders.Where(Directory.Exists))
        {
            var match = Directory.EnumerateFiles(folder, "*.lbr")
                .FirstOrDefault(f => string.Equals(Path.GetFileName(f), plain, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                return match;
        }
        return null;
    }

    /// <summary>OPEN: the library named, or the ones chosen in a file dialog when no name is given. Returns the status text.</summary>
    public static async Task<string> OpenAsync(Window owner, string? name, IReadOnlyList<string> libraryFolders, string? designFolder)
    {
        var paths = new List<string>();
        if (string.IsNullOrWhiteSpace(name))
        {
            var folder = libraryFolders.FirstOrDefault(Directory.Exists);
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open library",
                AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("Library") { Patterns = ["*.lbr"] }],
                SuggestedStartLocation = folder is null ? null : await owner.StorageProvider.TryGetFolderFromPathAsync(folder),
            });
            paths.AddRange(files.Select(f => f.TryGetLocalPath()).OfType<string>());
            if (paths.Count == 0)
                return "";
        }
        else
        {
            var path = Find(name, libraryFolders, designFolder);
            if (path is null)
                return $"There is no library {name.Trim()} in the design's folder or the library folders.";
            paths.Add(path);
        }

        var opened = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                Show(path);
                opened.Add(Path.GetFileName(path));
            }
            catch (Exception ex) when (ex is IOException or System.Xml.XmlException or InvalidDataException or UnauthorizedAccessException)
            {
                return $"Could not open {path}: {ex.Message}";
            }
        }
        return $"{string.Join(", ", opened)} opened in the library editor.";
    }
}
