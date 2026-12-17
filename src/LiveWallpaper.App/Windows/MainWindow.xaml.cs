using System.Windows;
using LiveWallpaper.App.Desktop;
using LiveWallpaper.App.Generator;
using LiveWallpaper.App.Wallpapers;

namespace LiveWallpaper.App.Windows;

/// <summary>The app's window. Each tab is its own view.</summary>
internal partial class MainWindow : Window
{
    public MainWindow(WallpaperManager manager, MonitorService monitors, WallpaperLibrary library)
    {
        InitializeComponent();
        Library.Initialize(manager, monitors, library);
        Create.Initialize(manager, monitors, new TemplateService(), new WallpaperExporter(library));

        Create.Saved += wallpaper => Library.ShowWallpapers(select: wallpaper);
        Library.EditRequested += async wallpaper =>
        {
            var opening = Create.EditAsync(wallpaper); // before switching, or the tab would open its first template
            Tabs.SelectedItem = CreateTab;
            await opening;
        };
    }
}
