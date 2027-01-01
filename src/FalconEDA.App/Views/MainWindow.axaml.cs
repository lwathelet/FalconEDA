using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FalconEDA.App.Services;
using FalconEDA.App.ViewModels;
using FalconEDA.Commands;
using FalconEDA.Core;
using NameScope = FalconEDA.Core.NameScope;

namespace FalconEDA.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        EditorView.CursorMoved += p => ViewModel?.UpdateCursor(p);
        EditorView.PartCommandRequested += (command, p, radius) => { ViewModel?.RunOnPart(command, p, radius); CommandBox.Focus(); };
        EditorView.PartLibraryRequested += OpenPartLibrary;

        // As in Eagle, the keyboard always goes to the command line, even after clicking in the drawing.
        FalconEDA.App.Controls.CommandCompletion.Attach(this, CommandBox, FalconEDA.Commands.CommandExecutor.CommandNames);
        // Enter runs the line, Up and Down go through the history; in code rather than key bindings, so the list of
        // commands (which takes these keys while it is open) comes first.
        CommandBox.KeyDown += (_, e) =>
        {
            var command = e.Key switch
            {
                Avalonia.Input.Key.Enter => ViewModel?.RunCommandCommand,
                Avalonia.Input.Key.Up => ViewModel?.HistoryPreviousCommand,
                Avalonia.Input.Key.Down => ViewModel?.HistoryNextCommand,
                _ => null,
            };
            if (command is null)
                return;
            // CHANGE on its own opens the property menu, as the wrench does.
            if (e.Key == Avalonia.Input.Key.Enter && CommandBox.Text?.Trim().TrimEnd(';').Trim() is { Length: > 0 } typed
                && !typed.Contains(' ') && FalconEDA.Commands.CommandExecutor.FullName(typed) == "CHANGE" && ChangeButton.Flyout is { } menu)
            {
                CommandBox.Text = "";
                menu.ShowAt(ChangeButton);
                e.Handled = true;
                return;
            }
            command.Execute(null);
            e.Handled = true;
        };
        Opened += (_, _) => CommandBox.Focus();
        SettingsDialog.Applied += EditorView.InvalidateVisual;
        Closed += (_, _) => SettingsDialog.Applied -= EditorView.InvalidateVisual;
        Activated += (_, _) => CommandBox.Focus();
        EditorView.PointerReleased += (_, _) => Dispatcher.UIThread.Post(() => CommandBox.Focus());

        // Tunnel so these win over the command line's own text undo.
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);

        DataContextChanged += (_, _) =>
        {
            if (ViewModel is { } model)
                FalconEDA.App.Controls.PaletteState.Attach(this, model.Editor);
            if (ViewModel is { } vm)
            {
                EditorView.Options = vm.Settings.Editor;
                vm.SaveAsRequested += async () => await SaveAsAsync();
                // SCRIPT and RUN: the schematic's folder first, then the folders set.
                vm.Editor.ScriptFolders = vm.Settings.ScriptFolders;
                vm.Editor.UlpFolders = vm.Settings.UlpFolders;
                vm.Editor.RunUlp = (name, arguments, execute) =>
                {
                    var schematicPath = vm.Editor.FilePath is { } file ? System.IO.Path.GetFullPath(file) : null;
                    var board = schematicPath is null ? null : _boards.Values.FirstOrDefault(b =>
                        string.Equals(b.SchematicPath, schematicPath, StringComparison.OrdinalIgnoreCase));
                    return UlpRunner.Run(this, vm.Settings, new UlpContext
                    {
                        Kind = "SCH",
                        Schematic = vm.Editor.Schematic,
                        SchematicPath = schematicPath ?? "untitled.sch",
                        SchematicGrid = vm.Editor.Grid,
                        Sheet = vm.Editor.SheetIndex,
                        Board = board?.Board,
                        BoardPath = board?.FilePath,
                        DesignFolder = schematicPath is null ? null : System.IO.Path.GetDirectoryName(schematicPath),
                    }, name, arguments, execute, text => vm.Status = text);
                };
                vm.Editor.AddDialogRequested += async filter => await ChoosePartAsync(filter);
                vm.Editor.InfoRequested += async info =>
                {
                    var said = await InfoWindow.ShowAsync(this, vm.Editor, info);
                    if (said.Length > 0)
                        vm.Status = said;
                    CommandBox.Focus();
                };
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
                            vm.Fail(ex.Message);
                        }
                    }
                    CommandBox.Focus();
                };
                vm.Editor.ClassDialogRequested += async () =>
                {
                    var classes = await new ClassesDialog(vm.Editor.Schematic.NetClasses).ShowDialog<List<FalconEDA.Core.NetClass>?>(this);
                    if (classes is not null)
                    {
                        try
                        {
                            CommandExecutor.SetNetClasses(vm.Editor, classes);
                            vm.Status = "Net classes changed";
                        }
                        catch (CommandException ex)
                        {
                            vm.Fail(ex.Message);
                        }
                    }
                    CommandBox.Focus();
                };
                vm.Editor.LayerDialogRequested += async () =>
                {
                    var schematic = vm.Editor.Schematic;
                    var setup = await new LayerSetupDialog(schematic.Layers.Where(l => FalconEDA.Core.Schematic.IsSchematicLayer(l) || l.Number >= 100), n => CommandExecutor.LayerUsed(schematic, n))
                        .ShowDialog<List<LayerSetup>?>(this);
                    if (setup is not null)
                        ApplyLayers(vm, setup);
                    CommandBox.Focus();
                };
                vm.Editor.AssignRequested += (key, command) =>
                {
                    if (key is null)
                    {
                        OnAssign(this, new RoutedEventArgs());
                        return;
                    }
                    vm.Settings.KeyAssignments.RemoveAll(a => a.Key == key);
                    if (!string.IsNullOrEmpty(command))
                        vm.Settings.KeyAssignments.Add(new KeyAssignment { Key = key, Command = command });
                    vm.Settings.Save();
                };
                vm.Editor.GridRequested += async () =>
                {
                    var grid = await new GridDialog(vm.Editor.Grid, FalconEDA.Core.GridSettings.SchematicDefault(),
                        "Parts and nets meet on the 0.1 inch grid; keep the schematic on it.").ShowDialog<FalconEDA.Core.GridSettings?>(this);
                    if (grid is not null)
                    {
                        vm.Editor.Grid.CopyFrom(grid);
                        vm.Editor.NotifyChanged();
                    }
                    CommandBox.Focus();
                };
                vm.Editor.VariantsRequested += async () =>
                {
                    var result = await new VariantsDialog(vm.Editor.Schematic).ShowDialog<VariantsResult?>(this);
                    if (result is not null)
                    {
                        CommandExecutor.SetVariants(vm.Editor, result.Variants, result.Current, result.Changes);
                        vm.Status = result.Current.Length == 0 ? "Assembly variants set; the default is shown." : $"Assembly variants set; {result.Current} is shown.";
                    }
                    CommandBox.Focus();
                };
                vm.Editor.RenumberRequested += async () =>
                {
                    var options = await new RenumberDialog(vm.Editor.Schematic).ShowDialog<FalconEDA.Core.RenumberOptions?>(this);
                    if (options is not null)
                    {
                        try
                        {
                            vm.Status = CommandExecutor.ApplyRenumber(vm.Editor, options);
                        }
                        catch (CommandException ex)
                        {
                            vm.Fail(ex.Message);
                        }
                    }
                    CommandBox.Focus();
                };
                vm.Editor.ReplaceDialogRequested += async () =>
                {
                    var choice = await new AddPartDialog(vm.Libraries, null) { Title = "REPLACE: the new device" }.ShowDialog<string?>(this);
                    if (choice is not null)
                        vm.RunTextCommand.Execute($"REPLACE {Quote(choice)}");
                    CommandBox.Focus();
                };
                vm.Editor.ValueDialogRequested += async part => await ChooseValueAsync(part);
                vm.Editor.RenameRequested += async request => await RenameAsync(request);
                vm.RemoveSheetRequested += async (number, name) => await RemoveSheetAsync(number, name);
                vm.Editor.TextRequested += async () => await AskTextAsync();
                vm.Editor.AttributeDialogRequested += async part => await EditAttributesAsync(part);
                vm.Editor.DescriptionDialogRequested += async () => await EditDescriptionsAsync();
                vm.Editor.ErcResultsReady += ShowErc;
                vm.Editor.TextInputRequested += async (title, prompt, text, answer) =>
                {
                    var result = await new InputDialog(title, prompt, text).ShowDialog<InputResult?>(this);
                    if (result is not null)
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
                vm.Editor.BomRequested += async () => await ShowBomAsync();
                vm.Editor.PrintRequested += async () => await PrintAsync();
                vm.Editor.InvokeRequested += async (part, gates) => await ChooseGateAsync(part, gates);
            }
        };

        Closing += OnClosing;
    }

    private bool _closeConfirmed;

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    private void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;

        // Esc leaves the menu bar (entered by tapping Alt) or cancels the command, and the keyboard goes back to the command line.
        if (e.Key == Key.Escape)
        {
            var inMenu = MainMenu.IsOpen || (FocusManager?.GetFocusedElement() is Visual focused && MainMenu.IsVisualAncestorOf(focused));
            if (inMenu)
                MainMenu.Close();
            else
                vm.CancelCommand.Execute(null);
            CommandBox.Focus();
            e.Handled = true;
            return;
        }

        // Del deletes the group, unless there is text on the command line to edit.
        if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None
            && string.IsNullOrEmpty(CommandBox.Text) && !vm.Editor.Selection.IsEmpty)
        {
            vm.DeleteSelectionCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Keys assigned to commands (Options, Assign). While text is being edited on the command line,
        // the usual editing keys stay with the text.
        var editing = !string.IsNullOrEmpty(CommandBox.Text);
        if (AssignDialog.KeyName(e.Key, e.KeyModifiers) is { } keyName
            && !(editing && e.KeyModifiers == KeyModifiers.Control && e.Key is Key.C or Key.X or Key.V or Key.Z or Key.Y or Key.A)
            && vm.Settings.KeyAssignments.FirstOrDefault(a => a.Key == keyName) is { } assigned)
        {
            vm.RunTextCommand.Execute(assigned.Command);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.S)
        {
            OnSaveAs(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers != KeyModifiers.Control)
            return;

        // Ctrl+C, X and V act on the drawing, except while working with text on the command line.
        var editingText = !string.IsNullOrEmpty(CommandBox.Text);
        switch (e.Key)
        {
            case Key.C or Key.X when !editingText && !vm.Editor.Selection.IsEmpty:
                vm.RunTextCommand.Execute(e.Key == Key.C ? "COPY" : "CUT");
                e.Handled = true;
                return;
            case Key.V when !editingText && vm.Editor.Clipboard is { IsEmpty: false }:
                vm.RunTextCommand.Execute("PASTE");
                e.Handled = true;
                return;
        }

        switch (e.Key)
        {
            case Key.S:
                vm.RunTextCommand.Execute("WRITE");
                e.Handled = true;
                break;
            case Key.P:
                vm.RunTextCommand.Execute("PRINT");
                e.Handled = true;
                break;
            case Key.Z:
                vm.RunTextCommand.Execute("UNDO");
                e.Handled = true;
                break;
            case Key.Y:
                vm.RunTextCommand.Execute("REDO");
                e.Handled = true;
                break;
            case Key.O:
                OnOpen(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.N:
                OnNew(this, new RoutedEventArgs());
                e.Handled = true;
                break;
        }
    }

    private async void OnNew(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || !await ConfirmDiscardAsync())
            return;
        vm.NewFile();
        CommandBox.Focus();
    }

    /// <summary>Fills File, Open recent with the recent schematics each time it opens.</summary>
    private void OnRecentOpened(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || e.Source != RecentMenu)
            return;

        RecentMenu.Items.Clear();
        foreach (var (path, i) in vm.Settings.RecentFiles.Select((p, i) => (p, i)))
        {
            var item = new MenuItem { Header = $"_{(i + 1) % 10} {path.Replace("_", "__")}" };
            item.Click += async (_, _) => await OpenRecentAsync(path);
            RecentMenu.Items.Add(item);
        }
        if (RecentMenu.Items.Count == 0)
            RecentMenu.Items.Add(new MenuItem { Header = "(none)", IsEnabled = false });
    }

    private async Task OpenRecentAsync(string path)
    {
        if (ViewModel is not { } vm || !await ConfirmDiscardAsync())
            return;
        if (System.IO.File.Exists(path))
        {
            vm.OpenFile(path);
        }
        else
        {
            vm.Settings.RemoveRecent(path);
            vm.Status = $"{path} no longer exists; removed from the recent files.";
        }
        CommandBox.Focus();
    }

    /// <summary>File, Library, Open library: a library file in the library editor (its own window).</summary>
    private async void OnOpenLibrary(object? sender, RoutedEventArgs e)
    {
        var folder = ViewModel?.Settings.LibraryFolders.FirstOrDefault(System.IO.Directory.Exists);
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open library",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Eagle library") { Patterns = ["*.lbr"] }],
            SuggestedStartLocation = folder is null ? null : await StorageProvider.TryGetFolderFromPathAsync(folder),
        });
        foreach (var file in files)
        {
            if (file.TryGetLocalPath() is not { } path)
                continue;
            try
            {
                new LibraryWindow(FalconEDA.IO.LibraryDocument.Load(path)).Show();
            }
            catch (Exception ex) when (ex is System.IO.IOException or System.Xml.XmlException or System.IO.InvalidDataException or UnauthorizedAccessException)
            {
                if (ViewModel is { } vm)
                    vm.Status = $"Could not open {path}: {ex.Message}";
            }
        }
    }

    private readonly Dictionary<string, LibraryWindow> _libraryWindows = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A part's Open symbol / Open device: its library file from the library folders, in the library editor, with
    /// the gate's symbol or the device set opened. A library already open is used as it is.
    /// </summary>
    private void OpenPartLibrary(FalconEDA.Core.Instance instance, bool device)
    {
        if (ViewModel is not { } vm || !vm.Editor.Schematic.Parts.TryGetValue(instance.Part, out var part)
            || !vm.Editor.Schematic.Libraries.TryGetValue(part.LibraryKey, out var embedded))
            return;
        if (!vm.Libraries.Index.Paths.TryGetValue(embedded.Name, out var path))
        {
            vm.Status = $"The library {embedded.Name} is not in the library folders (Options, Library folders).";
            return;
        }
        try
        {
            if (!_libraryWindows.TryGetValue(path, out var window))
            {
                window = new LibraryWindow(FalconEDA.IO.LibraryDocument.Load(path));
                _libraryWindows[path] = window;
                window.Closed += (_, _) => _libraryWindows.Remove(path);
                window.Show();
            }
            window.Activate();
            var symbol = embedded.DeviceSets.GetValueOrDefault(part.DeviceSet)?.Gates.GetValueOrDefault(instance.Gate)?.Symbol;
            var (kind, name) = device ? (FalconEDA.IO.LibraryKind.DeviceSet, part.DeviceSet) : (FalconEDA.IO.LibraryKind.Symbol, symbol ?? "");
            vm.Status = window.OpenElement(kind, name)
                ? $"{embedded.Name}: {(device ? "device" : "symbol")} {name} opened"
                : $"{embedded.Name}.lbr has no {(device ? "device" : "symbol")} {name} (the schematic has its own copy of the library).";
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.Xml.XmlException or System.IO.InvalidDataException or UnauthorizedAccessException)
        {
            vm.Status = $"Could not open {path}: {ex.Message}";
        }
    }

    /// <summary>A library file in the library editor (the one already open if it is), with this element opened.</summary>
    private void OpenLibraryElement(string path, FalconEDA.IO.LibraryKind kind, string name, string library)
    {
        if (ViewModel is not { } vm)
            return;
        try
        {
            if (!_libraryWindows.TryGetValue(path, out var window))
            {
                window = new LibraryWindow(FalconEDA.IO.LibraryDocument.Load(path));
                _libraryWindows[path] = window;
                window.Closed += (_, _) => _libraryWindows.Remove(path);
                window.Show();
            }
            window.Activate();
            vm.Status = window.OpenElement(kind, name) ? $"{library}: {name} opened" : $"{library}.lbr has no {name}.";
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.Xml.XmlException or System.IO.InvalidDataException or UnauthorizedAccessException)
        {
            vm.Status = $"Could not open {path}: {ex.Message}";
        }
    }

    /// <summary>File, Board, Open board: a board file in the board window.</summary>
    private async void OnOpenBoard(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open board",
            FileTypeFilter = [new FilePickerFileType("Eagle board") { Patterns = ["*.brd"] }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            OpenBoard(path);
    }

    /// <summary>File, Board, Board of this schematic: the .brd next to the .sch, as Eagle's board button.</summary>
    private void OnSchematicBoard(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;
        var path = vm.Editor.FilePath is { } sch ? System.IO.Path.ChangeExtension(sch, ".brd") : null;
        if (path is null || !System.IO.File.Exists(path))
        {
            vm.Status = path is null ? "Save the schematic first." : $"There is no board {System.IO.Path.GetFileName(path)} next to the schematic yet.";
            return;
        }
        OpenBoard(path);
    }

    // The board windows open, by file: switching to a board brings its window forward instead of opening it twice.
    private readonly Dictionary<string, BoardWindow> _boards = new(StringComparer.OrdinalIgnoreCase);

    // File, Execute script / Run ULP: a file picked, then SCRIPT or RUN with it.
    private async void OnExecuteScript(object? sender, RoutedEventArgs e) => await PickAndRunAsync("Execute script", "Scripts", "*.scr", "SCRIPT");

    private async void OnRunUlp(object? sender, RoutedEventArgs e) => await PickAndRunAsync("Run ULP", "User Language programs", "*.ulp", "RUN");

    private async Task PickAndRunAsync(string title, string kind, string pattern, string command)
    {
        if (ViewModel is not { } vm)
            return;
        var folders = command == "RUN" ? vm.Settings.UlpFolders : vm.Settings.ScriptFolders;
        var start = folders.FirstOrDefault(System.IO.Directory.Exists)
            ?? (vm.Editor.FilePath is { } f ? System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(f)) : null);
        var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = title,
            SuggestedStartLocation = start is null ? null : await StorageProvider.TryGetFolderFromPathAsync(start),
            FileTypeFilter = [new Avalonia.Platform.Storage.FilePickerFileType(kind) { Patterns = [pattern] }],
        });
        if (files.Count > 0 && Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(files[0]) is { } path)
            vm.RunTextCommand.Execute($"{command} '{path}'");
        CommandBox.Focus();
    }

    private void OpenBoard(string path)
    {
        path = System.IO.Path.GetFullPath(path);
        if (_boards.TryGetValue(path, out var open))
        {
            open.WindowState = open.WindowState == WindowState.Minimized ? WindowState.Normal : open.WindowState;
            open.Activate();
            return;
        }
        try
        {
            var window = new BoardWindow(FalconEDA.IO.BoardDocument.Load(path), ViewModel?.Settings);
            window.SchematicRequested += () => SwitchToSchematicAsync(window.FilePath);
            window.LinkedSchematic = () => ViewModel is { } svm && svm.Editor.FilePath is { } sch
                && string.Equals(System.IO.Path.GetFullPath(sch), window.SchematicPath, StringComparison.OrdinalIgnoreCase)
                ? (svm.Editor.Schematic, System.IO.Path.GetFullPath(sch))
                : null;
            window.Closed += (_, _) => _boards.Remove(window.FilePath);
            // Saved under another name: known by that name from now on, and its schematic follows.
            window.SavedAs += (old, now) =>
            {
                _boards.Remove(old);
                _boards[now] = window;
                // The board's own Save As: its schematic, open here, takes the same name (when the schematic's
                // Save As took the board along, the schematic is already there).
                if (ViewModel is { } vm && vm.Editor.FilePath is { } sch
                    && string.Equals(System.IO.Path.GetFullPath(sch), System.IO.Path.ChangeExtension(old, ".sch"), StringComparison.OrdinalIgnoreCase))
                    vm.SaveFile(System.IO.Path.ChangeExtension(now, ".sch"));
            };
            window.Saved += () => SaveSchematicOf(window);
            window.PartEdited += (old, name, value) => BackAnnotate(window, old, name, value);
            _boards[path] = window;
            window.Show();
            ScheduleBoardSync(immediately: true);
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.Xml.XmlException or System.IO.InvalidDataException or UnauthorizedAccessException)
        {
            if (ViewModel is { } vm)
                vm.Status = $"Could not open {path}: {ex.Message}";
        }
    }

    private int _syncTicket;
    private bool _syncing;
    private bool _syncHooked;

    // The board windows that belong to the schematic open here (same name, same folder).
    private IEnumerable<BoardWindow> LinkedBoards() =>
        ViewModel?.Editor.FilePath is { } sch
            ? _boards.Values.Where(b => string.Equals(b.SchematicPath, System.IO.Path.GetFullPath(sch), StringComparison.OrdinalIgnoreCase)).ToList()
            : [];

    /// <summary>
    /// After a change in the schematic (or a board opened): its boards follow, a moment later so that a drag or
    /// a typed command is finished first.
    /// </summary>
    private void ScheduleBoardSync(bool immediately = false)
    {
        if (ViewModel is { } vm && !_syncHooked)
        {
            _syncHooked = true;
            vm.Editor.Changed += () => ScheduleBoardSync();
            vm.Saved += path =>
            {
                foreach (var board in LinkedBoards())
                    board.SaveWithSchematic();
            };
        }
        if (_boards.Count == 0)
            return;
        var ticket = ++_syncTicket;
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            if (!immediately)
                await Task.Delay(400);
            // Only the last change of a burst (a drag, a typed command) syncs.
            if (ticket == _syncTicket)
                await SyncBoardsAsync();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    // Forward annotation to each linked board. The first time a board meets its schematic and they differ, the
    // user chooses: update the board (and keep it in step), or leave it as it is (no synchronisation).
    private async Task SyncBoardsAsync()
    {
        if (_syncing || ViewModel is not { } vm)
            return;
        _syncing = true;
        try
        {
            foreach (var board in LinkedBoards())
            {
                if (board.Synchronised is null)
                {
                    var differences = FalconEDA.Core.BoardSync.Compare(vm.Editor.Schematic, board.Board);
                    if (differences.Count > 0)
                    {
                        board.Activate();
                        board.Synchronised = await new SyncDialog(System.IO.Path.GetFileName(System.IO.Path.ChangeExtension(board.SchematicPath, ".brd")), differences).ShowDialog<bool>(board);
                        if (board.Synchronised != true)
                            continue;
                    }
                    else
                        board.Synchronised = true;
                }
                if (board.Synchronised != true)
                    continue;
                board.BeforeSchematicChange();
                var done = FalconEDA.Core.BoardSync.Forward(vm.Editor.Schematic, board.Board);
                if (done.Count > 0)
                    board.ChangedFromSchematic(done);
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    // A part renamed or given another value on the board: the schematic of that board follows (one undo step there).
    private void BackAnnotate(BoardWindow board, string old, string name, string value)
    {
        if (ViewModel is not { } vm || !LinkedBoards().Contains(board))
            return;
        var schematic = vm.Editor.Schematic;
        if (!schematic.Parts.ContainsKey(old) || old != name && schematic.Parts.ContainsKey(name))
            return;
        vm.Editor.Checkpoint(allSheets: true);
        if (old != name)
            schematic.RenamePart(old, name);
        // The board shows the value the schematic would give it; only a real change goes back.
        if (FalconEDA.Core.BoardSync.Expect(schematic).Elements.TryGetValue(name, out var expected) && expected.Value != value)
            schematic.Parts[name] = schematic.Parts[name].WithValue(value);
        schematic.PartsModified = true;
        vm.Editor.NotifyChanged();
        vm.Status = old != name ? $"{old} renamed {name} (from the board)." : $"{name} = {value} (from the board).";
    }

    // The board's Save: the schematic goes with it, when it has changes.
    private void SaveSchematicOf(BoardWindow board)
    {
        if (ViewModel is { } vm && vm.Editor.IsModified && vm.Editor.FilePath is { } path
            && string.Equals(System.IO.Path.GetFullPath(path), board.SchematicPath, StringComparison.OrdinalIgnoreCase))
            vm.SaveFile(path);
    }

    /// <summary>
    /// The board's switch button: this window, with the schematic next to the board (the .sch of the same name).
    /// Another schematic open here is closed first (asking to save it); the answer is a message for the board, or null.
    /// </summary>
    private async Task<string?> SwitchToSchematicAsync(string boardPath)
    {
        if (ViewModel is not { } vm)
            return null;
        var sch = System.IO.Path.ChangeExtension(boardPath, ".sch");
        var current = vm.Editor.FilePath is { } open ? System.IO.Path.GetFullPath(open) : null;
        if (!string.Equals(current, sch, StringComparison.OrdinalIgnoreCase))
        {
            if (!System.IO.File.Exists(sch))
                return $"There is no schematic {System.IO.Path.GetFileName(sch)} next to the board.";
            Activate();
            if (!await ConfirmDiscardAsync())
                return null;
            vm.OpenFile(sch);
        }
        WindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
        Activate();
        CommandBox.Focus();
        return null;
    }

    private void OnNewLibrary(object? sender, RoutedEventArgs e) => new LibraryWindow(FalconEDA.IO.LibraryDocument.New()).Show();

    private async void OnOpen(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDiscardAsync())
            return;

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open schematic",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Eagle schematic") { Patterns = new[] { "*.sch" } },
                FilePickerFileTypes.All,
            },
        });

        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            ViewModel?.OpenFile(path);
        CommandBox.Focus();
    }

    private async void OnSaveAs(object? sender, RoutedEventArgs e)
    {
        await SaveAsAsync();
        CommandBox.Focus();
    }

    /// <summary>Asks for a file name and saves; false if the user cancelled or saving failed.</summary>
    private async Task<bool> SaveAsAsync()
    {
        var current = ViewModel?.Editor.FilePath;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save schematic as",
            SuggestedFileName = current is null ? "untitled.sch" : System.IO.Path.GetFileName(current),
            DefaultExtension = "sch",
            FileTypeChoices = new[] { new FilePickerFileType("Eagle schematic") { Patterns = new[] { "*.sch" } } },
        });

        return file?.TryGetLocalPath() is { } path && SaveSchematicAs(path);
    }

    /// <summary>
    /// The schematic saved under another name, and its board with it (the .brd of the same name): the open board
    /// window is saved there, or else the board file next to the old schematic is copied.
    /// </summary>
    private bool SaveSchematicAs(string path)
    {
        if (ViewModel is not { } vm)
            return false;
        var oldSch = vm.Editor.FilePath is { } p ? System.IO.Path.GetFullPath(p) : null;
        var boards = LinkedBoards().ToList();
        if (!vm.SaveFile(path))
            return false;
        var newBrd = System.IO.Path.ChangeExtension(System.IO.Path.GetFullPath(path), ".brd");
        if (oldSch is null || string.Equals(oldSch, System.IO.Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            return true;
        var oldBrd = System.IO.Path.ChangeExtension(oldSch, ".brd");
        if (boards.FirstOrDefault() is { } board)
        {
            if (board.SaveAs(newBrd))
                vm.Status = $"Saved {path} and {System.IO.Path.GetFileName(newBrd)}";
        }
        else if (System.IO.File.Exists(oldBrd))
        {
            try
            {
                FalconEDA.IO.BoardDocument.Load(oldBrd).Save(newBrd);
                vm.Status = $"Saved {path} and {System.IO.Path.GetFileName(newBrd)}";
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Xml.XmlException or System.IO.InvalidDataException)
            {
                vm.Status = $"Saved {path}, but not the board: {ex.Message}";
            }
        }
        return true;
    }


    /// <summary>
    /// Before the drawing is closed or replaced: asks whether to save unsaved changes.
    /// Returns false if the user cancels, or chose Save and saving did not happen.
    /// </summary>
    private async Task<bool> ConfirmDiscardAsync()
    {
        if (ViewModel is not { Editor.IsModified: true } vm)
            return true;

        var name = vm.Editor.FilePath is { } path ? System.IO.Path.GetFileName(path) : "untitled";
        var choice = await new SaveChangesDialog(name).ShowDialog<SaveChoice>(this);
        var proceed = choice switch
        {
            SaveChoice.Discard => true,
            SaveChoice.Save when vm.Editor.FilePath is { } current => vm.SaveFile(current),
            SaveChoice.Save => await SaveAsAsync(),
            _ => false,
        };
        CommandBox.Focus();
        return proceed;
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed || ViewModel?.Editor.IsModified != true)
            return;

        // Closing cannot wait for the dialog, so stop it and close again once the user has answered.
        e.Cancel = true;
        if (await ConfirmDiscardAsync())
        {
            _closeConfirmed = true;
            Close();
        }
    }

    /// <summary>The library browser for ADD; the chosen device is added with the ADD command.</summary>
    private async Task ChoosePartAsync(string? filter)
    {
        if (ViewModel is not { } vm)
            return;
        var dialog = new AddPartDialog(vm.Libraries, filter, vm.Settings.RecentParts);
        var choice = await dialog.ShowDialog<string?>(this);
        if (choice is not null)
            vm.Settings.AddRecentPart(choice);
        if (dialog.EditRequest is { } edit)
        {
            OpenLibraryElement(edit.Path, FalconEDA.IO.LibraryKind.DeviceSet, edit.DeviceSet, edit.Library);
            return;
        }
        if (choice is null)
        {
            CommandBox.Focus();
            return;
        }

        // A component with a list of values: choose the value before placing it.
        var command = $"ADD {Quote(choice)}";
        try
        {
            var (library, deviceSet, deviceName, _) = CommandExecutor.FindDevice(vm.Editor, choice);
            var device = deviceSet.Devices[deviceName];
            var values = Values.Of(device);
            if (values.Count > 0)
            {
                var picked = await new ValueDialog($"ADD {deviceSet.Name}{deviceName}: value", values, null, null, false, true, showFlags: false)
                    .ShowDialog<ValueChoice?>(this);
                if (picked is null)
                {
                    CommandBox.Focus();
                    return;
                }
                var value = picked.NewVal is not null
                    ? CommandExecutor.AddValueToLibrary(vm.Editor, library, deviceSet.Name, device, picked.NewVal, picked.NewMnf ?? "", picked.NewRef ?? "")
                    : picked.Picked;
                if (value is not null)
                    command += $" {Quote("VALUE=" + value.Val)}";
            }
        }
        catch (Exception ex) when (ex is CommandException or ArgumentException or System.IO.IOException)
        {
            vm.Fail(ex.Message);
            CommandBox.Focus();
            return;
        }

        vm.RunTextCommand.Execute(command);
        CommandBox.Focus();
    }

    /// <summary>The value table for a part (VALUE); what is chosen is done with the VALUE, DNP and CHANGE BOM commands.</summary>
    private async Task ChooseValueAsync(string partName)
    {
        if (ViewModel is not { } vm || !vm.Editor.Schematic.Parts.TryGetValue(partName, out var part))
            return;

        var device = CommandExecutor.DeviceOf(vm.Editor.Schematic, part);
        var values = device is null ? [] : Values.Of(device);
        var dnp = Values.IsDnp(part);
        var inBom = !Values.IsNoBom(part);
        var choice = await new ValueDialog($"VALUE {part.Name} ({part.DeviceSet}{part.Device})", values, part.Technology,
            vm.Editor.Schematic.ValueOf(part), dnp, inBom, showFlags: true).ShowDialog<ValueChoice?>(this);
        if (choice is not null)
        {
            if (choice.NewVal is not null)
                vm.RunTextCommand.Execute($"VALUE {part.Name} {Quote(choice.NewVal)} {Quote(choice.NewMnf ?? "")} {Quote(choice.NewRef ?? "")}");
            else if (choice.Picked is not null && choice.Picked.Technology != part.Technology)
                vm.RunTextCommand.Execute($"VALUE {part.Name} {Quote(choice.Picked.Technology)}");
            else if (choice.FreeValue is not null && choice.FreeValue != part.Value)
                vm.RunTextCommand.Execute($"VALUE {part.Name} {Quote(choice.FreeValue)}");

            if (choice.Dnp != dnp)
                vm.RunTextCommand.Execute($"CHANGE DNP {(choice.Dnp ? "ON" : "OFF")} {part.Name}");
            if (choice.InBom != inBom)
                vm.RunTextCommand.Execute($"CHANGE BOM {(choice.InBom ? "ON" : "OFF")} {part.Name}");
        }
        CommandBox.Focus();
    }

    /// <summary>
    /// NAME: asks for the new name of a part or net, and for a net with several pieces or on several sheets what to
    /// rename; then renames it with the NAME command.
    /// </summary>
    private async Task RenameAsync(RenameRequest request)
    {
        if (ViewModel is not { } vm)
            return;
        var labels = request.Scopes.Select(s => s switch
        {
            NameScope.Piece => "This segment",
            NameScope.Sheet => "Every segment on this sheet",
            _ => "Every segment on all sheets",
        }).ToList();
        var answer = await new InputDialog("NAME", $"New name for {request.Name}:", request.Name, labels,
            choicesTitle: "Change the name of:", check: request.IsNet && request.At is not null ? "Place a label" : null).ShowDialog<InputResult?>(this);
        // A net name already used elsewhere joins the two nets: ask first.
        if (answer is { Text.Length: > 0 } && answer.Text != request.Name && request.IsNet
            && vm.Editor.Schematic.Sheets.Any(s => s.Nets.Any(n => n.Name.Equals(answer.Text, StringComparison.Ordinal)))
            && !await new ConfirmDialog("NAME", $"A net called {answer.Text} exists already. Connect {request.Name} and {answer.Text}?", "Connect").ShowDialog<bool>(this))
        {
            CommandBox.Focus();
            return;
        }
        if (answer is { Text.Length: > 0 } && answer.Text != request.Name)
        {
            var scope = request.Scopes.Count > 0 ? request.Scopes[answer.Choice] : NameScope.AllSheets;
            var unit = vm.Editor.Grid.Unit.ToMm();
            string N(double v) => (v / unit).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
            vm.RunTextCommand.Execute(scope switch
            {
                NameScope.Piece when request.At is { } at => $"NAME ({N(at.X)} {N(at.Y)}) {Quote(answer.Text)}",
                NameScope.Sheet => $"NAME {Quote(request.Name)} {Quote(answer.Text)} SHEET",
                _ => $"NAME {Quote(request.Name)} {Quote(answer.Text)}",
            });
            // Place a label: LABEL picks the renamed net where it was clicked, and the label follows the mouse.
            if (answer.Checked && request.At is { } labelAt)
            {
                vm.RunTextCommand.Execute("LABEL");
                if (vm.Editor.Tool is FalconEDA.Commands.LabelTool labelTool)
                    labelTool.Click(labelAt, vm.Editor.Grid.SizeMm / 2, 1);
            }
        }
        CommandBox.Focus();
    }

    /// <summary>Text for the command line: in quotes when it has spaces or quotes are needed.</summary>
    private static string Quote(string text) => text.Length > 0 && !text.Any(char.IsWhiteSpace) && !text.Contains(';') ? text : $"'{text}'";

    private async void OnSettings(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;
        await SettingsDialog.ShowAsync(this, vm.Settings.Editor, vm.Settings);
        CommandBox.Focus();
    }

    private async void OnLibraryFolders(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;
        var folders = await new LibraryFoldersDialog(vm.Settings.LibraryFolders).ShowDialog<List<string>?>(this);
        if (folders is not null)
            vm.SetLibraryFolders(folders);
        CommandBox.Focus();
    }

    /// <summary>View, Layers: the layers window; OK runs DISPLAY, so it works like the command.</summary>
    private async void OnLayers(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;
        // Each tick shows at once in the sheet; OK keeps it (DISPLAY), Cancel brings back what was shown.
        void Live(IReadOnlyList<int> layers)
        {
            foreach (var number in layers)
            {
                if (vm.Editor.Schematic.Layers.FirstOrDefault(l => l.Number == Math.Abs(number)) is { } layer)
                    layer.Visible = number > 0;
            }
            vm.Editor.NotifyChanged();
        }
        var visible = await new LayersDialog(vm.Editor.Schematic.Layers, l => FalconEDA.Core.Schematic.IsSchematicLayer(l) || l.Number >= 100, Live).ShowDialog<List<int>?>(this);
        if (visible is not null)
            vm.RunTextCommand.Execute("DISPLAY " + string.Join(" ", visible));
        CommandBox.Focus();
    }

        /// <summary>"remove" in the sheet list: asks first, since everything on the sheet goes and it cannot be undone.</summary>
    private async Task RemoveSheetAsync(int number, string name)
    {
        if (ViewModel is not { } vm)
            return;
        var remove = await new ConfirmDialog("Remove sheet",
            $"Remove sheet {name} with everything on it? Parts only on this sheet are removed too. This cannot be undone.",
            "Remove").ShowDialog<bool>(this);
        if (remove)
            vm.RunTextCommand.Execute($"REMOVE .s{number}");
        CommandBox.Focus();
    }

    /// <summary>TEXT without a text: asks for it, then the text follows the mouse.</summary>
    private async Task AskTextAsync()
    {
        if (ViewModel is not { } vm)
            return;
        var answer = await new InputDialog("TEXT", "Text to place:", "", multiLine: true).ShowDialog<InputResult?>(this);
        if (answer is { Text.Length: > 0 })
        {
            FalconEDA.Commands.CommandExecutor.PlaceText(vm.Editor, answer.Text);
            vm.Editor.NotifyChanged();
        }
        CommandBox.Focus();
    }

    /// <summary>ATTRIBUTE: the part's attributes to edit; OK changes them as one step to undo.</summary>
    private async Task EditAttributesAsync(string part)
    {
        if (ViewModel is not { } vm || !vm.Editor.Schematic.Parts.TryGetValue(part, out var p))
            return;
        var fromLibrary = vm.Editor.Schematic.TechnologyAttributes(p);
        var result = await new AttributeDialog(part, p.Attributes, fromLibrary).ShowDialog<Dictionary<string, string>?>(this);
        if (result is not null)
        {
            CommandExecutor.SetAttributes(vm.Editor, part, result);
            vm.Status = $"Attributes of {part} changed";
        }
        CommandBox.Focus();
    }

    /// <summary>INVOKE on a part with several gates left: which one to place.</summary>
    /// <summary>File, Print (PRINT, Ctrl+P): the print window with its preview.</summary>
    private async Task PrintAsync()
    {
        if (ViewModel is not { } vm)
            return;
        await new PrintDialog(vm.Editor, vm.Settings.Print).ShowDialog(this);
        vm.Settings.Save();
        CommandBox.Focus();
    }

    private async void OnPrint(object? sender, RoutedEventArgs e) => await PrintAsync();

    /// <summary>BOM: the bill of materials, to save as CSV or copy into a spreadsheet.</summary>
    private async Task ShowBomAsync()
    {
        if (ViewModel is not { } vm)
            return;
        var name = vm.Editor.FilePath is { } path ? System.IO.Path.GetFileNameWithoutExtension(path) : "untitled";
        await new BomWindow(vm.Editor.Schematic, name).ShowDialog(this);
        CommandBox.Focus();
    }

    private ErcWindow? _ercWindow;

    /// <summary>ERC: lists the findings in a window that stays open beside the drawing.</summary>
    private void ShowErc(IReadOnlyList<FalconEDA.Core.ErcIssue> issues)
    {
        if (ViewModel is not { } vm)
            return;
        if (_ercWindow is null)
        {
            _ercWindow = new ErcWindow(
                issue => vm.Editor.ShowPoint(issue.Sheet, issue.Location),
                () => vm.RunTextCommand.Execute("ERC"),
                (issue, approve) =>
                {
                    FalconEDA.Core.Erc.SetApproved(vm.Editor.Schematic, issue, approve);
                    vm.RunTextCommand.Execute("ERC");
                });
            _ercWindow.Closed += (_, _) =>
            {
                _ercWindow = null;
                vm.Editor.ClearHighlight();
            };
            _ercWindow.Show(this);
        }
        _ercWindow.Show(issues);
        _ercWindow.Activate();
    }

    /// <summary>DESCRIPTION: the schematic's and the current sheet's descriptions.</summary>
    private async Task EditDescriptionsAsync()
    {
        if (ViewModel is not { } vm)
            return;
        var editor = vm.Editor;
        var result = await new DescriptionDialog(editor.Schematic.Description, editor.SheetIndex + 1, editor.Sheet.Description)
            .ShowDialog<Descriptions?>(this);
        if (result is not null)
        {
            CommandExecutor.SetDescriptions(editor, result.Schematic, result.Sheet);
            vm.Status = "Descriptions changed";
        }
        CommandBox.Focus();
    }

    private async Task ChooseGateAsync(string part, IReadOnlyList<string> gates)
    {
        if (ViewModel is not { } vm)
            return;
        var gate = await new ChooseDialog("INVOKE", $"Gate of {part} to place:", gates).ShowDialog<string?>(this);
        if (gate is not null)
            vm.RunTextCommand.Execute($"INVOKE {part} {gate}");
        CommandBox.Focus();
    }

    /// <summary>Options, Assign: the keys that run commands.</summary>
    private async void OnAssign(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;
        var assignments = await new AssignDialog(vm.Settings.KeyAssignments).ShowDialog<List<KeyAssignment>?>(this);
        if (assignments is not null)
        {
            vm.Settings.KeyAssignments = assignments;
            vm.Settings.Save();
        }
        CommandBox.Focus();
    }

    // The layer setup's result: names and colours changed, user layers added or deleted.
    private async void OnAbout(object? sender, RoutedEventArgs e) => await new AboutDialog().ShowDialog(this);

    private static void ApplyLayers(MainViewModel vm, IReadOnlyList<LayerSetup> setup)
    {
        var layers = vm.Editor.Schematic.Layers;
        foreach (var layer in layers.Where(l => l.Number >= 100 && setup.All(s => s.Number != l.Number)).ToList())
            layers.Remove(layer);
        foreach (var s in setup)
        {
            if (layers.FirstOrDefault(l => l.Number == s.Number) is { } layer)
            {
                layer.Name = s.Name.Length > 0 ? s.Name : layer.Name;
                if (s.Color >= 0)
                    layer.Color = s.Color;
            }
            else
            {
                var index = layers.FindIndex(l => l.Number > s.Number);
                layers.Insert(index < 0 ? layers.Count : index, new FalconEDA.Core.Layer { Number = s.Number, Name = s.Name, Color = Math.Max(0, s.Color), Fill = s.Fill });
            }
        }
        vm.Editor.Schematic.PartsModified = true;
        vm.Editor.NotifyChanged();
        vm.Status = "Layers changed";
    }

    // Edit, Change property: the CHANGE menu at the button.
    private void OnChangeMenu(object? sender, RoutedEventArgs e) => ChangeButton.Flyout?.ShowAt(ChangeButton);

    private void OnExit(object? sender, RoutedEventArgs e) => Close();
}
