using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LibVLCSharp.Shared;

namespace LiveWallpaper.App.Wallpapers;

/// <summary>Makes the small pictures shown in the library.</summary>
internal static class PreviewMaker
{
    private const int Width = 480;

    /// <summary>Saves a preview as a .jpg. UI thread only.</summary>
    public static async Task SaveAsync(WallpaperPackage wallpaper, string jpgPath)
    {
        var picture = wallpaper.Type == WallpaperType.Video
            ? await FromVideoAsync(wallpaper.FilePath)
            : await FromPageAsync(wallpaper.FilePath);
        var encoder = new JpegBitmapEncoder { QualityLevel = 88 };
        encoder.Frames.Add(BitmapFrame.Create(picture));
        await using var file = File.Create(jpgPath);
        encoder.Save(file);
    }

    private static async Task<BitmapSource> FromVideoAsync(string path)
    {
        var vlc = await VlcEngine.GetAsync();
        using var media = await VlcEngine.OpenVideoAsync(vlc, path);
        var video = media.Tracks.First(track => track.TrackType == TrackType.Video).Data.Video;
        int height = video.Width == 0 ? Width * 9 / 16 : Math.Clamp((int)(Width * (double)video.Height / video.Width), 16, 2000);
        int stride = Width * 4;

        // A moment into the video, since many start with a black or title frame.
        media.AddOption(FormattableString.Invariant($":start-time={Math.Min(media.Duration / 4000.0, 10):0.0}"));
        media.AddOption(":no-audio");

        // Instead of a window, VLC is given a block of memory to draw each frame into.
        var buffer = Marshal.AllocHGlobal(stride * height);
        var pixels = new byte[stride * height];
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int frames = 0;
        var player = new LibVLCSharp.Shared.MediaPlayer(media) { EnableHardwareDecoding = false };
        try
        {
            player.SetVideoFormat("RV32", Width, (uint)height, (uint)stride);
            player.SetVideoCallbacks(
                (_, planes) => { Marshal.WriteIntPtr(planes, buffer); return IntPtr.Zero; },
                null,
                (_, _) =>
                {
                    if (++frames != 3) // the first ones can be incomplete right after jumping into the video
                        return;
                    Marshal.Copy(buffer, pixels, 0, pixels.Length);
                    done.TrySetResult();
                });
            player.EncounteredError += (_, _) => done.TrySetException(new InvalidOperationException("The video could not be played."));
            player.EndReached += (_, _) => done.TrySetException(new InvalidOperationException("The video is too short for a preview."));
            player.Play();
            await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            await Task.Run(() =>
            {
                player.Stop();
                player.Dispose();
            });
            Marshal.FreeHGlobal(buffer); // only now is VLC certain to be finished with it
        }
        return BitmapSource.Create(Width, height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
    }

    private static async Task<BitmapSource> FromPageAsync(string htmlFile)
    {
        // A page only draws in a window, so open one far outside the screens.
        var renderer = new WebRenderer(htmlFile);
        var window = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, Width = 1280, Height = 720,
            Content = renderer.View,
        };
        try
        {
            window.Show();
            renderer.Start();
            await renderer.Loaded.WaitAsync(TimeSpan.FromSeconds(15));
            await Task.Delay(2000); // let the animation get going
            var full = await renderer.CaptureAsync() ?? throw new InvalidOperationException("The page could not be captured.");
            double scale = (double)Width / full.PixelWidth;
            return new TransformedBitmap(full, new ScaleTransform(scale, scale));
        }
        finally
        {
            await renderer.DisposeAsync();
            window.Close();
        }
    }
}
