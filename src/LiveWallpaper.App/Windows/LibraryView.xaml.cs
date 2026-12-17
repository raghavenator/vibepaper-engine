using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiveWallpaper.App.Desktop;
using LiveWallpaper.App.Services;
using LiveWallpaper.App.Wallpapers;
using Microsoft.Win32;

namespace LiveWallpaper.App.Windows;

internal sealed record LibraryItem(WallpaperPackage Wallpaper, ImageSource? Preview)
{
    public string Name => Wallpaper.Name;
    public string Kind => Wallpaper.Type == WallpaperType.Video ? "Video" : "Web page";
    public override string ToString() => $"{Name}, {Kind}"; // what screen readers announce
}

/// <summary>The "Library" tab: pick a monitor, pick a wallpaper, apply. All real work happens in the services.</summary>
internal partial class LibraryView : UserControl
{
    private WallpaperManager _manager = null!;
    private MonitorService _monitorService = null!;
    private WallpaperLibrary _library = null!;
    private bool _busy;

    public LibraryView() => InitializeComponent();

    public void Initialize(WallpaperManager manager, MonitorService monitorService, WallpaperLibrary library)
    {
        _manager = manager;
        _monitorService = monitorService;
        _library = library;

        _manager.Changed += ShowMonitors;
        _monitorService.Changed += ShowMonitors;
        Monitors.SelectionChanged += UpdateButtons;
        Wallpapers.SelectionChanged += (_, _) => UpdateButtons();
        Wallpapers.MouseDoubleClick += async (_, e) =>
        {
            // Only on a tile, not on the empty space or the scroll bar.
            if (e.ChangedButton == MouseButton.Left && e.OriginalSource is FrameworkElement { DataContext: LibraryItem })
                await ApplyAsync(all: false);
        };

        ApplyButton.Click += async (_, _) => await ApplyAsync(all: false);
        ApplyAllButton.Click += async (_, _) => await ApplyAsync(all: true);
        RemoveButton.Click += async (_, _) => await RemoveAsync();
        AddVideoButton.Click += async (_, _) => await AddFileAsync("Add a video", "Videos (*.mp4;*.webm)|*.mp4;*.webm");
        AddPageButton.Click += async (_, _) => await AddFileAsync("Add a web page", "Web pages (*.html;*.htm)|*.html;*.htm");
        AddFolderButton.Click += async (_, _) => await AddFolderAsync();

        IdentifyButton.Click += (_, _) =>
        {
            foreach (var tile in GetTiles())
                IdentifyWindow.ShowOn(tile.Monitor, tile.Number);
        };
        ClearButton.Click += async (_, _) => await RunAsync("Clearing...", () => _manager.ClearAsync(Monitors.Selected!.Monitor.Id));
        ClearAllButton.Click += async (_, _) => await RunAsync("Clearing...", _manager.ClearAllAsync);
        PauseButton.Click += (_, _) => _manager.SetPaused(!_manager.IsPaused);

        ShowMonitors();
        ShowWallpapers(select: null);
    }

    private LibraryItem? SelectedItem => (LibraryItem?)Wallpapers.SelectedItem;

    /// <summary>Monitors numbered from left to right, the same way everywhere in the app.</summary>
    private List<MonitorTile> GetTiles() => _monitorService.GetMonitors()
        .OrderBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top)
        .Select((monitor, index) =>
        {
            var current = _manager.GetCurrent(monitor.Id);
            return new MonitorTile(monitor, index + 1, current?.Name, LoadPreview(current));
        }).ToList();

    private void ShowMonitors()
    {
        Monitors.Show(GetTiles());
        UpdateButtons();
    }

    private void ShowWallpapers(WallpaperPackage? select)
    {
        var items = _library.GetAll().Select(w => new LibraryItem(w, LoadPreview(w))).ToList();
        Wallpapers.ItemsSource = items;
        Wallpapers.SelectedItem = items.FirstOrDefault(i => i.Wallpaper.Folder == select?.Folder);
        EmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        bool hasWallpaper = SelectedItem is not null && !_busy;
        int number = Monitors.Selected?.Number ?? 0;
        ApplyButton.Content = $"Apply to monitor {number}";
        ApplyButton.IsEnabled = hasWallpaper && number > 0;
        ApplyAllButton.IsEnabled = RemoveButton.IsEnabled = hasWallpaper;
        AddVideoButton.IsEnabled = AddPageButton.IsEnabled = AddFolderButton.IsEnabled = !_busy;

        ClearButton.Content = $"Clear monitor {number}";
        ClearButton.IsEnabled = !_busy && Monitors.Selected?.WallpaperName is not null;
        bool anyShowing = _manager.IsShowingAnything;
        ClearAllButton.IsEnabled = !_busy && anyShowing;
        PauseButton.IsEnabled = anyShowing;
        PauseButton.Content = _manager.IsPaused ? "Resume all" : "Pause all";
    }

    private Task ApplyAsync(bool all)
    {
        if (SelectedItem is not { } item || Monitors.Selected is not { } selected)
            return Task.CompletedTask;
        return RunAsync($"Applying {item.Name}...", async () =>
        {
            if (_manager.IsPaused)
                _manager.SetPaused(false); // a wallpaper picked by hand should be seen moving
            foreach (var monitor in all ? GetTiles().Select(t => t.Monitor).ToList() : [selected.Monitor])
                await _manager.ApplyAsync(monitor, item.Wallpaper);
        });
    }

    private Task AddFileAsync(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? AddAsync(dialog.FileName) : Task.CompletedTask;
    }

    private Task AddFolderAsync()
    {
        var dialog = new OpenFolderDialog { Title = "Add a folder with an index.html or a wallpaper.json in it" };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? AddAsync(dialog.FolderName) : Task.CompletedTask;
    }

    private Task AddAsync(string path) => RunAsync($"Adding {Path.GetFileName(path)}...", async () =>
        ShowWallpapers(select: await _library.ImportAsync(path)));

    private Task RemoveAsync()
    {
        if (SelectedItem is not { } item)
            return Task.CompletedTask;
        var answer = MessageBox.Show(Window.GetWindow(this)!,
            $"Remove \"{item.Name}\" from your library? It goes to the Recycle Bin, and is cleared from any monitor showing it.",
            "Remove wallpaper", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK)
            return Task.CompletedTask;
        return RunAsync($"Removing {item.Name}...", async () =>
        {
            await _manager.ClearAsync(item.Wallpaper);
            _library.Remove(item.Wallpaper);
            ShowWallpapers(select: null);
        });
    }

    /// <summary>Runs one action at a time, with a status text, and shows what went wrong if it fails.</summary>
    private async Task RunAsync(string status, Func<Task> action)
    {
        if (_busy)
            return;
        _busy = true;
        StatusText.Text = status;
        UpdateButtons();
        string? error = null;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Log.Write($"{status} failed: {ex}");
            error = ex is InvalidOperationException ? ex.Message : $"Something went wrong: {ex.Message}";
        }
        _busy = false;
        StatusText.Text = "";
        UpdateButtons();
        if (error is not null)
            ShowError(error);
    }

    private void ShowError(string message) =>
        MessageBox.Show(Window.GetWindow(this)!, message, "Vibepaper Engine", MessageBoxButton.OK, MessageBoxImage.Warning);

    private static ImageSource? LoadPreview(WallpaperPackage? wallpaper)
    {
        if (wallpaper?.PreviewPath is null)
            return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; // read it now, so the file isn't kept open
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.UriSource = new Uri(wallpaper.PreviewPath);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
