using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FalconEDA.Core;

namespace FalconEDA.App.Views;

/// <summary>
/// The board and its schematic differ: what differs, and the choice to bring the board in line with the schematic
/// (and keep it so while both are open) or to leave the board as it is, without synchronising.
/// </summary>
public sealed class SyncDialog : Window
{
    public SyncDialog(string board, IReadOnlyList<SyncDifference> differences)
    {
        Title = "Board and schematic differ";
        Width = 640;
        Height = 480;
        MinWidth = 420;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var update = new Button { Content = "Update the board from the schematic", IsDefault = true };
        update.Click += (_, _) => Close(true);
        var leave = new Button { Content = "Leave the board as it is", IsCancel = true };
        leave.Click += (_, _) => Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(update);
        buttons.Children.Add(leave);

        var counts = differences.GroupBy(d => d.Kind).ToDictionary(g => g.Key, g => g.Count());
        string Count(string kind, string one, string many) => counts.TryGetValue(kind, out var n) ? $"{n} {(n == 1 ? one : many)}" : "";
        var summary = string.Join(", ", new[]
        {
            Count("missing", "part to add", "parts to add"), Count("extra", "part only on the board", "parts only on the board"),
            Count("value", "value", "values"), Count("package", "package", "packages"), Count("net", "net", "nets"),
        }.Where(s => s.Length > 0));

        var header = new TextBlock
        {
            Text = $"{board} does not match its schematic ({summary}).\n\nUpdating renames, adds, removes and changes parts and nets on the board as the schematic has them; "
                + "tracks stay where they are and new parts are placed left of the board. While both are open, later changes in the schematic follow on the board.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        };
        var list = new ListBox
        {
            ItemsSource = differences.Select(d => d.Text).ToList(),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
        };

        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(buttons);
        root.Children.Add(list);
        Content = root;
    }
}
