using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace FalconEDA.App.Views;

/// <summary>The descriptions DESCRIPTION edits: of the schematic and of the current sheet.</summary>
public sealed record Descriptions(string Schematic, string Sheet);

/// <summary>
/// DESCRIPTION: edits the schematic's description and the current sheet's (whose first line names the sheet in
/// the sheet list). Eagle allows HTML in descriptions; it is kept as typed. Returns null when cancelled.
/// </summary>
public sealed class DescriptionDialog : Window
{
    public DescriptionDialog(string schematic, int sheetNumber, string sheet)
    {
        Title = "Description";
        Width = 620;
        Height = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        TextBox Box(string text) => new()
        {
            Text = text,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Consolas, Menlo, monospace"),
        };
        var schematicBox = Box(schematic);
        var sheetBox = Box(sheet);

        var ok = new Button { Content = "OK", MinWidth = 90 };
        ok.Click += (_, _) => Close(new Descriptions(schematicBox.Text ?? "", sheetBox.Text ?? ""));
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,*,Auto"), RowSpacing = 4 };
        void Put(Control control, int row)
        {
            Grid.SetRow(control, row);
            grid.Children.Add(control);
        }
        Put(new TextBlock { Text = "Schematic:" }, 0);
        Put(schematicBox, 1);
        Put(new TextBlock { Text = $"Sheet {sheetNumber} (the first line names the sheet in the sheet list):", Margin = new Thickness(0, 8, 0, 0) }, 2);
        Put(sheetBox, 3);
        Put(buttons, 4);
        Content = new Border { Padding = new Thickness(12), Child = grid };
        Opened += (_, _) => sheetBox.Focus();
    }
}
