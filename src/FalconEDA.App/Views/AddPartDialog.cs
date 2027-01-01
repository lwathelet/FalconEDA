using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using FalconEDA.App.Controls;
using FalconEDA.App.Services;
using FalconEDA.Core;
using FalconEDA.IO;
using Point = FalconEDA.Core.Point;

namespace FalconEDA.App.Views;

/// <summary>
/// The library browser behind ADD: search all devices by name, library, package or description,
/// see the symbol, and choose one. Returns the ADD argument, e.g. R-EU_R0402@rcl, or null.
/// </summary>
public sealed class AddPartDialog : Window
{
    private const int MaxResults = 300;

    private readonly LibraryCatalog _catalog;
    private readonly TextBox _search = new() { PlaceholderText = "Search: name, library, package or description, e.g. R-EU 0402" };
    private readonly TreeView _results = new();
    private readonly TextBlock _count = new() { Margin = new Thickness(0, 4) };
    private readonly CheckBox _inAttributes = new() { Content = "Search in the attributes", Margin = new Thickness(0, 4) };
    // The symbol and package drawn as in the editors: texts, filled shapes, pad names, in the layers' colours.
    private readonly EditorCanvas _preview = new() { Height = 260 };
    private readonly EditorCanvas _package = new() { Height = 260 };
    private readonly Grid _attributes = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
    private static readonly IReadOnlyList<Layer> PreviewLayers =
        Schematic.DefaultLayers().Select(l => { l.Visible = l.Number != 93; return l; }).ToList();
    private readonly TextBlock _details = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(200) };

    private readonly IReadOnlyList<string> _recent;

    public AddPartDialog(LibraryCatalog catalog, string? filter, IReadOnlyList<string>? recent = null)
    {
        _catalog = catalog;
        _recent = recent ?? [];
        Title = "ADD";
        Width = 1100;
        Height = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowSizing.FitToScreen(this);

        // Library, then device, then its package variants; a name column and a description column.
        _results.ItemTemplate = new FuncTreeDataTemplate<LibraryNode>((node, _) =>
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("260,*") };
            row.Children.Add(new TextBlock { Text = node?.Name ?? "", TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
            var description = new TextBlock { Text = node?.Description ?? "", Foreground = Avalonia.Media.Brushes.DimGray, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
            Grid.SetColumn(description, 1);
            row.Children.Add(description);
            return row;
        }, node => node.Children);
        _results.Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.OfType<TreeViewItem>(x))
        {
            Setters = { new Avalonia.Styling.Setter(TreeViewItem.IsExpandedProperty, new Avalonia.Data.Binding(nameof(LibraryNode.IsExpanded)) { Mode = Avalonia.Data.BindingMode.TwoWay }) },
        });
        _results.SelectionChanged += (_, _) => ShowSelected();
        _results.DoubleTapped += (_, _) => Choose();

        _searchDelay.Tick += (_, _) =>
        {
            _searchDelay.Stop();
            Search();
        };
        _search.TextChanged += (_, _) =>
        {
            _searchDelay.Stop();
            _searchDelay.Start();
        };
        _search.Text = filter ?? "";

        var ok = new Button { Content = "OK", MinWidth = 90, IsDefault = true };
        ok.Click += (_, _) => Choose();
        // Open the library with this device in the library editor (the dialog closes).
        var edit = new Button { Content = "Edit in library", MinWidth = 90 };
        edit.Click += (_, _) =>
        {
            if ((_results.SelectedItem as LibraryNode)?.Entry is not { } entry)
                return;
            EditRequest = (entry.LibraryPath, entry.DeviceSet, entry.Library);
            Close(null);
        };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close(null);

        var left = new DockPanel();
        _inAttributes.IsCheckedChanged += (_, _) => Search();
        DockPanel.SetDock(_inAttributes, Dock.Top);
        DockPanel.SetDock(_search, Dock.Top);
        DockPanel.SetDock(_count, Dock.Bottom);
        left.Children.Add(_search);
        left.Children.Add(_inAttributes);
        left.Children.Add(_count);
        left.Children.Add(_results);

        // Fitted again once they have their size (the first fit can come before the layout).
        _preview.SizeChanged += (_, _) => _preview.ShowPreview(_symbolView, PreviewLayers);
        _package.SizeChanged += (_, _) => _package.ShowPreview(_packageView, PreviewLayers);
        // Every pane can be sized: list | right side, symbol | package, previews over details.
        static GridSplitter Splitter(bool vertical) => new()
        {
            Background = Avalonia.Media.Brushes.Transparent,
            ResizeDirection = vertical ? GridResizeDirection.Columns : GridResizeDirection.Rows,
            Width = vertical ? 6 : double.NaN,
            Height = vertical ? double.NaN : 6,
        };
        static void Place(Grid grid, Control child, int column, int row = 0)
        {
            Grid.SetColumn(child, column);
            Grid.SetRow(child, row);
            grid.Children.Add(child);
        }

        var previews = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*") };
        _preview.Height = double.NaN;
        _package.Height = double.NaN;
        Place(previews, _preview, 0);
        Place(previews, Splitter(true), 1);
        Place(previews, _package, 2);

        var details = new StackPanel { Spacing = 8 };
        details.Children.Add(_details);
        details.Children.Add(new TextBlock { Text = "Attributes", FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new Thickness(0, 4, 0, 0) });
        details.Children.Add(_attributes);

        var right = new Grid { RowDefinitions = new RowDefinitions("260,Auto,*"), Margin = new Thickness(6, 0, 0, 0) };
        Place(right, previews, 0, 0);
        Place(right, Splitter(false), 0, 1);
        Place(right, new ScrollViewer { Content = details }, 0, 2);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(edit);
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,Auto,2*"), Margin = new Thickness(12) };
        Place(grid, left, 0);
        Place(grid, Splitter(true), 1);
        Place(grid, right, 2);

        var root = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        buttons.Margin = new Thickness(12);
        root.Children.Add(buttons);
        root.Children.Add(grid);
        Content = root;

        // Up and Down in the search box move through the devices found.
        _search.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is not (Key.Down or Key.Up) || _leaves.Count == 0)
                return;
            var index = _results.SelectedItem is LibraryNode current ? _leaves.IndexOf(current) : -1;
            index = Math.Clamp(index + (e.Key == Key.Down ? 1 : -1), 0, _leaves.Count - 1);
            Select(_leaves[index]);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        Opened += (_, _) => _search.Focus();
        if (!catalog.IsReady)
            catalog.Ready += () => Dispatcher.UIThread.Post(Search);
        Search();
    }

    private void Search()
    {
        if (!_catalog.IsReady)
        {
            _count.Text = "Reading the library folders...";
            return;
        }

        var text = _search.Text ?? "";
        var searching = text.Trim().Length > 0;
        var found = searching ? _catalog.Index.Search(text, _inAttributes.IsChecked == true).ToList() : _catalog.Index.Entries.ToList();
        // With a search the tree opens up to the devices found (unless there are very many); without, only libraries show.
        var open = searching && found.Count <= MaxResults;
        var libraries = LibraryNode.Tree(found, open);
        // Without a search, the parts used last come first, ready to pick.
        if (!searching && RecentNode() is { } recent)
            libraries.Insert(0, recent);
        _leaves = libraries.SelectMany(LibraryNode.Leaves).ToList();
        _results.ItemsSource = libraries;
        var libraryCount = libraries.Count;
        _count.Text = searching
            ? $"{found.Count} device(s) in {libraryCount} of {_catalog.Index.Paths.Count} libraries" + (open ? "" : "; type more to open them")
            : $"{_catalog.Index.Paths.Count} libraries";
        if ((open || !searching) && _leaves.Count > 0)
            Select(_leaves[0]);
    }

    private LibraryNode? RecentNode()
    {
        var byName = _catalog.Index.Entries
            .GroupBy(e => e.AddName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var node = new LibraryNode { Name = "Recently used", IsExpanded = true };
        foreach (var name in _recent)
            if (byName.TryGetValue(name, out var entry))
                node.Children.Add(new LibraryNode { Name = entry.AddName, Description = entry.Description, Entry = entry });
        return node.Children.Count > 0 ? node : null;
    }

    private List<LibraryNode> _leaves = [];

    private void Select(LibraryNode node)
    {
        _results.SelectedItem = node;
        Dispatcher.UIThread.Post(() => (_results.ContainerFromItem(node) as Control)?.BringIntoView(), DispatcherPriority.Background);
    }

    private SheetView? _symbolView, _packageView;

    /// <summary>Set when the dialog was closed with Edit in library: the library file and device set to open.</summary>
    public (string Path, string DeviceSet, string Library)? EditRequest { get; private set; }

    private void ShowSelected()
    {
        _attributes.Children.Clear();
        _attributes.RowDefinitions.Clear();
        if ((_results.SelectedItem as LibraryNode)?.Entry is not { } entry)
        {
            _preview.ShowPreview(null, PreviewLayers);
            _package.ShowPreview(null, PreviewLayers);
            _details.Text = "";
            return;
        }

        var library = _catalog.Load(entry.Library);
        var deviceSet = library?.DeviceSets.GetValueOrDefault(entry.DeviceSet);

        // Every gate, side by side in rows of up to three, each with its name.
        var placed = new List<(Symbol Symbol, Point At, string Label)>();
        if (library is not null && deviceSet is not null)
        {
            double x = 0, y = 0, rowHeight = 0;
            var i = 0;
            foreach (var gate in deviceSet.Gates.Values)
            {
                if (library.Symbols.GetValueOrDefault(gate.Symbol) is not { } symbol)
                    continue;
                var bounds = SheetView.OfSymbol(symbol).Bounds() ?? new FalconEDA.Core.Rect(new Point(0, 0), new Point(0, 0));
                if (i > 0 && i % 3 == 0)
                    (x, y, rowHeight) = (0, y - rowHeight - 7.62, 0);
                placed.Add((symbol, new Point(x - bounds.Min.X, y - bounds.Max.Y), deviceSet.Gates.Count > 1 ? gate.Name : ""));
                x += bounds.Max.X - bounds.Min.X + 7.62;
                rowHeight = Math.Max(rowHeight, bounds.Max.Y - bounds.Min.Y);
                i++;
            }
        }
        var package = library?.Packages.GetValueOrDefault(entry.Package);
        _preview.ShowPreview(placed.Count == 0 ? null : SheetView.OfGates(placed), PreviewLayers);
        _symbolView = placed.Count == 0 ? null : SheetView.OfGates(placed);
        _packageView = package is null ? null : SheetView.OfPackage(package);
        _package.ShowPreview(_packageView, PreviewLayers);

        var gates = entry.Gates > 1 ? $"\nGates: {entry.Gates}" : "";
        var technology = entry.Technology.Length > 0 ? $"\nTechnology: {entry.Technology}" : "";
        var packageText = package is { Description.Length: > 0 } ? $"\nPackage: {entry.Package}, {PlainText(package.Description)}" : $"\nPackage: {entry.Package}";
        _details.Text = $"{entry.FullName}\nLibrary: {entry.Library}{packageText}{technology}{gates}\nPrefix: {entry.Prefix}\n\n{entry.Description}\n\n{entry.LibraryPath}";

        // The technology's attributes, as the part will get them.
        var attributes = deviceSet?.Devices.GetValueOrDefault(entry.Device)?.Technologies.GetValueOrDefault(entry.Technology);
        var row = 0;
        foreach (var (name, value) in (attributes ?? new Dictionary<string, string>()).OrderBy(a => a.Key, StringComparer.OrdinalIgnoreCase))
        {
            _attributes.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var key = new TextBlock { Text = name, Margin = new Thickness(0, 1, 16, 1), Foreground = Avalonia.Media.Brushes.DimGray };
            var text = new SelectableTextBlock { Text = value, Margin = new Thickness(0, 1), TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            Grid.SetRow(key, row);
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 1);
            _attributes.Children.Add(key);
            _attributes.Children.Add(text);
            row++;
        }
        if (row == 0)
            _attributes.Children.Add(new TextBlock { Text = "(none)", Foreground = Avalonia.Media.Brushes.Gray });
    }

    private static string PlainText(string html) =>
        System.Text.RegularExpressions.Regex.Replace(System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", " ")), @"\s+", " ").Trim();

    private void Choose()
    {
        if ((_results.SelectedItem as LibraryNode)?.Entry is { } entry)
            Close(entry.AddName);
    }
}

/// <summary>A line of the ADD tree: a library, a device, or one package variant of it (which is what is added).</summary>
public sealed class LibraryNode
{
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public DeviceEntry? Entry { get; init; }
    public List<LibraryNode> Children { get; } = [];
    public bool IsExpanded { get; set; }

    public static IEnumerable<LibraryNode> Leaves(LibraryNode node) =>
        node.Entry is not null ? [node] : node.Children.SelectMany(Leaves);

    /// <summary>Libraries by name, their devices, and under a device its variants when it has more than one.</summary>
    public static List<LibraryNode> Tree(IEnumerable<DeviceEntry> entries, bool open) => entries
        .GroupBy(e => e.LibraryPath)
        .Select(library =>
        {
            var first = library.First();
            var node = new LibraryNode { Name = first.Library, Description = first.LibraryPath, IsExpanded = open };
            foreach (var set in library.GroupBy(e => e.DeviceSet).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                var devices = set.ToList();
                if (devices.Count == 1)
                {
                    node.Children.Add(new LibraryNode { Name = devices[0].FullName, Description = devices[0].Description, Entry = devices[0] });
                    continue;
                }
                var parent = new LibraryNode { Name = set.Key, Description = devices[0].Description, IsExpanded = open };
                foreach (var device in devices)
                    parent.Children.Add(new LibraryNode { Name = device.FullName, Description = device.Package, Entry = device });
                node.Children.Add(parent);
            }
            return node;
        })
        .OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
        .ToList();
}
