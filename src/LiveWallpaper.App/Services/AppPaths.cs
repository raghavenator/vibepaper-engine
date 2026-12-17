using System.IO;

namespace LiveWallpaper.App.Services;

internal static class AppPaths
{
    public const string AppName = "VibepaperEngine";

    /// <summary>Logs, and later the WebView2 cache. Safe to delete.</summary>
    public static string LocalData { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);
}
