using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static LiveWallpaper.App.Native.NativeMethods;

namespace LiveWallpaper.App.Windows;

/// <summary>Loads preview pictures for the tiles.</summary>
internal static class PreviewImage
{
    /// <returns>The picture, or null if there is none or it can't be read.</returns>
    public static ImageSource? Load(string? path)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; // read it now, so the file isn't kept open
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The part of a picture that one monitor shows when the picture fills a larger area, cropped like a wallpaper.</summary>
    public static ImageSource? Part(ImageSource? picture, RECT area, RECT monitor)
    {
        if (picture is not BitmapSource bitmap)
            return null;
        double scale = Math.Min((double)bitmap.PixelWidth / area.Width, (double)bitmap.PixelHeight / area.Height);
        double left = (bitmap.PixelWidth - area.Width * scale) / 2 + (monitor.Left - area.Left) * scale;
        double top = (bitmap.PixelHeight - area.Height * scale) / 2 + (monitor.Top - area.Top) * scale;
        int x = Math.Clamp((int)left, 0, bitmap.PixelWidth - 1), y = Math.Clamp((int)top, 0, bitmap.PixelHeight - 1);
        var part = new CroppedBitmap(bitmap, new Int32Rect(x, y,
            Math.Clamp((int)(monitor.Width * scale), 1, bitmap.PixelWidth - x),
            Math.Clamp((int)(monitor.Height * scale), 1, bitmap.PixelHeight - y)));
        part.Freeze();
        return part;
    }
}
