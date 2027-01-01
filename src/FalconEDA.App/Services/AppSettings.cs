using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace FalconEDA.App.Services;

/// <summary>FalconEDA's settings, kept in %APPDATA%\FalconEDA\settings.json.</summary>
public sealed class AppSettings
{
    private static readonly string FilePath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FalconEDA", "settings.json");

    /// <summary>Folders with library files (.lbr). Only local folders: FalconEDA has no cloud libraries.</summary>
    public List<string> LibraryFolders { get; set; } = new() { @"C:\Wattlet\R&D\eagle\lbr" };

    /// <summary>Folders SCRIPT looks in for scripts (.scr), after the design's own folder.</summary>
    public List<string> ScriptFolders { get; set; } = DefaultFolders("scripts");

    /// <summary>Folders RUN looks in for ULPs (.ulp), after the design's own folder.</summary>
    public List<string> UlpFolders { get; set; } = DefaultFolders("ulps");

    /// <summary>What ULPs keep between runs (cfgset/cfgget).</summary>
    public Dictionary<string, string> UlpConfig { get; set; } = new();

    // Documents\EAGLE\scripts or ulps, where Eagle keeps the user's own, when it is there.
    private static List<string> DefaultFolders(string name)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "EAGLE", name);
        return Directory.Exists(folder) ? [folder] : [];
    }

    /// <summary>How the editors behave and what they show (Options, Settings).</summary>
    public FalconEDA.Commands.EditorOptions Editor { get; set; } = new();

    /// <summary>The last print settings (File, Print).</summary>
    public PrintOptions Print { get; set; } = new();

    /// <summary>Keys that run commands (Options, Assign), as Eagle's ASSIGN.</summary>
    public List<KeyAssignment> KeyAssignments { get; set; } = DefaultAssignments();

    public static List<KeyAssignment> DefaultAssignments() =>
    [
        new() { Key = "F5", Command = "WINDOW FIT" },
        new() { Key = "F6", Command = "GRID;" },
        new() { Key = "F7", Command = "MOVE" },
        new() { Key = "F8", Command = "SPLIT" },
        new() { Key = "F9", Command = "UNDO" },
        new() { Key = "Shift+Ctrl+A", Command = "ADD" },
        new() { Key = "Shift+Ctrl+C", Command = "COPY" },
        new() { Key = "Ctrl+D", Command = "DELETE" },
        new() { Key = "Ctrl+G", Command = "GROUP" },
        new() { Key = "Shift+Ctrl+I", Command = "INVOKE" },
        new() { Key = "Ctrl+M", Command = "MOVE" },
        new() { Key = "Alt+N", Command = "NET" },
        new() { Key = "Shift+Ctrl+N", Command = "NAME" },
        new() { Key = "Shift+Ctrl+P", Command = "POLYGON" },
        new() { Key = "Ctrl+T", Command = "TEXT" },
        new() { Key = "Shift+Ctrl+V", Command = "VALUE" },
        new() { Key = "Ctrl+W", Command = "WIRE" },
    ];

    /// <summary>Keys that run commands in the board window: a list of their own, as the commands differ.</summary>
    public List<KeyAssignment> BoardKeyAssignments { get; set; } = DefaultBoardAssignments();

    public static List<KeyAssignment> DefaultBoardAssignments() =>
    [
        new() { Key = "F7", Command = "MOVE" },
        new() { Key = "F8", Command = "SPLIT" },
        new() { Key = "F9", Command = "UNDO" },
        new() { Key = "Ctrl+D", Command = "DELETE" },
        new() { Key = "Ctrl+G", Command = "GROUP" },
        new() { Key = "Ctrl+M", Command = "MOVE" },
        new() { Key = "Shift+Ctrl+N", Command = "NAME" },
        new() { Key = "Shift+Ctrl+P", Command = "POLYGON" },
        new() { Key = "Ctrl+T", Command = "TEXT" },
        new() { Key = "Shift+Ctrl+V", Command = "VALUE" },
        new() { Key = "Ctrl+W", Command = "WIRE" },
    ];

    /// <summary>Schematics opened or saved lately, newest first (File, Open recent).</summary>
    public List<string> RecentFiles { get; set; } = new();

    private const int MaxRecentFiles = 10;

    /// <summary>Puts <paramref name="path"/> first in the recent files and saves the settings.</summary>
    /// <summary>The parts last chosen in the ADD window, newest first, as ADD names (device@library).</summary>
    public List<string> RecentParts { get; set; } = new();

    public void AddRecentPart(string name)
    {
        RecentParts.RemoveAll(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));
        RecentParts.Insert(0, name);
        if (RecentParts.Count > 20)
            RecentParts.RemoveRange(20, RecentParts.Count - 20);
        TrySave();
    }

    public void AddRecent(string path)
    {
        var full = Path.GetFullPath(path);
        RecentFiles.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, full);
        if (RecentFiles.Count > MaxRecentFiles)
            RecentFiles.RemoveRange(MaxRecentFiles, RecentFiles.Count - MaxRecentFiles);
        TrySave();
    }

    public void RemoveRecent(string path)
    {
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        TrySave();
    }

    // The recent files are a convenience: not being able to store them must not stop opening or saving.
    private void TrySave()
    {
        try
        {
            Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) is { } settings)
                return settings;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // Damaged settings fall back to the defaults.
        }
        return new AppSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>A key and the command it runs, e.g. F7 and MOVE.</summary>
public sealed class KeyAssignment
{
    public string Key { get; set; } = "";
    public string Command { get; set; } = "";
}
