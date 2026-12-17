using System.IO;

namespace LiveWallpaper.App.Services;

internal static class AppPaths
{
    public const string AppName = "VibepaperEngine";

    /// <summary>The user's own things: saved wallpapers, and later the settings.</summary>
    public static string RoamingData { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName);

    /// <summary>Logs and caches. Safe to delete.</summary>
    public static string LocalData { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);
}
