using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace FalconEDA.App.Views;

/// <summary>The window shown while the program starts: the falcon, the name and what is happening.</summary>
public sealed class SplashWindow : Window
{
    private readonly TextBlock _status = new()
    {
        Text = "Starting...",
        Foreground = new SolidColorBrush(Color.Parse("#FD9018")),
        FontSize = 12,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    public SplashWindow()
    {
        Title = "FalconEDA";
        Width = 420;
        Height = 330;
        CanResize = false;
        ShowInTaskbar = false;
        WindowDecorations = Avalonia.Controls.WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        Background = new SolidColorBrush(Color.Parse("#1E2228"));

        var logo = new Image
        {
            Source = new Bitmap(AssetLoader.Open(new System.Uri("avares://FalconEDA.App/Assets/falcon-logo.png"))),
            Width = 300,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var line = new TextBlock
        {
            Text = "Schematics and PCBs",
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.Parse("#C8CCD2")),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var version = typeof(SplashWindow).Assembly.GetName().Version;
        var stack = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(logo);
        stack.Children.Add(line);
        stack.Children.Add(new Border { Height = 14 });
        stack.Children.Add(_status);
        var corner = new TextBlock
        {
            Text = version is null ? "" : $"{version.Major}.{version.Minor}.{version.Build}",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#7A808A")),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 12, 8),
        };
        var grid = new Grid();
        grid.Children.Add(stack);
        grid.Children.Add(corner);
        Content = new Border { BorderBrush = new SolidColorBrush(Color.Parse("#FD6A12")), BorderThickness = new Thickness(1), Child = grid };
    }

    /// <summary>What the program is doing now.</summary>
    public string Status
    {
        get => _status.Text ?? "";
        set => _status.Text = value;
    }
}
