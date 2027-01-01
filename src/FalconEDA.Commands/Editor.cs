using FalconEDA.Core;

namespace FalconEDA.Commands;

/// <summary>Editing state shared by the command line, the tools and the canvas.</summary>
public sealed class Editor
{
    private readonly Stack<UndoStep> _undo = new();
    private readonly Stack<UndoStep> _redo = new();

    /// <summary>One step of UNDO: the sheet shown, and the sheets it changed as they were before.</summary>
    private sealed record UndoStep(int ShownSheet, IReadOnlyList<(int Sheet, SheetSnapshot Snapshot)> Sheets);

    public Schematic Schematic { get; private set; } = Schematic.CreateNew();
    public string? FilePath { get; private set; }

    /// <summary>Where SCRIPT looks for scripts after the design's own folder.</summary>
    public IReadOnlyList<string> ScriptFolders { get; set; } = [];

    /// <summary>Where RUN looks for ULPs after the design's own folder.</summary>
    public IReadOnlyList<string> UlpFolders { get; set; } = [];

    /// <summary>Runs a ULP (RUN); set by the app.</summary>
    public UlpRun? RunUlp { get; set; }
    public int SheetIndex { get; private set; }
    public Sheet Sheet => Schematic.Sheets[SheetIndex];

    public GridSettings Grid { get; } = new();

    /// <summary>The user's settings: auto end, auto junction, optimizing, check connects.</summary>
    public EditorOptions Options { get; set; } = new();
    public int ActiveLayer { get; set; } = Sheet.NetLayer;

    /// <summary>The kind of dimension DIMENSION draws next, and how new ones are drawn (CHANGE DLINE, DUNIT).</summary>
    public DimensionType DimensionType { get; set; }
    public Dimension DimensionStyle { get; } = new() { From = default, To = default, At = default };

    /// <summary>How NET and WIRE bend between clicks; the right mouse button steps through the bends.</summary>
    public WireBend Bend { get; set; } = WireBend.HorizontalThenVertical;

    /// <summary>Line style of new nets and wires: continuous, longdash, shortdash or dashdot.</summary>
    public string LineStyle { get; set; } = "continuous";

    /// <summary>Net class of new nets.</summary>
    public int NetClass { get; set; }

    /// <summary>Corner radius in mm for the bends with a corner; 0 is a sharp corner.</summary>
    public double MiterRadius { get; set; }

    public MiterStyle Miter { get; set; } = MiterStyle.Round;

    /// <summary>How LABEL places its labels: plain or cross-reference, direction, size, ratio and font.</summary>
    public LabelStyle LabelStyle { get; } = new();

    /// <summary>How TEXT makes its texts: size, ratio, font, alignment and line distance (the toolbar sets them).</summary>
    public TextStyle TextStyle { get; } = new();

    /// <summary>Ctrl is held at the mouse: MOVE puts what it carries with its origin on the grid.</summary>
    public bool ControlHeld { get; set; }

    /// <summary>Line styles Eagle knows.</summary>
    public static IReadOnlyList<string> LineStyles { get; } = ["continuous", "longdash", "shortdash", "dashdot"];

    /// <summary>The interactive tool waiting for mouse clicks, if any.</summary>
    public ITool? Tool { get; private set; }

    /// <summary>The command whose tool is running (MOVE, NET...), to show its button pressed; null without a tool.</summary>
    public string? ToolCommand { get; internal set; }

    /// <summary>The current group, shown highlighted; MOVE, COPY, CUT, ROTATE, MIRROR and Del act on it.</summary>
    public Selection Selection { get; } = new();

    /// <summary>What SHOW points out (a net, a part), until the next command.</summary>
    public Selection Highlight { get; } = new();

    /// <summary>A message from a tool for the status bar (e.g. what SHOW found); taken by the app when shown.</summary>
    public string? Message { get; set; }

    /// <summary>The reference point MARK set (mm), or null: coordinates are shown and typed relative to it.</summary>
    public Point? Mark { get; private set; }

    public void SetMark(Point? mark)
    {
        Mark = mark;
        NotifyChanged();
    }

    /// <summary>What PIN gives new pins (symbol editor): direction, function, length, visibility, swap level, angle.</summary>
    public PinOptions PinOptions { get; } = new();

    /// <summary>What PAD, SMD and HOLE give new contacts (package editor).</summary>
    public PadOptions PadOptions { get; } = new();

    /// <summary>Raised to ask for a line of text (a pin's new name): title, prompt, the text to start with, and what to do with the answer.</summary>
    public event Action<string, string, string, Action<string>>? TextInputRequested;

    public void RequestTextInput(string title, string prompt, string text, Action<string> answer) =>
        TextInputRequested?.Invoke(title, prompt, text, answer);

    /// <summary>Raised to ask for one of several choices (CHANGE PACKAGE): title, prompt, the choices, and what to do with the answer.</summary>
    public event Action<string, string, IReadOnlyList<string>, Action<string>>? ChoiceRequested;

    public void RequestChoice(string title, string prompt, IReadOnlyList<string> choices, Action<string> answer) =>
        ChoiceRequested?.Invoke(title, prompt, choices, answer);

    /// <summary>Raised by NAME for a part or net: the app asks for the new name, and for a net what to rename.</summary>
    public event Action<RenameRequest>? RenameRequested;

    public void RequestRename(RenameRequest request) => RenameRequested?.Invoke(request);

    /// <summary>What COPY or CUT put on the clipboard for PASTE.</summary>
    public ClipboardContent? Clipboard { get; set; }

    /// <summary>Where ADD finds library files.</summary>
    public ILibraryProvider? LibraryProvider { get; set; }

    /// <summary>Raised by ADD without a device: the app opens the library browser, optionally filtered.</summary>
    public event Action<string?>? AddDialogRequested;

    public void RequestAddDialog(string? filter) => AddDialogRequested?.Invoke(filter);

    /// <summary>Raised by OPEN: the app opens this library (a name or a path; null: choose a file) in the library editor.</summary>
    public event Action<string?>? OpenLibraryRequested;

    public void RequestOpenLibrary(string? name) => OpenLibraryRequested?.Invoke(name);

    /// <summary>Raised by INFO with what to show: the app shows the properties window.</summary>
    public event Action<ObjectInfo>? InfoRequested;

    public void RequestInfo(ObjectInfo info) => InfoRequested?.Invoke(info);

    /// <summary>Raised by PATTERN alone: the app shows the pattern window.</summary>
    public event Action? PatternDialogRequested;

    public void RequestPatternDialog() => PatternDialogRequested?.Invoke();

    /// <summary>Raised by CLASS alone: the app shows the net classes.</summary>
    public event Action? ClassDialogRequested;

    public void RequestClassDialog() => ClassDialogRequested?.Invoke();

    /// <summary>Raised by LAYER alone: the app shows the layer setup.</summary>
    public event Action? LayerDialogRequested;

    public void RequestLayerDialog() => LayerDialogRequested?.Invoke();

    /// <summary>Raised by ASSIGN: the key and command (null, null to open the window; an empty command clears the key).</summary>
    public event Action<string?, string?>? AssignRequested;

    public void RequestAssign(string? key, string? command) => AssignRequested?.Invoke(key, command);

    /// <summary>Raised by VARIANT alone: the app shows the assembly variants window.</summary>
    public event Action? VariantsRequested;

    public void RequestVariants() => VariantsRequested?.Invoke();

    /// <summary>Raised by GRID typed alone: the app shows the grid window.</summary>
    public event Action? GridRequested;

    public void RequestGrid() => GridRequested?.Invoke();

    /// <summary>Raised by RENUMBER without options: the app shows the renumber window.</summary>
    public event Action? RenumberRequested;

    public void RequestRenumberDialog() => RenumberRequested?.Invoke();

    /// <summary>Raised by REPLACE without a device: the app shows the parts browser and runs REPLACE with the choice.</summary>
    public event Action? ReplaceDialogRequested;

    public void RequestReplaceDialog() => ReplaceDialogRequested?.Invoke();

    /// <summary>Raised by VALUE for a part: the app shows the table of the part's values.</summary>
    public event Action<string>? ValueDialogRequested;

    public void RequestValueDialog(string part) => ValueDialogRequested?.Invoke(part);

    /// <summary>Raised by TEXT without a text: the app asks for it and runs TEXT 'text'.</summary>
    public event Action? TextRequested;

    public void RequestText() => TextRequested?.Invoke();

    /// <summary>Raised by INVOKE when a part has several gates left: the app asks which one and runs INVOKE part gate.</summary>
    public event Action<string, IReadOnlyList<string>>? InvokeRequested;

    public void RequestInvoke(string part, IReadOnlyList<string> gates) => InvokeRequested?.Invoke(part, gates);

    /// <summary>Raised by ATTRIBUTE for a part: the app shows the part's attributes to edit.</summary>
    public event Action<string>? AttributeDialogRequested;

    public void RequestAttributeDialog(string part) => AttributeDialogRequested?.Invoke(part);

    /// <summary>Raised by DESCRIPTION without a text: the app shows the descriptions to edit.</summary>
    public event Action? DescriptionDialogRequested;

    public void RequestDescriptionDialog() => DescriptionDialogRequested?.Invoke();

    /// <summary>Raised when the drawing, grid or tool changes.</summary>
    public event Action? Changed;

    /// <summary>Raised by WRITE: a file path, or null to save under the current name.</summary>
    public event Action<string?>? SaveRequested;

    /// <summary>True when there are changes that have not been saved.</summary>
    public bool IsModified => Schematic.PartsModified || Schematic.Sheets.Any(s => s.Modified);

    /// <summary>Raised to change the view: a zoom factor, or null to fit the drawing.</summary>
    public event Action<double?>? ZoomRequested;

    public void Load(Schematic schematic, string? filePath)
    {
        Schematic = schematic;
        FilePath = filePath;
        SheetIndex = 0;
        Tool = null;
        Selection.Clear();
        Highlight.Clear();
        Marker = null;
        Mark = null;
        _undo.Clear();
        _redo.Clear();
        NotifyChanged();
        RequestZoom(null);
    }

    public void ShowSheet(int index)
    {
        if (index < 0 || index >= Schematic.Sheets.Count)
            throw new CommandException($"There is no sheet {index + 1}; this schematic has {Schematic.Sheets.Count}.");
        if (index == SheetIndex)
            return;

        Tool?.Cancel();
        Selection.Clear();
        Highlight.Clear();
        Marker = null;
        SheetIndex = index;
        NotifyChanged();
        RequestZoom(null);
    }

    /// <summary>Adds an empty sheet at the end and shows it.</summary>
    public void AddSheet()
    {
        Schematic.AddSheet().Modified = true;
        ForgetUndo();
        ShowSheet(Schematic.Sheets.Count - 1);
    }

    /// <summary>Removes a sheet and the parts only on it, then shows the sheet before it.</summary>
    public void RemoveSheet(int index)
    {
        if (index < 0 || index >= Schematic.Sheets.Count)
            throw new CommandException($"There is no sheet {index + 1}; this schematic has {Schematic.Sheets.Count}.");
        if (Schematic.Sheets.Count == 1)
            throw new CommandException("The last sheet cannot be removed.");

        Tool?.Cancel();
        Tool = null;
        Selection.Clear();
        Highlight.Clear();
        Marker = null;
        Schematic.RemoveSheet(index);
        ForgetUndo();
        SheetIndex = Math.Clamp(index <= SheetIndex ? SheetIndex - 1 : SheetIndex, 0, Schematic.Sheets.Count - 1);
        NotifyChanged();
        RequestZoom(null);
    }

    // Undo steps refer to sheets by number, which adding or removing a sheet changes.
    private void ForgetUndo()
    {
        _undo.Clear();
        _redo.Clear();
    }

    public void SetTool(ITool? tool)
    {
        Tool = tool;
        if (tool is null)
            ToolCommand = null;
        NotifyChanged();
    }

    /// <summary>
    /// Call before every change to the drawing, so it can be undone. Changes that reach other sheets too
    /// (renaming a part or net) pass <paramref name="allSheets"/>.
    /// </summary>
    public void Checkpoint(bool allSheets = false)
    {
        _undo.Push(Capture(allSheets ? Enumerable.Range(0, Schematic.Sheets.Count) : [SheetIndex]));
        _redo.Clear();
    }

    /// <summary>
    /// Optimizing (after MOVE and SPLIT): net wires, bus wires and lines changed since the last
    /// <see cref="Checkpoint"/> are joined where two of them lie in one line with nothing else there.
    /// </summary>
    public void JoinWires()
    {
        if (!Options.Optimize || _undo.Count == 0 || _undo.Peek().Sheets.FirstOrDefault(s => s.Sheet == SheetIndex).Snapshot is not { } before)
            return;
        var sheet = Sheet;
        foreach (var (nets, was) in new[] { (sheet.Nets, before.Nets), (sheet.Busses, before.Busses) })
        {
            foreach (var net in nets)
            {
                var points = WireJoin.ChangedEnds(net.Wires, was.Where(n => n.Name == net.Name).SelectMany(n => n.Wires));
                if (points.Count > 0)
                    WireJoin.Join(net.Wires, points, (p, _) => net.Junctions.Any(j => GeometryMath.SamePoint(j, p))
                        || net.Labels.Any(l => GeometryMath.SamePoint(l.Position, p)) || sheet.PinsAt(p).Any());
            }
        }
        var lines = WireJoin.ChangedEnds(sheet.Wires, before.Wires);
        if (lines.Count > 0)
            WireJoin.Join(sheet.Wires, lines, (p, _) => sheet.PinsAt(p).Any());
    }

    /// <summary>Throws away the changes since the last <see cref="Checkpoint"/>, e.g. when a move is cancelled.</summary>
    public void RevertCheckpoint()
    {
        if (_undo.Count == 0)
            return;
        Restore(_undo.Pop());
        NotifyChanged();
    }

    public void ClearHighlight()
    {
        if (Highlight.IsEmpty && Marker is null)
            return;
        Highlight.Clear();
        Marker = null;
        NotifyChanged();
    }

    /// <summary>A point marked on the current sheet (an ERC finding); Esc clears it.</summary>
    public Point? Marker { get; internal set; }

    /// <summary>Raised to bring a point of the current sheet into the middle of the view.</summary>
    public event Action<Point>? CenterRequested;

    /// <summary>Raised by ERC with its findings, for the app to list.</summary>
    public event Action<IReadOnlyList<ErcIssue>>? ErcResultsReady;

    public void ReportErc(IReadOnlyList<ErcIssue> issues) => ErcResultsReady?.Invoke(issues);

    /// <summary>Raised by PRINT: the app shows the print window.</summary>
    public event Action? PrintRequested;

    public void RequestPrint() => PrintRequested?.Invoke();

    /// <summary>Raised by BOM without a file name: the app shows the bill of materials.</summary>
    public event Action? BomRequested;

    public void RequestBom() => BomRequested?.Invoke();

    /// <summary>Shows the sheet, marks the point and centres the view on it.</summary>
    public void ShowPoint(int sheet, Point p)
    {
        if (sheet >= 0 && sheet < Schematic.Sheets.Count)
            ShowSheet(sheet);
        Marker = p;
        CenterRequested?.Invoke(p);
        NotifyChanged();
    }

    public bool Undo() => Step(_undo, _redo);

    public bool Redo() => Step(_redo, _undo);

    public void RequestSave(string? path) => SaveRequested?.Invoke(path);

    /// <summary>Call after the schematic has been written to <paramref name="path"/>.</summary>
    public void MarkSaved(string path)
    {
        FilePath = path;
        NotifyChanged();
    }

    public void NotifyChanged() => Changed?.Invoke();

    public void RequestZoom(double? factor) => ZoomRequested?.Invoke(factor);

    private bool Step(Stack<UndoStep> from, Stack<UndoStep> to)
    {
        if (from.Count == 0)
            return false;

        var step = from.Pop();
        to.Push(Capture(step.Sheets.Select(s => s.Sheet)) with { ShownSheet = step.ShownSheet });
        Restore(step);
        NotifyChanged();
        return true;
    }

    private UndoStep Capture(IEnumerable<int> sheets) =>
        new(SheetIndex, sheets.Select(i => (i, Schematic.Sheets[i].Capture())).ToList());

    private void Restore(UndoStep step)
    {
        foreach (var (sheet, snapshot) in step.Sheets)
            Schematic.Sheets[sheet].Restore(snapshot);
        SheetIndex = step.ShownSheet;

        // Undo restores copies of the objects, so the old group no longer refers to anything on the sheet.
        Selection.Clear();
        Highlight.Clear();
        Marker = null;
    }
}
