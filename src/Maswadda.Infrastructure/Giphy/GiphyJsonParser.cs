using System.Globalization;
using System.Text.Json;
using Maswadda.Application.Giphy;

namespace Maswadda.Infrastructure.Giphy;

/// <summary>
/// Reads GIPHY responses. GIPHY sends sizes as strings ("200"), so every number is parsed leniently, and missing
/// fields never throw: an item without a usable id or rendition is skipped.
/// </summary>
public static class GiphyJsonParser
{
    public static GiphyPage ParsePage(string json, GiphyQuery query, bool isClips)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        var items = new List<GiphyItem>();
        if (root.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement element in data.EnumerateArray())
            {
                GiphyItem? item = ParseItem(element, query.Kind, isClips);
                if (item is not null)
                {
                    items.Add(item);
                }
            }
        }

        int offset = query.Offset;
        int total = items.Count + offset;
        if (root.TryGetProperty("pagination", out JsonElement pagination) && pagination.ValueKind == JsonValueKind.Object)
        {
            offset = ReadInt(pagination, "offset") ?? offset;
            total = ReadInt(pagination, "total_count") ?? total;
        }

        return new GiphyPage(items, offset, total);
    }

    public static GiphyItem? ParseItem(JsonElement element, GiphyMediaKind kind, bool isClips)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? id = ReadString(element, "id");
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var renditions = new List<GiphyRendition>();
        if (element.TryGetProperty("images", out JsonElement images) && images.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty image in images.EnumerateObject())
            {
                AddImageRenditions(renditions, image.Name, image.Value);
            }
        }

        bool clip = isClips || string.Equals(ReadString(element, "type"), "video", StringComparison.OrdinalIgnoreCase);
        if (element.TryGetProperty("video", out JsonElement video) && video.ValueKind == JsonValueKind.Object &&
            video.TryGetProperty("assets", out JsonElement assets) && assets.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty asset in assets.EnumerateObject())
            {
                Uri? url = ReadUri(asset.Value, "url");
                if (url is not null)
                {
                    renditions.Add(new GiphyRendition(
                        "video_" + asset.Name,
                        GiphyMediaFormat.Mp4,
                        url,
                        ReadInt(asset.Value, "width") ?? 0,
                        ReadInt(asset.Value, "height") ?? 0,
                        ReadLong(asset.Value, "size")));
                }
            }
        }

        if (renditions.Count == 0)
        {
            return null;
        }

        string? username = ReadString(element, "username");
        if (string.IsNullOrWhiteSpace(username) &&
            element.TryGetProperty("user", out JsonElement user) && user.ValueKind == JsonValueKind.Object)
        {
            username = ReadString(user, "username");
        }

        return new GiphyItem(
            id,
            kind,
            ReadString(element, "title") ?? string.Empty,
            ReadUri(element, "url"),
            string.IsNullOrWhiteSpace(username) ? null : username,
            ReadString(element, "rating"),
            ReadString(element, "alt_text"),
            renditions,
            IsClip: clip && kind == GiphyMediaKind.VideoSticker,
            DurationSeconds: ReadDouble(element, "duration") ??
                             (element.TryGetProperty("video", out JsonElement v) ? ReadDouble(v, "duration") : null));
    }

    /// <summary>GIPHY error bodies use either <c>{"message": …}</c> or <c>{"meta": {"msg": …}}</c>.</summary>
    public static string? TryReadErrorMessage(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? message = ReadString(root, "message");
            if (string.IsNullOrWhiteSpace(message) && root.TryGetProperty("meta", out JsonElement meta) && meta.ValueKind == JsonValueKind.Object)
            {
                message = ReadString(meta, "msg");
            }

            return string.IsNullOrWhiteSpace(message) ? null : message.Trim();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void AddImageRenditions(List<GiphyRendition> renditions, string name, JsonElement image)
    {
        if (image.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        int width = ReadInt(image, "width") ?? 0;
        int height = ReadInt(image, "height") ?? 0;

        Uri? gif = ReadUri(image, "url");
        if (gif is not null && !name.EndsWith("_still", StringComparison.OrdinalIgnoreCase) && IsGifUrl(gif, name))
        {
            renditions.Add(new GiphyRendition(name, GiphyMediaFormat.Gif, gif, width, height, ReadLong(image, "size")));
        }

        Uri? mp4 = ReadUri(image, "mp4");
        if (mp4 is not null)
        {
            renditions.Add(new GiphyRendition(name, GiphyMediaFormat.Mp4, mp4, width, height, ReadLong(image, "mp4_size")));
        }

        Uri? webp = ReadUri(image, "webp");
        if (webp is not null)
        {
            renditions.Add(new GiphyRendition(name, GiphyMediaFormat.WebP, webp, width, height, ReadLong(image, "webp_size")));
        }
    }

    /// <summary>Some renditions (e.g. 4k/hd) put an MP4 in "url"; only GIF files count as GIF renditions.</summary>
    private static bool IsGifUrl(Uri url, string name) =>
        url.AbsolutePath.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) ||
        (!url.AbsolutePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) &&
         !url.AbsolutePath.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) &&
         !name.Equals("hd", StringComparison.OrdinalIgnoreCase) &&
         !name.Equals("4k", StringComparison.OrdinalIgnoreCase));

    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static Uri? ReadUri(JsonElement element, string property)
    {
        string? text = ReadString(element, property);
        return !string.IsNullOrWhiteSpace(text) && Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) &&
               (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? uri
            : null;
    }

    private static int? ReadInt(JsonElement element, string property)
    {
        long? value = ReadLong(element, property);
        return value is >= int.MinValue and <= int.MaxValue ? (int)value.Value : null;
    }

    private static long? ReadLong(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out JsonElement value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out long n) => n,
            JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long s) => s,
            _ => null
        };
    }

    private static double? ReadDouble(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out JsonElement value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetDouble(out double n) => n,
            JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double s) => s,
            _ => null
        };
    }
}
