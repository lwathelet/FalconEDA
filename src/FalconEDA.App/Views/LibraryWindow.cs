using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using FalconEDA.App.Controls;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.App.Views;

/// <summary>One entry of the library's table of contents.</summary>
public sealed partial class LibraryItem(LibraryKind kind, string name) : ObservableObject
{
    public LibraryKind Kind { get; } = kind;
    public string Name { get; } = name;

    /// <summary>Used by the selected device set: shown shaded, as in Eagle.</summary>
    [ObservableProperty]
    private bool _used;
}

/// <summary>
/// The library editor's table of contents, as in Eagle: devices, packages and symbols in three columns, the ones
/// the selected device uses shaded, with a preview and description of the selection. Elements can be duplicated,
/// renamed, removed and described, and copied and pasted between libraries (Ctrl+C, Ctrl+V): a device brings
/// its symbols and packages along. Every change can be undone; unchanged parts of the file are saved as they were.
/// </summary>
public sealed class LibraryWindow : Window
{
    private LibraryDocument _document;
    private Library _library;
    private IReadOnlyList<Layer> _layers;

    private readonly Dictionary<LibraryKind, ListBox> _lists = new();
    private readonly Dictionary<LibraryKind, TextBlock> _headers = new();
    private readonly Dictionary<LibraryKind, List<LibraryItem>> _items = new();
    private readonly TextBox _filter = new() { PlaceholderText = "Filter, e.g. R0402", Width = 220 };
    private readonly EditorCanvas _symbolPreview = new();
    private readonly EditorCanvas _packagePreview = new();
    private readonly ComboBox _variant = new() { MinWidth = 160 };
    private readonly SelectableTextBlock _description = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { Margin = new Thickness(8, 4) };
    private LibraryKind _focused = LibraryKind.DeviceSet;

    public LibraryWindow(LibraryDocument document)
    {
        _document = document;
        _library = document.Read();
        _layers = PreviewLayers();
        Width = 1280;
        Height = 800;
        WindowSizing.FitToScreen(this, compact: true);

        foreach (var kind in new[] { LibraryKind.DeviceSet, LibraryKind.Package, LibraryKind.Symbol })
        {
            var list = new ListBox { SelectionMode = SelectionMode.Multiple, ItemTemplate = ItemTemplate() };
            LibraryEditorStyles.Compact(list);
            list.SelectionChanged += (_, _) => OnSelected(kind);
            list.GotFocus += (_, _) => _focused = kind;
            list.DoubleTapped += (_, _) => Edit(kind);
            list.ContextMenu = Menu(kind);
            _lists[kind] = list;
            _headers[kind] = new TextBlock { FontWeight = FontWeight.SemiBold, Margin = new Thickness(4, 0, 0, 4) };
        }
        _filter.TextChanged += (_, _) => Fill();
        _variant.SelectionChanged += (_, _) => ShowPackageOfVariant();

        Content = BuildLayout();
        KeyDown += OnKeyDown;
        Fill();
        UpdateTitle();
        Closing += OnClosing;
        // Start with the first device shown, so the window opens with something to see.
        Loaded += (_, _) =>
        {
            if (_items[LibraryKind.DeviceSet].FirstOrDefault() is { } first)
                _lists[LibraryKind.DeviceSet].SelectedItem = first;
        };
    }

    private static IDataTemplate ItemTemplate() => new FuncDataTemplate<LibraryItem>((item, _) =>
    {
        var border = new Border { Padding = new Thickness(4, 1), CornerRadius = new CornerRadius(2) };
        border.Child = new TextBlock { Text = item?.Name };
        border.Bind(Border.BackgroundProperty, new Avalonia.Data.Binding(nameof(LibraryItem.Used))
        {
            Converter = new Avalonia.Data.Converters.FuncValueConverter<bool, IBrush?>(used => used ? new SolidColorBrush(Color.FromArgb(0x50, 0x86, 0x8E, 0x96)) : null),
        });
        return border;
    });

    private ContextMenu Menu(LibraryKind kind)
    {
        MenuItem Item(string header, Func<Task> action, string? gesture = null)
        {
            var item = new MenuItem { Header = header };
            if (gesture is not null)
                item.InputGesture = KeyGesture.Parse(gesture);
            item.Click += async (_, _) => await action();
            return item;
        }
        var menu = new ContextMenu();
        menu.Items.Add(Item("Edit", () => { Edit(kind); return Task.CompletedTask; }));
        menu.Items.Add(Item(kind switch { LibraryKind.Symbol => "New symbol...", LibraryKind.Package => "New package...", _ => "New device..." }, () => NewElementAsync(kind)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Copy", () => { CopySelection(kind); return Task.CompletedTask; }, "Ctrl+C"));
        menu.Items.Add(Item("Paste", PasteAsync, "Ctrl+V"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Duplicate...", () => DuplicateAsync(kind)));
        menu.Items.Add(Item("Rename...", () => RenameAsync(kind)));
        menu.Items.Add(Item("Remove", () => RemoveAsync(kind), "Delete"));
        menu.Items.Add(Item("Description...", () => DescribeAsync(kind)));
        if (kind == LibraryKind.DeviceSet)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Select used packages and symbols", () => { SelectUsed(); return Task.CompletedTask; }));
        }
        else
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Select devices using it", () => { SelectUsers(kind); return Task.CompletedTask; }));
        }
        return menu;
    }

    private Control BuildLayout()
    {
        Button Tool(string text, string tip, Func<Task> action)
        {
            var button = new Button { Content = text, Padding = new Thickness(10, 4) };
            ToolTip.SetTip(button, tip);
            button.Click += async (_, _) => await action();
            return button;
        }
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8, 6) };
        toolbar.Children.Add(Tool("Save", "Save the library (Ctrl+S)", SaveAsync));
        toolbar.Children.Add(Tool("Save as...", "Save under another name", SaveAsAsync));
        toolbar.Children.Add(Tool("Undo", "Undo (Ctrl+Z)", () => { Undo(); return Task.CompletedTask; }));
        toolbar.Children.Add(Tool("Redo", "Redo (Ctrl+Y)", () => { Redo(); return Task.CompletedTask; }));
        toolbar.Children.Add(new Border { Width = 1, Background = Brushes.LightGray, Margin = new Thickness(4, 2) });
        toolbar.Children.Add(Tool("Copy", "Copy the selected elements; a device takes its symbols and packages along (Ctrl+C)", () => { CopySelection(_focused); return Task.CompletedTask; }));
        toolbar.Children.Add(Tool("Paste", "Paste elements copied in this or another library (Ctrl+V)", PasteAsync));
        toolbar.Children.Add(new Border { Width = 1, Background = Brushes.LightGray, Margin = new Thickness(4, 2) });
        toolbar.Children.Add(Tool("Run ULP...", "Run a User Language program on this library (library(L) in it)", async () =>
        {
            if (await FalconEDA.App.Services.LibraryUlp.PickAndRunAsync(this, () => FalconEDA.App.Services.LibraryUlp.ForLibrary(_document),
                    FalconEDA.App.Services.LibraryUlp.NoCommands, Status) is { } said)
                Status(said);
        }));
        toolbar.Children.Add(new Border { Width = 1, Background = Brushes.LightGray, Margin = new Thickness(4, 2) });
        toolbar.Children.Add(_filter);

        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 8 };
        var index = 0;
        foreach (var kind in new[] { LibraryKind.DeviceSet, LibraryKind.Package, LibraryKind.Symbol })
        {
            var panel = new DockPanel();
            DockPanel.SetDock(_headers[kind], Dock.Top);
            panel.Children.Add(_headers[kind]);
            panel.Children.Add(new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Child = _lists[kind] });
            Grid.SetColumn(panel, index++);
            columns.Children.Add(panel);
        }

        var variantRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 4) };
        variantRow.Children.Add(new TextBlock { Text = "Package variant:", VerticalAlignment = VerticalAlignment.Center });
        variantRow.Children.Add(_variant);

        var previews = new Grid { RowDefinitions = new RowDefinitions("*,Auto,*,Auto,Auto"), RowSpacing = 4 };
        void Put(Control control, int row)
        {
            Grid.SetRow(control, row);
            previews.Children.Add(control);
        }
        Put(new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = _symbolPreview }, 0);
        Put(variantRow, 1);
        Put(new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = _packagePreview }, 2);
        Put(new TextBlock { Text = "Description", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) }, 3);
        Put(new ScrollViewer { Content = _description, MaxHeight = 140 }, 4);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,2*"), ColumnSpacing = 10, Margin = new Thickness(8, 0, 8, 0) };
        Grid.SetColumn(previews, 1);
        body.Children.Add(columns);
        body.Children.Add(previews);

        var root = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(toolbar);
        root.Children.Add(_status);
        root.Children.Add(body);
        return root;
    }

    // In the previews every layer is shown, whatever the library file last had hidden, except the pin
    // information of layer 93, which Eagle hides too.
    private IReadOnlyList<Layer> PreviewLayers() =>
        _document.Layers().Select(l => { l.Visible = l.Number != 93; return l; }).ToList();

    private void Status(string text) => _status.Text = text;

    private void UpdateTitle() =>
        Title = $"FalconEDA library - {_document.Name}{(_document.IsModified ? " *" : "")}";

    /// <summary>Re-reads the library after a change and shows it again, keeping the selection where possible.</summary>
    private void Reload()
    {
        _library = _document.Read();
        _layers = PreviewLayers();
        Fill();
        UpdateTitle();
    }

    private void Fill()
    {
        var filter = (_filter.Text ?? "").Trim();
        foreach (var (kind, list) in _lists)
        {
            var selected = list.SelectedItems?.OfType<LibraryItem>().Select(i => i.Name).ToHashSet() ?? [];
            var names = _document.Names(kind).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            var items = names.Where(n => filter.Length == 0 || n.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .Select(n => new LibraryItem(kind, n)).ToList();
            _items[kind] = items;
            list.ItemsSource = items;
            foreach (var item in items.Where(i => selected.Contains(i.Name)))
                list.SelectedItems?.Add(item);
            var noun = kind switch { LibraryKind.DeviceSet => "Devices", LibraryKind.Package => "Packages", _ => "Symbols" };
            _headers[kind].Text = items.Count == names.Count ? $"{noun} ({names.Count})" : $"{noun} ({items.Count} of {names.Count})";
        }
        MarkUsed();
    }

    private IReadOnlyList<LibraryItem> Selected(LibraryKind kind) =>
        _lists[kind].SelectedItems?.OfType<LibraryItem>().ToList() ?? [];

    private void OnSelected(LibraryKind kind)
    {
        _focused = kind;
        if (kind == LibraryKind.DeviceSet)
            MarkUsed();
        ShowPreview(kind);
    }

    // Shades the packages and symbols the selected devices use.
    private void MarkUsed()
    {
        var symbols = new HashSet<string>();
        var packages = new HashSet<string>();
        foreach (var item in Selected(LibraryKind.DeviceSet))
        {
            if (!_library.DeviceSets.TryGetValue(item.Name, out var deviceSet))
                continue;
            symbols.UnionWith(deviceSet.Gates.Values.Select(g => g.Symbol));
            packages.UnionWith(deviceSet.Devices.Values.Select(d => d.Package));
        }
        foreach (var item in _items.GetValueOrDefault(LibraryKind.Symbol) ?? [])
            item.Used = symbols.Contains(item.Name);
        foreach (var item in _items.GetValueOrDefault(LibraryKind.Package) ?? [])
            item.Used = packages.Contains(item.Name);
    }

    private void ShowPreview(LibraryKind kind)
    {
        var item = Selected(kind).LastOrDefault();
        _variant.ItemsSource = null;
        if (item is null)
            return;
        _description.Text = Schematic.PlainDescription(_document.Description(kind, item.Name));
        switch (kind)
        {
            case LibraryKind.Symbol when _library.Symbols.TryGetValue(item.Name, out var symbol):
                _symbolPreview.ShowPreview(SheetView.OfSymbol(symbol), _layers);
                _packagePreview.ShowPreview(null, _layers);
                Status($"Symbol {item.Name}: {symbol.Pins.Count} pin(s); used by {Users(LibraryKind.Symbol, item.Name)}");
                break;
            case LibraryKind.Package when _library.Packages.TryGetValue(item.Name, out var package):
                _symbolPreview.ShowPreview(null, _layers);
                _packagePreview.ShowPreview(SheetView.OfPackage(package), _layers);
                Status($"Package {item.Name}: {package.Pads.Count} pad(s), {package.Smds.Count} SMD(s); used by {Users(LibraryKind.Package, item.Name)}");
                break;
            case LibraryKind.DeviceSet when _library.DeviceSets.TryGetValue(item.Name, out var deviceSet):
                _symbolPreview.ShowPreview(SheetView.OfDeviceSet(_library, deviceSet), _layers);
                var variants = deviceSet.Devices.Values
                    .Select(d => $"{(d.Name.Length == 0 ? "''" : d.Name)}  ({(d.Package.Length == 0 ? "no package" : d.Package)})")
                    .ToList();
                _variant.ItemsSource = variants;
                _variant.Tag = deviceSet;
                _variant.SelectedIndex = variants.Count > 0 ? 0 : -1;
                ShowPackageOfVariant();
                Status($"Device {item.Name}: {deviceSet.Gates.Count} gate(s), {deviceSet.Devices.Count} package variant(s), "
                    + $"{deviceSet.Devices.Values.Sum(d => d.Technologies.Count)} technolog(ies); prefix {(deviceSet.Prefix.Length == 0 ? "none" : deviceSet.Prefix)}, value {(deviceSet.UserValue ? "on" : "off")}");
                break;
        }
    }

    private void ShowPackageOfVariant()
    {
        if (_variant.Tag is not DeviceSet deviceSet || _variant.SelectedIndex < 0)
        {
            _packagePreview.ShowPreview(null, _layers);
            return;
        }
        var device = deviceSet.Devices.Values.ElementAt(_variant.SelectedIndex);
        _packagePreview.ShowPreview(_library.Packages.TryGetValue(device.Package, out var package) ? SheetView.OfPackage(package) : null, _layers);
    }

    private string Users(LibraryKind kind, string name)
    {
        var users = _document.UsedBy(kind, name);
        return users.Count == 0 ? "no device" : $"{users.Count} device(s)";
    }

    private void SelectUsed()
    {
        MarkUsed();
        foreach (var kind in new[] { LibraryKind.Package, LibraryKind.Symbol })
        {
            _lists[kind].SelectedItems?.Clear();
            foreach (var item in _items[kind].Where(i => i.Used))
                _lists[kind].SelectedItems?.Add(item);
        }
    }

    private void SelectUsers(LibraryKind kind)
    {
        var users = Selected(kind).SelectMany(i => _document.UsedBy(kind, i.Name)).ToHashSet();
        var list = _lists[LibraryKind.DeviceSet];
        list.SelectedItems?.Clear();
        foreach (var item in _items[LibraryKind.DeviceSet].Where(i => users.Contains(i.Name)))
            list.SelectedItems?.Add(item);
        Status(users.Count == 0 ? "No device uses it." : $"{users.Count} device(s) use it.");
    }

    /// <summary>Shows a symbol, package or device and opens it in its editor; false when the library has none of that name.</summary>
    public bool OpenElement(LibraryKind kind, string name)
    {
        _filter.Text = "";
        Fill();
        if (_items[kind].FirstOrDefault(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } item)
            return false;
        var list = _lists[kind];
        list.SelectedItems?.Clear();
        list.SelectedItem = item;
        list.ScrollIntoView(item);
        Edit(kind);
        return true;
    }

    // ---- Editing ----

    private readonly Dictionary<(LibraryKind, string), SymbolEditorWindow> _symbolEditors = new();
    private readonly Dictionary<string, DeviceEditorWindow> _deviceEditors = new();

    /// <summary>Opens the selected symbol or package in its editor (one window each).</summary>
    private void Edit(LibraryKind kind)
    {
        if (Selected(kind).LastOrDefault() is not { } item)
            return;
        if (kind == LibraryKind.DeviceSet)
        {
            if (_deviceEditors.TryGetValue(item.Name, out var openDevice))
            {
                openDevice.Activate();
                return;
            }
            var device = new DeviceEditorWindow(_document, item.Name, () =>
            {
                Reload();
                ShowPreview(LibraryKind.DeviceSet);
            });
            _deviceEditors[item.Name] = device;
            device.Closed += (_, _) => _deviceEditors.Remove(item.Name);
            device.Show();
            return;
        }
        if (_symbolEditors.TryGetValue((kind, item.Name), out var open))
        {
            open.Activate();
            return;
        }
        var window = new SymbolEditorWindow(_document, kind, item.Name, () =>
        {
            Reload();
            ShowPreview(kind);
        });
        _symbolEditors[(kind, item.Name)] = window;
        window.Closed += (_, _) => _symbolEditors.Remove((kind, item.Name));
        window.Show();
    }

    private async Task NewElementAsync(LibraryKind kind)
    {
        var noun = kind switch { LibraryKind.Package => "package", LibraryKind.Symbol => "symbol", _ => "device" };
        var answer = await new InputDialog($"New {noun}", $"Name of the new {noun}:", "").ShowDialog<InputResult?>(this);
        if (answer is not { Text.Length: > 0 })
            return;
        Try(() =>
        {
            if (kind == LibraryKind.Package)
                _document.AddPackage(answer.Text);
            else if (kind == LibraryKind.Symbol)
                _document.AddSymbol(answer.Text);
            else
                _document.AddDeviceSet(answer.Text);
        }, $"{noun} {answer.Text} added");
        var list = _lists[kind];
        list.SelectedItems?.Clear();
        if (_items[kind].FirstOrDefault(i => i.Name == answer.Text.Trim()) is { } item)
        {
            list.SelectedItem = item;
            Edit(kind);
        }
    }

    // ---- Changes ----

    private void CopySelection(LibraryKind kind)
    {
        var items = Selected(kind);
        if (items.Count == 0)
        {
            Status("Select what to copy first.");
            return;
        }
        LibraryClipboard.Current = LibraryClipboard.Copy(_document.Library, items.Select(i => (i.Kind, i.Name)), _document.Drawing.Element("layers"));
        Status($"Copied {LibraryClipboard.Current.Describe()}. Paste with Ctrl+V here or in another library.");
    }

    private async Task PasteAsync()
    {
        if (LibraryClipboard.Current is not { IsEmpty: false } clipboard)
        {
            Status("Nothing copied yet: copy devices, packages or symbols in a library first.");
            return;
        }
        var replace = false;
        var conflicts = _document.Conflicts(clipboard);
        if (conflicts.Count > 0)
        {
            var answer = await new ChooseDialog("Paste",
                $"This library already has {string.Join(", ", conflicts.Take(5))}{(conflicts.Count > 5 ? ", ..." : "")}.",
                ["Keep both (paste under a new name)", "Replace the existing device(s)"]).ShowDialog<string?>(this);
            if (answer is null)
                return;
            replace = answer.StartsWith("Replace", StringComparison.Ordinal);
        }
        Status(_document.Paste(clipboard, replace));
        Reload();
    }

    private async Task DuplicateAsync(LibraryKind kind)
    {
        if (Selected(kind).LastOrDefault() is not { } item)
            return;
        var answer = await new InputDialog("Duplicate", $"New name for the copy of {item.Name}:", item.Name + "_COPY").ShowDialog<InputResult?>(this);
        if (answer is not { Text.Length: > 0 })
            return;
        Try(() => _document.Duplicate(kind, item.Name, answer.Text), $"{item.Name} duplicated as {answer.Text}");
    }

    private async Task RenameAsync(LibraryKind kind)
    {
        if (Selected(kind).LastOrDefault() is not { } item)
            return;
        var answer = await new InputDialog("Rename", $"New name for {item.Name}:", item.Name).ShowDialog<InputResult?>(this);
        if (answer is not { Text.Length: > 0 } || answer.Text == item.Name)
            return;
        Try(() => _document.Rename(kind, item.Name, answer.Text), $"{item.Name} renamed to {answer.Text}");
    }

    private async Task RemoveAsync(LibraryKind kind)
    {
        var items = Selected(kind);
        if (items.Count == 0)
            return;
        var names = string.Join(", ", items.Take(5).Select(i => i.Name)) + (items.Count > 5 ? ", ..." : "");
        if (!await new ConfirmDialog("Remove", $"Remove {names} from the library?", "Remove").ShowDialog<bool>(this))
            return;
        var failed = new List<string>();
        foreach (var item in items)
        {
            try
            {
                _document.Remove(kind, item.Name);
            }
            catch (InvalidOperationException ex)
            {
                failed.Add(ex.Message);
            }
        }
        Status(failed.Count == 0 ? $"Removed {names}" : "Not removed: " + string.Join(" ", failed));
        Reload();
    }

    private async Task DescribeAsync(LibraryKind kind)
    {
        if (Selected(kind).LastOrDefault() is not { } item)
            return;
        var text = await new TextDialog($"Description of {item.Name}", "Description (HTML allowed):", _document.Description(kind, item.Name)).ShowDialog<string?>(this);
        if (text is null)
            return;
        Try(() => _document.SetDescription(kind, item.Name, text), $"Description of {item.Name} changed");
        ShowPreview(kind);
    }

    private void Try(Action change, string done)
    {
        try
        {
            change();
            Status(done);
        }
        catch (InvalidOperationException ex)
        {
            Status(ex.Message);
        }
        Reload();
    }

    private void Undo()
    {
        Status(_document.Undo() ? "Undone" : "Nothing to undo");
        Reload();
    }

    private void Redo()
    {
        Status(_document.Redo() ? "Redone" : "Nothing to redo");
        Reload();
    }

    private async Task SaveAsync()
    {
        if (_document.Path is null)
        {
            await SaveAsAsync();
            return;
        }
        _document.Save();
        Status($"Saved {_document.Path}");
        UpdateTitle();
    }

    private async Task SaveAsAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save library as",
            SuggestedFileName = _document.Name + ".lbr",
            DefaultExtension = "lbr",
            FileTypeChoices = [new FilePickerFileType("Eagle library") { Patterns = ["*.lbr"] }],
        });
        if (file?.TryGetLocalPath() is not { } path)
            return;
        _document.Save(path);
        Status($"Saved {path}");
        UpdateTitle();
    }

    private bool _closeConfirmed;

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        // Open symbol editors write their symbols into the library first.
        foreach (var editor in _symbolEditors.Values.ToList())
            editor.Close();
        foreach (var device in _deviceEditors.Values.ToList())
            device.Close();
        if (!_document.IsModified || _closeConfirmed)
            return;
        e.Cancel = true;
        var choice = await new SaveChangesDialog(_document.Name + ".lbr").ShowDialog<SaveChoice>(this);
        if (choice == SaveChoice.Cancel)
            return;
        if (choice == SaveChoice.Save)
        {
            await SaveAsync();
            if (_document.IsModified)
                return;
        }
        _closeConfirmed = true;
        Close();
    }

    private async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_filter.IsFocused && e.KeyModifiers == KeyModifiers.Control && e.Key is Key.C or Key.V or Key.X or Key.A or Key.Z or Key.Y)
            return;
        switch (e.KeyModifiers, e.Key)
        {
            case (KeyModifiers.Control, Key.C):
                CopySelection(_focused);
                break;
            case (KeyModifiers.Control, Key.V):
                await PasteAsync();
                break;
            case (KeyModifiers.Control, Key.Z):
                Undo();
                break;
            case (KeyModifiers.Control, Key.Y):
                Redo();
                break;
            case (KeyModifiers.Control, Key.S):
                await SaveAsync();
                break;
            case (KeyModifiers.None, Key.Delete) when !_filter.IsFocused:
                await RemoveAsync(_focused);
                break;
            case (KeyModifiers.None, Key.F2):
                await RenameAsync(_focused);
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}

/// <summary>Helpers shared by the library editor's windows.</summary>
public static class LibraryEditorStyles
{
    /// <summary>Compact list rows, as in Eagle's tables.</summary>
    public static T Compact<T>(T list) where T : ListBox
    {
        list.Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.OfType<ListBoxItem>(x))
        {
            Setters =
            {
                new Avalonia.Styling.Setter(ListBoxItem.PaddingProperty, new Thickness(6, 2)),
                new Avalonia.Styling.Setter(ListBoxItem.MinHeightProperty, 0.0),
            },
        });
        return list;
    }
}

/// <summary>A longer text to edit (a description). Returns the text, or null when cancelled.</summary>
public sealed class TextDialog : Window
{
    public TextDialog(string title, string prompt, string text)
    {
        Title = title;
        Width = 560;
        Height = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var box = new TextBox { Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas, Menlo, monospace") };
        var ok = new Button { Content = "OK", MinWidth = 90 };
        ok.Click += (_, _) => Close(box.Text ?? "");
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var label = new TextBlock { Text = prompt, Margin = new Thickness(0, 0, 0, 6) };
        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(label, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(label);
        root.Children.Add(buttons);
        root.Children.Add(box);
        Content = root;
        Opened += (_, _) => box.Focus();
    }
}
