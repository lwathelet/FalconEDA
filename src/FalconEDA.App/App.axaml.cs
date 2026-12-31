using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using FalconEDA.App.ViewModels;
using FalconEDA.App.Views;

namespace FalconEDA.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // The splash shows while the editor is made (and the file given on the command line opened), and for a
            // moment at least so it can be seen; then the editor takes its place.
            var splash = new SplashWindow();
            desktop.MainWindow = splash;
            splash.Show();
            var shown = System.Diagnostics.Stopwatch.StartNew();
            Dispatcher.UIThread.Post(async () =>
            {
                // Let the splash draw before the work starts.
                await Task.Delay(50);
                var viewModel = new MainViewModel();

                // FalconEDA.App.exe file.sch opens that file.
                if (desktop.Args is [var path, ..])
                {
                    splash.Status = $"Opening {System.IO.Path.GetFileName(path)}...";
                    await Task.Delay(30);
                    viewModel.OpenFile(path);
                }

                splash.Status = "Ready";
                var main = new MainWindow { DataContext = viewModel };
                var left = 1500 - (int)shown.ElapsedMilliseconds;
                if (left > 0)
                    await Task.Delay(left);
                desktop.MainWindow = main;
                main.Show();
                splash.Close();
            }, DispatcherPriority.Background);
        }

        base.OnFrameworkInitializationCompleted();
    }
}