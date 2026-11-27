using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FalconEDA.Core;

namespace FalconEDA.App.Services;

/// <summary>
/// Reads the words of a picture with Windows' own text recognition, offline. The picture is read as it is and
/// turned a quarter both ways, so names written upwards or downwards (top and bottom pins) are found too; every
/// word comes back with its box in the picture's pixels.
/// </summary>
public static class PictureOcr
{
#if WINDOWS
    public static bool IsAvailable => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240);

    public static async Task<IReadOnlyList<IReadOnlyList<OcrWord>>> ReadAsync(byte[] picture)
    {
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        using (var writer = new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(picture);
            await writer.StoreAsync();
            await writer.FlushAsync();
        }
        stream.Seek(0);
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
        var engine = Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"))
            ?? Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages()
            ?? throw new InvalidOperationException("Windows has no text recognition language installed (Settings, Time & language, Language: add English).");

        double width = decoder.PixelWidth, height = decoder.PixelHeight;
        // Small drawings are enlarged: the recognition wants letters of 20 pixels or more.
        var scale = Math.Clamp(2400 / Math.Max(width, height), 1, 4);
        var lines = new List<IReadOnlyList<OcrWord>>();
        foreach (var rotation in new[]
                 {
                     Windows.Graphics.Imaging.BitmapRotation.None,
                     Windows.Graphics.Imaging.BitmapRotation.Clockwise90Degrees,
                     Windows.Graphics.Imaging.BitmapRotation.Clockwise270Degrees,
                 })
        {
            var transform = new Windows.Graphics.Imaging.BitmapTransform
            {
                ScaledWidth = (uint)Math.Round(width * scale),
                ScaledHeight = (uint)Math.Round(height * scale),
                Rotation = rotation,
                InterpolationMode = Windows.Graphics.Imaging.BitmapInterpolationMode.Fant,
            };
            using var bitmap = await decoder.GetSoftwareBitmapAsync(
                Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied, transform,
                Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation, Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
            var result = await engine.RecognizeAsync(bitmap);

            // Back from the turned, enlarged picture to the picture's own pixels.
            Point Back(double u, double v) => rotation switch
            {
                Windows.Graphics.Imaging.BitmapRotation.Clockwise90Degrees => new Point(v / scale, height - u / scale),
                Windows.Graphics.Imaging.BitmapRotation.Clockwise270Degrees => new Point(width - v / scale, u / scale),
                _ => new Point(u / scale, v / scale),
            };
            var vertical = rotation != Windows.Graphics.Imaging.BitmapRotation.None;
            foreach (var line in result.Lines)
            {
                var words = line.Words.Select(w =>
                {
                    var r = w.BoundingRect;
                    var a = Back(r.X, r.Y);
                    var b = Back(r.X + r.Width, r.Y + r.Height);
                    var box = new Rect(new Point(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)), new Point(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)));
                    return new OcrWord(w.Text, box, vertical);
                }).ToList();
                // A turned pass may read again what the first pass read across: keep the first reading.
                if (vertical)
                    words = words.Where(w => !lines.SelectMany(l => l).Any(o => !o.Vertical && Overlaps(o.Box, w.Box))).ToList();
                if (words.Count > 0)
                    lines.Add(words);
            }
        }

        return lines;
    }

    /// <summary>
    /// The picture on the clipboard as PNG (a screenshot, an image copied from a PDF or a browser, or a copied
    /// picture file), or null when there is none. Call it on the UI thread.
    /// </summary>
    public static async Task<byte[]?> PictureFromClipboardAsync()
    {
        var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
        Windows.Storage.Streams.IRandomAccessStream? stream = null;
        if (content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Bitmap))
        {
            stream = await (await content.GetBitmapAsync()).OpenReadAsync();
        }
        else if (content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
        {
            var file = (await content.GetStorageItemsAsync()).OfType<Windows.Storage.StorageFile>()
                .FirstOrDefault(f => f.FileType.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff");
            if (file is not null)
                stream = await file.OpenReadAsync();
        }
        if (stream is null)
            return null;
        using (stream)
        {
            // Whatever the clipboard holds (often a bitmap), it is made a PNG for the preview and the reading.
            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
            using var png = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, png);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync();
            var bytes = new byte[png.Size];
            png.Seek(0);
            using var reader = new Windows.Storage.Streams.DataReader(png);
            await reader.LoadAsync((uint)png.Size);
            reader.ReadBytes(bytes);
            return bytes;
        }
    }

    private static bool Overlaps(Rect a, Rect b) =>
        a.Min.X < b.Max.X && b.Min.X < a.Max.X && a.Min.Y < b.Max.Y && b.Min.Y < a.Max.Y;
#else
    public static bool IsAvailable => false;

    public static Task<IReadOnlyList<IReadOnlyList<OcrWord>>> ReadAsync(byte[] picture) =>
        throw new PlatformNotSupportedException("Reading pictures uses Windows' text recognition; on this system use the AI prompt.");

    public static Task<byte[]?> PictureFromClipboardAsync() => Task.FromResult<byte[]?>(null);
#endif
}
