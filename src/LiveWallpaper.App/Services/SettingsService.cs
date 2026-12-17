using System.IO;
using System.Text.Json;

namespace LiveWallpaper.App.Services;

/// <summary>The contents of settings.json.</summary>
internal sealed class AppSettings
{
    /// <summary>
    /// Monitor id (see MonitorDescriptor.Id) to the package folder or file it shows. While there is one for
    /// MonitorDescriptor.AllScreensId, that one spans all screens, and the others wait until it is gone.
    /// </summary>
    public Dictionary<string, string> Monitors { get; set; } = [];

    /// <summary>Whether the "still running in the tray" message has been shown.</summary>
    public bool TrayHintShown { get; set; }
}

/// <summary>Loads settings once and saves them after every change. Use from the UI thread only.</summary>
internal sealed class SettingsService
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    private static readonly string FilePath = Path.Combine(AppPaths.RoamingData, "settings.json");

    private readonly AppSettings _settings = Load();

    public bool TrayHintShown
    {
        get => _settings.TrayHintShown;
        set
        {
            _settings.TrayHintShown = value;
            Save();
        }
    }

    public string? GetWallpaper(string monitorId) => _settings.Monitors.GetValueOrDefault(monitorId);

    /// <summary>Remembers what a monitor shows. Null forgets it.</summary>
    public void SetWallpaper(string monitorId, string? path)
    {
        if (GetWallpaper(monitorId) == path)
            return;
        if (path is null)
            _settings.Monitors.Remove(monitorId);
        else
            _settings.Monitors[monitorId] = path;
        Save();
    }

    /// <summary>Forgets a wallpaper on every monitor, including ones that aren't connected now.</summary>
    public void ForgetWallpaper(string path)
    {
        foreach (var id in _settings.Monitors.Where(m => m.Value == path).Select(m => m.Key).ToList())
            SetWallpaper(id, null);
    }

    public void ForgetAllWallpapers()
    {
        _settings.Monitors.Clear();
        Save();
    }

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Write($"Settings could not be read, starting fresh: {ex.Message}");
            try { File.Copy(FilePath, FilePath + ".damaged", overwrite: true); }
            catch (Exception copyError) when (copyError is IOException or UnauthorizedAccessException) { /* nothing more to do */ }
        }
        return new AppSettings();
    }

    private void Save()
    {
        try
        {
            // Write a new file and swap it in, so a crash or power cut can't leave half a settings file.
            Directory.CreateDirectory(AppPaths.RoamingData);
            var temporary = FilePath + ".new";
            File.WriteAllText(temporary, JsonSerializer.Serialize(_settings, Json));
            File.Move(temporary, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Settings could not be saved: {ex.Message}");
        }
    }
}
