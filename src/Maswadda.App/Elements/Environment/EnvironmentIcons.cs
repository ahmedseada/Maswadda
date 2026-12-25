using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.Services;
using Maswadda.Application.Launcher;

namespace Maswadda.App.Elements;

/// <summary>What the disk says about a service.</summary>
/// <param name="Icon">Null when it has none of its own: the row draws the general one of its kind.</param>
/// <param name="HasWindows">A program for the desktop: ending it can lose unsaved work.</param>
/// <param name="IsWatched">False for what Windows only opens, such as a document or a web address.</param>
public sealed record EnvironmentServiceLook(ImageSource? Icon, bool HasWindows = false, bool IsWatched = true);

/// <summary>Finds the icon of a program or project: never on the UI thread, once per path, and never from the network.</summary>
public static class EnvironmentIcons
{
    private const int MaxFile = 1024 * 1024;
    private const int MaxPixels = 2_048;
    private const int Size = 32;

    private static readonly string[] ProjectIcons =
    [
        "favicon.ico", @"src\favicon.ico", @"public\favicon.ico", @"wwwroot\favicon.ico", "app.ico", "icon.ico", @"Assets\app.ico", @"Assets\icon.ico",
        @"Resources\app.ico", @"public\favicon.png", @"wwwroot\favicon.png", @"src\assets\favicon.png", @"public\logo192.png"
    ];

    private static readonly ConcurrentDictionary<string, Task<EnvironmentServiceLook>> Known = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim Reading = new(2);

    public static Task<EnvironmentServiceLook> LookAsync(string path, IShortcutReader? shortcuts) =>
        Known.GetOrAdd(path, p => Task.Run(async () =>
        {
            await Reading.WaitAsync().ConfigureAwait(false);
            try
            {
                return Look(p, shortcuts);
            }
            catch (Exception)
            {
                // An icon is only decoration: a damaged or locked file gives the general one.
                return new EnvironmentServiceLook(null);
            }
            finally
            {
                Reading.Release();
            }
        }));

    private static EnvironmentServiceLook Look(string path, IShortcutReader? shortcuts)
    {
        if (LauncherCommand.IsWebAddress(path))
        {
            return new EnvironmentServiceLook(null, IsWatched: false);
        }

        if (Directory.Exists(path))
        {
            return new EnvironmentServiceLook(ProjectIcons.Select(i => Path.Combine(path, i)).Where(File.Exists).Select(Read).FirstOrDefault(i => i is not null));
        }

        string target = shortcuts?.Read(path)?.Path is { } to && File.Exists(to) ? to : path;
        string ending = Path.GetExtension(target).ToUpperInvariant();
        return ending switch
        {
            ".EXE" or ".COM" => new EnvironmentServiceLook(ShellIconExtractor.HasOwnIcon(target) ? ShellIconExtractor.TryExtractIcon(target, isDirectory: false) : null, LauncherCommand.HasWindows(target)),
            ".BAT" or ".CMD" or ".PS1" => new EnvironmentServiceLook(null),
            _ => new EnvironmentServiceLook(null, IsWatched: !File.Exists(target))
        };
    }

    private static BitmapSource? Read(string file)
    {
        if (new FileInfo(file).Length > MaxFile)
        {
            return null;
        }

        using var stream = new MemoryStream(File.ReadAllBytes(file));
        BitmapDecoder decoder;
        try
        {
            // The sizes come first, so a small file that unpacks into a huge picture is not unpacked.
            decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException)
        {
            return null;
        }

        BitmapFrame? frame = decoder.Frames.Where(f => f.PixelWidth is > 0 and <= MaxPixels && f.PixelHeight is > 0 and <= MaxPixels)
            .OrderBy(f => f.PixelWidth < Size).ThenBy(f => Math.Abs(f.PixelWidth - Size)).FirstOrDefault();
        if (frame is null)
        {
            return null;
        }

        double scale = Math.Min(1, (double)Size / Math.Max(frame.PixelWidth, frame.PixelHeight));
        var icon = new CachedBitmap(new TransformedBitmap(frame, new ScaleTransform(scale, scale)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        icon.Freeze();
        return icon;
    }
}
