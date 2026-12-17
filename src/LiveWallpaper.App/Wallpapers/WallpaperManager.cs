using System.IO;
using System.Windows;
using LiveWallpaper.App.Desktop;
using LiveWallpaper.App.Services;
using LiveWallpaper.App.Windows;

namespace LiveWallpaper.App.Wallpapers;

/// <summary>Owns at most one wallpaper window per monitor. Use from the UI thread only.</summary>
internal sealed class WallpaperManager(DesktopHost host)
{
    private sealed record Active(WallpaperWindow Window, IWallpaperRenderer Renderer);

    private readonly Dictionary<string, Active> _active = []; // key: MonitorDescriptor.Id

    /// <summary>A wallpaper failed after it was applied. Raised on the UI thread.</summary>
    public event Action<string>? WallpaperFailed;

    public bool IsPaused { get; private set; }

    /// <summary>Shows a wallpaper on one monitor, replacing whatever was there.</summary>
    /// <exception cref="InvalidOperationException">With a message fit to show the user.</exception>
    public async Task ApplyAsync(MonitorDescriptor monitor, string path)
    {
        var renderer = await CreateRendererAsync(monitor, path);
        var window = new WallpaperWindow(host, monitor) { Content = renderer.View };

        if (!host.EnsureReady() || !window.ShowOnDesktop())
        {
            await TearDownAsync(new Active(window, renderer));
            throw new InvalidOperationException("The window could not be placed behind the desktop icons.");
        }

        var current = new Active(window, renderer);
        renderer.Failed += reason => Application.Current.Dispatcher.BeginInvoke(
            async () => await OnFailedAsync(monitor, path, current, reason));

        _active.Remove(monitor.Id, out var previous);
        _active[monitor.Id] = current;
        renderer.Start();
        if (IsPaused)
            SetPaused(false);
        Log.Write($"Applied {Path.GetFileName(path)} to {monitor.DeviceName}.");

        // The new window opens in front of the old one, so the old one can go away unseen.
        if (previous is not null)
            await TearDownAsync(previous);
    }

    public async Task ClearAsync(string monitorId)
    {
        if (!_active.Remove(monitorId, out var wallpaper))
            return;
        await TearDownAsync(wallpaper);
        if (_active.Count == 0)
            host.RestoreWallpaper();
    }

    public Task ClearAllAsync() => Task.WhenAll(_active.Keys.ToList().Select(ClearAsync));

    public void SetPaused(bool paused)
    {
        IsPaused = paused;
        foreach (var wallpaper in _active.Values)
        {
            if (paused) wallpaper.Renderer.Pause();
            else wallpaper.Renderer.Resume();
        }
        Log.Write(paused ? "Paused." : "Resumed.");
    }

    private static async Task<IWallpaperRenderer> CreateRendererAsync(MonitorDescriptor monitor, string path)
    {
        if (!File.Exists(path))
            throw new InvalidOperationException($"File not found: {path}");

        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".mp4" or ".webm" => await VideoRenderer.CreateAsync(path, monitor.Bounds.Width, monitor.Bounds.Height),
            var other => throw new InvalidOperationException($"\"{other}\" files aren't supported. Use .mp4 or .webm."),
        };
    }

    private async Task OnFailedAsync(MonitorDescriptor monitor, string path, Active failed, string reason)
    {
        Log.Write($"{Path.GetFileName(path)} failed on {monitor.DeviceName}: {reason}");

        // Ignore it if this wallpaper was already replaced or cleared in the meantime.
        if (!_active.TryGetValue(monitor.Id, out var current) || current != failed)
            return;
        await ClearAsync(monitor.Id);
        WallpaperFailed?.Invoke($"{Path.GetFileName(path)}: {reason}");
    }

    private static async Task TearDownAsync(Active wallpaper)
    {
        wallpaper.Window.Hide(); // gone for the user right away, while the renderer shuts down
        await wallpaper.Renderer.DisposeAsync();
        wallpaper.Window.Close();
    }
}
