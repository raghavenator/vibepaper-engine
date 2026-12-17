using System.Windows;
using System.Windows.Threading;
using LiveWallpaper.App.Desktop;
using LiveWallpaper.App.Services;
using LiveWallpaper.App.Wallpapers;
using LiveWallpaper.App.Windows;
using Microsoft.Win32;

namespace LiveWallpaper.App;

/// <summary>Creates the services, connects them, and handles starting and exiting.</summary>
public partial class App : Application
{
    private SingleInstance? _instance;
    private WallpaperManager _manager = null!;
    private MonitorService _monitors = null!;
    private MainWindow _main = null!;
    private TrayService _tray = null!;
    private bool _exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool exitRequest = e.Args.Contains("--exit"); // "--exit" closes a running copy, like Exit in the tray menu
        bool inBackground = e.Args.Contains(StartupService.BackgroundArgument);
        _instance = new SingleInstance();
        if (!_instance.IsFirst || exitRequest)
        {
            if (!_instance.IsFirst && (exitRequest || !inBackground))
                _instance.SignalFirst(exitRequest);
            Shutdown();
            return;
        }
        _instance.Listen(
            show: () => Dispatcher.BeginInvoke(ShowMainWindow),
            exit: () => Dispatcher.BeginInvoke(ExitAsync));

        // Only logs: the process still ends, and Windows removes our windows from the desktop with it.
        DispatcherUnhandledException += (_, args) => Log.Write($"CRASH: {args.Exception}");

        var settings = new SettingsService();
        _monitors = new MonitorService();
        _manager = new WallpaperManager(new DesktopHost(), _monitors, settings);
        _main = new MainWindow(_manager, _monitors, new WallpaperLibrary());
        _tray = new TrayService(_manager, ShowMainWindow, ExitAsync);
        MainWindow = _main;

        _main.Closing += (_, args) =>
        {
            if (_exiting)
                return;
            args.Cancel = true; // closing only hides it, the wallpapers keep running
            _main.Hide();
            if (!settings.TrayHintShown)
            {
                settings.TrayHintShown = true;
                _tray.ShowMessage("Vibepaper Engine is still running", "Your wallpapers keep playing. Right-click this icon to exit.");
            }
        };
        _manager.WallpaperFailed += message =>
        {
            if (_main.IsVisible)
                MessageBox.Show(_main, message, "Vibepaper Engine", MessageBoxButton.OK, MessageBoxImage.Warning);
            else
                _tray.ShowMessage("A wallpaper stopped", message);
        };
        StartupService.RepairPath();
        if (!inBackground)
            _main.Show();

        StartWatching();
        // "--apply <path>" shows a wallpaper on every monitor straight away, which is handy for scripted checks.
        if (e.Args is ["--apply", var path])
        {
            foreach (var monitor in _monitors.GetMonitors())
                await _manager.ApplyAsync(monitor, WallpaperPackage.Load(path));
        }
        else
        {
            await _manager.SyncMonitorsAsync();
        }
    }

    private void StartWatching()
    {
        // Explorer needs a moment to rearrange its own windows after a monitor change, so wait for things to
        // settle. Each further change starts the wait again.
        var settle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        settle.Tick += async (_, _) =>
        {
            settle.Stop();
            if (!_exiting)
                await _manager.SyncMonitorsAsync();
        };
        _monitors.Changed += () =>
        {
            settle.Stop();
            settle.Start();
        };
        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(() => _monitors.Refresh());

        var fullscreen = new FullscreenWatcher();
        var poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        poll.Tick += async (_, _) =>
        {
            if (_exiting)
                return;
            _manager.SetCoveredMonitors(fullscreen.Check(_monitors.Refresh()));
            await _manager.CheckWindowsAsync();
        };
        poll.Start();
    }

    private void ShowMainWindow()
    {
        if (_exiting)
            return;
        _main.Show();
        if (_main.WindowState == WindowState.Minimized)
            _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    private async void ExitAsync()
    {
        if (_exiting)
            return;
        _exiting = true;
        _main.Hide();
        _tray.Dispose(); // otherwise a dead icon stays next to the clock until the mouse touches it
        await _manager.CloseAllAsync();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }
}
