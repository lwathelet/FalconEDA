using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using FalconEDA.Core;

namespace FalconEDA.App.Views;

/// <summary>
/// The findings of ERC, errors first. Selecting one shows its sheet and marks the place; the window stays open
/// beside the drawing while things are fixed, and Check again runs ERC anew. Approve accepts a finding as
/// intended (saved with the schematic, as in Eagle); approved ones are listed last, greyed.
/// </summary>
public sealed class ErcWindow : Window
{
    private readonly ListBox _list;
    private readonly TextBlock _summary = new() { Margin = new Thickness(0, 0, 0, 6) };
    private readonly TextBlock _netNames = new() { Margin = new Thickness(0, 0, 0, 6), FontWeight = FontWeight.SemiBold };
    private readonly Button _approve = new() { Content = "Approve", MinWidth = 100, IsEnabled = false };

    public ErcWindow(Action<ErcIssue> show, Action checkAgain, Action<ErcIssue, bool> approve)
    {
        Title = "ERC";
        Width = 620;
        Height = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _list = new ListBox
        {
            ItemTemplate = new FuncDataTemplate<ErcIssue>((issue, _) =>
            {
                var row = new DockPanel();
                var mark = new Border
                {
                    Width = 10,
                    Height = 10,
                    CornerRadius = new CornerRadius(5),
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = issue?.Approved == true ? Brushes.Gray : issue?.Severity == ErcSeverity.Error ? Brushes.Red : Brushes.Orange,
                };
                DockPanel.SetDock(mark, Dock.Left);
                var sheet = new TextBlock
                {
                    Text = issue is null ? "" : $"{(issue.Approved ? "approved, " : "")}sheet {issue.Sheet + 1}",
                    Opacity = 0.6,
                    Margin = new Thickness(8, 0, 0, 0),
                };
                DockPanel.SetDock(sheet, Dock.Right);
                row.Children.Add(mark);
                row.Children.Add(sheet);
                row.Children.Add(new TextBlock { Text = issue?.Message, TextWrapping = TextWrapping.Wrap, Opacity = issue?.Approved == true ? 0.5 : 1 });
                return row;
            }),
        };
        _list.SelectionChanged += (_, _) =>
        {
            var selected = _list.SelectedItem as ErcIssue;
            _approve.IsEnabled = selected is not null;
            _approve.Content = selected?.Approved == true ? "Unapprove" : "Approve";
            if (selected is not null)
                show(selected);
        };
        _approve.Click += (_, _) =>
        {
            if (_list.SelectedItem is not ErcIssue issue)
                return;
            _keepAt = _list.SelectedIndex;
            approve(issue, !issue.Approved);
        };

        var again = new Button { Content = "Check again", MinWidth = 100 };
        again.Click += (_, _) => checkAgain();
        var close = new Button { Content = "Close", MinWidth = 90, IsCancel = true };
        close.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(_approve);
        buttons.Children.Add(again);
        buttons.Children.Add(close);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(_netNames, Dock.Top);
        root.Children.Add(_netNames);
        DockPanel.SetDock(_summary, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(_summary);
        root.Children.Add(buttons);
        root.Children.Add(new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Child = _list });
        Content = root;
    }

    // After approving, the next finding is selected, so several can be approved in a row.
    private int _keepAt = -1;

    public void Show(IReadOnlyList<ErcIssue> issues)
    {
        var open = issues.Where(i => !i.Approved).ToList();
        var errors = open.Count(i => i.Severity == ErcSeverity.Error);
        var approved = issues.Count - open.Count;
        // The checks that passed are said too, as Eagle says "Board and schematic are consistent".
        var labelIssues = open.Count(Erc.IsNetNameIssue);
        _netNames.Text = labelIssues == 0 ? "✔ " + Erc.NetNamesReadable : $"✖ Net names or pins are superimposed or unreadable ({labelIssues})";
        _netNames.Foreground = labelIssues == 0 ? Brushes.ForestGreen : Brushes.Firebrick;
        _summary.Text = (open.Count == 0
            ? "No errors, no warnings."
            : $"{errors} error(s), {open.Count - errors} warning(s). Select one to see where it is.")
            + (approved > 0 ? $" {approved} approved." : "");
        _list.ItemsSource = issues;
        if (_keepAt >= 0 && issues.Count > 0)
            _list.SelectedIndex = Math.Min(_keepAt, issues.Count - 1);
        _keepAt = -1;
    }
}
