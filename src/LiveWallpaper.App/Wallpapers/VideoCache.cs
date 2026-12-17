using System.IO;
using System.Security.Cryptography;
using System.Text;
using LibVLCSharp.Shared;
using LiveWallpaper.App.Services;

namespace LiveWallpaper.App.Wallpapers;

/// <summary>
/// Repackages videos as .mkv, the container <see cref="LoopingMatroskaInput"/> needs. The video data is copied as
/// it is, so this is quick and loses no quality. Results are kept for next time.
/// </summary>
internal static class VideoCache
{
    private static readonly string Folder = Path.Combine(AppPaths.LocalData, "VideoCache");
    private static readonly SemaphoreSlim OneAtATime = new(1);

    /// <returns>Path of the .mkv copy.</returns>
    /// <exception cref="InvalidDataException">VLC could not repackage this file.</exception>
    public static async Task<string> GetMatroskaAsync(LibVLC vlc, string path)
    {
        var source = new FileInfo(path);
        var key = $"{source.FullName.ToLowerInvariant()}|{source.Length}|{source.LastWriteTimeUtc.Ticks}";
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24];
        var target = Path.Combine(Folder, name + ".mkv");

        await OneAtATime.WaitAsync(); // two monitors may ask for the same file at once
        try
        {
            Directory.CreateDirectory(Folder);
            if (!File.Exists(target))
            {
                DeleteOld();
                var partial = Path.Combine(Folder, name + ".partial");
                await RepackageAsync(vlc, path, partial);
                File.Move(partial, target, overwrite: true);
                Log.Write($"Prepared {source.Name} for looping.");
            }
            File.SetLastWriteTimeUtc(target, DateTime.UtcNow); // marks it as recently used
            return target;
        }
        finally
        {
            OneAtATime.Release();
        }
    }

    private static async Task RepackageAsync(LibVLC vlc, string path, string output)
    {
        using var media = new Media(vlc, path, FromType.FromPath);
        var quoted = output.Replace('\\', '/').Replace("'", "\\'");
        media.AddOption($":sout=#std{{access=file,mux=mkv,dst='{quoted}'}}");
        media.AddOption(":no-sout-audio");
        media.AddOption(":no-sout-spu");

        using var player = new MediaPlayer(media);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.EndReached += (_, _) => done.TrySetResult(true);
        player.EncounteredError += (_, _) => done.TrySetResult(false);
        player.Play();
        bool ok = await done.Task;
        await Task.Run(player.Stop); // also finishes writing the file
        if (!ok || !File.Exists(output))
            throw new InvalidDataException("VLC could not repackage the video.");
    }

    /// <summary>Removes copies that haven't been used for a month, and leftovers of interrupted runs.</summary>
    private static void DeleteOld()
    {
        foreach (var file in new DirectoryInfo(Folder).GetFiles())
        {
            if (file.Extension != ".partial" && file.LastWriteTimeUtc > DateTime.UtcNow.AddDays(-30))
                continue;
            try { file.Delete(); }
            catch (IOException) { /* in use: try again another day */ }
        }
    }
}
