using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using FalconEDA.Commands;
using FalconEDA.Core;
using CorePoint = FalconEDA.Core.Point;
using Point = Avalonia.Point;
using Rect = Avalonia.Rect;

namespace FalconEDA.App.Controls;

/// <summary>
/// Draws the current sheet and forwards mouse clicks to the active tool.
/// Wheel zooms around the cursor, middle button pans.
/// </summary>
public sealed class EditorCanvas : Control
{
    public static readonly StyledProperty<Editor?> EditorProperty =
        AvaloniaProperty.Register<EditorCanvas, Editor?>(nameof(Editor));

    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.FromRgb(48, 48, 48)), 1);
    private static readonly IBrush GridDotBrush = new SolidColorBrush(Color.FromRgb(110, 110, 110));

    /// <summary>Without an editor: the board's grid, drawn under the board when shown.</summary>
    public GridSettings? PreviewGrid { get; set; }

    // While Alt is held the alternative grid is the one snapped to.
    private void AltGrid(KeyModifiers modifiers)
    {
        var grid = Editor?.Grid ?? PreviewGrid;
        if (grid is not null)
            grid.UseAlt = modifiers.HasFlag(KeyModifiers.Alt);
        if (Editor is { } editor)
            editor.ControlHeld = modifiers.HasFlag(KeyModifiers.Control);
    }
    private static readonly IPen OriginPen = new Pen(Brushes.Gray, 1);

    // The area being grouped: a see-through grey box over the drawing.
    private static readonly IBrush SelectionRectFill = new SolidColorBrush(Color.FromArgb(150, 160, 160, 160));
    private static readonly IPen SelectionRectPen = new Pen(new SolidColorBrush(Color.FromArgb(200, 190, 190, 190)), 1);

    // Below this many pixels of mouse travel, a press and release is a click, not a drag.
    private const double DragThreshold = 4;
    private static readonly Typeface TextFace = new("Arial");
    private static readonly Typeface FixedFace = new("Consolas, Courier New, monospace");

    // Eagle's fonts as near as screen fonts come: proportional is Arial, fixed a monospace; the vector font is
    // drawn in a sans whose weight follows the ratio (the stroke width in % of the size).
    private static Typeface Face(string font, int ratio) => font switch
    {
        "fixed" => FixedFace,
        "vector" => new Typeface("Arial", FontStyle.Normal, ratio switch
        {
            <= 5 => FontWeight.Light,
            <= 10 => FontWeight.Normal,
            <= 14 => FontWeight.SemiBold,
            _ => FontWeight.Bold,
        }),
        _ => TextFace,
    };

    // Eagle's 64-colour palette on a black background (ARGB), indexed by the layer colour stored in Eagle files.
    // The colours are a little transparent, so that top and bottom copper mix where they cross, as in Eagle.
    internal static readonly IBrush[] Palette = new uint[]
    {
        0xFF000000, 0xCC0696D7, 0xCC3DDC97, 0xCC32C8C8, 0xCCC90D0C, 0xCCFFBA08, 0xCCC8C832, 0xCCC8C8C8,
        0xB4282828, 0xB40000FF, 0xB400FF00, 0xB400FFFF, 0xCCFF0000, 0xCCFF00FF, 0xCCFFCD07, 0xCCAFD134,
        0xCCFFE74C, 0xCC91D178, 0xCCFFDDA1, 0xCC5FAD56, 0xCC00BFB2, 0xCC65DEF1, 0xCCC55EA3, 0xCCF56416,
        0xCCEEC643, 0xCC5E897C, 0xCC6F45B4, 0xCC516363, 0xCCD6A2AD, 0xCCEF476F, 0xCCD4DCFF, 0xCCAFD134,
        0xC8996699, 0xC8CC9999, 0xC8CC6666, 0xC8660033, 0xC8663366, 0xC8996666, 0xC8336699, 0xC8339999,
        0xC8CC99CC, 0xC8FFCCCC, 0xC8FF9999, 0xC8990033, 0xC8996699, 0xC8CC9999, 0xC86699CC, 0xC866CCCC,
        0xC8FBAF5D, 0xC8AFD134, 0x64666666, 0xCCC8C8C8, 0xC87E7E7E, 0xC8969696, 0xC8969696, 0xC8969696,
        0x00646464, 0x00C8C8C8, 0xC8E3E3E3, 0xC8D62525, 0xC839D437, 0xC8E6E600, 0xC82C7BCE, 0xC89526DE,
    }.Select(c => (IBrush)new SolidColorBrush(Color.FromUInt32(c))).ToArray();

    // Screen = world * scale with Y pointing up; _offset is where world (0, 0) is on screen.
    private double _scale = 4;
    private Point _offset;
    // Until the user zooms or pans, keep the whole sheet in view while the window resizes.
    private bool _autoFit = true;
    private Point? _panFrom;

    // Selecting without a tool: where the left button went down, and the rectangle being dragged.
    private Point? _pressAt;
    private Rect? _dragRect;

    // Rebuilt when the editor reports a change.
    private SheetView? _view;
    private Dictionary<int, Layer> _layers = new();

    public EditorCanvas()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    public Editor? Editor
    {
        get => GetValue(EditorProperty);
        set => SetValue(EditorProperty, value);
    }

    /// <summary>
    /// Printing: draws <see cref="PrintSheet"/> on white, without grid, origins, selection or tool, the whole sheet
    /// fitted into the control (see <see cref="Printing"/>).
    /// </summary>
    public bool PrintMode { get; init; }

    /// <summary>The user's settings for the screen: the smallest text drawn and the closest grid lines.</summary>
    public EditorOptions? Options { get; set; }

    /// <summary>The sheet drawn when printing (0-based).</summary>
    public int PrintSheet { get; init; }

    /// <summary>Printing in black only; otherwise in the layer colours, with white and light ones made black.</summary>
    public bool PrintBlack { get; init; } = true;

    /// <summary>The extent of what is drawn on the sheet, in mm.</summary>
    public FalconEDA.Core.Rect? DrawingBounds => View?.Bounds();

    /// <summary>Printing: <paramref name="pixelsPerMm"/>, with the drawing's top left corner at <paramref name="topLeft"/>.</summary>
    public void PlaceForPrint(double pixelsPerMm, Point topLeft)
    {
        _autoFit = false;
        _scale = pixelsPerMm;
        var bounds = DrawingBounds ?? new FalconEDA.Core.Rect(new CorePoint(0, 0), new CorePoint(0, 0));
        _offset = new Point(topLeft.X - bounds.Min.X * _scale, topLeft.Y + bounds.Max.Y * _scale);
    }

    /// <summary>The cursor position in drawing space, snapped to the grid.</summary>
    public event Action<CorePoint>? CursorMoved;

    /// <summary>Without an editor (a board or library preview): the mouse position, and left clicks, in drawing space.</summary>
    public event Action<CorePoint>? PreviewCursorMoved;
    public event Action<CorePoint>? PreviewClicked;

    /// <summary>Without an editor: a place to point out (a DRC finding), drawn as a ring with a cross.</summary>
    public CorePoint? PreviewMarker { get; set; }

    /// <summary>Without an editor: copper to point out (a DRC finding), drawn hatched with a white frame around it, as Eagle does.</summary>
    public IReadOnlyList<IReadOnlyList<CorePoint>>? PreviewHighlight { get; set; }

    /// <summary>Without an editor: what live DRC found, outlined in orange-red (a ring where there is no outline).</summary>
    public IReadOnlyList<DrcIssue>? PreviewLive { get; set; }

    private static readonly IBrush LiveFill = new SolidColorBrush(Color.FromArgb(110, 255, 69, 0));

    private void DrawLive(DrawingContext context)
    {
        foreach (var issue in PreviewLive ?? [])
        {
            if (issue.Outline.Count == 0)
            {
                context.DrawEllipse(null, MarkerPen, ToScreen(issue.At), 9, 9);
                continue;
            }
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                foreach (var ring in issue.Outline.Where(r => r.Count > 2))
                {
                    g.BeginFigure(ToScreen(ring[0]), true);
                    foreach (var p in ring.Skip(1))
                        g.LineTo(ToScreen(p));
                    g.EndFigure(true);
                }
            }
            context.DrawGeometry(LiveFill, MarkerPen, geometry);
        }
    }

    /// <summary>Whether the highlight gets a white frame around it (a DRC finding; not SHOW).</summary>
    public bool PreviewHighlightFramed { get; set; } = true;

    /// <summary>The layer whose colour the highlight is hatched in.</summary>
    public int PreviewHighlightLayer { get; set; }

    /// <summary>Brings an area into the middle of the view, about a third of it across.</summary>
    public void ShowArea(CorePoint min, CorePoint max)
    {
        _autoFit = false;
        var size = Math.Max(Math.Max(max.X - min.X, max.Y - min.Y), 0.5);
        if (Bounds.Width > 0 && Bounds.Height > 0)
            _scale = Math.Clamp(Math.Min(Bounds.Width, Bounds.Height) / (size * 3), 4, 400);
        var c = new CorePoint((min.X + max.X) / 2, (min.Y + max.Y) / 2);
        _offset = new Point(Bounds.Width / 2 - c.X * _scale, Bounds.Height / 2 + c.Y * _scale);
        InvalidateVisual();
    }

    /// <summary>Brings a point into the middle of the view, close enough to see what is there.</summary>
    public void ShowPoint(CorePoint p)
    {
        _autoFit = false;
        if (Bounds.Width > 0 && Bounds.Height > 0)
            _scale = Math.Max(_scale, Math.Min(Bounds.Width, Bounds.Height) / 12);
        _offset = new Point(Bounds.Width / 2 - p.X * _scale, Bounds.Height / 2 + p.Y * _scale);
        InvalidateVisual();
    }

    /// <summary>Without an editor: a tool (the board editor's) that gets the clicks and moves, and draws its rubber band.</summary>
    public ITool? PreviewTool { get; set; }

    /// <summary>Without an editor: how the preview tool's points snap to the grid.</summary>
    public Func<CorePoint, CorePoint>? PreviewSnap { get; set; }

    private CorePoint PreviewPoint(Point screen, ITool tool) =>
        tool.SnapToGrid && PreviewSnap is { } snap ? snap(ToWorld(screen)) : ToWorld(screen);

    /// <summary>Zooms around the middle of the view (toolbar buttons).</summary>
    public void ZoomBy(double factor) => ZoomAt(factor, new Point(Bounds.Width / 2, Bounds.Height / 2));

    /// <summary>The whole drawing in view.</summary>
    public void FitAll()
    {
        _autoFit = true;
        Fit();
    }

    private static readonly Pen MarkerPen = new(Brushes.OrangeRed, 2);
    private static readonly Pen MarkPen = new(Brushes.Gold, 1.5);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != EditorProperty)
            return;

        if (change.OldValue is Editor oldEditor)
        {
            oldEditor.Changed -= OnEditorChanged;
            oldEditor.ZoomRequested -= OnZoomRequested;
            oldEditor.CenterRequested -= CenterOn;
        }
        if (change.NewValue is Editor newEditor)
        {
            newEditor.Changed += OnEditorChanged;
            newEditor.ZoomRequested += OnZoomRequested;
            newEditor.CenterRequested += CenterOn;
        }
        OnEditorChanged();
    }

    private void OnEditorChanged()
    {
        _view = null;
        InvalidateVisual();
    }

    /// <summary>
    /// Shows this drawing instead of a sheet (the library editor's previews), with these layers' colours,
    /// fitted into the control. Wheel zoom and middle-button pan still work.
    /// </summary>
    public void ShowPreview(SheetView? preview, IEnumerable<Layer> layers, bool fit = true)
    {
        _preview = preview;
        _layers = layers.GroupBy(l => l.Number).ToDictionary(g => g.Key, g => g.First());
        _view = null;
        if (fit)
        {
            _autoFit = true;
            Fit();
        }
        InvalidateVisual();
    }

    private SheetView? _preview;

    private SheetView? View
    {
        get
        {
            if (_preview is not null)
                return _preview;
            if (_view is null && Editor is { } editor)
            {
                _view = SheetView.Build(editor.Schematic, PrintMode ? PrintSheet : editor.SheetIndex);
                _layers = editor.Schematic.Layers.ToDictionary(l => l.Number);
            }
            return _view;
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_autoFit)
            Fit();
    }

    private Point ToScreen(CorePoint p) => new(p.X * _scale + _offset.X, -p.Y * _scale + _offset.Y);

    private CorePoint ToWorld(Point s) => new((s.X - _offset.X) / _scale, -(s.Y - _offset.Y) / _scale);

    private double PickRadius => 6 / _scale;

    private void OnZoomRequested(double? factor)
    {
        if (factor is { } f)
        {
            ZoomAt(f, new Point(Bounds.Width / 2, Bounds.Height / 2));
        }
        else
        {
            _autoFit = true;
            Fit();
        }
    }

    // Brings a point into the middle of the view, zooming in so about 60 mm around it are seen.
    private void CenterOn(CorePoint p)
    {
        _autoFit = false;
        if (Bounds.Width > 0 && Bounds.Height > 0)
            _scale = Math.Max(_scale, Math.Min(Bounds.Width, Bounds.Height) / 60);
        _offset = new Point(Bounds.Width / 2 - p.X * _scale, Bounds.Height / 2 + p.Y * _scale);
        InvalidateVisual();
    }

    private void ZoomAt(double factor, Point anchor)
    {
        _autoFit = false;
        var world = ToWorld(anchor);
        _scale = Math.Clamp(_scale * factor, 0.05, 2000);
        _offset = new Point(anchor.X - world.X * _scale, anchor.Y + world.Y * _scale);
        InvalidateVisual();
    }

    // A preview keeps a wider margin: its texts are drawn a little wider than their estimated size.
    private void Fit() => Fit(_preview is null ? 0.9 : 0.78);

    private void Fit(double fill)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        var bounds = View?.Bounds() ?? new FalconEDA.Core.Rect(new CorePoint(0, 0), new CorePoint(250, 180));
        // A sheet is never zoomed in past 10 mm; a preview of a small package (0402 is 1 mm long) may be.
        var least = _preview is null ? 10 : 0.5;
        var width = Math.Max(bounds.Width, least);
        var height = Math.Max(bounds.Height, least);
        _scale = Math.Min(Bounds.Width / width, Bounds.Height / height) * fill;
        var center = new CorePoint((bounds.Min.X + bounds.Max.X) / 2, (bounds.Min.Y + bounds.Max.Y) / 2);
        _offset = new Point(Bounds.Width / 2 - center.X * _scale, Bounds.Height / 2 + center.Y * _scale);
        InvalidateVisual();
    }

    private bool IsLayerVisible(int layer) => layer switch
    {
        // Drills show with the pads or vias they are in; the via's layer range with the vias.
        Package.DrillLayer => IsLayerVisible(Package.PadsLayer) || IsLayerVisible(BoardView.ViasLayer),
        Package.ViaTextLayer => IsLayerVisible(BoardView.ViasLayer),
        Package.HoleFillLayer => true,
        // Pad and track labels show with their copper layer.
        <= -200 => IsLayerVisible(-200 - layer),
        <= -100 => IsLayerVisible(-100 - layer),
        _ => !_layers.TryGetValue(layer, out var l) || l.Visible,
    };

    private static readonly IBrush HoleBrush = new SolidColorBrush(Color.FromRgb(52, 52, 52));
    private static readonly IBrush ViaTextBrush = new SolidColorBrush(Color.FromRgb(192, 162, 162));
    private static readonly IBrush PadLabelBrush = new SolidColorBrush(Color.FromRgb(215, 215, 215));
    private static readonly IBrush TrackLabelBrush = new SolidColorBrush(Color.FromRgb(230, 195, 80));

    private IBrush LayerBrush(int layer)
    {
        if (layer == Package.PadNamesLayer)
            return Brushes.Black;
        if (layer == Package.DrillLayer)
            return PrintMode ? Brushes.White : Brushes.Black;
        if (layer == Package.ViaTextLayer)
            return PrintMode ? Brushes.Black : ViaTextBrush;
        if (layer == Package.HoleFillLayer)
            return PrintMode ? Brushes.White : HoleBrush;
        if (layer <= -100)
            return PrintMode ? Brushes.Black : layer <= -200 ? PadLabelBrush : TrackLabelBrush;
        var brush = _layers.TryGetValue(layer, out var l) && l.Color >= 0 && l.Color < Palette.Length ? Palette[l.Color] : Brushes.White;
        if ((_solidLayer || PrintMode) && brush is ISolidColorBrush { Color: { A: < 255 } see })
        {
            var solid = Color.FromRgb(see.R, see.G, see.B);
            if (!SolidBrushes.TryGetValue(solid, out brush!))
                SolidBrushes[solid] = brush = new SolidColorBrush(solid);
        }
        if (!PrintMode)
            return brush;
        // On paper: black, or the layer colour unless it is too light to see on white.
        if (PrintBlack || brush is not ISolidColorBrush { Color: var c } || c.R * 0.3 + c.G * 0.59 + c.B * 0.11 > 170)
            return Brushes.Black;
        return brush;
    }

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(PrintMode ? Brushes.White : Brushes.Black, null, new Rect(Bounds.Size));
        if (_preview is not null)
        {
            if (PreviewGrid is { Visible: true } boardGrid && !PrintMode)
                DrawGrid(context, boardGrid);
            DrawDrawing(context, _preview);
            foreach (var carried in PreviewTool?.Carried ?? [])
                DrawCarried(context, carried);
            foreach (var wire in PreviewTool?.Preview ?? [])
                DrawWire(context, wire);
            DrawArea(context, PreviewTool?.PreviewArea);
            DrawLive(context);
            if (PreviewHighlight is { Count: > 0 } highlight)
                DrawHighlight(context, highlight);
            else if (PreviewMarker is { } pointed)
            {
                var m = ToScreen(pointed);
                context.DrawEllipse(null, MarkerPen, m, 14, 14);
                context.DrawLine(MarkerPen, m - new Vector(22, 0), m - new Vector(8, 0));
                context.DrawLine(MarkerPen, m + new Vector(8, 0), m + new Vector(22, 0));
                context.DrawLine(MarkerPen, m - new Vector(0, 22), m - new Vector(0, 8));
                context.DrawLine(MarkerPen, m + new Vector(0, 8), m + new Vector(0, 22));
            }
            return;
        }
        if (Editor is not { } editor || View is not { } view)
            return;

        if (PrintMode)
        {
            DrawDrawing(context, view);
            return;
        }

        if (editor.Grid.Visible)
            DrawGrid(context, editor.Grid);

        var origin = ToScreen(new CorePoint(0, 0));
        context.DrawLine(OriginPen, origin - new Vector(6, 0), origin + new Vector(6, 0));
        context.DrawLine(OriginPen, origin - new Vector(0, 6), origin + new Vector(0, 6));

        DrawDrawing(context, view);
        // Each origin cross in the colour of its layer, as in Eagle.
        foreach (var (position, layer) in view.Origins.Where(o => IsLayerVisible(o.Layer)))
        {
            var o = ToScreen(position);
            var pen = new Pen(LayerBrush(layer), 1);
            context.DrawLine(pen, o - new Vector(3, 0), o + new Vector(3, 0));
            context.DrawLine(pen, o - new Vector(0, 3), o + new Vector(0, 3));
        }

        if (editor.Tool is { } tool)
        {
            foreach (var wire in tool.Preview)
                DrawWire(context, wire);
            DrawArea(context, tool.PreviewArea);
            if (tool.PreviewShapes is { } shapes)
            {
                var preview = SheetView.OfGraphics(shapes);
                foreach (var polygon in preview.Polygons)
                    DrawPolygon(context, polygon);
                foreach (var circle in preview.Circles)
                    DrawCircle(context, circle);
                foreach (var wire in preview.Wires)
                    DrawWire(context, wire);
                foreach (var text in preview.Texts)
                    DrawText(context, text);
            }
            foreach (var junction in tool.PreviewJunctions)
            {
                var radius = Math.Max(2.5, 0.5 * _scale);
                context.DrawEllipse(LayerBrush(Sheet.NetLayer), null, ToScreen(junction), radius, radius);
            }
        }

        DrawBright(context, editor, view, editor.Highlight);
        DrawBright(context, editor, view, editor.Selection);
        // The MARK: a small cross in a circle.
        if (editor.Mark is { } mark)
        {
            var m = ToScreen(mark);
            context.DrawEllipse(null, MarkPen, m, 6, 6);
            context.DrawLine(MarkPen, m - new Vector(10, 0), m + new Vector(10, 0));
            context.DrawLine(MarkPen, m - new Vector(0, 10), m + new Vector(0, 10));
        }
        if (editor.Marker is { } marker)
        {
            var m = ToScreen(marker);
            context.DrawEllipse(null, MarkerPen, m, 14, 14);
            context.DrawLine(MarkerPen, m - new Vector(22, 0), m - new Vector(8, 0));
            context.DrawLine(MarkerPen, m + new Vector(8, 0), m + new Vector(22, 0));
            context.DrawLine(MarkerPen, m - new Vector(0, 22), m - new Vector(0, 8));
            context.DrawLine(MarkerPen, m + new Vector(0, 8), m + new Vector(0, 22));
        }
        if (_dragRect is { } rect)
            context.DrawRectangle(SelectionRectFill, SelectionRectPen, rect);
    }

    private void DrawArea(DrawingContext context, (CorePoint A, CorePoint B)? area)
    {
        if (area is { } span)
            context.DrawRectangle(SelectionRectFill, SelectionRectPen, new Rect(ToScreen(span.A), ToScreen(span.B)).Normalize());
    }

    // The drawing itself, on the visible layers.
    // A DRC finding as Eagle shows it: the copper concerned hatched in its layer's colour, a white frame around it.
    private void DrawHighlight(DrawingContext context, IReadOnlyList<IReadOnlyList<CorePoint>> outlines)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.SetFillRule(FillRule.EvenOdd);
            foreach (var outline in outlines.Where(o => o.Count >= 3))
            {
                g.BeginFigure(ToScreen(outline[0]), true);
                foreach (var v in outline.Skip(1))
                    g.LineTo(ToScreen(v));
                g.EndFigure(true);
            }
        }
        var colour = LayerBrush(PreviewHighlightLayer) is ISolidColorBrush { Color: var c } ? Color.FromRgb(c.R, c.G, c.B) : Colors.Red;
        var bright = Color.FromRgb((byte)Math.Min(255, colour.R + 90), (byte)Math.Min(255, colour.G + 90), (byte)Math.Min(255, colour.B + 90));
        var box = geometry.Bounds;
        using (context.PushGeometryClip(geometry))
        {
            context.FillRectangle(new SolidColorBrush(colour, 0.45), box);
            var pen = new Pen(new SolidColorBrush(bright), 1);
            for (var x = box.Left - box.Height; x < box.Right; x += 6)
                context.DrawLine(pen, new Point(x, box.Bottom), new Point(x + box.Height, box.Top));
        }
        context.DrawGeometry(null, new Pen(new SolidColorBrush(bright), 1), geometry);
        if (PreviewHighlightFramed)
            context.DrawRectangle(null, new Pen(Brushes.White, 2), box.Inflate(8));
    }

    // The order Eagle stacks layers in: bottom copper, inner layers, top copper, then pads and vias, the drilled
    // holes punched through them, the other layers by number, and last the names written on pads and tracks.
    private static int DrawRank(int layer) => layer switch
    {
        16 => 0,
        >= 2 and <= 15 => 17 - layer,
        1 => 20,
        Package.PadsLayer or BoardView.ViasLayer => 30 + layer,
        Package.DrillLayer or Package.HoleFillLayer => 60,
        >= 19 => 100 + layer,
        _ => 10000,
    };

    // Inside a layer's group its colour is drawn solid; the group gets the colour's transparency once, as Eagle
    // does, so tracks that overlap at a corner do not look darker there.
    private bool _solidLayer;
    private static readonly Dictionary<Color, IBrush> SolidBrushes = new();

    private void DrawDrawing(DrawingContext context, SheetView view)
    {
        var polygons = view.Polygons.ToLookup(p => p.Layer);
        var circles = view.Circles.ToLookup(c => c.Layer);
        var wires = view.Wires.ToLookup(w => w.Layer);
        var texts = view.Texts.ToLookup(t => t.Layer);
        var layers = polygons.Select(g => g.Key).Concat(circles.Select(g => g.Key)).Concat(wires.Select(g => g.Key)).Concat(texts.Select(g => g.Key))
            .Distinct().OrderBy(DrawRank).ThenBy(l => l);
        foreach (var layer in layers)
        {
            if (!IsLayerVisible(layer))
                continue;
            var alpha = !PrintMode && LayerBrush(layer) is ISolidColorBrush { Color.A: < 255 } see ? see.Color.A / 255.0 : 1;
            // An opacity mask draws the layer into a group of its own, then lays it down at the colour's opacity.
            DrawingContext.PushedState? group = alpha < 1
                ? context.PushOpacityMask(new SolidColorBrush(Color.FromArgb((byte)Math.Round(alpha * 255), 255, 255, 255)), new Rect(Bounds.Size))
                : null;
            _solidLayer = true;
            try
            {
                foreach (var polygon in polygons[layer])
                    DrawPolygon(context, polygon);
                foreach (var circle in circles[layer])
                    DrawCircle(context, circle);
                foreach (var wire in wires[layer])
                    DrawWire(context, wire);
                foreach (var text in texts[layer])
                    DrawText(context, text);
            }
            finally
            {
                _solidLayer = false;
                group?.Dispose();
            }
        }
    }

    /// <summary>
    /// The grid as thin lines or dots, every <see cref="GridSettings.Multiple"/>-th step; while they would be closer
    /// than a few pixels, only every second, fourth... is drawn.
    /// </summary>
    private void DrawGrid(DrawingContext context, GridSettings grid)
    {
        var step = grid.SizeMm * Math.Max(1, grid.Multiple);
        var closest = Math.Max(2, Options?.MinGridPixels ?? 10);
        while (step * _scale < closest)
            step *= 2;

        var topLeft = ToWorld(new Point(0, 0));
        var bottomRight = ToWorld(new Point(Bounds.Width, Bounds.Height));
        if (grid.Style == GridStyle.Dots)
        {
            for (var i = Math.Ceiling(topLeft.X / step); i * step <= bottomRight.X; i++)
            {
                var x = Math.Round(ToScreen(new CorePoint(i * step, 0)).X);
                for (var j = Math.Ceiling(bottomRight.Y / step); j * step <= topLeft.Y; j++)
                    context.FillRectangle(GridDotBrush, new Rect(x, Math.Round(ToScreen(new CorePoint(0, j * step)).Y), 1, 1));
            }
            return;
        }
        for (var i = Math.Ceiling(topLeft.X / step); i * step <= bottomRight.X; i++)
        {
            var x = Math.Round(ToScreen(new CorePoint(i * step, 0)).X) + 0.5;
            context.DrawLine(GridPen, new Point(x, 0), new Point(x, Bounds.Height));
        }
        for (var j = Math.Ceiling(bottomRight.Y / step); j * step <= topLeft.Y; j++)
        {
            var y = Math.Round(ToScreen(new CorePoint(0, j * step)).Y) + 0.5;
            context.DrawLine(GridPen, new Point(0, y), new Point(Bounds.Width, y));
        }
    }

    // What MOVE carries, as Eagle shows it: in a brighter version of its layer's colour, at its own width.
    private void DrawCarried(DrawingContext context, Wire wire)
    {
        var colour = LayerBrush(wire.Layer) is ISolidColorBrush solid ? solid.Color : Colors.White;
        // Its strongest channel turned up full, the others lifted a little: dark red becomes a vivid light red.
        var gain = 255.0 / Math.Max((int)Math.Max(colour.R, Math.Max(colour.G, colour.B)), 1);
        byte Lift(byte c) => (byte)Math.Min(255, c * gain + (255 - Math.Min(255, c * gain)) * 0.2);
        var brush = new SolidColorBrush(Color.FromRgb(Lift(colour.R), Lift(colour.G), Lift(colour.B)));
        var thickness = Math.Max(2, wire.Width * _scale);
        if (wire.From.DistanceTo(wire.To) < 1e-9)
        {
            context.DrawEllipse(brush, null, ToScreen(wire.From), thickness / 2, thickness / 2);
            return;
        }
        DrawWire(context, new Wire { From = wire.From, To = wire.To, Width = wire.Width, Layer = wire.Layer, Curve = wire.Curve }, brush);
    }

    private void DrawWire(DrawingContext context, Wire wire, IBrush? brush = null)
    {
        var thickness = Math.Max(1, wire.Width * _scale);
        var pen = new Pen(brush ?? LayerBrush(wire.Layer), thickness, Dashes(wire.Style, thickness),
            lineCap: wire.Style == "continuous" ? PenLineCap.Round : PenLineCap.Flat);
        var from = ToScreen(wire.From);
        var to = ToScreen(wire.To);
        if (wire.Curve == 0)
        {
            context.DrawLine(pen, from, to);
            return;
        }

        // Arc through both ends. The Y flip turns counter-clockwise in the drawing into clockwise on screen.
        var chord = Math.Sqrt((to.X - from.X) * (to.X - from.X) + (to.Y - from.Y) * (to.Y - from.Y));
        var radius = chord / (2 * Math.Sin(Math.Abs(wire.Curve) * Math.PI / 360));
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(from, false);
            g.ArcTo(to, new Size(radius, radius), 0, Math.Abs(wire.Curve) > 180,
                wire.Curve > 0 ? SweepDirection.Clockwise : SweepDirection.CounterClockwise);
            g.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geometry);
    }

    /// <summary>Dash pattern of a line style, in mm on the drawing, given to Avalonia in multiples of the pen thickness.</summary>
    private IDashStyle? Dashes(string style, double thickness)
    {
        double[]? mm = style switch
        {
            "longdash" => [1.6, 0.8],
            "shortdash" => [0.6, 0.6],
            "dashdot" => [1.6, 0.5, 0.15, 0.5],
            _ => null,
        };
        return mm is null ? null : new DashStyle(mm.Select(d => d * _scale / thickness), 0);
    }

    private void DrawCircle(DrawingContext context, Circle circle)
    {
        var radius = circle.Radius * _scale;
        if (circle.Width == 0)
            context.DrawEllipse(LayerBrush(circle.Layer), null, ToScreen(circle.Center), Math.Max(radius, 1.5), Math.Max(radius, 1.5));
        else
            context.DrawEllipse(null, new Pen(LayerBrush(circle.Layer), Math.Max(1, circle.Width * _scale)), ToScreen(circle.Center), radius, radius);
    }

    private void DrawPolygon(DrawingContext context, Polygon polygon)
    {
        if (polygon.Vertices.Count < 3)
            return;

        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.SetFillRule(FillRule.EvenOdd);
            g.BeginFigure(ToScreen(polygon.Vertices[0]), true);
            foreach (var v in polygon.Vertices.Skip(1))
                g.LineTo(ToScreen(v));
            g.EndFigure(true);
            // A poured polygon's holes, around what it keeps away from.
            foreach (var hole in polygon.Holes.Where(h => h.Count >= 3))
            {
                g.BeginFigure(ToScreen(hole[0]), true);
                foreach (var v in hole.Skip(1))
                    g.LineTo(ToScreen(v));
                g.EndFigure(true);
            }
        }
        var brush = LayerBrush(polygon.Layer);
        var pen = polygon.Width > 0 ? new Pen(brush, polygon.Width * _scale) : null;
        // Layers with a fill pattern other than solid (keepout, restrict: hatches and dots in Eagle) are drawn
        // see-through with a solid outline, so what lies under them stays visible; fill 0 is the outline only.
        if (_layers.TryGetValue(polygon.Layer, out var patterned) && patterned.Fill != 1 && !PrintMode && brush is ISolidColorBrush solid)
        {
            pen = new Pen(brush, Math.Max(1, polygon.Width * _scale));
            brush = patterned.Fill == 0 ? null! : new SolidColorBrush(solid.Color, 0.25);
        }
        context.DrawGeometry(brush, pen, geometry);
    }

    /// <summary>
    /// What SHOW points out and the selected group, drawn as Eagle does: the objects themselves in a brighter version
    /// of their own colour (wires, parts with their texts, labels, pins with their names), without extra markers.
    /// </summary>
    private void DrawBright(DrawingContext context, Editor editor, SheetView view, Selection selection)
    {
        if (selection.IsEmpty)
            return;

        void Bright(Wire wire) => context.DrawLine(
            new Pen(BrightBrush(wire.Layer), Math.Max(2, wire.Width * _scale * 1.5), lineCap: PenLineCap.Round),
            ToScreen(wire.From), ToScreen(wire.To));

        foreach (var wire in selection.Wires)
            Bright(wire);
        foreach (var pin in selection.Pins)
        {
            if (editor.Sheet.PinLine(pin) is { } line)
                Bright(line);
        }
        foreach (var instance in selection.Instances)
        {
            foreach (var wire in editor.Sheet.Outline(instance))
                Bright(wire);
        }

        // Pins and drawing of a symbol being edited.
        foreach (var pin in selection.SymbolPins)
            Bright(new Wire { From = pin.Position, To = pin.Position + CorePoint.Direction(pin.Rotation.Angle) * pin.LengthMm, Width = 0.1524, Layer = Sheet.SymbolLayer });
        foreach (var shape in selection.Shapes)
        {
            switch (shape)
            {
                case Circle circle:
                    context.DrawEllipse(null, new Pen(BrightBrush(circle.Layer), Math.Max(2, circle.Width * _scale * 1.5)), ToScreen(circle.Center), circle.Radius * _scale, circle.Radius * _scale);
                    break;
                case FalconEDA.Core.Rectangle r:
                    foreach (var (a, b) in new[] { (r.Min, new CorePoint(r.Max.X, r.Min.Y)), (new CorePoint(r.Max.X, r.Min.Y), r.Max), (r.Max, new CorePoint(r.Min.X, r.Max.Y)), (new CorePoint(r.Min.X, r.Max.Y), r.Min) })
                        Bright(new Wire { From = a, To = b, Width = 0.2, Layer = r.Layer });
                    break;
                case Polygon polygon:
                    for (var i = 0; i < polygon.Vertices.Count; i++)
                        Bright(new Wire { From = polygon.Vertices[i], To = polygon.Vertices[(i + 1) % polygon.Vertices.Count], Width = Math.Max(polygon.Width, 0.2), Layer = polygon.Layer });
                    break;
                case Text text:
                    DrawText(context, new TextPrimitive(text.Value, text.Position, text.Size, text.Rotation.Angle, text.Align, text.Layer), BrightBrush(text.Layer));
                    break;
                case Dimension dimension:
                    var drawn = Dimension.Drawn([dimension], q => q, false);
                    foreach (var line in drawn.Wires)
                        Bright(new Wire { From = line.From, To = line.To, Width = Math.Max(line.Width, 0.2), Layer = line.Layer, Curve = line.Curve });
                    foreach (var arrow in drawn.Polygons)
                        for (var i = 0; i < arrow.Vertices.Count; i++)
                            Bright(new Wire { From = arrow.Vertices[i], To = arrow.Vertices[(i + 1) % arrow.Vertices.Count], Width = 0.2, Layer = arrow.Layer });
                    break;
            }
        }
        // Pads, SMDs and holes of a package being edited: their outlines, bright.
        foreach (var contact in selection.Contacts)
        {
            var (outline, layer) = contact switch
            {
                Smd smd => (Package.SmdOutline(smd), smd.Layer),
                Pad pad => (Package.PadOutline(pad) ?? Circle(pad.Position, pad.ShownDiameter / 2), Package.PadsLayer),
                Hole hole => (Circle(hole.Position, hole.Drill / 2), Package.HolesLayer),
                _ => ((IReadOnlyList<CorePoint>)[], 0),
            };
            for (var i = 0; i < outline.Count; i++)
                Bright(new Wire { From = outline[i], To = outline[(i + 1) % outline.Count], Width = 0.1, Layer = layer });
        }
        static IReadOnlyList<CorePoint> Circle(CorePoint c, double r) =>
            Enumerable.Range(0, 24).Select(i => c + CorePoint.Direction(15 * i) * r).ToList();

        var pinNames = selection.SymbolPins.Select(p => p.Name).ToHashSet();

        // Texts: labels, the names of the pins, the name and value texts of the parts, and texts picked on their own.
        var partTexts = selection.Instances.SelectMany(i => i.Attributes).Concat(selection.Attributes).ToHashSet();
        foreach (var text in view.Texts.Where(t => t.Owner switch
                 {
                     FalconEDA.Core.Label label => selection.Labels.Contains(label),
                     PinRef { Part: "" } pin => pinNames.Contains(pin.Pin),
                     PinRef pin => selection.Pins.Contains(pin),
                     PlacedAttribute attribute => partTexts.Contains(attribute),
                     _ => false,
                 }))
            DrawText(context, text, BrightBrush(text.Layer));
    }

    /// <summary>A layer's colour, lightened towards white.</summary>
    private IBrush BrightBrush(int layer)
    {
        var color = LayerBrush(layer) is ISolidColorBrush solid ? solid.Color : Colors.White;
        byte Mix(byte c) => (byte)(c + (255 - c) * 0.55);
        return new SolidColorBrush(Color.FromRgb(Mix(color.R), Mix(color.G), Mix(color.B)));
    }

    private void DrawText(DrawingContext context, TextPrimitive text, IBrush? brush = null)
    {
        // Matched to Eagle's screen: a capital letter is about 0.74 of the text size high and a character about
        // 0.68 of it wide on average. A font size of 1.15 × the text size gives both, so long pin names fit as in Eagle.
        var size = text.Size * _scale;
        if (size < (Options?.MinTextPixels ?? 3) || string.IsNullOrEmpty(text.Value))
            return;
        var capHeight = size * 0.74;

        // "!CE" is drawn as CE with a bar over it, as in Eagle.
        var (shown, bars) = Overbar.Parse(text.Value);
        var foreground = brush ?? LayerBrush(text.Layer);
        var formatted = new FormattedText(shown, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            Face(text.Font, text.Ratio), size * 1.15, foreground);

        // Offset from the anchor to the top-left of the text box, in unrotated screen space.
        var x = text.Align.H switch
        {
            HAlign.Center => -formatted.Width / 2,
            HAlign.Right => -formatted.Width,
            _ => 0,
        };
        var lastBaseline = formatted.Height - (formatted.Height / Math.Max(1, shown.Split('\n').Length)) + formatted.Baseline;
        var y = text.Align.V switch
        {
            VAlign.Top => -(formatted.Baseline - capHeight),
            VAlign.Center => -(lastBaseline + formatted.Baseline - capHeight) / 2,
            _ => -lastBaseline,
        };

        var anchor = ToScreen(text.Position);
        var transform = Matrix.CreateRotation(-text.Angle * Math.PI / 180) * Matrix.CreateTranslation(anchor.X, anchor.Y);
        using (context.PushTransform(transform))
        {
            context.DrawText(formatted, new Point(x, y));

            // The bar sits a little above the capital letters, over exactly the marked characters.
            var barPen = new Pen(foreground, Math.Max(1, size * 0.08));
            foreach (var (start, length) in bars)
            {
                if (formatted.BuildHighlightGeometry(new Point(x, y), start, length)?.Bounds is not { } box)
                    continue;
                var barY = box.Top + formatted.Baseline - capHeight - size * 0.12;
                context.DrawLine(barPen, new Point(box.Left, barY), new Point(box.Right, barY));
            }
        }
    }

    private CorePoint Snapped(Point screen, bool snap)
    {
        var world = ToWorld(screen);
        return snap && Editor is { } editor ? editor.Grid.Snap(world) : world;
    }

    // MOVE puts the mouse pointer onto what it picked up (a track, a corner, a part's origin).
    private void JumpPointer(ITool tool)
    {
        if (tool.TakePointerJump() is not { } to || !OperatingSystem.IsWindows())
            return;
        var at = ToScreen(to);
        if (at.X < 0 || at.Y < 0 || at.X > Bounds.Width || at.Y > Bounds.Height)
            return;
        var screen = this.PointToScreen(at);
        SetCursorPos(screen.X, screen.Y);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        AltGrid(e.KeyModifiers);
        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsMiddleButtonPressed)
        {
            _panFrom = point.Position;
            _autoFit = false;
            e.Pointer.Capture(this);
            e.Handled = true;
        }
        else if (point.Properties.IsRightButtonPressed && Editor is null && PreviewTool is { } previewRight)
        {
            previewRight.RightClick(PreviewPoint(point.Position, previewRight));
            e.Handled = true;
        }
        else if (point.Properties.IsLeftButtonPressed && Editor is null && PreviewTool is { } previewTool)
        {
            previewTool.Click(PreviewPoint(point.Position, previewTool), PickRadius, e.ClickCount);
            JumpPointer(previewTool);
            PreviewClicked?.Invoke(ToWorld(point.Position));
            e.Handled = true;
        }
        else if (point.Properties.IsRightButtonPressed && Editor?.Tool is { } rightTool)
        {
            rightTool.RightClick(Snapped(point.Position, rightTool.SnapToGrid));
            e.Handled = true;
        }
        else if (point.Properties.IsRightButtonPressed && Editor is { } labelEditor
            && labelEditor.Sheet.TextAt(ToWorld(point.Position), PickRadius) is FalconEDA.Core.Label rightLabel
            && NetOf(labelEditor, rightLabel) is { } labelNet)
        {
            ShowNetMenu(labelEditor, labelNet.Name);
            e.Handled = true;
        }
        else if (point.Properties.IsLeftButtonPressed && e.ClickCount == 2 && Editor is { Tool: null } jumpEditor
            && jumpEditor.Sheet.TextAt(ToWorld(point.Position), PickRadius) is FalconEDA.Core.Label jumpLabel
            && NetOf(jumpEditor, jumpLabel) is { } jumpNet)
        {
            // Double-click on a label: an xref label goes to the sheet it names; another on to the net's next sheet, round and round.
            var places = jumpEditor.Schematic.NetPlaces(jumpNet.Name);
            var next = jumpLabel.Xref
                ? jumpEditor.Schematic.XrefTarget(jumpNet.Name, jumpEditor.SheetIndex, jumpLabel.Rotation.Angle)
                : places.FirstOrDefault(p => p.Sheet > jumpEditor.SheetIndex) ?? places.FirstOrDefault(p => p.Sheet != jumpEditor.SheetIndex);
            if (next is not null)
                jumpEditor.ShowPoint(next.Sheet, next.At);
            _pressAt = null;
            e.Handled = true;
        }
        else if (point.Properties.IsRightButtonPressed && Editor is { } menuEditor
            && PartMenu.PartAt(menuEditor, ToWorld(point.Position), PickRadius) is { } part)
        {
            ShowPartMenu(menuEditor, part, ToWorld(point.Position));
            e.Handled = true;
        }
        else if (point.Properties.IsLeftButtonPressed && Editor?.Tool is { } tool)
        {
            tool.Click(Snapped(point.Position, tool.SnapToGrid), PickRadius, e.ClickCount);
            e.Handled = true;
        }
        else if (point.Properties.IsLeftButtonPressed && Editor is null && _preview is not null)
        {
            PreviewClicked?.Invoke(ToWorld(point.Position));
            e.Handled = true;
        }
        else if (point.Properties.IsLeftButtonPressed && Editor is not null)
        {
            // No tool: a click selects one object, a drag selects everything in a rectangle.
            _pressAt = point.Position;
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    /// <summary>Raised by the right-click menu on a part: the command, where the part was clicked, the pick radius.</summary>
    public event Action<string, CorePoint, double>? PartCommandRequested;

    /// <summary>Raised by Open symbol / Open device in a part's menu: the part, and true for its device.</summary>
    public event Action<Instance, bool>? PartLibraryRequested;

    private static Net? NetOf(Editor editor, FalconEDA.Core.Label label) =>
        editor.Sheet.Nets.Concat(editor.Sheet.Busses).FirstOrDefault(n => n.Labels.Contains(label));

    // Right-click on a net label: every place the net is on, by sheet and frame cell; choosing one goes there.
    private void ShowNetMenu(Editor editor, string net)
    {
        var items = new List<object>
        {
            new MenuItem { Header = $"Net {net}", IsEnabled = false, FontWeight = FontWeight.SemiBold },
            new Separator(),
        };
        foreach (var place in editor.Schematic.NetPlaces(net))
        {
            var title = editor.Schematic.Sheets[place.Sheet].Title.Split('\n')[0].Trim();
            var header = $"Sheet {place.Sheet + 1}{(title.Length > 0 ? " " + title : "")}{(place.Cell is null ? "" : $", {place.Cell}")}{(place.Sheet == editor.SheetIndex ? "  (this sheet)" : "")}";
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => editor.ShowPoint(place.Sheet, place.At);
            items.Add(item);
        }
        var show = new MenuItem { Header = "Show the net" };
        show.Click += (_, _) =>
        {
            try
            {
                foreach (var command in CommandParser.Parse($"SHOW '{net}'"))
                    editor.Message = CommandExecutor.Execute(editor, command);
            }
            catch (CommandException ex)
            {
                editor.Message = "Error: " + ex.Message;
            }
            editor.NotifyChanged();
        };
        items.Add(new Separator());
        items.Add(show);
        var menu = new ContextMenu { ItemsSource = items, Placement = PlacementMode.Pointer };
        menu.Closed += (_, _) => ContextMenu = null;
        ContextMenu = menu;
        menu.Open(this);
    }

    // Right-click on a part with no command running: Eagle's context menu for that part.
    private void ShowPartMenu(Editor editor, Instance part, CorePoint at)
    {
        var radius = PickRadius;
        var items = new List<object>
        {
            new MenuItem { Header = DescribePart(editor, part), IsEnabled = false, FontWeight = FontWeight.SemiBold },
            new Separator(),
        };
        foreach (var (label, command) in PartMenu.Items)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => PartCommandRequested?.Invoke(command, at, radius);
            items.Add(item);
        }
        // As Eagle's Open Symbol and Open Device: the part's library file in the library editor.
        items.Add(new Separator());
        foreach (var (label, device) in new[] { ("Open symbol", false), ("Open device", true) })
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => PartLibraryRequested?.Invoke(part, device);
            items.Add(item);
        }
        var menu = new ContextMenu { ItemsSource = items, Placement = PlacementMode.Pointer };
        menu.Closed += (_, _) => ContextMenu = null;
        ContextMenu = menu;
        menu.Open(this);
    }

    private static string DescribePart(Editor editor, Instance instance)
    {
        var name = editor.Schematic.Parts.TryGetValue(instance.Part, out var p) && p.Value is { Length: > 0 } value
            ? $"{instance.Part}, {value}"
            : instance.Part;
        return string.IsNullOrEmpty(instance.Gate) || instance.Gate.Contains('$')
            ? name
            : $"{name} (gate {instance.Gate})";
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        AltGrid(e.KeyModifiers);
        var position = e.GetPosition(this);
        if (_panFrom is { } from)
        {
            _offset += position - from;
            _panFrom = position;
            InvalidateVisual();
        }

        if (_pressAt is { } start)
        {
            var travel = position - start;
            if (_dragRect is not null || Math.Abs(travel.X) + Math.Abs(travel.Y) > DragThreshold)
            {
                _dragRect = new Rect(start, position).Normalize();
                InvalidateVisual();
            }
        }

        if (Editor is not { } editor)
        {
            if (PreviewTool is { } previewTool)
            {
                previewTool.Move(PreviewPoint(position, previewTool));
                InvalidateVisual();
            }
            PreviewCursorMoved?.Invoke(PreviewTool is { SnapToGrid: true } && PreviewSnap is { } snap ? snap(ToWorld(position)) : ToWorld(position));
            return;
        }

        var snapped = editor.Grid.Snap(ToWorld(position));
        CursorMoved?.Invoke(snapped);
        if (editor.Tool is { } tool)
        {
            tool.Move(Snapped(position, tool.SnapToGrid));
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton == MouseButton.Middle && _panFrom is not null)
        {
            _panFrom = null;
            e.Pointer.Capture(null);
        }

        if (e.InitialPressMouseButton == MouseButton.Left && _pressAt is { } start && Editor is { } editor)
        {
            Selection picked;
            if (_dragRect is { } rect)
            {
                var a = ToWorld(rect.TopLeft);
                var b = ToWorld(rect.BottomRight);
                picked = editor.Sheet.SelectIn(new FalconEDA.Core.Rect(
                    new CorePoint(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)),
                    new CorePoint(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y))));
            }
            else
            {
                picked = editor.Sheet.SelectAt(ToWorld(start), PickRadius);
            }

            // Ctrl adds to the group or removes from it; otherwise the pick replaces the group.
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                editor.Selection.Toggle(picked);
            }
            else
            {
                editor.Selection.Clear();
                editor.Selection.UnionWith(picked);
            }

            _pressAt = null;
            _dragRect = null;
            e.Pointer.Capture(null);
            editor.NotifyChanged();
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        ZoomAt(Math.Pow(1.2, e.Delta.Y), e.GetPosition(this));
        e.Handled = true;
    }
}
