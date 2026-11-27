using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace FalconEDA.App.Views;

/// <summary>Asks a yes/no question; returns true for the action button.</summary>
public sealed class ConfirmDialog : Window
{
    public ConfirmDialog(string title, string question, string action)
    {
        Title = title;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var yes = new Button { Content = action, MinWidth = 90 };
        yes.Click += (_, _) => Close(true);
        var no = new Button { Content = "Cancel", MinWidth = 90, IsDefault = true, IsCancel = true };
        no.Click += (_, _) => Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(yes);
        buttons.Children.Add(no);

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap });
        root.Children.Add(buttons);
        Content = root;
    }
}
