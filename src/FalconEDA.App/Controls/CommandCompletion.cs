using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace FalconEDA.App.Controls;

/// <summary>
/// The command line's helpers. While the first word is typed, a list under the box offers the commands that start
/// with it when there are several (D: DELETE, DIMENSION, DISPLAY, DRC); Up and Down pick one, Tab or Enter takes it,
/// Esc closes the list. And typing in the window while no text box has the focus goes into the command line.
/// </summary>
public sealed class CommandCompletion
{
    private readonly TextBox _box;
    private readonly IReadOnlyList<string> _commands;
    private readonly ListBox _list = new() { MaxHeight = 260, MinWidth = 160, FontFamily = new FontFamily("Consolas") };
    private readonly Popup _popup;
    private bool _taking;

    public static CommandCompletion Attach(Window window, TextBox box, IReadOnlyList<string> commands) => new(window, box, commands);

    private CommandCompletion(Window window, TextBox box, IReadOnlyList<string> commands)
    {
        _box = box;
        _commands = commands;
        _popup = new Popup
        {
            PlacementTarget = box,
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            IsLightDismissEnabled = false,
            Child = new Border { Background = Brushes.White, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = _list },
        };
        // The popup belongs to the box's panel so it closes with the window; put before the box, which may be the
        // panel's last child that fills the row.
        if (box.Parent is Panel panel)
            panel.Children.Insert(panel.Children.IndexOf(box), _popup);
        _list.Focusable = false;
        _list.PointerReleased += (_, _) => Take();
        box.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty && !_taking)
                Update();
        };
        box.LostFocus += (_, _) => _popup.IsOpen = false;
        // On the window, so it comes before the box's own keys and key bindings (history on Up and Down, Enter runs the line).
        window.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel, handledEventsToo: false);
        window.AddHandler(InputElement.TextInputEvent, (_, e) =>
        {
            if (e.Source is TextBox || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0]))
                return;
            if (window.FocusManager?.GetFocusedElement() is TextBox)
                return;
            box.Focus();
            box.Text = (box.Text ?? "") + e.Text;
            box.CaretIndex = box.Text.Length;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>The commands offered for the typed text: the first word, while nothing follows it.</summary>
    public static IReadOnlyList<string> Proposals(IReadOnlyList<string> commands, string? text)
    {
        var word = (text ?? "").TrimStart();
        if (word.Length == 0 || word.Any(c => char.IsWhiteSpace(c) || c is ';' or '('))
            return [];
        var upper = word.ToUpperInvariant();
        var matches = commands.Where(c => c.StartsWith(upper, StringComparison.Ordinal)).ToList();
        // One left, or typed in full: nothing to choose.
        return matches.Count > 1 && !matches.Contains(upper) ? matches : [];
    }

    private void Update()
    {
        var proposals = Proposals(_commands, _box.Text);
        _list.ItemsSource = proposals;
        _list.SelectedIndex = -1;
        _popup.IsOpen = proposals.Count > 0 && _box.IsFocused;
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (!_popup.IsOpen || !_box.IsFocused)
            return;
        var count = _list.ItemCount;
        switch (e.Key)
        {
            case Key.Down:
                _list.SelectedIndex = (_list.SelectedIndex + 1) % count;
                break;
            case Key.Up:
                _list.SelectedIndex = _list.SelectedIndex <= 0 ? count - 1 : _list.SelectedIndex - 1;
                break;
            case Key.Tab:
                if (_list.SelectedIndex < 0)
                    _list.SelectedIndex = 0;
                Take();
                break;
            case Key.Enter when _list.SelectedIndex >= 0:
                Take();
                break;
            case Key.Escape:
                _popup.IsOpen = false;
                break;
            default:
                return;
        }
        if (_list.SelectedItem is not null)
            _list.ScrollIntoView(_list.SelectedItem);
        e.Handled = true;
    }

    // The chosen command replaces the typed word, with a space for what follows.
    private void Take()
    {
        if (_list.SelectedItem is not string command)
            return;
        _taking = true;
        _box.Text = command + " ";
        _box.CaretIndex = _box.Text.Length;
        _taking = false;
        _popup.IsOpen = false;
        _box.Focus();
    }
}
