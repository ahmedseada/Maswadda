namespace Maswadda.Application.Elements;

/// <summary>How a picture, GIF, sticker or video lies in its card.</summary>
public enum MediaFit
{
    /// <summary>The whole picture is visible; the card may have empty edges.</summary>
    Fit = 0,

    /// <summary>The picture fills the card; edges that do not fit are cut off.</summary>
    Cover = 1
}

/// <summary>The media fit in the card's metadata (<c>"mediaFit": "fit" | "cover"</c>); absent or unknown = the element's default.</summary>
public static class MediaFits
{
    public const string MetadataName = "mediaFit";

    public static string Name(MediaFit fit) => fit == MediaFit.Cover ? "cover" : "fit";

    public static MediaFit? Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "fit" => MediaFit.Fit,
        "cover" => MediaFit.Cover,
        _ => null
    };

    /// <summary>The card's own choice, or null when it follows its element's default.</summary>
    public static MediaFit? Of(CardMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return Parse(metadata.GetText(MetadataName));
    }

    /// <summary>Stores <paramref name="fit"/>; null, or the element's default, stores nothing.</summary>
    public static CardMetadata With(CardMetadata metadata, MediaFit? fit, MediaFit? elementDefault = null)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return metadata.WithText(MetadataName, fit is { } value && value != elementDefault ? Name(value) : null);
    }
}
