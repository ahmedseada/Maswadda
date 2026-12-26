using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Maswadda.Tests.Elements;

/// <summary>Saves what a test drew, when MASWADDA_TEST_PICTURES names a folder.</summary>
internal static class CardPictures
{
    public static void Save(FrameworkElement drawn, string name, double scale = 1)
    {
        if (Environment.GetEnvironmentVariable("MASWADDA_TEST_PICTURES") is not { Length: > 0 } folder)
        {
            return;
        }

        var picture = new RenderTargetBitmap((int)(drawn.ActualWidth * scale), (int)(drawn.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        picture.Render(drawn);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } };
        using FileStream file = File.Create(Path.Combine(folder, name + ".png"));
        png.Save(file);
    }
}
