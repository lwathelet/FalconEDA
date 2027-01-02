using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FalconEDA.Core;

namespace FalconEDA.App.Views;

/// <summary>
/// AUTO: the autorouter's settings (layers and their directions, grid, via cost, time, signals) before it runs.
/// Returns the options, or null when cancelled.
/// </summary>
public sealed class AutorouteDialog : Window
{
    private static readonly string[] Directions = ["any direction", "mostly horizontal", "mostly vertical"];

    public AutorouteDialog(Board board, AutorouteOptions? last)
    {
        Title = "Autorouter";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowSizing.FitToScreen(this);

        var copper = CopperGeometry.CopperLayers(board);
        // Inner layers filled by a polygon are planes: left out unless asked for.
        var planes = board.Signals.SelectMany(s => s.Polygons).Select(p => p.Layer).Where(l => l is > 1 and < 16).ToHashSet();
        var rows = new List<(int Layer, CheckBox On, ComboBox Direction)>();
        var layers = new Grid { ColumnDefinitions = new ColumnDefinitions("180,*"), RowSpacing = 4, ColumnSpacing = 8 };
        foreach (var layer in copper)
        {
            var name = board.Layers.FirstOrDefault(l => l.Number == layer)?.Name ?? $"Layer {layer}";
            var chosen = last?.Layers is { } l ? l.TryGetValue(layer, out var d) ? d : RouteDirection.Off
                : layer is 1 or 16 || !planes.Contains(layer) ? RouteDirection.Any : RouteDirection.Off;
            var on = new CheckBox { Content = $"{layer} {name}", IsChecked = chosen != RouteDirection.Off };
            if (planes.Contains(layer))
                ToolTip.SetTip(on, "A polygon fills this layer (a plane): tracks there would cut it.");
            var direction = new ComboBox { ItemsSource = Directions, SelectedIndex = chosen switch { RouteDirection.Horizontal => 1, RouteDirection.Vertical => 2, _ => 0 }, MinWidth = 170 };
            direction.IsEnabled = on.IsChecked == true;
            on.IsCheckedChanged += (_, _) => direction.IsEnabled = on.IsChecked == true;
            layers.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Grid.SetRow(on, rows.Count);
            Grid.SetRow(direction, rows.Count);
            Grid.SetColumn(direction, 1);
            layers.Children.Add(on);
            layers.Children.Add(direction);
            rows.Add((layer, on, direction));
        }

        var grid = new TextBox { Text = last is { Grid: > 0 } ? last.Grid.ToString("0.###", CultureInfo.InvariantCulture) : "auto", Width = 90 };
        ToolTip.SetTip(grid, "The routing grid in mm. auto: a quarter of the narrowest track plus its clearance; finer finds more ways, coarser is faster.");
        var via = new TextBox { Text = (last?.ViaCost ?? 2).ToString("0.##", CultureInfo.InvariantCulture), Width = 90 };
        ToolTip.SetTip(via, "What a via costs, as mm of track: higher gives fewer vias and longer tracks.");
        var time = new TextBox { Text = ((last?.TimeLimit ?? TimeSpan.FromMinutes(3)).TotalSeconds).ToString("0", CultureInfo.InvariantCulture), Width = 90 };
        ToolTip.SetTip(time, "At most this many seconds; what is not routed by then stays as airwires.");
        var signals = new TextBox { Text = last?.Signals is { } s ? string.Join(" ", s) : "", PlaceholderText = "all signals, or names: GND SDA SCL" };
        var narrow = new CheckBox { Content = "Narrow wide tracks into pads too small for them", IsChecked = last?.NarrowIntoPads ?? true };
        ToolTip.SetTip(narrow, "A track of a wide net class (RF, power) narrows to the smallest width of the design rules near such a pad. The DRC reports it as a width error.");

        Control Row(string label, Control box, string? unit = null)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            panel.Children.Add(new TextBlock { Text = label, Width = 170, VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(box);
            if (unit is not null)
                panel.Children.Add(new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center });
            return panel;
        }

        var error = new TextBlock { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap };
        var route = new Button { Content = "Route", MinWidth = 90, IsDefault = true };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        route.Click += (_, _) =>
        {
            var chosen = rows.Where(r => r.On.IsChecked == true)
                .ToDictionary(r => r.Layer, r => r.Direction.SelectedIndex switch { 1 => RouteDirection.Horizontal, 2 => RouteDirection.Vertical, _ => RouteDirection.Any });
            if (chosen.Count == 0)
            {
                error.Text = "Choose at least one layer.";
                return;
            }
            var gridText = (grid.Text ?? "").Trim();
            double gridMm = 0;
            if (gridText.Length > 0 && !gridText.Equals("auto", StringComparison.OrdinalIgnoreCase)
                && !(double.TryParse(gridText.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out gridMm) && gridMm is >= 0.02 and <= 2))
            {
                error.Text = "The grid is auto or a size in mm between 0.02 and 2.";
                return;
            }
            if (!double.TryParse((via.Text ?? "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var viaCost) || viaCost < 0)
            {
                error.Text = "The via cost is a length in mm.";
                return;
            }
            if (!double.TryParse((time.Text ?? "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || seconds < 1)
            {
                error.Text = "The time limit is a number of seconds.";
                return;
            }
            var names = (signals.Text ?? "").Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries);
            var unknown = names.Where(n => !board.Signals.Any(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase))).ToList();
            if (unknown.Count > 0)
            {
                error.Text = $"There is no signal {string.Join(", ", unknown)}.";
                return;
            }
            Close(new AutorouteOptions
            {
                Layers = chosen,
                Grid = gridMm,
                ViaCost = viaCost,
                TimeLimit = TimeSpan.FromSeconds(seconds),
                Signals = names.Length == 0 ? null : names,
                NarrowIntoPads = narrow.IsChecked == true,
            });
        };

        var panel = new StackPanel { Margin = new Thickness(14), Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = "Layers tracks may run on", FontWeight = FontWeight.SemiBold });
        panel.Children.Add(layers);
        panel.Children.Add(new TextBlock { Text = "Settings", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(Row("Routing grid", grid, "mm"));
        panel.Children.Add(Row("Cost of a via", via, "mm of track"));
        panel.Children.Add(Row("Time limit", time, "s"));
        panel.Children.Add(Row("Signals", signals));
        signals.Width = 300;
        panel.Children.Add(narrow);
        panel.Children.Add(new TextBlock
        {
            Text = "Tracks already on the board stay and are built on. To route everything anew, rip up first (Edit, Ripup, All tracks and vias).",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.DimGray,
        });
        panel.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(route);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;
    }
}

/// <summary>While the autorouter works: what it is doing, and Cancel (what is routed so far is kept).</summary>
public sealed class AutorouteProgress : Window
{
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 40 };
    private readonly CancellationTokenSource _cancel = new();

    public AutorouteProgress()
    {
        Title = "Autorouter";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var stop = new Button { Content = "Stop", MinWidth = 90, HorizontalAlignment = HorizontalAlignment.Right };
        ToolTip.SetTip(stop, "Stops now: what is routed without crossing other signals is kept.");
        stop.Click += (_, _) =>
        {
            _cancel.Cancel();
            _text.Text = "Stopping...";
        };
        var panel = new StackPanel { Margin = new Thickness(14), Spacing = 10 };
        panel.Children.Add(new ProgressBar { IsIndeterminate = true });
        panel.Children.Add(_text);
        panel.Children.Add(stop);
        Content = panel;
        Closing += (_, e) =>
        {
            if (!_done)
                e.Cancel = true;
        };
    }

    private bool _done;

    /// <summary>Works out the routing on another thread while this window shows; null if it failed.</summary>
    public static async Task<(AutoroutePlan? Plan, string? Error)> RunAsync(Window owner, Board board, AutorouteOptions options)
    {
        var window = new AutorouteProgress();
        options.Cancel = window._cancel.Token;
        options.Progress = new Progress<string>(text => window._text.Text = text);
        var shown = window.ShowDialog(owner);
        try
        {
            var plan = await Task.Run(() => Autorouter.Plan(board, options));
            return (plan, null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OutOfMemoryException or IndexOutOfRangeException)
        {
            return (null, ex.Message);
        }
        finally
        {
            window._done = true;
            window.Close();
            await shown;
        }
    }
}
