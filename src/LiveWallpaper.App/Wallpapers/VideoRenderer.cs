using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using LibVLCSharp.Shared;
using LiveWallpaper.App.Services;

namespace LiveWallpaper.App.Wallpapers;

/// <summary>
/// Loops a video file without sound, cropped to fill the monitor.
///
/// VLC needs about 0.1 s to restart a file, which shows as a hitch on every loop. To hide it, two copies
/// ("decks") take turns: while one plays, the other waits on its first frame, and is brought to the front just
/// as the first one ends. Starting a waiting deck also takes a moment, but the same moment every time. Since
/// every start happens exactly one video length after the previous one, that delay cancels out.
/// </summary>
internal sealed class VideoRenderer : IWallpaperRenderer
{
    /// <summary>Time from un-pausing a deck until its picture moves. Only decides when to switch decks.</summary>
    private static readonly TimeSpan StartDelay = TimeSpan.FromMilliseconds(15);

    /// <summary>How long before the end the next deck is opened. Long videos keep only one copy open until then.</summary>
    private static readonly TimeSpan CueLead = TimeSpan.FromSeconds(5);

    /// <summary>Below this there is no time to rewind a deck between turns, so VLC's own repeat is used.</summary>
    private static readonly TimeSpan ShortestForTwoDecks = TimeSpan.FromSeconds(3);

    // One VLC engine serves every monitor. Its first start scans plugins and can take a moment, so it is
    // created on a background thread.
    private static readonly Lazy<Task<LibVLC>> SharedVlc = new(() => Task.Run(() =>
    {
        Core.Initialize();
        return new LibVLC("--no-video-title-show", "--no-osd", "--no-spu", "--no-snapshot-preview");
    }));

    private readonly TimeSpan _length;
    private readonly VideoDeck[] _decks;
    private readonly Grid _view = new();

    // _gate guards the three fields below it: the UI thread pauses while the loop thread switches decks.
    private readonly object _gate = new();
    private readonly Stopwatch _clock = new(); // stands still while paused, so the schedule does too
    private readonly HashSet<VideoDeck> _running = [];
    private bool _paused;

    private readonly CancellationTokenSource _stop = new();
    private Task _loop = Task.CompletedTask;

    public FrameworkElement View => _view;
    public event Action<string>? Failed;

    private VideoRenderer(LibVLC vlc, string path, TimeSpan length, int width, int height)
    {
        _length = length;
        bool two = length >= ShortestForTwoDecks;
        _decks = Enumerable.Range(0, two ? 2 : 1).Select(_ => new VideoDeck(vlc, path, width, height, cued: two)).ToArray();
        foreach (var deck in _decks)
        {
            _view.Children.Add(deck.Surface);
            deck.Failed += () => Failed?.Invoke("VLC could not play this file.");
        }
    }

    /// <param name="width">Monitor width in physical pixels.</param>
    /// <param name="height">Monitor height in physical pixels.</param>
    /// <exception cref="InvalidOperationException">The file contains no video VLC can read.</exception>
    public static async Task<VideoRenderer> CreateAsync(string path, int width, int height)
    {
        var vlc = await SharedVlc.Value;

        // Look inside the file first. VLC reports no error for a damaged file, it just shows nothing.
        using var media = new Media(vlc, path, FromType.FromPath);
        await media.Parse(MediaParseOptions.ParseLocal, timeout: 10_000);
        if (!media.Tracks.Any(track => track.TrackType == TrackType.Video))
            throw new InvalidOperationException(
                $"{Path.GetFileName(path)} doesn't contain a video that can be played. It may be damaged.");

        return new VideoRenderer(vlc, path, TimeSpan.FromMilliseconds(media.Duration), width, height);
    }

    public void Start()
    {
        foreach (var deck in _decks)
            deck.Attach();

        if (_decks.Length == 1)
        {
            _decks[0].Cue();
            _running.Add(_decks[0]);
        }
        else
        {
            _loop = Task.Factory.StartNew(TakeTurns, TaskCreationOptions.LongRunning);
        }
    }

    /// <summary>Runs on its own thread for as long as the wallpaper is shown.</summary>
    private void TakeTurns()
    {
        try
        {
            VideoDeck current = _decks[0], next = _decks[1];

            current.Cue();
            current.BringToFront();
            var opening = Stopwatch.StartNew();
            while (!current.PrepareFirstFrame())
            {
                if (opening.Elapsed > TimeSpan.FromSeconds(15))
                {
                    Failed?.Invoke("The video did not start within 15 seconds.");
                    return;
                }
                Sleep(TimeSpan.FromMilliseconds(10));
            }

            lock (_gate)
            {
                if (!_paused)
                    _clock.Start();
            }
            Run(current);

            for (var end = _length; ; end += _length)
            {
                WaitUntil(end - CueLead);
                next.Cue();
                bool ready = false;
                while (!ready && _clock.Elapsed < end - TimeSpan.FromMilliseconds(50))
                {
                    Sleep(TimeSpan.FromMilliseconds(10));
                    ready = next.PrepareFirstFrame();
                }

                WaitUntil(end);
                Run(next);
                WaitUntil(end + StartDelay);
                next.BringToFront();
                if (!ready)
                    Log.Write("Loop: the next copy was not ready in time.");

                // Rewind the finished deck once it is safely out of sight.
                WaitUntil(end + StartDelay + TimeSpan.FromMilliseconds(300));
                lock (_gate)
                    _running.Remove(current);
                current.Stop();
                (current, next) = (next, current);
            }
        }
        catch (OperationCanceledException) { /* the wallpaper was removed */ }
        catch (Exception ex)
        {
            Log.Write($"Video loop failed: {ex}");
            Failed?.Invoke("The video stopped unexpectedly.");
        }
    }

    private void Run(VideoDeck deck)
    {
        lock (_gate)
        {
            _running.Add(deck);
            if (!_paused)
                deck.SetRunning(true);
        }
    }

    /// <summary>Waits for a moment on the (pausable) clock, accurate to about a millisecond.</summary>
    private void WaitUntil(TimeSpan moment)
    {
        while (true)
        {
            _stop.Token.ThrowIfCancellationRequested();
            var left = moment - _clock.Elapsed;
            if (left <= TimeSpan.Zero)
                return;

            // Windows sleeps in steps of up to ~16 ms, so sleep most of the way and spin the last bit.
            if (!_clock.IsRunning)
                Sleep(TimeSpan.FromMilliseconds(50));
            else if (left > TimeSpan.FromMilliseconds(20))
                Sleep(TimeSpan.FromMilliseconds(Math.Min(250, left.TotalMilliseconds - 18)));
            else
                Thread.SpinWait(200);
        }
    }

    private void Sleep(TimeSpan time)
    {
        if (_stop.Token.WaitHandle.WaitOne(time))
            throw new OperationCanceledException();
    }

    public void Pause() => SetPaused(true);
    public void Resume() => SetPaused(false);

    private void SetPaused(bool paused)
    {
        lock (_gate)
        {
            if (_paused == paused)
                return;
            _paused = paused;
            if (paused)
                _clock.Stop();
            else if (_running.Count > 0)
                _clock.Start();
            foreach (var deck in _running)
                deck.SetRunning(!paused);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        await _loop;

        // In the background because VideoDeck.Stop can deadlock on the UI thread.
        await Task.Run(() =>
        {
            foreach (var deck in _decks)
            {
                Log.Write($"Video stats: {deck.Stats}.");
                deck.Stop();
                deck.Dispose();
            }
        });
        foreach (var deck in _decks)
            deck.Surface.Dispose();
        _stop.Dispose();
        Log.Write("Video stopped.");
    }
}
