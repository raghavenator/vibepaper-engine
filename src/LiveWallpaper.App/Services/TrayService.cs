using System.Windows;
using System.Windows.Controls;
using Hardcodet.Wpf.TaskbarNotification;
using LiveWallpaper.App.Wallpapers;

namespace LiveWallpaper.App.Services;

/// <summary>The icon next to the clock, with its menu.</summary>
internal sealed class TrayService : IDisposable
{
    private readonly TaskbarIcon _icon;

    public TrayService(WallpaperManager manager, Action open, Action exit)
    {
        var openItem = new MenuItem { Header = "Open app", FontWeight = FontWeights.SemiBold };
        openItem.Click += (_, _) => open();
        var pause = new MenuItem();
        pause.Click += (_, _) => manager.SetPaused(!manager.IsPaused);
        var stop = new MenuItem { Header = "Stop all" };
        stop.Click += async (_, _) => await manager.ClearAllAsync();
        var startup = new MenuItem { Header = "Start with Windows", IsCheckable = true };
        startup.Click += (_, _) =>
        {
            try
            {
                StartupService.Set(startup.IsChecked);
            }
            catch (InvalidOperationException ex)
            {
                ShowMessage("Start with Windows", ex.Message);
            }
        };
        var exitItem = new MenuItem { Header = "Exit" };
        exitItem.Click += (_, _) => exit();

        var menu = new ContextMenu { Items = { openItem, new Separator(), pause, stop, new Separator(), startup, exitItem } };
        menu.Opened += (_, _) => Update();
        Update();

        using var image = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico")).Stream;
        _icon = new TaskbarIcon
        {
            Icon = new System.Drawing.Icon(image, (int)SystemParameters.SmallIconWidth, (int)SystemParameters.SmallIconHeight),
            ToolTipText = "Vibepaper Engine",
            ContextMenu = menu,
        };
        _icon.TrayLeftMouseUp += (_, _) => open();

        void Update()
        {
            startup.IsChecked = StartupService.IsEnabled;
            pause.Header = manager.IsPaused ? "Resume all" : "Pause all";
            pause.IsEnabled = stop.IsEnabled = manager.IsShowingAnything;
        }
    }

    public void ShowMessage(string title, string text) => _icon.ShowBalloonTip(title, text, BalloonIcon.Info);

    public void Dispose() => _icon.Dispose();
}
