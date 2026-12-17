using System.IO;
using System.Windows;
using LibVLCSharp.Shared;
using LiveWallpaper.App.Services;

namespace LiveWallpaper.App.Wallpapers;

/// <summary>
/// Loops a video file without sound, cropped to fill the monitor. VLC is given an endless stream instead of the
/// file itself, because restarting a file shows as a hitch. See <see cref="LoopingMatroskaInput"/>.
/// </summary>
internal sealed class VideoRenderer : IWallpaperRenderer
{
    // One VLC engine serves every monitor. Its first start scans plugins and can take a moment, so it is
    // created on a background thread.
    private static readonly Lazy<Task<LibVLC>> SharedVlc = new(() => Task.Run(() =>
    {
        Core.Initialize();
        return new LibVLC("--no-video-title-show", "--no-osd", "--no-spu", "--no-snapshot-preview");
    }));

    private readonly VideoSurface _surface = new();
    private readonly MediaInput? _input; // null when the plain file is played instead
    private readonly Media _media;
    private readonly MediaPlayer _player;

    public FrameworkElement View => _surface;
    public event Action<string>? Failed;

    private VideoRenderer(Media media, MediaInput? input, int width, int height)
    {
        _media = media;
        _input = input;
        _media.AddOption(":no-audio"); // not just muted: the sound is never decoded at all
        _player = new MediaPlayer(_media)
        {
            EnableHardwareDecoding = true,
            EnableMouseInput = false,
            EnableKeyInput = false,
            // "Uniform to fill": crop the video to the monitor's shape, then scale the result to fit exactly.
            CropGeometry = $"{width}:{height}",
        };
        _player.EncounteredError += (_, _) => Failed?.Invoke("VLC could not play this file.");
        _player.EndReached += (_, _) => Failed?.Invoke("The video stopped unexpectedly.");
    }

    /// <param name="width">Monitor width in physical pixels.</param>
    /// <param name="height">Monitor height in physical pixels.</param>
    /// <exception cref="InvalidOperationException">The file contains no video VLC can read.</exception>
    public static async Task<VideoRenderer> CreateAsync(string path, int width, int height)
    {
        var vlc = await SharedVlc.Value;

        // Look inside the file first. VLC reports no error for a damaged file, it just shows nothing.
        using (var probe = new Media(vlc, path, FromType.FromPath))
        {
            await probe.Parse(MediaParseOptions.ParseLocal, timeout: 10_000);
            if (!probe.Tracks.Any(track => track.TrackType == TrackType.Video))
                throw new InvalidOperationException(
                    $"{Path.GetFileName(path)} doesn't contain a video that can be played. It may be damaged.");
        }

        try
        {
            var matroska = await VideoCache.GetMatroskaAsync(vlc, path);
            var input = await Task.Run(() => new LoopingMatroskaInput(matroska));
            return new VideoRenderer(new Media(vlc, input), input, width, height);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // Still worth showing: VLC's own repeat works for everything, with a short pause at the loop point.
            Log.Write($"Endless playback isn't possible for {Path.GetFileName(path)} ({ex.Message}). Using plain repeat.");
            var media = new Media(vlc, path, FromType.FromPath);
            media.AddOption(":input-repeat=65535");
            return new VideoRenderer(media, null, width, height);
        }
    }

    public void Start()
    {
        _player.Hwnd = _surface.Handle;
        if (!_player.Play())
            Failed?.Invoke("VLC refused to start playback.");
    }

    public void Pause() => _player.SetPause(true);
    public void Resume() => _player.SetPause(false);

    public async ValueTask DisposeAsync()
    {
        // Stop() waits for VLC's video thread, and that thread may in turn be waiting for our UI thread to
        // handle a window message. Calling it here directly could deadlock, so do it in the background.
        await Task.Run(() =>
        {
            var stats = _media.Statistics;
            Log.Write($"Video stats: {stats.DisplayedPictures} frames shown, {stats.LostPictures} dropped, " +
                      $"{stats.DecodedAudio} audio blocks decoded.");
            _player.Stop();
            _player.Dispose();
            _media.Dispose();
            _input?.Dispose();
        });
        _surface.Dispose();
        Log.Write("Video stopped.");
    }
}
