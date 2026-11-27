using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FalconEDA.App.Controls;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.App.Views;

/// <summary>
/// The board: copper on all layers, pads, vias, silkscreen and outline, top and bottom parts, and the airwires of
/// what is not routed yet. The tools move, turn and flip parts, route tracks with vias, and take tracks up again;
/// the ratsnest follows every change. Saving writes only what changed, keeping the old file as .b#1.
/// </summary>
public sealed class BoardWindow : Window
{
    private static readonly int[] TopLayers = [1, 17, 18, 19, 20, 21, 23, 25, 27, 29, 31, 39, 41, 44, 45, 46, 47, 48, 51];
    private static readonly int[] BottomLayers = [16, 17, 18, 19, 20, 22, 24, 26, 28, 30, 32, 40, 42, 44, 45, 46, 47, 48, 52];

    private readonly BoardDocument _document;
    private readonly BoardEditor _editor;
    private readonly EditorCanvas _canvas = new();
    private readonly TextBlock _status = new() { Margin = new Thickness(8, 4), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _message = new() { Margin = new Thickness(8, 4), Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _cursor = new() { Margin = new Thickness(8, 4), MinWidth = 160 };
    private readonly ComboBox _layer = new() { MinWidth = 110 };
    private readonly TextBox _width = new() { Width = 60 };
    private readonly TextBox _drill = new() { Width = 60 };
    private readonly Button _undo;
    private readonly Button _redo;
    private readonly Dictionary<string, ToggleButton> _toolButtons = new();
    private readonly List<Layer> _layers;
    private readonly List<int> _copper;
    private IReadOnlyList<Airwire> _airwires = [];
    private bool _closeConfirmed;

    public BoardWindow(BoardDocument document)
    {
        _document = document;
        _editor = new BoardEditor(document.Board, document.Grid);
        _layers = document.Board.Layers.Where(l => l.Number is >= 1 and <= 52 or >= 100).ToList();
        _copper = document.Board.Layers.Where(l => l.Number is >= 1 and <= 16).Select(l => l.Number).ToList();
        if (_copper.Count == 0)
            _copper.AddRange([1, 16]);
        Width = 1300;
        Height = 860;

        Button Tool(string text, string tip, Action action)
        {
            var button = new Button { Content = text, Padding = new Thickness(7, 4) };
            ToolTip.SetTip(button, tip);
            button.Click += (_, _) => action();
            return button;
        }
        ToggleButton Mode(string text, string tip, Action start)
        {
            var button = new ToggleButton { Content = text, Padding = new Thickness(7, 4) };
            ToolTip.SetTip(button, tip);
            button.Click += (_, _) =>
            {
                if (button.IsChecked == true)
                    start();
                else
                    _editor.Use(null);
            };
            _toolButtons[text] = button;
            return button;
        }
        Border Separator() => new() { Width = 1, Background = Brushes.LightGray, Margin = new Thickness(4, 2) };

        _undo = Tool("Undo", "Undo (Ctrl+Z)", _editor.Undo);
        _redo = Tool("Redo", "Redo (Ctrl+Y)", _editor.Redo);
        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 6) };
        foreach (var control in new Control[]
        {
            Tool("Save", "Save the board (Ctrl+S); the file it replaces is kept as .b#1", Save),
            Separator(), _undo, _redo, Separator(),
            Mode("Move", "MOVE a part: click to carry it, right-click turns it, click to put it down", _editor.StartMove),
            Mode("Rotate", "ROTATE a part a quarter", _editor.StartRotate),
            Mode("Mirror", "MIRROR: put a part on the other side of the board", _editor.StartMirror),
            Separator(),
            Mode("Route", "ROUTE from a pad or track end; right-click places a via and changes side", _editor.StartRoute),
            Mode("Via", "VIA on a track", _editor.StartVia),
            Mode("Delete", "DELETE a track or a via", _editor.StartDelete),
            Mode("Ripup", "RIPUP a track's run back to an airwire", _editor.StartRipup),
            Separator(),
            new TextBlock { Text = "Layer", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0) }, _layer,
            new TextBlock { Text = "Width", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) }, _width,
            new TextBlock { Text = "Drill", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) }, _drill,
            Separator(),
            Tool("Fit", "The whole board (F5)", () => _canvas.FitAll()),
            Tool("+", "Zoom in", () => _canvas.ZoomBy(2)),
            Tool("−", "Zoom out", () => _canvas.ZoomBy(0.5)),
            Separator(),
            Tool("Top", "The top side's layers", () => Show(TopLayers)),
            Tool("Bottom", "The bottom side's layers", () => Show(BottomLayers)),
            Tool("All", "Every layer", () => Show(_layers.Select(l => l.Number).ToArray())),
            Tool("Layers...", "Choose the layers shown (DISPLAY)", async () => await LayersAsync()),
        })
        {
            control.Margin = control is Border ? control.Margin : new Thickness(0, 0, 4, 0);
            toolbar.Children.Add(control);
        }

        _layer.ItemsSource = _copper.Select(n => $"{n} {document.Board.Layers.FirstOrDefault(l => l.Number == n)?.Name}").ToList();
        _layer.SelectedIndex = Math.Max(0, _copper.IndexOf(_editor.Layer));
        _layer.SelectionChanged += (_, _) =>
        {
            if (_layer.SelectedIndex >= 0)
                _editor.Layer = _copper[_layer.SelectedIndex];
        };
        _width.Text = Mm(_editor.Width);
        _drill.Text = Mm(_editor.Drill);
        _width.LostFocus += (_, _) => _width.Text = Mm(_editor.Width = Parse(_width.Text, _editor.Width));
        _drill.LostFocus += (_, _) => _drill.Text = Mm(_editor.Drill = Parse(_drill.Text, _editor.Drill));

        var bottom = new DockPanel();
        DockPanel.SetDock(_cursor, Dock.Right);
        DockPanel.SetDock(_message, Dock.Bottom);
        bottom.Children.Add(_cursor);
        bottom.Children.Add(_message);
        bottom.Children.Add(_status);

        var root = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(toolbar);
        root.Children.Add(bottom);
        root.Children.Add(_canvas);
        Content = root;

        _canvas.PreviewSnap = _editor.Snap;
        _canvas.PreviewCursorMoved += p => _cursor.Text = string.Format(CultureInfo.InvariantCulture, "({0:0.000} {1:0.000}) mm", p.X, p.Y);
        _canvas.PreviewClicked += p =>
        {
            if (_editor.Tool is null)
                Describe(p);
        };
        _editor.Changed += () => Draw(fit: false);
        _editor.Message += text => _message.Text = text;
        KeyDown += OnKeyDown;
        Closing += OnClosing;
        Opened += (_, _) => Draw(fit: true);
        UpdateTitle();
    }

    private static string Mm(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static double Parse(string? text, double fallback) =>
        double.TryParse(text?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : fallback;

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox)
            return;
        switch (e.Key, e.KeyModifiers)
        {
            case (Key.F5, _):
                _canvas.FitAll();
                break;
            case (Key.Escape, _):
                _editor.Tool?.Cancel();
                break;
            case (Key.Z, KeyModifiers.Control):
                _editor.Undo();
                break;
            case (Key.Y, KeyModifiers.Control):
            case (Key.Z, KeyModifiers.Control | KeyModifiers.Shift):
                _editor.Redo();
                break;
            case (Key.S, KeyModifiers.Control):
                Save();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Draw(bool fit)
    {
        var board = _document.Board;
        _airwires = Ratsnest.Build(board);
        _canvas.PreviewTool = _editor.Tool;
        _canvas.ShowPreview(SheetView.OfGraphics(BoardView.Build(board, _airwires)), board.Layers, fit);
        var unrouted = _airwires.Select(a => a.Signal).Distinct().Count();
        _status.Text = $"{board.Elements.Count} parts, {board.Signals.Count} signals: "
            + (_airwires.Count == 0 ? "all routed." : $"{_airwires.Count} connection(s) not routed, in {unrouted} signal(s) ({string.Join(", ", _airwires.Select(a => a.Signal).Distinct().Take(6))}{(unrouted > 6 ? ", ..." : "")}).");

        // The tool buttons, layer and undo follow the editor (a right-click while routing changes the layer).
        var active = _editor.Tool switch
        {
            BoardMoveTool => "Move",
            RouteTool => "Route",
            BoardClickTool click => click.Prompt.Split(':')[0] switch
            {
                "ROTATE" => "Rotate", "MIRROR" => "Mirror", "VIA" => "Via", "DELETE" => "Delete", "RIPUP" => "Ripup", _ => "",
            },
            _ => "",
        };
        foreach (var (name, button) in _toolButtons)
            button.IsChecked = name == active;
        if (_copper.IndexOf(_editor.Layer) is var index and >= 0 && _layer.SelectedIndex != index)
            _layer.SelectedIndex = index;
        _undo.IsEnabled = _editor.CanUndo;
        _redo.IsEnabled = _editor.CanRedo;
        if (_document.IsModified != _editor.IsModified)
        {
            _document.IsModified = _editor.IsModified;
            UpdateTitle();
        }
    }

    private void UpdateTitle() => Title = $"FalconEDA board - {_document.Board.Name}{(_document.IsModified ? " *" : "")}";

    private void Show(IReadOnlyCollection<int> visible)
    {
        foreach (var layer in _layers)
            layer.Visible = visible.Contains(layer.Number);
        Draw(fit: false);
    }

    private async Task LayersAsync()
    {
        var visible = await new LayersDialog(_document.Board.Layers, l => l.Number is >= 1 and <= 52 or >= 100).ShowDialog<List<int>?>(this);
        if (visible is not null)
            Show(visible);
    }

    // A click without a tool: the part there (inside its package's extent), else the signal of the track or via there.
    private void Describe(FalconEDA.Core.Point p)
    {
        var board = _document.Board;
        if (board.ElementAt(p) is { } part)
        {
            var signals = board.Signals.Where(s => s.Contacts.Any(c => c.Element == part.Name)).Select(s => s.Name).Take(8);
            _status.Text = $"{part.Name}  {part.Value}  ({part.Package}, {(part.IsBottom ? "bottom" : "top")}, {part.Rotation})  signals: {string.Join(", ", signals)}";
            return;
        }
        var signal = board.Signals.FirstOrDefault(s => s.Wires.Any(w => w.DistanceTo(p) <= Math.Max(w.Width, 0.2)) || s.Vias.Any(v => v.Position.DistanceTo(p) <= v.ShownDiameter / 2));
        _status.Text = signal is null
            ? ""
            : $"Signal {signal.Name}: {signal.Contacts.Count} pads, {signal.Wires.Count} tracks, {signal.Vias.Count} vias{(_airwires.Any(a => a.Signal == signal.Name) ? ", not all routed" : "")}";
    }

    private void Save()
    {
        try
        {
            _document.IsModified = _editor.IsModified;
            _document.Save();
            _editor.IsModified = _document.IsModified = false;
            UpdateTitle();
            _message.Text = $"Saved {_document.Path}";
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _message.Text = "Could not save: " + ex.Message;
        }
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_editor.IsModified || _closeConfirmed)
            return;
        e.Cancel = true;
        var choice = await new SaveChangesDialog(System.IO.Path.GetFileName(_document.Path)).ShowDialog<SaveChoice>(this);
        if (choice == SaveChoice.Cancel)
            return;
        if (choice == SaveChoice.Save)
        {
            Save();
            if (_editor.IsModified)
                return;
        }
        _closeConfirmed = true;
        Close();
    }
}
