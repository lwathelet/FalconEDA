using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FalconEDA.App.Services;
using FalconEDA.Commands;

namespace FalconEDA.App.Views;

/// <summary>
/// File, Print: printer, paper, orientation, scale, which sheets, borders, black or colour, caption, with a
/// preview of the page. Prints to a Windows printer or saves a PDF. The settings are kept for next time.
/// </summary>
public sealed class PrintDialog : Window
{
    private readonly Editor _editor;
    private readonly PrintOptions _options;
    private readonly ComboBox _printer = new() { MinWidth = 300 };
    private readonly NumericUpDown _copies = new() { Minimum = 1, Maximum = 999, Value = 1, Increment = 1, FormatString = "0", Width = 120 };
    private readonly ComboBox _paper = new() { ItemsSource = Paper.All, MinWidth = 300 };
    private readonly ComboBox _orientation = new() { ItemsSource = new[] { "Landscape", "Portrait" }, MinWidth = 300 };
    private readonly TextBox _scale = new() { Width = 80 };
    private readonly CheckBox _black = new() { Content = "Black" };
    private readonly CheckBox _caption = new() { Content = "Caption" };
    private readonly RadioButton _all = new() { Content = "All", GroupName = "sheets" };
    private readonly RadioButton _range = new() { Content = "From", GroupName = "sheets" };
    private readonly RadioButton _this = new() { GroupName = "sheets", IsChecked = true };
    private readonly NumericUpDown _from = new() { Minimum = 1, Value = 1, Increment = 1, FormatString = "0", Width = 110 };
    private readonly NumericUpDown _to = new() { Minimum = 1, Value = 1, Increment = 1, FormatString = "0", Width = 110 };
    private readonly TextBox _left = new() { Width = 70 }, _right = new() { Width = 70 }, _top = new() { Width = 70 }, _bottom = new() { Width = 70 };
    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private readonly Border _previewHost = new() { Background = new SolidColorBrush(Color.FromRgb(0xE9, 0xEC, 0xEF)) };
    private readonly ComboBox _previewSheet = new();
    private readonly TextBlock _scaling = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBlock _message = new() { Foreground = Brushes.DarkRed, TextWrapping = TextWrapping.Wrap };

    public PrintDialog(Editor editor, PrintOptions options)
    {
        _editor = editor;
        _options = options;
        Title = "Print";
        Width = 1120;
        Height = 720;
        MinWidth = 900;
        MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var sheets = editor.Schematic.Sheets.Count;
        _from.Maximum = _to.Maximum = sheets;
        _to.Value = sheets;
        _this.Content = $"This ({editor.SheetIndex + 1}/{sheets})";
        _previewSheet.ItemsSource = Enumerable.Range(1, sheets).Select(n => $"{n}/{sheets}").ToList();
        _previewSheet.SelectedIndex = editor.SheetIndex;

        var (printers, defaultPrinter) = Printing.Printers();
        _printer.ItemsSource = printers;
        _printer.SelectedItem = printers.Contains(options.Printer) ? options.Printer : defaultPrinter;
        _printer.IsEnabled = printers.Count > 0;
        _paper.SelectedItem = options.PaperSize;
        _orientation.SelectedIndex = options.Landscape ? 0 : 1;
        _scale.Text = Number(options.Scale);
        _black.IsChecked = options.Black;
        _caption.IsChecked = options.Caption;
        _left.Text = Number(options.Left);
        _right.Text = Number(options.Right);
        _top.Text = Number(options.Top);
        _bottom.Text = Number(options.Bottom);

        // Any change shows a new preview.
        foreach (var box in new[] { _paper, _orientation, _previewSheet })
            box.SelectionChanged += (_, _) => Refresh();
        foreach (var text in new[] { _scale, _left, _right, _top, _bottom })
            text.TextChanged += (_, _) => Refresh();
        foreach (var check in new[] { _black, _caption })
            check.IsCheckedChanged += (_, _) => Refresh();
        // The preview fills its pane, drawn at the screen's resolution so it stays sharp.
        _previewHost.SizeChanged += (_, _) => Refresh();

        var print = new Button { Content = "Print", MinWidth = 100, IsDefault = true, IsEnabled = printers.Count > 0 };
        print.Click += (_, _) => DoPrint();
        var pdf = new Button { Content = "Save PDF...", MinWidth = 100 };
        pdf.Click += async (_, _) => await SavePdfAsync();
        var cancel = new Button { Content = "Close", MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close();

        Content = Layout(print, pdf, cancel);
        Loaded += (_, _) => Refresh();
    }

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static double Read(TextBox box, double fallback) =>
        double.TryParse((box.Text ?? "").Replace(',', '.').Replace("mm", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : fallback;

    // The dialog's choices into the options (which the settings keep).
    private void Collect()
    {
        _options.Printer = _printer.SelectedItem as string ?? "";
        _options.Paper = (_paper.SelectedItem as Paper ?? Paper.All[0]).Name;
        _options.Landscape = _orientation.SelectedIndex != 1;
        _options.Scale = Read(_scale, 1) is > 0 and var s ? s : 1;
        _options.Black = _black.IsChecked == true;
        _options.Caption = _caption.IsChecked == true;
        _options.Left = Read(_left, 5);
        _options.Right = Read(_right, 5);
        _options.Top = Read(_top, 5);
        _options.Bottom = Read(_bottom, 5);
    }

    private IReadOnlyList<int> Sheets()
    {
        var count = _editor.Schematic.Sheets.Count;
        if (_all.IsChecked == true)
            return Enumerable.Range(0, count).ToList();
        if (_range.IsChecked == true)
        {
            var from = (int)(_from.Value ?? 1) - 1;
            var to = (int)(_to.Value ?? count) - 1;
            return Enumerable.Range(Math.Min(from, to), Math.Abs(to - from) + 1).Where(i => i >= 0 && i < count).ToList();
        }
        return [_editor.SheetIndex];
    }

    private void Refresh()
    {
        Collect();
        var sheet = Math.Max(0, _previewSheet.SelectedIndex);
        _scaling.Text = $"Actual scaling {Printing.ActualScale(_editor, sheet, _options):0.00} for sheet";

        // The page as large as the pane allows, with a margin around it.
        var (width, height) = _options.PageMm;
        var room = _previewHost.Bounds.Size;
        var fit = Math.Min((room.Width - 32) / width, (room.Height - 32) / height);
        if (fit <= 0)
            return;
        _image.Width = width * fit;
        _image.Height = height * fit;
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var dpi = width * fit * scaling / (width / 25.4);
        _image.Source = Printing.RenderPage(_editor, sheet, _options, dpi, Printing.Caption(_editor, sheet));
    }

    private void DoPrint()
    {
        Collect();
        _message.Text = "";
        if (!OperatingSystem.IsWindowsVersionAtLeast(6, 1) || _printer.SelectedItem is not string printer)
        {
            _message.Text = "Printing needs a Windows printer; use Save PDF.";
            return;
        }
        try
        {
            Printing.Print(printer, (int)(_copies.Value ?? 1), _editor, Sheets(), _options);
            Close(true);
        }
        catch (Exception ex)
        {
            _message.Text = "Printing failed: " + ex.Message;
        }
    }

    private async System.Threading.Tasks.Task SavePdfAsync()
    {
        Collect();
        var name = _editor.FilePath is { } path ? System.IO.Path.GetFileNameWithoutExtension(path) : "untitled";
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save as PDF",
            SuggestedFileName = $"{name}.pdf",
            DefaultExtension = "pdf",
            FileTypeChoices = [new FilePickerFileType("PDF") { Patterns = ["*.pdf"] }],
        });
        if (file?.TryGetLocalPath() is not { } target)
            return;
        try
        {
            Printing.SavePdf(target, _editor, Sheets(), _options);
            _message.Foreground = Brushes.DarkGreen;
            _message.Text = $"Saved {target}";
        }
        catch (Exception ex)
        {
            _message.Foreground = Brushes.DarkRed;
            _message.Text = "Saving the PDF failed: " + ex.Message;
        }
    }

    private Control Layout(Button print, Button pdf, Button cancel)
    {
        static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        static Border Group(string title, Control content)
        {
            var panel = new StackPanel { Spacing = 6 };
            panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold });
            panel.Children.Add(content);
            return new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Padding = new Thickness(10, 8), Child = panel };
        }

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"), RowSpacing = 6 };
        void Row(int row, string label, Control control)
        {
            var l = Label(label);
            Grid.SetRow(l, row);
            Grid.SetRow(control, row);
            Grid.SetColumn(control, 1);
            control.HorizontalAlignment = control is NumericUpDown ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
            top.Children.Add(l);
            top.Children.Add(control);
        }
        _printer.MinWidth = _paper.MinWidth = _orientation.MinWidth = 0;
        Row(0, "Printer:", _printer);
        Row(1, "Copies:", _copies);
        Row(2, "Paper:", _paper);
        Row(3, "Orientation:", _orientation);

        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24 };
        options.Children.Add(_black);
        options.Children.Add(_caption);

        var scale = new StackPanel { Orientation = Orientation.Horizontal };
        scale.Children.Add(Label("Scale factor:"));
        scale.Children.Add(_scale);
        scale.Children.Add(new TextBlock
        {
            Text = "1 is real size; a larger drawing is\nreduced to fit the page.",
            Opacity = 0.6,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        });

        var sheets = new StackPanel { Spacing = 4 };
        sheets.Children.Add(_all);
        var range = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        range.Children.Add(_range);
        range.Children.Add(_from);
        range.Children.Add(Label("to"));
        range.Children.Add(_to);
        sheets.Children.Add(range);
        sheets.Children.Add(_this);

        var border = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto"), RowSpacing = 6 };
        void Cell(int row, int column, Control control)
        {
            Grid.SetRow(control, row);
            Grid.SetColumn(control, column);
            border.Children.Add(control);
        }
        Cell(0, 0, Label("Left"));
        Cell(0, 1, _left);
        Cell(0, 2, new TextBlock { Text = "Right", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 0, 8, 0) });
        Cell(0, 3, _right);
        Cell(1, 0, Label("Top"));
        Cell(1, 1, _top);
        Cell(1, 2, new TextBlock { Text = "Bottom", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 0, 8, 0) });
        Cell(1, 3, _bottom);

        var left = new StackPanel { Spacing = 10 };
        left.Children.Add(top);
        left.Children.Add(Group("Options", options));
        left.Children.Add(Group("Scale", scale));
        left.Children.Add(Group("Schematic sheets", sheets));
        left.Children.Add(Group("Border (mm)", border));
        left.Children.Add(_message);

        _previewHost.Child = new Border
        {
            Background = Brushes.White,
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("2 2 6 0 #60000000"),
            Child = _image,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var scaling = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        scaling.Children.Add(_scaling);
        scaling.Children.Add(_previewSheet);
        var right = new DockPanel();
        DockPanel.SetDock(scaling, Dock.Bottom);
        right.Children.Add(scaling);
        right.Children.Add(_previewHost);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(print);
        buttons.Children.Add(pdf);
        buttons.Children.Add(cancel);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("440,*"), ColumnSpacing = 16 };
        var leftScroll = new ScrollViewer { Content = left, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Grid.SetColumn(right, 1);
        body.Children.Add(leftScroll);
        body.Children.Add(right);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(body);
        return root;
    }
}
