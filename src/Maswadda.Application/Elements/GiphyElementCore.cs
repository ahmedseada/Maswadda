using System.Text;
using System.Text.Json;
using Maswadda.Application.Giphy;

namespace Maswadda.Application.Elements;

/// <summary>
/// Stored data of a GIF, Sticker or Video sticker element (JSON in <c>TextContent</c>). The media itself lives in the
/// vault (<c>FilePath</c>); the GIPHY id and source URLs are kept as metadata only, so boards never hot-link.
/// </summary>
public sealed record GiphyElementData
{
    public const string SourceGiphy = "giphy";
    public const string SourceCutout = "cutout";
    public const string SourceScreen = "screen";

    public GiphyMediaKind Kind { get; init; }

    /// <summary><see cref="SourceGiphy"/>, <see cref="SourceCutout"/> for a sticker cut out of an image card, or <see cref="SourceScreen"/> for a recording of the screen.</summary>
    public string Source { get; init; } = SourceGiphy;

    public string? GiphyId { get; init; }
    public string? Title { get; init; }

    /// <summary>The item's page on giphy.com (attribution link).</summary>
    public string? PageUrl { get; init; }

    /// <summary>URL the vault copy was downloaded from (metadata; never displayed from the network).</summary>
    public string? MediaUrl { get; init; }

    public string? Rendition { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public string? Username { get; init; }
    public string? Rating { get; init; }

    /// <summary>The short phrase that found it (the only text ever sent to GIPHY).</summary>
    public string? SearchPhrase { get; init; }

    public bool HasSound { get; init; }

    /// <summary>Video stickers start muted; the card's speaker button changes this per card.</summary>
    public bool StartMuted { get; init; } = true;

    /// <summary>Id of the card this item reacts to ("React with a GIF"), when inserted as a reaction.</summary>
    public Guid? ReactsToItemId { get; init; }

    public DateTimeOffset? InsertedAt { get; init; }

    public bool IsFromGiphy => string.Equals(Source, SourceGiphy, StringComparison.OrdinalIgnoreCase);

    public bool IsFromScreen => string.Equals(Source, SourceScreen, StringComparison.OrdinalIgnoreCase);
}

/// <summary>UI-free core of the GIF / Sticker / Video sticker elements.</summary>
public sealed class GiphyElementCore : IElementCore
{
    public GiphyElementCore(GiphyElementData data)
    {
        Data = data ?? throw new ArgumentNullException(nameof(data));
    }

    public GiphyElementData Data { get; }

    /// <summary>Loads stored JSON; legacy, empty or broken content yields an empty GIF record instead of throwing.</summary>
    public static GiphyElementCore Load(string? json, GiphyMediaKind fallbackKind = GiphyMediaKind.Gif)
    {
        try
        {
            GiphyElementData? data = ElementJson.Deserialize<GiphyElementData>(json);
            if (data is not null)
            {
                return new GiphyElementCore(data);
            }
        }
        catch (JsonException)
        {
            // Plain text or damaged JSON: keep the card usable.
        }

        return new GiphyElementCore(new GiphyElementData { Kind = fallbackKind });
    }

    public string Save() => ElementJson.Serialize(Data);

    public string KindLabel => Data.IsFromGiphy || Data.IsFromScreen ? GiphyMediaKinds.DisplayName(Data.Kind) : "Sticker";

    /// <summary>Attribution line shown on cards and in copies ("via GIPHY", or nothing for own stickers).</summary>
    public string? Attribution
    {
        get
        {
            if (!Data.IsFromGiphy)
            {
                return null;
            }

            return string.IsNullOrWhiteSpace(Data.Username) ? "via GIPHY" : $"via GIPHY · @{Data.Username}";
        }
    }

    public string ToPlainText()
    {
        var sb = new StringBuilder();
        sb.Append(KindLabel).Append(": ").Append(string.IsNullOrWhiteSpace(Data.Title) ? "(untitled)" : Data.Title.Trim());
        if (!string.IsNullOrWhiteSpace(Data.SearchPhrase))
        {
            sb.Append(" (searched \"").Append(Data.SearchPhrase.Trim()).Append("\")");
        }

        if (Data.IsFromGiphy && !string.IsNullOrWhiteSpace(Data.PageUrl))
        {
            sb.Append(" via GIPHY ").Append(Data.PageUrl.Trim());
        }

        return sb.ToString();
    }

    public string ToMarkdown(string title)
    {
        string heading = string.IsNullOrWhiteSpace(title) ? KindLabel : title.Trim();
        string alt = EscapeAlt(string.IsNullOrWhiteSpace(Data.Title) ? heading : Data.Title.Trim());
        var sb = new StringBuilder();
        sb.Append("### ").Append(heading).Append("\n\n");

        if (!Data.IsFromGiphy)
        {
            sb.Append('*').Append(KindLabel).Append(Data.IsFromScreen ? " recorded from the screen*" : " cut out of an image*");
            return sb.ToString();
        }

        if (!string.IsNullOrWhiteSpace(Data.MediaUrl))
        {
            sb.Append("![").Append(alt).Append("](").Append(Data.MediaUrl.Trim()).Append(")\n\n");
        }

        sb.Append('*').Append(KindLabel).Append(" via GIPHY");
        if (!string.IsNullOrWhiteSpace(Data.PageUrl))
        {
            sb.Append(": ").Append(Data.PageUrl.Trim());
        }

        sb.Append('*');
        return sb.ToString();
    }

    private static string EscapeAlt(string text) => text.Replace("[", "\\[").Replace("]", "\\]");
}
