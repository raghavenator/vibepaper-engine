using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LiveWallpaper.App.Desktop;
using LiveWallpaper.App.Generator;
using LiveWallpaper.App.Services;
using LiveWallpaper.App.Wallpapers;
using Microsoft.Win32;

namespace LiveWallpaper.App.Windows;

internal sealed record TemplateItem(WallpaperTemplate Template, ImageSource? Preview)
{
    public override string ToString() => Template.Name; // what screen readers announce
}

internal sealed record MonitorChoice(MonitorDescriptor Monitor, string Label);

/// <summary>The "Create" tab: pick a template, adjust it while watching the preview, and save it as a wallpaper.</summary>
internal partial class CreateView : UserControl
{
    private WallpaperManager _manager = null!;
    private MonitorService _monitors = null!;
    private WallpaperExporter _exporter = null!;

    private readonly Dictionary<string, Draft> _newDrafts = []; // per template, so switching back and forth loses nothing
    private readonly DispatcherTimer _writeSoon = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private Draft? _draft;
    private WebRenderer? _preview;
    private bool _busy;

    /// <summary>A wallpaper was added to the library or changed.</summary>
    public event Action<WallpaperPackage>? Saved;

    public CreateView() => InitializeComponent();

    public void Initialize(WallpaperManager manager, MonitorService monitors, TemplateService templates, WallpaperExporter exporter)
    {
        _manager = manager;
        _monitors = monitors;
        _exporter = exporter;

        Templates.ItemsSource = templates.GetAll()
            .Select(t => new TemplateItem(t, PreviewImage.Load(Path.Combine(t.Folder, "preview.jpg")))).ToList();
        Templates.SelectionChanged += (_, _) => OnTemplateSelected();
        MonitorList.SelectionChanged += (_, _) => ShapePreview();
        PreviewSpace.SizeChanged += (_, _) => ShapePreview();
        _monitors.Changed += ShowMonitors;
        _manager.Changed += UpdateButtons;
        _writeSoon.Tick += (_, _) => WriteDraft();

        RandomizeButton.Click += (_, _) => SetAll(_draft!.Template.Randomize(_draft.Properties));
        ResetButton.Click += (_, _) => SetAll(_draft!.Template.GetDefaults());
        DesktopButton.Click += async (_, _) => await ToggleDesktopPreviewAsync();
        SaveButton.Click += async (_, _) => await SaveNewAsync();
        SaveChangesButton.Click += async (_, _) => await SaveChangesAsync();

        // Nothing is started until the tab is opened for the first time.
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && _draft is null && Templates.Items.Count > 0)
                Templates.SelectedIndex = 0;
        };
        ShowMonitors();
        UpdateButtons();
    }

    private MonitorDescriptor? SelectedMonitor => (MonitorList.SelectedItem as MonitorChoice)?.Monitor;

    // ---- Choosing what to work on --------------------------------------------------------------

    private async void OnTemplateSelected()
    {
        if (Templates.SelectedItem is not TemplateItem item)
            return;
        if (!MayLeaveDraft())
        {
            Templates.SelectedItem = null;
            return;
        }
        await RunAsync("", async () =>
        {
            if (!_newDrafts.TryGetValue(item.Template.Id, out var draft))
                _newDrafts[item.Template.Id] = draft = _exporter.CreateNew(item.Template);
            await OpenAsync(draft);
        });
    }

    /// <summary>Opens a wallpaper made here earlier, to change it.</summary>
    public async Task EditAsync(WallpaperPackage wallpaper)
    {
        if (_busy || !MayLeaveDraft())
            return;
        await RunAsync("", async () =>
        {
            if (_manager.Spanning?.Folder == wallpaper.Folder)
                MonitorList.SelectedValue = MonitorDescriptor.AllScreensId; // in the shape it is used in
            await OpenAsync(_exporter.CreateFrom(wallpaper));
            Templates.SelectedItem = null;
        });
    }

    /// <summary>New drafts are kept while the app runs, but changes to a saved wallpaper would be lost.</summary>
    private bool MayLeaveDraft()
    {
        if (_draft is not { Source: { } source, HasUnsavedChanges: true })
            return true;
        bool leave = MessageBox.Show(Window.GetWindow(this)!, $"Your changes to \"{source.Name}\" aren't saved. Discard them?",
            "Unsaved changes", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
        if (leave)
            _draft.HasUnsavedChanges = false;
        return leave;
    }

    private async Task OpenAsync(Draft draft)
    {
        WriteDraft();
        await _manager.EndPreviewAsync();
        _draft = draft;
        TitleText.Text = draft.Source is null ? draft.Template.Name : $"Edit: {draft.Source.Name}";
        ShowSettings();
        SettingsScroll.ScrollToTop();
        await ShowPreviewAsync();
    }

    // ---- Settings ------------------------------------------------------------------------------

    private void ShowSettings() => Settings.Content =
        new PropertyEditorBuilder(OnChanged, PickImage).Build(_draft!.Template, _draft.Properties);

    private void OnChanged(string id, JsonNode value)
    {
        _draft!.Properties[id] = value;
        OnDraftChanged();
    }

    private void SetAll(JsonObject values)
    {
        _draft!.Properties = values;
        ShowSettings();
        OnDraftChanged();
    }

    private void OnDraftChanged()
    {
        _draft!.HasUnsavedChanges = true;
        StatusText.Text = "";
        _preview?.SendProperties(_draft.Properties);
        _manager.UpdatePreview(_draft.Properties);

        // Dragging a slider makes many changes a second. The file only has to be right in the end.
        _writeSoon.Stop();
        _writeSoon.Start();
        UpdateButtons();
    }

    private void WriteDraft()
    {
        if (!_writeSoon.IsEnabled)
            return;
        _writeSoon.Stop();
        try
        {
            _exporter.Update(_draft!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"The draft could not be written: {ex.Message}");
        }
    }

    private string? PickImage()
    {
        var dialog = new OpenFileDialog { Title = "Choose a picture", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.svg" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return null;
        try
        {
            return _exporter.AddImage(_draft!, dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowError($"The picture could not be copied: {ex.Message}");
            return null;
        }
    }

    // ---- Previews ------------------------------------------------------------------------------

    private async Task ShowPreviewAsync()
    {
        if (_preview is not null)
        {
            PreviewFrame.Child = null;
            await _preview.DisposeAsync();
        }
        _preview = new WebRenderer(Path.Combine(_draft!.Folder, "index.html"), acceptsProperties: true, viewWidth: SelectedMonitor?.Bounds.Width ?? 1920);
        _preview.Failed += reason => Dispatcher.BeginInvoke(() => StatusText.Text = reason);
        ShowOutlines();
        PreviewFrame.Child = _preview.View;
        _preview.Start();
    }

    private void ShowMonitors()
    {
        var selected = SelectedMonitor?.Id;
        var choices = _monitors.GetInOrder()
            .Select((m, i) => new MonitorChoice(m, $"Monitor {i + 1} ({m.Bounds.Width} x {m.Bounds.Height})")).ToList();
        if (choices.Count > 1)
        {
            var all = MonitorDescriptor.Across(choices.Select(c => c.Monitor).ToList());
            choices.Add(new MonitorChoice(all, $"All screens ({all.Bounds.Width} x {all.Bounds.Height})"));
        }
        MonitorList.ItemsSource = choices;
        MonitorList.SelectedValue = selected;
        if (MonitorList.SelectedItem is null)
            MonitorList.SelectedIndex = 0;
    }

    private void ShapePreview()
    {
        if (SelectedMonitor is not { } monitor || PreviewSpace.ActualWidth < 1 || PreviewSpace.ActualHeight < 1)
            return;
        double scale = Math.Min(PreviewSpace.ActualWidth / monitor.Bounds.Width, PreviewSpace.ActualHeight / monitor.Bounds.Height);
        PreviewFrame.Width = monitor.Bounds.Width * scale;
        PreviewFrame.Height = monitor.Bounds.Height * scale;
        _preview?.SendViewWidth(monitor.Bounds.Width);
        ShowOutlines();
        UpdateButtons();
    }

    /// <summary>Marks where the monitors are in a picture that spans them all, because parts of it fall in between.</summary>
    private void ShowOutlines() => _preview?.ShowOutlines(SelectedMonitor is { IsAllScreens: true } all
        ? _monitors.GetMonitors().Select(m => new Rect(
            m.Bounds.Left - all.Bounds.Left, m.Bounds.Top - all.Bounds.Top, m.Bounds.Width, m.Bounds.Height)).ToList()
        : [], SelectedMonitor?.Bounds.Width ?? 0, SelectedMonitor?.Bounds.Height ?? 0);

    private Task ToggleDesktopPreviewAsync() => RunAsync("", async () =>
    {
        if (_manager.PreviewMonitorId is not null)
        {
            await _manager.EndPreviewAsync();
            return;
        }
        if (SelectedMonitor is not { } monitor)
            return;
        WriteDraft();
        await _manager.StartPreviewAsync(monitor, WallpaperPackage.Load(_draft!.Folder));
    });

    // ---- Saving --------------------------------------------------------------------------------

    private async Task SaveNewAsync()
    {
        var suggestion = _draft!.Source?.Name ?? $"My {_draft.Template.Name.ToLowerInvariant()}";
        if (NameDialog.Ask(Window.GetWindow(this)!, suggestion) is not { } name)
            return;
        await RunAsync("Saving...", async () =>
        {
            var saved = await _exporter.SaveNewAsync(_draft, name, await _preview!.CaptureAsync());
            _draft.HasUnsavedChanges = false;
            StatusText.Text = $"Saved \"{name}\". You can find it in your Library.";
            Saved?.Invoke(saved);
        });
    }

    private Task SaveChangesAsync() => RunAsync("Saving...", async () =>
    {
        var saved = _exporter.SaveChanges(_draft!, await _preview!.CaptureAsync());
        _draft!.HasUnsavedChanges = false;
        await _manager.ReloadAsync(saved);
        StatusText.Text = $"Saved your changes to \"{saved.Name}\".";
        Saved?.Invoke(saved);
    });

    private void UpdateButtons()
    {
        bool ready = _draft is not null && !_busy;
        bool previewing = _manager.PreviewMonitorId is not null;
        // Not while busy: switching or editing in the middle of a save would mix up two wallpapers.
        Templates.IsEnabled = Settings.IsEnabled = !_busy;
        RandomizeButton.IsEnabled = ResetButton.IsEnabled = SaveButton.IsEnabled = ready;
        DesktopButton.IsEnabled = ready && (previewing || SelectedMonitor is not null);
        DesktopButton.Content = previewing ? "Stop desktop preview" : "Preview on desktop";
        SaveChangesButton.Visibility = _draft?.Source is null ? Visibility.Collapsed : Visibility.Visible;
        SaveChangesButton.IsEnabled = ready && _draft!.HasUnsavedChanges;
        SaveButton.Content = _draft?.Source is null ? "Save as wallpaper..." : "Save as new...";
    }

    /// <summary>Runs one action at a time and shows what went wrong if it fails.</summary>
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
            Log.Write($"Create tab: {ex}");
            error = ex is InvalidOperationException ? ex.Message : $"Something went wrong: {ex.Message}";
            StatusText.Text = "";
        }
        _busy = false;
        UpdateButtons();
        if (error is not null)
            ShowError(error);
    }

    private void ShowError(string message) =>
        MessageBox.Show(Window.GetWindow(this)!, message, "Vibepaper Engine", MessageBoxButton.OK, MessageBoxImage.Warning);
}
