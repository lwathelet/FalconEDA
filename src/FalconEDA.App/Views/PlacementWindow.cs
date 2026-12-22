using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FalconEDA.Core;

namespace FalconEDA.App.Views;

/// <summary>
/// Pick-and-place: where each fitted part goes, for the assembly machine. Saved as CSV, as top and bottom mount files
/// (.mnt/.mnb), or copied to paste into a spreadsheet. Parts not fitted in the current assembly variant are left out.
/// </summary>
public sealed class PlacementWindow : Window
{
    private static readonly double[] Widths = [90, 120, 160, 90, 90, 70, 70, 0];

    private readonly Board _board;
    private readonly Grid _table = new();
    private readonly TextBlock _summary = new() { Margin = new Thickness(0, 0, 0, 6) };
    private readonly CheckBox _padCentre = new() { Content = "Centre of the pads (otherwise the part's origin)", IsChecked = true };
    private readonly CheckBox _corner = new() { Content = "From the board's lower-left corner", IsChecked = false };
    private readonly CheckBox _throughHole = new() { Content = "Through-hole parts too", IsChecked = true };
    private IReadOnlyList<PlacementRow> _rows = [];

    public PlacementWindow(Board board, string name)
    {
        _board = board;
        Title = $"Pick and place - {name}";
        Width = 960;
        Height = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _table.ColumnDefinitions = new ColumnDefinitions(string.Join(",", Widths.Select(w => w == 0 ? "*" : w.ToString())));
        foreach (var box in new[] { _padCentre, _corner, _throughHole })
            box.IsCheckedChanged += (_, _) => Fill();

        var save = new Button { Content = "Save CSV...", MinWidth = 100 };
        save.Click += async (_, _) =>
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save pick-and-place data",
                SuggestedFileName = $"{name}-pnp.csv",
                DefaultExtension = "csv",
                FileTypeChoices = [new FilePickerFileType("CSV (semicolon separated)") { Patterns = ["*.csv"] }],
            });
            if (file?.TryGetLocalPath() is { } path)
                Write(() => System.IO.File.WriteAllText(path, PickAndPlace.ToCsv(_rows), new System.Text.UTF8Encoding(true)), path);
        };
        var mount = new Button { Content = "Save .mnt/.mnb...", MinWidth = 100 };
        ToolTip.SetTip(mount, "Two plain text files, top (.mnt) and bottom (.mnb): name, x, y, angle, value, package");
        mount.Click += async (_, _) =>
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save mount files (the bottom one is saved next to it as .mnb)",
                SuggestedFileName = $"{name}.mnt",
                DefaultExtension = "mnt",
                FileTypeChoices = [new FilePickerFileType("Mount file, top side") { Patterns = ["*.mnt"] }],
            });
            if (file?.TryGetLocalPath() is not { } path)
                return;
            var bottom = System.IO.Path.ChangeExtension(path, ".mnb");
            Write(() =>
            {
                System.IO.File.WriteAllText(path, PickAndPlace.ToMount(_rows, bottom: false));
                System.IO.File.WriteAllText(bottom, PickAndPlace.ToMount(_rows, bottom: true));
            }, $"{path} and {System.IO.Path.GetFileName(bottom)}");
        };
        var copy = new Button { Content = "Copy", MinWidth = 90 };
        ToolTip.SetTip(copy, "Copies the table to paste into a spreadsheet");
        copy.Click += async (_, _) =>
        {
            if (Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(string.Join("\r\n",
                    new[] { PickAndPlace.Columns }.Concat(_rows.Select(PickAndPlace.Fields)).Select(f => string.Join('\t', f))) + "\r\n");
                _summary.Text = "Copied; paste it into a spreadsheet.";
            }
        };
        var close = new Button { Content = "Close", MinWidth = 90, IsCancel = true };
        close.Click += (_, _) => Close();

        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(0, 0, 0, 6) };
        options.Children.Add(_padCentre);
        options.Children.Add(_corner);
        options.Children.Add(_throughHole);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(mount);
        buttons.Children.Add(save);
        buttons.Children.Add(copy);
        buttons.Children.Add(close);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(options, Dock.Top);
        DockPanel.SetDock(_summary, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(options);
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

    private void Write(System.Action write, string where)
    {
        try
        {
            write();
            _summary.Text = $"Saved to {where}";
        }
        catch (System.Exception ex) when (ex is System.IO.IOException or System.UnauthorizedAccessException)
        {
            _summary.Text = $"Could not save: {ex.Message}";
        }
    }

    private void Fill()
    {
        _rows = PickAndPlace.Build(_board, _padCentre.IsChecked == true, _corner.IsChecked == true, _throughHole.IsChecked == true);
        var unfitted = _board.Elements.Values.Count(e => !e.Populate);
        _summary.Text = $"{_rows.Count(r => !r.Bottom)} part(s) on top, {_rows.Count(r => r.Bottom)} on the bottom"
            + (_board.CurrentVariant.Length > 0 ? $"; assembly variant {_board.CurrentVariant}" : "")
            + (unfitted > 0 ? $", {unfitted} not fitted and left out" : "") + ".";

        _table.Children.Clear();
        _table.RowDefinitions.Clear();
        AddRow(PickAndPlace.Columns, header: true, shaded: false);
        for (var i = 0; i < _rows.Count; i++)
            AddRow(PickAndPlace.Fields(_rows[i]), header: false, shaded: i % 2 == 1);
    }

    private void AddRow(IReadOnlyList<string> fields, bool header, bool shaded)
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
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = header ? FontWeight.SemiBold : FontWeight.Normal,
                TextAlignment = c is 3 or 4 or 5 && !header ? TextAlignment.Right : TextAlignment.Left,
            };
            if (!header && fields[c].Length > 0)
                ToolTip.SetTip(cell, fields[c]);
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, c);
            _table.Children.Add(cell);
        }
    }
}
