using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Avalonia.Threading;
using FalconEDA.App.Services;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.App.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly List<string> _history = new();
    private int _historyIndex;
    private Point _cursor;
    private ITool? _lastTool;

    [ObservableProperty]
    private string _commandText = "";

    [ObservableProperty]
    private string _status = "Type a command, or pick a tool on the left.";

    [ObservableProperty]
    private string _coordinates = "";

    [ObservableProperty]
    private string _title = "";

    [ObservableProperty]
    private IReadOnlyList<Layer> _layers = Array.Empty<Layer>();

    [ObservableProperty]
    private Layer? _activeLayer;

    [ObservableProperty]
    private IReadOnlyList<string> _sheetNames = Array.Empty<string>();

    /// <summary>The toolbar's variant box: the default and the assembly variants, shown once there are any.</summary>
    public const string DefaultVariant = "(default)";

    [ObservableProperty]
    private IReadOnlyList<string> _variantChoices = [DefaultVariant];

    [ObservableProperty]
    private string? _selectedVariant = DefaultVariant;

    [ObservableProperty]
    private bool _hasVariants;

    private bool _showingVariant;

    partial void OnSelectedVariantChanged(string? value)
    {
        if (_showingVariant || value is null)
            return;
        var name = value == DefaultVariant ? "" : value;
        if (name != Editor.Schematic.CurrentVariant)
            Execute($"VARIANT '{name}'");
    }

    // NET and WIRE options shown in the parameter toolbar while drawing, as in Eagle.
    [ObservableProperty]
    private bool _showWireOptions;

    // While LABEL runs: plain or cross-reference, direction, size, ratio and font.
    [ObservableProperty] private bool _showLabelOptions;
    [ObservableProperty] private bool _labelPlain = true;
    [ObservableProperty] private bool _labelXref;
    [ObservableProperty] private bool _labelR0 = true;
    [ObservableProperty] private bool _labelR90;
    [ObservableProperty] private bool _labelR180;
    [ObservableProperty] private bool _labelR270;
    [ObservableProperty] private string _labelSizeText = "0.07";
    [ObservableProperty] private int _labelRatio = 8;
    [ObservableProperty] private string _labelFont = "proportional";

    public IReadOnlyList<int> LabelRatios { get; } = Enumerable.Range(0, 32).ToList();
    public IReadOnlyList<string> LabelFonts { get; } = ["vector", "proportional", "fixed"];

    [RelayCommand]
    private void SetLabelXref(string xref)
    {
        Editor.LabelStyle.Xref = xref == "true";
        Editor.NotifyChanged();
    }

    [RelayCommand]
    private void SetLabelAngle(string angle)
    {
        Editor.LabelStyle.Angle = double.Parse(angle, CultureInfo.InvariantCulture);
        Editor.NotifyChanged();
    }

    // The size is typed in the grid unit, like the coordinates.
    partial void OnLabelSizeTextChanged(string value)
    {
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var size) && size > 0)
            Editor.LabelStyle.Size = size * Editor.Grid.Unit.ToMm();
    }

    partial void OnLabelRatioChanged(int value) => Editor.LabelStyle.Ratio = value;

    partial void OnLabelFontChanged(string value) => Editor.LabelStyle.Font = value;

    // The buttons follow the style (a right click turns the label, LABEL XREF R90 sets it from the command line).
    private void ShowLabelStyle()
    {
        var style = Editor.LabelStyle;
        ShowLabelOptions = Editor.Tool is LabelTool;
        LabelXref = style.Xref;
        LabelPlain = !style.Xref;
        LabelR0 = style.Angle == 0;
        LabelR90 = style.Angle == 90;
        LabelR180 = style.Angle == 180;
        LabelR270 = style.Angle == 270;
        // The size box shows the style's size, unless what is typed there already says it (or is being typed).
        var unit = Editor.Grid.Unit.ToMm();
        if (!ShowLabelOptions || double.TryParse(LabelSizeText, NumberStyles.Float, CultureInfo.InvariantCulture, out var typed)
            && Math.Abs(typed * unit - style.Size) > 1e-6)
            LabelSizeText = (style.Size / unit).ToString("0.####", CultureInfo.InvariantCulture);
    }

    // While TEXT runs: size, ratio, font, alignment and the distance between lines.
    [ObservableProperty] private bool _showTextOptions;
    [ObservableProperty] private string _textSizeText = "0.07";
    [ObservableProperty] private int _textRatio = 8;
    [ObservableProperty] private string _textFont = "proportional";
    [ObservableProperty] private string _textAlign = "bottom-left";
    [ObservableProperty] private int _textLineDistance = 50;

    public IReadOnlyList<string> TextAligns { get; } = CommandExecutor.AlignNames;
    public IReadOnlyList<int> TextLineDistances { get; } = [0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 150, 200];

    partial void OnTextSizeTextChanged(string value)
    {
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var size) && size > 0)
            Editor.TextStyle.Size = size * Editor.Grid.Unit.ToMm();
    }

    partial void OnTextRatioChanged(int value) => Editor.TextStyle.Ratio = value;
    partial void OnTextFontChanged(string value) => Editor.TextStyle.Font = value;
    partial void OnTextAlignChanged(string value) => Editor.TextStyle.Align = Align.Parse(value);
    partial void OnTextLineDistanceChanged(int value) => Editor.TextStyle.LineDistance = value;

    private void ShowTextStyle()
    {
        ShowTextOptions = Editor.Tool is TextTool;
        var unit = Editor.Grid.Unit.ToMm();
        var size = Editor.TextStyle.Size;
        if (!ShowTextOptions || double.TryParse(TextSizeText, NumberStyles.Float, CultureInfo.InvariantCulture, out var typed)
            && Math.Abs(typed * unit - size) > 1e-6)
            TextSizeText = (size / unit).ToString("0.####", CultureInfo.InvariantCulture);
    }

    [ObservableProperty]
    private bool _showNetClass;

    [ObservableProperty]
    private BendOption? _selectedBend;

    [ObservableProperty]
    private string _selectedLineStyle = "continuous";

    [ObservableProperty]
    private IReadOnlyList<NetClass> _netClasses = Array.Empty<NetClass>();

    [ObservableProperty]
    private NetClass? _selectedNetClass;

    [ObservableProperty]
    private bool _miterRound = true;

    [ObservableProperty]
    private bool _miterStraight;

    [ObservableProperty]
    private string _miterRadiusText = "0";

    /// <summary>The bends of NET and WIRE with a small drawing of each, in Eagle's order (SET WIRE_BEND).</summary>
    public IReadOnlyList<BendOption> Bends => BendList;

    /// <summary>The bends with their drawings, shared with the board editor.</summary>
    public static IReadOnlyList<BendOption> BendList { get; } =
    [
        new(WireBend.HorizontalThenVertical, "M3,20 H19 V4", "Horizontal, then vertical"),
        new(WireBend.StraightThen45, "M2,20 H8 L20,8", "Straight, then 45°"),
        new(WireBend.Direct, "M3,21 L21,3", "Direct"),
        new(WireBend.Diagonal45ThenStraight, "M3,20 L13,10 H21", "45°, then straight"),
        new(WireBend.VerticalThenHorizontal, "M3,21 V5 H19", "Vertical, then horizontal"),
        new(WireBend.QuarterCircle, "M3,21 A16,16 0 0 1 19,5", "Quarter circle"),
    ];

    public IReadOnlyList<string> LineStyles => Editor.LineStyles;

    partial void OnSelectedBendChanged(BendOption? value)
    {
        if (value is not null && Editor.Bend != value.Bend)
            Editor.Bend = value.Bend;
    }

    partial void OnSelectedLineStyleChanged(string value) => Editor.LineStyle = value;

    partial void OnSelectedNetClassChanged(NetClass? value)
    {
        if (value is not null)
            Editor.NetClass = value.Number;
    }

    [RelayCommand]
    private void SetMiter(string style)
    {
        MiterRound = style == "Round";
        MiterStraight = !MiterRound;
        Editor.Miter = MiterRound ? MiterStyle.Round : MiterStyle.Straight;
        Editor.NotifyChanged();
    }

    // The corner radius is typed in the grid unit, like the coordinates.
    partial void OnMiterRadiusTextChanged(string value)
    {
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var radius) && radius >= 0)
        {
            Editor.MiterRadius = radius * Editor.Grid.Unit.ToMm();
            Editor.NotifyChanged();
        }
    }

    /// <summary>The sheet list as in Eagle: "new", "remove", then the sheets; this is the index in that list.</summary>
    [ObservableProperty]
    private int _sheetChoice;

    private const int FirstSheetChoice = 2;

    /// <summary>Raised by "remove" in the sheet list: the window asks before the sheet is removed.</summary>
    public event Action<int, string>? RemoveSheetRequested;

    /// <summary>Raised after the schematic was saved to this path (the board of it is saved with it).</summary>
    public event Action<string>? Saved;

    public MainViewModel()
    {
        Editor.Options = Settings.Editor;
        Editor.Changed += OnEditorChanged;
        Editor.SaveRequested += OnSaveRequested;
        Editor.LibraryProvider = Libraries;
        Libraries.Progress += (done, total) =>
        {
            if (done % 25 == 0 || done == total)
                Dispatcher.UIThread.Post(() =>
                {
                    if (Editor.Tool is null)
                        Status = $"Reading libraries: {done}/{total}";
                });
        };
        RefreshSchematic();
        IndexLibraries();
    }

    public AppSettings Settings { get; } = AppSettings.Load();

    public LibraryCatalog Libraries { get; } = new();

    public void SetLibraryFolders(List<string> folders)
    {
        Settings.LibraryFolders = folders;
        Settings.Save();
        IndexLibraries();
    }

    /// <summary>Reads the library folders in the background; the status bar shows progress.</summary>
    private void IndexLibraries()
    {
        void Show(string text) => Dispatcher.UIThread.Post(() =>
        {
            if (Editor.Tool is null)
                Status = text;
        });

        Libraries.BuildAsync(Settings.LibraryFolders).ContinueWith(_ =>
            Show($"{Libraries.Index.Paths.Count} libraries, {Libraries.Index.Entries.Count} devices"));
    }

    public Editor Editor { get; } = new();

    /// <summary>Raised when the schematic needs a file name; the window answers with a save dialog.</summary>
    public event Action? SaveAsRequested;

    partial void OnActiveLayerChanged(Layer? value)
    {
        if (value is not null)
            Editor.ActiveLayer = value.Number;
    }

    partial void OnSheetChoiceChanged(int value)
    {
        if (value < 0 || value == Editor.SheetIndex + FirstSheetChoice)
            return;

        var count = Editor.Schematic.Sheets.Count;
        if (value == 0)
        {
            Execute($"EDIT .s{count + 1}");
        }
        else if (value == 1)
        {
            if (count == 1)
                Status = "The last sheet cannot be removed.";
            else
                RemoveSheetRequested?.Invoke(Editor.SheetIndex + 1, SheetNames[Editor.SheetIndex + FirstSheetChoice]);
        }
        else
        {
            Execute($"EDIT .s{value - FirstSheetChoice + 1}");
        }

        // "new" and "remove" are actions, not places: the list shows the sheet again.
        Dispatcher.UIThread.Post(UpdateSheetNames);
    }

    /// <summary>The sheet list: "new", "remove", then each sheet as 1/4 with its description, as in Eagle.</summary>
    private void UpdateSheetNames()
    {
        var sheets = Editor.Schematic.Sheets;
        var names = new List<string> { "new", "remove" };
        names.AddRange(sheets.Select((s, i) => $"{i + 1}/{sheets.Count} {s.Title.Split('\n')[0].Trim()}".TrimEnd()));
        if (!names.SequenceEqual(SheetNames))
            SheetNames = names;
        SheetChoice = Editor.SheetIndex + FirstSheetChoice;
    }

    /// <summary>File, New: an empty schematic with one sheet.</summary>
    public void NewFile()
    {
        Editor.Load(Schematic.CreateNew(), null);
        RefreshSchematic();
        Status = "New schematic";
    }

    public void OpenFile(string path)
    {
        try
        {
            Editor.Load(EagleSchematicReader.Read(path), path);
            RefreshSchematic();
            Settings.AddRecent(path);
            Status = $"Opened {path}";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Xml.XmlException or FormatException)
        {
            Status = $"Could not open {Path.GetFileName(path)}: {ex.Message}";
        }
    }

    /// <summary>Saves to <paramref name="path"/>; returns false and shows why if it failed.</summary>
    public bool SaveFile(string path)
    {
        try
        {
            EagleSchematicWriter.Save(Editor.Schematic, path);
            Editor.MarkSaved(path);
            Saved?.Invoke(path);
            RefreshSchematic();
            Settings.AddRecent(path);
            Status = $"Saved {path}";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Could not save {Path.GetFileName(path)}: {ex.Message}";
            return false;
        }
    }

    private void OnSaveRequested(string? path)
    {
        if (path is null)
        {
            if (Editor.FilePath is { } current)
                SaveFile(current);
            else
                SaveAsRequested?.Invoke();
            return;
        }

        // A bare name is saved next to the current file, as .sch.
        if (!Path.IsPathRooted(path))
            path = Path.Combine(Path.GetDirectoryName(Editor.FilePath) ?? Environment.CurrentDirectory, path);
        if (!Path.HasExtension(path))
            path += ".sch";
        SaveFile(path);
    }

    /// <summary>Enter on the command line.</summary>
    [RelayCommand]
    private void RunCommand()
    {
        var text = CommandText.Trim();
        CommandText = "";
        if (text.Length == 0)
            return;

        _history.Add(text);
        _historyIndex = _history.Count;
        Execute(text);
    }

    /// <summary>Toolbar buttons and menus run the same text commands as the command line.</summary>
    [RelayCommand]
    private void RunText(string text) => Execute(text);

    /// <summary>An entry of the right-click menu on a part: the command for that part only.</summary>
    public void RunOnPart(string command, FalconEDA.Core.Point p, double radius)
    {
        _lastMessage = null;
        try
        {
            var result = PartMenu.Run(Editor, command, p, radius);
            // A one-click command ends at once; keep what it said (SHOW) instead of an empty status.
            Status = result.Length > 0 ? result : Editor.Tool?.Prompt ?? _lastMessage ?? "";
        }
        catch (Exception ex) when (ex is FormatException or CommandException)
        {
            Fail(ex.Message);
        }
    }

    private string? _lastMessage;

    /// <summary>Esc: cancels the command in progress, or else clears the group.</summary>
    [RelayCommand]
    private void Cancel()
    {
        if (Editor.Tool is { } tool)
        {
            tool.Cancel();
        }
        else if (!Editor.Highlight.IsEmpty || Editor.Marker is not null)
        {
            Editor.ClearHighlight();
        }
        else if (!Editor.Selection.IsEmpty)
        {
            Editor.Selection.Clear();
            Editor.NotifyChanged();
        }
        if (Editor.Tool is null)
            Status = "";
    }

    /// <summary>The Del key and Edit, Delete group.</summary>
    [RelayCommand]
    private void DeleteSelection()
    {
        if (Editor.Selection.IsEmpty)
        {
            Status = "Nothing selected: drag a rectangle to select a group.";
            return;
        }
        var count = Editor.Selection.Count;
        CommandExecutor.DeleteSelection(Editor);
        Status = $"Deleted {count} object(s)";
    }

    [RelayCommand]
    private void HistoryPrevious()
    {
        if (_historyIndex > 0)
            CommandText = _history[--_historyIndex];
    }

    [RelayCommand]
    private void HistoryNext()
    {
        if (_historyIndex < _history.Count - 1)
        {
            CommandText = _history[++_historyIndex];
        }
        else
        {
            _historyIndex = _history.Count;
            CommandText = "";
        }
    }

    public void UpdateCursor(Point p)
    {
        _cursor = p;
        UpdateCoordinates();
    }

    private void Execute(string text)
    {
        // GRID alone opens the grid window; GRID; shows or hides the grid, as in Eagle.
        if (text.Trim().Equals("GRID", StringComparison.OrdinalIgnoreCase))
        {
            Editor.RequestGrid();
            return;
        }
        try
        {
            foreach (var command in CommandParser.Parse(text))
                Status = CommandExecutor.Execute(Editor, command);
        }
        catch (Exception ex) when (ex is FormatException or CommandException)
        {
            Fail(ex.Message);
        }
    }

    /// <summary>A command failed: why, in the status line, with a beep if set so.</summary>
    public void Fail(string message)
    {
        Status = "Error: " + message;
        Services.Sounds.Failed(Settings.Editor);
    }

    private void OnEditorChanged()
    {
        // A tool's message (what SHOW found) first; while a tool runs its prompt is the status;
        // when it ends by itself (PASTE after placing), clear it.
        if (Editor.Message is { } message)
        {
            Status = message;
            Editor.Message = null;
            _lastMessage = message;
        }
        else if (Editor.Tool is { } tool)
            Status = tool.Prompt;
        else if (_lastTool is not null)
            Status = "";
        _lastTool = Editor.Tool;
        ShowWireOptions = Editor.Tool is PolylineTool or SplitTool;
        ShowLabelStyle();
        ShowTextStyle();
        ShowNetClass = Editor.Tool is PolylineTool { IsNet: true };
        // LAYER and CLASS change the lists and the choices; the toolbar follows.
        var layers = DrawingLayers();
        if (!layers.Select(l => (l.Number, l.Name, l.Color)).SequenceEqual(_shownLayers))
        {
            _shownLayers = layers.Select(l => (l.Number, l.Name, l.Color)).ToList();
            Layers = layers;
        }
        if (ActiveLayer?.Number != Editor.ActiveLayer && Layers.FirstOrDefault(l => l.Number == Editor.ActiveLayer) is { } active)
            ActiveLayer = active;
        // The variant box follows VARIANT and undo.
        _showingVariant = true;
        try
        {
            var variants = Editor.Schematic.Variants.Prepend(DefaultVariant).ToList();
            if (!variants.SequenceEqual(VariantChoices))
                VariantChoices = variants;
            HasVariants = Editor.Schematic.Variants.Count > 0;
            var current = Editor.Schematic.CurrentVariant.Length == 0 ? DefaultVariant : Editor.Schematic.CurrentVariant;
            if (SelectedVariant != current)
                SelectedVariant = current;
        }
        finally
        {
            _showingVariant = false;
        }
        if (!Editor.Schematic.NetClasses.SequenceEqual(NetClasses))
            NetClasses = Editor.Schematic.NetClasses.ToList();
        if (SelectedNetClass?.Number != Editor.NetClass)
            SelectedNetClass = NetClasses.FirstOrDefault(c => c.Number == Editor.NetClass) ?? NetClasses.FirstOrDefault();
        if (SelectedBend?.Bend != Editor.Bend)
            SelectedBend = Bends.First(b => b.Bend == Editor.Bend);
        UpdateSheetNames();
        UpdateTitle();
        UpdateCoordinates();
    }

    /// <summary>Updates everything that depends on which schematic is loaded.</summary>
    private List<(int, string, int)> _shownLayers = [];

    /// <summary>The layers drawing goes on in a schematic: 90 to 97, and user layers from 100.</summary>
    private List<Layer> DrawingLayers() => Editor.Schematic.Layers.Where(l => Schematic.IsSchematicLayer(l) || l.Number >= 100).ToList();

    private void RefreshSchematic()
    {
        var schematic = Editor.Schematic;

        // Only the schematic layers and user layers are offered: below 90 belong to boards, 98 and 99 are not drawn on.
        Layers = DrawingLayers();
        ActiveLayer = Layers.FirstOrDefault(l => l.Number == Sheet.NetLayer) ?? Layers.FirstOrDefault();

        NetClasses = schematic.NetClasses.ToList();
        SelectedNetClass = NetClasses.FirstOrDefault(c => c.Number == Editor.NetClass) ?? NetClasses.FirstOrDefault();
        SelectedBend ??= Bends.First(b => b.Bend == Editor.Bend);

        UpdateSheetNames();

        UpdateTitle();
        UpdateCoordinates();
    }

    // A star marks unsaved changes.
    private void UpdateTitle()
    {
        var name = Editor.FilePath is { } path ? Path.GetFileName(path) : "untitled";
        Title = $"FalconEDA - {name}{(Editor.IsModified ? " *" : "")}";
    }

    // Same idea as Eagle's coordinate box: grid size, then the cursor in grid units.
    private void UpdateCoordinates()
    {
        var grid = Editor.Grid;
        var factor = grid.Unit.ToMm();
        Coordinates = $"{Format(grid.Size)} {grid.Unit.Name()} ({Format(_cursor.X / factor)} {Format(_cursor.Y / factor)})";
        // With a MARK: relative to it, and polar (distance, angle), as Eagle shows them.
        if (Editor.Mark is { } mark)
        {
            var d = _cursor - mark;
            var angle = Math.Atan2(d.Y, d.X) * 180 / Math.PI;
            Coordinates += $"  R ({Format(d.X / factor)} {Format(d.Y / factor)})  P ({Format(Math.Sqrt(d.X * d.X + d.Y * d.Y) / factor)} {Format(angle < 0 ? angle + 360 : angle)}°)";
        }
    }

    private static string Format(double value) => (Math.Round(value, 3) + 0.0).ToString("0.0##", CultureInfo.InvariantCulture);
}

/// <summary>One bend in the bend list: the bend, its drawing (24 x 24) and its name.</summary>
public sealed record BendOption(WireBend Bend, string IconData, string Name)
{
    public Avalonia.Media.Geometry Icon { get; } = Avalonia.Media.Geometry.Parse(IconData);
}
