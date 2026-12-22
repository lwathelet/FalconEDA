using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using FalconEDA.Core;

namespace FalconEDA.App.Views;

/// <summary>What the assembly variants window gives back: the variants, the current one, and each part's changes.</summary>
public sealed record VariantsResult(
    IReadOnlyList<string> Variants, string Current, IReadOnlyDictionary<string, IReadOnlyDictionary<string, PartVariant>> Changes);

/// <summary>
/// Assembly variants: the parts (with a package) with their value, technology and description, and for each variant
/// whether it is fitted, and another value or technology where the device allows one. Variants are made, renamed and
/// deleted above; the current one is chosen there too.
/// </summary>
public sealed class VariantsDialog : Window
{
    private readonly Schematic _schematic;
    private readonly List<Part> _parts;
    private readonly List<string> _variants;
    private readonly Dictionary<string, Dictionary<string, PartVariant>> _changes;
    private string _current;
    private readonly ComboBox _chosen = new() { MinWidth = 140 };
    private readonly ComboBox _currentBox = new() { MinWidth = 140 };
    private readonly ScrollViewer _table = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _error = new() { Foreground = Brushes.IndianRed };

    public VariantsDialog(Schematic schematic)
    {
        _schematic = schematic;
        _variants = schematic.Variants.ToList();
        _current = schematic.CurrentVariant;
        _parts = schematic.Parts.Values.Where(p => Device(p) is { Package.Length: > 0 }).OrderBy(p => p.Name, NaturalOrder.Instance).ToList();
        _changes = _parts.ToDictionary(p => p.Name, p => new Dictionary<string, PartVariant>(p.Variants, StringComparer.Ordinal));
        Title = "Assembly variants";
        Width = 1000;
        Height = 640;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var add = new Button { Content = "New..." };
        add.Click += async (_, _) =>
        {
            var name = await AskAsync("New assembly variant", "Name of the new variant:", "");
            if (name is null)
                return;
            _variants.Add(name);
            Rebuild(choose: name);
        };
        var rename = new Button { Content = "Rename..." };
        rename.Click += async (_, _) =>
        {
            if (_chosen.SelectedItem is not string old)
                return;
            var name = await AskAsync("Rename assembly variant", $"New name for {old}:", old);
            if (name is null || name == old)
                return;
            _variants[_variants.IndexOf(old)] = name;
            foreach (var changes in _changes.Values)
            {
                if (changes.Remove(old, out var change))
                    changes[name] = change;
            }
            if (_current == old)
                _current = name;
            Rebuild(choose: name);
        };
        var delete = new Button { Content = "Delete" };
        delete.Click += (_, _) =>
        {
            if (_chosen.SelectedItem is not string old)
                return;
            _variants.Remove(old);
            foreach (var changes in _changes.Values)
                changes.Remove(old);
            if (_current == old)
                _current = "";
            Rebuild(choose: _variants.FirstOrDefault());
        };
        _currentBox.SelectionChanged += (_, _) =>
        {
            if (_currentBox.SelectedItem is string shown)
                _current = shown == MainDefault ? "" : shown;
        };

        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        top.Children.Add(new TextBlock { Text = "Variant:", VerticalAlignment = VerticalAlignment.Center });
        top.Children.Add(_chosen);
        top.Children.Add(add);
        top.Children.Add(rename);
        top.Children.Add(delete);
        top.Children.Add(new Border { Width = 24 });
        top.Children.Add(new TextBlock { Text = "Current:", VerticalAlignment = VerticalAlignment.Center });
        top.Children.Add(_currentBox);

        var ok = new Button { Content = "OK", MinWidth = 90, IsDefault = true };
        ok.Click += (_, _) => Close(new VariantsResult(_variants.ToList(), _current,
            _changes.ToDictionary(c => c.Key, c => (IReadOnlyDictionary<string, PartVariant>)c.Value.Where(v => _variants.Contains(v.Key)).ToDictionary(v => v.Key, v => v.Value))));
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        DockPanel.SetDock(_error, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(buttons);
        root.Children.Add(_error);
        root.Children.Add(_table);
        Content = root;
        Rebuild(choose: _current.Length > 0 ? _current : _variants.FirstOrDefault());
    }

    private const string MainDefault = "(default)";

    private Device? Device(Part part) =>
        _schematic.Libraries.GetValueOrDefault(part.LibraryKey)?.DeviceSets.GetValueOrDefault(part.DeviceSet)?.Devices.GetValueOrDefault(part.Device);

    private bool UserValue(Part part) =>
        _schematic.Libraries.GetValueOrDefault(part.LibraryKey)?.DeviceSets.GetValueOrDefault(part.DeviceSet)?.UserValue == true;

    private string Description(Part part) =>
        _schematic.Libraries.GetValueOrDefault(part.LibraryKey)?.DeviceSets.GetValueOrDefault(part.DeviceSet)?.Source is System.Xml.Linq.XElement e
            ? FirstLine((string?)e.Element("description") ?? "")
            : "";

    private static string FirstLine(string html) =>
        System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", "\n").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";

    // The table again, after the variants changed.
    private void Rebuild(string? choose)
    {
        _chosen.ItemsSource = _variants.ToList();
        _chosen.SelectedItem = choose is not null && _variants.Contains(choose) ? choose : _variants.FirstOrDefault();
        _currentBox.ItemsSource = _variants.Prepend(MainDefault).ToList();
        _currentBox.SelectedItem = _current.Length == 0 ? MainDefault : _current;

        var grid = new Grid { ColumnSpacing = 6, RowSpacing = 2 };
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));      // part
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));      // value
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));      // technology
        grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(220)));  // description
        foreach (var _ in _variants)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));  // fitted
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(90)));  // value
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(80)));  // technology
        }
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        void Put(Control c, int row, int column, int span = 1)
        {
            Grid.SetRow(c, row);
            Grid.SetColumn(c, column);
            Grid.SetColumnSpan(c, span);
            grid.Children.Add(c);
        }
        TextBlock Head(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Bottom };
        Put(Head("Part"), 1, 0);
        Put(Head("Value"), 1, 1);
        Put(Head("Technology"), 1, 2);
        Put(Head("Description"), 1, 3);
        for (var v = 0; v < _variants.Count; v++)
        {
            Put(new Border
            {
                BorderBrush = Brushes.Gray, BorderThickness = new Thickness(0, 0, 0, 1),
                Child = new TextBlock { Text = _variants[v], FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center },
            }, 0, 4 + v * 3, 3);
            Put(Head("Fitted"), 1, 4 + v * 3);
            Put(Head("Value"), 1, 5 + v * 3);
            Put(Head("Technology"), 1, 6 + v * 3);
        }

        var row = 2;
        foreach (var part in _parts)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var device = Device(part);
            var technologies = device?.Technologies.Keys.ToList() ?? [];
            var userValue = UserValue(part);
            Put(new TextBlock { Text = part.Name, VerticalAlignment = VerticalAlignment.Center }, row, 0);
            Put(new TextBlock { Text = part.Value ?? Schematic.DeviceName(part), VerticalAlignment = VerticalAlignment.Center }, row, 1);
            Put(new TextBlock { Text = part.Technology, VerticalAlignment = VerticalAlignment.Center }, row, 2);
            Put(new TextBlock { Text = Description(part), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }, row, 3);
            for (var v = 0; v < _variants.Count; v++)
            {
                var variant = _variants[v];
                var changes = _changes[part.Name];
                PartVariant Now() => changes.GetValueOrDefault(variant) ?? new PartVariant();
                void Set(PartVariant change)
                {
                    if (change == new PartVariant())
                        changes.Remove(variant);
                    else
                        changes[variant] = change;
                }
                var fitted = new CheckBox { IsChecked = Now().Populate, VerticalAlignment = VerticalAlignment.Center };
                fitted.IsCheckedChanged += (_, _) => Set(Now() with { Populate = fitted.IsChecked == true });
                Put(fitted, row, 4 + v * 3);
                // Another value only where the device takes a value typed in (as in Eagle).
                var value = new TextBox { Text = Now().Value ?? "", IsEnabled = userValue, Padding = new Thickness(4, 0), MinHeight = 0, Height = 24, FontSize = 12, VerticalContentAlignment = VerticalAlignment.Center };
                value.TextChanged += (_, _) => Set(Now() with { Value = string.IsNullOrWhiteSpace(value.Text) ? null : value.Text.Trim() });
                Put(value, row, 5 + v * 3);
                if (technologies.Count > 1)
                {
                    var technology = new ComboBox
                    {
                        ItemsSource = technologies.Prepend("").ToList(),
                        SelectedItem = Now().Technology ?? "",
                        MinHeight = 0,
                        Height = 24,
                        FontSize = 12,
                        Padding = new Thickness(4, 0),
                    };
                    technology.SelectionChanged += (_, _) => Set(Now() with { Technology = technology.SelectedItem is string t && t.Length > 0 ? t : null });
                    Put(technology, row, 6 + v * 3);
                }
            }
            row++;
        }
        _table.Content = _variants.Count == 0
            ? new TextBlock { Text = "No assembly variants yet: New... makes one; each part is then fitted with its own value unless the variant says otherwise.", TextWrapping = TextWrapping.Wrap }
            : grid;
    }

    private async System.Threading.Tasks.Task<string?> AskAsync(string title, string prompt, string text)
    {
        _error.Text = "";
        var answer = await new InputDialog(title, prompt, text).ShowDialog<InputResult?>(this);
        var name = answer?.Text.Trim();
        if (string.IsNullOrEmpty(name))
            return null;
        if (name.Any(c => char.IsWhiteSpace(c) || c is '\'' or ';') || (_variants.Contains(name) && name != text))
        {
            _error.Text = $"'{name}' cannot be used: no spaces, quotes or ';', and not a name already taken.";
            return null;
        }
        return name;
    }
}
