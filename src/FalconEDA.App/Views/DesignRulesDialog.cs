using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FalconEDA.App.Controls;
using FalconEDA.Core;

namespace FalconEDA.App.Views;

/// <summary>What the design rules dialog gives back: the rules, and whether to check the board with them now.</summary>
public sealed record DesignRulesResult(DesignRules Rules, bool Check);

/// <summary>
/// The board's design rules: the layer stack, clearances, distances, minimum sizes, the copper rings of pads and
/// vias, pad shapes, supply thermals, solder mask and paste, and what the DRC checks. Each tab has a picture of what
/// the field in hand (focused or pointed at) measures. Lengths are written with their unit (mm, mil, mic or inch; a
/// plain number is mm), shares in percent. Rules can be loaded from and saved to a rules file. OK gives the rules
/// back; Check gives them back and checks the board.
/// </summary>
public sealed class DesignRulesDialog : Window
{
    private readonly DesignRules _rules;
    private readonly List<Action> _refresh = new();
    private readonly TextBlock _status = new() { Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };

    // The picture of the tab being built, and the rule each picture shows while nothing is pointed at.
    private RuleIllustration? _picture;
    private readonly Dictionary<RuleIllustration, string> _focused = new();

    public DesignRulesDialog(DesignRules rules)
    {
        _rules = rules.Clone();
        Title = "Design rules";
        Width = 800;
        Height = 640;
        MinWidth = 800;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var tabs = new TabControl { Margin = new Thickness(8, 8, 8, 0) };
        tabs.Items.Add(Tab("File", FilePage()));
        tabs.Items.Add(Tab("Layers", LayersPage()));
        tabs.Items.Add(PictureTab("Clearance", "mdWireWire", () =>
        [
            Heading("Different signals"),
            Grid3(["", "Track", "Pad", "Via"],
                ("Track", ["mdWireWire", null, null]),
                ("Pad", ["mdWirePad", "mdPadPad", null]),
                ("Via", ["mdWireVia", "mdPadVia", "mdViaVia"])),
            Heading("Same signal"),
            Grid3(["", "SMD", "Pad", "Via"], ("SMD", ["mdSmdSmd", "mdSmdPad", "mdSmdVia"])),
        ],
            "The least gap between copper on the signal layers. Between different signals SMDs count as pads.",
            "Same signal: an SMD and an SMD or pad of the same part are not measured, nor an SMD and a micro via. 0 turns the check off."));
        tabs.Items.Add(PictureTab("Distance", "mdCopperDimension", () =>
        [
            Row("Copper to board edge", Length("mdCopperDimension")),
            Row("Drill to drill", Length("mdDrill")),
        ],
            "Copper (pads, SMDs and what is joined to them) to the board's outline and cut-outs, and holes to each other.",
            "Copper to board edge 0 turns that check off."));
        tabs.Items.Add(PictureTab("Sizes", "msWidth", () =>
        [
            Row("Minimum track width", Length("msWidth")),
            Row("Minimum drill", Length("msDrill")),
            Row("Micro vias: drill below", Length("msMicroVia")),
            Row("Blind vias: least ratio (t / d)", Number("msBlindViaRatio")),
        ],
            "The least width of tracks and drill of holes. A net class may ask for more.",
            "A micro via is a blind via one layer deep with a smaller drill than this; with a value above the minimum drill there are none.",
            "Blind vias: the drill must be at least the depth they go through divided by the ratio."));
        tabs.Items.Add(PictureTab("Annular ring", "rlMinPadTop", () =>
        [
            Grid3(["", "Minimum", "Share of drill", "Maximum", "Diameter"],
                ("Pads, top", ["rlMinPadTop", "%rvPadTop", "rlMaxPadTop", null]),
                ("Pads, inner", ["rlMinPadInner", "%rvPadInner", "rlMaxPadInner", "#2"]),
                ("Pads, bottom", ["rlMinPadBottom", "%rvPadBottom", "rlMaxPadBottom", null]),
                ("Vias, outer", ["rlMinViaOuter", "%rvViaOuter", "rlMaxViaOuter", null]),
                ("Vias, inner", ["rlMinViaInner", "%rvViaInner", "rlMaxViaInner", "#16"]),
                ("Micro vias, outer", ["rlMinMicroViaOuter", "%rvMicroViaOuter", "rlMaxMicroViaOuter", null]),
                ("Micro vias, inner", ["rlMinMicroViaInner", "%rvMicroViaInner", "rlMaxMicroViaInner", null])),
        ],
            "The copper ring round a hole: a share of the drill, kept between the minimum and the maximum. A larger diameter set in the library or on the via is kept on the outer layers.",
            "Diameter: that larger diameter is kept on the inner layers too."));
        string[] shapes = ["As in the library", "Square", "Round", "Octagon"];
        tabs.Items.Add(PictureTab("Shapes", "srRoundness", () =>
        [
            Heading("SMDs"),
            Grid3(["", "Minimum", "Share", "Maximum"], ("Corner radius", ["srMinRoundness", "%srRoundness", "srMaxRoundness"])),
            Heading("Pads"),
            Row("Top", Choice("psTop", shapes)),
            Row("Bottom", Choice("psBottom", shapes)),
            Row("First pad of a part", Choice("psFirst", ["Not marked", "Square", "Round", "Octagon"])),
            Row("Long pads: elongation", Percent("psElongationLong")),
            Row("Offset pads: elongation", Percent("psElongationOffset")),
        ],
            "Rounded SMD corners: a share of the shorter side, between the minimum and the maximum.",
            "Pad shapes on the outer layers, the first pad marked, and how far long and offset pads reach."));
        tabs.Items.Add(PictureTab("Supply", "slThermalIsolate", () =>
        [
            Row("Thermal gap", Length("slThermalIsolate")),
            Row("Thermals for vias", Flag("slThermalsForVias")),
        ],
            "The gap a polygon leaves round pads of its own signal, crossed by thermal bars.",
            "With thermals for vias, vias are joined to the polygon by thermal bars too; else the polygon runs into them."));
        tabs.Items.Add(PictureTab("Masks", "mlMinStopFrame", () =>
        [
            Grid3(["", "Minimum", "Share", "Maximum"],
                ("Solder mask", ["mlMinStopFrame", "%mvStopFrame", "mlMaxStopFrame"]),
                ("Paste", ["mlMinCreamFrame", "%mvCreamFrame", "mlMaxCreamFrame"])),
            Row("Via mask opening above drill", Length("mlViaStopLimit")),
        ],
            "A share of the shorter side of the SMD or pad, between the minimum and the maximum: the solder mask opening is that much larger, the paste that much smaller.",
            "Vias get a mask opening only when their drill is larger than the limit. Paste is for SMDs only."));
        tabs.Items.Add(PictureTab("Misc", "checkFont", () =>
        [
            Heading("Check"),
            Row("Fonts of texts in copper", Flag("checkFont")),
            Row("Track angles (45° steps)", Flag("checkAngle")),
            Row("Copper in restricted areas", Flag("checkRestrict")),
            Row("Silkscreen on mask openings", Flag("checkStop")),
            Row("    also the values layers", Flag("checkValues")),
            Row("    also the names layers", Flag("checkNames")),
            Row("Track ends joining nothing", Flag("checkWireStubs")),
            Row("Polygon outline widths", Flag("checkPolygonWidth")),
            Heading("Differential pairs"),
            Row("Length difference", Length("dpMaxLengthDifference")),
            Row("Meander gap factor", Number("dpGapFactor")),
        ],
            "Silkscreen means the place layers, and the values and names layers when ticked. A track end must touch a track, pad, SMD, via or polygon of its signal. A part's own restricted areas leave its own copper alone."));

        var check = new Button { Content = "Check", MinWidth = 90 };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 90 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90 };
        check.Click += (_, _) => Close(new DesignRulesResult(_rules, true));
        ok.Click += (_, _) => Close(new DesignRulesResult(_rules, false));
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { check, ok, cancel } };
        var bottom = new DockPanel { Margin = new Thickness(8), LastChildFill = true };
        DockPanel.SetDock(buttons, Dock.Right);
        bottom.Children.Add(buttons);
        bottom.Children.Add(_status);

        var root = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        root.Children.Add(tabs);
        Content = root;
    }

    private static TabItem Tab(string header, Control content) => new() { Header = header, Content = content, FontSize = 13 };

    // A tab with a picture on the left, the fields on the right and the explanation below.
    private TabItem PictureTab(string header, string first, Func<Control[]> fields, params string[] notes)
    {
        var picture = new RuleIllustration { VerticalAlignment = VerticalAlignment.Top };
        _picture = picture;
        _focused[picture] = first;
        var panel = new StackPanel { Spacing = 6 };
        foreach (var field in fields())
            panel.Children.Add(field);
        _picture = null;
        picture.Show(first, _rules);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("210,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), Margin = new Thickness(4, 10, 4, 4) };
        grid.Children.Add(picture);
        Grid.SetColumn(panel, 1);
        grid.Children.Add(panel);
        if (notes.Length > 0)
        {
            var help = new StackPanel { Spacing = 4, Margin = new Thickness(0, 12, 0, 0) };
            help.Children.Add(new Border { Height = 1, Background = Brushes.Silver, Margin = new Thickness(0, 0, 0, 4) });
            foreach (var note in notes)
                help.Children.Add(Note(note));
            Grid.SetRow(help, 1);
            Grid.SetColumnSpan(help, 2);
            grid.Children.Add(help);
        }
        return Tab(header, new ScrollViewer { Content = grid });
    }

    // The picture follows the field focused, and the one the mouse is over while it is.
    private void Hook(Control control, string rule)
    {
        if (_picture is not { } picture)
            return;
        control.GotFocus += (_, _) =>
        {
            _focused[picture] = rule;
            picture.Show(rule, _rules);
        };
        control.PointerEntered += (_, _) => picture.Show(rule, _rules);
        control.PointerExited += (_, _) => picture.Show(_focused[picture], _rules);
    }

    private static Control Page(params Control[] rows)
    {
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(4, 10, 4, 4) };
        foreach (var row in rows)
            panel.Children.Add(row);
        return new ScrollViewer { Content = panel };
    }

    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray };

    private static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 4, 0, 0) };

    private static Control Row(string label, Control editor)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("200,*") };
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(editor, 1);
        grid.Children.Add(text);
        grid.Children.Add(editor);
        return grid;
    }

    // A table: column headings, then rows of rule names ("%name" for a share, "#bit" for a diameter tick, null for
    // an empty cell).
    private Control Grid3(string[] headings, params (string Label, string?[] Rules)[] rows)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("110" + string.Concat(headings.Skip(1).Select(h => h == "Diameter" ? ",70" : ",104"))),
            Margin = new Thickness(0, 2, 0, 6), HorizontalAlignment = HorizontalAlignment.Left,
        };
        for (var r = 0; r <= rows.Length; r++)
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var c = 0; c < headings.Length; c++)
        {
            var heading = new TextBlock { Text = headings[c], Margin = new Thickness(0, 0, 8, 2), Foreground = Brushes.DimGray };
            Grid.SetColumn(heading, c);
            grid.Children.Add(heading);
        }
        for (var r = 0; r < rows.Length; r++)
        {
            var label = new TextBlock { Text = rows[r].Label, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(label, r + 1);
            grid.Children.Add(label);
            for (var c = 0; c < rows[r].Rules.Length; c++)
            {
                if (rows[r].Rules[c] is not { } name)
                    continue;
                Control box = name[0] switch
                {
                    '%' => Percent(name[1..]),
                    '#' => DiameterTick(int.Parse(name[1..], CultureInfo.InvariantCulture)),
                    _ => Length(name),
                };
                box.Margin = new Thickness(0, 2, 8, 2);
                Grid.SetRow(box, r + 1);
                Grid.SetColumn(box, c + 1);
                grid.Children.Add(box);
            }
        }
        return grid;
    }

    private TextBox Box(string name, Func<string, string> show, Func<string, string?> parse, double width = 96)
    {
        var box = new TextBox { Width = width, HorizontalAlignment = HorizontalAlignment.Left };
        var picture = _picture;
        void Refresh() => box.Text = show(_rules.Get(name));
        Refresh();
        _refresh.Add(Refresh);
        Hook(box, name);
        box.LostFocus += (_, _) =>
        {
            var text = box.Text?.Trim() ?? "";
            if (parse(text) is { } value)
            {
                if (value != _rules.Get(name))
                    _rules.Set(name, value);
                _status.Text = "";
            }
            else
                _status.Text = $"\"{text}\" is not a valid value; kept {show(_rules.Get(name))}.";
            Refresh();
            picture?.Refresh();
        };
        return box;
    }

    // A length as written in the file ("0.15mm", "8mil"); a plain number is mm.
    private TextBox Length(string name) => Box(name, v => v, ParseLength);

    private static string? ParseLength(string text)
    {
        text = text.Replace(',', '.').Replace(" ", "");
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var mm))
            return mm < 0 ? null : Format(mm) + "mm";
        foreach (var unit in new[] { "mm", "mil", "mic", "inch" })
        {
            if (text.EndsWith(unit, StringComparison.OrdinalIgnoreCase)
                && double.TryParse(text[..^unit.Length], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0)
                return Format(v) + unit;
        }
        return null;
    }

    // A share kept as a fraction (0.25), shown in percent (25 %); the elongations are kept in percent already.
    private TextBox Percent(string name) => Box(name,
        v => Format(RuleNumber(v) * (name.StartsWith("ps") ? 1 : 100)) + " %",
        text => double.TryParse(text.Replace("%", "").Replace(',', '.').Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var p) && p >= 0
            ? (name.StartsWith("ps") ? Format(Math.Round(p)) : Format(p / 100, 6))
            : null, 80);

    private TextBox Number(string name) => Box(name, v => v, text =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0 ? Format(v, 6) : null, 80);

    private CheckBox Flag(string name)
    {
        var box = new CheckBox();
        void Refresh() => box.IsChecked = RuleNumber(_rules.Get(name)) != 0;
        Refresh();
        _refresh.Add(Refresh);
        Hook(box, name);
        box.IsCheckedChanged += (_, _) =>
        {
            if (RuleNumber(_rules.Get(name)) != 0 != (box.IsChecked == true))
                _rules.Set(name, box.IsChecked == true ? "1" : "0");
        };
        return box;
    }

    // One bit of useDiameter: the library's (or the via's) diameter kept on the inner layers.
    private CheckBox DiameterTick(int bit)
    {
        var box = new CheckBox { HorizontalAlignment = HorizontalAlignment.Center };
        int Bits() => (int)RuleNumber(_rules.Get("useDiameter"));
        void Refresh() => box.IsChecked = (Bits() & bit) != 0;
        Refresh();
        _refresh.Add(Refresh);
        Hook(box, bit == 2 ? "useDiameterPads" : "useDiameterVias");
        box.IsCheckedChanged += (_, _) =>
        {
            var bits = box.IsChecked == true ? Bits() | bit : Bits() & ~bit;
            if (bits != Bits())
                _rules.Set("useDiameter", bits.ToString(CultureInfo.InvariantCulture));
        };
        return box;
    }

    // A choice kept as a number: -1 for the first item, then 0, 1, 2.
    private ComboBox Choice(string name, string[] items)
    {
        var box = new ComboBox { ItemsSource = items, MinWidth = 200 };
        var picture = _picture;
        void Refresh() => box.SelectedIndex = Math.Clamp((int)RuleNumber(_rules.Get(name)) + 1, 0, items.Length - 1);
        Refresh();
        _refresh.Add(Refresh);
        Hook(box, name);
        box.SelectionChanged += (_, _) =>
        {
            if ((int)RuleNumber(_rules.Get(name)) != box.SelectedIndex - 1)
                _rules.Set(name, (box.SelectedIndex - 1).ToString(CultureInfo.InvariantCulture));
            picture?.Show(name, _rules);
        };
        return box;
    }

    // The layer stack: a picture of it, each layer and insulation with its thickness, the setup and the total.
    private Control LayersPage()
    {
        var picture = new RuleIllustration { VerticalAlignment = VerticalAlignment.Top };
        picture.Show("stack", _rules);
        var table = new Grid { ColumnDefinitions = new ColumnDefinitions("70,110,110"), HorizontalAlignment = HorizontalAlignment.Left };
        var total = new TextBlock { Margin = new Thickness(0, 4, 0, 0) };
        var setup = new TextBox { Width = 300, HorizontalAlignment = HorizontalAlignment.Left };

        void Fill()
        {
            table.Children.Clear();
            table.RowDefinitions.Clear();
            var stack = _rules.Stack();
            table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            string[] headings = ["Layer", "Material", "Thickness"];
            for (var c = 0; c < 3; c++)
            {
                var heading = new TextBlock { Text = headings[c], Foreground = Brushes.DimGray, Margin = new Thickness(0, 0, 0, 2) };
                Grid.SetColumn(heading, c);
                table.Children.Add(heading);
            }
            foreach (var (slice, r) in stack.Select((s, i) => (s, i + 1)))
            {
                table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var layer = new TextBlock { Text = slice.Kind == DesignRules.StackKind.Copper ? slice.Layer.ToString(CultureInfo.InvariantCulture) : "", VerticalAlignment = VerticalAlignment.Center };
                var material = new TextBlock
                {
                    Text = slice.Kind switch { DesignRules.StackKind.Copper => "Copper", DesignRules.StackKind.Core => "Core", _ => "Prepreg" },
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var thickness = new TextBox { Width = 100, Text = Format(slice.Thickness) + "mm", Margin = new Thickness(0, 1, 0, 1) };
                thickness.LostFocus += (_, _) =>
                {
                    // Only a changed thickness is written, so the others keep their unit as the file has it.
                    if (ParseLength(thickness.Text?.Trim() ?? "") is { } value)
                    {
                        if (Math.Abs(DesignRules.ParseLength(value) - slice.Thickness) > 1e-9)
                            _rules.SetThickness(slice, value);
                    }
                    else
                        _status.Text = $"\"{thickness.Text}\" is not a valid thickness.";
                    Fill();
                };
                foreach (var (cell, c) in new Control[] { layer, material, thickness }.Select((x, i) => (x, i)))
                {
                    Grid.SetRow(cell, r);
                    Grid.SetColumn(cell, c);
                    table.Children.Add(cell);
                }
            }
            setup.Text = _rules.Get("layerSetup");
            total.Text = $"Board thickness: {Format(_rules.TotalThickness)} mm";
            picture.Refresh();
        }
        setup.LostFocus += (_, _) =>
        {
            var text = setup.Text?.Trim() ?? "";
            if (text.Length > 0 && text != _rules.Get("layerSetup"))
                _rules.Set("layerSetup", text);
            Fill();
        };
        Fill();
        _refresh.Add(Fill);

        var fields = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                table,
                Row("Setup", setup),
                total,
            },
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("210,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), Margin = new Thickness(4, 10, 4, 4) };
        grid.Children.Add(picture);
        Grid.SetColumn(fields, 1);
        grid.Children.Add(fields);
        var help = new StackPanel
        {
            Spacing = 4, Margin = new Thickness(0, 12, 0, 0),
            Children =
            {
                new Border { Height = 1, Background = Brushes.Silver, Margin = new Thickness(0, 0, 0, 4) },
                Note("The setup lists the copper layers from top to bottom, joined by cores (*) or prepregs (+): (1*16) is two layers, (1+2*15+16) four."),
                Note("Thicknesses are those of the copper and of the insulation between the layers, in the order the setup gives them."),
            },
        };
        Grid.SetRow(help, 1);
        Grid.SetColumnSpan(help, 2);
        grid.Children.Add(help);
        return new ScrollViewer { Content = grid };
    }

    private Control FilePage()
    {
        var name = new TextBox { Text = _rules.Name, Width = 360, HorizontalAlignment = HorizontalAlignment.Left };
        name.LostFocus += (_, _) => _rules.Name = name.Text?.Trim() ?? "";
        var description = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 220, Text = Description() };
        description.LostFocus += (_, _) =>
        {
            var text = description.Text ?? "";
            if (text == Description())
                return;
            if (text.Length == 0)
                _rules.Descriptions.Remove("en");
            else
                _rules.Descriptions["en"] = text;
        };
        _refresh.Add(() =>
        {
            name.Text = _rules.Name;
            description.Text = Description();
        });
        var load = new Button { Content = "Load...", MinWidth = 90 };
        var save = new Button { Content = "Save as...", MinWidth = 90 };
        load.Click += async (_, _) => await LoadAsync();
        save.Click += async (_, _) => await SaveAsync();
        return Page(
            Row("Name", name),
            new TextBlock { Text = "Description", Margin = new Thickness(0, 6, 0, 0) },
            description,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0), Children = { load, save } },
            Note("Loading a rules file replaces all rules; Cancel still leaves the board's rules as they were."));
    }

    private string Description() => _rules.Descriptions.GetValueOrDefault("en") ?? _rules.Descriptions.Values.FirstOrDefault() ?? "";

    private static readonly FilePickerFileType RulesFile = new("Eagle design rules") { Patterns = ["*.dru"] };

    private async Task LoadAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Load design rules", FileTypeFilter = [RulesFile] });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path)
            return;
        try
        {
            var loaded = DesignRules.ReadDru(await File.ReadAllTextAsync(path), Path.GetFileNameWithoutExtension(path));
            _rules.CopyFrom(loaded);
            foreach (var refresh in _refresh)
                refresh();
            foreach (var picture in _focused.Keys)
                picture.Refresh();
            _status.Text = $"Loaded {Path.GetFileName(path)}.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _status.Text = $"Could not read the design rules file: {e.Message}";
        }
    }

    private async Task SaveAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the design rules",
            SuggestedFileName = (_rules.Name.Length > 0 ? _rules.Name : "rules") + ".dru",
            DefaultExtension = "dru",
            FileTypeChoices = [RulesFile],
        });
        if (file?.TryGetLocalPath() is not { } path)
            return;
        try
        {
            await File.WriteAllTextAsync(path, _rules.ToDru());
            _status.Text = $"Saved {Path.GetFileName(path)}.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _status.Text = $"Could not save the rules: {e.Message}";
        }
    }

    private static double RuleNumber(string text) =>
        double.TryParse(text.Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static string Format(double value, int decimals = 4) => Math.Round(value, decimals).ToString("0.######", CultureInfo.InvariantCulture);
}
