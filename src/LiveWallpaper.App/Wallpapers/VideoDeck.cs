using LibVLCSharp.Shared;

namespace LiveWallpaper.App.Wallpapers;

/// <summary>One copy of the video: a VLC player plus the surface it draws on. See VideoRenderer for why there are two.</summary>
internal sealed class VideoDeck : IDisposable
{
    private readonly Media _media;
    private readonly MediaPlayer _player;
    private IntPtr _hwnd;
    private bool _pausing;
    private bool _rewound;

    public VideoSurface Surface { get; } = new();
    public event Action? Failed;

    /// <param name="cued">True: <see cref="Cue"/> stops on the first frame. False: plays and repeats by itself.</param>
    public VideoDeck(LibVLC vlc, string path, int width, int height, bool cued)
    {
        _media = new Media(vlc, path, FromType.FromPath);
        _media.AddOption(":no-audio"); // not just muted: the sound is never decoded at all
        if (!cued)
            _media.AddOption(":input-repeat=65535");

        _player = new MediaPlayer(_media)
        {
            EnableHardwareDecoding = true,
            EnableMouseInput = false,
            EnableKeyInput = false,
            // "Uniform to fill": crop the video to the monitor's shape, then scale the result to fit exactly.
            CropGeometry = $"{width}:{height}",
        };
        _player.EncounteredError += (_, _) => Failed?.Invoke();
    }

    /// <summary>Remembers the native window. UI thread only, once the surface is on screen.</summary>
    public void Attach() => _player.Hwnd = _hwnd = Surface.Handle;

    /// <summary>Opens the video. A cued deck then waits: call <see cref="PrepareFirstFrame"/> until it is ready.</summary>
    public void Cue()
    {
        _pausing = _rewound = false;
        _player.Play();
    }

    /// <summary>Gets a cued deck to wait on its first frame. Returns true once it does.</summary>
    public bool PrepareFirstFrame()
    {
        // VLC's own ":start-paused" draws nothing, and single-stepping makes the later resume stall for over a
        // second. A real pause resumes cleanly, so let it play until a picture exists, pause, and go back to 0.
        if (!_pausing && _player.State == VLCState.Playing && _player.VoutCount > 0)
        {
            _player.SetPause(true);
            _pausing = true;
        }
        else if (_pausing && !_rewound && _player.State == VLCState.Paused)
        {
            _player.Time = 0;
            _rewound = true;
        }
        return _rewound;
    }

    public void SetRunning(bool running) => _player.SetPause(!running);

    public void BringToFront() => VideoSurface.BringToFront(_hwnd);

    /// <summary>Not from the UI thread: waits for VLC's video thread, which may be waiting for the UI thread.</summary>
    public void Stop() => _player.Stop();

    public string Stats
    {
        get
        {
            var s = _media.Statistics;
            return $"{s.DisplayedPictures} frames shown, {s.LostPictures} dropped, {s.DecodedAudio} audio blocks";
        }
    }

    /// <summary>Call after <see cref="Stop"/>, not from the UI thread. The surface is disposed separately.</summary>
    public void Dispose()
    {
        _player.Dispose();
        _media.Dispose();
    }
}
