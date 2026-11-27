using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using FalconEDA.App.Services;
using FalconEDA.Core;

namespace FalconEDA.App.Views;

/// <summary>
/// Pinout from a picture: open the pinout drawing of a datasheet, then either read it with Windows' text
/// recognition (offline), or copy the prompt for an AI, give it the picture, and paste its answer back. Either way
/// the pins land in the table to check and correct before they are used. Returns the pins, or null when cancelled.
/// </summary>
public sealed class PinoutWindow : Window
{
    private static readonly string[] Directions = ["io", "in", "out", "pwr", "pas", "oc", "hiz", "sup", "nc"];
    private static readonly string[] Sides = ["left", "right", "top", "bottom"];

    private readonly Image _picture = new() { Stretch = Stretch.Uniform };
    private readonly StackPanel _rows = new() { Spacing = 2 };
    private readonly List<(TextBox Number, TextBox Name, ComboBox Side, ComboBox Direction, Grid Row)> _pins = new();
    private readonly TextBox _answer = new() { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Height = 110, FontFamily = new FontFamily("Consolas, Menlo, monospace"), PlaceholderText = "Paste the AI's answer here: 1;RA2;left;io ..." };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button _read = new() { Content = "Read picture (OCR)" };
    private byte[]? _bytes;

    public PinoutWindow(string action)
    {
        Title = "Pinout from a picture";
        Width = 1150;
        Height = 760;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var open = new Button { Content = "Open picture..." };
        open.Click += async (_, _) => await OpenAsync();
        var paste = new Button { Content = "Paste picture" };
        ToolTip.SetTip(paste, "The picture on the clipboard: a screenshot (Win+Shift+S), or an image copied from a datasheet (Ctrl+V)");
        paste.Click += async (_, _) => await PasteAsync();
        KeyDown += async (_, e) =>
        {
            if (e.KeyModifiers == Avalonia.Input.KeyModifiers.Control && e.Key == Avalonia.Input.Key.V && e.Source is not TextBox)
            {
                e.Handled = true;
                await PasteAsync();
            }
        };
        _read.IsEnabled = false;
        ToolTip.SetTip(_read, PictureOcr.IsAvailable
            ? "Reads the picture with Windows' text recognition, on this PC. Check the result: small or crowded drawings are read less well."
            : "Text recognition needs Windows 10 or later; use the AI prompt instead.");
        _read.Click += async (_, _) => await ReadAsync();
        var prompt = new Button { Content = "Copy AI prompt" };
        ToolTip.SetTip(prompt, "Copies a prompt for any AI (Claude, ChatGPT...): paste it there with the picture, then paste the answer below");
        prompt.Click += async (_, _) =>
        {
            if (Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(Pinout.AiPrompt);
                _status.Text = "Prompt copied. Paste it into an AI together with the picture, then paste the answer below and press Use answer.";
            }
        };
        var use = new Button { Content = "Use answer" };
        use.Click += (_, _) =>
        {
            var pins = Pinout.ParseAnswer(_answer.Text ?? "");
            if (pins.Count == 0)
            {
                _status.Text = "No pins found in the answer: lines should read number;name;side;direction.";
                return;
            }
            Fill(pins);
            _status.Text = $"{pins.Count} pin(s) from the answer. Check them, then {action}.";
        };

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        toolbar.Children.Add(open);
        toolbar.Children.Add(paste);
        toolbar.Children.Add(_read);
        toolbar.Children.Add(new Border { Width = 1, Background = Brushes.LightGray, Margin = new Thickness(4, 2) });
        toolbar.Children.Add(prompt);

        var add = new Button { Content = "Add pin" };
        add.Click += (_, _) => AddRow(new PinoutPin((_pins.Count + 1).ToString(), "", PinSide.Left, "io"));
        var clear = new Button { Content = "Clear" };
        clear.Click += (_, _) => Fill([]);
        var tableButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 4) };
        tableButtons.Children.Add(add);
        tableButtons.Children.Add(clear);

        var header = Row(new TextBlock { Text = "No.", FontWeight = FontWeight.SemiBold }, new TextBlock { Text = "Name (! starts a bar: !MCLR)", FontWeight = FontWeight.SemiBold },
            new TextBlock { Text = "Side", FontWeight = FontWeight.SemiBold }, new TextBlock { Text = "Direction", FontWeight = FontWeight.SemiBold }, null);

        var answerPanel = new StackPanel { Spacing = 4, Margin = new Thickness(0, 8, 0, 0) };
        answerPanel.Children.Add(new TextBlock { Text = "AI answer", FontWeight = FontWeight.SemiBold });
        answerPanel.Children.Add(_answer);
        answerPanel.Children.Add(use);

        var right = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(answerPanel, Dock.Bottom);
        DockPanel.SetDock(tableButtons, Dock.Bottom);
        right.Children.Add(header);
        right.Children.Add(answerPanel);
        right.Children.Add(tableButtons);
        right.Children.Add(new ScrollViewer { Content = _rows });

        var pictureFrame = new Border
        {
            BorderBrush = Brushes.LightGray,
            BorderThickness = new Thickness(1),
            Background = Brushes.White,
            Child = new Panel { Children = { new TextBlock { Text = "Open or paste (Ctrl+V) the pinout drawing of the datasheet", Opacity = 0.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, _picture } },
        };

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,520"), ColumnSpacing = 12 };
        Grid.SetColumn(right, 1);
        body.Children.Add(pictureFrame);
        body.Children.Add(right);

        var ok = new Button { Content = action, MinWidth = 110 };
        ok.Click += (_, _) =>
        {
            var pins = Collect();
            if (pins.Count == 0)
            {
                _status.Text = "The table is empty.";
                return;
            }
            Close(pins);
        };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var bottom = new StackPanel();
        bottom.Children.Add(_status);
        bottom.Children.Add(buttons);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(toolbar);
        root.Children.Add(bottom);
        root.Children.Add(body);
        Content = root;
        _status.Text = "Open or paste the picture, then Read picture, or Copy AI prompt and paste the answer.";
    }

    private static Grid Row(Control number, Control name, Control side, Control direction, Control? delete)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("55,*,90,80,Auto"), ColumnSpacing = 4 };
        foreach (var (control, column) in new[] { (number, 0), (name, 1), (side, 2), (direction, 3), (delete, 4) })
        {
            if (control is null)
                continue;
            Grid.SetColumn(control, column);
            row.Children.Add(control);
        }
        return row;
    }

    /// <summary>Shows a picture already at hand (from a file the caller opened).</summary>
    public void ShowPicture(byte[] bytes)
    {
        _bytes = bytes;
        using var stream = new MemoryStream(bytes);
        _picture.Source = new Bitmap(stream);
        _read.IsEnabled = PictureOcr.IsAvailable;
    }

    private async Task OpenAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Pinout picture",
            FileTypeFilter = [new FilePickerFileType("Pictures") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.tif", "*.tiff"] }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path)
            return;
        try
        {
            ShowPicture(await File.ReadAllBytesAsync(path));
            _status.Text = $"{Path.GetFileName(path)} opened. Read picture (OCR), or Copy AI prompt.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _status.Text = "The picture could not be opened: " + ex.Message;
        }
    }

    private async Task PasteAsync()
    {
        try
        {
            if (await PictureOcr.PictureFromClipboardAsync() is { } bytes)
            {
                ShowPicture(bytes);
                _status.Text = "Picture pasted. Read picture (OCR), or Copy AI prompt.";
            }
            else
            {
                _status.Text = "The clipboard has no picture: copy one (Win+Shift+S takes a screenshot of the datasheet) and paste again.";
            }
        }
        catch (Exception ex)
        {
            _status.Text = "The picture could not be pasted: " + ex.Message;
        }
    }

    private async Task ReadAsync()
    {
        if (_bytes is null)
            return;
        _read.IsEnabled = false;
        _status.Text = "Reading the picture...";
        try
        {
            var bytes = _bytes;
            var lines = await Task.Run(() => PictureOcr.ReadAsync(bytes));
            var pins = Pinout.FromWords(lines);
            Fill(pins);
            _status.Text = pins.Count == 0
                ? "No pins recognised. A larger or sharper picture helps; or use the AI prompt."
                : $"{pins.Count} pin(s) recognised. Check every line against the picture (OCR mixes up I and 1, O and 0, and misses bars over names).";
        }
        catch (Exception ex)
        {
            _status.Text = "Reading failed: " + ex.Message;
        }
        finally
        {
            _read.IsEnabled = PictureOcr.IsAvailable;
        }
    }

    private void Fill(IReadOnlyList<PinoutPin> pins)
    {
        _rows.Children.Clear();
        _pins.Clear();
        foreach (var pin in pins)
            AddRow(pin);
    }

    private void AddRow(PinoutPin pin)
    {
        var number = new TextBox { Text = pin.Number };
        var name = new TextBox { Text = pin.Name };
        var side = new ComboBox { ItemsSource = Sides, SelectedItem = pin.Side.ToString().ToLowerInvariant(), HorizontalAlignment = HorizontalAlignment.Stretch };
        var direction = new ComboBox { ItemsSource = Directions, SelectedItem = pin.Direction, HorizontalAlignment = HorizontalAlignment.Stretch };
        var delete = new Button { Content = "✕", Padding = new Thickness(8, 2) };
        var row = Row(number, name, side, direction, delete);
        var entry = (number, name, side, direction, row);
        delete.Click += (_, _) =>
        {
            _pins.Remove(entry);
            _rows.Children.Remove(row);
        };
        // A new name guesses its direction (VSS is pwr).
        name.LostFocus += (_, _) =>
        {
            if (direction.SelectedItem as string == "io")
                direction.SelectedItem = Pinout.GuessDirection(name.Text ?? "");
        };
        _pins.Add(entry);
        _rows.Children.Add(row);
    }

    private List<PinoutPin> Collect() => _pins
        .Select(p => new PinoutPin((p.Number.Text ?? "").Trim(), (p.Name.Text ?? "").Trim().Replace(" ", ""),
            Enum.Parse<PinSide>(p.Side.SelectedItem as string ?? "left", ignoreCase: true), p.Direction.SelectedItem as string ?? "io"))
        .Where(p => p.Number.Length > 0 && p.Name.Length > 0)
        .ToList();
}
