using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.Infrastructure.Configuration;

namespace Maswadda.App.CanvasLayer;

/// <summary>A background image the gallery offers (a recent one or a built-in wallpaper).</summary>
/// <param name="Key">Value stored in the background spec.</param>
/// <param name="Name">Label in the gallery.</param>
public sealed record BackgroundImageEntry(string Key, string Name);

/// <summary>
/// The vault's background-image library. Every image used as a pad background is copied here (so a pad never depends on
/// the original file), downscaled to at most <see cref="MaxDimension"/> pixels, and named by its content hash so the same
/// picture is stored once. Recent backgrounds are the most recently used files; a few self-made gradient wallpapers are
/// generated in code (nothing bundled, no licences).
/// </summary>
public sealed class BackgroundImageStore
{
    public const string LibraryKeyPrefix = "bg:";
    public const string BuiltInKeyPrefix = "builtin:";
    public const int MaxDimension = 2560;

    private static readonly ConcurrentDictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly (string Name, Color From, Color To, double Angle)[] BuiltIns =
    [
        ("Dawn", Color.FromRgb(0xFD, 0xE6, 0xD8), Color.FromRgb(0xC9, 0xD6, 0xFF), 35),
        ("Ocean", Color.FromRgb(0x0F, 0x2C, 0x4C), Color.FromRgb(0x2E, 0x8B, 0xA8), 120),
        ("Forest", Color.FromRgb(0x13, 0x2A, 0x1E), Color.FromRgb(0x5B, 0x8C, 0x5A), 70),
        ("Dusk", Color.FromRgb(0x2B, 0x1E, 0x3F), Color.FromRgb(0xC0, 0x6C, 0x84), 150),
        ("Paper", Color.FromRgb(0xF7, 0xF3, 0xE8), Color.FromRgb(0xE8, 0xDF, 0xC8), 90)
    ];

    public BackgroundImageStore(string libraryDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryDirectory);
        LibraryDirectory = libraryDirectory;
    }

    /// <summary>The library under the current data folder's vault.</summary>
    public static BackgroundImageStore Default =>
        new(Path.Combine(MaswaddaStorageOptions.Default.VaultDirectory, "_backgrounds"));

    public string LibraryDirectory { get; }

    public static IReadOnlyList<BackgroundImageEntry> BuiltInWallpapers { get; } =
        BuiltIns.Select(b => new BackgroundImageEntry(BuiltInKeyPrefix + b.Name, b.Name)).ToList();

    /// <summary>Copies an image file into the library (downscaled when large) and returns its key.</summary>
    public string ImportFile(string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        return ImportBytes(File.ReadAllBytes(sourcePath));
    }

    /// <summary>Stores encoded image bytes (PNG, JPEG, BMP, GIF, TIFF…) in the library and returns the key.</summary>
    /// <exception cref="NotSupportedException">The bytes are not a readable image.</exception>
    public string ImportBytes(byte[] imageBytes)
    {
        ArgumentNullException.ThrowIfNull(imageBytes);
        BitmapSource decoded = Decode(imageBytes);
        string hash = Convert.ToHexString(SHA256.HashData(imageBytes))[..20].ToLowerInvariant();
        bool hasAlpha = decoded.Format.Masks.Count == 4 || decoded.Format == PixelFormats.Bgra32 || decoded.Format == PixelFormats.Pbgra32;
        string fileName = hash + (hasAlpha ? ".png" : ".jpg");
        string target = Path.Combine(LibraryDirectory, fileName);
        Directory.CreateDirectory(LibraryDirectory);

        if (!File.Exists(target))
        {
            BitmapSource scaled = Downscale(decoded, MaxDimension);
            BitmapEncoder encoder = hasAlpha ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = 88 };
            encoder.Frames.Add(BitmapFrame.Create(scaled));
            string temp = target + ".tmp";
            using (FileStream stream = File.Create(temp))
            {
                encoder.Save(stream);
            }

            File.Move(temp, target, overwrite: true);
        }

        Touch(LibraryKeyPrefix + fileName);
        return LibraryKeyPrefix + fileName;
    }

    /// <summary>The file behind a library key, or null for built-in or unknown keys.</summary>
    public string? ResolvePath(string? key)
    {
        if (key is null || !key.StartsWith(LibraryKeyPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        string fileName = Path.GetFileName(key[LibraryKeyPrefix.Length..]);
        return fileName.Length == 0 ? null : Path.Combine(LibraryDirectory, fileName);
    }

    /// <summary>Marks a library image as just used (it moves to the front of the recent list).</summary>
    public void Touch(string key)
    {
        string? path = ResolvePath(key);
        if (path is not null && File.Exists(path))
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
    }

    /// <summary>Most recently used library images, newest first.</summary>
    public IReadOnlyList<BackgroundImageEntry> Recent(int max = 6)
    {
        if (!Directory.Exists(LibraryDirectory))
        {
            return [];
        }

        return new DirectoryInfo(LibraryDirectory)
            .EnumerateFiles()
            .Where(f => f.Extension is ".png" or ".jpg")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Take(max)
            .Select((f, i) => new BackgroundImageEntry(LibraryKeyPrefix + f.Name, $"Recent {i + 1}"))
            .ToList();
    }

    /// <summary>The image for a key when <see cref="Load"/> has read it before.</summary>
    public static ImageSource? Loaded(string? key) => key is not null && Cache.TryGetValue(key, out ImageSource? image) ? image : null;

    /// <summary>Loads (and caches) the image for a key: a frozen bitmap, or null when it is missing or unreadable.</summary>
    public ImageSource? Load(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        if (Cache.TryGetValue(key, out ImageSource? cached))
        {
            return cached;
        }

        ImageSource? loaded = key.StartsWith(BuiltInKeyPrefix, StringComparison.Ordinal)
            ? RenderBuiltIn(key[BuiltInKeyPrefix.Length..])
            : LoadFile(ResolvePath(key));
        if (loaded is not null)
        {
            Cache[key] = loaded;
        }

        return loaded;
    }

    /// <summary>The scale that brings the longer side down to <paramref name="maxDimension"/> (1 when already small enough).</summary>
    public static double DownscaleFactor(int width, int height, int maxDimension) =>
        width <= 0 || height <= 0 || Math.Max(width, height) <= maxDimension
            ? 1.0
            : maxDimension / (double)Math.Max(width, height);

    private static BitmapSource Decode(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            BitmapDecoder decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            BitmapSource frame = decoder.Frames[0];
            frame.Freeze();
            return frame;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException)
        {
            throw new NotSupportedException("That file is not an image Maswadda can read.", ex);
        }
    }

    private static BitmapSource Downscale(BitmapSource source, int maxDimension)
    {
        double factor = DownscaleFactor(source.PixelWidth, source.PixelHeight, maxDimension);
        if (factor >= 1.0)
        {
            return source;
        }

        var scaled = new TransformedBitmap(source, new ScaleTransform(factor, factor));
        scaled.Freeze();
        return scaled;
    }

    private static ImageSource? LoadFile(string? path)
    {
        if (path is null || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static ImageSource? RenderBuiltIn(string name)
    {
        (string Name, Color From, Color To, double Angle) spec = BuiltIns.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));
        if (spec.Name is null)
        {
            return null;
        }

        const int width = 1600;
        const int height = 1000;
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            var gradient = new LinearGradientBrush(spec.From, spec.To, spec.Angle);
            dc.DrawRectangle(gradient, null, new Rect(0, 0, width, height));

            // Soft glow so the wallpaper is not a flat ramp.
            var glow = new RadialGradientBrush(Color.FromArgb(70, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))
            {
                Center = new Point(0.25, 0.2),
                GradientOrigin = new Point(0.25, 0.2),
                RadiusX = 0.6,
                RadiusY = 0.7
            };
            dc.DrawRectangle(glow, null, new Rect(0, 0, width, height));
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
