using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Maswadda.Application.Ports;

namespace Maswadda.Application.Mcp.Research;

/// <summary>Which URLs Maswadda fetches for research and imports: public http(s) only (no loopback or private networks).</summary>
public static class WebUrlPolicy
{
    /// <summary>The address for reading: Arabic and other letters in place of their %XX codes; the rest stays as it is.</summary>
    public static string Readable(string url) => Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ? uri.ToString() : url;

    public static bool IsPublicHttpUrl(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri || uri.Scheme is not ("http" or "https") || string.IsNullOrWhiteSpace(uri.Host))
        {
            return false;
        }

        string host = uri.Host.Trim('[', ']');
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!IPAddress.TryParse(host, out IPAddress? ip))
        {
            return true;
        }

        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
        {
            return false;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return !(ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal || (ip.IsIPv4MappedToIPv6 && !IsPublicV4(ip.MapToIPv4())));
        }

        return IsPublicV4(ip);
    }

    private static bool IsPublicV4(IPAddress ip)
    {
        byte[] b = ip.GetAddressBytes();
        return !(b[0] == 10 || b[0] == 127 || b[0] == 0 || (b[0] == 169 && b[1] == 254) || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                 || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127));
    }
}

/// <summary>Reads web search hits out of whatever a search tool returns: JSON, Markdown links or plain URLs.</summary>
public static partial class WebSearchResultParser
{
    private static readonly string[] ListKeys = ["results", "items", "organic", "organic_results", "web", "data", "hits"];
    private static readonly string[] UrlKeys = ["url", "link", "href", "uri"];
    private static readonly string[] TitleKeys = ["title", "name", "headline"];
    private static readonly string[] SnippetKeys = ["snippet", "description", "content", "summary", "body", "text"];

    public static IReadOnlyList<WebSearchHit> Parse(string? text, int max = 10)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        List<WebSearchHit> hits = TryJson(text.Trim()) ?? FromMarkdownOrText(text);
        return [.. hits.Where(h => Uri.TryCreate(h.Url, UriKind.Absolute, out Uri? u) && WebUrlPolicy.IsPublicHttpUrl(u))
            .DistinctBy(h => h.Url.TrimEnd('/'), StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(1, max))
            .Select(h => h with { Title = SearchMarkup.Clean(h.Title), Snippet = SearchMarkup.Clean(h.Snippet) })];
    }

    private static List<WebSearchHit>? TryJson(string text)
    {
        if (!(text.StartsWith('{') || text.StartsWith('[')))
        {
            return null;
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }

        var hits = new List<WebSearchHit>();
        Collect(root, hits, depth: 0);
        return hits.Count > 0 ? hits : null;
    }

    private static void Collect(JsonNode? node, List<WebSearchHit> hits, int depth)
    {
        if (node is null || depth > 4)
        {
            return;
        }

        if (node is JsonArray array)
        {
            foreach (JsonNode? child in array)
            {
                Collect(child, hits, depth + 1);
            }

            return;
        }

        if (node is not JsonObject obj)
        {
            return;
        }

        if (First(obj, UrlKeys) is { } url && url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            hits.Add(new WebSearchHit(First(obj, TitleKeys) ?? url, url, First(obj, SnippetKeys)));
            return;
        }

        foreach (string key in ListKeys)
        {
            if (obj[key] is { } list)
            {
                Collect(list, hits, depth + 1);
            }
        }
    }

    private static string? First(JsonObject obj, string[] keys)
    {
        foreach (string key in keys)
        {
            if (obj[key] is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.GetValue<string>() is { Length: > 0 } s)
            {
                return s.Trim();
            }
        }

        return null;
    }

    private static List<WebSearchHit> FromMarkdownOrText(string text)
    {
        var hits = new List<WebSearchHit>();
        string[] lines = text.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            Match link = MarkdownLinkRegex().Match(line);
            string? nextLine = i + 1 < lines.Length ? lines[i + 1].Trim() : null;
            string? snippet = nextLine is { Length: > 0 } && !UrlRegex().IsMatch(nextLine) ? nextLine : null;
            if (link.Success)
            {
                hits.Add(new WebSearchHit(link.Groups["title"].Value.Trim(), link.Groups["url"].Value.Trim(), snippet));
                continue;
            }

            Match url = UrlRegex().Match(line);
            if (url.Success)
            {
                string title = CleanTitle(line.Replace(url.Value, string.Empty, StringComparison.Ordinal));
                hits.Add(new WebSearchHit(title.Length > 0 ? title : url.Value, url.Value.TrimEnd('.', ',', ')'), snippet));
            }
        }

        return hits;
    }

    private static string CleanTitle(string text) =>
        LeadingListMarkRegex().Replace(text, string.Empty).Trim().Trim('(', ')', '-', ':', '–', ' ', '"');

    [GeneratedRegex(@"\[(?<title>[^\]]+)\]\((?<url>https?://(?:[^\s()]|\([^\s()]*\))+)\)")]
    private static partial Regex MarkdownLinkRegex();

    [GeneratedRegex(@"https?://(?:[^\s<>""'()\]]|\([^\s<>""'()]*\))+")]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"^(\d+[.)]|[-*•])\s*")]
    private static partial Regex LeadingListMarkRegex();
}

/// <summary>Turns the marks search engines put in titles and snippets (bold for the words found, entities) into plain text.</summary>
internal static partial class SearchMarkup
{
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(text))]
    public static string? Clean(string? text) => text is null ? null : Decode(MarkRegex().Replace(text, string.Empty));

    /// <summary>For text cut out of HTML: marks inside a word vanish, every other tag parts two words.</summary>
    public static string CleanHtml(string html) => Decode(TagRegex().Replace(MarkRegex().Replace(html, string.Empty), " "));

    private static string Decode(string text) => SpaceRegex().Replace(WebUtility.HtmlDecode(text), " ").Trim();

    [GeneratedRegex(@"</?(?:b|strong|em|i|mark|span)(?:\s[^<>]*)?>", RegexOptions.IgnoreCase)]
    private static partial Regex MarkRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();
}

/// <summary>Reads the result links of DuckDuckGo's HTML page (the built-in web_search tool's source).</summary>
public static partial class DuckDuckGoHtmlParser
{
    public static IReadOnlyList<WebSearchHit> Parse(string? html, int max = 8)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return [];
        }

        MatchCollection links = ResultLinkRegex().Matches(html);
        var hits = new List<WebSearchHit>();
        for (int i = 0; i < links.Count && hits.Count < max; i++)
        {
            string url = Unwrap(WebUtility.HtmlDecode(links[i].Groups["href"].Value));
            string title = SearchMarkup.CleanHtml(links[i].Groups["title"].Value);
            // Not every result has a snippet, so it is looked for between this link and the next one only.
            int from = links[i].Index + links[i].Length;
            int to = i + 1 < links.Count ? links[i + 1].Index : html.Length;
            string snippet = SearchMarkup.CleanHtml(SnippetRegex().Match(html, from, to - from).Groups["snippet"].Value);
            if (title.Length > 0 && !IsAd(url) && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && WebUrlPolicy.IsPublicHttpUrl(uri))
            {
                hits.Add(new WebSearchHit(title, url, snippet.Length == 0 ? null : snippet));
            }
        }

        return hits;
    }

    /// <summary>DuckDuckGo wraps results as //duckduckgo.com/l/?uddg=ENCODED: return the real address.</summary>
    public static string Unwrap(string href)
    {
        if (href.StartsWith("//", StringComparison.Ordinal))
        {
            href = "https:" + href;
        }

        if (Uri.TryCreate(href, UriKind.Absolute, out Uri? uri) && uri.Host.EndsWith("duckduckgo.com", StringComparison.OrdinalIgnoreCase))
        {
            foreach (string part in uri.Query.TrimStart('?').Split('&'))
            {
                if (part.StartsWith("uddg=", StringComparison.Ordinal))
                {
                    return Uri.UnescapeDataString(part[5..]);
                }
            }
        }

        return href;
    }

    /// <summary>An advertisement: its address is DuckDuckGo's click counter, not a page.</summary>
    private static bool IsAd(string url) => Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
        && uri.Host.EndsWith("duckduckgo.com", StringComparison.OrdinalIgnoreCase) && uri.AbsolutePath == "/y.js";

    [GeneratedRegex(@"<a[^>]*class=""[^""]*result__a[^""]*""[^>]*href=""(?<href>[^""]*)""[^>]*>(?<title>.*?)</a>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ResultLinkRegex();

    [GeneratedRegex(@"class=""[^""]*result__snippet[^""]*""[^>]*>(?<snippet>.*?)</(?:a|div|span)>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex SnippetRegex();
}
