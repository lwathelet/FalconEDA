using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using FalconEDA.App.Services;

namespace FalconEDA.App.Views;

/// <summary>
/// Options, Assign: keys that run commands, as Eagle's ASSIGN. New, Change and Del edit the list.
/// Returns the new list, or null when cancelled.
/// </summary>
public sealed class AssignDialog : Window
{
    public AssignDialog(IEnumerable<KeyAssignment> assignments, string title = "Assign")
    {
        Title = title;
        Width = 560;
        Height = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var items = new ObservableCollection<KeyAssignment>(assignments.OrderBy(a => a.Key));
        var list = new ListBox
        {
            ItemsSource = items,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<KeyAssignment>((a, _) =>
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new TextBlock { Text = a?.Key, Width = 140, TextAlignment = Avalonia.Media.TextAlignment.Right, Margin = new Thickness(0, 0, 16, 0) });
                row.Children.Add(new TextBlock { Text = a?.Command });
                return row;
            }),
        };

        async void Edit(KeyAssignment? existing)
        {
            var result = await new KeyEditDialog(existing).ShowDialog<KeyAssignment?>(this);
            if (result is null)
                return;
            if (existing is not null)
                items.Remove(existing);
            foreach (var same in items.Where(a => a.Key == result.Key).ToList())
                items.Remove(same);
            items.Add(result);
            list.SelectedItem = result;
        }

        Button Make(string text, System.Action action)
        {
            var button = new Button { Content = text, MinWidth = 80 };
            button.Click += (_, _) => action();
            return button;
        }

        list.DoubleTapped += (_, _) => Edit(list.SelectedItem as KeyAssignment);
        var ok = Make("OK", () => Close(items.ToList()));
        ok.IsDefault = true;
        var cancel = Make("Cancel", () => Close(null));
        cancel.IsCancel = true;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(Make("New", () => Edit(null)));
        buttons.Children.Add(Make("Change", () => { if (list.SelectedItem is KeyAssignment a) Edit(a); }));
        buttons.Children.Add(Make("Del", () => { if (list.SelectedItem is KeyAssignment a) items.Remove(a); }));
        buttons.Children.Add(cancel);

        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 4) };
        header.Children.Add(new TextBlock { Text = "Key", Width = 140, TextAlignment = Avalonia.Media.TextAlignment.Right, Margin = new Thickness(0, 0, 16, 0) });
        header.Children.Add(new TextBlock { Text = "Command" });

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(buttons);
        root.Children.Add(new Border { BorderBrush = Avalonia.Media.Brushes.LightGray, BorderThickness = new Thickness(1), Child = list });
        Content = root;
    }

    /// <summary>A key as Eagle shows it: Shift+Ctrl+A, Alt+N, F7. Null for a key alone that types text.</summary>
    public static string? KeyName(Key key, KeyModifiers modifiers)
    {
        if (key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LWin or Key.RWin or Key.None or Key.System)
            return null;

        var name = key switch
        {
            >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
            >= Key.NumPad0 and <= Key.NumPad9 => "Num" + (char)('0' + (key - Key.NumPad0)),
            _ => key.ToString(),
        };
        var isFunctionKey = key is >= Key.F1 and <= Key.F24;
        if (modifiers == KeyModifiers.None && !isFunctionKey)
            return null;

        var prefix = (modifiers.HasFlag(KeyModifiers.Shift) ? "Shift+" : "")
            + (modifiers.HasFlag(KeyModifiers.Control) ? "Ctrl+" : "")
            + (modifiers.HasFlag(KeyModifiers.Alt) ? "Alt+" : "");
        // Shift with a letter alone still types a capital: only with Ctrl or Alt is it a key to assign.
        if (modifiers == KeyModifiers.Shift && !isFunctionKey)
            return null;
        return prefix + name;
    }
}

/// <summary>One assignment: press the key, type the command.</summary>
public sealed class KeyEditDialog : Window
{
    public KeyEditDialog(KeyAssignment? existing)
    {
        Title = existing is null ? "New key" : "Change key";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var key = new TextBox { Text = existing?.Key ?? "", IsReadOnly = true, PlaceholderText = "Press the key, e.g. F7 or Shift+Ctrl+A" };
        key.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (AssignDialog.KeyName(e.Key, e.KeyModifiers) is { } name)
            {
                key.Text = name;
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var command = new TextBox { Text = existing?.Command ?? "", PlaceholderText = "Command, e.g. MOVE or WINDOW FIT" };

        var ok = new Button { Content = "OK", MinWidth = 90, IsDefault = true };
        ok.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(key.Text) && !string.IsNullOrWhiteSpace(command.Text))
                Close(new KeyAssignment { Key = key.Text!, Command = command.Text!.Trim() });
        };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var root = new StackPanel { Margin = new Thickness(16), Spacing = 8 };
        root.Children.Add(new TextBlock { Text = "Key:" });
        root.Children.Add(key);
        root.Children.Add(new TextBlock { Text = "Command:" });
        root.Children.Add(command);
        root.Children.Add(buttons);
        Content = root;
        Opened += (_, _) => key.Focus();
    }
}
