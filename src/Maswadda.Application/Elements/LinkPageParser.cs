using System.Net;
using System.Text.RegularExpressions;

namespace Maswadda.Application.Elements;

/// <summary>What a web page says about itself in its &lt;head&gt; (Open Graph, Twitter cards, plain HTML).</summary>
/// <param name="Title">og:title, else twitter:title, else &lt;title&gt;; null when the page has none.</param>
/// <param name="Description">og:description, else meta description, else twitter:description.</param>
/// <param name="SiteName">og:site_name, else application-name.</param>
/// <param name="ImageUrl">Absolute og:image / twitter:image URL (http or https), or null.</param>
/// <param name="FaviconUrls">Absolute icon URLs in preference order; always ends with the site's /favicon.ico.</param>
/// <param name="CanonicalUrl">og:url or &lt;link rel="canonical"&gt;, when absolute http(s).</param>
public sealed record LinkPageMetadata(
    string? Title,
    string? Description,
    string? SiteName,
    string? ImageUrl,
    IReadOnlyList<string> FaviconUrls,
    string? CanonicalUrl);

/// <summary>
/// Tolerant, dependency-free reader of a page's preview metadata. It only looks at tags (meta, title, link, base) in
/// the first part of the document, decodes HTML entities, collapses whitespace and resolves relative URLs against
/// &lt;base href&gt; or the page URL. Never throws on malformed HTML.
/// </summary>
public static partial class LinkPageParser
{
    /// <summary>Only the start of a document is read (the head is near the top).</summary>
    public const int MaxCharsScanned = 600_000;

    private const int MaxTitleLength = 300;
    private const int MaxDescriptionLength = 600;

    public static LinkPageMetadata Parse(string? html, Uri pageUri)
    {
        ArgumentNullException.ThrowIfNull(pageUri);
        string text = html ?? string.Empty;
        if (text.Length > MaxCharsScanned)
        {
            text = text[..MaxCharsScanned];
        }

        // Comments and scripts can contain fake tags; drop them before scanning.
        text = CommentPattern().Replace(text, " ");
        text = ScriptPattern().Replace(text, " ");

        Uri baseUri = pageUri;
        Match baseTag = BasePattern().Match(text);
        if (baseTag.Success && Attributes(baseTag.Value).TryGetValue("href", out string? baseHref) &&
            Resolve(baseHref, pageUri) is { } resolvedBase)
        {
            baseUri = new Uri(resolvedBase);
        }

        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match tag in MetaPattern().Matches(text))
        {
            Dictionary<string, string> attrs = Attributes(tag.Value);
            if (!attrs.TryGetValue("content", out string? content) || string.IsNullOrWhiteSpace(content))
            {
                continue;
            }

            string? key = attrs.GetValueOrDefault("property") ?? attrs.GetValueOrDefault("name") ?? attrs.GetValueOrDefault("itemprop");
            if (!string.IsNullOrWhiteSpace(key))
            {
                meta.TryAdd(key.Trim(), content);
            }
        }

        string? htmlTitle = null;
        Match title = TitlePattern().Match(text);
        if (title.Success)
        {
            htmlTitle = title.Groups["t"].Value;
        }

        var icons = new List<(string Url, int Rank, int Size)>();
        string? canonical = null;
        foreach (Match tag in LinkPattern().Matches(text))
        {
            Dictionary<string, string> attrs = Attributes(tag.Value);
            string rel = attrs.GetValueOrDefault("rel")?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!attrs.TryGetValue("href", out string? href) || Resolve(href, baseUri) is not { } url)
            {
                continue;
            }

            if (rel == "canonical")
            {
                canonical ??= url;
                continue;
            }

            int rank = IconRank(rel, attrs.GetValueOrDefault("type"), url);
            if (rank > 0)
            {
                icons.Add((url, rank, IconSize(attrs.GetValueOrDefault("sizes"))));
            }
        }

        List<string> favicons = icons
            .OrderByDescending(i => i.Rank)
            .ThenByDescending(i => i.Size is >= 32 and <= 256 ? 1 : 0)
            .ThenByDescending(i => i.Size)
            .Select(i => i.Url)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        string fallbackIcon = new Uri(pageUri, "/favicon.ico").AbsoluteUri;
        if (!favicons.Contains(fallbackIcon, StringComparer.Ordinal))
        {
            favicons.Add(fallbackIcon);
        }

        string? image = First(meta, "og:image", "og:image:secure_url", "og:image:url", "twitter:image", "twitter:image:src", "image");
        return new LinkPageMetadata(
            Title: Clean(First(meta, "og:title", "twitter:title") ?? htmlTitle, MaxTitleLength),
            Description: Clean(First(meta, "og:description", "description", "twitter:description"), MaxDescriptionLength),
            SiteName: Clean(First(meta, "og:site_name", "application-name"), MaxTitleLength),
            ImageUrl: image is null ? null : Resolve(WebUtility.HtmlDecode(image), baseUri),
            FaviconUrls: favicons,
            CanonicalUrl: Resolve(First(meta, "og:url") ?? canonical, pageUri));
    }

    /// <summary>Finds a charset declared in the document (meta charset or http-equiv content-type), or null.</summary>
    public static string? SniffCharset(string asciiPrefix)
    {
        if (string.IsNullOrEmpty(asciiPrefix))
        {
            return null;
        }

        Match match = CharsetPattern().Match(asciiPrefix);
        return match.Success ? match.Groups["c"].Value.Trim().Trim('"', '\'') : null;
    }

    private static int IconRank(string rel, string? type, string url)
    {
        if (rel.Contains("mask-icon", StringComparison.Ordinal) || !rel.Contains("icon", StringComparison.Ordinal))
        {
            return 0;
        }

        // WPF cannot draw SVG icons: keep them last so a bitmap icon wins when the page offers one.
        bool svg = (type?.Contains("svg", StringComparison.OrdinalIgnoreCase) ?? false) ||
                   url.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
        if (svg)
        {
            return 1;
        }

        return rel switch
        {
            "icon" => 5,
            "shortcut icon" => 4,
            _ when rel.Contains("apple-touch-icon", StringComparison.Ordinal) => 3,
            _ => 2
        };
    }

    private static int IconSize(string? sizes)
    {
        if (string.IsNullOrWhiteSpace(sizes))
        {
            return 0;
        }

        Match match = SizePattern().Match(sizes);
        return match.Success && int.TryParse(match.Groups[1].Value, out int size) ? size : 0;
    }

    private static string? First(Dictionary<string, string> meta, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (meta.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }

    private static string? Clean(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string decoded = WebUtility.HtmlDecode(value);
        string collapsed = WhitespacePattern().Replace(decoded, " ").Trim();
        if (collapsed.Length == 0)
        {
            return null;
        }

        return collapsed.Length <= maxLength ? collapsed : collapsed[..(maxLength - 1)].TrimEnd() + "…";
    }

    /// <summary>An absolute http(s) URL for <paramref name="href"/> (relative ones resolve against <paramref name="baseUri"/>).</summary>
    internal static string? Resolve(string? href, Uri baseUri)
    {
        if (string.IsNullOrWhiteSpace(href))
        {
            return null;
        }

        string trimmed = WebUtility.HtmlDecode(href).Trim();
        if (trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!Uri.TryCreate(baseUri, trimmed, out Uri? resolved))
        {
            return null;
        }

        return resolved.Scheme == Uri.UriSchemeHttp || resolved.Scheme == Uri.UriSchemeHttps ? resolved.AbsoluteUri : null;
    }

    internal static Dictionary<string, string> Attributes(string tag)
    {
        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in AttributePattern().Matches(tag))
        {
            string value = match.Groups["dq"].Success ? match.Groups["dq"].Value
                : match.Groups["sq"].Success ? match.Groups["sq"].Value
                : match.Groups["bare"].Value;
            attrs.TryAdd(match.Groups["name"].Value, value);
        }

        return attrs;
    }

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex CommentPattern();

    [GeneratedRegex(@"<script\b[^>]*>.*?</script\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ScriptPattern();

    [GeneratedRegex(@"<meta\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex MetaPattern();

    [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"<base\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BasePattern();

    [GeneratedRegex(@"<title\b[^>]*>(?<t>.*?)</title\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex TitlePattern();

    [GeneratedRegex(@"(?<name>[A-Za-z_:][-A-Za-z0-9_:.]*)\s*=\s*(?:""(?<dq>[^""]*)""|'(?<sq>[^']*)'|(?<bare>[^\s""'>]+))")]
    private static partial Regex AttributePattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespacePattern();

    [GeneratedRegex(@"(\d+)\s*x\s*\d+", RegexOptions.IgnoreCase)]
    private static partial Regex SizePattern();

    [GeneratedRegex(@"<meta\b[^>]*charset\s*=\s*(?<c>[""']?[-A-Za-z0-9_]+)", RegexOptions.IgnoreCase)]
    private static partial Regex CharsetPattern();
}
