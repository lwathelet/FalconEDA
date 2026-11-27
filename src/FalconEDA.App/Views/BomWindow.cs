using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FalconEDA.Core;

namespace FalconEDA.App.Views;

/// <summary>
/// BOM: the bill of materials as a table, identical parts on one line. It can be saved as CSV or copied to paste
/// into a spreadsheet; DNP parts can be left out.
/// </summary>
public sealed class BomWindow : Window
{
    private static readonly double[] Widths = [40, 110, 160, 90, 170, 80, 45, 0];

    private readonly Schematic _schematic;
    private readonly Grid _table = new();
    private readonly TextBlock _summary = new() { Margin = new Thickness(0, 0, 0, 6) };
    private readonly CheckBox _includeDnp = new() { Content = "Include DNP parts", IsChecked = true };
    private IReadOnlyList<BomRow> _rows = [];

    public BomWindow(Schematic schematic, string name)
    {
        _schematic = schematic;
        Title = $"BOM - {name}";
        Width = 1000;
        Height = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _table.ColumnDefinitions = new ColumnDefinitions(string.Join(",", Widths.Select(w => w == 0 ? "*" : w.ToString())));
        _includeDnp.IsCheckedChanged += (_, _) => Fill();

        var save = new Button { Content = "Save CSV...", MinWidth = 100 };
        save.Click += async (_, _) =>
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save bill of materials",
                SuggestedFileName = $"{name}-bom.csv",
                DefaultExtension = "csv",
                FileTypeChoices = [new FilePickerFileType("CSV (semicolon separated)") { Patterns = ["*.csv"] }],
            });
            if (file?.TryGetLocalPath() is { } path)
            {
                System.IO.File.WriteAllText(path, Bom.ToCsv(_rows), new System.Text.UTF8Encoding(true));
                _summary.Text = $"Saved to {path}";
            }
        };
        var excel = new Button { Content = "Save Excel...", MinWidth = 100 };
        ToolTip.SetTip(excel, "An Excel workbook (.xlsx) with a filter on every column");
        excel.Click += async (_, _) =>
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save bill of materials as Excel",
                SuggestedFileName = $"{name}-bom.xlsx",
                DefaultExtension = "xlsx",
                FileTypeChoices = [new FilePickerFileType("Excel workbook") { Patterns = ["*.xlsx"] }],
            });
            if (file?.TryGetLocalPath() is not { } path)
                return;
            try
            {
                using (var stream = System.IO.File.Create(path))
                    BomExcel.Write(_rows, stream, $"Bill of materials: {name}");
                _summary.Text = $"Saved to {path}";
            }
            catch (System.IO.IOException ex)
            {
                // Most often: the file is open in Excel.
                _summary.Text = $"Could not save {path}: {ex.Message}";
            }
        };
        var copy = new Button { Content = "Copy", MinWidth = 90 };
        ToolTip.SetTip(copy, "Copies the table to paste into a spreadsheet");
        copy.Click += async (_, _) =>
        {
            if (Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(Bom.ToTabs(_rows));
                _summary.Text = "Copied; paste it into a spreadsheet.";
            }
        };
        var close = new Button { Content = "Close", MinWidth = 90, IsCancel = true };
        close.Click += (_, _) => Close();

        var buttons = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(_includeDnp, Dock.Left);
        buttons.Children.Add(_includeDnp);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        right.Children.Add(excel);
        right.Children.Add(save);
        right.Children.Add(copy);
        right.Children.Add(close);
        buttons.Children.Add(right);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(_summary, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(_summary);
        root.Children.Add(buttons);
        root.Children.Add(new Border
        {
            BorderBrush = Brushes.LightGray,
            BorderThickness = new Thickness(1),
            Child = new ScrollViewer { Content = _table, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto },
        });
        Content = root;
        Fill();
    }

    private void Fill()
    {
        _rows = Bom.Build(_schematic, _includeDnp.IsChecked == true);
        _summary.Text = $"{_rows.Count} line(s), {_rows.Sum(r => r.Quantity)} part(s)"
            + (_rows.Any(r => r.Dnp) ? $", {_rows.Where(r => r.Dnp).Sum(r => r.Quantity)} not placed (DNP)" : "") + ".";

        _table.Children.Clear();
        _table.RowDefinitions.Clear();
        AddRow(Bom.Columns, header: true, dnp: false, shaded: false);
        for (var i = 0; i < _rows.Count; i++)
            AddRow(Bom.Fields(_rows[i]), header: false, _rows[i].Dnp, shaded: i % 2 == 1);
    }

    private void AddRow(IReadOnlyList<string> fields, bool header, bool dnp, bool shaded)
    {
        var row = _table.RowDefinitions.Count;
        _table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        if (shaded || header)
        {
            var band = new Border { Background = header ? new SolidColorBrush(Color.FromRgb(0xE9, 0xEC, 0xEF)) : new SolidColorBrush(Color.FromRgb(0xF6, 0xF7, 0xF9)) };
            Grid.SetRow(band, row);
            Grid.SetColumnSpan(band, Widths.Length);
            _table.Children.Add(band);
        }
        for (var c = 0; c < fields.Count; c++)
        {
            var cell = new SelectableTextBlock
            {
                Text = fields[c],
                Margin = new Thickness(6, 3),
                TextWrapping = c == fields.Count - 1 ? TextWrapping.Wrap : TextWrapping.NoWrap,
                TextTrimming = c == fields.Count - 1 ? TextTrimming.None : TextTrimming.CharacterEllipsis,
                FontWeight = header ? FontWeight.SemiBold : FontWeight.Normal,
                TextAlignment = c == 0 && !header ? TextAlignment.Right : TextAlignment.Left,
            };
            // DNP lines in grey; the others keep the theme's text colour.
            if (dnp)
                cell.Foreground = Brushes.Gray;
            if (!header && fields[c].Length > 0)
                ToolTip.SetTip(cell, fields[c]);
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, c);
            _table.Children.Add(cell);
        }
    }
}
