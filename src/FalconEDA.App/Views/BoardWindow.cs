using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Styling;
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

    // The tool icons: own drawings on 24 x 24, as in the schematic's palette.
    private sealed record Part(string Data, string? Fill = null, string? Stroke = null, double Thickness = 1.5, string? Dash = null);

    private static readonly Part[] SaveIcon =
    [
        new("M3,3 H17 L21,7 V21 H3 Z", "#3B6FB6", "#1F4E8C", 1.3), new("M7,3 H15 V9 H7 Z", "#E7F0FB"),
        new("M12,4.5 V7.5", null, "#1F4E8C"), new("M6,13 H18 V21 H6 Z", "White"), new("M8,16 H16 M8,18.5 H14", null, "#ADB5BD", 1),
    ];
    private static readonly Part[] InfoIcon =
    [
        new("M2,12 A10,10 0 1 0 22,12 A10,10 0 1 0 2,12 Z", "#E7F0FB", "#2B6CB0", 1.6), new("M12,10 V18", null, "#2B6CB0", 2.4),
        new("M10.6,6.5 A1.4,1.4 0 1 0 13.4,6.5 A1.4,1.4 0 1 0 10.6,6.5 Z", "#2B6CB0"),
    ];
    private static readonly Part[] SplitIcon =
    [
        new("M2,19 L12,9 L22,19", null, "#C92A2A", 2.6), new("M9.5,9 A2.5,2.5 0 1 0 14.5,9 A2.5,2.5 0 1 0 9.5,9 Z", "White", "#343A40", 1.4),
    ];
    private static readonly Part[] NameIcon =
    [
        new("M2,5 H22 V19 H2 Z", "#F1F3F5", "#495057", 1.3), new("M6,16 V8 L12,16 V8", null, "#2B6CB0", 1.8), new("M15,16 H19", null, "#2B6CB0", 1.8),
    ];
    private static readonly Part[] ValueIcon =
    [
        new("M2,5 H22 V19 H2 Z", "#F1F3F5", "#495057", 1.3), new("M5,8 L8,16 L11,8", null, "#C92A2A", 1.8), new("M14,8 V16 H19", null, "#C92A2A", 1.8),
    ];
    private static readonly Part[] SmashIcon =
    [
        new("M3,9 H13 V21 H3 Z", "#FFE3E3", "#C92A2A", 1.4), new("M15,3 L21,3 M18,3 V9", null, "#2B6CB0", 1.8),
        new("M14,14 L20,8", null, "#868E96", 1.4, "2,1.5"),
    ];
    private static readonly Part[] WireIcon = [new("M3,20 L10,13 H21", null, "#868E96", 2.4)];
    private static readonly Part[] CircleIcon = [new("M3,12 A9,9 0 1 0 21,12 A9,9 0 1 0 3,12 Z", null, "#868E96", 2)];
    // Two ticks with an arrowed line between them and a value mark above.
    private static readonly Part[] DimensionIcon =
    [
        new("M3,8 V20 M21,8 V20", null, "#868E96", 1.6),
        new("M4,15 H20", null, "#495057", 1.4),
        new("M4,15 L8,12.5 L8,17.5 Z M20,15 L16,12.5 L16,17.5 Z", "#495057"),
        new("M9,9 H15", null, "#1C7ED6", 2),
    ];
    private static readonly Part[] RectIcon = [new("M4,6 H20 V18 H4 Z", "#CED4DA", "#868E96", 1.6)];
    private static readonly Part[] PolygonIcon = [new("M3,18 L6,5 L16,3 L21,12 L13,21 Z", "#E599F7", "#9C36B5", 1.6, "3,1.5")];
    private static readonly Part[] TextIcon = [new("M5,20 L12,4 L19,20 M8,14 H16", null, "#495057", 2.2)];
    private static readonly Part[] HoleIcon =
    [
        new("M3,12 A9,9 0 1 0 21,12 A9,9 0 1 0 3,12 Z", "#868E96"), new("M8,12 A4,4 0 1 0 16,12 A4,4 0 1 0 8,12 Z", "#212529"),
    ];
    private static readonly Part[] IgnoreIcon =
    [
        new("M8,4 H16 V20 H8 Z", "#CED4DA", "#868E96", 1.2), new("M2,12 H22", null, "#C92A2A", 2.6),
    ];
    private static readonly Part[] WalkaroundIcon =
    [
        new("M8,8 H16 V20 H8 Z", "#CED4DA", "#868E96", 1.2), new("M2,16 H5 L7,4 H17 L19,16 H22", null, "#C92A2A", 2.4),
    ];
    // A track bowed aside by a blue one coming in from below.
    private static readonly Part[] PushIcon =
    [
        new("M2,7 H7 L10,4 H14 L17,7 H22", null, "#C92A2A", 2.2), new("M12,22 V10", null, "#1971C2", 2.6),
        new("M9,13 L12,9 L15,13", null, "#1971C2", 1.6),
    ];
    private static readonly Part[] PushViasIcon =
    [
        new("M2,7 H7 L10,4 H14 L17,7 H22", null, "#C92A2A", 2.2), new("M12,22 V12", null, "#1971C2", 2.6),
        new("M9,15 L12,11 L15,15", null, "#1971C2", 1.6), new("M19,19 m-3,0 a3,3 0 1,0 6,0 a3,3 0 1,0 -6,0", "#2F9E44", "#2F9E44", 1),
    ];
    private static readonly Part[] LoopIcon =
    [
        new("M3,18 H9 L12,8 H20", null, "#2F9E44", 2.2), new("M3,18 L8,22 H17 L20,18 V8", null, "#2F9E44", 1.6, "2,1.5"),
        new("M15,13 L21,19 M21,13 L15,19", null, "#C92A2A", 2),
    ];
    private static readonly Part[] GroupIcon =
    [
        new("M4,4 H20 V20 H4 Z", "#E7F0FB", "#2B6CB0", 1.6, "2,1.5"), new("M13,13 L20,20 M13,13 V18 M13,13 H18", null, "#343A40", 1.8),
    ];
    private static readonly Part[] PourIcon =
    [
        new("M3,4 H21 V20 H3 Z", "#E599F7", "#9C36B5", 1.4), new("M9,9 A3,3 0 1 0 15,9 A3,3 0 1 0 9,9 Z", "Black"),
        new("M7,15 H17", null, "#000000", 2.6),
    ];
    private static readonly Part[] DrcIcon =
    [
        new("M3,3 H21 V21 H3 Z", "#2F7D4A", "#1B4D2C", 1.2), new("M6,8 H12 L15,11 H19", null, "#F0B429", 1.8),
        new("M11,18 L14,21 L21,12", null, "White", 2.4),
    ];
    private static readonly Part[] CamIcon =
    [
        new("M4,2 H16 L20,6 V22 H4 Z", "White", "#495057", 1.4), new("M16,2 V6 H20", null, "#495057", 1.2),
        new("M7,10 H17 M7,14 H13", null, "#C92A2A", 1.8), new("M7,18 A1.5,1.5 0 1 0 10,18 A1.5,1.5 0 1 0 7,18 Z M12,18 A1.5,1.5 0 1 0 15,18 A1.5,1.5 0 1 0 12,18 Z", "#2F9E44"),
    ];
    private static readonly Part[] SchematicIcon =
    [
        new("M3,2 H17 L21,6 V22 H3 Z", "White", "#495057", 1.3), new("M17,2 V6 H21", null, "#495057", 1.1),
        new("M5,12 H8 L9,9 L11,15 L13,9 L15,15 L16,12 H19", null, "#C92A2A", 1.6),
        new("M7,18 H17", null, "#2F9E44", 1.6), new("M6,17 A1,1 0 1 0 8,17 A1,1 0 1 0 6,17 Z", "#2F9E44"),
    ];
    private static readonly Part[] UndoIcon = [new("M5,10 H14 A5,5 0 0 1 14,20 H9", null, "#2B6CB0", 2.2), new("M2,10 L8,5 V15 Z", "#2B6CB0")];
    private static readonly Part[] RedoIcon = [new("M19,10 H10 A5,5 0 0 0 10,20 H15", null, "#2B6CB0", 2.2), new("M22,10 L16,5 V15 Z", "#2B6CB0")];
    private static readonly Part[] FitIcon =
    [
        new("M7,7 H17 V17 H7 Z", "#E7F0FB", "#ADB5BD", 1),
        new("M3,9 V3 H9 M15,3 H21 V9 M21,15 V21 H15 M9,21 H3 V15", null, "#2B6CB0", 2),
    ];
    private static readonly Part[] ZoomInIcon =
    [
        new("M15,15 L21,21", null, "#495057", 3), new("M3,10 A7,7 0 1 0 17,10 A7,7 0 1 0 3,10 Z", "#E7F0FB", "#2B6CB0", 1.8),
        new("M7,10 H13 M10,7 V13", null, "#2B6CB0", 2),
    ];
    private static readonly Part[] ZoomOutIcon =
    [
        new("M15,15 L21,21", null, "#495057", 3), new("M3,10 A7,7 0 1 0 17,10 A7,7 0 1 0 3,10 Z", "#E7F0FB", "#2B6CB0", 1.8),
        new("M7,10 H13", null, "#2B6CB0", 2),
    ];
    private static readonly Part[] LayersIcon =
    [
        new("M12,14 L22,18 L12,22 L2,18 Z", "#C5DCF5", "#2B6CB0", 1.2), new("M12,8 L22,12 L12,16 L2,12 Z", "#B2F2BB", "#2F9E44", 1.2),
        new("M12,2 L22,6 L12,10 L2,6 Z", "#FFC9C9", "#C92A2A", 1.2),
    ];
    private static readonly Part[] TopIcon =
    [
        new("M12,12 L22,16 L12,20 L2,16 Z", "#F1F3F5", "#ADB5BD", 1.2), new("M12,4 L22,8 L12,12 L2,8 Z", "#FFC9C9", "#C92A2A", 1.4),
    ];
    private static readonly Part[] BottomIcon =
    [
        new("M12,12 L22,16 L12,20 L2,16 Z", "#C5DCF5", "#2B6CB0", 1.4), new("M12,4 L22,8 L12,12 L2,8 Z", "#F8F9FA", "#ADB5BD", 1.2, "2,1.5"),
    ];
    private static readonly Part[] BothIcon =
    [
        new("M12,12 L22,16 L12,20 L2,16 Z", "#C5DCF5", "#2B6CB0", 1.4), new("M12,4 L22,8 L12,12 L2,8 Z", "#FFC9C9", "#C92A2A", 1.4),
    ];
    private static readonly Part[] ShowIcon =
    [
        new("M2,12 C6,5 18,5 22,12 C18,19 6,19 2,12 Z", "#E7F0FB", "#2B6CB0", 1.6), new("M8.5,12 A3.5,3.5 0 1 0 15.5,12 A3.5,3.5 0 1 0 8.5,12 Z", "#2B6CB0"),
        new("M11,11 A1,1 0 1 0 13,11 A1,1 0 1 0 11,11 Z", "White"),
    ];
    private static readonly Part[] MoveIcon =
    [
        new("M12,3 V21 M3,12 H21", null, "#2B6CB0", 1.8), new("M12,2 L9,6 H15 Z M12,22 L9,18 H15 Z M2,12 L6,9 V15 Z M22,12 L18,9 V15 Z", "#2B6CB0"),
    ];
    private static readonly Part[] RotateIcon = [new("M19,13 A7,7 0 1 1 12,6", null, "#2B6CB0", 2), new("M11,2 L16,6 L11,10 Z", "#2B6CB0")];
    private static readonly Part[] MirrorIcon =
    [
        new("M12,2 V22", null, "#868E96", 1.4, "2,1.5"), new("M10,5 L3,19 H10 Z", "#C92A2A"), new("M14,5 L21,19 H14 Z", "#C5DCF5", "#2B6CB0", 1.4),
    ];
    private static readonly Part[] DeleteIcon =
    [
        new("M5,7 H19 L17.5,21 H6.5 Z", "#FFE3E3", "#C92A2A", 1.5), new("M3,7 H21 M9,7 V4 H15 V7 M10,11 V17 M14,11 V17", null, "#C92A2A", 1.5),
    ];
    private static readonly Part[] RouteIcon =
    [
        new("M4,19 H11 L19,11 V6", null, "#C92A2A", 2.8), new("M1,16 H7 V22 H1 Z", "#C92A2A"),
        new("M19,1 V9 M15,5 H23", null, "#343A40", 1.2),
    ];
    private static readonly Part[] ViaIcon =
    [
        new("M1,12 H6 M18,12 H23", null, "#C92A2A", 2.6), new("M5,12 A7,7 0 1 0 19,12 A7,7 0 1 0 5,12 Z", "#2F9E44", "#1E6E30", 1.2),
        new("M9,12 A3,3 0 1 0 15,12 A3,3 0 1 0 9,12 Z", "White"),
    ];
    private static readonly Part[] RipupIcon =
    [
        new("M1,17 H6 V22 H1 Z M18,17 H23 V22 H18 Z", "#C92A2A"), new("M6,19.5 H18", null, "#E0A800", 1.4, "2,1.5"),
        new("M12,14 V3 M8,7 L12,3 L16,7", null, "#2B6CB0", 2),
    ];

    // LOCK: a padlock.
    private static readonly Part[] LockIcon =
    [
        new("M7,11 V7 A5,5 0 0 1 17,7 V11", null, "#495057", 2.2),
        new("M4,11 H20 V22 H4 Z", "#E0A800", "#8A6D00", 1.2), new("M12,14 V18", null, "#5C4500", 2),
    ];

    // MITER: a corner rounded; OPTIMIZE: three pieces in line become one.
    private static readonly Part[] MiterIcon =
    [
        new("M3,21 V11 A8,8 0 0 1 11,3 H21", null, "#C46A35", 2.4),
        new("M3,11 V3 H11", null, "#7A7A7A", 1.2, "2,1.5"),
    ];
    private static readonly Part[] OptimizeIcon =
    [
        new("M2,9 H22", null, "#C46A35", 2.4), new("M8,6 V12 M16,6 V12", null, "#7A7A7A", 1.2),
        new("M2,19 H22", null, "#C46A35", 2.4), new("M12,12.5 V16 M10,14 L12,16 L14,14", null, "#2B6CB0", 1.4),
    ];

    // MEANDER: a track with loops in it.
    private static readonly Part[] MeanderIcon =
    [
        new("M1,16 H4 V6 H8 V18 H12 V6 H16 V18 H20 V16 H23", null, "#C46A35", 2),
        new("M3,22 H21 M3,20 V24 M21,20 V24", null, "#2B6CB0", 1.2),
    ];

    // RIPUP's modes: copper that stays solid, what becomes an airwire dashed.
    private static readonly Part[] RipupDefaultIcon =
    [
        new("M1,17 H6 V22 H1 Z M18,17 H23 V22 H18 Z", "#C92A2A"), new("M6,19.5 H10 M14,19.5 H18", null, "#C46A35", 2.4),
        new("M10,19.5 H14", null, "#E0A800", 1.4, "1.5,1"), new("M12,15 V4 M9,7 L12,4 L15,7", null, "#2B6CB0", 1.8),
    ];
    private static readonly Part[] RipupSignalIcon =
    [
        new("M1,3 H6 V8 H1 Z M18,3 H23 V8 H18 Z M1,17 H6 V22 H1 Z M18,17 H23 V22 H18 Z", "#C92A2A"),
        new("M6,5.5 H18 M6,19.5 H18 M3.5,8 V17", null, "#E0A800", 1.4, "2,1.5"),
    ];
    private static readonly Part[] RipupConnectedIcon =
    [
        new("M1,17 H6 V22 H1 Z M18,3 H23 V8 H18 Z M18,17 H23 V22 H18 Z", "#C92A2A"),
        new("M6,19.5 H12 L18,5.5", null, "#E0A800", 1.4, "2,1.5"), new("M12,19.5 H18", null, "#C46A35", 2.4),
    ];
    private static readonly Part[] RipupLayerIcon =
    [
        new("M1,17 H6 V22 H1 Z M18,17 H23 V22 H18 Z", "#C92A2A"), new("M6,19.5 H11", null, "#E0A800", 1.4, "2,1.5"),
        new("M13,19.5 H18", null, "#2B6CB0", 2.4), new("M12,19.5 m-2,0 a2,2 0 1 0 4,0 a2,2 0 1 0 -4,0", "#2F9E44"),
        new("M4,3 H20 M4,8 H20", null, "#7A7A7A", 1.2), new("M4,5.5 H20", null, "#C46A35", 2),
    ];
    private static readonly Part[] RipupBetweenIcon =
    [
        new("M1,8 H8 V18 H1 Z M16,8 H23 V18 H16 Z", null, "#C92A2A", 1.6), new("M8,13 H16", null, "#E0A800", 1.4, "2,1.5"),
        new("M4.5,3 V7 M19.5,3 V7", null, "#2B6CB0", 1.8),
    ];
    private static readonly Part[] RipupAllIcon =
    [
        new("M2,4 H22 M2,10 H22 M2,16 H22 M2,22 H22", null, "#E0A800", 1.4, "2,1.5"),
    ];
    private static readonly Part[] RipupPolygonsIcon =
    [
        new("M3,4 H21 V20 H3 Z", null, "#C46A35", 1.6, "2,1.5"),
    ];

    private readonly BoardDocument _document;
    private readonly BoardEditor _editor;
    private readonly EditorCanvas _canvas = new();
    private readonly TextBlock _status = new() { Margin = new Thickness(6, 3), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _message = new() { Margin = new Thickness(6, 0, 6, 3), Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _cursor = new() { Margin = new Thickness(6, 3), MinWidth = 170 };
    private readonly ComboBox _layer = new() { MinWidth = 160, VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _bend = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _width = new() { Width = 70, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _drill = new() { Width = 70, VerticalAlignment = VerticalAlignment.Center };
    private readonly List<Control> _undo = new();
    private readonly List<Control> _redo = new();
    private readonly Dictionary<string, Button> _toolButtons = new();
    private readonly List<Layer> _layers;
    private readonly List<int> _copper;
    private readonly List<int> _layerNumbers;
    private readonly TextBox _command = new() { FontFamily = new FontFamily("Consolas"), PlaceholderText = "Type a command, e.g. MOVE R1 (10 20), RIPUP GND, CHANGE WIDTH 0.3, GRID 25 mil" };
    private readonly List<string> _history = new();
    private int _historyAt;
    private Button _ignore = null!;
    private Button _walkaround = null!;
    private Button _push = null!;
    private Button _pushVias = null!;
    private bool _showingSizes;
    private Button _loopRemoval = null!;
    private readonly ComboBox _viaShape = new() { ItemsSource = new[] { "round", "square", "octagon" }, SelectedIndex = 0, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _diameter = new() { Width = 60, VerticalAlignment = VerticalAlignment.Center, Text = "auto" };
    private readonly TextBox _radius = new() { Width = 50, VerticalAlignment = VerticalAlignment.Center, Text = "0" };
    private readonly TextBox _size = new() { Width = 60, VerticalAlignment = VerticalAlignment.Center, Text = "1.27" };

    /// <summary>A part renamed or given another value on the board (old name, new name, value), for the schematic to follow.</summary>
    public event Action<string, string, string>? PartEdited;
    private IReadOnlyList<Airwire> _airwires = [];
    private bool _closeConfirmed;

    /// <summary>Whether this board follows its schematic: not asked yet (null), yes, or left as it was (no).</summary>
    public bool? Synchronised { get; set; }

    /// <summary>The schematic of this board: the .sch of the same name next to it.</summary>
    public string SchematicPath => System.IO.Path.ChangeExtension(System.IO.Path.GetFullPath(_document.Path), ".sch");

    public Board Board => _document.Board;
    public bool IsModified => _editor.IsModified;

    /// <summary>Raised after the board was saved with its Save button (the schematic is saved with it).</summary>
    public event Action? Saved;

    /// <summary>Before the schematic changes the board: a tool carrying something puts it down where it was.</summary>
    public void BeforeSchematicChange()
    {
        if (_editor.Tool is { } tool)
        {
            tool.Cancel();
            _editor.Use(null);
        }
    }

    /// <summary>The schematic changed the board: redraw, and tell what came over.</summary>
    public void ChangedFromSchematic(IReadOnlyList<string> done)
    {
        _editor.ChangedFromSchematic();
        _message.Text = "From the schematic: " + string.Join(", ", done.Take(8)) + (done.Count > 8 ? $" and {done.Count - 8} more" : "") + ".";
    }

    /// <summary>Saves the board without raising <see cref="Saved"/> (when the schematic is saved, its board goes with it).</summary>
    public void SaveWithSchematic()
    {
        if (_editor.IsModified)
            Save(raise: false);
    }

    /// <summary>The schematic open with this board, if any (for ULPs that read both: project.schematic).</summary>
    public Func<(FalconEDA.Core.Schematic Schematic, string Path)?>? LinkedSchematic { get; set; }

    /// <summary>The switch button: show the schematic of this board. The answer is a message to show, or null.</summary>
    public event Func<Task<string?>>? SchematicRequested;

    private readonly FalconEDA.App.Services.AppSettings? _settings;
    private readonly FalconEDA.Commands.EditorOptions _options;

    /// <param name="settings">The user's settings, shared with the schematic window (none: the defaults, not saved).</param>
    private async System.Threading.Tasks.Task OpenLibraryAsync(string name)
    {
        var folders = _settings?.LibraryFolders ?? [];
        var status = await LibraryOpener.OpenAsync(this, name.Length == 0 ? null : name, folders, _editor.DesignFolder);
        if (status.Length > 0)
            _status.Text = status;
    }

    public BoardWindow(BoardDocument document, FalconEDA.App.Services.AppSettings? settings = null)
    {
        _document = document;
        _settings = settings;
        _options = settings?.Editor ?? new FalconEDA.Commands.EditorOptions();
        _editor = new BoardEditor(document.Board, document.GridSettings) { Options = _options };
        // SCRIPT and RUN: the board's folder first, then the folders set.
        _editor.DesignFolder = System.IO.Path.GetDirectoryName(FilePath);
        _editor.ScriptFolders = settings?.ScriptFolders ?? [];
        _editor.UlpFolders = settings?.UlpFolders ?? [];
        _editor.RunUlp = (name, arguments, execute) => FalconEDA.App.Services.UlpRunner.Run(this, _settings ?? new FalconEDA.App.Services.AppSettings(),
            new FalconEDA.App.Services.UlpContext
            {
                Kind = "BRD",
                Board = _document.Board,
                BoardPath = FilePath,
                BoardGrid = _editor.GridSettings,
                Schematic = LinkedSchematic?.Invoke()?.Schematic,
                SchematicPath = LinkedSchematic?.Invoke()?.Path,
                DesignFolder = System.IO.Path.GetDirectoryName(FilePath),
            },
            name, arguments, execute, text =>
            {
                _message.Text = text;
            });
        _canvas.Options = _options;
        // Only the copper layers the layer setup (design rules) uses: inner layers left out of it are not offered.
        var stack = CopperGeometry.CopperLayers(document.Board);
        _layers = document.Board.Layers.Where(l => l.Number is >= 17 and <= 52 or >= 100 || stack.Contains(l.Number)).ToList();
        _copper = document.Board.Layers.Where(l => stack.Contains(l.Number)).Select(l => l.Number).ToList();
        if (_copper.Count == 0)
            _copper.AddRange([1, 16]);
        Width = 1300;
        Height = 860;
        Styles.Add(new Style(s => s.OfType<Button>().Class("palette"))
        {
            Setters =
            {
                new Setter(WidthProperty, 36.0), new Setter(HeightProperty, 36.0), new Setter(PaddingProperty, new Thickness(6)),
                new Setter(MarginProperty, new Thickness(1)), new Setter(BackgroundProperty, Brushes.Transparent),
                new Setter(Button.CornerRadiusProperty, new CornerRadius(4)),
            },
        });
        Styles.Add(new Style(s => s.OfType<Button>().Class("palette").Class("on").Template().OfType<ContentPresenter>())
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, new SolidColorBrush(Color.Parse("#CFE0F5"))),
                new Setter(ContentPresenter.BorderBrushProperty, new SolidColorBrush(Color.Parse("#2B6CB0"))),
                new Setter(ContentPresenter.BorderThicknessProperty, new Thickness(1)),
            },
        });
        Styles.Add(new Style(s => s.OfType<Button>().Class("palette").Class(":pointerover").Template().OfType<ContentPresenter>())
        {
            Setters = { new Setter(ContentPresenter.BackgroundProperty, new SolidColorBrush(Color.Parse("#E3ECF7"))) },
        });
        // Disabled (undo with nothing to undo): faded, without the theme's grey box.
        Styles.Add(new Style(s => s.OfType<Button>().Class("palette").Class(":disabled").Template().OfType<ContentPresenter>())
        {
            Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent), new Setter(OpacityProperty, 0.35) },
        });

        // The tools: (key, icon, tip, menu text, start); key "" is no tool (a click tells what is there).
        var tools = new (string Key, Part[] Icon, string Tip, string Menu, Action Start)[]
        {
            ("Show", ShowIcon, "Show a signal or part: all of its copper, highlighted (SHOW)", "_Show", _editor.StartShow),
            ("Info", InfoIcon, "See and change an object's properties (INFO)", "_Info", _editor.StartInfo),
            ("Move", MoveIcon, "Move a part, track, via, text or drawing (MOVE); right-click turns a part", "_Move", _editor.StartMove),
            ("Rotate", RotateIcon, "Rotate a part a quarter (ROTATE)", "R_otate", _editor.StartRotate),
            ("Mirror", MirrorIcon, "Put a part on the other side of the board (MIRROR)", "M_irror", _editor.StartMirror),
            ("Lock", LockIcon, "Lock a part where it is, so MOVE, ROTATE and MIRROR leave it; click again to unlock (LOCK)", "_Lock", _editor.StartLock),
            ("Delete", DeleteIcon, "Delete a track, via, polygon, text, hole or drawing (DELETE)", "_Delete", _editor.StartDelete),
            ("Split", SplitIcon, "Put a corner in a track (SPLIT)", "S_plit", _editor.StartSplit),
            ("Ripup", RipupIcon, "Take a track's run back to an airwire (RIPUP)", "Rip_up", _editor.StartRipup),
            ("Miter", MiterIcon, "Round a corner of laid tracks (the Radius box; negative cuts straight, 0 takes a miter out) (MITER)", "M_iter", _editor.StartMiter),
            ("Optimize", OptimizeIcon, "Join a signal's track pieces that lie in one line (OPTIMIZE; OPTIMIZE; for all)", "_Optimize", _editor.StartOptimize),
            ("Meander", MeanderIcon, "Make a track longer with loops, to a length typed (MEANDER 12mm) or its differential pair's (MEANDER)", "_Meander", _editor.StartMeander),
            ("Route", RouteIcon, "Route from a pad or track end (ROUTE); right-click places a via and changes side", "_Route", _editor.StartRoute),
            ("Via", ViaIcon, "Place a via on a track (VIA)", "_Via", _editor.StartVia),
            ("Name", NameIcon, "Rename a part (NAME); the schematic follows", "_Name", _editor.StartName),
            ("Value", ValueIcon, "Change a part's value (VALUE); the schematic follows", "_Value", _editor.StartValue),
            ("Smash", SmashIcon, "Make a part's name and value texts of their own, to move them (SMASH)", "S_mash", _editor.StartSmash),
            ("Wire", WireIcon, "Draw lines on the chosen layer: outline, silkscreen... (WIRE)", "_Wire", _editor.StartWire),
            ("Polygon", PolygonIcon, "Draw a polygon; on copper it is poured for a signal (POLYGON)", "_Polygon", _editor.StartPolygon),
            ("Rect", RectIcon, "Draw a filled rectangle (RECT)", "Rec_tangle", _editor.StartRect),
            ("Circle", CircleIcon, "Draw a circle (CIRCLE)", "_Circle", _editor.StartCircle),
            ("Text", TextIcon, "Write a text on the chosen layer (TEXT)", "Te_xt", () => { _editor.TextSize = Parse(_size.Text, _editor.TextSize); _editor.StartText(); }),
            ("Hole", HoleIcon, "Place a hole, not plated, of the Drill box's size (HOLE)", "_Hole", _editor.StartHole),
            ("Dimension", DimensionIcon, "Measure: click a line, arc, circle or hole, or the points; right-click changes the kind (DIMENSION)", "_Dimension", _editor.StartDimension),
            ("Group", GroupIcon, "Select what lies between two corners (GROUP); MOVE in it carries it all, DELETE removes its tracks and drawing", "_Group", _editor.StartGroup),
        };
        MenuItem ToolItem(string key) => tools.First(t => t.Key == key) is var t ? Item(t.Menu, t.Start) : null!;

        // Menu bar.
        MenuItem Item(string header, Action action, string? gesture = null, List<Control>? into = null)
        {
            var item = new MenuItem { Header = header };
            if (gesture is not null)
                item.InputGesture = KeyGesture.Parse(gesture);
            item.Click += (_, _) => action();
            into?.Add(item);
            return item;
        }
        MenuItem Top(string header, params Control[] items)
        {
            var top = new MenuItem { Header = header };
            foreach (var item in items)
                top.Items.Add(item);
            return top;
        }
        var menu = new Menu();
        menu.Items.Add(Top("_File",
            Item("_Save", Save, "Ctrl+S"),
            Item("Save _as...", async () => await SaveAsAsync()),
            new Separator(),
            Item("E_xecute script...", async () => await PickAndRunAsync("Execute script", "Scripts", "*.scr", "SCRIPT")),
            Item("_Run ULP...", async () => await PickAndRunAsync("Run ULP", "User Language programs", "*.ulp", "RUN")),
            new Separator(),
            Item("S_chematic", async () => await SwitchToSchematicAsync()),
            new Separator(),
            Item("_Close", Close)));
        menu.Items.Add(Top("_Edit",
            Item("_Undo", _editor.Undo, "Ctrl+Z", _undo),
            Item("_Redo", _editor.Redo, "Ctrl+Y", _redo),
            new Separator(),
            ToolItem("Move"), ToolItem("Rotate"), ToolItem("Mirror"), ToolItem("Lock"), ToolItem("Delete"), ToolItem("Split"),
            new Separator(),
            ToolItem("Group"), Item("Delete the group's tracks and drawing", _editor.DeleteGroup, "Delete"),
            new Separator(),
            ToolItem("Name"), ToolItem("Value"), ToolItem("Smash"), ToolItem("Info"),
            new Separator(),
            Top("C_hange",
                Item("_Width of tracks (Width box)", _editor.StartChangeWidth),
                Item("_Layer of tracks (Layer box)", _editor.StartChangeLayer),
                Item("_Drill of vias (Drill box)", _editor.StartChangeDrill)),
            Top("Rip_up",
                Item("The _track or via clicked", () => Ripup(RipupMode.Default)),
                Item("A whole _signal", () => Ripup(RipupMode.Signal)),
                Item("_Connected copper (up to the pads)", () => Ripup(RipupMode.Connected)),
                Item("Connected copper on the _same layer", () => Ripup(RipupMode.ConnectedLayer)),
                Item("_Between two parts", () => Ripup(RipupMode.Between)),
                new Separator(),
                Item("_All tracks and vias...", async () => await RipupAllAsync()),
                Item("All _polygons to their outline", () => _message.Text = _editor.RipupAllPolygons()))));
        menu.Items.Add(Top("_Draw",
            ToolItem("Route"), ToolItem("Via"), ToolItem("Meander"), ToolItem("Miter"), ToolItem("Optimize"),
            new Separator(),
            ToolItem("Wire"), ToolItem("Polygon"), ToolItem("Rect"), ToolItem("Circle"), ToolItem("Text"), ToolItem("Hole"), ToolItem("Dimension")));
        menu.Items.Add(Top("_Tools",
            Item("_Autorouter...", async () => await AutorouteAsync("")),
            new Separator(),
            Item("_Pour polygons (RATSNEST)", Pour),
            Item("_Remove the pour", Unpour),
            new Separator(),
            Item("Design _rules...", async () => await DesignRulesAsync()),
            Item("_DRC (design rule check)...", Drc),
            Item("_CAM processor (Gerber, drill)...", async () => await CamAsync()),
            Item("_Pick and place...", async () => await PlacementAsync())));
        menu.Items.Add(Top("_Options",
            Item("_Assign...", async () => await AssignAsync()),
            Item("_Settings...", async () => await SettingsDialog.ShowAsync(this, _options, _settings))));
        menu.Items.Add(Top("_View",
            Item("_Fit", () => _canvas.FitAll(), "F5"),
            Item("Zoom _in", () => _canvas.ZoomBy(2)),
            Item("Zoom _out", () => _canvas.ZoomBy(0.5)),
            new Separator(),
            Item("_Top side", ShowTop),
            Item("_Bottom side", ShowBottom),
            Item("_All layers", ShowAll),
            Item("_Layers...", async () => await LayersAsync()),
            new Separator(),
            ToolItem("Show")));
        menu.Items.Add(Top("_Help",
            Item("_About FalconEDA...", async () => await new AboutDialog().ShowDialog(this))));

        Button Icon(Part[] icon, string tip, Action action)
        {
            var canvas = new Canvas { Width = 24, Height = 24 };
            foreach (var part in icon)
            {
                var path = new Avalonia.Controls.Shapes.Path
                {
                    Data = Geometry.Parse(part.Data),
                    Fill = part.Fill is null ? null : new SolidColorBrush(Color.Parse(part.Fill)),
                    Stroke = part.Stroke is null ? null : new SolidColorBrush(Color.Parse(part.Stroke)),
                    StrokeThickness = part.Thickness,
                    StrokeLineCap = PenLineCap.Round,
                    StrokeJoin = PenLineJoin.Round,
                };
                if (part.Dash is not null)
                    path.StrokeDashArray = new Avalonia.Collections.AvaloniaList<double>(part.Dash.Split(',').Select(d => double.Parse(d, CultureInfo.InvariantCulture)));
                canvas.Children.Add(path);
            }
            var button = new Button { Content = canvas };
            button.Classes.Add("palette");
            ToolTip.SetTip(button, tip);
            button.Click += (_, _) => action();
            return button;
        }
        Border Separator() => new() { Width = 1, Margin = new Thickness(6, 4), Background = new SolidColorBrush(Color.Parse("#CED4DA")) };
        TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };

        // Main toolbar.
        var undo = Icon(UndoIcon, "Undo (Ctrl+Z)", _editor.Undo);
        var redo = Icon(RedoIcon, "Redo (Ctrl+Y)", _editor.Redo);
        _undo.Add(undo);
        _redo.Add(redo);
        var main = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 2), Spacing = 2 };
        main.Children.AddRange(
        [
            Icon(SaveIcon, "Save (Ctrl+S); the file it replaces is kept as .b#1", Save),
            Icon(SchematicIcon, "Switch to the schematic (the .sch next to this board)", async () => await SwitchToSchematicAsync()),
            undo, redo,
            Icon(FitIcon, "Fit (F5)", () => _canvas.FitAll()),
            Icon(ZoomInIcon, "Zoom in", () => _canvas.ZoomBy(2)),
            Icon(ZoomOutIcon, "Zoom out", () => _canvas.ZoomBy(0.5)),
            Separator(),
            Icon(TopIcon, "The top side's layers", ShowTop),
            Icon(BottomIcon, "The bottom side's layers", ShowBottom),
            Icon(BothIcon, "Every layer", ShowAll),
            Separator(),
            Icon(PourIcon, "Pour the copper polygons (RATSNEST)", Pour),
            Icon(DrcIcon, "Design rule check (DRC)", Drc),
            Icon(CamIcon, "CAM processor: Gerber and drill files", async () => await CamAsync()),
        ]);

        // Parameter toolbar: routing layer, width, drill and bend.
        _bend.ItemsSource = ViewModels.MainViewModel.BendList;
        _bend.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<ViewModels.BendOption>((option, _) =>
        {
            var path = new Avalonia.Controls.Shapes.Path
            {
                Data = option?.Icon, Width = 24, Height = 24, StrokeThickness = 2.2,
                Stroke = new SolidColorBrush(Color.Parse("#C92A2A")), StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            };
            ToolTip.SetTip(path, option?.Name);
            return path;
        });
        _bend.SelectedItem = ViewModels.MainViewModel.BendList.First(b => b.Bend == _editor.Bend);
        _bend.SelectionChanged += (_, _) =>
        {
            if (_bend.SelectedItem is ViewModels.BendOption option)
            {
                _editor.Bend = option.Bend;
                (_editor.Tool as RouteTool)?.Replan();
            }
        };
        ToolTip.SetTip(_bend, "How ROUTE bends between clicks");
        ToolTip.SetTip(_layer, "The copper layer ROUTE draws on; right-click while routing places a via and changes side");
        ToolTip.SetTip(_width, "Track width in mm (a net class asking for more wins); ROUTE may set it from the net class (Options, Settings)");
        ToolTip.SetTip(_drill, "Drill of new vias in mm");
        _ignore = Icon(IgnoreIcon, "ROUTE ignores obstacles: tracks go as bent, the DRC tells what comes too close", () => { });
        _walkaround = Icon(WalkaroundIcon, "ROUTE walks around obstacles: the track finds its way round other signals, keeping the clearances", () => { });
        _push = Icon(PushIcon, "ROUTE pushes obstacles: other signals' tracks in the way move aside; pads, vias and holes are walked round", () => { });
        _pushVias = Icon(PushViasIcon, "ROUTE pushes tracks and vias: other signals' tracks and vias in the way move aside (a via's tracks follow it); pads and holes are walked round", () => { });
        // RIPUP's modes, shown while RIPUP runs (right-click on the board goes to the next).
        foreach (var (mode, icon, tip) in new (RipupMode, Part[], string)[]
        {
            (RipupMode.Default, RipupDefaultIcon, "RIPUP the track or via clicked; a polygon clicked shows its outline only"),
            (RipupMode.Signal, RipupSignalIcon, "RIPUP the whole signal of what is clicked"),
            (RipupMode.Connected, RipupConnectedIcon, "RIPUP connected copper: the run through what is clicked, up to the pads"),
            (RipupMode.ConnectedLayer, RipupLayerIcon, "RIPUP connected copper on the same layer: the run on the clicked track's layer (vias stay)"),
            (RipupMode.Between, RipupBetweenIcon, "RIPUP between parts: click two parts; the tracks joining them go"),
        })
        {
            var button = Icon(icon, tip, () => Ripup(mode));
            _ripupModes[mode] = button;
            _ripupBar.Children.Add(button);
        }
        _ripupBar.Children.Add(Icon(RipupAllIcon, "RIPUP all signals (asks first)", async () => await RipupAllAsync()));
        _ripupBar.Children.Add(Icon(RipupPolygonsIcon, "RIPUP all polygons: back to their outline until RATSNEST pours them", () => _message.Text = _editor.RipupAllPolygons()));
        _loopRemoval = Icon(LoopIcon, "Loop removal: a route joining two points already joined takes the old tracks out", () => { });
        var parameters = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 4, 2), Spacing = 6 };
        parameters.Children.AddRange(
        [
            Label("Layer:"), _layer,
            Icon(LayersIcon, "Visible layers (DISPLAY)", async () => await LayersAsync()),
            _ignore, _walkaround, _push, _pushVias, _loopRemoval, _ripupBar,
            Label("Width:"), _width, Label("Bend:"), _bend, Label("Radius:"), _radius,
            Label("Via:"), _viaShape, Label("Drill:"), _drill, Label("Diameter:"), _diameter,
            Label("Text size:"), _size,
        ]);

        // Tool palette: two columns down the left, as in the schematic.
        var palette = new WrapPanel { Orientation = Orientation.Horizontal, Width = 76 };
        foreach (var (key, icon, tip, _, start) in tools)
        {
            var button = Icon(icon, tip, start);
            _toolButtons[key] = button;
            palette.Children.Add(button);
        }

        // Every layer of the board, for drawing; ROUTE takes the copper ones.
        _layerNumbers = _copper.Concat(document.Board.Layers.Where(l => l.Number is >= 17 and <= 52 or >= 100).Select(l => l.Number)).Distinct().ToList();
        _layer.ItemsSource = _layerNumbers.Select(n => $"{n} {document.Board.Layers.FirstOrDefault(l => l.Number == n)?.Name}").ToList();
        _layer.SelectedIndex = Math.Max(0, _layerNumbers.IndexOf(_editor.Layer));
        _layer.SelectionChanged += (_, _) =>
        {
            if (_layer.SelectedIndex >= 0 && _editor.Layer != _layerNumbers[_layer.SelectedIndex])
            {
                _editor.Layer = _layerNumbers[_layer.SelectedIndex];
                (_editor.Tool as RouteTool)?.Replan();
            }
        };
        _width.Text = Mm(_editor.Width);
        _drill.Text = Mm(_editor.Drill);
        _width.LostFocus += (_, _) => _width.Text = Mm(_editor.Width);
        // Taken as it is typed: the track being routed changes width at once.
        _width.TextChanged += (_, _) =>
        {
            if (_showingSizes || !_width.IsFocused)
                return;
            var width = Parse(_width.Text, 0);
            if (width <= 0 || Math.Abs(width - _editor.Width) < 1e-9)
                return;
            _editor.Width = width;
            (_editor.Tool as RouteTool)?.Replan(widthTyped: true);
        };
        _drill.LostFocus += (_, _) => _drill.Text = Mm(_editor.Drill = Parse(_drill.Text, _editor.Drill));
        // ROUTE's choices, as in the route toolbar: how obstacles are met, loop removal, corner radius, the vias.
        _diameter.LostFocus += (_, _) =>
        {
            var text = _diameter.Text?.Trim() ?? "";
            _editor.ViaDiameter = text.Length == 0 || text.Equals("auto", StringComparison.OrdinalIgnoreCase) ? 0 : Parse(text, _editor.ViaDiameter);
            _diameter.Text = _editor.ViaDiameter > 0 ? Mm(_editor.ViaDiameter) : "auto";
        };
        _radius.LostFocus += (_, _) =>
        {
            _editor.CornerRadius = double.TryParse(_radius.Text?.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var r) ? r : _editor.CornerRadius;
            _radius.Text = Mm(_editor.CornerRadius);
            (_editor.Tool as RouteTool)?.Replan();
        };
        _viaShape.SelectionChanged += (_, _) => _editor.ViaShape = _viaShape.SelectedIndex switch { 1 => PadShape.Square, 2 => PadShape.Octagon, _ => PadShape.Round };
        void Mode(RouteMode mode)
        {
            _editor.RouteMode = mode;
            _ignore.Classes.Set("on", mode == RouteMode.Ignore);
            _walkaround.Classes.Set("on", mode == RouteMode.Walkaround);
            _push.Classes.Set("on", mode == RouteMode.Push);
            _pushVias.Classes.Set("on", mode == RouteMode.PushVias);
            if (_editor.Tool is RouteTool)
                _message.Text = _editor.Tool.Prompt;
        }
        _ignore.Click += (_, _) => Mode(RouteMode.Ignore);
        _walkaround.Click += (_, _) => Mode(RouteMode.Walkaround);
        _push.Click += (_, _) => Mode(RouteMode.Push);
        _pushVias.Click += (_, _) => Mode(RouteMode.PushVias);
        _loopRemoval.Click += (_, _) =>
        {
            _editor.LoopRemoval = !_editor.LoopRemoval;
            _loopRemoval.Classes.Set("on", _editor.LoopRemoval);
            _message.Text = _editor.LoopRemoval ? "Loop removal on: a route that closes a loop takes the old tracks out." : "Loop removal off.";
        };
        Mode(_editor.RouteMode);
        _loopRemoval.Classes.Set("on", _editor.LoopRemoval);

        var bottom = new DockPanel();
        DockPanel.SetDock(_cursor, Dock.Right);
        DockPanel.SetDock(_message, Dock.Bottom);
        bottom.Children.Add(_cursor);
        bottom.Children.Add(_message);
        bottom.Children.Add(_status);

        var left = new Border { BorderBrush = new SolidColorBrush(Color.Parse("#D0D0D0")), BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(3, 2), Child = palette };
        var root = new DockPanel();
        // The command line, as in the schematic: commands with names and coordinates, or a command alone for its tool.
        _command.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                RunCommand(_command.Text ?? "");
                e.Handled = true;
            }
            else if (e.Key is Key.Up or Key.Down && _history.Count > 0)
            {
                _historyAt = Math.Clamp(_historyAt + (e.Key == Key.Up ? -1 : 1), 0, _history.Count);
                _command.Text = _historyAt < _history.Count ? _history[_historyAt] : "";
                _command.CaretIndex = _command.Text.Length;
                e.Handled = true;
            }
        };
        _editor.WindowCommand += command =>
        {
            switch (command)
            {
                case "RATSNEST": RatsnestCommand(); break;
                case "DRC": Drc(); break;
                case "CAM": _ = CamAsync(); break;
                case "WRITE": Save(); break;
                case "FIT": _canvas.FitAll(); break;
                case "ZOOMIN": _canvas.ZoomBy(2); break;
                case "ZOOMOUT": _canvas.ZoomBy(0.5); break;
                case var auto when auto.StartsWith("AUTO", StringComparison.Ordinal):
                    _ = AutorouteAsync(auto[4..].Trim());
                    break;
                case var open when open.StartsWith("OPEN", StringComparison.Ordinal):
                    _ = OpenLibraryAsync(open[4..].Trim());
                    break;
            }
        };
        var commandRow = new DockPanel { Margin = new Thickness(4, 0, 4, 2) };
        var coordinates = new TextBlock { MinWidth = 170, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
        // As typed commands read them: the grid and the cursor in the grid's unit (the corner keeps mm).
        _canvas.PreviewCursorMoved += p =>
        {
            var grid = _editor.GridSettings;
            var unit = grid.Unit.ToMm();
            coordinates.Text = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.####} {1} ({2:0.###} {3:0.###})",
                grid.Size, grid.Unit.Name(), p.X / unit, p.Y / unit);
        };
        DockPanel.SetDock(coordinates, Dock.Left);
        commandRow.Children.Add(coordinates);
        commandRow.Children.Add(_command);
        CommandCompletion.Attach(this, _command, BoardEditor.CommandNames);

        foreach (var (control, dock) in new (Control, Dock)[] { (menu, Dock.Top), (main, Dock.Top), (parameters, Dock.Top), (commandRow, Dock.Top), (bottom, Dock.Bottom), (left, Dock.Left) })
        {
            DockPanel.SetDock(control, dock);
            root.Children.Add(control);
        }
        root.Children.Add(_canvas);
        Content = root;

        _canvas.PreviewSnap = _editor.Snap;
        _canvas.PreviewGrid = _editor.GridSettings;
        _canvas.PreviewCursorMoved += p => _cursor.Text = string.Format(CultureInfo.InvariantCulture, "({0:0.000} {1:0.000}) mm", p.X, p.Y);
        _canvas.PreviewClicked += p =>
        {
            if (_editor.Tool is null)
                Describe(p);
        };
        _editor.Changed += () => Draw(fit: false);
        // Live DRC: a moment after the board stops changing, the copper changed since it was opened is checked.
        _liveBase = document.Board.Capture();
        _liveTimer.Tick += (_, _) =>
        {
            _liveTimer.Stop();
            CheckLive();
        };
        _editor.Changed += () =>
        {
            if (_options.LiveDrc)
            {
                _liveTimer.Stop();
                _liveTimer.Start();
            }
        };
        _editor.GridRequested += async () =>
        {
            var grid = await new GridDialog(_editor.GridSettings, FalconEDA.Core.GridSettings.BoardDefault()).ShowDialog<FalconEDA.Core.GridSettings?>(this);
            if (grid is not null)
            {
                _editor.GridSettings.CopyFrom(grid);
                _canvas.InvalidateVisual();
            }
            _command.Focus();
        };
        _editor.AssignRequested += async (key, command) =>
        {
            if (key is null)
            {
                await AssignAsync();
                return;
            }
            var list = Assignments.Where(a => a.Key != key).ToList();
            if (!string.IsNullOrEmpty(command))
                list.Add(new FalconEDA.App.Services.KeyAssignment { Key = key, Command = command });
            SetAssignments(list);
        };
        // Auto route width and drill: the boxes show what ROUTE set.
        _editor.SizesChanged += () =>
        {
            _showingSizes = true;
            _width.Text = Mm(_editor.Width);
            _drill.Text = Mm(_editor.Drill);
            _showingSizes = false;
        };
        SettingsDialog.Applied += Redraw;
        Closed += (_, _) => SettingsDialog.Applied -= Redraw;
        _editor.Message += text => _message.Text = text;
        _editor.TextRequested += async (title, prompt, text, answer) =>
        {
            var result = await new InputDialog(title, prompt, text).ShowDialog<InputResult?>(this);
            if (result is not null)
                answer(result.Text);
        };
        _editor.ChoiceRequested += async (title, prompt, choices, answer) =>
        {
            var choice = await new ChooseDialog(title, prompt, choices).ShowDialog<string?>(this);
            if (choice is not null)
                answer(choice);
        };
        _editor.HighlightRequested += (outlines, layer) =>
        {
            _canvas.PreviewHighlight = outlines;
            _canvas.PreviewHighlightLayer = layer;
            _canvas.PreviewHighlightFramed = false;
            _canvas.InvalidateVisual();
        };
        _editor.InfoRequested += async info =>
        {
            var changes = await new InfoWindow(info).ShowDialog<List<(InfoField, string)>?>(this);
            if (changes is not null)
                _editor.ApplyInfo(changes);
        };
        _editor.PartEdited += (old, name, value) => PartEdited?.Invoke(old, name, value);
        AddHandler(KeyDownEvent, OnKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Closing += OnClosing;
        Opened += (_, _) => Draw(fit: true);
        UpdateTitle();
    }

    private static string Mm(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static double Parse(string? text, double fallback) =>
        double.TryParse(text?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : fallback;

    // Seen before any text box (the command line usually has the focus, and a text box takes Ctrl+Z for its own
    // typing): Ctrl+S and F5 always work; Undo, Redo and Esc work on the board unless text is being typed in a box
    // (an empty command line counts as not typing); Delete stays with the text box.
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        var box = FocusManager?.GetFocusedElement() as TextBox;
        var typing = box is not null && !(box == _command && string.IsNullOrEmpty(box.Text));
        var always = e.Key == Key.F5 || e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control;
        if (box is not null && !always && (typing || e.Key == Key.Delete))
            return;
        switch (e.Key, e.KeyModifiers)
        {
            case (Key.F5, _):
                _canvas.FitAll();
                break;
            case (Key.Escape, _):
                if (_editor.Tool is not null)
                    _editor.Tool.Cancel();
                else
                    _editor.SetGroup(null);
                break;
            case (Key.Delete, _) when _editor.Group is not null:
                _editor.DeleteGroup();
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
            // Keys assigned to commands (Options, Assign).
            case var _ when AssignDialog.KeyName(e.Key, e.KeyModifiers) is { } name
                && Assignments.FirstOrDefault(a => a.Key == name) is { } assigned:
                RunCommand(assigned.Command, remember: false);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // The board's keys: the user's, or the defaults when this window has no settings to keep them in.
    private List<FalconEDA.App.Services.KeyAssignment> Assignments =>
        _settings?.BoardKeyAssignments ?? (_localKeys ??= FalconEDA.App.Services.AppSettings.DefaultBoardAssignments());
    private List<FalconEDA.App.Services.KeyAssignment>? _localKeys;

    /// <summary>Options, Assign: the keys that run commands on the board.</summary>
    private async Task AssignAsync()
    {
        var assignments = await new AssignDialog(Assignments, "Assign (board)").ShowDialog<List<FalconEDA.App.Services.KeyAssignment>?>(this);
        if (assignments is not null)
            SetAssignments(assignments);
        _command.Focus();
    }

    private void SetAssignments(List<FalconEDA.App.Services.KeyAssignment> assignments)
    {
        if (_settings is null)
        {
            _localKeys = assignments;
            return;
        }
        _settings.BoardKeyAssignments = assignments;
        try
        {
            _settings.Save();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
        }
    }

    private readonly Avalonia.Threading.DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private BoardSnapshot _liveBase = null!;
    private List<DrcIssue> _live = new();

    private void CheckLive()
    {
        var found = _options.LiveDrc ? FalconEDA.Core.Drc.Live(_document.Board, _liveBase) : new List<DrcIssue>();
        if (found.Count == 0 && _live.Count == 0)
            return;
        _live = found;
        _canvas.PreviewLive = _live;
        Draw(fit: false);
    }

    private void Redraw()
    {
        CheckLive();
        Draw(fit: false);
    }

    private void Draw(bool fit)
    {
        var board = _document.Board;
        _airwires = Ratsnest.Build(board);
        _canvas.PreviewTool = _editor.Tool;
        // While routing pushes others aside, the board is drawn with the pushes made: the pushed tracks and vias show
        // where they go, not where they were.
        var pushes = (_editor.Tool as RouteTool)?.PreviewPushes ?? [];
        // Put back exactly as it was afterwards, the tracks in their order.
        var tracks = pushes.Select(p => p.Signal).Distinct().Select(s => (Signal: s, Wires: s.Wires.ToList())).ToList();
        var vias = pushes.Where(p => p.Moved is not null).Select(p => (p.Moved!.Value.Via, p.Moved.Value.Via.Position)).ToList();
        Graphics view;
        TrackPusher.Apply(pushes);
        try
        {
            view = BoardView.Build(board, _airwires, marks: _options.BoardMarks());
        }
        finally
        {
            foreach (var (signal, wires) in tracks)
            {
                signal.Wires.Clear();
                signal.Wires.AddRange(wires);
            }
            foreach (var (via, at) in vias)
                via.Position = at;
        }
        _canvas.ShowPreview(SheetView.OfGraphics(view), board.Layers, fit);
        var unrouted = _airwires.Select(a => a.Signal).Distinct().Count();
        _status.Text = $"{board.Elements.Count} parts, {board.Signals.Count} signals: "
            + (_airwires.Count == 0 ? "all routed." : $"{_airwires.Count} connection(s) not routed, in {unrouted} signal(s) ({string.Join(", ", _airwires.Select(a => a.Signal).Distinct().Take(6))}{(unrouted > 6 ? ", ..." : "")}).")
            + (_live.Count == 0 ? "" : $" Live DRC: {_live.Count} problem(s) in what you changed, e.g. {_live[0].Text}")
            + (board.CurrentVariant.Length == 0 ? "" : $"  Assembly variant {board.CurrentVariant} ({board.Elements.Values.Count(e => !e.Populate)} not fitted).");

        // The tool buttons, layer and undo follow the editor (a right-click while routing changes the layer).
        _ripupBar.IsVisible = _editor.Tool is BoardRipupTool;
        foreach (var (mode, button) in _ripupModes)
            button.Classes.Set("on", mode == _editor.RipupMode);
        var active = _editor.Tool switch
        {
            BoardRipupTool => "Ripup",
            MeanderTool => "Meander",
            BoardMoveTool => "Move",
            RouteTool => "Route",
            BoardSplitTool => "Split",
            DrawLineTool => "Wire",
            CircleTool => "Circle",
            DimensionTool => "Dimension",
            RectTool => "Rect",
            BoardPolygonTool => "Polygon",
            PlaceTextTool => "Text",
            BoardClickTool click => click.Prompt.Split(':')[0] switch
            {
                "ROTATE" => "Rotate", "MIRROR" => "Mirror", "VIA" => "Via", "DELETE" => "Delete", "RIPUP" => "Ripup", "SHOW" => "Show",
                "INFO" => "Info", "NAME" => "Name", "VALUE" => "Value", "SMASH" => "Smash", "HOLE" => "Hole",
                "MITER" => "Miter", "OPTIMIZE" => "Optimize", "LOCK" => "Lock", _ => "",
            },
            _ => "",
        };
        if (active != "Show")
        {
            _canvas.PreviewHighlight = _drc is null ? null : _canvas.PreviewHighlight;
        }
        foreach (var (name, button) in _toolButtons)
            button.Classes.Set("on", name == active);
        if (_layerNumbers.IndexOf(_editor.Layer) is var index and >= 0 && _layer.SelectedIndex != index)
            _layer.SelectedIndex = index;
        foreach (var control in _undo)
            control.IsEnabled = _editor.CanUndo;
        foreach (var control in _redo)
            control.IsEnabled = _editor.CanRedo;
        if (_document.IsModified != _editor.IsModified)
        {
            _document.IsModified = _editor.IsModified;
            UpdateTitle();
        }
    }

    private void UpdateTitle() => Title = $"FalconEDA board - {System.IO.Path.GetFileNameWithoutExtension(_document.Path)}{(_document.IsModified ? " *" : "")}";

    /// <summary>The board's file.</summary>
    public string FilePath => System.IO.Path.GetFullPath(_document.Path);

    /// <summary>Saved under another name: the old full path and the new one.</summary>
    public event Action<string, string>? SavedAs;

    /// <summary>
    /// Saves the board under another name (the schematic's Save As takes its board along): from now on the window
    /// is that file. False if it could not be saved.
    /// </summary>
    public bool SaveAs(string path)
    {
        var old = FilePath;
        try
        {
            _document.IsModified = _editor.IsModified;
            _document.Save(path);
            _editor.IsModified = _document.IsModified = false;
            UpdateTitle();
            _message.Text = $"Saved {_document.Path}";
            _editor.DesignFolder = System.IO.Path.GetDirectoryName(FilePath);
            SavedAs?.Invoke(old, FilePath);
            return true;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _message.Text = "Could not save: " + ex.Message;
            return false;
        }
    }

    /// <summary>Asks for a name and saves the board there; the schematic open with it is saved with the same name.</summary>
    // File, Execute script / Run ULP: a file picked, then SCRIPT or RUN with it.
    private async Task PickAndRunAsync(string title, string kind, string pattern, string command)
    {
        var folders = command == "RUN" ? _editor.UlpFolders : _editor.ScriptFolders;
        var start = folders.FirstOrDefault(System.IO.Directory.Exists) ?? System.IO.Path.GetDirectoryName(FilePath);
        var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = title,
            SuggestedStartLocation = start is null ? null : await Avalonia.Platform.Storage.StorageProviderExtensions.TryGetFolderFromPathAsync(StorageProvider, start),
            FileTypeFilter = [new Avalonia.Platform.Storage.FilePickerFileType(kind) { Patterns = [pattern] }],
        });
        if (files.Count > 0 && Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(files[0]) is { } path)
            RunCommand($"{command} '{path}'");
    }

    private async Task SaveAsAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = "Save board as",
            SuggestedFileName = System.IO.Path.GetFileName(_document.Path),
            DefaultExtension = "brd",
            FileTypeChoices = [new Avalonia.Platform.Storage.FilePickerFileType("Eagle board") { Patterns = ["*.brd"] }],
        });
        if (file is not null && Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(file) is { } path)
            SaveAs(path);
    }

    private DrcWindow? _drc;

    private void RunCommand(string text, bool remember = true)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        if (remember)
        {
            _history.Add(text);
            _historyAt = _history.Count;
        }
        try
        {
            var said = _editor.Execute(text);
            if (said.Length > 0)
                _message.Text = said;
            _command.Text = "";
        }
        catch (CommandException ex)
        {
            _message.Text = "Error: " + ex.Message;
            FalconEDA.App.Services.Sounds.Failed(_options);
        }
        Draw(fit: false);
    }

    private readonly StackPanel _ripupBar = new() { Orientation = Orientation.Horizontal, Spacing = 2, IsVisible = false };
    private readonly Dictionary<RipupMode, Button> _ripupModes = new();

    // RIPUP in a mode: the tool starts (or goes on) with it.
    private void Ripup(RipupMode mode)
    {
        _editor.RipupMode = mode;
        if (_editor.Tool is not BoardRipupTool)
            _editor.StartRipup();
        _message.Text = _editor.Tool?.Prompt ?? "";
    }

    private async Task RipupAllAsync()
    {
        var count = _document.Board.Signals.Sum(s => s.Wires.Count(w => w.Layer is >= 1 and <= 16) + s.Vias.Count);
        if (count == 0 || await new ConfirmDialog("Ripup", $"Take up all {count} tracks and vias of the board? (Undo brings them back.)", "Ripup all").ShowDialog<bool>(this))
            _editor.RipupAll();
    }

    // RATSNEST: the polygons poured as they are now; the airwires follow.
    private void Pour()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        PolygonPour.Pour(_document.Board);
        Draw(fit: false);
        _message.Text = $"Polygons poured ({_document.Board.Poured.Values.Sum(a => a.Count)} areas) in {watch.ElapsedMilliseconds} ms.";
    }

    // The RATSNEST command: pours the polygons, unless the settings say it only draws the board again.
    private void RatsnestCommand()
    {
        if (_options.RatsnestPours)
        {
            Pour();
            return;
        }
        Draw(fit: false);
        _message.Text = "Airwires drawn again; polygons not poured (RATSNEST pours polygons is off in Options, Settings).";
    }

    // The settings the autorouter last ran with, for the next time in this session.
    private static AutorouteOptions? _autoroute;

    /// <summary>AUTO: the settings (when no signals are named), then the routing, undone as one step.</summary>
    private async System.Threading.Tasks.Task AutorouteAsync(string names)
    {
        var board = _document.Board;
        // The first time: the layers and directions the board's own autorouter settings give (Eagle's PrefDir).
        _autoroute ??= SavedAutorouteLayers() is { Count: > 0 } saved ? new AutorouteOptions { Layers = saved } : null;
        AutorouteOptions? options;
        if (names.Length == 0)
        {
            options = await new AutorouteDialog(board, _autoroute).ShowDialog<AutorouteOptions?>(this);
            if (options is null)
                return;
        }
        else
        {
            var wanted = names == "*" ? null : names.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var unknown = wanted?.Where(n => !board.Signals.Any(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase))).ToList() ?? [];
            if (unknown.Count > 0)
            {
                _message.Text = $"AUTO: there is no signal {string.Join(", ", unknown)}.";
                return;
            }
            var last = _autoroute ?? new AutorouteOptions();
            options = new AutorouteOptions
            {
                Layers = last.Layers, Grid = last.Grid, ViaCost = last.ViaCost, TimeLimit = last.TimeLimit,
                NarrowIntoPads = last.NarrowIntoPads, Signals = wanted,
            };
        }
        _autoroute = options;

        var (plan, error) = await AutorouteProgress.RunAsync(this, board, options);
        if (plan is null)
        {
            _message.Text = $"The autorouter stopped: {error}";
            return;
        }
        if (plan.Additions.Count > 0)
            _editor.Edit(plan.Apply);
        Draw(fit: false);
        var result = plan.Result;
        _message.Text = result.Connections == 0
            ? "Nothing to route: every connection is routed already."
            : $"Autorouter: {result}." + (result.Unrouted.Count > 0 ? $" Not routed: {string.Join(", ", result.Unrouted)}." : "");
    }

    // The board's <autorouter> pass "Default": PrefDir.n is 0 (off), a (any), - (horizontal), | (vertical), / or \.
    private Dictionary<int, RouteDirection>? SavedAutorouteLayers()
    {
        var pass = _document.Document.Root?.Element("drawing")?.Element("board")?.Element("autorouter")?.Elements("pass")
            .FirstOrDefault(p => (string?)p.Attribute("name") == "Default");
        if (pass is null)
            return null;
        var copper = CopperGeometry.CopperLayers(_document.Board);
        var layers = new Dictionary<int, RouteDirection>();
        foreach (var param in pass.Elements("param"))
        {
            var name = (string?)param.Attribute("name") ?? "";
            if (!name.StartsWith("PrefDir.", StringComparison.Ordinal) || !int.TryParse(name[8..], out var layer) || !copper.Contains(layer))
                continue;
            var direction = ((string?)param.Attribute("value") ?? "0") switch
            {
                "0" => RouteDirection.Off,
                "-" => RouteDirection.Horizontal,
                "|" => RouteDirection.Vertical,
                _ => RouteDirection.Any,
            };
            if (direction != RouteDirection.Off)
                layers[layer] = direction;
        }
        return layers;
    }

    private void Unpour()
    {
        _document.Board.Poured.Clear();
        Draw(fit: false);
        _message.Text = "Polygons shown as outlines again.";
    }

    private void Drc()
    {
        var issues = FalconEDA.Core.Drc.Check(_document.Board, texts: new FalconEDA.App.Services.SkiaTextOutliner());
        Draw(fit: false);
        if (_drc is null)
        {
            _drc = new DrcWindow(issue =>
            {
                // The copper concerned, hatched in a white frame, as in Eagle; a marker where there is no shape.
                _canvas.PreviewMarker = issue.At;
                _canvas.PreviewHighlight = issue.Outline;
                _canvas.PreviewHighlightFramed = true;
                _canvas.PreviewHighlightLayer = issue.Layer;
                if (issue.Outline.Count > 0)
                {
                    var all = issue.Outline.SelectMany(o => o).ToList();
                    _canvas.ShowArea(new FalconEDA.Core.Point(all.Min(p => p.X), all.Min(p => p.Y)), new FalconEDA.Core.Point(all.Max(p => p.X), all.Max(p => p.Y)));
                }
                else
                    _canvas.ShowPoint(issue.At);
            }, Drc, Approve);
            _drc.Closed += (_, _) =>
            {
                _drc = null;
                _canvas.PreviewMarker = null;
                _canvas.PreviewHighlight = null;
                _canvas.InvalidateVisual();
            };
            _drc.Show(this);
        }
        _drc.Show(issues);
        _drc.Activate();
        _lastDrc = issues;
        var errors = issues.Count(i => !i.Approved);
        _message.Text = (errors == 0 ? "DRC: no errors." : $"DRC: {errors} error(s).") + (issues.Count > errors ? $" {issues.Count - errors} approved." : "");
    }

    private IReadOnlyList<DrcIssue> _lastDrc = [];

    // Approve (or take back) a DRC finding: kept in the board's approved list, saved with it.
    private void Approve(DrcIssue issue, bool approve)
    {
        var board = _document.Board;
        if (approve)
        {
            if (!board.ApprovedErrors.Contains(issue.Hash))
                board.ApprovedErrors.Add(issue.Hash);
        }
        else if (!board.ApprovedErrors.Remove(issue.Hash) && issue.ApprovedImported)
        {
            // Approved in the imported file, known there by kind and layer only: one approval of that kind less.
            var one = board.ApprovedErrors.FirstOrDefault(h => h.StartsWith($"{issue.Code},{issue.Layer},", StringComparison.Ordinal));
            if (one is not null)
                board.ApprovedErrors.Remove(one);
        }
        FalconEDA.Core.Drc.MarkApproved(board, _lastDrc);
        _lastDrc = _lastDrc.OrderBy(i => i.Approved).ToList();
        _editor.IsModified = true;
        _drc?.Show(_lastDrc);
        Draw(fit: false);
    }

    // The design rules: changed through the undo history, so Undo takes them back; Check runs the DRC with them.
    private async Task DesignRulesAsync()
    {
        if (await new DesignRulesDialog(_document.Board.Rules).ShowDialog<DesignRulesResult?>(this) is not { } result)
            return;
        var rules = _document.Board.Rules;
        if (!rules.SameAs(result.Rules))
        {
            _editor.Edit(() => rules.CopyFrom(result.Rules));
            _message.Text = "Design rules changed." + (_document.Board.Poured.Count > 0 ? " Pour the polygons again (RATSNEST) to use them in the pour." : "");
        }
        if (result.Check)
            Drc();
    }

    private async Task CamAsync() => await new CamDialog(_document.Board, _document.Path).ShowDialog(this);

    private async Task PlacementAsync() =>
        await new PlacementWindow(_document.Board, System.IO.Path.GetFileNameWithoutExtension(_document.Path)).ShowDialog(this);

    private async Task SwitchToSchematicAsync()
    {
        if (SchematicRequested is null)
        {
            _message.Text = "Open this board from the schematic window to switch between them.";
            return;
        }
        if (await SchematicRequested() is { } message)
            _message.Text = message;
    }

    private void ShowTop() => Show(TopLayers);
    private void ShowBottom() => Show(BottomLayers);
    private void ShowAll() => Show(_layers.Select(l => l.Number).ToArray());

    private void Show(IReadOnlyCollection<int> visible)
    {
        foreach (var layer in _layers)
            layer.Visible = visible.Contains(layer.Number);
        Draw(fit: false);
    }

    private async Task LayersAsync()
    {
        // Inner copper layers the layer setup leaves out are not listed.
        var stack = CopperGeometry.CopperLayers(_document.Board);
        bool InUse(Layer l) => l.Number is >= 17 and <= 52 or >= 100 || stack.Contains(l.Number);
        // Each tick shows at once; Cancel brings back what was shown.
        var visible = await new LayersDialog(_document.Board.Layers, InUse, Show).ShowDialog<List<int>?>(this);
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

    private void Save() => Save(raise: true);

    private void Save(bool raise)
    {
        try
        {
            _document.IsModified = _editor.IsModified;
            _document.Save();
            _editor.IsModified = _document.IsModified = false;
            UpdateTitle();
            _message.Text = $"Saved {_document.Path}";
            if (raise)
                Saved?.Invoke();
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
