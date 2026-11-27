using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FalconEDA.Core;

namespace FalconEDA.App.Views;

/// <summary>
/// RENUMBER: the order (rows or columns), how sheets are numbered, the first number and which prefixes, with a
/// preview of the new names. Returns the options, or null when cancelled.
/// </summary>
public sealed class RenumberDialog : Window
{
    private readonly Schematic _schematic;
    private readonly RadioButton _rows = new() { Content = "Rows: top to bottom, left to right in a row", GroupName = "order", IsChecked = true };
    private readonly RadioButton _columns = new() { Content = "Columns: left to right, top to bottom in a column", GroupName = "order" };
    private readonly ComboBox _sheets = new() { ItemsSource = new[] { "Numbers run on across sheets", "Sheet n starts at n×100 (R101, R201...)", "Sheet n starts at n×1000 (R1001...)" }, SelectedIndex = 0, MinWidth = 320 };
    private readonly NumericUpDown _start = new() { Minimum = 0, Maximum = 99999, Value = 1, Increment = 1, FormatString = "0", Width = 90, ShowButtonSpinner = false };
    private readonly TextBox _prefixes = new() { PlaceholderText = "All, or e.g. R, C, L", Width = 200 };
    private readonly ListBox _preview = LibraryEditorStyles.Compact(new ListBox());
    private readonly TextBlock _summary = new() { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };

    public RenumberDialog(Schematic schematic)
    {
        _schematic = schematic;
        Title = "Renumber parts";
        Width = 760;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        foreach (var radio in new[] { _rows, _columns })
            radio.IsCheckedChanged += (_, _) => Preview();
        _sheets.SelectionChanged += (_, _) => Preview();
        _start.ValueChanged += (_, _) => Preview();
        _prefixes.TextChanged += (_, _) => Preview();

        static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var options = new StackPanel { Spacing = 6 };
        options.Children.Add(new TextBlock { Text = "Order on each sheet", FontWeight = FontWeight.SemiBold });
        options.Children.Add(_rows);
        options.Children.Add(_columns);
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        line.Children.Add(Label("Sheets:"));
        line.Children.Add(_sheets);
        options.Children.Add(line);
        var line2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        line2.Children.Add(Label("First number:"));
        line2.Children.Add(_start);
        line2.Children.Add(Label("   Prefixes:"));
        line2.Children.Add(_prefixes);
        options.Children.Add(line2);
        options.Children.Add(new TextBlock { Text = "Supply symbols and frames (no package) keep their names.", Opacity = 0.6, FontSize = 12 });

        var ok = new Button { Content = "Renumber", MinWidth = 100 };
        ok.Click += (_, _) => Close(Options());
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var bottom = new StackPanel();
        bottom.Children.Add(_summary);
        bottom.Children.Add(buttons);

        var previewHeader = new TextBlock { Text = "New names", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 4) };
        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(options, Dock.Top);
        DockPanel.SetDock(previewHeader, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(options);
        root.Children.Add(previewHeader);
        root.Children.Add(bottom);
        root.Children.Add(new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Child = _preview });
        Content = root;
        Preview();
    }

    private RenumberOptions Options() => new()
    {
        Rows = _rows.IsChecked == true,
        SheetStep = _sheets.SelectedIndex switch { 1 => 100, 2 => 1000, _ => 0 },
        Start = (int)(_start.Value ?? 1),
        Prefixes = (_prefixes.Text ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries).Select(p => p.ToUpperInvariant()).ToList(),
    };

    private void Preview()
    {
        var plan = Renumber.Plan(_schematic, Options());
        _preview.ItemsSource = plan.OrderBy(p => p.Value, NaturalOrder.Instance).Select(p => $"{p.Key}  →  {p.Value}").ToList();
        _summary.Text = plan.Count == 0 ? "The parts are already numbered in this order." : $"{plan.Count} part(s) get a new name.";
    }
}
