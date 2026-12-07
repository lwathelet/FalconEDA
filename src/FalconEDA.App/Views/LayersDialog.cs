using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FalconEDA.App.Controls;
using FalconEDA.Core;

namespace FalconEDA.App.Views;

/// <summary>
/// Which layers are shown (Eagle's DISPLAY). Tick a layer to show it; Show all, Hide all, and
/// show or hide the selected rows. Returns each layer's number, negative when hidden, or null when cancelled.
/// With a live action, every change is shown at once in the drawing; Cancel puts the layers back as they were.
/// </summary>
public sealed class LayersDialog : Window
{
    private sealed class Row(Layer layer)
    {
        public Layer Layer { get; } = layer;
        public CheckBox Check { get; } = new() { IsChecked = layer.Visible, VerticalAlignment = VerticalAlignment.Center };
    }

    public LayersDialog(IReadOnlyList<Layer> layers) : this(layers, Schematic.IsSchematicLayer)
    {
    }

    /// <summary>
    /// The layers <paramref name="shown"/> picks (the board layers for a package being edited). <paramref name="live"/>
    /// gets the layers (numbers, negative when hidden) after each change, to show them at once.
    /// </summary>
    public LayersDialog(IReadOnlyList<Layer> layers, Func<Layer, bool> shown, Action<IReadOnlyList<int>>? live = null)
    {
        Title = "Visible layers";
        Width = 380;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        // Only the layers of what is edited (in a schematic 90 to 97); the others in the file are left as they are.
        var rows = layers.Where(shown).OrderBy(l => l.Number).Select(l => new Row(l)).ToList();
        var list = new ListBox { SelectionMode = SelectionMode.Multiple };

        var filter = new ComboBox { ItemsSource = new[] { "All layers", "Shown layers", "Hidden layers" }, SelectedIndex = 0, MinWidth = 160 };
        void Fill()
        {
            IEnumerable<Row> shown = filter.SelectedIndex switch
            {
                1 => rows.Where(r => r.Check.IsChecked == true),
                2 => rows.Where(r => r.Check.IsChecked != true),
                _ => rows,
            };
            list.Items.Clear();
            foreach (var row in shown)
                list.Items.Add(new ListBoxItem { Content = RowView(row), Tag = row, Padding = new Thickness(4, 1) });
        }
        filter.SelectionChanged += (_, _) => Fill();
        Fill();

        IEnumerable<Row> Listed() => list.Items.OfType<ListBoxItem>().Select(i => (Row)i.Tag!);
        IEnumerable<Row> Selected() => list.SelectedItems?.OfType<ListBoxItem>().Select(i => (Row)i.Tag!) ?? [];
        List<int> Chosen() => rows.Select(r => r.Check.IsChecked == true ? r.Layer.Number : -r.Layer.Number).ToList();
        var original = rows.Select(r => r.Layer.Visible ? r.Layer.Number : -r.Layer.Number).ToList();
        // Each tick shows at once; Show all and the like change many and show once.
        var quiet = false;
        foreach (var row in rows)
        {
            row.Check.IsCheckedChanged += (_, _) =>
            {
                if (!quiet)
                    live?.Invoke(Chosen());
            };
        }
        void SetAll(IEnumerable<Row> which, bool visible)
        {
            quiet = true;
            foreach (var row in which)
                row.Check.IsChecked = visible;
            quiet = false;
            live?.Invoke(Chosen());
        }

        Button Make(string text, System.Action action)
        {
            var button = new Button { Content = text, MinWidth = 80 };
            button.Click += (_, _) => action();
            return button;
        }

        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        actions.Children.Add(Make("Show all", () => SetAll(Listed(), true)));
        actions.Children.Add(Make("Hide all", () => SetAll(Listed(), false)));
        actions.Children.Add(Make("Show selected", () => SetAll(Selected(), true)));
        actions.Children.Add(Make("Hide selected", () => SetAll(Selected(), false)));
        foreach (var child in actions.Children.OfType<Button>())
            child.Margin = new Thickness(0, 0, 6, 6);

        var ok = new Button { Content = "OK", MinWidth = 90, IsDefault = true };
        // Shown layers as numbers, hidden ones as minus numbers: what DISPLAY takes.
        ok.Click += (_, _) => Close(Chosen());
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        // Closed without OK (Cancel, Esc, the window's cross): the layers as they were.
        var accepted = false;
        ok.Click += (_, _) => accepted = true;
        Closed += (_, _) =>
        {
            if (!accepted)
                live?.Invoke(original);
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        top.Children.Add(new TextBlock { Text = "Filter:", VerticalAlignment = VerticalAlignment.Center });
        top.Children.Add(filter);

        var bottom = new StackPanel();
        bottom.Children.Add(actions);
        bottom.Children.Add(buttons);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Child = list });
        Content = root;
    }

    private static Control RowView(Row row)
    {
        var colour = row.Layer.Color >= 0 && row.Layer.Color < EditorCanvas.Palette.Length ? EditorCanvas.Palette[row.Layer.Color] : Brushes.White;
        // The filter builds the rows again; a tick box can only be in one row, so take it out of the old one first.
        (row.Check.Parent as Panel)?.Children.Remove(row.Check);
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.Add(row.Check);
        panel.Children.Add(new TextBlock { Text = row.Layer.Number.ToString(), Width = 32, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(new Border { Width = 16, Height = 16, Background = colour, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = row.Layer.Name, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }
}
