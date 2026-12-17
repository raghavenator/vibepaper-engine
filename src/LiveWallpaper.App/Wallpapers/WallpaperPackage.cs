using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace LiveWallpaper.App.Wallpapers;

internal enum WallpaperType { Video, Web }

/// <summary>The contents of wallpaper.json.</summary>
internal sealed record WallpaperManifest
{
    public string Name { get; init; } = "";
    public WallpaperType Type { get; init; }

    /// <summary>What to open, relative to the package folder: "video.mp4" or "index.html".</summary>
    public string File { get; init; } = "";
    public string? Preview { get; init; }

    /// <summary>For generated wallpapers: the template it came from, and the values chosen for it.</summary>
    public string? Template { get; init; }
    public JsonObject? Properties { get; init; }
}

/// <summary>
/// One wallpaper, ready to show. Made from a package folder (with a wallpaper.json), or directly from a video,
/// an HTML file, or a folder with an index.html.
/// </summary>
/// <param name="FilePath">Full path of the video or page.</param>
/// <param name="PreviewPath">Full path of the preview image, if there is one.</param>
/// <param name="Folder">The package folder, or null when it was made from a raw file.</param>
internal sealed record WallpaperPackage(
    string Name, WallpaperType Type, string FilePath, string? PreviewPath, string? Folder, WallpaperManifest? Manifest)
{
    public const string ManifestName = "wallpaper.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <exception cref="InvalidOperationException">With a message fit to show the user.</exception>
    public static WallpaperPackage Load(string path)
    {
        path = Path.GetFullPath(path);
        if (Directory.Exists(path))
        {
            if (File.Exists(Path.Combine(path, ManifestName)))
                return LoadFolder(path);
            var page = Path.Combine(path, "index.html");
            if (!File.Exists(page))
                throw new InvalidOperationException("That folder has no index.html, so there is no page to show.");
            return new WallpaperPackage(Path.GetFileName(path), WallpaperType.Web, page, null, null, null);
        }

        if (!File.Exists(path))
            throw new InvalidOperationException($"File not found: {path}");
        var name = Path.GetFileNameWithoutExtension(path);
        if (name.Equals("index", StringComparison.OrdinalIgnoreCase)) // says nothing, the folder's name does
            name = Path.GetFileName(Path.GetDirectoryName(path)) is { Length: > 0 } folder ? folder : name;
        return new WallpaperPackage(name, TypeOf(path), path, null, null, null);
    }

    private static WallpaperPackage LoadFolder(string folder)
    {
        WallpaperManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<WallpaperManifest>(File.ReadAllText(Path.Combine(folder, ManifestName)), Json);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"{ManifestName} in \"{Path.GetFileName(folder)}\" is damaged: {ex.Message}");
        }

        var file = Inside(folder, manifest?.File);
        if (manifest is null || file is null || !File.Exists(file))
            throw new InvalidOperationException($"{ManifestName} in \"{Path.GetFileName(folder)}\" doesn't name an existing file.");

        var preview = Inside(folder, manifest.Preview);
        return new WallpaperPackage(
            string.IsNullOrWhiteSpace(manifest.Name) ? Path.GetFileName(folder) : manifest.Name,
            manifest.Type, file, File.Exists(preview) ? preview : null, folder, manifest);
    }

    public static void WriteManifest(string folder, WallpaperManifest manifest) =>
        File.WriteAllText(Path.Combine(folder, ManifestName), JsonSerializer.Serialize(manifest, Json));

    /// <summary>Packages may come from strangers, so a path like "..\..\secret.html" must not lead outside.</summary>
    private static string? Inside(string folder, string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative))
            return null;
        var full = Path.GetFullPath(Path.Combine(folder, relative));
        return full.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static WallpaperType TypeOf(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".mp4" or ".webm" => WallpaperType.Video,
        ".html" or ".htm" => WallpaperType.Web,
        var other => throw new InvalidOperationException($"\"{other}\" files aren't supported. Use .mp4, .webm or .html."),
    };
}
