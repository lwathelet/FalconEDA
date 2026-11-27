using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FalconEDA.App.Controls;
using FalconEDA.Core;

namespace FalconEDA.App.Views;

/// <summary>CLASS: the net classes (0 to 7) with name, width and drill in mm. Returns them, or null when cancelled.</summary>
public sealed class ClassesDialog : Window
{
    private readonly StackPanel _rows = new() { Spacing = 4 };
    private readonly List<(int Number, TextBox Name, TextBox Width, TextBox Drill, Grid Row)> _entries = new();

    public ClassesDialog(IReadOnlyList<NetClass> classes)
    {
        Title = "Net classes";
        Width = 560;
        Height = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var header = Row(new TextBlock { Text = "No.", FontWeight = FontWeight.SemiBold }, new TextBlock { Text = "Name", FontWeight = FontWeight.SemiBold },
            new TextBlock { Text = "Width mm", FontWeight = FontWeight.SemiBold }, new TextBlock { Text = "Drill mm", FontWeight = FontWeight.SemiBold }, null);
        foreach (var c in classes.OrderBy(c => c.Number))
            Add(c);

        var add = new Button { Content = "New class" };
        add.Click += (_, _) =>
        {
            var free = Enumerable.Range(0, 8).FirstOrDefault(n => _entries.All(e => e.Number != n), -1);
            if (free >= 0)
                Add(new NetClass(free, $"class{free}"));
        };
        var ok = new Button { Content = "OK", MinWidth = 90 };
        ok.Click += (_, _) => Close(_entries.Select(e => new NetClass(e.Number, (e.Name.Text ?? "").Trim(), Mm(e.Width), Mm(e.Drill))).OrderBy(c => c.Number).ToList());
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var bottom = new DockPanel();
        DockPanel.SetDock(add, Dock.Left);
        bottom.Children.Add(add);
        bottom.Children.Add(buttons);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(bottom);
        root.Children.Add(new ScrollViewer { Content = _rows, Margin = new Thickness(0, 4, 0, 0) });
        Content = root;
    }

    private static double Mm(TextBox box) =>
        double.TryParse((box.Text ?? "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : 0;

    private static Grid Row(Control a, Control b, Control c, Control d, Control? e)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("40,*,90,90,Auto"), ColumnSpacing = 6 };
        foreach (var (control, column) in new[] { (a, 0), (b, 1), (c, 2), (d, 3), (e, 4) })
        {
            if (control is null)
                continue;
            Grid.SetColumn(control, column);
            row.Children.Add(control);
        }
        return row;
    }

    private void Add(NetClass c)
    {
        var name = new TextBox { Text = c.Name };
        var width = new TextBox { Text = c.Width.ToString("0.####", CultureInfo.InvariantCulture) };
        var drill = new TextBox { Text = c.Drill.ToString("0.####", CultureInfo.InvariantCulture) };
        var delete = new Button { Content = "✕", Padding = new Thickness(8, 2), IsEnabled = c.Number != 0 };
        var row = Row(new TextBlock { Text = c.Number.ToString(CultureInfo.InvariantCulture), VerticalAlignment = VerticalAlignment.Center }, name, width, drill, delete);
        var entry = (c.Number, name, width, drill, row);
        delete.Click += (_, _) =>
        {
            _entries.Remove(entry);
            _rows.Children.Remove(row);
        };
        _entries.Add(entry);
        _rows.Children.Add(row);
    }
}

/// <summary>A layer as the layer setup edits it.</summary>
public sealed record LayerSetup(int Number, string Name, int Color, int Fill);

/// <summary>
/// LAYER: names and colours of the layers, and new user layers (100 and up). Returns the layers, or null when
/// cancelled. A user layer with something on it cannot be deleted.
/// </summary>
public sealed class LayerSetupDialog : Window
{
    private readonly StackPanel _rows = new() { Spacing = 2 };
    private readonly List<(int Number, TextBox Name, ComboBox Color, int Fill, Grid Row)> _entries = new();
    private readonly Func<int, bool> _used;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

    public LayerSetupDialog(IEnumerable<Layer> layers, Func<int, bool> used)
    {
        _used = used;
        Title = "Layers";
        Width = 560;
        Height = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        foreach (var layer in layers.OrderBy(l => l.Number))
            Add(layer.Number, layer.Name, layer.Color, layer.Fill);

        var number = new NumericUpDown { Minimum = 100, Maximum = 255, Increment = 1, FormatString = "0", Width = 90, ShowButtonSpinner = false };
        // The first free number from 100.
        number.Value = Enumerable.Range(100, 156).FirstOrDefault(n => _entries.All(e => e.Number != n), 255);
        var add = new Button { Content = "New layer" };
        add.Click += (_, _) =>
        {
            var n = (int)(number.Value ?? 100);
            if (_entries.Any(e => e.Number == n))
            {
                _status.Text = $"Layer {n} is already there.";
                return;
            }
            Add(n, $"Layer{n}", 7, 1);
            number.Value = Enumerable.Range(100, 156).FirstOrDefault(m => _entries.All(e => e.Number != m), 255);
        };
        var ok = new Button { Content = "OK", MinWidth = 90 };
        ok.Click += (_, _) => Close(_entries.Select(e => new LayerSetup(e.Number, (e.Name.Text ?? "").Trim(), e.Color.SelectedIndex, e.Fill)).ToList());
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        left.Children.Add(new TextBlock { Text = "Number", VerticalAlignment = VerticalAlignment.Center });
        left.Children.Add(number);
        left.Children.Add(add);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(left, Dock.Left);
        bottom.Children.Add(left);
        bottom.Children.Add(buttons);
        var footer = new StackPanel();
        footer.Children.Add(_status);
        footer.Children.Add(bottom);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = _rows });
        Content = root;
    }

    private void Add(int number, string name, int color, int fill)
    {
        var nameBox = new TextBox { Text = name };
        var colors = new ComboBox
        {
            ItemsSource = Enumerable.Range(0, EditorCanvas.Palette.Length).ToList(),
            SelectedIndex = Math.Clamp(color, 0, EditorCanvas.Palette.Length - 1),
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<int>((i, _) =>
            {
                var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                panel.Children.Add(new Border { Width = 26, Height = 14, Background = EditorCanvas.Palette[i], BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) });
                panel.Children.Add(new TextBlock { Text = i.ToString(CultureInfo.InvariantCulture) });
                return panel;
            }),
            Width = 100,
        };
        // Colours beyond the 16 of the palette (Eagle 9's own colours) are kept as they are.
        if (color >= EditorCanvas.Palette.Length)
            colors.IsEnabled = false;
        var delete = new Button { Content = "✕", Padding = new Thickness(8, 2), IsEnabled = number >= 100 };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("50,*,110,Auto"), ColumnSpacing = 6 };
        var label = new TextBlock { Text = number.ToString(CultureInfo.InvariantCulture), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(nameBox, 1);
        Grid.SetColumn(colors, 2);
        Grid.SetColumn(delete, 3);
        row.Children.Add(label);
        row.Children.Add(nameBox);
        row.Children.Add(colors);
        row.Children.Add(delete);
        var entry = (number, nameBox, colors, fill, row);
        delete.Click += (_, _) =>
        {
            if (_used(number))
            {
                _status.Text = $"Something is drawn on layer {number}; it cannot be deleted.";
                return;
            }
            _entries.Remove(entry);
            _rows.Children.Remove(row);
        };
        _entries.Add(entry);
        _rows.Children.Add(row);
    }
}

/// <summary>PATTERN: linear (copies, spacing in mm) or circular (copies, angle step). Returns the options, or null.</summary>
public sealed class PatternDialog : Window
{
    public PatternDialog()
    {
        Title = "Pattern";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var linear = new RadioButton { Content = "Linear: in a line", GroupName = "mode", IsChecked = true };
        var circular = new RadioButton { Content = "Circular: round a centre", GroupName = "mode" };
        NumericUpDown Number(decimal value, decimal min, decimal max, decimal step) =>
            new() { Value = value, Minimum = min, Maximum = max, Increment = step, FormatString = "0.###", Width = 120 };
        var count = Number(4, 1, 500, 1);
        count.FormatString = "0";
        var dx = Number(2.54m, -1000, 1000, 1.27m);
        var dy = Number(0, -1000, 1000, 1.27m);
        var angle = Number(45, -360, 360, 15);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"), RowSpacing = 6 };
        void Row(int r, string text, Control control)
        {
            var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(label, r);
            Grid.SetRow(control, r);
            Grid.SetColumn(control, 1);
            grid.Children.Add(label);
            grid.Children.Add(control);
        }
        Row(0, "Copies", count);
        Row(1, "Spacing x (mm)", dx);
        Row(2, "Spacing y (mm)", dy);
        Row(3, "Angle step (°)", angle);
        void Mode()
        {
            dx.IsEnabled = dy.IsEnabled = linear.IsChecked == true;
            angle.IsEnabled = circular.IsChecked == true;
        }
        linear.IsCheckedChanged += (_, _) => Mode();
        Mode();

        var ok = new Button { Content = "OK", MinWidth = 90, IsDefault = true };
        ok.Click += (_, _) => Close(new FalconEDA.Commands.PatternOptions((int)(count.Value ?? 1), circular.IsChecked == true,
            (double)(dx.Value ?? 0), (double)(dy.Value ?? 0), (double)(angle.Value ?? 0)));
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var root = new StackPanel { Margin = new Thickness(14), Spacing = 6 };
        root.Children.Add(linear);
        root.Children.Add(circular);
        root.Children.Add(grid);
        root.Children.Add(new TextBlock { Text = "Then click the object (or use the group), for circular the centre, then where the first copy goes.", TextWrapping = TextWrapping.Wrap, Opacity = 0.7, FontSize = 12 });
        root.Children.Add(buttons);
        Content = root;
    }
}
