using System.IO;
using LiveWallpaper.App.Services;

namespace LiveWallpaper.App.Generator;

/// <summary>Finds the templates. To add one, drop a folder in "Templates" next to the program.</summary>
internal sealed class TemplateService
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Templates");

    /// <summary>The script every template can use. See the comment at its top.</summary>
    public static string SharedScript { get; } = Path.Combine(Folder, "_shared", "vibepaper.js");

    /// <summary>All usable templates by name. Broken ones are left out and logged.</summary>
    public IReadOnlyList<WallpaperTemplate> GetAll()
    {
        var result = new List<WallpaperTemplate>();
        if (!Directory.Exists(Folder))
            return result;
        foreach (var folder in Directory.GetDirectories(Folder).Where(f => !Path.GetFileName(f).StartsWith('_')))
        {
            try
            {
                result.Add(WallpaperTemplate.Load(folder));
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                Log.Write($"Skipped the template \"{Path.GetFileName(folder)}\": {ex.Message}");
            }
        }
        return [.. result.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)];
    }
}
