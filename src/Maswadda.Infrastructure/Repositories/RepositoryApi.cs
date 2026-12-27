using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Maswadda.Application.Calendar;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>A call that failed, in words for the user.</summary>
internal sealed class RepositoryException(RepositoryProblem problem, string message, DateTimeOffset? retryAt = null) : Exception(message)
{
    public RepositoryProblem Problem { get; } = problem;

    /// <summary>The service asks to be left alone until then.</summary>
    public DateTimeOffset? RetryAt { get; } = retryAt;
}

/// <summary>An answer, with what its headers say about the next part.</summary>
/// <param name="LastPage">The number of the last part, when there are more.</param>
internal sealed record RepositoryAnswer(JsonElement Json, bool HasNextLink, string? ContinuationToken, int? LastPage = null);

/// <summary>What is sent besides the address.</summary>
/// <param name="ChangesNothing">A question that a service takes by POST only.</param>
internal sealed record RepositoryBody(HttpMethod Method, string Json, bool ChangesNothing, string Type = "application/json");

/// <summary>
/// Opens every connection of the Repository and Account cards. It sends only over HTTPS to the hosts listed here and to the
/// one GitLab server that the user has typed in Settings, follows no redirect by itself, and refuses to send a token to a
/// server that only stores logs. Windows checks the certificate, and nothing here can turn that off.
/// </summary>
internal sealed class RepositoryWeb(HttpMessageHandler? handler, ISettingsService? settings) : IDisposable
{
    private static readonly string[] Hosts = ["api.github.com", "github.com", "dev.azure.com", "login.microsoftonline.com", "graph.microsoft.com", GitLabServers.Home];

    private readonly HttpClient _client = new(handler ?? new SocketsHttpHandler
    {
        AllowAutoRedirect = false, // followed by the caller, on the same host only
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = Timeout.InfiniteTimeSpan };

    public void Dispose() => _client.Dispose();

    public static HttpRequestMessage NewRequest(HttpMethod method, Uri address)
    {
        var request = new HttpRequestMessage(method, address);
        request.Headers.UserAgent.ParseAdd("Maswadda");
        return request;
    }

    /// <summary>Gives the answer as soon as its headers are there.</summary>
    public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Uri address = request.RequestUri!;
        bool isAllowed = address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort && address.UserInfo.Length == 0
            && (Hosts.Contains(address.Host, StringComparer.OrdinalIgnoreCase) || (settings is not null && GitLabServers.IsKnown(address.IdnHost, settings.Current)) || (request.Headers.Authorization is null && RepositoryApi.IsLogHost(address)));
        return isAllowed
            ? _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            : throw new InvalidOperationException($"Maswadda sends nothing to {address.Host}.");
    }
}

/// <summary>
/// The one place that talks to api.github.com, dev.azure.com, gitlab.com, graph.microsoft.com (Teams chats) and the user's own GitLab server. It sends GET, one
/// POST that only reads (the work item query of Azure DevOps), and changes for <see cref="IRepositoryControlPort"/> alone. A token goes to its own service's host and nowhere
/// else, also when an answer redirects. The token of a browser sign-in goes before a pasted one.
/// </summary>
public sealed partial class RepositoryApi : IDisposable
{
    private const int MaxAnswer = 16 * 1024 * 1024;
    private const int MaxRedirects = 3;
    private const int MaxReason = 300;
    private const string WiqlPath = "/_apis/wit/wiql";

    private static readonly TimeSpan CallTime = TimeSpan.FromSeconds(30);

    private readonly IRepositoryTokenStore _tokens;
    private readonly IDateTimeProvider _clock;
    private readonly IRepositoryTokenSource[] _signIns;
    private readonly RepositoryWeb _http;
    private readonly ISettingsService? _settings;

    /// <param name="settings">Holds the user's own GitLab server; without it there is none.</param>
    public RepositoryApi(IRepositoryTokenStore tokens, IDateTimeProvider clock, HttpMessageHandler? handler = null, IEnumerable<IRepositoryTokenSource>? signIns = null, ISettingsService? settings = null)
    {
        _settings = settings;
        _signIns = [.. signIns ?? []];
        _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _http = new RepositoryWeb(handler, settings);
    }

    /// <summary>Whether there is a sign-in or a token to send.</summary>
    internal async Task<bool> HasTokenAsync(RepositorySite site, CancellationToken ct) => (await TokenAsync(site, null, ct).ConfigureAwait(false)).Token is not null;

    public void Dispose() => _http.Dispose();

    /// <param name="path">From the root of the service's API, with every name in it escaped.</param>
    /// <param name="right">The right a token needs for this, as the service calls it.</param>
    internal Task<RepositoryAnswer> GetAsync(RepositorySite site, string path, string right, CancellationToken ct) =>
        SendAsync(site, path, right, null, ct);

    /// <summary>Changes something, once. A redirect is not followed, and no answer after it was sent is <see cref="RepositoryProblem.Unsure"/>.</summary>
    internal Task<RepositoryAnswer> ChangeAsync(RepositorySite site, HttpMethod method, string path, object body, string right, CancellationToken ct) =>
        SendAsync(site, path, right, new RepositoryBody(method, JsonSerializer.Serialize(body), ChangesNothing: false), ct);

    /// <summary>Makes or changes a work item. Azure DevOps takes a list of steps (JSON Patch) for it.</summary>
    internal Task<RepositoryAnswer> ChangeWorkItemAsync(HttpMethod method, string path, object steps, string right, CancellationToken ct) =>
        SendAsync(RepositoryService.AzureDevOps, path, right, new RepositoryBody(method, JsonSerializer.Serialize(steps), ChangesNothing: false, "application/json-patch+json"), ct);

    /// <summary>Asks Azure DevOps which work items match. The service takes this query by POST only; it changes nothing.</summary>
    internal Task<RepositoryAnswer> QueryWorkItemsAsync(string projectPath, string wiql, int top, string right, CancellationToken ct) =>
        SendAsync(RepositoryService.AzureDevOps, $"{projectPath}{WiqlPath}?$top={top}&api-version=7.1", right, new RepositoryBody(HttpMethod.Post, JsonSerializer.Serialize(new { query = wiql }), ChangesNothing: true), ct);

    /// <summary>Runs <paramref name="call"/> and turns every expected failure into a result.</summary>
    internal static async Task<RepositoryResult<T>> ResultOfAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return new RepositoryResult<T>(await call().ConfigureAwait(false));
        }
        catch (RepositoryException ex)
        {
            return new RepositoryResult<T>(default, ex.Problem, ex.Message) { RetryAt = ex.RetryAt };
        }
    }

    private async Task<(string? Token, bool IsSignIn)> TokenAsync(RepositorySite site, string? refused, CancellationToken ct)
    {
        CheckSite(site);
        foreach (IRepositoryTokenSource source in _signIns.Where(s => s.Service == site.Service))
        {
            if (await source.GetTokenAsync(site, refused, ct).ConfigureAwait(false) is { } token)
            {
                return (token, true);
            }
        }

        return (_tokens.GetToken(site), false);
    }

    /// <summary>A card can come from somebody else with the address of any server: only the user can make a server known.</summary>
    private void CheckSite(RepositorySite site)
    {
        if (site.Service == RepositoryService.GitLab && !GitLabServers.IsKnown(site.Server, _settings?.Current))
        {
            throw new RepositoryException(RepositoryProblem.NoAccess, $"{site.Server} is not your GitLab server, so nothing was sent to it. If you trust it, type it in Settings › Integrations › GitLab server.");
        }
    }

    private async Task<RepositoryAnswer> SendAsync(RepositorySite site, string path, string right, RepositoryBody? body, CancellationToken ct)
    {
        string name = site.Name;
        Uri root = RootOf(site);
        var address = new Uri(root, path);
        bool changes = body is { ChangesNothing: false };
        (string? token, bool isSignIn) = await TokenAsync(site, null, ct).ConfigureAwait(false);
        bool wasRenewed = false;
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

                using HttpRequestMessage request = Request(site.Service, address, token, isSignIn, body);
                using HttpResponseMessage response = await _http.SendAsync(request, time.Token).ConfigureAwait(false);
                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect
                    && body is null && i < MaxRedirects && response.Headers.Location is { } location && IsSameHost(new Uri(address, location), root))
                {
                    address = new Uri(address, location); // a renamed repository
                    continue;
                }

                if (response.StatusCode == HttpStatusCode.Unauthorized && isSignIn && !wasRenewed)
                {
                    // The service did nothing with it, so the same request can go once more with a renewed sign-in.
                    wasRenewed = true;
                    (token, isSignIn) = await TokenAsync(site, token, time.Token).ConfigureAwait(false);
                    if (!isSignIn)
                    {
                        // The user signed out meanwhile. Another account must not take over a request.
                        throw new RepositoryException(RepositoryProblem.TokenRefused, $"You signed out of {name} meanwhile. Nothing was done.");
                    }

                    continue;
                }

                if (changes)
                {
                    return await AnswerToChangeAsync(site, response, token is not null, isSignIn, right, time.Token).ConfigureAwait(false);
                }

                if (response.StatusCode == HttpStatusCode.NoContent)
                {
                    return new RepositoryAnswer(default, false, null);
                }

                if (response.StatusCode != HttpStatusCode.OK)
                {
                    throw Failure(site, response, token is not null, isSignIn, right);
                }

                if (response.Content.Headers.ContentType?.MediaType is not { } type || !type.EndsWith("json", StringComparison.OrdinalIgnoreCase))
                {
                    throw SignIn(site, token is not null, isSignIn); // Azure DevOps may answer with its sign-in page
                }

                using MemoryStream content = await ReadAsync(response, name, MaxAnswer, time.Token).ConfigureAwait(false);
                using JsonDocument json = await JsonDocument.ParseAsync(content, cancellationToken: time.Token).ConfigureAwait(false);
                string? links = Header(response, "Link");
                return new RepositoryAnswer(
                    json.RootElement.Clone(),
                    links?.Contains("rel=\"next\"", StringComparison.Ordinal) == true,
                    Header(response, "x-ms-continuationtoken"),
                    links is not null && LastPage().Match(links) is { Success: true } last && int.TryParse(last.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int page) ? page : null);
            }
        }
        catch (Exception ex) when (changes && !IsNotSent(ex) && (ex is HttpRequestException or IOException or OperationCanceledException))
        {
            throw new RepositoryException(RepositoryProblem.Unsure, NoAnswer(name));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RepositoryException(RepositoryProblem.Offline, $"{name} did not answer in time. Try again.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw Unreachable(name, ex);
        }
        catch (JsonException)
        {
            throw new RepositoryException(RepositoryProblem.Failed, $"{name} sent an answer that Maswadda can't read. Try again later.");
        }
    }

    private async Task<RepositoryAnswer> AnswerToChangeAsync(RepositorySite site, HttpResponseMessage response, bool hasToken, bool isSignIn, string right, CancellationToken ct)
    {
        string name = site.Name;
        int status = (int)response.StatusCode;
        if (status >= 500)
        {
            throw new RepositoryException(RepositoryProblem.Unsure, NoAnswer(name));
        }

        JsonElement json = default;
        try
        {
            using MemoryStream content = await ReadAsync(response, name, MaxAnswer, ct).ConfigureAwait(false);
            using JsonDocument document = await JsonDocument.ParseAsync(content, cancellationToken: ct).ConfigureAwait(false);
            json = document.RootElement.Clone();
        }
        catch (Exception ex) when (ex is JsonException or RepositoryException or IOException or HttpRequestException or OperationCanceledException)
        {
            // The status alone says whether it was done.
        }

        if (site.Service == RepositoryService.AzureDevOps && status is 203 or 302)
        {
            throw SignIn(site, hasToken, isSignIn); // its sign-in page: nothing was done
        }

        if (status is >= 200 and < 300)
        {
            return new RepositoryAnswer(json, false, null);
        }

        string reason = Reason(json.At("message")) is { Length: > 0 } message ? message : Reason(site.Service == RepositoryService.MicrosoftTeams ? json.At("error", "message") : json.At("error"));
        string detail = json.Each("errors").Select(e => e.ValueKind == JsonValueKind.String ? e.Line() : e.Line("message")).FirstOrDefault(m => m.Length > 0) ?? string.Empty;
        string says = string.Join(" ", new[] { reason, detail }.Where(t => t.Length > 0));
        says = says.Length == 0 ? string.Empty : $" {name} says: “{(says.Length <= MaxReason ? says : says[..MaxReason] + "…")}”";
        throw status switch
        {
            401 when site.Service == RepositoryService.GitLab => new RepositoryException(RepositoryProblem.NoAccess, $"{name} did not let your account do this. It may need another role in the project.{says}"),
            405 => new RepositoryException(RepositoryProblem.Conflict, $"{name} does not allow this now. The branch may be protected, need a review or a finished check, or not allow this way to merge.{says}"),
            409 or 412 => new RepositoryException(RepositoryProblem.Conflict, $"It changed on {name} meanwhile, or has a conflict. Read it again.{says}"),
            400 or 422 => new RepositoryException(RepositoryProblem.Conflict, $"{name} did not accept this.{says}"),
            >= 300 and < 400 => new RepositoryException(RepositoryProblem.Conflict, "The repository has moved. Put its new address on the card first."),
            _ => Failure(site, response, hasToken, isSignIn, right)
        };
    }

    /// <summary>GitLab gives a text, a list of texts, or lists of texts by field.</summary>
    private static string Reason(JsonElement json) => json.ValueKind switch
    {
        JsonValueKind.Array => json.EnumerateArray().Select(e => e.Line()).FirstOrDefault(t => t.Length > 0) ?? string.Empty,
        JsonValueKind.Object => json.EnumerateObject().Select(p => (p.Name, Text: Reason(p.Value))).Where(p => p.Text.Length > 0).Select(p => $"{RepositoryJson.Words(p.Name)} {p.Text}").FirstOrDefault() ?? string.Empty,
        _ => json.Line()
    };

    /// <summary>A certificate that Windows does not trust ends the connection before anything is sent.</summary>
    internal static RepositoryException Unreachable(string name, Exception ex) => new(RepositoryProblem.Offline, ex is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }
        ? $"No safe connection to {name}: Windows does not trust its certificate, or the certificate has ended. Nothing was sent. Ask the people who run the server."
        : $"{name} could not be reached. Check your internet connection and try again.");

    private static string NoAnswer(string name) => $"{name} did not answer, so this may have happened or not. Try again: Maswadda looks first and does not do it twice.";

    /// <summary>True when the connection was never made, so nothing was sent.</summary>
    private static bool IsNotSent(Exception ex) => ex is HttpRequestException
    {
        HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError
    };

    private static Uri RootOf(RepositorySite site) => new(site.Service switch
    {
        RepositoryService.GitHub => "https://api.github.com/",
        RepositoryService.GitLab => $"https://{site.Server}/api/v4/",
        RepositoryService.MicrosoftTeams => "https://graph.microsoft.com/v1.0/",
        _ => "https://dev.azure.com/"
    });

    [GeneratedRegex("[?&]page=([0-9]{1,8})[^>]*>; rel=\"last\"")]
    private static partial Regex LastPage();

    private static HttpRequestMessage Request(RepositoryService service, Uri address, string? token, bool isSignIn, RepositoryBody? body)
    {
        HttpRequestMessage request = RepositoryWeb.NewRequest(body?.Method ?? HttpMethod.Get, address);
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
            request.Headers.Authorization = service == RepositoryService.AzureDevOps && !isSignIn
                ? new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes($":{token}")))
                : new AuthenticationHeaderValue("Bearer", token);
        }

        if (body is not null)
        {
            request.Content = new StringContent(body.Json, Encoding.UTF8, body.Type);
        }

        return request;
    }

    private static bool IsSameHost(Uri address, Uri root) =>
        address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort && address.UserInfo.Length == 0 && string.Equals(address.Host, root.Host, StringComparison.OrdinalIgnoreCase);

    private RepositoryException Failure(RepositorySite site, HttpResponseMessage response, bool hasToken, bool isSignIn, string right)
    {
        string name = site.Name;
        bool isGitLab = site.Service == RepositoryService.GitLab;
        bool isAzure = site.Service == RepositoryService.AzureDevOps;
        int status = (int)response.StatusCode;
        return status switch
        {
            429 => RateLimit(name, response),
            403 when Header(response, "x-ratelimit-remaining") == "0" || response.Headers.RetryAfter is not null => RateLimit(name, response),
            401 or 203 or 301 or 302 or 307 => SignIn(site, hasToken, isSignIn),
            403 when site.Service == RepositoryService.MicrosoftTeams => new RepositoryException(RepositoryProblem.NoAccess, $"No access. You may not be in this chat any more, or your organization does not let Maswadda use \"{right}\". Its administrator can allow it."),
            404 when site.Service == RepositoryService.MicrosoftTeams => new RepositoryException(RepositoryProblem.NotFound, "Microsoft Teams did not find this chat for your account. It may belong to another account or organization."),
            403 when !hasToken => new RepositoryException(RepositoryProblem.NeedsToken, $"{name} does not show this without a token. Set one in Settings › Integrations."),
            403 when isGitLab => new RepositoryException(RepositoryProblem.NoAccess, $"No access. This needs the scope \"{right}\", and your account needs a role in the project that allows it. It may also be turned off for this project."),
            403 when isAzure && isSignIn => new RepositoryException(RepositoryProblem.NoAccess, $"No access. Your account needs a right like \"{right}\" in this project, and Maswadda's app needs the same permission at Microsoft."),
            403 when isSignIn => new RepositoryException(RepositoryProblem.NoAccess, $"No access. Maswadda's GitHub App needs the permission \"{right}\" for this repository, and your account needs the same right. Look at “Choose repositories” on an Account card."),
            403 => new RepositoryException(RepositoryProblem.NoAccess, $"No access. The token needs the right \"{right}\" for this repository, and an organization may have to approve the token first."),
            404 when (isGitLab && hasToken) || (isAzure && isSignIn) => new RepositoryException(RepositoryProblem.NotFound, $"{name} did not find this. Check the address, and that your account can open it in the browser."),
            404 when isSignIn => new RepositoryException(RepositoryProblem.NotFound, $"{name} did not find this. Check the address, and that Maswadda may see this repository: “Choose repositories” on an Account card."),
            404 => new RepositoryException(RepositoryProblem.NotFound, hasToken
                ? $"{name} did not find this. Check the address, and that the token covers this repository."
                : $"{name} did not find this. Check the address. If the repository is private, set a token in Settings › Integrations."),
            410 => new RepositoryException(RepositoryProblem.NotFound, $"{name} says this is gone, or turned off for this repository."),
            >= 500 => new RepositoryException(RepositoryProblem.Failed, $"{name} has a problem now (error {status}). Try again later.", RetryAfter(response)),
            _ => new RepositoryException(RepositoryProblem.Failed, $"{name} refused the request (error {status}).")
        };
    }

    private static RepositoryException SignIn(RepositorySite site, bool hasToken, bool isSignIn)
    {
        string name = site.Name;
        return site.Service == RepositoryService.MicrosoftTeams
            ? new RepositoryException(isSignIn ? RepositoryProblem.TokenRefused : RepositoryProblem.NeedsToken, isSignIn ? $"{name} did not accept your sign-in. Sign in again." : $"Sign in to {name} first.")
            : isSignIn
            ? new RepositoryException(RepositoryProblem.TokenRefused, $"{name} did not accept your sign-in{(site.Service == RepositoryService.AzureDevOps ? ". Your account may not belong to this organization, or the organization may not allow it" : string.Empty)}. Sign in again on an Account card.")
            : hasToken
            ? new RepositoryException(RepositoryProblem.TokenRefused, $"{name} did not accept the token. It may be expired, removed{(site.Service == RepositoryService.AzureDevOps ? " or made for another organization" : string.Empty)}. Set a new one in Settings › Integrations.")
            : new RepositoryException(RepositoryProblem.NeedsToken, $"{name} does not show this without a token. Set one in Settings › Integrations.");
    }

    private RepositoryException RateLimit(string name, HttpResponseMessage response)
    {
        DateTimeOffset? end = RetryAfter(response) ?? (
            long.TryParse(Header(response, "x-ratelimit-reset"), NumberStyles.None, CultureInfo.InvariantCulture, out long seconds) && seconds < 253_402_300_800
                ? DateTimeOffset.FromUnixTimeSeconds(seconds)
                : null);
        string when = end is { } at ? $"after {at.ToLocalTime().ToString("T", CultureInfo.CurrentCulture)}" : "in a few minutes";
        return new RepositoryException(RepositoryProblem.RateLimit, $"{name} allows no more requests for now. Try again {when}.", end);
    }

    private DateTimeOffset? RetryAfter(HttpResponseMessage response) => response.Headers.RetryAfter switch
    {
        { Delta: { } wait } => _clock.UtcNow + (wait < TimeSpan.FromDays(1) ? wait : TimeSpan.FromDays(1)),
        { Date: { } date } => date,
        _ => null
    };

    internal static async Task<MemoryStream> ReadAsync(HttpResponseMessage response, string name, int limit, CancellationToken ct)
    {
        var body = new MemoryStream();
        await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        byte[] part = new byte[81_920];
        int read;
        while ((read = await stream.ReadAsync(part, ct).ConfigureAwait(false)) > 0)
        {
            if (body.Length + read > limit)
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
