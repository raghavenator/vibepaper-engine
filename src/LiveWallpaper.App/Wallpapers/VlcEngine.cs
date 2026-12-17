using System.IO;
using LibVLCSharp.Shared;

namespace LiveWallpaper.App.Wallpapers;

/// <summary>The one VLC engine that serves all videos.</summary>
internal static class VlcEngine
{
    // The first start scans plugins and can take a moment, so it happens on a background thread.
    private static readonly Lazy<Task<LibVLC>> Shared = new(() => Task.Run(() =>
    {
        // Say where VLC is. It would look next to its own .dll, which the released version packs into the .exe.
        Core.Initialize(Path.Combine(AppContext.BaseDirectory, "libvlc", "win-x64"));
        return new LibVLC("--no-video-title-show", "--no-osd", "--no-spu", "--no-snapshot-preview");
    }));

    public static Task<LibVLC> GetAsync() => Shared.Value;

    /// <summary>
    /// Opens a file and checks that it contains video. VLC itself reports no error for a damaged file, it just
    /// shows nothing.
    /// </summary>
    /// <exception cref="InvalidOperationException">The file contains no video VLC can read.</exception>
    public static async Task<Media> OpenVideoAsync(LibVLC vlc, string path)
    {
        var media = new Media(vlc, path, FromType.FromPath);
        await media.Parse(MediaParseOptions.ParseLocal, timeout: 10_000);
        if (media.Tracks.Any(track => track.TrackType == TrackType.Video))
            return media;
        media.Dispose();
        throw new InvalidOperationException(
            $"{Path.GetFileName(path)} doesn't contain a video that can be played. It may be damaged.");
    }
}
