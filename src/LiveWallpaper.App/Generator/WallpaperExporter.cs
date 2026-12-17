using System.IO;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiveWallpaper.App.Services;
using LiveWallpaper.App.Wallpapers;

namespace LiveWallpaper.App.Generator;

/// <summary>A wallpaper being designed. Its folder is already a complete package, so it can be shown like any other.</summary>
internal sealed class Draft(string folder, WallpaperTemplate template, JsonObject properties, WallpaperPackage? source)
{
    public string Folder => folder;
    public WallpaperTemplate Template => template;
    public JsonObject Properties { get; set; } = properties;

    /// <summary>The saved wallpaper being edited, or null for a new one.</summary>
    public WallpaperPackage? Source => source;

    public bool HasUnsavedChanges { get; set; }
}

/// <summary>Turns a template and the chosen values into a wallpaper package.</summary>
internal sealed class WallpaperExporter
{
    /// <summary>Pictures the user picked go in here, inside the package.</summary>
    private const string ImageFolder = "user-images";
    private const string PreviewName = "preview.jpg";
    private const int PreviewWidth = 480;

    private static readonly string Drafts = Path.Combine(AppPaths.LocalData, "Drafts");
    private readonly WallpaperLibrary _library;

    public WallpaperExporter(WallpaperLibrary library)
    {
        _library = library;
        try
        {
            if (Directory.Exists(Drafts))
                Directory.Delete(Drafts, recursive: true); // left over from last time
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Old drafts could not be deleted: {ex.Message}");
        }
    }

    public static bool CanEdit(WallpaperPackage wallpaper) =>
        wallpaper is { Folder: not null, Type: WallpaperType.Web, Manifest.Template: not null }
        && File.Exists(Path.Combine(wallpaper.Folder, WallpaperTemplate.FileName));

    public Draft CreateNew(WallpaperTemplate template)
    {
        var folder = NewDraftFolder();
        CopyFolder(template.Folder, folder);
        var script = Path.Combine(folder, Path.GetFileName(TemplateService.SharedScript));
        if (!File.Exists(script) && File.Exists(TemplateService.SharedScript))
            File.Copy(TemplateService.SharedScript, script);
        var draft = new Draft(folder, template, template.GetDefaults(), source: null);
        WriteManifest(draft, folder, template.Name);
        return draft;
    }

    /// <summary>
    /// Opens a saved wallpaper again. Works on a copy of the wallpaper itself, not of the template, so it stays
    /// the way it was made even if the template has changed or is gone.
    /// </summary>
    public Draft CreateFrom(WallpaperPackage wallpaper)
    {
        var folder = NewDraftFolder();
        CopyFolder(wallpaper.Folder!, folder);
        var template = WallpaperTemplate.Load(folder);
        var properties = template.Clean(wallpaper.Manifest!.Properties);
        foreach (var image in template.Properties.Where(p => p.Type == PropertyType.Image))
        {
            if (ImagePath(folder, properties[image.Id]!.GetValue<string>()) is null)
                properties[image.Id] = "";
        }
        var draft = new Draft(folder, template, properties, wallpaper);
        WriteManifest(draft, folder, wallpaper.Name);
        return draft;
    }

    /// <summary>Puts the current values on disk, for when the page is loaded again.</summary>
    public void Update(Draft draft) => WriteManifest(draft, draft.Folder, draft.Source?.Name ?? draft.Template.Name);

    /// <summary>Copies a picture into the draft.</summary>
    /// <returns>The value for the image setting: a path the page can load.</returns>
    public string AddImage(Draft draft, string file)
    {
        // A new name each time, so the page can't show an older picture from its cache.
        var name = $"{Guid.NewGuid():N}{Path.GetExtension(file).ToLowerInvariant()}";
        Directory.CreateDirectory(Path.Combine(draft.Folder, ImageFolder));
        File.Copy(file, Path.Combine(draft.Folder, ImageFolder, name));
        return $"{ImageFolder}/{name}";
    }

    /// <summary>Adds the draft to the library as a new wallpaper.</summary>
    public async Task<WallpaperPackage> SaveNewAsync(Draft draft, string name, BitmapSource? picture)
    {
        var work = _library.CreateWorkFolder();
        try
        {
            CopyFolder(draft.Folder, work, skip: ImageFolder);
            Fill(draft, work, name, picture);
            return await _library.CommitAsync(work, name);
        }
        catch
        {
            WallpaperLibrary.DiscardWorkFolder(work);
            throw;
        }
    }

    /// <summary>Writes the draft over the saved wallpaper it was made from.</summary>
    public WallpaperPackage SaveChanges(Draft draft, BitmapSource? picture)
    {
        var folder = draft.Source!.Folder!;
        if (!Directory.Exists(folder))
            throw new InvalidOperationException("That wallpaper is no longer in the library. Save it as a new one instead.");
        Fill(draft, folder, draft.Source.Name, picture);

        var images = Path.Combine(folder, ImageFolder);
        var used = UsedImages(draft).Select(Path.GetFileName).ToHashSet();
        if (Directory.Exists(images))
        {
            foreach (var file in Directory.GetFiles(images).Where(f => !used.Contains(Path.GetFileName(f))))
                File.Delete(file); // a picture that was replaced
        }
        return WallpaperPackage.Load(folder);
    }

    /// <summary>Writes the parts that depend on the chosen values.</summary>
    private static void Fill(Draft draft, string folder, string name, BitmapSource? picture)
    {
        foreach (var image in UsedImages(draft))
        {
            Directory.CreateDirectory(Path.Combine(folder, ImageFolder));
            File.Copy(image, Path.Combine(folder, ImageFolder, Path.GetFileName(image)), overwrite: true);
        }
        if (picture is not null)
        {
            double scale = Math.Min(1, (double)PreviewWidth / picture.PixelWidth);
            var encoder = new JpegBitmapEncoder { QualityLevel = 88 };
            encoder.Frames.Add(BitmapFrame.Create(new TransformedBitmap(picture, new ScaleTransform(scale, scale))));
            using var file = File.Create(Path.Combine(folder, PreviewName));
            encoder.Save(file);
        }
        WriteManifest(draft, folder, name);
    }

    private static void WriteManifest(Draft draft, string folder, string name) =>
        WallpaperPackage.WriteManifest(folder, new WallpaperManifest
        {
            Name = name,
            Type = WallpaperType.Web,
            File = "index.html",
            Preview = PreviewName,
            Template = draft.Source?.Manifest?.Template ?? draft.Template.Id,
            Properties = (JsonObject)draft.Properties.DeepClone(),
        });

    private static IEnumerable<string> UsedImages(Draft draft) => draft.Template.Properties
        .Where(p => p.Type == PropertyType.Image)
        .Select(p => ImagePath(draft.Folder, draft.Properties[p.Id]!.GetValue<string>()))
        .OfType<string>();

    /// <summary>Full path of a picked picture, or null if the value isn't one. Never leads outside the folder.</summary>
    private static string? ImagePath(string folder, string value)
    {
        if (!value.StartsWith(ImageFolder + "/", StringComparison.Ordinal))
            return null;
        var path = Path.Combine(folder, ImageFolder, Path.GetFileName(value));
        return File.Exists(path) ? path : null;
    }

    private static string NewDraftFolder()
    {
        var folder = Path.Combine(Drafts, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static void CopyFolder(string from, string to, string? skip = null)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (var folder in Directory.GetDirectories(from).Where(f => Path.GetFileName(f) != skip))
            CopyFolder(folder, Path.Combine(to, Path.GetFileName(folder)));
    }
}
