using System.Windows;
using LiveWallpaper.App.Desktop;
using LiveWallpaper.App.Services;
using LiveWallpaper.App.Windows;

namespace LiveWallpaper.App.Wallpapers;

/// <summary>
/// Owns at most one wallpaper window per monitor, and remembers in the settings what each monitor shows.
/// Use from the UI thread only.
/// </summary>
internal sealed class WallpaperManager(DesktopHost host, MonitorService monitors, SettingsService settings)
{
    private sealed class Active(WallpaperPackage wallpaper, WallpaperWindow window, IWallpaperRenderer renderer)
    {
        public WallpaperPackage Wallpaper => wallpaper;
        public WallpaperWindow Window => window;
        public IWallpaperRenderer Renderer => renderer;
        public bool IsPaused { get; set; }
    }

    private readonly Dictionary<string, Active> _active = []; // key: MonitorDescriptor.Id
    private readonly SemaphoreSlim _syncing = new(1);
    private HashSet<string> _covered = []; // monitors with a fullscreen app in front
    private bool _windowsLost;

    /// <summary>A wallpaper failed after it was applied. Raised on the UI thread.</summary>
    public event Action<string>? WallpaperFailed;

    /// <summary>What is shown somewhere, or whether it is paused, has changed.</summary>
    public event Action? Changed;

    public bool IsPaused { get; private set; }
    public bool IsShowingAnything => _active.Count > 0;

    public WallpaperPackage? GetCurrent(string monitorId) =>
        _active.TryGetValue(monitorId, out var active) ? active.Wallpaper : null;

    /// <summary>Shows a wallpaper on one monitor, replacing whatever was there.</summary>
    /// <exception cref="InvalidOperationException">With a message fit to show the user.</exception>
    public async Task ApplyAsync(MonitorDescriptor monitor, WallpaperPackage wallpaper)
    {
        var renderer = await CreateRendererAsync(monitor, wallpaper);
        var window = new WallpaperWindow(host, monitor) { Content = renderer.View };

        if (!host.EnsureReady() || !window.ShowOnDesktop())
        {
            await TearDownAsync(new Active(wallpaper, window, renderer));
            throw new InvalidOperationException("The window could not be placed behind the desktop icons.");
        }

        var current = new Active(wallpaper, window, renderer);
        renderer.Failed += reason => Application.Current.Dispatcher.BeginInvoke(
            async () => await OnFailedAsync(monitor, current, reason));

        _active.Remove(monitor.Id, out var previous);
        _active[monitor.Id] = current;
        renderer.Start();
        UpdatePauses();
        settings.SetWallpaper(monitor.Id, PathOf(wallpaper));
        Log.Write($"Applied {wallpaper.Name} to {monitor.DeviceName}.");
        Changed?.Invoke();

        // The new window opens in front of the old one, so the old one can go away unseen.
        if (previous is not null)
            await TearDownAsync(previous);
    }

    /// <summary>Goes back to the normal wallpaper on one monitor, and forgets what it showed.</summary>
    public Task ClearAsync(string monitorId)
    {
        settings.SetWallpaper(monitorId, null);
        return CloseAsync(monitorId);
    }

    public Task ClearAllAsync()
    {
        settings.ForgetAllWallpapers();
        return CloseAllAsync();
    }

    /// <summary>Clears every monitor that shows this saved wallpaper.</summary>
    public Task ClearAsync(WallpaperPackage wallpaper)
    {
        var path = PathOf(wallpaper);
        settings.ForgetWallpaper(path);
        return Task.WhenAll(_active.Where(a => PathOf(a.Value.Wallpaper) == path).Select(a => a.Key).ToList().Select(CloseAsync));
    }

    /// <summary>Closes all wallpapers but remembers them for next time. For when the app exits.</summary>
    public Task CloseAllAsync() => Task.WhenAll(_active.Keys.ToList().Select(CloseAsync));

    private async Task CloseAsync(string monitorId)
    {
        if (!_active.Remove(monitorId, out var wallpaper))
            return;
        if (_active.Count == 0)
            IsPaused = false; // nothing left to resume, so the next wallpaper should simply play
        Changed?.Invoke();
        await TearDownAsync(wallpaper);
        if (_active.Count == 0)
            host.RestoreWallpaper();
    }

    private static string PathOf(WallpaperPackage wallpaper) => wallpaper.Folder ?? wallpaper.FilePath;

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
            foreach (var id in _active.Keys.Where(id => connected.All(m => m.Id != id)).ToList())
            {
                Log.Write($"{_active[id].Window.Monitor.DeviceName} is gone, closing its wallpaper.");
                await CloseAsync(id);
            }

            foreach (var monitor in connected)
            {
                if (!_active.TryGetValue(monitor.Id, out var active))
                {
                    if (settings.GetWallpaper(monitor.Id) is { } path)
                        await RestoreAsync(monitor, path);
                    continue;
                }

                // Every position is relative to the desktop's top-left corner, which moves when monitors do.
                // So reposition all of them, not only the ones that changed.
                var before = active.Window.Monitor;
                bool sameShape = before.Bounds.Width == monitor.Bounds.Width && before.Bounds.Height == monitor.Bounds.Height
                                 && before.Dpi == monitor.Dpi;
                if (!sameShape || !active.Window.MoveTo(monitor))
                    await RestoreAsync(monitor, PathOf(active.Wallpaper)); // start over: cropping depends on the shape
            }
        }
        finally
        {
            _syncing.Release();
        }
    }

    private async Task RestoreAsync(MonitorDescriptor monitor, string path)
    {
        try
        {
            await ApplyAsync(monitor, WallpaperPackage.Load(path));
        }
        catch (Exception ex)
        {
            Log.Write($"Could not restore the wallpaper of {monitor.DeviceName}: {ex.Message}");
        }
    }

    /// <summary>
    /// Brings wallpapers back after Explorer restarted. That destroys its desktop window, and ours inside it.
    /// Call regularly.
    /// </summary>
    public async Task CheckWindowsAsync()
    {
        foreach (var id in _active.Where(a => a.Value.Window.IsClosed).Select(a => a.Key).ToList())
        {
            Log.Write("A wallpaper window was closed from outside. Did Explorer restart?");
            _windowsLost = true;
            await CloseAsync(id);
        }
        if (_windowsLost && host.IsDesktopAvailable && host.EnsureReady())
        {
            _windowsLost = false;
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
        foreach (var (id, active) in _active)
        {
            bool covered = _covered.Contains(id), pause = IsPaused || covered;
            if (pause == active.IsPaused)
                continue;
            active.IsPaused = pause;
            if (pause) active.Renderer.Pause();
            else active.Renderer.Resume();
            Log.Write($"{active.Window.Monitor.DeviceName} {(pause ? covered ? "paused: fullscreen app" : "paused" : "playing")}.");
        }
    }

    // ---- Windows and renderers -----------------------------------------------------------------

    private static async Task<IWallpaperRenderer> CreateRendererAsync(MonitorDescriptor monitor, WallpaperPackage wallpaper) =>
        wallpaper.Type switch
        {
            WallpaperType.Video => await VideoRenderer.CreateAsync(wallpaper.FilePath, monitor.Bounds.Width, monitor.Bounds.Height),
            WallpaperType.Web => new WebRenderer(wallpaper.FilePath),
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
