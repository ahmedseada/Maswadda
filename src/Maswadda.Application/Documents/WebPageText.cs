using Maswadda.Application.Elements;
using Maswadda.Application.Mcp.Research;
using Maswadda.Application.Ports;

namespace Maswadda.Application.Documents;

/// <summary>The text of a web page for a card (R4), fetched by <see cref="IMcpClientHub.FetchPageAsync"/>; failures in plain words.</summary>
public sealed class WebPageText(IMcpClientHub hub)
{
    /// <summary>Reads the page at <paramref name="address"/>; only public http(s) addresses are fetched.</summary>
    public async Task<AiResult<string>> ReadAsync(string address, CancellationToken ct = default)
    {
        if (!HttpUrl.TryParse(address, assumeHttps: true, out Uri? url))
        {
            return AiResult<string>.Fail("This card has no web address to read.");
        }

        if (!WebUrlPolicy.IsPublicHttpUrl(url))
        {
            return AiResult<string>.Fail($"Maswadda reads public web pages only, and {url.Host} is an address on this computer or its network.");
        }

        AiResult<string> page = await hub.FetchPageAsync(url.AbsoluteUri, ct).ConfigureAwait(false);
        if (page.Value is not { } text)
        {
            string reason = page.Message ?? string.Empty;
            return AiResult<string>.Fail(reason.Contains(" 401 ", StringComparison.Ordinal) || reason.Contains(" 403 ", StringComparison.Ordinal)
                ? $"{url.Host} does not let Maswadda read this page: it needs a login, or it allows browsers only."
                : $"The page at {url.Host} could not be reached. {reason}".TrimEnd());
        }

        if (text.StartsWith("%PDF-", StringComparison.Ordinal) || text.Contains('\0'))
        {
            return AiResult<string>.Fail("This address is a file, not a web page. Download it, then drop it on the pad.");
        }

        return string.IsNullOrWhiteSpace(text)
            ? AiResult<string>.Fail($"The page at {url.Host} has no text to read. Some pages are built by scripts, which Maswadda does not run.")
            : AiResult<string>.Ok(text);
    }
}
