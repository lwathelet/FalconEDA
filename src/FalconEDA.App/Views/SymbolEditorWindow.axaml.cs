using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using FalconEDA.App.ViewModels;
using FalconEDA.Commands;
using FalconEDA.IO;

namespace FalconEDA.App.Views;

/// <summary>
/// The symbol and package editor, opened from a library: a symbol's drawing and pins, or a package's drawing,
/// pads, SMDs and holes, edited with the schematic's drawing commands and PIN, PAD, SMD and HOLE. Ctrl+S writes
/// it into the library and saves the library file; closing the window writes it into the library (which asks
/// to save when it is closed).
/// </summary>
public partial class SymbolEditorWindow : Window
{
    private readonly LibraryDocument _library;
    private readonly string _symbol;
    private readonly LibraryKind _kind;
    private readonly Action _applied;

    public SymbolEditorWindow()
    {
        InitializeComponent();
        WindowSizing.FitToScreen(this, compact: true);
        _library = LibraryDocument.New();
        _symbol = "";
        _applied = () => { };
    }

    public SymbolEditorWindow(LibraryDocument library, string symbol, Action applied)
        : this(library, LibraryKind.Symbol, symbol, applied)
    {
    }

    public SymbolEditorWindow(LibraryDocument library, LibraryKind kind, string symbol, Action applied)
    {
        InitializeComponent();
        WindowSizing.FitToScreen(this, compact: true);
        _library = library;
        _kind = kind;
        _symbol = symbol;
        _applied = applied;
        FalconEDA.App.Controls.CommandCompletion.Attach(this, CommandBox, FalconEDA.Commands.CommandExecutor.CommandNames);
        // Enter runs the line; in code, so the list of commands (which takes Enter while one is picked) comes first.
        CommandBox.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter && DataContext is SymbolEditorViewModel model)
            {
                model.RunCommandCommand.Execute(null);
                e.Handled = true;
            }
        };

        var vm = new SymbolEditorViewModel(library.Open(kind, symbol), library.Name);
        DataContext = vm;
        FalconEDA.App.Controls.PaletteState.Attach(this, vm.Editor);
        // RUN: a ULP on what is on this sheet now; what it hands back runs here.
        var settings = FalconEDA.App.Services.AppSettings.Load();
        vm.Editor.ScriptFolders = settings.ScriptFolders;
        vm.Editor.UlpFolders = settings.UlpFolders;
        vm.Editor.RunUlp = (name, arguments, execute) => FalconEDA.App.Services.UlpRunner.Run(this, settings,
            FalconEDA.App.Services.LibraryUlp.ForSheet(library, symbol, vm.Editor.Sheet), name, arguments, execute, text => vm.Status = text);
        EditorView.CursorMoved += p => vm.UpdateCoordinates(p);
        vm.Editor.TextRequested += async () => await AskTextAsync(vm);
        vm.Editor.TextInputRequested += async (title, prompt, text, answer) =>
        {
            var result = await new InputDialog(title, prompt, text).ShowDialog<InputResult?>(this);
            if (result is { Text.Length: > 0 })
                answer(result.Text);
            CommandBox.Focus();
        };
        vm.Editor.ChoiceRequested += async (title, prompt, choices, answer) =>
        {
            var choice = await new ChooseDialog(title, prompt, choices).ShowDialog<string?>(this);
            if (choice is not null)
                answer(choice);
            CommandBox.Focus();
        };
        ChangeButton.Flyout = ChangeMenu.Build(vm.Editor, text => vm.RunTextCommand.Execute(text));
        vm.Editor.PatternDialogRequested += async () =>
        {
            var options = await new PatternDialog().ShowDialog<FalconEDA.Commands.PatternOptions?>(this);
            if (options is not null)
            {
                try
                {
                    vm.Status = CommandExecutor.StartPattern(vm.Editor, options);
                }
                catch (CommandException ex)
                {
                    vm.Status = "Error: " + ex.Message;
                }
            }
            CommandBox.Focus();
        };
        vm.Editor.InfoRequested += async info =>
        {
            var said = await InfoWindow.ShowAsync(this, vm.Editor, info);
            if (said.Length > 0)
                vm.Status = said;
            CommandBox.Focus();
        };
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
        Opened += (_, _) => CommandBox.Focus();
        Closing += (_, _) => Apply();
    }

    private SymbolEditorViewModel? ViewModel => DataContext as SymbolEditorViewModel;

    // Writes the symbol into the library (one step to undo there).
    private bool Apply()
    {
        if (ViewModel is not { } vm || !_library.Apply(_kind, _symbol, vm.Editor.Sheet))
            return false;
        _applied();
        return true;
    }

    /// <summary>Pinout from a picture: reads a datasheet's pinout (OCR or an AI's answer) and places the pins.</summary>
    private async void OnPinout(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;
        var pins = await new PinoutWindow("Create pins").ShowDialog<System.Collections.Generic.IReadOnlyList<FalconEDA.Core.PinoutPin>?>(this);
        if (pins is not null)
            vm.Status = CommandExecutor.AddPinout(vm.Editor, pins);
        CommandBox.Focus();
    }

    /// <summary>Visible layers: the board layers of a package, the schematic layers of a symbol.</summary>
    // Run ULP...: a ULP picked, RUN with it.
    private async void OnRunUlp(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SymbolEditorViewModel vm)
            return;
        var said = await FalconEDA.App.Services.LibraryUlp.PickAndRunAsync(this,
            () => FalconEDA.App.Services.LibraryUlp.ForSheet(_library, _symbol, vm.Editor.Sheet),
            line =>
            {
                var result = "";
                foreach (var command in FalconEDA.Commands.CommandParser.Parse(line))
                    result = FalconEDA.Commands.CommandExecutor.Execute(vm.Editor, command);
                return result;
            },
            text => vm.Status = text);
        if (said is not null)
            vm.Status = said;
        CommandBox.Focus();
    }

    private async void OnLayers(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;
        Func<FalconEDA.Core.Layer, bool> shown = vm.IsPackage
            ? l => l.Number is >= 1 and <= 52 or >= 100
            : FalconEDA.Core.Schematic.IsSchematicLayer;
        // Each tick shows at once; OK keeps it (DISPLAY), Cancel brings back what was shown.
        void Live(System.Collections.Generic.IReadOnlyList<int> layers)
        {
            foreach (var number in layers)
            {
                if (vm.Editor.Schematic.Layers.FirstOrDefault(l => l.Number == Math.Abs(number)) is { } layer)
                    layer.Visible = number > 0;
            }
            vm.Editor.NotifyChanged();
        }
        var visible = await new LayersDialog(vm.Editor.Schematic.Layers, shown, Live).ShowDialog<System.Collections.Generic.List<int>?>(this);
        if (visible is not null)
        {
            // DISPLAY changes only the layers listed; those of the other kind stay as they are.
            var hidden = vm.Editor.Schematic.Layers.Where(shown).Select(l => l.Number).Where(n => !visible.Contains(n));
            vm.RunTextCommand.Execute("DISPLAY " + string.Join(" ", visible.Select(n => n.ToString()).Concat(hidden.Select(n => "-" + n))));
        }
        CommandBox.Focus();
    }

    private async void OnSave(object? sender, RoutedEventArgs e) => await SaveAsync();

    private Task SaveAsync()
    {
        if (ViewModel is not { } vm)
            return Task.CompletedTask;
        Apply();
        if (_library.Path is null)
        {
            vm.Status = "Written into the library; the library has no file yet: save it from the library window (Save as).";
            return Task.CompletedTask;
        }
        _library.Save();
        _applied();
        vm.Status = $"{(_kind == LibraryKind.Package ? "Package" : "Symbol")} {_symbol} saved in {_library.Path}";
        vm.OnTitleChanged();
        return Task.CompletedTask;
    }

    private async Task AskTextAsync(SymbolEditorViewModel vm)
    {
        var answer = await new InputDialog("TEXT", "Text to place (>NAME and >VALUE show the part's name and value):", ">NAME").ShowDialog<InputResult?>(this);
        if (answer is { Text.Length: > 0 })
            vm.RunTextCommand.Execute($"TEXT '{answer.Text.Replace("'", "''")}'");
        CommandBox.Focus();
    }

    private async void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;
        var editingText = !string.IsNullOrEmpty(CommandBox.Text);
        switch (e.KeyModifiers, e.Key)
        {
            case (KeyModifiers.None, Key.Escape):
                vm.CancelCommand.Execute(null);
                break;
            case (KeyModifiers.None, Key.Delete) when !editingText && !vm.Editor.Selection.IsEmpty:
                CommandExecutor.DeleteSelection(vm.Editor);
                break;
            case (KeyModifiers.Control, Key.Z) when !editingText:
                vm.RunTextCommand.Execute("UNDO");
                break;
            case (KeyModifiers.Control, Key.Y) when !editingText:
                vm.RunTextCommand.Execute("REDO");
                break;
            case (KeyModifiers.Control, Key.S):
                await SaveAsync();
                break;
            case (KeyModifiers.None, Key.F5):
                vm.RunTextCommand.Execute("WINDOW FIT");
                break;
            case (KeyModifiers.None, Key.F6):
                vm.RunTextCommand.Execute("GRID");
                break;
            case (KeyModifiers.None, Key.F7):
                vm.RunTextCommand.Execute("MOVE");
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
