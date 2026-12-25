using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Maswadda.Application.Calendar;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>A call that failed, in words for the user.</summary>
internal sealed class RepositoryException(RepositoryProblem problem, string message) : Exception(message)
{
    public RepositoryProblem Problem { get; } = problem;
}

/// <summary>An answer, with what its headers say about the next part.</summary>
internal sealed record RepositoryAnswer(JsonElement Json, bool HasNextLink, string? ContinuationToken);

/// <summary>
/// The one place that talks to api.github.com and dev.azure.com. It sends GET only, and one POST: the work item query of
/// Azure DevOps, which only reads. A token goes to its own service's host and nowhere else, also when an answer redirects.
/// </summary>
public sealed class RepositoryApi : IDisposable
{
    private const int MaxAnswer = 16 * 1024 * 1024;
    private const int MaxRedirects = 3;
    private const string WiqlPath = "/_apis/wit/wiql";

    private static readonly TimeSpan CallTime = TimeSpan.FromSeconds(30);

    private readonly IRepositoryTokenStore _tokens;
    private readonly IDateTimeProvider _clock;
    private readonly HttpClient _http;

    public RepositoryApi(IRepositoryTokenStore tokens, IDateTimeProvider clock, HttpMessageHandler? handler = null)
    {
        _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false, // followed here, on the same host only
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        })
        { Timeout = Timeout.InfiniteTimeSpan };
    }

    public bool HasToken(RepositoryService service) => _tokens.GetToken(service) is not null;

    public void Dispose() => _http.Dispose();

    /// <param name="path">From the root of the service's API, with every name in it escaped.</param>
    /// <param name="right">The right a token needs for this, as the service calls it.</param>
    internal Task<RepositoryAnswer> GetAsync(RepositoryService service, string path, string right, CancellationToken ct) =>
        SendAsync(service, path, right, null, ct);

    /// <summary>Asks Azure DevOps which work items match. The service takes this query by POST only; it changes nothing.</summary>
    internal Task<RepositoryAnswer> QueryWorkItemsAsync(string projectPath, string wiql, int top, string right, CancellationToken ct) =>
        SendAsync(RepositoryService.AzureDevOps, $"{projectPath}{WiqlPath}?$top={top}&api-version=7.1", right, wiql, ct);

    /// <summary>Runs <paramref name="call"/> and turns every expected failure into a result.</summary>
    internal static async Task<RepositoryResult<T>> ResultOfAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return new RepositoryResult<T>(await call().ConfigureAwait(false));
        }
        catch (RepositoryException ex)
        {
            return new RepositoryResult<T>(default, ex.Problem, ex.Message);
        }
    }

    private async Task<RepositoryAnswer> SendAsync(RepositoryService service, string path, string right, string? wiql, CancellationToken ct)
    {
        string name = RepositoryAddress.NameOf(service);
        var root = new Uri(service == RepositoryService.GitHub ? "https://api.github.com/" : "https://dev.azure.com/");
        var address = new Uri(root, path);
        string? token = _tokens.GetToken(service);
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
        time.CancelAfter(CallTime);
        try
        {
            for (int i = 0; ; i++)
            {
                if (!IsSameHost(address, root))
                {
                    throw new RepositoryException(RepositoryProblem.Failed, $"{name} sent Maswadda to another server, which it does not follow.");
                }

                using HttpRequestMessage request = Request(service, address, token, wiql);
                using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, time.Token).ConfigureAwait(false);
                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect
                    && wiql is null && i < MaxRedirects && response.Headers.Location is { } location && IsSameHost(new Uri(address, location), root))
                {
                    address = new Uri(address, location); // GitHub does this for a renamed repository
                    continue;
                }

                if (response.StatusCode == HttpStatusCode.NoContent)
                {
                    return new RepositoryAnswer(default, false, null);
                }

                if (response.StatusCode != HttpStatusCode.OK)
                {
                    throw Failure(service, response, token is not null, right);
                }

                if (response.Content.Headers.ContentType?.MediaType is not { } type || !type.EndsWith("json", StringComparison.OrdinalIgnoreCase))
                {
                    throw SignIn(service, token is not null); // Azure DevOps may answer with its sign-in page
                }

                using MemoryStream body = await ReadAsync(response, name, time.Token).ConfigureAwait(false);
                using JsonDocument json = await JsonDocument.ParseAsync(body, cancellationToken: time.Token).ConfigureAwait(false);
                return new RepositoryAnswer(
                    json.RootElement.Clone(),
                    Header(response, "Link")?.Contains("rel=\"next\"", StringComparison.Ordinal) == true,
                    Header(response, "x-ms-continuationtoken"));
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RepositoryException(RepositoryProblem.Offline, $"{name} did not answer in time. Try again.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new RepositoryException(RepositoryProblem.Offline, $"{name} could not be reached. Check your internet connection and try again.");
        }
        catch (JsonException)
        {
            throw new RepositoryException(RepositoryProblem.Failed, $"{name} sent an answer that Maswadda can't read. Try again later.");
        }
    }

    private static HttpRequestMessage Request(RepositoryService service, Uri address, string? token, string? wiql)
    {
        var request = new HttpRequestMessage(wiql is null ? HttpMethod.Get : HttpMethod.Post, address);
        request.Headers.UserAgent.ParseAdd("Maswadda");
        if (service == RepositoryService.GitHub)
        {
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        }
        else
        {
            request.Headers.Accept.ParseAdd("application/json");
        }

        if (token is not null)
        {
            request.Headers.Authorization = service == RepositoryService.GitHub
                ? new AuthenticationHeaderValue("Bearer", token)
                : new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes($":{token}")));
        }

        if (wiql is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(new { query = wiql }), Encoding.UTF8, "application/json");
        }

        return request;
    }

    private static bool IsSameHost(Uri address, Uri root) =>
        address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort && address.UserInfo.Length == 0 && string.Equals(address.Host, root.Host, StringComparison.OrdinalIgnoreCase);

    private RepositoryException Failure(RepositoryService service, HttpResponseMessage response, bool hasToken, string right)
    {
        string name = RepositoryAddress.NameOf(service);
        int status = (int)response.StatusCode;
        return status switch
        {
            429 => RateLimit(name, response),
            403 when Header(response, "x-ratelimit-remaining") == "0" || response.Headers.RetryAfter is not null => RateLimit(name, response),
            401 or 203 or 301 or 302 or 307 => SignIn(service, hasToken),
            403 when !hasToken => new RepositoryException(RepositoryProblem.NeedsToken, $"{name} does not show this without a token. Set one in Settings › Integrations."),
            403 => new RepositoryException(RepositoryProblem.NoAccess, $"No access. The token needs the right \"{right}\" for this repository, and an organization may have to approve the token first."),
            404 => new RepositoryException(RepositoryProblem.NotFound, hasToken
                ? $"{name} did not find this. Check the address, and that the token covers this repository."
                : $"{name} did not find this. Check the address. If the repository is private, set a token in Settings › Integrations."),
            410 => new RepositoryException(RepositoryProblem.NotFound, $"{name} says this is gone, or turned off for this repository."),
            >= 500 => new RepositoryException(RepositoryProblem.Failed, $"{name} has a problem now (error {status}). Try again later."),
            _ => new RepositoryException(RepositoryProblem.Failed, $"{name} refused the request (error {status}).")
        };
    }

    private static RepositoryException SignIn(RepositoryService service, bool hasToken)
    {
        string name = RepositoryAddress.NameOf(service);
        return hasToken
            ? new RepositoryException(RepositoryProblem.TokenRefused, $"{name} did not accept the token. It may be expired, removed or made for another organization. Set a new one in Settings › Integrations.")
            : new RepositoryException(RepositoryProblem.NeedsToken, $"{name} does not show this without a token. Set one in Settings › Integrations.");
    }

    private RepositoryException RateLimit(string name, HttpResponseMessage response)
    {
        DateTimeOffset? end = response.Headers.RetryAfter switch
        {
            { Delta: { } wait } => _clock.UtcNow + wait,
            { Date: { } date } => date,
            _ => long.TryParse(Header(response, "x-ratelimit-reset"), NumberStyles.None, CultureInfo.InvariantCulture, out long seconds) && seconds < 253_402_300_800
                ? DateTimeOffset.FromUnixTimeSeconds(seconds)
                : null
        };
        string when = end is { } at ? $"after {at.ToLocalTime().ToString("T", CultureInfo.CurrentCulture)}" : "in a few minutes";
        return new RepositoryException(RepositoryProblem.RateLimit, $"{name} allows no more requests for now. Try again {when}.");
    }

    private static async Task<MemoryStream> ReadAsync(HttpResponseMessage response, string name, CancellationToken ct)
    {
        var body = new MemoryStream();
        await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        byte[] part = new byte[81_920];
        int read;
        while ((read = await stream.ReadAsync(part, ct).ConfigureAwait(false)) > 0)
        {
            if (body.Length + read > MaxAnswer)
            {
                throw new RepositoryException(RepositoryProblem.Failed, $"{name} sent more than Maswadda reads at once.");
            }

            body.Write(part, 0, read);
        }

        body.Position = 0;
        return body;
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out IEnumerable<string>? values) ? string.Join(',', values) : null;
}

/// <summary>Reads the parts of an answer that the card shows. What is missing or of another kind is empty.</summary>
internal static class RepositoryJson
{
    public const int MaxText = 20_000;
    private const int MaxLine = 500;

    public static JsonElement At(this JsonElement json, params ReadOnlySpan<string> path)
    {
        foreach (string name in path)
        {
            if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty(name, out json))
            {
                return default;
            }
        }

        return json;
    }

    /// <summary>One cleaned line.</summary>
    public static string Line(this JsonElement json, params ReadOnlySpan<string> path) => OutsideText.Clean(json.At(path).Raw(), MaxLine);

    /// <summary>Text with its line breaks, not cleaned yet.</summary>
    public static string Raw(this JsonElement json) => json.ValueKind switch
    {
        JsonValueKind.String => json.GetString() ?? string.Empty,
        JsonValueKind.Number => json.GetRawText(),
        _ => string.Empty
    };

    public static bool IsTrue(this JsonElement json, string name) => json.At(name).ValueKind == JsonValueKind.True;

    public static DateTimeOffset? Date(this JsonElement json, params ReadOnlySpan<string> path) =>
        DateTimeOffset.TryParse(json.At(path).Raw(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset date) ? date : null;

    public static IEnumerable<JsonElement> Each(this JsonElement json, params ReadOnlySpan<string> path)
    {
        JsonElement list = json.At(path);
        return list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];
    }

    /// <summary>"in_progress" and "inProgress" as "In progress".</summary>
    public static string Words(string value)
    {
        var words = new StringBuilder();
        foreach (char c in value)
        {
            if (words.Length == 0)
            {
                words.Append(char.ToUpperInvariant(c));
            }
            else if (char.IsUpper(c))
            {
                words.Append(' ').Append(char.ToLowerInvariant(c));
            }
            else
            {
                words.Append(c == '_' ? ' ' : c);
            }
        }

        return words.ToString();
    }

    public static (string Text, bool IsCut) Text(string raw)
    {
        string text = OutsideText.Clean(raw, MaxText + 1, keepLines: true);
        return text.Length <= MaxText ? (text, false) : (text[..(char.IsHighSurrogate(text[MaxText - 1]) ? MaxText - 1 : MaxText)], true);
    }

    /// <summary>Reads checks that the details can do without: a missing right or an old build must not hide the rest.</summary>
    public static async Task<string> TryAsync(Func<Task> read)
    {
        try
        {
            await read().ConfigureAwait(false);
            return string.Empty;
        }
        catch (RepositoryException ex)
        {
            return ex.Message;
        }
    }
}
