namespace Maswadda.Application.Giphy;

/// <summary>
/// Chooses which rendition to show in the picker and which to download into the vault. WPF animates GIF (not
/// animated WebP), so previews and GIF/sticker inserts use GIF renditions; video stickers use MP4.
/// </summary>
public static class GiphyRenditionSelector
{
    /// <summary>Largest file downloaded into the vault for one GIF, sticker or video sticker.</summary>
    public const long DefaultMaxInsertBytes = 6L * 1024 * 1024;

    /// <summary>Largest preview downloaded for one tile of the picker grid.</summary>
    public const long MaxPreviewBytes = 1536L * 1024;

    /// <summary>Small animated GIFs first: 100 px wide/high renditions keep the grid light.</summary>
    private static readonly string[] PreviewOrder =
    [
        "fixed_width_small", "fixed_height_small", "fixed_width_downsampled", "fixed_height_downsampled",
        "preview_gif", "fixed_width", "fixed_height", "downsized_small", "downsized", "original"
    ];

    /// <summary>Best quality that fits the size cap: original, then the "downsized" family, then fixed sizes.</summary>
    private static readonly string[] GifInsertOrder =
    [
        "original", "downsized_large", "downsized_medium", "downsized", "fixed_width", "fixed_height",
        "fixed_width_downsampled", "fixed_height_downsampled", "fixed_width_small", "fixed_height_small", "preview_gif"
    ];

    /// <summary>Clip assets (480p is sharp and small), then the MP4 renditions every GIF carries.</summary>
    private static readonly string[] VideoInsertOrder =
    [
        "video_480p", "video_360p", "video_720p", "original_mp4", "original", "downsized_small", "fixed_width",
        "fixed_height", "looping", "fixed_width_small", "fixed_height_small", "preview", "video_1080p"
    ];

    /// <summary>The animated GIF shown in a picker tile (null when GIPHY sent no GIF rendition).</summary>
    public static GiphyRendition? SelectPreview(GiphyItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return FirstFitting(item, PreviewOrder, GiphyMediaFormat.Gif, MaxPreviewBytes)
               ?? Smallest(item, GiphyMediaFormat.Gif);
    }

    /// <summary>The rendition downloaded into the vault when the user inserts <paramref name="item"/>.</summary>
    public static GiphyRendition? SelectForInsert(GiphyItem item, long maxBytes = DefaultMaxInsertBytes)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Kind == GiphyMediaKind.VideoSticker
            ? FirstFitting(item, VideoInsertOrder, GiphyMediaFormat.Mp4, maxBytes) ?? Smallest(item, GiphyMediaFormat.Mp4)
            : FirstFitting(item, GifInsertOrder, GiphyMediaFormat.Gif, maxBytes) ?? Smallest(item, GiphyMediaFormat.Gif);
    }

    private static GiphyRendition? FirstFitting(GiphyItem item, string[] order, GiphyMediaFormat format, long maxBytes)
    {
        foreach (string name in order)
        {
            GiphyRendition? rendition = item.Find(name, format);
            if (rendition is not null && (rendition.SizeBytes is null || rendition.SizeBytes <= maxBytes))
            {
                return rendition;
            }
        }

        return null;
    }

    private static GiphyRendition? Smallest(GiphyItem item, GiphyMediaFormat format) =>
        item.Renditions
            .Where(r => r.Format == format)
            .OrderBy(r => r.SizeBytes ?? long.MaxValue)
            .ThenBy(r => (long)r.Width * r.Height)
            .FirstOrDefault();
}

/// <summary>Card size for an inserted item: the media keeps its aspect ratio inside a square of <c>maxSide</c>.</summary>
public static class GiphyCardSizing
{
    public const double DefaultMaxSide = 300;
    public const double MinSide = 80;

    /// <summary>Room for the standard card header and body padding (stickers are frameless and need none).</summary>
    public const double ChromeWidth = 20;
    public const double ChromeHeight = 56;

    public static (double Width, double Height) Fit(int mediaWidth, int mediaHeight, GiphyMediaKind kind, double maxSide = DefaultMaxSide)
    {
        double w = mediaWidth > 0 ? mediaWidth : maxSide;
        double h = mediaHeight > 0 ? mediaHeight : maxSide;
        double scale = Math.Min(maxSide / w, maxSide / h);
        w = Math.Max(MinSide, Math.Round(w * scale));
        h = Math.Max(MinSide, Math.Round(h * scale));
        return kind == GiphyMediaKind.Sticker ? (w, h) : (w + ChromeWidth, h + ChromeHeight);
    }
}
