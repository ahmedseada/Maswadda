using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Maswadda.App.Services;

/// <summary>Turns PNG bytes produced by a tool (inverted image, font sample, spectrogram) into a frozen WPF image.</summary>
public static class PngImages
{
    /// <summary>The decoded, frozen image (usable from any thread), or null when the bytes are not a readable image.</summary>
    public static ImageSource? Decode(byte[]? png)
    {
        if (png is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(png);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or InvalidOperationException or ArgumentException or FileFormatException)
        {
            return null;
        }
    }
}
