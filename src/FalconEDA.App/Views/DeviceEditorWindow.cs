using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FalconEDA.App.Controls;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.App.Views;

/// <summary>
/// The device editor, as Eagle's: the gates (symbols) of a device set on the left, its package variants on the
/// right with the package shown, prefix and value at the top. Connect links pins to pads, Technologies holds the
/// technologies and their attributes. Every change goes into the library at once and can be undone.
/// </summary>
public sealed class DeviceEditorWindow : Window
{
    private readonly LibraryDocument _document;
    private readonly string _name;
    private readonly Action _changed;
    private DeviceSetInfo _info;
    private Library _library;

    private readonly EditorCanvas _gatePreview = new();
    private readonly EditorCanvas _packagePreview = new();
    private readonly ListBox _gates = LibraryEditorStyles.Compact(new ListBox { Height = 120 });
    private readonly ListBox _variants = LibraryEditorStyles.Compact(new ListBox());
    private readonly TextBox _prefix = new() { Width = 80 };
    private readonly CheckBox _value = new() { Content = "Value On (typed in the schematic)" };
    private readonly NumericUpDown _swapLevel = new() { Minimum = 0, Maximum = 255, Increment = 1, FormatString = "0", Width = 60, ShowButtonSpinner = false };
    private readonly ComboBox _addLevel = new() { ItemsSource = LibraryDocument.AddLevels, Width = 110 };
    private readonly NumericUpDown _gateX = new() { Increment = 2.54m, FormatString = "0.###", Width = 70, ShowButtonSpinner = false };
    private readonly NumericUpDown _gateY = new() { Increment = 2.54m, FormatString = "0.###", Width = 70, ShowButtonSpinner = false };
    private readonly TextBlock _status = new() { Margin = new Thickness(8, 4), TextWrapping = TextWrapping.Wrap };
    private bool _filling;

    public DeviceEditorWindow(LibraryDocument document, string deviceSet, Action changed)
    {
        _document = document;
        _name = deviceSet;
        _changed = changed;
        _info = document.DeviceSet(deviceSet);
        _library = document.Read();
        Width = 1250;
        Height = 820;
        WindowSizing.FitToScreen(this, compact: true);

        _gates.SelectionChanged += (_, _) => ShowGate();
        _variants.SelectionChanged += (_, _) => ShowVariant();
        _variants.DoubleTapped += async (_, _) => await ConnectAsync();
        _prefix.LostFocus += (_, _) => Change(() => _document.SetPrefix(_name, _prefix.Text ?? ""), "Prefix changed");
        _value.IsCheckedChanged += (_, _) =>
        {
            if (!_filling)
                Change(() => _document.SetUserValue(_name, _value.IsChecked == true), _value.IsChecked == true ? "Value On" : "Value Off");
        };
        _swapLevel.ValueChanged += (_, _) => ChangeGate(swap: (int)(_swapLevel.Value ?? 0));
        _addLevel.SelectionChanged += (_, _) => ChangeGate(add: _addLevel.SelectedItem as string);
        _gateX.ValueChanged += (_, _) => ChangeGate(x: (double)(_gateX.Value ?? 0));
        _gateY.ValueChanged += (_, _) => ChangeGate(y: (double)(_gateY.Value ?? 0));

        Content = BuildLayout();
        KeyDown += OnKeyDown;
        Fill();
    }

    private Control BuildLayout()
    {
        Button Button(string text, string tip, Func<Task> action)
        {
            var button = new Button { Content = text, Padding = new Thickness(10, 4) };
            ToolTip.SetTip(button, tip);
            button.Click += async (_, _) => await action();
            return button;
        }
        static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };
        static TextBlock Header(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 4, 0, 4) };

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(8, 6) };
        toolbar.Children.Add(Button("Save", "Save the library (Ctrl+S)", SaveAsync));
        toolbar.Children.Add(Button("Undo", "Undo (Ctrl+Z)", () => { Step(_document.Undo(), "Undone"); return Task.CompletedTask; }));
        toolbar.Children.Add(Button("Redo", "Redo (Ctrl+Y)", () => { Step(_document.Redo(), "Redone"); return Task.CompletedTask; }));
        toolbar.Children.Add(Button("Run ULP...", "Run a User Language program on this device (deviceset(D) and library(L) in it)", async () =>
        {
            if (await FalconEDA.App.Services.LibraryUlp.PickAndRunAsync(this, () => FalconEDA.App.Services.LibraryUlp.ForDeviceSet(_document, _name),
                    FalconEDA.App.Services.LibraryUlp.NoCommands, text => _status.Text = text) is { } said)
                _status.Text = said;
        }));
        toolbar.Children.Add(new Border { Width = 1, Background = Brushes.LightGray, Margin = new Thickness(4, 2) });
        toolbar.Children.Add(Label("Prefix:"));
        toolbar.Children.Add(_prefix);
        toolbar.Children.Add(_value);
        toolbar.Children.Add(Button("Description...", "Description of the device (HTML allowed)", DescribeAsync));

        // Left: gates.
        var gateButtons = new WrapPanel { Margin = new Thickness(0, 4) };
        foreach (var b in new[]
        {
            Button("Add gate...", "Add a symbol as a new gate (ADD)", AddGateAsync),
            Button("Rename...", "Rename the gate (NAME)", RenameGateAsync),
            Button("Remove", "Remove the gate and its connections", RemoveGateAsync),
            Button("Edit symbol", "Open the gate's symbol in the symbol editor", () => { EditSymbol(); return Task.CompletedTask; }),
        })
        {
            b.Margin = new Thickness(0, 0, 6, 4);
            gateButtons.Children.Add(b);
        }
        var gateFields = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        gateFields.Children.Add(Label("Swaplevel"));
        gateFields.Children.Add(_swapLevel);
        gateFields.Children.Add(Label("Addlevel"));
        gateFields.Children.Add(_addLevel);
        gateFields.Children.Add(Label("X mm"));
        gateFields.Children.Add(_gateX);
        gateFields.Children.Add(Label("Y mm"));
        gateFields.Children.Add(_gateY);
        ToolTip.SetTip(_addLevel, "next: added in turn; must: always placed; can and request: only with INVOKE (power gates); always: placed with the part");
        ToolTip.SetTip(_swapLevel, "Gates with the same swap level above 0 can be swapped");

        var left = new DockPanel();
        var leftTop = new StackPanel();
        leftTop.Children.Add(Header("Gates"));
        DockPanel.SetDock(leftTop, Dock.Top);
        var leftBottom = new StackPanel { Spacing = 4 };
        leftBottom.Children.Add(new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Child = _gates });
        leftBottom.Children.Add(gateButtons);
        leftBottom.Children.Add(gateFields);
        DockPanel.SetDock(leftBottom, Dock.Bottom);
        left.Children.Add(leftTop);
        left.Children.Add(leftBottom);
        left.Children.Add(new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = _gatePreview, Margin = new Thickness(0, 0, 0, 6) });

        // Right: package variants.
        var variantButtons = new WrapPanel { Margin = new Thickness(0, 4) };
        foreach (var b in new[]
        {
            Button("New...", "A package variant with another package (PACKAGE)", NewVariantAsync),
            Button("Rename...", "Rename the variant", RenameVariantAsync),
            Button("Delete", "Delete the variant", DeleteVariantAsync),
            Button("Connect...", "Connect pins to pads (CONNECT)", ConnectAsync),
            Button("Technologies...", "Technologies and their attributes (VAL, MNF, REF...)", TechnologiesAsync),
            Button("Edit package", "Open the variant's package in the package editor", () => { EditPackage(); return Task.CompletedTask; }),
        })
        {
            b.Margin = new Thickness(0, 0, 6, 4);
            variantButtons.Children.Add(b);
        }
        var right = new DockPanel();
        var rightTop = new StackPanel();
        rightTop.Children.Add(Header("Package variants"));
        rightTop.Children.Add(new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Child = _variants, Height = 190 });
        rightTop.Children.Add(variantButtons);
        DockPanel.SetDock(rightTop, Dock.Top);
        right.Children.Add(rightTop);
        right.Children.Add(new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = _packagePreview });

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 12, Margin = new Thickness(8, 0, 8, 0) };
        Grid.SetColumn(right, 1);
        body.Children.Add(left);
        body.Children.Add(right);

        var root = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(toolbar);
        root.Children.Add(_status);
        root.Children.Add(body);
        return root;
    }

    private void Status(string text) => _status.Text = text;

    // Every layer shows, except the pin information of layer 93.
    private IReadOnlyList<Layer> Layers() => _document.Layers().Select(l => { l.Visible = l.Number != 93; return l; }).ToList();

    /// <summary>Reads the device set again and shows it, keeping the selected gate and variant.</summary>
    private void Fill()
    {
        _filling = true;
        try
        {
            _info = _document.DeviceSet(_name);
            // The variants in name order (R0402 before R0603, 2 before 10), whatever their order in the file.
            _info = _info with { Variants = _info.Variants.OrderBy(v => v.Name, NaturalOrder.Instance).ToList() };
            _library = _document.Read();
            Title = $"FalconEDA device {_name} - {_document.Name}{(_document.IsModified ? " *" : "")}";
            _prefix.Text = _info.Prefix;
            _value.IsChecked = _info.UserValue;

            var gate = (_gates.SelectedItem as string)?.Split(' ')[0];
            _gates.ItemsSource = _info.Gates.Select(g => $"{g.Name}  ({g.Symbol})").ToList();
            _gates.SelectedIndex = Math.Max(0, _info.Gates.ToList().FindIndex(g => g.Name == gate));

            var variant = _variants.SelectedIndex >= 0 && _variants.SelectedIndex < _variantNames.Count ? _variantNames[_variantNames.Count > 0 ? _variants.SelectedIndex : 0] : null;
            _variantNames = _info.Variants.Select(v => v.Name).ToList();
            _variants.ItemsSource = _info.Variants.Select(Describe).ToList();
            _variants.SelectedIndex = Math.Max(0, _variantNames.IndexOf(variant ?? ""));

            var placed = _info.Gates.Where(g => _library.Symbols.ContainsKey(g.Symbol))
                .Select(g => (_library.Symbols[g.Symbol], new FalconEDA.Core.Point(g.X, g.Y), g.Name)).ToList();
            _gatePreview.ShowPreview(placed.Count == 0 ? null : SheetView.OfGates(placed), Layers());
        }
        finally
        {
            _filling = false;
        }
        ShowGate();
        ShowVariant();
    }

    private List<string> _variantNames = [];

    // "R0402  (R0402)  3 technologies", with a warning while pins are not all connected, as Eagle's yellow mark.
    private string Describe(VariantInfo variant)
    {
        var pins = AllPins().Count;
        var connected = variant.Connects.Count;
        var name = variant.Name.Length == 0 ? "''" : variant.Name;
        var warning = variant.Package.Length > 0 && connected < pins ? $"   ⚠ {pins - connected} pin(s) not connected" : "";
        return $"{name}   ({(variant.Package.Length == 0 ? "no package" : variant.Package)})   {variant.Technologies.Count} technolog{(variant.Technologies.Count == 1 ? "y" : "ies")}{warning}";
    }

    private List<(string Gate, string Pin)> AllPins() =>
        _info.Gates.SelectMany(g => _library.Symbols.TryGetValue(g.Symbol, out var s) ? s.Pins.Select(p => (g.Name, p.Name)) : []).ToList();

    private GateInfo? SelectedGate => _gates.SelectedIndex >= 0 && _gates.SelectedIndex < _info.Gates.Count ? _info.Gates[_gates.SelectedIndex] : null;

    private VariantInfo? SelectedVariant => _variants.SelectedIndex >= 0 && _variants.SelectedIndex < _info.Variants.Count ? _info.Variants[_variants.SelectedIndex] : null;

    private void ShowGate()
    {
        _filling = true;
        try
        {
            var gate = SelectedGate;
            foreach (var control in new Control[] { _swapLevel, _addLevel, _gateX, _gateY })
                control.IsEnabled = gate is not null;
            if (gate is null)
                return;
            _swapLevel.Value = gate.SwapLevel;
            _addLevel.SelectedItem = gate.AddLevel;
            _gateX.Value = (decimal)gate.X;
            _gateY.Value = (decimal)gate.Y;
        }
        finally
        {
            _filling = false;
        }
    }

    private void ShowVariant()
    {
        var variant = SelectedVariant;
        _packagePreview.ShowPreview(variant is not null && _library.Packages.TryGetValue(variant.Package, out var package)
            ? SheetView.OfGraphics(package.Drawing(names: true))
            : null, Layers());
    }

    private void Change(Action change, string done)
    {
        if (_filling)
            return;
        try
        {
            change();
            Status(done);
        }
        catch (InvalidOperationException ex)
        {
            Status(ex.Message);
        }
        Fill();
        _changed();
    }

    private void ChangeGate(double? x = null, double? y = null, int? swap = null, string? add = null)
    {
        if (_filling || SelectedGate is not { } gate)
            return;
        Change(() => _document.ChangeGate(_name, gate.Name, x, y, swap, add), $"Gate {gate.Name} changed");
    }

    private void Step(bool done, string text)
    {
        Status(done ? text : text == "Undone" ? "Nothing to undo" : "Nothing to redo");
        Fill();
        _changed();
    }

    // ---- Gates ----

    private async Task AddGateAsync()
    {
        var symbols = _document.Names(LibraryKind.Symbol).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        if (symbols.Count == 0)
        {
            Status("The library has no symbols yet: make one first (Symbols column, New symbol...).");
            return;
        }
        var symbol = await new ChooseDialog("Add gate", "Symbol for the new gate:", symbols).ShowDialog<string?>(this);
        if (symbol is null)
            return;
        Change(() => _document.AddGate(_name, symbol), $"Gate with {symbol} added");
    }

    private async Task RenameGateAsync()
    {
        if (SelectedGate is not { } gate)
            return;
        var answer = await new InputDialog("Rename gate", $"New name of gate {gate.Name} (A, B, P...):", gate.Name).ShowDialog<InputResult?>(this);
        if (answer is { Text.Length: > 0 })
            Change(() => _document.RenameGate(_name, gate.Name, answer.Text), $"Gate {gate.Name} renamed to {answer.Text}");
    }

    private async Task RemoveGateAsync()
    {
        if (SelectedGate is not { } gate)
            return;
        if (await new ConfirmDialog("Remove gate", $"Remove gate {gate.Name} and its connections?", "Remove").ShowDialog<bool>(this))
            Change(() => _document.RemoveGate(_name, gate.Name), $"Gate {gate.Name} removed");
    }

    private void EditSymbol()
    {
        if (SelectedGate is { } gate)
            new SymbolEditorWindow(_document, LibraryKind.Symbol, gate.Symbol, () => { Fill(); _changed(); }).Show();
    }

    // ---- Variants ----

    private async Task NewVariantAsync()
    {
        var packages = _document.Names(LibraryKind.Package).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        if (packages.Count == 0)
        {
            Status("The library has no packages yet: make one first (Packages column, New package...).");
            return;
        }
        var package = await new ChooseDialog("New package variant", "Package:", packages).ShowDialog<string?>(this);
        if (package is null)
            return;
        var name = _info.Variants.Count == 0 ? "" : package;
        var answer = await new InputDialog("New package variant", "Name of the variant (it is added to the device name, e.g. R-EU_ + R0402):", name).ShowDialog<InputResult?>(this);
        if (answer is null)
            return;
        Change(() => _document.AddVariant(_name, package, answer.Text), $"Variant '{answer.Text}' with {package} added; connect its pins next");
    }

    private async Task RenameVariantAsync()
    {
        if (SelectedVariant is not { } variant)
            return;
        var answer = await new InputDialog("Rename variant", "New name of the variant:", variant.Name).ShowDialog<InputResult?>(this);
        if (answer is not null)
            Change(() => _document.RenameVariant(_name, variant.Name, answer.Text), "Variant renamed");
    }

    private async Task DeleteVariantAsync()
    {
        if (SelectedVariant is not { } variant)
            return;
        if (await new ConfirmDialog("Delete variant", $"Delete the package variant '{variant.Name}'?", "Delete").ShowDialog<bool>(this))
            Change(() => _document.RemoveVariant(_name, variant.Name), "Variant deleted");
    }

    private void EditPackage()
    {
        if (SelectedVariant is { Package.Length: > 0 } variant)
            new SymbolEditorWindow(_document, LibraryKind.Package, variant.Package, () => { Fill(); _changed(); }).Show();
    }

    private async Task ConnectAsync()
    {
        if (SelectedVariant is not { } variant)
            return;
        if (!_library.Packages.TryGetValue(variant.Package, out var package))
        {
            Status("This variant has no package to connect to.");
            return;
        }
        var pads = package.Pads.Select(p => p.Name).Concat(package.Smds.Select(s => s.Name)).ToList();
        var others = _info.Variants.Where(v => v != variant).ToList();
        var result = await new ConnectDialog(AllPins(), pads, variant.Connects, others, _library.Symbols).ShowDialog<IReadOnlyList<ConnectInfo>?>(this);
        if (result is not null)
            Change(() => _document.SetConnects(_name, variant.Name, result), $"Connections of '{variant.Name}' set: {result.Count} pin(s)");
    }

    private async Task TechnologiesAsync()
    {
        if (SelectedVariant is not { } variant)
            return;
        await new TechnologiesDialog(_document, _name, variant.Name).ShowDialog(this);
        Fill();
        _changed();
    }

    private async Task DescribeAsync()
    {
        var text = await new TextDialog($"Description of {_name}", "Description (HTML allowed):", _document.Description(LibraryKind.DeviceSet, _name)).ShowDialog<string?>(this);
        if (text is not null)
            Change(() => _document.SetDescription(LibraryKind.DeviceSet, _name, text), "Description changed");
    }

    private async Task SaveAsync()
    {
        if (_document.Path is null)
        {
            Status("The library has no file yet: save it from the library window (Save as).");
            return;
        }
        _document.Save();
        Status($"Saved {_document.Path}");
        Fill();
        _changed();
        await Task.CompletedTask;
    }

    private async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox)
            return;
        switch (e.KeyModifiers, e.Key)
        {
            case (KeyModifiers.Control, Key.Z):
                Step(_document.Undo(), "Undone");
                break;
            case (KeyModifiers.Control, Key.Y):
                Step(_document.Redo(), "Redone");
                break;
            case (KeyModifiers.Control, Key.S):
                await SaveAsync();
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}

/// <summary>
/// CONNECT: which pad(s) each pin goes to. Pick a pin and one or more pads and press Connect; Disconnect takes a
/// connection back. By name connects pins to pads of the same name; Copy from takes another variant's connections.
/// Returns the connections, or null when cancelled.
/// </summary>
public sealed class ConnectDialog : Window
{
    private readonly List<ConnectInfo> _connects;
    private readonly IReadOnlyList<(string Gate, string Pin)> _pins;
    private readonly IReadOnlyList<string> _pads;
    private readonly ListBox _pinList = LibraryEditorStyles.Compact(new ListBox());
    private readonly ListBox _padList = LibraryEditorStyles.Compact(new ListBox { SelectionMode = SelectionMode.Multiple });
    private readonly ListBox _connectList = LibraryEditorStyles.Compact(new ListBox());
    private readonly TextBlock _summary = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly bool _oneGate;

    public ConnectDialog(IReadOnlyList<(string Gate, string Pin)> pins, IReadOnlyList<string> pads, IReadOnlyList<ConnectInfo> connects, IReadOnlyList<VariantInfo> others,
        IReadOnlyDictionary<string, Symbol>? symbols = null)
    {
        Title = "Connect";
        Width = 900;
        Height = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _pins = pins;
        _pads = pads;
        _oneGate = pins.Select(p => p.Gate).Distinct().Count() <= 1;
        _connects = connects.Where(c => pins.Contains((c.Gate, c.Pin))).ToList();

        Button Make(string text, Action action)
        {
            var b = new Button { Content = text, MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center };
            b.Click += (_, _) => { action(); Fill(); };
            return b;
        }
        var middle = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        middle.Children.Add(Make("Connect →", Connect));
        middle.Children.Add(Make("← Disconnect", Disconnect));
        middle.Children.Add(Make("By name", ByName));
        ToolTip.SetTip(middle.Children[2], "Connect each free pin to the free pad of the same name (pin 1 to pad 1)");
        var fromPinout = new Button { Content = "From pinout...", MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center };
        ToolTip.SetTip(fromPinout, "Connect pins to pads by a datasheet's pinout picture: each pin name to the pad with its number");
        fromPinout.Click += async (_, _) =>
        {
            var pinout = await new PinoutWindow("Connect").ShowDialog<IReadOnlyList<PinoutPin>?>(this);
            if (pinout is null)
                return;
            FromPinout(pinout);
            Fill();
        };
        middle.Children.Add(fromPinout);
        _pinList.DoubleTapped += (_, _) => { Connect(); Fill(); };
        _connectList.DoubleTapped += (_, _) => { Disconnect(); Fill(); };

        var copy = new ComboBox { ItemsSource = others.Select(o => o.Name.Length == 0 ? "''" : o.Name).ToList(), PlaceholderText = "Copy from...", MinWidth = 160, IsEnabled = others.Count > 0 };
        copy.SelectionChanged += (_, _) =>
        {
            if (copy.SelectedIndex < 0)
                return;
            _connects.Clear();
            _connects.AddRange(others[copy.SelectedIndex].Connects.Where(c => pins.Contains((c.Gate, c.Pin)) && c.Pads.Split(' ').All(pads.Contains)));
            Fill();
        };

        var ok = new Button { Content = "OK", MinWidth = 90 };
        ok.Click += (_, _) => Close((IReadOnlyList<ConnectInfo>)_connects);
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(copy);
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        Control Column(string title, ListBox list)
        {
            var panel = new DockPanel();
            var header = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
            DockPanel.SetDock(header, Dock.Top);
            panel.Children.Add(header);
            panel.Children.Add(new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Child = list });
            return panel;
        }
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,Auto,2*"), ColumnSpacing = 10 };
        var pinColumn = Column("Pin", _pinList);
        var padColumn = Column("Pad (several: Ctrl+click)", _padList);
        var connectColumn = Column("Connected", _connectList);
        Grid.SetColumn(padColumn, 1);
        Grid.SetColumn(middle, 2);
        Grid.SetColumn(connectColumn, 3);
        grid.Children.Add(pinColumn);
        grid.Children.Add(padColumn);
        grid.Children.Add(middle);
        grid.Children.Add(connectColumn);

        var root = new DockPanel { Margin = new Thickness(12) };
        var bottom = new StackPanel { Spacing = 8 };
        bottom.Children.Add(_summary);
        bottom.Children.Add(buttons);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        root.Children.Add(grid);
        Content = root;
        Fill();
    }

    private string PinText((string Gate, string Pin) pin) => _oneGate ? pin.Pin : $"{pin.Gate}.{pin.Pin}";

    private List<(string Gate, string Pin)> FreePins() => _pins.Where(p => !_connects.Any(c => c.Gate == p.Gate && c.Pin == p.Pin)).ToList();

    private List<string> FreePads()
    {
        var used = _connects.SelectMany(c => c.Pads.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToHashSet();
        return _pads.Where(p => !used.Contains(p)).ToList();
    }

    private void Fill()
    {
        _pinList.ItemsSource = FreePins().Select(PinText).ToList();
        _padList.ItemsSource = FreePads().OrderBy(p => p, NaturalOrder.Instance).ToList();
        _connectList.ItemsSource = _connects.Select(c => $"{PinText((c.Gate, c.Pin))}   →   {c.Pads}").ToList();
        var free = FreePins().Count;
        _summary.Text = free == 0 ? "All pins are connected." : $"{free} pin(s) not connected yet; {FreePads().Count} pad(s) free.";
    }

    private void Connect()
    {
        var pins = FreePins();
        var pads = _padList.SelectedItems?.OfType<string>().ToList() ?? [];
        if (_pinList.SelectedIndex < 0 || _pinList.SelectedIndex >= pins.Count || pads.Count == 0)
            return;
        var pin = pins[_pinList.SelectedIndex];
        _connects.Add(new ConnectInfo(pin.Gate, pin.Pin, string.Join(" ", pads.OrderBy(p => p, NaturalOrder.Instance))));
    }

    private void Disconnect()
    {
        if (_connectList.SelectedIndex >= 0 && _connectList.SelectedIndex < _connects.Count)
            _connects.RemoveAt(_connectList.SelectedIndex);
    }

    // Each pin name of the pinout (VSS@1, VSS@2 for repeated names, as the symbol has them) to the pad with its number.
    private void FromPinout(IReadOnlyList<PinoutPin> pinout)
    {
        foreach (var (entry, name) in Pinout.UniqueNames(pinout))
        {
            var pin = FreePins().FirstOrDefault(p => p.Pin == name) is { Gate: not null } exact ? exact
                : FreePins().FirstOrDefault(p => p.Pin.Split('@')[0] == entry.Name);
            if (pin.Gate is null || !FreePads().Contains(entry.Number))
                continue;
            _connects.Add(new ConnectInfo(pin.Gate, pin.Pin, entry.Number));
        }
    }

    private void ByName()
    {
        foreach (var pin in FreePins())
        {
            var name = pin.Pin.Split('@')[0];
            if (FreePads().FirstOrDefault(p => p.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } pad)
                _connects.Add(new ConnectInfo(pin.Gate, pin.Pin, pad));
        }
    }
}

/// <summary>
/// TECHNOLOGY: the technologies of a package variant and the attributes of each (VAL, MNF, REF...). New and Delete
/// act on all variants unless "only this variant" is ticked. Attribute changes are kept when another technology
/// is chosen or the window is closed.
/// </summary>
public sealed class TechnologiesDialog : Window
{
    private readonly LibraryDocument _document;
    private readonly string _deviceSet;
    private readonly string _variant;
    private readonly ListBox _technologies = LibraryEditorStyles.Compact(new ListBox());
    private readonly StackPanel _attributes = new() { Spacing = 4 };
    private readonly CheckBox _onlyThis = new() { Content = "Only this package variant" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly List<(TextBox Name, TextBox Value, CheckBox Constant)> _rows = new();
    private string? _shown;

    public TechnologiesDialog(LibraryDocument document, string deviceSet, string variant)
    {
        _document = document;
        _deviceSet = deviceSet;
        _variant = variant;
        Title = $"Technologies of {deviceSet} '{variant}'";
        Width = 900;
        Height = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _technologies.SelectionChanged += (_, _) =>
        {
            Keep();
            ShowAttributes();
        };
        Button Make(string text, Func<Task> action)
        {
            var b = new Button { Content = text, MinWidth = 90 };
            b.Click += async (_, _) => await action();
            return b;
        }
        var techButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        techButtons.Children.Add(Make("New...", NewAsync));
        techButtons.Children.Add(Make("Delete", DeleteAsync));
        var left = new DockPanel { Width = 280 };
        var leftBottom = new StackPanel();
        leftBottom.Children.Add(techButtons);
        leftBottom.Children.Add(_onlyThis);
        DockPanel.SetDock(leftBottom, Dock.Bottom);
        var leftHeader = new TextBlock { Text = "Technologies", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(leftHeader, Dock.Top);
        left.Children.Add(leftHeader);
        left.Children.Add(leftBottom);
        left.Children.Add(new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Child = _technologies });

        var add = Make("New attribute", () => { AddRow("", "", false); return Task.CompletedTask; });
        // The attributes set in Options, Settings that this technology does not have yet, with empty values.
        var defaults = Make("Default attributes", () =>
        {
            var names = new FalconEDA.App.Services.AppSettings().Editor.DefaultAttributeNames();
            try
            {
                names = FalconEDA.App.Services.AppSettings.Load().Editor.DefaultAttributeNames();
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
            }
            var have = _rows.Select(r => (r.Name.Text ?? "").Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var missing = names.Where(n => !have.Contains(n)).ToList();
            foreach (var name in missing)
                AddRow(name, "", false);
            _status.Text = missing.Count == 0 ? "The technology has all the default attributes already." : $"Added {string.Join(", ", missing)}.";
            return Task.CompletedTask;
        });
        ToolTip.SetTip(defaults, "Adds the attributes set in Options, Settings (Default attributes) that this technology does not have yet");
        var attributeButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        attributeButtons.Children.Add(add);
        attributeButtons.Children.Add(defaults);
        var right = new DockPanel { Margin = new Thickness(12, 0, 0, 0) };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("160,*,90,Auto"), ColumnSpacing = 6, Margin = new Thickness(0, 0, 0, 4) };
        header.Children.Add(new TextBlock { Text = "Attribute", FontWeight = FontWeight.SemiBold });
        var valueHeader = new TextBlock { Text = "Value", FontWeight = FontWeight.SemiBold };
        Grid.SetColumn(valueHeader, 1);
        header.Children.Add(valueHeader);
        var constantHeader = new TextBlock { Text = "Constant", FontWeight = FontWeight.SemiBold };
        ToolTip.SetTip(constantHeader, "A constant attribute cannot be changed in the schematic");
        Grid.SetColumn(constantHeader, 2);
        header.Children.Add(constantHeader);
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(attributeButtons, Dock.Bottom);
        right.Children.Add(header);
        right.Children.Add(attributeButtons);
        right.Children.Add(new ScrollViewer { Content = _attributes });

        var close = new Button { Content = "Close", MinWidth = 90, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => Close();
        var bottom = new StackPanel();
        bottom.Children.Add(_status);
        bottom.Children.Add(close);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        DockPanel.SetDock(left, Dock.Left);
        root.Children.Add(bottom);
        root.Children.Add(left);
        root.Children.Add(right);
        Content = root;
        Closing += (_, _) => Keep();
        Fill(null);
    }

    private VariantInfo Variant => _document.DeviceSet(_deviceSet).Variants.First(v => v.Name == _variant);

    private static string Show(string technology) => technology.Length == 0 ? "'' (no technology)" : technology;

    private void Fill(string? select)
    {
        var names = Variant.Technologies.Select(t => t.Name).ToList();
        _technologies.ItemsSource = names.Select(Show).ToList();
        _shown = null;
        _technologies.SelectedIndex = Math.Max(0, select is null ? 0 : names.IndexOf(select));
    }

    private void ShowAttributes()
    {
        var names = Variant.Technologies.ToList();
        _attributes.Children.Clear();
        _rows.Clear();
        if (_technologies.SelectedIndex < 0 || _technologies.SelectedIndex >= names.Count)
            return;
        var technology = names[_technologies.SelectedIndex];
        _shown = technology.Name;
        foreach (var attribute in technology.Attributes)
            AddRow(attribute.Name, attribute.Value, attribute.Constant);
    }

    private void AddRow(string name, string value, bool constant)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("160,*,90,Auto"), ColumnSpacing = 6 };
        var nameBox = new TextBox { Text = name };
        var valueBox = new TextBox { Text = value };
        var constantBox = new CheckBox { IsChecked = constant, HorizontalAlignment = HorizontalAlignment.Center };
        var delete = new Button { Content = "Delete" };
        var entry = (nameBox, valueBox, constantBox);
        delete.Click += (_, _) =>
        {
            _rows.Remove(entry);
            _attributes.Children.Remove(row);
        };
        Grid.SetColumn(valueBox, 1);
        Grid.SetColumn(constantBox, 2);
        Grid.SetColumn(delete, 3);
        row.Children.Add(nameBox);
        row.Children.Add(valueBox);
        row.Children.Add(constantBox);
        row.Children.Add(delete);
        _rows.Add(entry);
        _attributes.Children.Add(row);
    }

    // Writes the shown technology's attributes into the library (nothing when unchanged).
    private void Keep()
    {
        if (_shown is null)
            return;
        var attributes = _rows
            .Select(r => new TechnologyAttribute((r.Name.Text ?? "").Trim().ToUpperInvariant(), r.Value.Text ?? "", r.Constant.IsChecked == true))
            .Where(a => a.Name.Length > 0)
            .ToList();
        try
        {
            _document.SetTechnologyAttributes(_deviceSet, _variant, _shown, attributes);
        }
        catch (InvalidOperationException ex)
        {
            _status.Text = ex.Message;
        }
    }

    private IEnumerable<string>? Scope => _onlyThis.IsChecked == true ? [_variant] : null;

    private async Task NewAsync()
    {
        Keep();
        var answer = await new InputDialog("New technology", "Name of the technology (e.g. 10K_ or LS):", "").ShowDialog<InputResult?>(this);
        if (answer is null)
            return;
        try
        {
            var name = answer.Text.Trim().ToUpperInvariant();
            _document.AddTechnology(_deviceSet, name, Scope);
            _status.Text = $"Technology {Show(name)} added";
        }
        catch (InvalidOperationException ex)
        {
            _status.Text = ex.Message;
        }
        Fill(answer.Text.Trim());
    }

    private async Task DeleteAsync()
    {
        if (_shown is not { } technology)
            return;
        if (!await new ConfirmDialog("Delete technology", $"Delete the technology {Show(technology)}{(_onlyThis.IsChecked == true ? " of this variant" : " of all variants")}?", "Delete").ShowDialog<bool>(this))
            return;
        _shown = null;
        _document.RemoveTechnology(_deviceSet, technology, Scope);
        _status.Text = $"Technology {Show(technology)} deleted";
        Fill(null);
    }
}
