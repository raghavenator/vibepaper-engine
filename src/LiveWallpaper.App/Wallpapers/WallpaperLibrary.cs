using System.IO;
using LiveWallpaper.App.Services;
using Microsoft.VisualBasic.FileIO;

namespace LiveWallpaper.App.Wallpapers;

/// <summary>The saved wallpapers: one package folder each, under %AppData%\VibepaperEngine\Wallpapers.</summary>
internal sealed class WallpaperLibrary
{
    private const long MaxWebFolderBytes = 1L << 30;
    private const int MaxWebFolderFiles = 5000;

    public string Folder { get; } = Path.Combine(AppPaths.RoamingData, "Wallpapers");

    /// <summary>All saved wallpapers, newest first. Damaged ones are left out and logged.</summary>
    public IReadOnlyList<WallpaperPackage> GetAll()
    {
        Directory.CreateDirectory(Folder);
        var result = new List<WallpaperPackage>();
        foreach (var folder in new DirectoryInfo(Folder).GetDirectories().OrderByDescending(d => d.CreationTimeUtc))
        {
            if (folder.Name.StartsWith('.')) // an import that is in progress, or was interrupted
                continue;
            try
            {
                result.Add(WallpaperPackage.Load(folder.FullName));
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                Log.Write($"Skipped \"{folder.Name}\" in the library: {ex.Message}");
            }
        }
        return result;
    }

    /// <summary>Copies a video, page or folder into the library and gives it a preview. UI thread only.</summary>
    /// <exception cref="InvalidOperationException">With a message fit to show the user.</exception>
    public async Task<WallpaperPackage> ImportAsync(string path)
    {
        var source = WallpaperPackage.Load(path);
        if (source.Type == WallpaperType.Video)
            (await VlcEngine.OpenVideoAsync(await VlcEngine.GetAsync(), source.FilePath)).Dispose(); // playable at all?

        var work = CreateWorkFolder();
        try
        {
            if (source.Type == WallpaperType.Video)
                await Task.Run(() => File.Copy(source.FilePath, Path.Combine(work, Path.GetFileName(source.FilePath))));
            else
                await Task.Run(() => CopyWebFolder(Path.GetDirectoryName(source.FilePath)!, work));

            var manifest = new WallpaperManifest
            {
                Name = source.Name,
                Type = source.Type,
                File = Path.GetFileName(source.FilePath),
                Preview = "preview.jpg",
                Template = source.Manifest?.Template,
                Properties = source.Manifest?.Properties,
            };
            WallpaperPackage.WriteManifest(work, manifest);
            try
            {
                await PreviewMaker.SaveAsync(WallpaperPackage.Load(work), Path.Combine(work, "preview.jpg"));
            }
            catch (Exception ex) // a wallpaper without a picture is still worth having
            {
                Log.Write($"No preview for {source.Name}: {ex.Message}");
            }

            return await CommitAsync(work, source.Name);
        }
        catch
        {
            DiscardWorkFolder(work);
            throw;
        }
    }

    /// <summary>
    /// A place to put a package together. The library ignores it until <see cref="CommitAsync"/>, so something that
    /// fails halfway never shows up half finished.
    /// </summary>
    public string CreateWorkFolder() =>
        Directory.CreateDirectory(Path.Combine(Folder, $".import-{Guid.NewGuid():N}")).FullName;

    /// <summary>Turns a finished work folder into a saved wallpaper.</summary>
    public async Task<WallpaperPackage> CommitAsync(string workFolder, string name)
    {
        var target = FreeFolderName(name);
        await MoveAsync(workFolder, target);
        Log.Write($"Added \"{name}\" to the library.");
        return WallpaperPackage.Load(target);
    }

    public static void DiscardWorkFolder(string workFolder)
    {
        try { Directory.Delete(workFolder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* hidden leftovers are harmless */ }
    }

    /// <summary>Moves a saved wallpaper to the Recycle Bin. Clear it from all monitors first.</summary>
    public void Remove(WallpaperPackage wallpaper)
    {
        if (wallpaper.Folder is null || !wallpaper.Folder.StartsWith(Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("That wallpaper isn't in the library.");
        FileSystem.DeleteDirectory(wallpaper.Folder, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        Log.Write($"Removed \"{wallpaper.Name}\" from the library.");
    }

    /// <summary>
    /// A page can need anything in its folder, so all of it is copied. The limits catch pages that sit in a
    /// general folder such as Downloads, which would drag everything else along.
    /// </summary>
    private static void CopyWebFolder(string from, string to)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
        var files = new List<FileInfo>();
        long bytes = 0;
        foreach (var file in new DirectoryInfo(from).EnumerateFiles("*", options))
        {
            files.Add(file);
            bytes += file.Length;
            if (files.Count > MaxWebFolderFiles || bytes > MaxWebFolderBytes)
                throw new InvalidOperationException(
                    "The folder this page is in is very large. Put the page and its files in a folder of their own, then add that.");
        }
        foreach (var file in files)
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file.FullName));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            file.CopyTo(target);
        }
    }

    private string FreeFolderName(string name)
    {
        var safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim(' ', '.');
        if (safe.Length == 0)
            safe = "Wallpaper";
        safe = safe[..Math.Min(safe.Length, 80)].TrimEnd();
        var path = Path.Combine(Folder, safe);
        for (int n = 2; Directory.Exists(path); n++)
            path = Path.Combine(Folder, $"{safe} ({n})");
        return path;
    }

    /// <summary>The browser or a virus scanner may hold on to a new file for a moment, so try a few times.</summary>
    private static async Task MoveAsync(string from, string to)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (IOException) when (attempt < 10)
            {
                await Task.Delay(200);
            }
        }
    }
}
