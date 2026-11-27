using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FalconEDA.Commands;

namespace FalconEDA.App.Views;

/// <summary>
/// INFO: an object's properties. Those that can be changed are fields or lists; OK applies the changes as one step
/// to undo. Returns the changed values, or null when cancelled.
/// </summary>
public sealed class InfoWindow : Window
{
    private readonly List<(InfoField Field, System.Func<string> Read)> _fields = new();

    public InfoWindow(ObjectInfo info)
    {
        Title = info.Title;
        Width = 520;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 760;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("170,*"), RowSpacing = 4, ColumnSpacing = 8 };
        var row = 0;
        foreach (var field in info.Fields)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new TextBlock { Text = field.Name, VerticalAlignment = VerticalAlignment.Center, Opacity = field.Apply is null ? 0.7 : 1 };
            Control value;
            if (field.Apply is null)
            {
                value = new SelectableTextBlock { Text = field.Value, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                _fields.Add((field, () => field.Value));
            }
            else if (field.Choices is { } choices)
            {
                var items = choices.Contains(field.Value) ? choices.ToList() : choices.Prepend(field.Value).ToList();
                var combo = new ComboBox { ItemsSource = items, SelectedItem = field.Value, HorizontalAlignment = HorizontalAlignment.Stretch };
                value = combo;
                _fields.Add((field, () => combo.SelectedItem as string ?? field.Value));
            }
            else
            {
                var box = new TextBox { Text = field.Value };
                value = box;
                _fields.Add((field, () => box.Text ?? ""));
            }
            Grid.SetRow(label, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            grid.Children.Add(label);
            grid.Children.Add(value);
            row++;
        }

        var ok = new Button { Content = "OK", MinWidth = 90, IsDefault = true };
        ok.Click += (_, _) => Close(_fields.Select(f => (f.Field, f.Read())).ToList());
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var root = new StackPanel { Margin = new Thickness(14) };
        root.Children.Add(new ScrollViewer { Content = grid, MaxHeight = 640 });
        root.Children.Add(buttons);
        Content = root;
    }

    /// <summary>Shows the properties and applies what was changed; returns the status to show.</summary>
    public static async Task<string> ShowAsync(Window owner, Editor editor, ObjectInfo info)
    {
        var changes = await new InfoWindow(info).ShowDialog<List<(InfoField, string)>?>(owner);
        if (changes is null)
            return "";
        try
        {
            return CommandExecutor.ApplyInfo(editor, changes);
        }
        catch (CommandException ex)
        {
            return "Error: " + ex.Message;
        }
    }
}
