using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Maswadda.App.Elements;

/// <summary>A picture in a <see cref="MarkdownView"/>: found and read off the window's thread, never larger than it is.</summary>
internal sealed class MarkdownPicture : ContentControl
{
    private const int MaxWidthInPixels = 1000;

    /// <summary>A page with many pictures asks for a few at a time.</summary>
    private static readonly SemaphoreSlim Turns = new(3);

    private readonly string _address;
    private readonly Func<string, CancellationToken, Task<string?>> _find;
    private CancellationTokenSource? _stop;

    public MarkdownPicture(string address, string name, Func<string, CancellationToken, Task<string?>> find)
    {
        (_address, _find) = (address, find);
        Focusable = false;
        Content = name.Length == 0 ? null : new TextBlock { Text = name, FontStyle = FontStyles.Italic, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
        ToolTip = name.Length == 0 ? null : name;
        Loaded += (_, _) => _ = LoadAsync();
        Unloaded += (_, _) => _stop?.Cancel();
    }

    private async Task LoadAsync()
    {
        if (Content is Image || _stop is { IsCancellationRequested: false })
        {
            return;
        }

        _stop = new CancellationTokenSource();
        CancellationToken ct = _stop.Token;
        try
        {
            await Turns.WaitAsync(ct);
            BitmapImage? picture;
            try
            {
                picture = await _find(_address, ct) is { } file ? await Task.Run(() => Decode(file), ct) : null;
            }
            finally
            {
                Turns.Release();
            }

            if (picture is not null && !ct.IsCancellationRequested)
            {
                Content = new Image { Source = picture, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, MaxHeight = 420, HorizontalAlignment = HorizontalAlignment.Left };
            }
        }
        catch (OperationCanceledException)
        {
            // Not on screen any more; its name stays until it is.
        }
    }

    /// <summary>The picture of a file, at most <paramref name="maxWidth"/> pixels wide and never larger than it is; null when Windows cannot draw it.</summary>
    internal static BitmapImage? Decode(string file, int maxWidth = MaxWidthInPixels)
    {
        try
        {
            using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            int width = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).PixelWidth;
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = Math.Min(width, maxWidth);
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
}
