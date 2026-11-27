using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using FalconEDA.App.Controls;
using FalconEDA.Commands;

namespace FalconEDA.App.Services;

/// <summary>A paper size in mm, portrait, with its System.Drawing paper kind number.</summary>
public sealed record Paper(string Name, double Width, double Height, int Kind)
{
    public static readonly Paper[] All =
    [
        new("A4 (210 x 297 mm)", 210, 297, 9),
        new("A3 (297 x 420 mm)", 297, 420, 8),
        new("A5 (148 x 210 mm)", 148, 210, 11),
        new("Letter (8.5 x 11 inch)", 215.9, 279.4, 1),
        new("Legal (8.5 x 14 inch)", 215.9, 355.6, 5),
        new("Tabloid (11 x 17 inch)", 279.4, 431.8, 3),
    ];

    public override string ToString() => Name;
}

/// <summary>How sheets are put on paper; kept in the settings between uses.</summary>
public sealed class PrintOptions
{
    public string Printer { get; set; } = "";
    public string Paper { get; set; } = Services.Paper.All[0].Name;
    public bool Landscape { get; set; } = true;
    /// <summary>1 prints at real size; a drawing larger than the paper is reduced to fit one page.</summary>
    public double Scale { get; set; } = 1;
    public bool Black { get; set; } = true;
    public bool Caption { get; set; } = true;
    public double Left { get; set; } = 5;
    public double Right { get; set; } = 5;
    public double Top { get; set; } = 5;
    public double Bottom { get; set; } = 5;

    public Paper PaperSize => Services.Paper.All.FirstOrDefault(p => p.Name == Paper) ?? Services.Paper.All[0];

    /// <summary>The page in mm, turned for landscape.</summary>
    public (double Width, double Height) PageMm =>
        Landscape ? (Math.Max(PaperSize.Width, PaperSize.Height), Math.Min(PaperSize.Width, PaperSize.Height))
                  : (Math.Min(PaperSize.Width, PaperSize.Height), Math.Max(PaperSize.Width, PaperSize.Height));
}

/// <summary>
/// Prints sheets: each sheet is drawn on its own page, in black or in colour on white, centred within the borders,
/// at the chosen scale or smaller to fit. Pages go to a Windows printer or into a PDF file.
/// </summary>
public static class Printing
{
    private const double CaptionMm = 4;
    private const double PrintDpi = 300;

    /// <summary>The scale a sheet is printed at: the chosen one, or less when the drawing would not fit.</summary>
    public static double ActualScale(Editor editor, int sheet, PrintOptions options)
    {
        var canvas = Canvas(editor, sheet, options);
        try
        {
            return Fit(canvas, options).Scale;
        }
        finally
        {
            canvas.Editor = null;
        }
    }

    /// <summary>One page with the sheet drawn on it, <paramref name="dpi"/> pixels per inch.</summary>
    public static RenderTargetBitmap RenderPage(Editor editor, int sheet, PrintOptions options, double dpi, string caption)
    {
        var (width, height) = options.PageMm;
        var pixelsPerMm = dpi / 25.4;
        var size = new PixelSize(Math.Max(1, (int)Math.Round(width * pixelsPerMm)), Math.Max(1, (int)Math.Round(height * pixelsPerMm)));
        var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
        var canvas = Canvas(editor, sheet, options);
        try
        {
            var (scale, x, y) = Fit(canvas, options);
            canvas.PlaceForPrint(scale * pixelsPerMm, new Point(x * pixelsPerMm, y * pixelsPerMm));
            using var context = bitmap.CreateDrawingContext();
            context.FillRectangle(Brushes.White, new Rect(0, 0, size.Width, size.Height));
            canvas.Render(context);
            if (options.Caption && caption.Length > 0)
            {
                var text = new FormattedText(caption, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Arial"), 2.2 * pixelsPerMm, Brushes.Black);
                context.DrawText(text, new Point(options.Left * pixelsPerMm, (height - options.Bottom - 3) * pixelsPerMm));
            }
        }
        finally
        {
            canvas.Editor = null;
        }
        return bitmap;
    }

    /// <summary>The caption Eagle prints under a sheet: date, file and sheet number.</summary>
    public static string Caption(Editor editor, int sheet) =>
        $"{DateTime.Now:dd.MM.yyyy HH:mm}   {editor.FilePath ?? "untitled"}   (sheet {sheet + 1}/{editor.Schematic.Sheets.Count})";

    private static EditorCanvas Canvas(Editor editor, int sheet, PrintOptions options) =>
        new() { PrintMode = true, PrintSheet = sheet, PrintBlack = options.Black, Editor = editor };

    // The scale and where the drawing's top left corner goes on the page (mm), centred within the borders.
    private static (double Scale, double X, double Y) Fit(EditorCanvas canvas, PrintOptions options)
    {
        var (width, height) = options.PageMm;
        var areaWidth = Math.Max(1, width - options.Left - options.Right);
        var areaHeight = Math.Max(1, height - options.Top - options.Bottom - (options.Caption ? CaptionMm : 0));
        if (canvas.DrawingBounds is not { } bounds || bounds.Width <= 0 || bounds.Height <= 0)
            return (options.Scale, options.Left, options.Top);

        var scale = Math.Min(options.Scale > 0 ? options.Scale : 1, Math.Min(areaWidth / bounds.Width, areaHeight / bounds.Height));
        return (scale,
            options.Left + (areaWidth - bounds.Width * scale) / 2,
            options.Top + (areaHeight - bounds.Height * scale) / 2);
    }

    // The page's pixels, 4 bytes each (blue, green, red, alpha), row after row.
    private static byte[] Pixels(Bitmap bitmap)
    {
        var size = bitmap.PixelSize;
        var buffer = new byte[size.Width * size.Height * 4];
        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), buffer.Length, size.Width * 4);
        }
        finally
        {
            handle.Free();
        }
        return buffer;
    }

    /// <summary>Writes the sheets to a PDF file, one page per sheet, each page an image at 300 dpi.</summary>
    public static void SavePdf(string path, Editor editor, IReadOnlyList<int> sheets, PrintOptions options)
    {
        var (width, height) = options.PageMm;
        var points = (W: width / 25.4 * 72, H: height / 25.4 * 72);
        var objects = new List<byte[]>();
        byte[] Text(string s) => Encoding.ASCII.GetBytes(s);
        static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        // 1 catalog, 2 pages, then for each sheet: page, contents, image.
        objects.Add(Text("<< /Type /Catalog /Pages 2 0 R >>"));
        var kids = string.Join(" ", sheets.Select((_, i) => $"{3 + 3 * i} 0 R"));
        objects.Add(Text($"<< /Type /Pages /Kids [{kids}] /Count {sheets.Count} >>"));
        for (var i = 0; i < sheets.Count; i++)
        {
            using var page = RenderPage(editor, sheets[i], options, PrintDpi, Caption(editor, sheets[i]));
            var size = page.PixelSize;
            var bgra = Pixels(page);
            var rgb = new byte[size.Width * size.Height * 3];
            for (int p = 0, q = 0; p < bgra.Length; p += 4, q += 3)
            {
                rgb[q] = bgra[p + 2];
                rgb[q + 1] = bgra[p + 1];
                rgb[q + 2] = bgra[p];
            }
            using var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
                zlib.Write(rgb);

            var content = Text($"q {N(points.W)} 0 0 {N(points.H)} 0 0 cm /Im0 Do Q");
            objects.Add(Text($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(points.W)} {N(points.H)}] /Resources << /XObject << /Im0 {5 + 3 * i} 0 R >> >> /Contents {4 + 3 * i} 0 R >>"));
            objects.Add(Stream($"<< /Length {content.Length} >>", content));
            objects.Add(Stream($"<< /Type /XObject /Subtype /Image /Width {size.Width} /Height {size.Height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {compressed.Length} >>", compressed.ToArray()));
        }

        using var file = File.Create(path);
        void Write(byte[] bytes) => file.Write(bytes);
        Write(Text("%PDF-1.4\n%âãÏÓ\n"));
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(file.Position);
            Write(Text($"{i + 1} 0 obj\n"));
            Write(objects[i]);
            Write(Text("\nendobj\n"));
        }
        var xref = file.Position;
        var table = new StringBuilder($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            table.Append($"{offset:D10} 00000 n \n");
        table.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        Write(Text(table.ToString()));

        static byte[] Stream(string dictionary, byte[] data) =>
            [.. Encoding.ASCII.GetBytes(dictionary + "\nstream\n"), .. data, .. Encoding.ASCII.GetBytes("\nendstream")];
    }

    /// <summary>The printers Windows knows, and its default one.</summary>
    public static (IReadOnlyList<string> Printers, string Default) Printers()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(6, 1))
            return ([], "");
        var printers = System.Drawing.Printing.PrinterSettings.InstalledPrinters.Cast<string>().ToList();
        return (printers, new System.Drawing.Printing.PrinterSettings().PrinterName);
    }

    /// <summary>Sends the sheets to a Windows printer, one page each.</summary>
    [SupportedOSPlatform("windows6.1")]
    public static void Print(string printer, int copies, Editor editor, IReadOnlyList<int> sheets, PrintOptions options)
    {
        using var document = new System.Drawing.Printing.PrintDocument();
        document.DocumentName = Path.GetFileName(editor.FilePath ?? "untitled");
        document.PrinterSettings.PrinterName = printer;
        document.PrinterSettings.Copies = (short)Math.Clamp(copies, 1, 999);
        document.DefaultPageSettings.Landscape = options.Landscape;
        if (document.PrinterSettings.PaperSizes.Cast<System.Drawing.Printing.PaperSize>()
                .FirstOrDefault(p => (int)p.Kind == options.PaperSize.Kind) is { } paper)
            document.DefaultPageSettings.PaperSize = paper;

        var (width, height) = options.PageMm;
        var next = 0;
        document.PrintPage += (_, e) =>
        {
            using var page = RenderPage(editor, sheets[next], options, PrintDpi, Caption(editor, sheets[next]));
            using var image = ToGdi(page);
            // The graphics start at the printer's unprintable margin; the page image covers the whole paper.
            var origin = e.PageSettings.Landscape
                ? (X: e.PageSettings.HardMarginY, Y: e.PageSettings.HardMarginX)
                : (X: e.PageSettings.HardMarginX, Y: e.PageSettings.HardMarginY);
            e.Graphics!.DrawImage(image, new System.Drawing.RectangleF(-origin.X, -origin.Y, (float)(width / 25.4 * 100), (float)(height / 25.4 * 100)));
            next++;
            e.HasMorePages = next < sheets.Count;
        };
        document.Print();
    }

    [SupportedOSPlatform("windows6.1")]
    private static System.Drawing.Bitmap ToGdi(Bitmap page)
    {
        var size = page.PixelSize;
        var pixels = Pixels(page);
        var image = new System.Drawing.Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        var data = image.LockBits(new System.Drawing.Rectangle(0, 0, size.Width, size.Height),
            System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        try
        {
            for (var row = 0; row < size.Height; row++)
                Marshal.Copy(pixels, row * size.Width * 4, data.Scan0 + row * data.Stride, size.Width * 4);
        }
        finally
        {
            image.UnlockBits(data);
        }
        image.SetResolution((float)PrintDpi, (float)PrintDpi);
        return image;
    }
}
