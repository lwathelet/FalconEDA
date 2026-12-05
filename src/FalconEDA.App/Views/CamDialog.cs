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
using FalconEDA.App.Services;
using FalconEDA.Core;

namespace FalconEDA.App.Views;

/// <summary>
/// The CAM processor: the board's CAM job (its .cam, else Eagle's usual one for its layers), the folder the files
/// go to, and the files it will write. Existing files are only replaced after asking; a zip of them can be made
/// for the board maker.
/// </summary>
public sealed class CamDialog : Window
{
    private readonly Board _board;
    private readonly string _boardPath;
    private CamJob _job;
    private readonly TextBox _folder = new() { MinWidth = 380 };
    private readonly TextBlock _jobName = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _files = new() { FontFamily = new FontFamily("Consolas"), FontSize = 12 };
    private readonly CheckBox _zip = new() { Content = "Also make a zip of the files", IsChecked = true };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

    public CamDialog(Board board, string boardPath)
    {
        _board = board;
        _boardPath = boardPath;
        Title = "CAM processor";
        Width = 640;
        Height = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var cam = Path.ChangeExtension(boardPath, ".cam");
        _job = File.Exists(cam) ? Read(cam) ?? CamJob.Default(CopperGeometry.CopperLayers(board)) : CamJob.Default(CopperGeometry.CopperLayers(board));
        _jobName.Text = File.Exists(cam) ? $"{Path.GetFileName(cam)}: {_job.Description}" : $"Eagle's usual job for {CopperGeometry.CopperLayers(board).Count} copper layers";
        _folder.Text = Path.GetDirectoryName(Path.GetFullPath(boardPath)) ?? "";
        ListFiles();

        var loadJob = new Button { Content = "Job..." };
        ToolTip.SetTip(loadJob, "Use another CAM job (.cam)");
        loadJob.Click += async (_, _) => await ChooseJobAsync();
        var browse = new Button { Content = "Folder..." };
        browse.Click += async (_, _) => await ChooseFolderAsync();
        var write = new Button { Content = "Write files", IsDefault = true, MinWidth = 110 };
        write.Click += async (_, _) => await WriteAsync();
        var close = new Button { Content = "Close", IsCancel = true, MinWidth = 90 };
        close.Click += (_, _) => Close();

        Grid Row(string label, Control value, Control? button)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("90,*,Auto"), Margin = new Thickness(0, 0, 0, 6) };
            grid.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(value, 1);
            grid.Children.Add(value);
            if (button is not null)
            {
                button.Margin = new Thickness(6, 0, 0, 0);
                Grid.SetColumn(button, 2);
                grid.Children.Add(button);
            }
            return grid;
        }
        var top = new StackPanel();
        top.Children.Add(Row("Job:", _jobName, loadJob));
        top.Children.Add(Row("Folder:", _folder, browse));
        top.Children.Add(new TextBlock { Text = "Files (polygons are poured first):", Margin = new Thickness(0, 4, 0, 4) });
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
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(_files);
        Content = root;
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

    private void ListFiles()
    {
        var drills = Cam.Drills(_board, _job.DrillPattern).Select(d => $"{d.Name}  (drill)");
        _files.ItemsSource = _job.Layers.Select(l => $"{l.FileName}  ({l.Name}: layers {string.Join(" ", l.Layers)})").Concat(drills).ToList();
    }

    private async Task ChooseJobAsync()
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
            _status.Text = $"{Path.GetFileName(path)} is not a CAM job FalconEDA can read (Eagle 9's JSON .cam).";
            return;
        }
        _job = job;
        _jobName.Text = $"{Path.GetFileName(path)}: {job.Description}";
        ListFiles();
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
        var targets = _job.Layers.Select(l => l.FileName).Concat(Cam.Drills(_board, _job.DrillPattern).Select(d => d.Name)).ToList();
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
            var written = await Task.Run(() => Cam.Run(_board, _job, folder, new SkiaTextOutliner()));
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
