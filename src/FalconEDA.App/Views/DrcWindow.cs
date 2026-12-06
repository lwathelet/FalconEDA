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
/// The findings of the DRC, by kind, errors first. Selecting one shows the place on the board, marked; the window
/// stays open beside the board while things are fixed, and Check again runs the DRC anew (polygons poured first).
/// Approve accepts a finding as intended (saved in the board); approved ones are listed last, greyed.
/// </summary>
public sealed class DrcWindow : Window
{
    private readonly ListBox _list;
    private readonly TextBlock _summary = new() { Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _filter = new() { MinWidth = 160 };
    private readonly Button _approve = new() { Content = "Approve", MinWidth = 100, IsEnabled = false };
    private IReadOnlyList<DrcIssue> _issues = [];

    public DrcWindow(Action<DrcIssue> show, Action checkAgain, Action<DrcIssue, bool> approve)
    {
        Title = "DRC";
        Width = 680;
        Height = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _list = new ListBox
        {
            ItemTemplate = new FuncDataTemplate<DrcIssue>((issue, _) =>
            {
                var row = new DockPanel();
                var mark = new Border
                {
                    Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = issue?.Approved == true ? Brushes.Gray : issue?.Kind is "Airwire" ? Brushes.Orange : Brushes.Red,
                };
                DockPanel.SetDock(mark, Dock.Left);
                var where = new TextBlock
                {
                    Text = issue is null ? "" : $"{(issue.Approved ? "approved, " : "")}{issue.Kind}{(issue.Layer > 0 ? $", layer {issue.Layer}" : "")}",
                    Opacity = 0.6, Margin = new Thickness(8, 0, 0, 0),
                };
                DockPanel.SetDock(where, Dock.Right);
                row.Children.Add(mark);
                row.Children.Add(where);
                row.Children.Add(new TextBlock { Text = issue?.Text, TextWrapping = TextWrapping.Wrap, Opacity = issue?.Approved == true ? 0.5 : 1 });
                return row;
            }),
        };
        _list.SelectionChanged += (_, _) =>
        {
            if (_list.SelectedItem is DrcIssue issue)
                show(issue);
            UpdateApprove();
        };
        _approve.Click += (_, _) =>
        {
            if (_list.SelectedItem is DrcIssue issue)
                approve(issue, !issue.Approved);
        };
        _filter.SelectionChanged += (_, _) => Fill();

        var again = new Button { Content = "Check again", MinWidth = 100 };
        again.Click += (_, _) => checkAgain();
        var close = new Button { Content = "Close", MinWidth = 90, IsCancel = true };
        close.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(_approve);
        buttons.Children.Add(again);
        buttons.Children.Add(close);

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var show_ = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        show_.Children.Add(new TextBlock { Text = "Show:", VerticalAlignment = VerticalAlignment.Center });
        show_.Children.Add(_filter);
        DockPanel.SetDock(show_, Dock.Right);
        top.Children.Add(show_);
        top.Children.Add(_summary);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(buttons);
        root.Children.Add(_list);
        Content = root;
    }

    public void Show(IReadOnlyList<DrcIssue> issues)
    {
        _issues = issues;
        var kinds = new List<string> { "All" };
        kinds.AddRange(issues.Select(i => i.Kind).Distinct());
        var keep = _filter.SelectedItem as string;
        _filter.ItemsSource = kinds.Select(k => k == "All" ? $"All ({issues.Count})" : $"{k} ({issues.Count(i => i.Kind == k)})").ToList();
        _filter.SelectedIndex = Math.Max(0, kinds.FindIndex(k => keep?.StartsWith(k) == true));
        var errors = issues.Where(i => !i.Approved).ToList();
        var approved = issues.Count - errors.Count;
        _summary.Text = (errors.Count == 0
            ? "No errors: the board meets its design rules and is fully routed."
            : $"{errors.Count} error(s): " + string.Join(", ", errors.GroupBy(i => i.Kind).Select(g => $"{g.Count()} {g.Key.ToLowerInvariant()}")) + ".")
            + (approved > 0 ? $" {approved} approved." : "");
        Fill();
        UpdateApprove();
    }

    private void UpdateApprove()
    {
        var issue = _list.SelectedItem as DrcIssue;
        _approve.IsEnabled = issue is not null && issue.Kind != "Airwire";
        _approve.Content = issue?.Approved == true ? "Disapprove" : "Approve";
        ToolTip.SetTip(_approve, issue?.Approved == true ? "Take back the approval (saved in the board)." : "Accept this finding as intended (saved in the board).");
    }

    private void Fill()
    {
        var chosen = _filter.SelectedItem as string ?? "All";
        _list.ItemsSource = chosen.StartsWith("All") ? _issues : _issues.Where(i => chosen.StartsWith(i.Kind + " (")).ToList();
    }
}
