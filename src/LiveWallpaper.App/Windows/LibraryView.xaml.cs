using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LiveWallpaper.App.Desktop;
using LiveWallpaper.App.Generator;
using LiveWallpaper.App.Services;
using LiveWallpaper.App.Wallpapers;
using Microsoft.Win32;

namespace LiveWallpaper.App.Windows;

internal sealed record LibraryItem(WallpaperPackage Wallpaper, ImageSource? Preview)
{
    public string Name => Wallpaper.Name;
    public bool CanEdit { get; } = WallpaperExporter.CanEdit(Wallpaper);
    public string Kind => Wallpaper.Type == WallpaperType.Video ? "Video" : CanEdit ? "Made in Create" : "Web page";
    public override string ToString() => $"{Name}, {Kind}"; // what screen readers announce
}

/// <summary>The "Library" tab: pick a monitor, pick a wallpaper, apply. All real work happens in the services.</summary>
internal partial class LibraryView : UserControl
{
    private WallpaperManager _manager = null!;
    private MonitorService _monitorService = null!;
    private WallpaperLibrary _library = null!;
    private bool _busy;

    /// <summary>The user wants to change a wallpaper made in the Create tab.</summary>
    public event Action<WallpaperPackage>? EditRequested;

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
                await ApplyToSelectedAsync();
        };

        ApplyButton.Click += async (_, _) => await ApplyToSelectedAsync();
        ApplyAllButton.Click += async (_, _) => await ApplyAsync(w => _manager.ApplyAsync(_monitorService.GetInOrder(), w));
        SpanButton.Click += async (_, _) => await ApplyAsync(_manager.SpanAsync);
        EditButton.Click += (_, _) => EditRequested?.Invoke(SelectedItem!.Wallpaper);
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

    private List<MonitorTile> GetTiles()
    {
        var inOrder = _monitorService.GetInOrder();
        var spanning = _manager.Spanning;
        var spanPicture = PreviewImage.Load(spanning?.PreviewPath);
        return inOrder.Select((monitor, index) =>
        {
            // Something on a single monitor while another spans them all is a preview in front of it, unless the
            // spanning one is the preview.
            bool shows = _manager.GetCurrent(monitor.Id) is not null && _manager.PreviewMonitorId != MonitorDescriptor.AllScreensId;
            var id = spanning is null || shows ? monitor.Id : MonitorDescriptor.AllScreensId;
            var current = _manager.GetCurrent(id);
            var name = _manager.PreviewMonitorId == id ? $"{current?.Name} (preview)" : current?.Name;
            var picture = id == monitor.Id
                ? PreviewImage.Load(current?.PreviewPath)
                : PreviewImage.Part(spanPicture, MonitorDescriptor.Across(inOrder).Bounds, monitor.Bounds);
            return new MonitorTile(monitor, index + 1, name, picture);
        }).ToList();
    }

    private void ShowMonitors()
    {
        Monitors.Show(GetTiles());
        UpdateButtons();
    }

    public void ShowWallpapers(WallpaperPackage? select)
    {
        var items = _library.GetAll().Select(w => new LibraryItem(w, PreviewImage.Load(w.PreviewPath))).ToList();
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
        SpanButton.Visibility = _monitorService.GetMonitors().Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        ApplyAllButton.IsEnabled = SpanButton.IsEnabled = RemoveButton.IsEnabled = hasWallpaper;
        EditButton.IsEnabled = hasWallpaper && SelectedItem!.CanEdit;
        AddVideoButton.IsEnabled = AddPageButton.IsEnabled = AddFolderButton.IsEnabled = !_busy;

        ClearButton.Content = $"Clear monitor {number}";
        ClearButton.IsEnabled = !_busy && Monitors.Selected?.WallpaperName is not null;
        bool anyShowing = _manager.IsShowingAnything;
        ClearAllButton.IsEnabled = !_busy && anyShowing;
        PauseButton.IsEnabled = anyShowing;
        PauseButton.Content = _manager.IsPaused ? "Resume all" : "Pause all";
    }

    private Task ApplyToSelectedAsync() =>
        Monitors.Selected is { } selected ? ApplyAsync(w => _manager.ApplyAsync([selected.Monitor], w)) : Task.CompletedTask;

    private Task ApplyAsync(Func<WallpaperPackage, Task> apply)
    {
        if (SelectedItem is not { } item)
            return Task.CompletedTask;
        return RunAsync($"Applying {item.Name}...", async () =>
        {
            if (_manager.IsPaused)
                _manager.SetPaused(false); // a wallpaper picked by hand should be seen moving
            await apply(item.Wallpaper);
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
}
