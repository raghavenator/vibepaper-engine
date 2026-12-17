using System.Windows;
using LiveWallpaper.App.Desktop;
using LiveWallpaper.App.Generator;
using LiveWallpaper.App.Services;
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

        // Read it again each time, since the tray menu and Task Manager can change it too.
        Activated += (_, _) => ShowStartup();
        StartupBox.Checked += (_, _) => SetStartup(true);
        StartupBox.Unchecked += (_, _) => SetStartup(false);

        Create.Saved += wallpaper => Library.ShowWallpapers(select: wallpaper);
        Library.EditRequested += async wallpaper =>
        {
            var opening = Create.EditAsync(wallpaper); // before switching, or the tab would open its first template
            Tabs.SelectedItem = CreateTab;
            await opening;
        };
    }

    private void ShowStartup() => StartupBox.IsChecked = StartupService.IsEnabled;

    private void SetStartup(bool enabled)
    {
        if (StartupService.IsEnabled == enabled)
            return; // only the box was updated
        try
        {
            StartupService.Set(enabled);
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(this, ex.Message, "Vibepaper Engine", MessageBoxButton.OK, MessageBoxImage.Warning);
            ShowStartup();
        }
    }
}
