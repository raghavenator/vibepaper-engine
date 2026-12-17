using System.Windows;

namespace LiveWallpaper.App.Wallpapers;

/// <summary>
/// Draws one wallpaper on one monitor. Video today, web next. Use from the UI thread only.
/// Order of calls: put <see cref="View"/> in a window, show the window, then <see cref="Start"/>.
/// </summary>
internal interface IWallpaperRenderer : IAsyncDisposable
{
    FrameworkElement View { get; }

    /// <summary>Raised when playback can't start or breaks. May arrive on any thread.</summary>
    event Action<string>? Failed;

    void Start();
    void Pause();
    void Resume();
}
