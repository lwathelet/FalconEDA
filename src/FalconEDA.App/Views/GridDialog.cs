using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FalconEDA.Core;

namespace FalconEDA.App.Views;

/// <summary>
/// The grid window (GRID typed alone): shown or not, lines or dots, the size and its unit, how many steps apart the
/// drawn lines are, and the alternative grid used while Alt is held. Returns the new settings, or null when cancelled.
/// </summary>
public sealed class GridDialog : Window
{
    private static readonly Unit[] Units = [Unit.Mic, Unit.Mm, Unit.Mil, Unit.Inch];

    private readonly RadioButton _on = new() { Content = "On", GroupName = "display" };
    private readonly RadioButton _off = new() { Content = "Off", GroupName = "display" };
    private readonly RadioButton _dots = new() { Content = "Dots", GroupName = "style" };
    private readonly RadioButton _lines = new() { Content = "Lines", GroupName = "style" };
    private readonly TextBox _size = new() { Width = 120 };
    private readonly ComboBox _unit = UnitBox();
    private readonly TextBox _multiple = new() { Width = 120 };
    private readonly TextBox _altSize = new() { Width = 120 };
    private readonly ComboBox _altUnit = UnitBox();
    private readonly TextBlock _error = new() { Foreground = Brushes.IndianRed, IsVisible = false, TextWrapping = TextWrapping.Wrap };
    private Unit _shownUnit, _shownAltUnit;

    /// <param name="defaults">What Default puts back: the usual grid of a schematic or of a board.</param>
    /// <param name="hint">A line of advice under the sizes, or null.</param>
    public GridDialog(GridSettings grid, GridSettings defaults, string? hint = null)
    {
        Title = "Grid";
        Width = 340;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        Show(grid);
        _unit.SelectionChanged += (_, _) => _shownUnit = Convert(_size, _shownUnit, _unit);
        _altUnit.SelectionChanged += (_, _) => _shownAltUnit = Convert(_altSize, _shownAltUnit, _altUnit);

        var finest = new Button { Content = "Finest" };
        finest.Click += (_, _) => _size.Text = Format(GridSettings.Finest(_shownUnit));
        var altFinest = new Button { Content = "Finest" };
        altFinest.Click += (_, _) => _altSize.Text = Format(GridSettings.Finest(_shownAltUnit));

        var choices = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*") };
        choices.Children.Add(Group("Display", _on, _off, 0));
        choices.Children.Add(Group("Style", _dots, _lines, 2));

        var fields = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto") };
        void Row(int row, string label, Control content)
        {
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            Grid.SetRow(text, row);
            Grid.SetRow(content, row);
            Grid.SetColumn(content, 1);
            fields.Children.Add(text);
            fields.Children.Add(content);
        }
        fields.RowSpacing = 6;
        Row(0, "Size:", Line(_size, _unit, finest));
        Row(1, "Multiple:", Line(_multiple));
        if (hint is not null)
            Row(2, "Hint:", new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.8 });
        Row(3, "Alt:", Line(_altSize, _altUnit, altFinest));

        var reset = new Button { Content = "Default", MinWidth = 80 };
        reset.Click += (_, _) => Show(defaults);
        var ok = new Button { Content = "OK", MinWidth = 80, IsDefault = true };
        ok.Click += (_, _) =>
        {
            if (Read(grid) is { } result)
                Close(result);
        };
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,8,Auto") };
        buttons.Children.Add(reset);
        Grid.SetColumn(ok, 2);
        Grid.SetColumn(cancel, 4);
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var root = new StackPanel { Margin = new Thickness(14), Spacing = 12 };
        root.Children.Add(choices);
        root.Children.Add(fields);
        root.Children.Add(_error);
        root.Children.Add(buttons);
        Content = root;

        Opened += (_, _) =>
        {
            _size.Focus();
            _size.SelectAll();
        };
    }

    private void Show(GridSettings grid)
    {
        _on.IsChecked = grid.Visible;
        _off.IsChecked = !grid.Visible;
        _dots.IsChecked = grid.Style == GridStyle.Dots;
        _lines.IsChecked = grid.Style == GridStyle.Lines;
        _shownUnit = grid.Unit;
        _shownAltUnit = grid.AltUnit;
        _unit.SelectedIndex = Array.IndexOf(Units, grid.Unit);
        _altUnit.SelectedIndex = Array.IndexOf(Units, grid.AltUnit);
        _size.Text = Format(grid.Size);
        _multiple.Text = grid.Multiple.ToString(CultureInfo.InvariantCulture);
        _altSize.Text = Format(grid.AltSize);
        _error.IsVisible = false;
    }

    // The settings shown, on a copy of the grid; null (and why, shown) when a number is not right.
    private GridSettings? Read(GridSettings grid)
    {
        string? problem = null;
        if (!TryNumber(_size.Text, out var size))
            problem = "The size must be a number above 0.";
        else if (!int.TryParse(_multiple.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var multiple) || multiple < 1)
            problem = "Multiple must be a whole number, 1 or more.";
        else if (!TryNumber(_altSize.Text, out var altSize))
            problem = "The Alt size must be a number above 0.";
        else
        {
            var result = grid.Clone();
            result.UseAlt = false;
            result.Visible = _on.IsChecked == true;
            result.Style = _dots.IsChecked == true ? GridStyle.Dots : GridStyle.Lines;
            result.Size = size;
            result.Unit = _shownUnit;
            result.Multiple = multiple;
            result.AltSize = altSize;
            result.AltUnit = _shownAltUnit;
            return result;
        }
        _error.Text = problem;
        _error.IsVisible = true;
        return null;
    }

    // A new unit picked: the number changes so the grid stays the same size.
    private static Unit Convert(TextBox box, Unit from, ComboBox picker)
    {
        if (picker.SelectedIndex < 0)
            return from;
        var to = Units[picker.SelectedIndex];
        if (to != from && TryNumber(box.Text, out var value))
            box.Text = Format(value * from.ToMm() / to.ToMm());
        return to;
    }

    private static bool TryNumber(string? text, out double value) =>
        double.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value > 0;

    private static string Format(double value) => Math.Round(value, 6).ToString("0.######", CultureInfo.InvariantCulture);

    private static ComboBox UnitBox()
    {
        var box = new ComboBox { Width = 72 };
        foreach (var unit in Units)
            box.Items.Add(unit.Name());
        return box;
    }

    private static Control Line(params Control[] controls)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var control in controls)
            line.Children.Add(control);
        return line;
    }

    private static Control Group(string title, RadioButton first, RadioButton second, int column)
    {
        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        options.Children.Add(first);
        options.Children.Add(second);
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(new TextBlock { Text = title });
        panel.Children.Add(new Border
        {
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(10, 4),
            Child = options,
        });
        Grid.SetColumn(panel, column);
        return panel;
    }
}
