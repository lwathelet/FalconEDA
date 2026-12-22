using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using FalconEDA.Ulp;

namespace FalconEDA.App.Views;

/// <summary>
/// Shows a dialog a ULP built with dlgDialog(): its layouts, groups, tabs and fields as Avalonia controls. A field
/// changed goes into its variable at once; after a statement has run (a button, a list) the fields show the
/// variables again; dlgAccept/dlgReject close it.
/// </summary>
public sealed class UlpDialogWindow : Window
{
    private readonly DlgDialog _dialog;
    private readonly List<Action> _refresh = new();
    private bool _refreshing;
    private bool _closingByDialog;

    private UlpDialogWindow(DlgDialog dialog)
    {
        _dialog = dialog;
        Title = dialog.Title;
        SizeToContent = SizeToContent.WidthAndHeight;
        MinWidth = 260;
        MaxHeight = 900;
        MaxWidth = 1400;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = new Border { Padding = new Thickness(10), Child = Build(dialog.Root) };
        dialog.RedisplayRequested += Refresh;
        Closing += (_, _) =>
        {
            if (!_closingByDialog && !_dialog.Closing)
                _dialog.Cancel();
        };
        Opened += (_, _) =>
        {
            Refresh();
            foreach (var start in _onOpen)
                start();
        };
    }

    private readonly List<Action> _onOpen = new();

    /// <summary>Shows the dialog over <paramref name="owner"/> and waits until it is closed; returns its result.</summary>
    public static int Run(DlgDialog dialog, Window? owner)
    {
        var window = new UlpDialogWindow(dialog);
        using var done = new CancellationTokenSource();
        window.Closed += (_, _) => done.Cancel();
        if (owner is not null)
            _ = window.ShowDialog(owner);
        else
            window.Show();
        // The ULP waits for the dialog, as Eagle's does: the app goes on handling events meanwhile.
        Dispatcher.UIThread.MainLoop(done.Token);
        return dialog.Result;
    }

    // After a statement from the dialog: close if it asked to, else show the variables' values.
    private void After()
    {
        if (_dialog.Closing)
        {
            _closingByDialog = true;
            Close();
            return;
        }
        Refresh();
    }

    private void Refresh()
    {
        _refreshing = true;
        try
        {
            foreach (var refresh in _refresh)
                refresh();
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void Run(Action? action)
    {
        if (action is null)
            return;
        action();
        After();
    }

    // ----- Building -----

    private Control Build(DlgItem item) => item switch
    {
        DlgContainer c => Container(c),
        DlgLabel l => Label(l),
        DlgButton b => Button(b),
        DlgCheckBox c => CheckBox(c),
        DlgRadioButton r => Radio(r),
        DlgEdit e => Edit(e),
        DlgList l => l.Kind == DlgListKind.ComboBox ? Combo(l) : List(l),
        DlgTextView t => TextView(t),
        DlgSpacing s => new Border { Width = s.Size, Height = s.Size },
        DlgStretch => new Border(),
        DlgSlider s => Slider(s),
        _ => new TextBlock { Text = item.GetType().Name },
    };

    private Control Container(DlgContainer c)
    {
        switch (c.Layout)
        {
            case DlgLayout.Grid:
                return GridLayout(c);
            case DlgLayout.Tabs:
            {
                var tabs = new TabControl();
                foreach (var page in c.Children.OfType<DlgContainer>())
                    tabs.Items.Add(new TabItem { Header = Plain(page.Title), Content = Box(page.Children, vertical: true) });
                if (c.GetIndex is not null)
                {
                    _refresh.Add(() => tabs.SelectedIndex = Math.Clamp(c.GetIndex(), 0, Math.Max(0, tabs.ItemCount - 1)));
                    tabs.SelectionChanged += (_, _) =>
                    {
                        if (!_refreshing && tabs.SelectedIndex >= 0)
                            c.SetIndex?.Invoke(tabs.SelectedIndex);
                    };
                }
                return tabs;
            }
            case DlgLayout.Group:
            {
                var inner = Box(c.Children, vertical: true);
                if (c.Title.Length == 0)
                    return inner;
                var panel = new StackPanel { Spacing = 4 };
                panel.Children.Add(new TextBlock { Text = Plain(c.Title), FontWeight = FontWeight.SemiBold });
                panel.Children.Add(new Border
                {
                    BorderBrush = Brushes.Gray,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(8, 6),
                    Child = inner,
                });
                return panel;
            }
            case DlgLayout.TabPage:
                return Box(c.Children, vertical: true);
            default:
                return Box(c.Children, c.Layout == DlgLayout.Vertical);
        }
    }

    // A row or column of objects: dlgStretch takes the room left; without one, lists and text views do.
    private Control Box(IReadOnlyList<DlgItem> items, bool vertical)
    {
        var grid = new Grid();
        var anyStretch = items.Any(i => i is DlgStretch);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var size = item switch
            {
                DlgStretch s => new GridLength(Math.Max(1, s.Factor), GridUnitType.Star),
                _ when !anyStretch && Grows(item, vertical) => new GridLength(1, GridUnitType.Star),
                _ => GridLength.Auto,
            };
            var control = Build(item);
            if (vertical)
            {
                grid.RowDefinitions.Add(new RowDefinition(size));
                Grid.SetRow(control, i);
                control.Margin = new Thickness(0, i == 0 ? 0 : 3, 0, 0);
            }
            else
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition(item is DlgEdit or DlgList { Kind: DlgListKind.ComboBox } && !anyStretch
                    ? new GridLength(1, GridUnitType.Star) : size));
                Grid.SetColumn(control, i);
                control.Margin = new Thickness(i == 0 ? 0 : 6, 0, 0, 0);
                control.VerticalAlignment = item is DlgLabel or DlgCheckBox or DlgRadioButton ? VerticalAlignment.Center : control.VerticalAlignment;
            }
            grid.Children.Add(control);
        }
        return grid;
    }

    private static bool Grows(DlgItem item, bool vertical) => item switch
    {
        DlgList { Kind: not DlgListKind.ComboBox } or DlgTextView or DlgEdit { Kind: DlgEditKind.Text } => true,
        DlgContainer c => c.Layout is DlgLayout.Tabs || c.Children.Any(x => Grows(x, vertical)),
        _ => false,
    };

    private Control GridLayout(DlgContainer c)
    {
        var grid = new Grid();
        var rows = c.Children.Select(x => x.Cell?.Row2 ?? 0).DefaultIfEmpty(0).Max() + 1;
        var columns = c.Children.Select(x => x.Cell?.Column2 ?? 0).DefaultIfEmpty(0).Max() + 1;
        for (var r = 0; r < rows; r++)
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var col = 0; col < columns; col++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(col == columns - 1 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto));
        foreach (var item in c.Children)
        {
            var control = Build(item);
            var cell = item.Cell ?? (0, 0, 0, 0);
            Grid.SetRow(control, cell.Row);
            Grid.SetColumn(control, cell.Column);
            Grid.SetRowSpan(control, Math.Max(1, cell.Row2 - cell.Row + 1));
            Grid.SetColumnSpan(control, Math.Max(1, cell.Column2 - cell.Column + 1));
            control.Margin = new Thickness(0, 2, 8, 2);
            if (item is DlgLabel)
                control.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(control);
        }
        return grid;
    }

    private Control Label(DlgLabel l)
    {
        var text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 700 };
        _refresh.Add(() => text.Text = Plain(l.Text()));
        text.Text = Plain(l.Text());
        return text;
    }

    private Control Button(DlgButton b)
    {
        var button = new Button { Content = Plain(b.Text), IsDefault = b.IsDefault, IsCancel = b.IsCancel, MinWidth = 70, HorizontalContentAlignment = HorizontalAlignment.Center };
        button.Click += (_, _) => Run(b.Click);
        return button;
    }

    private Control CheckBox(DlgCheckBox c)
    {
        var box = new CheckBox { Content = Plain(c.Text) };
        _refresh.Add(() => box.IsChecked = c.Get());
        box.IsCheckedChanged += (_, _) =>
        {
            if (_refreshing)
                return;
            c.Set(box.IsChecked == true);
            Run(c.Changed);
        };
        return box;
    }

    private Control Radio(DlgRadioButton r)
    {
        var radio = new RadioButton { Content = Plain(r.Text), GroupName = r.Group };
        _refresh.Add(() => radio.IsChecked = r.Get() == r.Index);
        radio.IsCheckedChanged += (_, _) =>
        {
            if (_refreshing || radio.IsChecked != true)
                return;
            r.Set(r.Index);
            Run(r.Changed);
        };
        return radio;
    }

    private Control Edit(DlgEdit e)
    {
        if (e.Kind == DlgEditKind.Spin)
        {
            var spin = new NumericUpDown { Minimum = (decimal)Math.Max(e.Min, -1e9), Maximum = (decimal)Math.Min(e.Max, 1e9), Increment = 1, FormatString = "0", MinWidth = 90 };
            _refresh.Add(() => spin.Value = decimal.TryParse(e.Get(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0);
            spin.ValueChanged += (_, _) =>
            {
                if (!_refreshing && spin.Value is { } v)
                    e.Set(((int)v).ToString(CultureInfo.InvariantCulture));
            };
            return spin;
        }
        var multiline = e.Kind == DlgEditKind.Text;
        var box = new TextBox
        {
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinWidth = e.Kind is DlgEditKind.Int or DlgEditKind.Real ? 80 : 160,
            MinHeight = multiline ? 120 : 0,
            FontFamily = multiline ? new FontFamily("Consolas") : FontFamily.Default,
        };
        _refresh.Add(() =>
        {
            if (box.Text != e.Get())
                box.Text = e.Get();
            box.ClearValue(BorderBrushProperty);
        });
        box.TextChanged += (_, _) =>
        {
            if (_refreshing)
                return;
            // A number not right (or out of range) shows red and keeps the variable as it was.
            if (e.Set(box.Text ?? ""))
                box.ClearValue(BorderBrushProperty);
            else
                box.BorderBrush = Brushes.IndianRed;
        };
        if (e.History is not null)
        {
            box.LostFocus += (_, _) => e.AddHistory?.Invoke(box.Text ?? "");
            var history = e.History();
            if (history.Count > 0)
            {
                var pick = new ComboBox { MinWidth = 24, ItemsSource = history };
                pick.SelectionChanged += (_, _) =>
                {
                    if (pick.SelectedItem is string s)
                        box.Text = s;
                };
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                Grid.SetColumn(pick, 1);
                row.Children.Add(box);
                row.Children.Add(pick);
                return row;
            }
        }
        return box;
    }

    private Control Combo(DlgList l)
    {
        var combo = new ComboBox { MinWidth = 120, HorizontalAlignment = HorizontalAlignment.Stretch };
        _refresh.Add(() =>
        {
            var items = l.Items().Select(s => Plain(s)).ToList();
            if (!combo.Items.Cast<string>().SequenceEqual(items))
            {
                combo.Items.Clear();
                foreach (var i in items)
                    combo.Items.Add(i);
            }
            combo.SelectedIndex = l.Get() < items.Count ? l.Get() : -1;
        });
        combo.SelectionChanged += (_, _) =>
        {
            if (_refreshing || combo.SelectedIndex < 0)
                return;
            l.Set(combo.SelectedIndex);
            Run(l.Activated is null ? null : () => l.Activated(true));
        };
        return combo;
    }

    // A list box, or a list view: tab-separated columns under headers that sort when clicked.
    private Control List(DlgList l)
    {
        var view = l.Kind == DlgListKind.ListView;
        var headers = view ? l.Headers : new[] { "" };
        var widths = new double[Math.Max(1, headers.Count)];
        var list = new ListBox { MinHeight = 120, MinWidth = view ? 300 : 160, MaxHeight = 560 };
        // Rows as close as Eagle's lists.
        list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(ListBoxItem.PaddingProperty, new Thickness(6, 1)),
                new Setter(ListBoxItem.MinHeightProperty, 0.0),
            },
        });
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        var order = new List<int>();
        var sort = view ? (l.GetSort?.Invoke() ?? 1) : 0;
        var headerRow = new Grid();

        string[] Fields(string s) => view ? s.Split('\t') : [s];

        void Fill()
        {
            var items = l.Items();
            // Columns as wide as their longest text, roughly.
            for (var c = 0; c < widths.Length; c++)
                widths[c] = Math.Clamp(7.5 * Math.Max(headers.ElementAtOrDefault(c)?.Length ?? 0,
                    items.Select(s => Fields(s).ElementAtOrDefault(c)?.Length ?? 0).DefaultIfEmpty(0).Max()) + 16, 40, 420);
            order = Enumerable.Range(0, items.Count).ToList();
            var column = Math.Abs(sort) - 1;
            if (view && column >= 0 && column < headers.Count)
            {
                order.Sort((a, b) =>
                {
                    var x = Fields(items[a]).ElementAtOrDefault(column) ?? "";
                    var y = Fields(items[b]).ElementAtOrDefault(column) ?? "";
                    var cmp = Interpreter.NumericCompare(x, y);
                    return (sort < 0 ? -cmp : cmp) is var r && r != 0 ? r : a.CompareTo(b);
                });
            }
            list.Items.Clear();
            foreach (var i in order)
                list.Items.Add(view ? Row(Fields(items[i])) : (object)Plain(items[i]));
            var selected = l.Get();
            list.SelectedIndex = selected >= 0 ? order.IndexOf(selected) : selected == -2 && order.Count > 0 ? 0 : -1;
            if (view)
                Headers();
        }

        Control Row(string[] fields)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            for (var c = 0; c < widths.Length; c++)
                row.Children.Add(new TextBlock { Text = Plain(fields.ElementAtOrDefault(c) ?? ""), Width = widths[c], TextTrimming = TextTrimming.CharacterEllipsis });
            return row;
        }

        void Headers()
        {
            headerRow.Children.Clear();
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 2) };
            for (var c = 0; c < headers.Count; c++)
            {
                var index = c + 1;
                var mark = Math.Abs(sort) == index ? (sort > 0 ? " ▲" : " ▼") : "";
                var head = new Button
                {
                    Content = Plain(headers[c]) + mark,
                    Width = widths[c],
                    Padding = new Thickness(2, 1),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0, 0, 1, 0),
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    FontWeight = FontWeight.SemiBold,
                };
                head.Click += (_, _) =>
                {
                    sort = Math.Abs(sort) == index ? -sort : index;
                    l.SetSort?.Invoke(sort);
                    _refreshing = true;
                    try
                    {
                        Fill();
                    }
                    finally
                    {
                        _refreshing = false;
                    }
                };
                row.Children.Add(head);
            }
            headerRow.Children.Add(row);
        }

        _refresh.Add(Fill);
        list.SelectionChanged += (_, _) =>
        {
            if (_refreshing)
                return;
            l.Set(list.SelectedIndex >= 0 && list.SelectedIndex < order.Count ? order[list.SelectedIndex] : -1);
            if (l.WantsSelectionChanges)
                Run(l.Activated is null ? null : () => l.Activated(true));
        };
        list.DoubleTapped += (_, _) =>
        {
            if (list.SelectedIndex >= 0)
                Run(l.Activated is null ? null : () => l.Activated(false));
        };
        if (l.WantsSelectionChanges && l.Activated is not null)
            _onOpen.Add(() =>
            {
                if (l.Get() >= 0)
                    Run(() => l.Activated(true));
            });
        if (!view)
            return list;
        var panel = new DockPanel();
        DockPanel.SetDock(headerRow, Dock.Top);
        panel.Children.Add(headerRow);
        panel.Children.Add(list);
        return panel;
    }

    private Control TextView(DlgTextView t)
    {
        var text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas") };
        _refresh.Add(() => text.Text = Plain(t.Text(), html: true));
        return new ScrollViewer { Content = text, MinHeight = 120, MinWidth = 300, MaxHeight = 600 };
    }

    private Control Slider(DlgSlider s)
    {
        var slider = new Slider { Minimum = s.Min, Maximum = s.Max, MinWidth = 140 };
        _refresh.Add(() => slider.Value = s.Get());
        slider.ValueChanged += (_, _) =>
        {
            if (_refreshing)
                return;
            s.Set((int)Math.Round(slider.Value));
            Run(s.Changed);
        };
        return slider;
    }

    /// <summary>
    /// A text as a ULP writes it for Qt: '&amp;' marks a hotkey ("&amp;&amp;" is one '&amp;'), and texts may hold simple
    /// HTML (&lt;b&gt;, &lt;br&gt;, entities), shown here as plain text with line breaks.
    /// </summary>
    internal static string Plain(string text, bool html = false)
    {
        if (html || text.Contains('<'))
        {
            if (Regex.IsMatch(text, @"<\s*(qt|html|b|i|u|br|p|nobr|font|h\d|a|ul|li|table|tr|td|hr|pre|center|img|em|strong|tt)\b", RegexOptions.IgnoreCase))
            {
                text = Regex.Replace(text, @"<\s*(br|/p|/h\d|/li|/tr|hr)[^>]*>", "\n", RegexOptions.IgnoreCase);
                text = Regex.Replace(text, @"<\s*li[^>]*>", "• ", RegexOptions.IgnoreCase);
                text = Regex.Replace(text, @"<[^>]+>", "");
                text = WebUtility.HtmlDecode(text);
                return text.Trim('\n');
            }
        }
        if (!text.Contains('&'))
            return text;
        return Regex.Replace(text, "&(&?)", m => m.Groups[1].Value);
    }
}
