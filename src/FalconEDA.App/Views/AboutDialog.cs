using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace FalconEDA.App.Views;

/// <summary>Help, About: the logo, the version and what the program is built on.</summary>
public sealed class AboutDialog : Window
{
    public AboutDialog()
    {
        Title = "About FalconEDA";
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#1E2228"));

        var grey = new SolidColorBrush(Color.Parse("#C8CCD2"));
        TextBlock Line(string text, double size = 13, IBrush? brush = null) => new()
        {
            Text = text,
            FontSize = size,
            Foreground = brush ?? grey,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };

        var version = typeof(AboutDialog).Assembly.GetName().Version;
        var stack = new StackPanel { Spacing = 6, Margin = new Thickness(24, 20, 24, 16) };
        stack.Children.Add(new Image
        {
            Source = new Bitmap(AssetLoader.Open(new Uri("avares://FalconEDA.App/Assets/falcon-logo.png"))),
            Width = 280,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        stack.Children.Add(Line("Schematics and PCBs", 14));
        stack.Children.Add(Line(version is null ? "" : $"Version {version.Major}.{version.Minor}.{version.Build}", 13,
            new SolidColorBrush(Color.Parse("#FD9018"))));
        stack.Children.Add(new Border { Height = 6 });
        stack.Children.Add(Line("Open-source electronics design software."));
        stack.Children.Add(Line($".NET {Environment.Version} and Avalonia {typeof(Window).Assembly.GetName().Version?.ToString(3)}", 12,
            new SolidColorBrush(Color.Parse("#7A808A"))));
        stack.Children.Add(Line("github.com/lwathelet/FalconEDA", 12, new SolidColorBrush(Color.Parse("#7A808A"))));

        var ok = new Button { Content = "OK", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, Foreground = Brushes.White, Background = new SolidColorBrush(Color.Parse("#3A4048")), IsDefault = true, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        ok.Click += (_, _) => Close();
        stack.Children.Add(ok);
        Content = new Border { BorderBrush = new SolidColorBrush(Color.Parse("#FD6A12")), BorderThickness = new Thickness(0, 3, 0, 0), Child = stack };
    }
}
