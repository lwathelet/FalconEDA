using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FalconEDA.App.Services;
using FalconEDA.Commands;
using FalconEDA.Core;

namespace FalconEDA.App.Views;

/// <summary>
/// Options, Settings: how the editors behave and what they show, for this user and every drawing. On the left what
/// commands do, on the right what the board shows, the screen and snapping. Gives back the changed settings, or
/// null when cancelled.
/// </summary>
public sealed class SettingsDialog : Window
{
    /// <summary>Settings were changed: open windows draw again with them.</summary>
    public static event Action? Applied;

    /// <summary>Shows the dialog; OK puts the changes into <paramref name="options"/> and saves them with <paramref name="settings"/>.</summary>
    public static async Task ShowAsync(Window owner, EditorOptions options, AppSettings? settings)
    {
        if (await new SettingsDialog(options).ShowDialog<EditorOptions?>(owner) is not { } changed)
            return;
        options.CopyFrom(changed);
        try
        {
            settings?.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Kept for this session at least.
        }
        Applied?.Invoke();
    }

    private readonly EditorOptions _options;

    public SettingsDialog(EditorOptions options)
    {
        _options = options.Clone();
        Title = "Settings";
        Width = 720;
        Height = 640;
        MinWidth = 640;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var left = new StackPanel { Spacing = 6 };
        left.Children.Add(Heading("Commands"));
        left.Children.Add(Check("Beep when a command fails", _options.Beep, v => _options.Beep = v,
            "A short system sound when a command cannot be done; the reason is in the status line."));
        left.Children.Add(Check("ADD: every pin must have a pad", _options.CheckConnects, v => _options.CheckConnects = v,
            "A part with a package is refused when some pin of its symbols is not given a pad in the library."));
        left.Children.Add(Check("Join wires left in one line", _options.Optimize, v => _options.Optimize = v,
            "After MOVE, ROUTE and SPLIT two wires that meet end to end in one straight line, with nothing else there, become one."));
        left.Children.Add(Check("Live DRC on the board", _options.LiveDrc, v => _options.LiveDrc = v,
            "Tracks, vias and parts changed since the board was opened are checked as you work: width, clearance and overlap. "
            + "Findings show in orange-red; polygons are left to the full DRC."));
        left.Children.Add(Check("RATSNEST pours polygons", _options.RatsnestPours, v => _options.RatsnestPours = v,
            "The RATSNEST command pours the copper polygons; off, it only draws the board again. Tools, Pour polygons always pours."));
        left.Children.Add(Check("NET ends on a pin or net", _options.AutoEndNet, v => _options.AutoEndNet = v,
            "A net being drawn ends by itself when a click lands on a pin or another net; off, it ends with a double-click or Esc."));
        left.Children.Add(Check("NET sets junction dots", _options.AutoJunction, v => _options.AutoJunction = v,
            "Where a new net ends on a point that has two or more net wires or pins already, a junction dot is set."));
        left.Children.Add(Check("ROUTE takes width and drill from the net class", _options.AutoRouteWidth, v => _options.AutoRouteWidth = v,
            "When a route starts, the Width and Drill boxes are set to the signal's net class, or the design rules' minimum if larger; "
            + "they can still be changed while routing."));

        var right = new StackPanel { Spacing = 6 };
        right.Children.Add(Heading("The board shows"));
        right.Children.Add(Check("Pad names", _options.PadNames, v => _options.PadNames = v, "Each pad's name, written in it when zoomed in."));
        right.Children.Add(Check("Signal names in pads", _options.PadSignals, v => _options.PadSignals = v, "Each pad's signal, written in it when zoomed in."));
        right.Children.Add(Check("Signal names along tracks", _options.TrackSignals, v => _options.TrackSignals = v, "The signal's name along each straight track, where it fits."));
        right.Children.Add(Check("Layers a via joins", _options.ViaSpans, v => _options.ViaSpans = v, "In each via the copper layers it joins, such as 1-16."));
        right.Children.Add(Check("Drill holes", _options.Drills, v => _options.Drills = v, "The drilled holes of pads and vias; off, pads and vias are drawn whole."));
        right.Children.Add(Heading("Screen"));
        right.Children.Add(Row("Smallest text drawn", Pixels(_options.MinTextPixels, v => _options.MinTextPixels = v), "px",
            "Texts smaller than this on screen are left out until zoomed in. 0 draws them all."));
        right.Children.Add(Row("Closest grid lines", Pixels(_options.MinGridPixels, v => _options.MinGridPixels = v), "px",
            "Grid lines closer than this are thinned out: only every 2nd, 4th... is drawn."));
        right.Children.Add(Heading("Routing"));
        right.Children.Add(Row("Snap distance", Length(_options.SnapLength, v => _options.SnapLength = v), "",
            "How far from the click ROUTE finds a pad, via or track to start on or end at, off the grid too. "
            + "With a unit: mm, mil, mic or inch (a plain number is mm)."));

        right.Children.Add(Heading("Libraries"));
        var attributes = new TextBox { Text = _options.DefaultAttributes, Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
        attributes.TextChanged += (_, _) => _options.DefaultAttributes = attributes.Text ?? "";
        ToolTip.SetTip(attributes, "The attributes a technology usually has, separated by spaces. "
            + "Default attributes in the technologies window adds those a technology does not have yet.");
        right.Children.Add(new TextBlock { Text = "Default attributes" });
        right.Children.Add(attributes);

        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*,24,*"), Margin = new Thickness(14, 10, 14, 0) };
        columns.Children.Add(left);
        Grid.SetColumn(right, 2);
        columns.Children.Add(right);

        var note = new TextBlock
        {
            Text = "These settings are yours: they hold for every schematic and board, and are kept with your other FalconEDA settings, not in the drawings.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.DimGray,
            Margin = new Thickness(14, 12, 14, 0),
        };

        var ok = new Button { Content = "OK", MinWidth = 90, IsDefault = true };
        ok.Click += (_, _) => Close(_options);
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        var defaults = new Button { Content = "Defaults", MinWidth = 90 };
        defaults.Click += (_, _) => Close(new EditorOptions());
        ToolTip.SetTip(defaults, "Every setting back to how FalconEDA comes, and close");
        var buttons = new DockPanel { Margin = new Thickness(14, 12, 14, 14), LastChildFill = false };
        DockPanel.SetDock(defaults, Dock.Left);
        buttons.Children.Add(defaults);
        var right2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        right2.Children.Add(ok);
        right2.Children.Add(cancel);
        DockPanel.SetDock(right2, Dock.Right);
        buttons.Children.Add(right2);

        var root = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        DockPanel.SetDock(note, Dock.Bottom);
        root.Children.Add(note);
        root.Children.Add(new ScrollViewer { Content = columns });
        Content = root;
    }

    private static TextBlock Heading(string text) =>
        new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 2) };

    private static CheckBox Check(string label, bool value, Action<bool> set, string tip)
    {
        var box = new CheckBox { Content = label, IsChecked = value };
        box.IsCheckedChanged += (_, _) => set(box.IsChecked == true);
        ToolTip.SetTip(box, tip);
        return box;
    }

    private static Control Row(string label, TextBox box, string unit, string tip)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,Auto,Auto") };
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(text);
        Grid.SetColumn(box, 1);
        grid.Children.Add(box);
        var after = new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        Grid.SetColumn(after, 2);
        grid.Children.Add(after);
        ToolTip.SetTip(grid, tip);
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(grid);
        panel.Children.Add(new TextBlock { Text = tip, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, FontSize = 12 });
        return panel;
    }

    // A whole number of pixels, 0 to 100; anything else keeps the value it had.
    private static TextBox Pixels(int value, Action<int> set)
    {
        var box = new TextBox { Width = 90, Text = value.ToString(CultureInfo.InvariantCulture) };
        box.LostFocus += (_, _) =>
        {
            if (int.TryParse(box.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v is >= 0 and <= 100)
                value = v;
            set(value);
            box.Text = value.ToString(CultureInfo.InvariantCulture);
        };
        box.TextChanged += (_, _) =>
        {
            if (int.TryParse(box.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v is >= 0 and <= 100)
                set(v);
        };
        return box;
    }

    // A length with its unit; shown in mil when it is a whole number of mil, else in mm.
    private static TextBox Length(double mm, Action<double> set)
    {
        var box = new TextBox { Width = 90, Text = FormatLength(mm) };
        double? Read() => DesignRules.ParseLength((box.Text ?? "").Replace(" ", "")) is var v && v > 0 && v <= 25.4 ? v : null;
        box.TextChanged += (_, _) =>
        {
            if (Read() is { } v)
                set(v);
        };
        box.LostFocus += (_, _) =>
        {
            if (Read() is { } v)
                mm = v;
            set(mm);
            box.Text = FormatLength(mm);
        };
        return box;
    }

    public static string FormatLength(double mm)
    {
        var mil = mm / 0.0254;
        return Math.Abs(mil - Math.Round(mil)) < 1e-6
            ? Math.Round(mil).ToString(CultureInfo.InvariantCulture) + "mil"
            : Math.Round(mm, 4).ToString(CultureInfo.InvariantCulture) + "mm";
    }
}
