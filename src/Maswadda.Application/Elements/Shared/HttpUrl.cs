using System.Diagnostics.CodeAnalysis;

namespace Maswadda.Application.Elements.Shared;

/// <summary>Recognises web addresses that are safe to open in a browser (http and https only).</summary>
public static class HttpUrl
{
    /// <summary>
    /// Parses an absolute http(s) URL. With <paramref name="assumeHttps"/>, text without a scheme ("example.com") gets
    /// "https://". Other schemes (file:, javascript:, …) are rejected.
    /// </summary>
    public static bool TryParse(string? text, bool assumeHttps, [NotNullWhen(true)] out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string candidate = text.Trim();
        if (assumeHttps && !candidate.Contains("://", StringComparison.Ordinal))
        {
            candidate = "https://" + candidate;
        }

        if (Uri.TryCreate(candidate, UriKind.Absolute, out Uri? parsed) &&
            (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps) &&
            parsed.Host.Length > 0)
        {
            uri = parsed;
            return true;
        }

        return false;
    }
}
