using System.Windows;
using LiveWallpaper.App.Desktop;
using LiveWallpaper.App.Services;
using LiveWallpaper.App.Wallpapers;
using LiveWallpaper.App.Windows;

namespace LiveWallpaper.App;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Only logs: the process still ends, and Windows removes our windows from the desktop with it.
        DispatcherUnhandledException += (_, args) => Log.Write($"CRASH: {args.Exception}");

        var monitors = new MonitorService();
        var manager = new WallpaperManager(new DesktopHost());
        var main = new MainWindow(manager, monitors);
        MainWindow = main;

        // Renderers shut down asynchronously, so hold the close until they are done, then exit for real.
        bool exiting = false;
        main.Closing += async (_, args) =>
        {
            args.Cancel = true;
            if (exiting)
                return;
            exiting = true;
            main.Hide();
            await manager.ClearAllAsync();
            Shutdown();
        };
        main.Show();

        // "--video <path>" plays on every monitor straight away, which is handy for scripted checks.
        if (e.Args is ["--video", var path])
            await main.ApplyAsync(path, monitors.GetMonitors());
    }
}
