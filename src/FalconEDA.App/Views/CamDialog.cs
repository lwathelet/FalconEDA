using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FalconEDA.App.Controls;
using FalconEDA.App.Services;
using FalconEDA.Core;

namespace FalconEDA.App.Views;

/// <summary>
/// The CAM processor: the board's CAM job (its .cam, else the standard one for its layers). The Gerber files are
/// listed on the left and can be added, removed and put in order; the one selected shows its name, function,
/// side, copper layer number, file name and the board layers it draws, with a preview. The job is saved back as a
/// .cam; Write files makes the files (existing ones replaced only after asking), with a zip if wanted.
/// </summary>
public sealed class CamDialog : Window
{
    private static readonly string[] Functions = ["Copper", "Profile", "Soldermask", "Paste", "Legend", "Other"];
    private static readonly string[] Sides = ["top", "bottom", "Inner", ""];

    private readonly Board _board;
    private readonly string _boardPath;
    private readonly List<CamLayer> _outputs = new();
    private CamJob _job;
    private string? _jobPath;
    private bool _filling;

    private readonly TextBlock _jobName = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _folder = new();
    private readonly ListBox _list = new();
    private readonly TextBox _name = new();
    private readonly ComboBox _function = new() { ItemsSource = Functions, MinWidth = 130 };
    private readonly ComboBox _side = new() { ItemsSource = new[] { "Top", "Bottom", "Inner", "(none)" }, MinWidth = 100 };
    private readonly NumericUpDown _copperIndex = new() { Minimum = 1, Maximum = 16, Increment = 1, FormatString = "0", MinWidth = 110 };
    private readonly TextBox _fileName = new() { FontFamily = new FontFamily("Consolas") };
    private readonly ListBox _layers = new() { MinHeight = 120 };
    private readonly ComboBox _addLayer = new() { MinWidth = 150 };
    private readonly TextBox _drill = new() { FontFamily = new FontFamily("Consolas") };
    private readonly CheckBox _zip = new() { Content = "Also make a zip of the files", IsChecked = true };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly EditorCanvas _preview = new() { MinHeight = 160 };
    private readonly Grid _details = new();

    public CamDialog(Board board, string boardPath)
    {
        _board = board;
        _boardPath = boardPath;
        Title = "CAM processor";
        Width = 980;
        Height = 700;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var cam = Path.ChangeExtension(boardPath, ".cam");
        _job = File.Exists(cam) ? Read(cam) ?? CamJob.Default(CopperGeometry.CopperLayers(board)) : CamJob.Default(CopperGeometry.CopperLayers(board));
        _jobPath = File.Exists(cam) && Read(cam) is not null ? cam : null;
        _folder.Text = Path.GetDirectoryName(Path.GetFullPath(boardPath)) ?? "";
        LoadJob();

        Button Small(string text, string tip, Action action)
        {
            var b = new Button { Content = text, MinWidth = 34, HorizontalContentAlignment = HorizontalAlignment.Center };
            ToolTip.SetTip(b, tip);
            b.Click += (_, _) => action();
            return b;
        }
        Button Wide(string text, Func<Task> action)
        {
            var b = new Button { Content = text };
            b.Click += async (_, _) => await action();
            return b;
        }

        // Left: the Gerber files, add / remove / order; under it the drill files' names.
        var listButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 4, 0, 0) };
        listButtons.Children.Add(Small("+", "Add a Gerber file", AddOutput));
        listButtons.Children.Add(Small("−", "Remove the selected file", RemoveOutput));
        listButtons.Children.Add(Small("↑", "Move it up", () => MoveOutput(-1)));
        listButtons.Children.Add(Small("↓", "Move it down", () => MoveOutput(1)));
        var left = new DockPanel { Width = 300, Margin = new Thickness(0, 0, 10, 0) };
        var drillPanel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        drillPanel.Children.Add(new TextBlock { Text = "Drill files (%FROM, %TO: the layers joined):" });
        drillPanel.Children.Add(_drill);
        var leftBottom = new StackPanel();
        leftBottom.Children.Add(listButtons);
        leftBottom.Children.Add(drillPanel);
        DockPanel.SetDock(leftBottom, Dock.Bottom);
        var leftTitle = new TextBlock { Text = "Gerber files", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(leftTitle, Dock.Top);
        left.Children.Add(leftTitle);
        left.Children.Add(leftBottom);
        left.Children.Add(_list);

        // Right: the selected file.
        _details.ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,*");
        _details.RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto");
        void Put(Control c, int row, int column, int span = 1)
        {
            Grid.SetRow(c, row);
            Grid.SetColumn(c, column);
            Grid.SetColumnSpan(c, span);
            c.Margin = new Thickness(0, 0, 8, 6);
            _details.Children.Add(c);
        }
        TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };
        Put(Label("Name:"), 0, 0);
        Put(_name, 0, 1);
        Put(Label("Function:"), 0, 2);
        Put(_function, 0, 3);
        Put(Label("Side:"), 1, 0);
        Put(_side, 1, 1);
        Put(Label("Copper layer number:"), 1, 2);
        Put(_copperIndex, 1, 3);
        Put(Label("File name:"), 2, 0);
        Put(_fileName, 2, 1, 3);
        var layerButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
        layerButtons.Children.Add(_addLayer);
        layerButtons.Children.Add(Small("Add", "Add this board layer to the file", AddLayer));
        layerButtons.Children.Add(Small("Remove", "Remove the selected layer from the file", RemoveLayer));
        var layersPanel = new DockPanel();
        var layersTitle = new TextBlock { Text = "Board layers drawn in this file:", Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(layersTitle, Dock.Top);
        DockPanel.SetDock(layerButtons, Dock.Bottom);
        layersPanel.Children.Add(layersTitle);
        layersPanel.Children.Add(layerButtons);
        layersPanel.Children.Add(_layers);
        Put(layersPanel, 3, 0, 2);
        var previewBorder = new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = _preview };
        Put(previewBorder, 3, 2, 2);

        _addLayer.ItemsSource = board.Layers.Where(l => l.Number is >= 1 and <= 52 or >= 100).Select(l => $"{l.Number} {l.Name}").ToList();
        _addLayer.SelectedIndex = 0;

        // Top: the job and the folder.
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto"), Margin = new Thickness(0, 0, 0, 10) };
        void Top(Control c, int row, int column)
        {
            Grid.SetRow(c, row);
            Grid.SetColumn(c, column);
            c.Margin = new Thickness(0, 0, 8, 6);
            top.Children.Add(c);
        }
        Top(Label("Job:"), 0, 0);
        Top(_jobName, 0, 1);
        Top(Wide("Open job...", OpenJobAsync), 0, 2);
        Top(Wide("Save job...", SaveJobAsync), 0, 3);
        Top(Label("Folder:"), 1, 0);
        Top(_folder, 1, 1);
        Top(Wide("Folder...", ChooseFolderAsync), 1, 2);

        var write = new Button { Content = "Write files", IsDefault = true, MinWidth = 110 };
        write.Click += async (_, _) => await WriteAsync();
        var close = new Button { Content = "Close", IsCancel = true, MinWidth = 90 };
        close.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(write);
        buttons.Children.Add(close);
        var bottom = new StackPanel();
        bottom.Children.Add(_zip);
        bottom.Children.Add(_status);
        bottom.Children.Add(buttons);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        DockPanel.SetDock(left, Dock.Left);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(left);
        root.Children.Add(_details);
        Content = root;

        _list.SelectionChanged += (_, _) => ShowSelected();
        _name.LostFocus += (_, _) => Change(o => o with { Name = _name.Text ?? o.Name });
        _fileName.LostFocus += (_, _) => Change(o => o with { FileName = (_fileName.Text ?? o.FileName).Replace('\\', '/') });
        _function.SelectionChanged += (_, _) => Change(o => o with { Function = _function.SelectedItem as string ?? o.Function });
        _side.SelectionChanged += (_, _) => Change(o => o with { Side = _side.SelectedIndex is >= 0 and < 4 ? Sides[_side.SelectedIndex] : o.Side });
        _copperIndex.ValueChanged += (_, _) => Change(o => o with { CopperIndex = (int)(_copperIndex.Value ?? o.CopperIndex) });
        _drill.LostFocus += (_, _) => _job = _job with { DrillPattern = (_drill.Text ?? _job.DrillPattern).Replace('\\', '/') };
        Opened += (_, _) =>
        {
            _list.SelectedIndex = 0;
            ShowSelected();
        };
    }

    private static CamJob? Read(string path)
    {
        try
        {
            return CamJob.Read(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    private void LoadJob()
    {
        _outputs.Clear();
        _outputs.AddRange(_job.Layers);
        _jobName.Text = _jobPath is null
            ? $"Standard job for {CopperGeometry.CopperLayers(_board).Count} copper layers"
            : $"{Path.GetFileName(_jobPath)}: {_job.Description}";
        _drill.Text = _job.DrillPattern;
        RefreshList(0);
    }

    private CamJob CurrentJob() => _job with { Layers = _outputs.ToList(), DrillPattern = (_drill.Text ?? _job.DrillPattern).Replace('\\', '/') };

    private void RefreshList(int select)
    {
        _filling = true;
        _list.ItemsSource = _outputs.Select(o => o.Name).ToList();
        _filling = false;
        _list.SelectedIndex = Math.Clamp(select, -1, _outputs.Count - 1);
    }

    private CamLayer? Selected => _list.SelectedIndex >= 0 && _list.SelectedIndex < _outputs.Count ? _outputs[_list.SelectedIndex] : null;

    // An edit of the selected file's fields.
    private void Change(Func<CamLayer, CamLayer> change)
    {
        if (_filling || Selected is not { } output)
            return;
        var index = _list.SelectedIndex;
        var changed = change(output);
        if (changed == output)
            return;
        _outputs[index] = changed;
        if (changed.Name != output.Name)
            RefreshList(index);
        ShowSelected();
    }

    private void ShowSelected()
    {
        if (_filling)
            return;
        var output = Selected;
        _details.IsEnabled = output is not null;
        if (output is null)
            return;
        _filling = true;
        _name.Text = output.Name;
        _function.SelectedItem = Functions.Contains(output.Function) ? output.Function : "Other";
        _side.SelectedIndex = Math.Max(0, Array.FindIndex(Sides, s => s.Equals(output.Side, StringComparison.OrdinalIgnoreCase)));
        _copperIndex.Value = Math.Max(1, output.CopperIndex);
        _copperIndex.IsEnabled = output.Function == "Copper";
        _fileName.Text = output.FileName;
        _layers.ItemsSource = output.Layers.Select(n => $"{n} {_board.Layers.FirstOrDefault(l => l.Number == n)?.Name}").ToList();
        _filling = false;
        Preview(output);
    }

    // The board as the file will show it: only its layers.
    private void Preview(CamLayer output)
    {
        var layers = _board.Layers.Select(l => new Layer { Number = l.Number, Name = l.Name, Color = l.Color, Fill = l.Fill, Visible = output.Layers.Contains(l.Number) }).ToList();
        _preview.ShowPreview(SheetView.OfGraphics(BoardView.Build(_board)), layers);
    }

    private void AddOutput()
    {
        var number = _outputs.Count + 1;
        var folder = _job.GerberPrefix.Length > 0 ? _job.GerberPrefix + "/" : "";
        _outputs.Add(new CamLayer($"New file {number}", $"{folder}new_{number}.gbr", [], "Other", "", 0));
        RefreshList(_outputs.Count - 1);
        _status.Text = "A new file: choose its layers on the right.";
    }

    private void RemoveOutput()
    {
        if (Selected is not { } output)
            return;
        var index = _list.SelectedIndex;
        _outputs.RemoveAt(index);
        RefreshList(Math.Min(index, _outputs.Count - 1));
        _status.Text = $"{output.Name} removed from the job.";
    }

    private void MoveOutput(int step)
    {
        var index = _list.SelectedIndex;
        var to = index + step;
        if (index < 0 || to < 0 || to >= _outputs.Count)
            return;
        (_outputs[index], _outputs[to]) = (_outputs[to], _outputs[index]);
        RefreshList(to);
    }

    private void AddLayer()
    {
        if (_addLayer.SelectedItem is not string item || !int.TryParse(item.Split(' ')[0], out var number))
            return;
        Change(o => o.Layers.Contains(number) ? o : o with { Layers = o.Layers.Append(number).OrderBy(n => n).ToList() });
    }

    private void RemoveLayer()
    {
        if (_layers.SelectedItem is not string item || !int.TryParse(item.Split(' ')[0], out var number))
            return;
        Change(o => o with { Layers = o.Layers.Where(n => n != number).ToList() });
    }

    private async Task OpenJobAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "CAM job",
            FileTypeFilter = [new FilePickerFileType("Eagle CAM job") { Patterns = ["*.cam"] }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path)
            return;
        if (Read(path) is not { } job)
        {
            _status.Text = $"{Path.GetFileName(path)} is not a CAM job FalconEDA can read (a .cam file in JSON).";
            return;
        }
        (_job, _jobPath) = (job, path);
        LoadJob();
    }

    private async Task SaveJobAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the CAM job",
            SuggestedFileName = Path.GetFileName(_jobPath ?? Path.ChangeExtension(_boardPath, ".cam")),
            DefaultExtension = "cam",
            FileTypeChoices = [new FilePickerFileType("Eagle CAM job") { Patterns = ["*.cam"] }],
        });
        if (file?.TryGetLocalPath() is not { } path)
            return;
        try
        {
            _job = CurrentJob();
            File.WriteAllText(path, _job.ToJson());
            _jobPath = path;
            _jobName.Text = $"{Path.GetFileName(path)}: {_job.Description}";
            _status.Text = $"Job saved: {path}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status.Text = "Could not save the job: " + ex.Message;
        }
    }

    private async Task ChooseFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder for the CAM files" });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path)
            _folder.Text = path;
    }

    private async Task WriteAsync()
    {
        var folder = _folder.Text?.Trim() ?? "";
        if (folder.Length == 0 || !Directory.Exists(folder))
        {
            _status.Text = "Choose a folder that exists.";
            return;
        }
        var job = CurrentJob();
        if (job.Layers.FirstOrDefault(l => l.Layers.Count == 0) is { } empty)
        {
            _status.Text = $"{empty.Name} has no layers: add some, or remove the file.";
            return;
        }
        var targets = job.Layers.Select(l => l.FileName).Concat(Cam.Drills(_board, job.DrillPattern).Select(d => d.Name)).ToList();
        var existing = targets.Where(t => File.Exists(Path.Combine(folder, t))).ToList();
        if (existing.Count > 0)
        {
            var replace = await new ConfirmDialog("CAM processor",
                $"{existing.Count} of these files exist already in {folder} (for example {existing[0]}). Replace them?", "Replace").ShowDialog<bool>(this);
            if (!replace)
                return;
        }
        try
        {
            _status.Text = "Writing...";
            var written = await Task.Run(() => Cam.Run(_board, job, folder, new SkiaTextOutliner()));
            var message = $"Wrote {written.Count} files to {folder}.";
            if (_zip.IsChecked == true)
            {
                var zip = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(_boardPath)}_gerber.zip");
                if (File.Exists(zip))
                    File.Delete(zip);
                using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
                foreach (var file in written)
                    archive.CreateEntryFromFile(Path.Combine(folder, file), file.Replace('\\', '/'));
                message += $" Zip: {Path.GetFileName(zip)}.";
            }
            _status.Text = message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status.Text = "Could not write: " + ex.Message;
        }
    }
}
