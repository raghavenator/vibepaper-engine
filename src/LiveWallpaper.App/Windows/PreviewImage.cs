using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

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
}
