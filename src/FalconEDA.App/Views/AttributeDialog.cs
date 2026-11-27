using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace FalconEDA.App.Views;

/// <summary>
/// ATTRIBUTE: every attribute of the part, those from the library included, all editable. Changing a library
/// value overrides it for this part only; Reset goes back to the library's value. The part's own attributes can
/// also be renamed, added and deleted. Returns the part's own attributes after editing, or null when cancelled.
/// </summary>
public sealed class AttributeDialog : Window
{
    private sealed class Row
    {
        public TextBox Name { get; } = new() { Width = 160 };
        public TextBox Value { get; } = new() { Width = 260 };
        public string? LibraryValue { get; init; }
        public bool WasOwn { get; init; }
        public bool Overridden { get; set; }
    }

    public AttributeDialog(string part, IReadOnlyDictionary<string, string> own, IReadOnlyDictionary<string, string> fromLibrary)
    {
        Title = $"Attributes of {part}";
        Width = 600;
        Height = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var rows = new List<Row>();
        var list = new StackPanel { Spacing = 4 };
        var ownValues = new Dictionary<string, string>(own, System.StringComparer.OrdinalIgnoreCase);

        void AddRow(string name, string value, string? libraryValue)
        {
            var row = new Row
            {
                LibraryValue = libraryValue,
                WasOwn = ownValues.ContainsKey(name),
                Overridden = libraryValue is null || ownValues.ContainsKey(name),
            };
            row.Name.Text = name;
            row.Value.Text = value;
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            line.Children.Add(row.Name);
            line.Children.Add(row.Value);

            if (libraryValue is not null)
            {
                // The name comes from the library; the value may be changed for this part.
                row.Name.IsReadOnly = true;
                var source = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Width = 70, Opacity = 0.7 };
                var reset = new Button { Content = "Reset" };
                ToolTip.SetTip(reset, $"Back to the library's value: {libraryValue}");
                void Show()
                {
                    source.Text = row.Overridden ? "changed" : "library";
                    reset.IsEnabled = row.Overridden;
                }
                row.Value.TextChanged += (_, _) =>
                {
                    if (row.Value.Text != libraryValue)
                        row.Overridden = true;
                    Show();
                };
                reset.Click += (_, _) =>
                {
                    row.Overridden = false;
                    row.Value.Text = libraryValue;
                    Show();
                };
                Show();
                line.Children.Add(reset);
                line.Children.Add(source);
            }
            else
            {
                var delete = new Button { Content = "Delete" };
                delete.Click += (_, _) =>
                {
                    rows.Remove(row);
                    list.Children.Remove(line);
                };
                line.Children.Add(delete);
            }
            rows.Add(row);
            list.Children.Add(line);
        }

        foreach (var name in fromLibrary.Keys.Concat(own.Keys).Distinct(System.StringComparer.OrdinalIgnoreCase).OrderBy(n => n))
        {
            var libraryValue = fromLibrary.FirstOrDefault(a => a.Key.Equals(name, System.StringComparison.OrdinalIgnoreCase)).Value;
            var value = ownValues.TryGetValue(name, out var v) ? v : libraryValue ?? "";
            AddRow(name, value, libraryValue);
        }

        var add = new Button { Content = "New attribute" };
        add.Click += (_, _) =>
        {
            AddRow("", "", null);
            rows[^1].Name.Focus();
        };

        var ok = new Button { Content = "OK", MinWidth = 90, IsDefault = true };
        ok.Click += (_, _) => Close(rows
            // A library value left as it is stays with the library (nothing written for the part).
            .Where(r => r.LibraryValue is null || r.Overridden && (r.WasOwn || r.Value.Text != r.LibraryValue))
            .Select(r => (Name: (r.Name.Text ?? "").Trim().ToUpperInvariant(), Value: r.Value.Text ?? ""))
            .Where(r => r.Name.Length > 0)
            .GroupBy(r => r.Name)
            .ToDictionary(g => g.Key, g => g.Last().Value));
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(add, Dock.Left);
        bottom.Children.Add(add);
        bottom.Children.Add(buttons);

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 0, 4) };
        header.Children.Add(new TextBlock { Text = "Name", Width = 160 });
        header.Children.Add(new TextBlock { Text = "Value" });

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(bottom);
        root.Children.Add(new ScrollViewer { Content = list });
        Content = root;
    }
}

/// <summary>Picks one item from a list (e.g. which gate INVOKE places). Returns it, or null when cancelled.</summary>
public sealed class ChooseDialog : Window
{
    public ChooseDialog(string title, string prompt, IReadOnlyList<string> items)
    {
        Title = title;
        Width = 360;
        Height = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var list = new ListBox { ItemsSource = items, SelectedIndex = 0 };
        list.DoubleTapped += (_, _) => Close(list.SelectedItem as string);
        var ok = new Button { Content = "OK", MinWidth = 90, IsDefault = true };
        ok.Click += (_, _) => Close(list.SelectedItem as string);
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var text = new TextBlock { Text = prompt, Margin = new Thickness(0, 0, 0, 8) };
        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(text, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(text);
        root.Children.Add(buttons);
        root.Children.Add(list);
        Content = root;
        Opened += (_, _) => list.Focus();
    }
}
