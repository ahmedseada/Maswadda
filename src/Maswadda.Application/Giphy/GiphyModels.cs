using Maswadda.Domain.Enums;

namespace Maswadda.Application.Giphy;

/// <summary>The three kinds of GIPHY content the picker offers.</summary>
public enum GiphyMediaKind
{
    /// <summary>Animated GIF (/v1/gifs), stored as a .gif in the vault.</summary>
    Gif = 0,

    /// <summary>Transparent animated sticker (/v1/stickers), stored as a transparent .gif and drawn frameless.</summary>
    Sticker = 1,

    /// <summary>
    /// Short looping video stored as .mp4: GIPHY Clips (videos with sound) when the key is approved for Clips,
    /// otherwise the silent MP4 rendition of GIFs.
    /// </summary>
    VideoSticker = 2
}

/// <summary>File format of one GIPHY rendition.</summary>
public enum GiphyMediaFormat
{
    Gif = 0,
    Mp4 = 1,
    WebP = 2
}

/// <summary>One downloadable rendition of a GIPHY item (e.g. <c>fixed_width_small</c> as GIF).</summary>
public sealed record GiphyRendition(string Name, GiphyMediaFormat Format, Uri Url, int Width, int Height, long? SizeBytes)
{
    public string FileExtension => Format switch
    {
        GiphyMediaFormat.Mp4 => ".mp4",
        GiphyMediaFormat.WebP => ".webp",
        _ => ".gif"
    };

    public string MimeType => Format switch
    {
        GiphyMediaFormat.Mp4 => "video/mp4",
        GiphyMediaFormat.WebP => "image/webp",
        _ => "image/gif"
    };
}

/// <summary>A GIF, sticker or clip returned by GIPHY, with every rendition the response carried.</summary>
public sealed record GiphyItem(
    string Id,
    GiphyMediaKind Kind,
    string Title,
    Uri? PageUrl,
    string? Username,
    string? Rating,
    string? AltText,
    IReadOnlyList<GiphyRendition> Renditions,
    bool IsClip = false,
    double? DurationSeconds = null)
{
    /// <summary>Clips carry sound; GIFs and stickers are always silent.</summary>
    public bool HasSound => IsClip;

    public GiphyRendition? Find(string name, GiphyMediaFormat format) =>
        Renditions.FirstOrDefault(r => r.Format == format && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Title for a card: GIPHY's title, else the alt text, else the kind.</summary>
    public string DisplayTitle =>
        !string.IsNullOrWhiteSpace(Title) ? Title.Trim()
        : !string.IsNullOrWhiteSpace(AltText) ? AltText.Trim()
        : GiphyMediaKinds.DisplayName(Kind);
}

/// <summary>A search (non-empty <see cref="Text"/>) or trending request for one kind.</summary>
public sealed record GiphyQuery(
    GiphyMediaKind Kind,
    string? Text,
    int Offset = 0,
    int Limit = GiphyQuery.DefaultLimit,
    string Rating = GiphyContentOptions.DefaultRating,
    string Language = GiphyContentOptions.DefaultLanguage)
{
    /// <summary>Beta keys allow at most 50 results per call; 24 fills the grid in rows of 4 or 6.</summary>
    public const int DefaultLimit = 24;

    /// <summary>GIPHY rejects search phrases longer than 50 characters.</summary>
    public const int MaxSearchLength = 50;

    public bool IsTrending => string.IsNullOrWhiteSpace(Text);

    /// <summary>The trimmed phrase, cut to GIPHY's 50-character limit.</summary>
    public string NormalizedText
    {
        get
        {
            string text = (Text ?? string.Empty).Trim();
            return text.Length <= MaxSearchLength ? text : text[..MaxSearchLength].TrimEnd();
        }
    }

    /// <summary>Largest offset GIPHY accepts (search 4999, trending 499).</summary>
    public int MaxOffset => IsTrending ? 499 : 4999;
}

/// <summary>One page of results.</summary>
public sealed record GiphyPage(IReadOnlyList<GiphyItem> Items, int Offset, int TotalCount, string? Notice = null)
{
    public int NextOffset => Offset + Items.Count;

    public bool HasMore(GiphyQuery query) =>
        Items.Count > 0 && NextOffset < TotalCount && NextOffset <= query.MaxOffset;
}

/// <summary>Why a GIPHY call did not return data.</summary>
public enum GiphyStatus
{
    Ok = 0,
    MissingKey = 1,
    InvalidKey = 2,
    RateLimited = 3,
    NetworkError = 4,
    Failed = 5
}

/// <summary>Outcome of a GIPHY call: a value, or a status with a message written for the user.</summary>
public sealed record GiphyResult<T>(GiphyStatus Status, T? Value, string? Message = null)
{
    public bool IsSuccess => Status == GiphyStatus.Ok && Value is not null;

    public static GiphyResult<T> Ok(T value) => new(GiphyStatus.Ok, value);

    public static GiphyResult<T> Fail(GiphyStatus status, string? message = null) =>
        new(status, default, message ?? GiphyMessages.For(status));

    public GiphyResult<TOther> Cast<TOther>() => new(Status, default, Message);
}

/// <summary>User-facing messages: every failure says what happened and how to fix it.</summary>
public static class GiphyMessages
{
    public const string DevelopersUrl = "https://developers.giphy.com/dashboard/";

    public const string MissingKey =
        "Add a free GIPHY API key to search GIFs, stickers and video stickers. " +
        "Get one in two minutes at developers.giphy.com: sign in, choose \"Create an App\", pick \"API\", " +
        "then copy the key and paste it in the box below. It is stored encrypted for your Windows account only.";

    public const string InvalidKey =
        "GIPHY rejected the API key. Open developers.giphy.com → Dashboard, copy the key of your app again " +
        "and paste it below (Change key).";

    public const string RateLimited =
        "GIPHY's rate limit was reached (free beta keys allow about 100 searches an hour). " +
        "Wait a few minutes, or ask GIPHY to upgrade the key to production.";

    public const string NetworkError =
        "Can't reach GIPHY. Check your internet connection or proxy and try again. " +
        "GIFs already on your boards keep working offline because they are saved in the vault.";

    public const string ClipsNotApproved =
        "GIPHY Clips (short videos with sound) need GIPHY's approval for your key (write to clips@giphy.com). " +
        "Showing silent MP4 video versions of GIFs instead.";

    public const string PrivacyNote =
        "Only the short search phrase is sent to GIPHY, never the text of your cards.";

    public static string For(GiphyStatus status) => status switch
    {
        GiphyStatus.MissingKey => MissingKey,
        GiphyStatus.InvalidKey => InvalidKey,
        GiphyStatus.RateLimited => RateLimited,
        GiphyStatus.NetworkError => NetworkError,
        GiphyStatus.Ok => string.Empty,
        _ => "GIPHY returned an unexpected error. Try again in a moment."
    };
}

/// <summary>Content-rating and language options shared by the client, the picker and settings.</summary>
public static class GiphyContentOptions
{
    public const string DefaultRating = "pg";
    public const string DefaultLanguage = "en";

    /// <summary>GIPHY's ratings, from the most restrictive.</summary>
    public static IReadOnlyList<string> Ratings { get; } = ["g", "pg", "pg-13", "r"];

    /// <summary>Languages offered in the picker (GIPHY supports both for regional results).</summary>
    public static IReadOnlyList<string> Languages { get; } = ["en", "ar"];

    public static string NormalizeRating(string? rating)
    {
        string value = (rating ?? string.Empty).Trim().ToLowerInvariant();
        return Ratings.Contains(value) ? value : DefaultRating;
    }

    public static string NormalizeLanguage(string? language)
    {
        string value = (language ?? string.Empty).Trim().ToLowerInvariant();
        return Languages.Contains(value) ? value : DefaultLanguage;
    }
}

/// <summary>Maps picker kinds to persisted element types and labels.</summary>
public static class GiphyMediaKinds
{
    public static IReadOnlyList<GiphyMediaKind> All { get; } = [GiphyMediaKind.Gif, GiphyMediaKind.Sticker, GiphyMediaKind.VideoSticker];

    public static CanvasItemType ToItemType(GiphyMediaKind kind) => kind switch
    {
        GiphyMediaKind.Sticker => CanvasItemType.Sticker,
        GiphyMediaKind.VideoSticker => CanvasItemType.VideoSticker,
        _ => CanvasItemType.Gif
    };

    public static GiphyMediaKind? FromItemType(CanvasItemType type) => type switch
    {
        CanvasItemType.Gif => GiphyMediaKind.Gif,
        CanvasItemType.Sticker => GiphyMediaKind.Sticker,
        CanvasItemType.VideoSticker => GiphyMediaKind.VideoSticker,
        _ => null
    };

    public static bool IsGiphyElement(CanvasItemType type) => FromItemType(type) is not null;

    public static string DisplayName(GiphyMediaKind kind) => kind switch
    {
        GiphyMediaKind.Sticker => "Sticker",
        GiphyMediaKind.VideoSticker => "Video sticker",
        _ => "GIF"
    };
}
