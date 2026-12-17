using System.Text.Json.Nodes;
using System.Windows;
using LiveWallpaper.App.Desktop;
using LiveWallpaper.App.Services;
using LiveWallpaper.App.Windows;

namespace LiveWallpaper.App.Wallpapers;

/// <summary>
/// Owns at most one wallpaper window per monitor, and remembers in the settings what each monitor shows.
/// A wallpaper that spans all screens is one window too, on the "monitor" from MonitorDescriptor.Across.
/// Use from the UI thread only.
/// </summary>
internal sealed class WallpaperManager(DesktopHost host, MonitorService monitors, SettingsService settings)
{
    private sealed class Active(WallpaperPackage wallpaper, WallpaperWindow window, IWallpaperRenderer renderer, bool isPreview)
    {
        /// <summary>A design from the Create tab, shown for a while and not remembered.</summary>
        public bool IsPreview => isPreview;
        public WallpaperPackage Wallpaper => wallpaper;
        public WallpaperWindow Window => window;
        public IWallpaperRenderer Renderer => renderer;
        public bool IsPaused { get; set; }
    }

    private readonly Dictionary<string, Active> _active = []; // key: MonitorDescriptor.Id
    private readonly SemaphoreSlim _syncing = new(1);
    private HashSet<string> _covered = []; // monitors with a fullscreen app in front
    private bool _desktopMissing;

    /// <summary>A wallpaper failed after it was applied. Raised on the UI thread.</summary>
    public event Action<string>? WallpaperFailed;

    /// <summary>What is shown somewhere, or whether it is paused, has changed.</summary>
    public event Action? Changed;

    public bool IsPaused { get; private set; }
    public bool IsShowingAnything => _active.Count > 0;

    /// <summary>The wallpaper that spans all screens, or null.</summary>
    public WallpaperPackage? Spanning => _active.GetValueOrDefault(AllScreens)?.Wallpaper;

    public WallpaperPackage? GetCurrent(string monitorId) => _active.GetValueOrDefault(monitorId)?.Wallpaper;

    private const string AllScreens = MonitorDescriptor.AllScreensId;
    private bool ShouldSpan => settings.GetWallpaper(AllScreens) is not null;

    /// <summary>
    /// Shows a wallpaper on each of these monitors, replacing whatever was there. If one was spanning all screens
    /// that ends, and the remaining monitors get back what they showed before it.
    /// </summary>
    /// <exception cref="InvalidOperationException">With a message fit to show the user.</exception>
    public async Task ApplyAsync(IEnumerable<MonitorDescriptor> targets, WallpaperPackage wallpaper)
    {
        bool applied = false;
        try
        {
            foreach (var monitor in targets.ToList())
            {
                await ShowAsync(monitor, wallpaper, isPreview: false);
                applied = true;
            }
        }
        finally
        {
            if (applied)
                await EndSpanAsync();
        }
    }

    /// <summary>Shows one wallpaper across all screens. What each of them showed stays in the settings for later.</summary>
    /// <exception cref="InvalidOperationException">With a message fit to show the user.</exception>
    public async Task SpanAsync(WallpaperPackage wallpaper)
    {
        await ShowAsync(MonitorDescriptor.Across(monitors.GetMonitors()), wallpaper, isPreview: false);
        foreach (var id in _active.Keys.Where(id => id != AllScreens).ToList())
            await CloseAsync(id);
    }

    private async Task EndSpanAsync()
    {
        if (!ShouldSpan && Spanning is null)
            return;
        settings.SetWallpaper(AllScreens, null);
        await SyncMonitorsAsync(); // brings back the others, in front of it
        await CloseAsync(AllScreens);
    }

    private async Task ShowAsync(MonitorDescriptor monitor, WallpaperPackage wallpaper, bool isPreview)
    {
        var renderer = await CreateRendererAsync(monitor, wallpaper, isPreview);
        var window = new WallpaperWindow(host, monitor) { Content = renderer.View };

        if (!host.EnsureReady() || !window.ShowOnDesktop())
        {
            await TearDownAsync(new Active(wallpaper, window, renderer, isPreview));
            throw new InvalidOperationException("The window could not be placed behind the desktop icons.");
        }

        var current = new Active(wallpaper, window, renderer, isPreview);
        renderer.Failed += reason => Application.Current.Dispatcher.BeginInvoke(
            async () => await OnFailedAsync(monitor, current, reason));

        _active.Remove(monitor.Id, out var previous);
        _active[monitor.Id] = current;
        renderer.Start();
        UpdatePauses();
        if (!isPreview)
        {
            settings.SetWallpaper(monitor.Id, PathOf(wallpaper));
            foreach (var preview in _active.Values.Where(a => a.IsPreview && !a.Window.IsClosed))
                preview.Window.MoveTo(preview.Window.Monitor); // stays in front of the window that was just opened
        }
        Log.Write($"{(isPreview ? "Previewing" : "Applied")} {wallpaper.Name} {(isPreview ? "on" : "to")} {monitor.DeviceName}.");
        Changed?.Invoke();

        // The new window opens in front of the old one, so the old one can go away unseen.
        if (previous is not null)
            await TearDownAsync(previous);
    }

    /// <summary>Goes back to the normal wallpaper on one monitor, and forgets what it showed.</summary>
    public Task ClearAsync(string monitorId)
    {
        settings.SetWallpaper(monitorId, null);
        return Spanning is null ? CloseAsync(monitorId) : EndSpanAsync();
    }

    public Task ClearAllAsync()
    {
        settings.ForgetAllWallpapers();
        return CloseAllAsync();
    }

    /// <summary>Clears every monitor that shows this saved wallpaper.</summary>
    public async Task ClearAsync(WallpaperPackage wallpaper)
    {
        var path = PathOf(wallpaper);
        bool wasSpanning = settings.GetWallpaper(AllScreens) == path;
        settings.ForgetWallpaper(path);
        await Task.WhenAll(_active.Where(a => PathOf(a.Value.Wallpaper) == path).Select(a => a.Key).ToList().Select(CloseAsync));
        if (wasSpanning)
            await SyncMonitorsAsync(); // back to what each monitor showed before
    }

    /// <summary>Closes all wallpapers but remembers them for next time. For when the app exits.</summary>
    public Task CloseAllAsync() => Task.WhenAll(_active.Keys.ToList().Select(CloseAsync));

    private async Task CloseAsync(string monitorId)
    {
        if (!_active.Remove(monitorId, out var wallpaper))
            return;
        if (_active.Count == 0)
            IsPaused = false; // nothing left to resume, so the next wallpaper should simply play
        UpdatePauses();
        Changed?.Invoke();
        await TearDownAsync(wallpaper);
        if (_active.Count == 0)
            host.RestoreWallpaper();
    }

    private static string PathOf(WallpaperPackage wallpaper) => wallpaper.Folder ?? wallpaper.FilePath;

    /// <summary>Loads a saved wallpaper again wherever it is shown, after it was changed.</summary>
    public async Task ReloadAsync(WallpaperPackage wallpaper)
    {
        foreach (var active in _active.Values.Where(a => !a.IsPreview && PathOf(a.Wallpaper) == PathOf(wallpaper)).ToList())
            await ShowAsync(active.Window.Monitor, wallpaper, isPreview: false);
    }

    // ---- Previews from the Create tab ----------------------------------------------------------

    /// <summary>The monitor that shows a preview now, or null.</summary>
    public string? PreviewMonitorId => _active.FirstOrDefault(a => a.Value.IsPreview).Key;

    /// <summary>Shows a design on a monitor without remembering it.</summary>
    public async Task StartPreviewAsync(MonitorDescriptor monitor, WallpaperPackage wallpaper)
    {
        await EndPreviewAsync();
        if (IsPaused)
            SetPaused(false); // it is meant to be looked at
        await ShowAsync(monitor, wallpaper, isPreview: true);
    }

    /// <summary>Passes changed settings on to the preview, if there is one.</summary>
    public void UpdatePreview(JsonObject properties)
    {
        foreach (var active in _active.Values.Where(a => a.IsPreview))
            (active.Renderer as WebRenderer)?.SendProperties(properties);
    }

    /// <summary>Brings back what the monitor showed before the preview.</summary>
    public async Task EndPreviewAsync()
    {
        if (PreviewMonitorId is not { } id)
            return;
        // A preview on one monitor, in front of a spanning wallpaper, only has to go away.
        if (settings.GetWallpaper(id) is { } path && (id == AllScreens || !ShouldSpan))
            await RestoreAsync(_active[id].Window.Monitor, path);
        if (PreviewMonitorId == id) // there was nothing before, or it could not be restored
            await CloseAsync(id);
    }

    // ---- Keeping up with the monitors ----------------------------------------------------------

    /// <summary>
    /// Makes the desktop match the settings and the monitors that are connected now: closes windows of monitors
    /// that are gone, moves the others where they belong, and brings back what a returning monitor showed before.
    /// Also used at startup, when nothing is shown yet.
    /// </summary>
    public async Task SyncMonitorsAsync()
    {
        await _syncing.WaitAsync(); // one at a time: unplugging a monitor causes several changes in a row
        try
        {
            var connected = monitors.GetMonitors();
            foreach (var id in _active.Keys.Where(id => id != AllScreens && connected.All(m => m.Id != id)).ToList())
            {
                Log.Write($"{_active[id].Window.Monitor.DeviceName} is gone, closing its wallpaper.");
                await CloseAsync(id);
            }

            if (connected.Count == 0)
                return;

            // While a wallpaper spans all screens it is the only one, apart from a preview on a single monitor.
            var wanted = ShouldSpan ? connected.Where(m => _active.ContainsKey(m.Id)).ToList() : connected.ToList();
            if (ShouldSpan)
                wanted.Insert(0, MonitorDescriptor.Across(connected)); // behind that preview, so before it
            else if (_active.GetValueOrDefault(AllScreens) is { IsPreview: true })
                wanted.Add(MonitorDescriptor.Across(connected));

            foreach (var monitor in wanted)
            {
                if (!_active.TryGetValue(monitor.Id, out var active))
                {
                    if (settings.GetWallpaper(monitor.Id) is not { } path)
                        continue;
                    if (!host.IsDesktopAvailable || !host.EnsureReady())
                    {
                        // Right after signing in, the app can be faster than the desktop. Try again in a moment.
                        Log.Write("The desktop isn't ready yet.");
                        _desktopMissing = true;
                        break;
                    }
                    await RestoreAsync(monitor, path);
                    continue;
                }

                // Every position is relative to the desktop's top-left corner, which moves when monitors do.
                // So reposition all of them, not only the ones that changed.
                var before = active.Window.Monitor;
                bool sameShape = before.Bounds.Width == monitor.Bounds.Width && before.Bounds.Height == monitor.Bounds.Height
                                 && before.Dpi == monitor.Dpi;
                if (!sameShape || !active.Window.MoveTo(monitor))
                    await RestoreAsync(monitor, PathOf(active.Wallpaper), active.IsPreview); // start over: cropping depends on the shape
            }
        }
        finally
        {
            _syncing.Release();
        }
    }

    private async Task RestoreAsync(MonitorDescriptor monitor, string path, bool isPreview = false)
    {
        try
        {
            await ShowAsync(monitor, WallpaperPackage.Load(path), isPreview);
        }
        catch (Exception ex)
        {
            Log.Write($"Could not restore the wallpaper of {monitor.DeviceName}: {ex.Message}");
        }
    }

    /// <summary>
    /// Brings wallpapers back after Explorer restarted. That destroys its desktop window, and ours inside it.
    /// Also finishes a start that came too early for the desktop. Call regularly.
    /// </summary>
    public async Task CheckWindowsAsync()
    {
        foreach (var id in _active.Where(a => a.Value.Window.IsClosed).Select(a => a.Key).ToList())
        {
            Log.Write("A wallpaper window was closed from outside. Did Explorer restart?");
            _desktopMissing = true;
            await CloseAsync(id);
        }
        if (_desktopMissing && host.IsDesktopAvailable && host.EnsureReady())
        {
            _desktopMissing = false;
            await SyncMonitorsAsync();
        }
    }

    // ---- Pausing -------------------------------------------------------------------------------

    /// <summary>Pauses or resumes everything, on the user's request.</summary>
    public void SetPaused(bool paused)
    {
        IsPaused = paused;
        UpdatePauses();
        Changed?.Invoke();
    }

    /// <summary>Tells which monitors have a fullscreen app in front. Their wallpapers rest until it is gone.</summary>
    public void SetCoveredMonitors(HashSet<string> monitorIds)
    {
        if (_covered.SetEquals(monitorIds))
            return;
        _covered = monitorIds;
        UpdatePauses();
    }

    private void UpdatePauses()
    {
        // One picture can't pause on half of the screens, so a spanning wallpaper rests when all are covered.
        bool allCovered = _covered.Count > 0 && monitors.GetMonitors().All(m => _covered.Contains(m.Id));
        bool behindPreview = _active.GetValueOrDefault(AllScreens) is { IsPreview: true };

        foreach (var (id, active) in _active)
        {
            bool covered = id == AllScreens ? allCovered : _covered.Contains(id) || behindPreview;
            bool pause = IsPaused || covered;
            if (pause == active.IsPaused)
                continue;
            active.IsPaused = pause;
            if (pause) active.Renderer.Pause();
            else active.Renderer.Resume();
            Log.Write($"{active.Window.Monitor.DeviceName} {(pause ? covered ? "paused: covered" : "paused" : "playing")}.");
        }
    }

    // ---- Windows and renderers -----------------------------------------------------------------

    private static async Task<IWallpaperRenderer> CreateRendererAsync(MonitorDescriptor monitor, WallpaperPackage wallpaper, bool isPreview) =>
        wallpaper.Type switch
        {
            WallpaperType.Video => await VideoRenderer.CreateAsync(wallpaper.FilePath, monitor.Bounds.Width, monitor.Bounds.Height),
            WallpaperType.Web => new WebRenderer(wallpaper.FilePath, acceptsProperties: isPreview),
            var other => throw new InvalidOperationException($"Unknown wallpaper type: {other}"),
        };

    private async Task OnFailedAsync(MonitorDescriptor monitor, Active failed, string reason)
    {
        Log.Write($"{failed.Wallpaper.Name} failed on {monitor.DeviceName}: {reason}");

        // Ignore it if this wallpaper was already replaced or cleared in the meantime.
        if (!_active.TryGetValue(monitor.Id, out var current) || current != failed)
            return;
        await CloseAsync(monitor.Id);
        WallpaperFailed?.Invoke($"{failed.Wallpaper.Name}: {reason}");
    }

    private static async Task TearDownAsync(Active wallpaper)
    {
        if (!wallpaper.Window.IsClosed)
            wallpaper.Window.Hide(); // gone for the user right away, while the renderer shuts down
        await wallpaper.Renderer.DisposeAsync();
        if (!wallpaper.Window.IsClosed)
            wallpaper.Window.Close();
    }
}
