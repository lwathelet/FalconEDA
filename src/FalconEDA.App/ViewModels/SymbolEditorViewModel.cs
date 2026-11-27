using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FalconEDA.Commands;
using FalconEDA.Core;

namespace FalconEDA.App.ViewModels;

/// <summary>
/// The symbol and package editor: one symbol or package on a sheet, edited with the schematic's drawing commands
/// plus PIN (symbols) or PAD, SMD and HOLE (packages), with the options new pins or pads get, as Eagle's
/// parameter toolbar.
/// </summary>
public sealed partial class SymbolEditorViewModel : ObservableObject
{
    private ITool? _lastTool;

    public SymbolEditorViewModel(Schematic symbol, string libraryName)
    {
        LibraryName = libraryName;
        // Every layer shows, whatever the library file last had hidden (DISPLAY hides them again).
        foreach (var layer in symbol.Layers)
            layer.Visible = true;
        Editor.Load(symbol, null);
        IsPackage = Editor.Sheet.IsPackage;
        Execute(IsPackage ? "GRID MM 0.1" : "GRID INCH 0.1");
        // A package is drawn on the board layers (Top to tDocu and user layers), a symbol on the schematic layers.
        Layers = IsPackage
            ? symbol.Layers.Where(l => l.Number is >= 1 and <= 52 or >= 100).ToList()
            : symbol.Layers.Where(Schematic.IsSchematicLayer).ToList();
        ActiveLayer = Layers.FirstOrDefault(l => l.Number == (IsPackage ? 21 : Sheet.SymbolLayer)) ?? Layers.FirstOrDefault();
        Editor.Changed += OnEditorChanged;
        Status = IsPackage
            ? "Place pads with PAD, SMD and HOLE; draw on tPlace (21) and tDocu (51); TEXT >NAME and >VALUE go on tNames and tValues. Ctrl+S saves."
            : "Draw with LINE, ARC, CIRCLE, RECT, POLYGON and TEXT; place pins with PIN. Ctrl+S writes the symbol into the library and saves it.";
        UpdateCoordinates(null);
    }

    public Editor Editor { get; } = new();
    public string LibraryName { get; }
    public string SymbolName => Editor.Schematic.Name;

    public void OnTitleChanged() => OnPropertyChanged(nameof(Title));

    public bool IsPackage { get; }
    public bool IsSymbol => !IsPackage;

    public string CommandHint => IsPackage
        ? "Type a command, e.g. SMD 1.2 0.6 -50 R90 (0 0); PAD 1.6 SQUARE (2.54 0); CHANGE DRILL 1"
        : "Type a command, e.g. PIN 'A' IN (0 0); or CHANGE DIRECTION OUT";

    public string Title => $"FalconEDA {(IsPackage ? "package" : "symbol")} {SymbolName} - {LibraryName}{(Editor.IsModified ? " *" : "")}";

    // ---- Pad options (packages), in mm ----

    public IReadOnlyList<string> PadShapes => PadOptions.Shapes;
    public IReadOnlyList<string> SmdLayers { get; } = ["1 Top", "16 Bottom"];

    public string PadShape
    {
        get => PadOptions.Name(Editor.PadOptions.Shape);
        set => Editor.PadOptions.ApplyShape(value);
    }

    /// <summary>0 is "auto": the design rules decide the copper ring.</summary>
    public decimal PadDiameter
    {
        get => (decimal)Editor.PadOptions.Diameter;
        set => Editor.PadOptions.Diameter = (double)value;
    }

    public decimal PadDrill
    {
        get => (decimal)Editor.PadOptions.Drill;
        set => Editor.PadOptions.Drill = (double)value;
    }

    public decimal SmdWidth
    {
        get => (decimal)Editor.PadOptions.SmdWidth;
        set => Editor.PadOptions.SmdWidth = (double)value;
    }

    public decimal SmdHeight
    {
        get => (decimal)Editor.PadOptions.SmdHeight;
        set => Editor.PadOptions.SmdHeight = (double)value;
    }

    public decimal SmdRoundness
    {
        get => Editor.PadOptions.Roundness;
        set => Editor.PadOptions.Roundness = (int)value;
    }

    public string SmdLayer
    {
        get => Editor.PadOptions.SmdLayer == 16 ? SmdLayers[1] : SmdLayers[0];
        set => Editor.PadOptions.SmdLayer = value.StartsWith("16", StringComparison.Ordinal) ? 16 : 1;
    }

    [ObservableProperty]
    private string _status = "";

    [ObservableProperty]
    private string _commandText = "";

    [ObservableProperty]
    private string _coordinates = "";

    public IReadOnlyList<Layer> Layers { get; }

    [ObservableProperty]
    private Layer? _activeLayer;

    partial void OnActiveLayerChanged(Layer? value)
    {
        if (value is not null)
            Editor.ActiveLayer = value.Number;
    }

    public IReadOnlyList<string> Directions => PinOptions.Directions;
    public IReadOnlyList<string> Functions => PinOptions.Functions;
    public IReadOnlyList<string> Lengths => PinOptions.Lengths;
    public IReadOnlyList<string> Visibles => PinOptions.Visibles;

    public string PinDirection
    {
        get => Editor.PinOptions.Direction;
        set => Editor.PinOptions.Direction = value;
    }

    public string PinFunction
    {
        get => PinOptions.Name(Editor.PinOptions.Function);
        set => Editor.PinOptions.Apply(value);
    }

    public string PinLength
    {
        get => PinOptions.Name(Editor.PinOptions.Length);
        set => Editor.PinOptions.Apply(value);
    }

    public string PinVisible
    {
        get => PinOptions.Name(Editor.PinOptions.Visible);
        set => Editor.PinOptions.Apply(value);
    }

    public decimal PinSwapLevel
    {
        get => Editor.PinOptions.SwapLevel;
        set => Editor.PinOptions.SwapLevel = (int)value;
    }

    public void UpdateCoordinates(Point? p)
    {
        var grid = Editor.Grid;
        var factor = grid.Unit.ToMm();
        var at = p ?? new Point(0, 0);
        Coordinates = $"{Format(grid.Size)} {grid.Unit.Name()} ({Format(at.X / factor)} {Format(at.Y / factor)})";
        if (Editor.Mark is { } mark)
        {
            var d = at - mark;
            var angle = Math.Atan2(d.Y, d.X) * 180 / Math.PI;
            Coordinates += $"  R ({Format(d.X / factor)} {Format(d.Y / factor)})  P ({Format(Math.Sqrt(d.X * d.X + d.Y * d.Y) / factor)} {Format(angle < 0 ? angle + 360 : angle)}°)";
        }
    }

    private static string Format(double value) => (Math.Round(value, 3) + 0.0).ToString("0.0##", CultureInfo.InvariantCulture);

    [RelayCommand]
    private void RunCommand()
    {
        var text = CommandText.Trim();
        CommandText = "";
        if (text.Length > 0)
            Execute(text);
    }

    [RelayCommand]
    private void RunText(string text) => Execute(text);

    /// <summary>Esc: cancels the command in progress, or else clears the group.</summary>
    [RelayCommand]
    private void Cancel()
    {
        if (Editor.Tool is { } tool)
            tool.Cancel();
        else if (!Editor.Selection.IsEmpty)
        {
            Editor.Selection.Clear();
            Editor.NotifyChanged();
        }
        if (Editor.Tool is null)
            Status = "";
    }

    public void Execute(string text)
    {
        try
        {
            foreach (var command in CommandParser.Parse(text))
                Status = CommandExecutor.Execute(Editor, command);
        }
        catch (Exception ex) when (ex is FormatException or CommandException)
        {
            Status = "Error: " + ex.Message;
        }
    }

    private void OnEditorChanged()
    {
        if (Editor.Message is { } message)
        {
            Status = message;
            Editor.Message = null;
        }
        else if (Editor.Tool is { } tool)
            Status = tool.Prompt;
        else if (_lastTool is not null)
            Status = "";
        _lastTool = Editor.Tool;
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(PinSwapLevel));
        // CHANGE and the commands' options also set what new pads get.
        foreach (var name in new[] { nameof(PadShape), nameof(PadDiameter), nameof(PadDrill), nameof(SmdWidth), nameof(SmdHeight), nameof(SmdRoundness) })
            OnPropertyChanged(name);
    }
}
