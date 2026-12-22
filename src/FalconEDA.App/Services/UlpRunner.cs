using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FalconEDA.App.Views;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.Ulp;

namespace FalconEDA.App.Services;

/// <summary>The design a ULP runs on: the board or schematic of the editor it is started from, and its other half.</summary>
public sealed class UlpContext
{
    /// <summary>The kind of editor: BRD, SCH, LBR, DEV, PAC or SYM (as script sections say it).</summary>
    public required string Kind { get; init; }
    public Board? Board { get; init; }
    public string? BoardPath { get; init; }
    public GridSettings? BoardGrid { get; init; }
    public Schematic? Schematic { get; init; }
    public string? SchematicPath { get; init; }
    public GridSettings? SchematicGrid { get; init; }
    public int Sheet { get; init; }

    /// <summary>In a library: the library, and the device set, package or symbol being edited.</summary>
    public UlpObject? Library { get; init; }
    public UlpObject? DeviceSet { get; init; }
    public UlpObject? Package { get; init; }
    public UlpObject? Symbol { get; init; }
    public string? DesignFolder { get; init; }
}

/// <summary>
/// RUN: finds a ULP, runs it on the design of the editor it was started from, and runs the commands it hands back
/// with exit("...") in that editor.
/// </summary>
public static class UlpRunner
{
    public static string Run(Window owner, AppSettings settings, UlpContext context, string name, IReadOnlyList<string> arguments,
        Func<string, string> execute, Action<string> status)
    {
        var path = ScriptFile.Find(name, ".ulp", context.DesignFolder, settings.UlpFolders)
            ?? throw new CommandException($"There is no ULP {name}.");
        var host = new AppUlpHost(owner, settings, context, path, status);
        int code;
        string? command;
        var variant = context.Schematic?.CurrentVariant;
        try
        {
            (code, command) = Interpreter.RunFile(host, path, arguments);
        }
        catch (UlpException ex)
        {
            throw new CommandException($"{Path.GetFileName(path)}: {ex}");
        }
        catch (IOException ex)
        {
            throw new CommandException($"{Path.GetFileName(path)}: {ex.Message}");
        }
        finally
        {
            // setvariant() lasts for the run only.
            if (context.Schematic is { } schematic && variant is not null)
                schematic.CurrentVariant = variant;
        }
        var label = Path.GetFileName(path);
        if (command is not null)
        {
            var said = ScriptFile.RunText(command, label, context.Kind, execute);
            return host.LastStatus is { Length: > 0 } s ? $"{s}  {said}" : said;
        }
        if (code != 0)
            return $"{label} ended with code {code}.";
        return host.LastStatus is { Length: > 0 } last ? last : $"{label} done.";
    }

    /// <summary>Waits for an async task on the UI thread while the app goes on (as Eagle's file dialogs block a ULP).</summary>
    internal static T Wait<T>(Task<T> task)
    {
        if (!task.IsCompleted)
        {
            using var done = new CancellationTokenSource();
            task.ContinueWith(_ => done.Cancel(), TaskScheduler.Default);
            Dispatcher.UIThread.MainLoop(done.Token);
        }
        return task.GetAwaiter().GetResult();
    }
}

/// <summary>What a ULP reaches in the app: the design, dialogs, files, settings.</summary>
internal sealed class AppUlpHost : IUlpHost
{
    private readonly Window _owner;
    private readonly AppSettings _settings;
    private readonly UlpContext _context;
    private readonly string _program;
    private readonly Action<string> _status;
    private readonly Lazy<UlpObject?> _board;
    private readonly Lazy<UlpModel.SchematicModel?> _schematic;

    public AppUlpHost(Window owner, AppSettings settings, UlpContext context, string program, Action<string> status)
    {
        _owner = owner;
        _settings = settings;
        _context = context;
        _program = program;
        _status = status;
        _board = new(() => context.Board is null ? null : UlpModel.Board(context.Board, context.BoardPath ?? "", context.BoardGrid));
        _schematic = new(() => context.Schematic is null ? null : UlpModel.Schematic(context.Schematic, context.SchematicPath ?? "", context.SchematicGrid));
    }

    public string? LastStatus { get; private set; }

    public UlpObject? Board => _context.Kind == "BRD" ? _board.Value : null;
    public UlpObject? Schematic => _context.Kind == "SCH" ? _schematic.Value?.Object : null;
    public UlpObject? Sheet => _context.Kind == "SCH" && _schematic.Value is { } s && _context.Schematic!.Sheets.Count > _context.Sheet ? s.Sheet(_context.Sheet) : null;
    public UlpObject? Library => _context.Library;
    public UlpObject? DeviceSet => _context.DeviceSet;
    public UlpObject? Package => _context.Package;
    public UlpObject? Symbol => _context.Symbol;
    public UlpObject? ProjectBoard => _board.Value;
    public UlpObject? ProjectSchematic => _schematic.Value?.Object;

    public string WorkFolder => _context.DesignFolder
        ?? Path.GetDirectoryName(_program)
        ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    public IReadOnlyList<string> UlpFolders => _settings.UlpFolders;

    public string? FindInclude(string fromFile, string name)
    {
        var here = Path.Combine(Path.GetDirectoryName(fromFile) ?? "", name);
        if (File.Exists(here))
            return here;
        return ScriptFile.Find(name, ".ulp", Path.GetDirectoryName(_program), _settings.UlpFolders);
    }

    public void Status(string text)
    {
        LastStatus = text;
        _status(text);
    }

    // printf with no output() open goes nowhere, as in Eagle.
    public void Print(string text)
    {
    }

    public int MessageBox(string text, string icon, IReadOnlyList<string> buttons) => UlpMessageBox.Show(_owner, text, icon, buttons);

    public int ShowDialog(DlgDialog dialog) => UlpDialogWindow.Run(dialog, _owner);

    public string PickFile(string kind, string title, string start, string filter)
    {
        var storage = _owner.StorageProvider;
        IStorageFolder? folder = null;
        var startFolder = Directory.Exists(start) ? start : Path.GetDirectoryName(start);
        if (!string.IsNullOrEmpty(startFolder) && Directory.Exists(startFolder))
            folder = UlpRunner.Wait(storage.TryGetFolderFromPathAsync(startFolder));
        var types = Filters(filter);
        string? Local(IStorageItem? item) => item is null ? null : StorageProviderExtensions.TryGetLocalPath(item);
        string? picked = kind switch
        {
            "directory" => Local(UlpRunner.Wait(storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, SuggestedStartLocation = folder })).FirstOrDefault()),
            "save" => Local(UlpRunner.Wait(storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = title,
                SuggestedStartLocation = folder,
                SuggestedFileName = File.Exists(start) || Path.HasExtension(start) ? Path.GetFileName(start) : null,
                FileTypeChoices = types,
            }))),
            _ => Local(UlpRunner.Wait(storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, SuggestedStartLocation = folder, FileTypeFilter = types })).FirstOrDefault()),
        };
        return picked?.Replace('\\', '/') ?? "";
    }

    // Eagle's filter "Text files (*.txt *.csv);;All files (*)" as file types.
    private static List<FilePickerFileType> Filters(string filter)
    {
        var types = new List<FilePickerFileType>();
        foreach (var part in filter.Split(";;", StringSplitOptions.RemoveEmptyEntries))
        {
            var open = part.IndexOf('(');
            var close = part.LastIndexOf(')');
            var patterns = (open >= 0 && close > open ? part[(open + 1)..close] : part).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (patterns.Count == 0)
                continue;
            types.Add(new FilePickerFileType(open > 0 ? part[..open].Trim() : string.Join(" ", patterns)) { Patterns = patterns });
        }
        return types;
    }

    public string ConfigGet(string name) => _settings.UlpConfig.GetValueOrDefault(Key(name), "");

    public void ConfigSet(string name, string value)
    {
        _settings.UlpConfig[Key(name)] = value;
        _settings.Save();
    }

    private static string Key(string name) => name.StartsWith("ULP:", StringComparison.Ordinal) ? name[4..] : name;

    // system(): another program runs only when the user says so.
    public int System(string command)
    {
        var answer = UlpMessageBox.Show(_owner, $"{Path.GetFileName(_program)} wants to run this program:\n\n{command}\n\nRun it?", "warning", ["&Run", "-&Do not run"]);
        if (answer != 0)
            return -1;
        try
        {
            var start = OperatingSystem.IsWindows()
                ? new ProcessStartInfo("cmd.exe", "/c " + command) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = WorkFolder }
                : new ProcessStartInfo("/bin/sh", ["-c", command]) { UseShellExecute = false, WorkingDirectory = WorkFolder };
            using var process = Process.Start(start);
            if (process is null)
                return -1;
            UlpRunner.Wait(process.WaitForExitAsync().ContinueWith(_ => 0));
            return process.ExitCode;
        }
        catch (Exception ex) when (ex is global::System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return -1;
        }
    }

    public bool InGroup(UlpObject item) => false;

    public string GetVariant() => _context.Schematic?.CurrentVariant ?? _context.Board?.CurrentVariant ?? "";

    // setvariant(): the schematic's current variant for the rest of the run; the runner puts it back afterwards.
    public bool SetVariant(string name)
    {
        if (_context.Schematic is not { } schematic || (name.Length > 0 && !schematic.Variants.Contains(name)))
            return false;
        schematic.CurrentVariant = name;
        return true;
    }
}

/// <summary>dlgMessageBox: a text with up to three buttons; '+' marks the default one, '-' the cancel one.</summary>
internal sealed class UlpMessageBox : Window
{
    private int _result = -1;

    private UlpMessageBox(string text, string icon, IReadOnlyList<string> buttons)
    {
        Title = icon switch { "warning" => "Warning", "error" => "Error", _ => "Information" };
        SizeToContent = SizeToContent.WidthAndHeight;
        MaxWidth = 700;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var cancel = buttons.Count - 1;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var defaultIndex = 0;
        for (var i = 0; i < buttons.Count; i++)
        {
            var label = buttons[i];
            if (label.StartsWith('+'))
            {
                defaultIndex = i;
                label = label[1..];
            }
            else if (label.StartsWith('-'))
            {
                cancel = i;
                label = label[1..];
            }
            else if (label.StartsWith("\\+") || label.StartsWith("\\-"))
                label = label[1..];
            var index = i;
            var button = new Button { Content = UlpDialogWindow.Plain(label), MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
            button.Click += (_, _) =>
            {
                _result = index;
                Close();
            };
            row.Children.Add(button);
        }
        for (var i = 0; i < row.Children.Count; i++)
        {
            ((Button)row.Children[i]).IsDefault = i == defaultIndex;
            ((Button)row.Children[i]).IsCancel = i == cancel;
        }
        _result = cancel;
        var mark = icon switch { "warning" => "⚠", "error" => "⛔", "info" => "ℹ", _ => "" };
        var body = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        if (mark.Length > 0)
            body.Children.Add(new TextBlock { Text = mark, FontSize = 28, VerticalAlignment = VerticalAlignment.Top });
        body.Children.Add(new SelectableTextBlock { Text = UlpDialogWindow.Plain(text, html: true), TextWrapping = TextWrapping.Wrap, MaxWidth = 560 });
        var root = new StackPanel { Margin = new Thickness(16), Spacing = 14 };
        root.Children.Add(body);
        root.Children.Add(row);
        Content = root;
        Opened += (_, _) =>
        {
            _result = cancel;
            ((Button)row.Children[defaultIndex]).Focus();
        };
        Closing += (_, _) => { };
    }

    public static int Show(Window owner, string text, string icon, IReadOnlyList<string> buttons)
    {
        var box = new UlpMessageBox(text, icon, buttons);
        var chosen = -1;
        box.Closed += (_, _) => chosen = box._result;
        UlpRunner.Wait(box.ShowDialog<object?>(owner).ContinueWith(_ => 0));
        return chosen;
    }
}
