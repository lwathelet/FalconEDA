using System;
using Avalonia;
using Avalonia.Controls;

namespace FalconEDA.App.Views;

/// <summary>Keeps windows inside the screen they open on, and the library editor's text a size smaller.</summary>
public static class WindowSizing
{
    /// <summary>The text size of the library editor's windows (the default is 14).</summary>
    public const double CompactFontSize = 12;

    /// <summary>
    /// When the window opens: no larger than the screen's working area (minus a margin), centred on it.
    /// On a small or highly scaled screen the window shrinks instead of running off the edges.
    /// </summary>
    public static void FitToScreen(Window window, bool compact = false)
    {
        if (compact)
            window.FontSize = CompactFontSize;
        window.Opened += (_, _) =>
        {
            var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
            if (screen is null)
                return;
            var scaling = screen.Scaling;
            var area = screen.WorkingArea;
            var maxWidth = area.Width / scaling - 40;
            var maxHeight = area.Height / scaling - 60;
            var width = Math.Min(double.IsNaN(window.Width) ? window.Bounds.Width : window.Width, maxWidth);
            var height = Math.Min(double.IsNaN(window.Height) ? window.Bounds.Height : window.Height, maxHeight);
            if (width <= 0 || height <= 0)
                return;
            window.Width = width;
            window.Height = height;
            window.Position = new PixelPoint(
                area.X + (int)((area.Width - width * scaling) / 2),
                area.Y + (int)((area.Height - height * scaling) / 2));
        };
    }
}
