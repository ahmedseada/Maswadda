using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.Emoji;

namespace Maswadda.App.AppWindows;

/// <summary>Draws the icon of an app window, and keeps it as a file for its shortcuts and the taskbar.</summary>
public sealed class AppIcons(string dataDirectory)
{
    private const int Side = 256;
    private static readonly int[] Sizes = [16, 24, 32, 48, 64, 256];

    private string Folder => Path.Combine(dataDirectory, "AppIcons");

    /// <summary>The icon file of a window, there after <see cref="WriteAsync"/>.</summary>
    public string FileOf(AppTarget target) => Path.Combine(Folder, $"{target.Kind}-{target.Id:N}.ico".ToLowerInvariant());

    internal string PictureOf(AppTarget target) => Path.Combine(Folder, $"{target.Kind}-{target.Id:N}.picture".ToLowerInvariant());

    /// <summary>The icon of a card's type (or of a pad) on its own colour.</summary>
    public static BitmapSource Draw(Geometry shape, Color colour)
    {
        ArgumentNullException.ThrowIfNull(shape);
        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            context.DrawRoundedRectangle(new SolidColorBrush(colour), null, new Rect(8, 8, 240, 240), 56, 56);
            Rect bounds = shape.Bounds;
            if (!bounds.IsEmpty && bounds is { Width: > 0, Height: > 0 })
            {
                double scale = 132 / Math.Max(bounds.Width, bounds.Height);
                context.PushTransform(new TranslateTransform(Side / 2.0 - (bounds.X + (bounds.Width / 2)) * scale, Side / 2.0 - (bounds.Y + (bounds.Height / 2)) * scale));
                context.PushTransform(new ScaleTransform(scale, scale));
                context.DrawGeometry(null, new Pen(Brushes.White, 15 / scale) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, shape);
            }
        }

        return Render(visual);
    }

    /// <summary>An emoji as the icon; its picture is drawn in the background. Null when this PC cannot draw it.</summary>
    public static async Task<BitmapSource?> DrawEmojiAsync(string emoji)
    {
        var asker = new TextBlock();
        for (int attempt = 0; attempt < 100; attempt++)
        {
            if (EmojiPictures.Get(emoji, Side, asker) is { } picture)
            {
                var visual = new DrawingVisual();
                using (DrawingContext context = visual.RenderOpen())
                {
                    double scale = Side / (double)Math.Max(picture.PixelWidth, picture.PixelHeight);
                    context.DrawImage(picture, new Rect((Side - (picture.PixelWidth * scale)) / 2, (Side - (picture.PixelHeight * scale)) / 2, picture.PixelWidth * scale, picture.PixelHeight * scale));
                }

                return Render(visual);
            }

            await Task.Delay(20);
        }

        return null;
    }

    /// <summary>Copies a picture the user chose into the data folder, small enough for an icon.</summary>
    /// <exception cref="InvalidDataException">It is no picture that can be read.</exception>
    public Task KeepPictureAsync(AppTarget target, string file) => Task.Run(() =>
    {
        try
        {
            BitmapSource picture = Square(Decode(file, Side));
            Directory.CreateDirectory(Folder);
            using FileStream stream = File.Create(PictureOf(target));
            Png(picture).CopyTo(stream);
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or UnauthorizedAccessException or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException)
        {
            throw new InvalidDataException("That file could not be read as a picture.", ex);
        }
    });

    public Task<BitmapSource?> ReadPictureAsync(AppTarget target) => Task.Run(() =>
    {
        try
        {
            return File.Exists(PictureOf(target)) ? Decode(PictureOf(target), Side) : null;
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    });

    /// <summary>Writes the icon file with the sizes Windows asks for.</summary>
    public async Task<string> WriteAsync(AppTarget target, BitmapSource icon)
    {
        ArgumentNullException.ThrowIfNull(icon);
        string path = FileOf(target);
        await Task.Run(() =>
        {
            Directory.CreateDirectory(Folder);
            byte[][] images = [.. Sizes.Select(size => Png(new TransformedBitmap(icon, new ScaleTransform(size / (double)icon.PixelWidth, size / (double)icon.PixelHeight))).ToArray())];
            using var file = new MemoryStream();
            using var writer = new BinaryWriter(file);
            writer.Write((short)0);
            writer.Write((short)1);
            writer.Write((short)Sizes.Length);
            int offset = 6 + (16 * Sizes.Length);
            for (int i = 0; i < Sizes.Length; i++)
            {
                byte side = Sizes[i] == 256 ? (byte)0 : (byte)Sizes[i];
                writer.Write(side);
                writer.Write(side);
                writer.Write((short)0);
                writer.Write((short)1);
                writer.Write((short)32);
                writer.Write(images[i].Length);
                writer.Write(offset);
                offset += images[i].Length;
            }

            foreach (byte[] image in images)
            {
                writer.Write(image);
            }

            string temp = path + "." + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..8];
            File.WriteAllBytes(temp, file.ToArray());
            File.Move(temp, path, overwrite: true);
        });
        return path;
    }

    private static BitmapSource Render(DrawingVisual visual)
    {
        var bitmap = new RenderTargetBitmap(Side, Side, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static BitmapSource Decode(string file, int width)
    {
        using FileStream stream = File.OpenRead(file);
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        picture.DecodePixelWidth = width;
        picture.StreamSource = stream;
        picture.EndInit();
        picture.Freeze();
        return picture;
    }

    /// <summary>The middle of a picture that is not square.</summary>
    private static BitmapSource Square(BitmapSource picture)
    {
        int side = Math.Min(picture.PixelWidth, picture.PixelHeight);
        var square = new CroppedBitmap(picture, new Int32Rect((picture.PixelWidth - side) / 2, (picture.PixelHeight - side) / 2, side, side));
        var scaled = new TransformedBitmap(square, new ScaleTransform(Side / (double)side, Side / (double)side));
        scaled.Freeze();
        return scaled;
    }

    private static MemoryStream Png(BitmapSource picture)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        var stream = new MemoryStream();
        encoder.Save(stream);
        stream.Position = 0;
        return stream;
    }
}
