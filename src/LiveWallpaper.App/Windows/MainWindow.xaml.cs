using System.Windows;
using LiveWallpaper.App.Desktop;
using LiveWallpaper.App.Wallpapers;

namespace LiveWallpaper.App.Windows;

/// <summary>The app's window. Each tab is its own view.</summary>
internal partial class MainWindow : Window
{
    public MainWindow(WallpaperManager manager, MonitorService monitors, WallpaperLibrary library)
    {
        InitializeComponent();
        Library.Initialize(manager, monitors, library);
    }
}
