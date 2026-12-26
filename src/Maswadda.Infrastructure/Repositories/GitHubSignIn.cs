using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>Gives the token of a browser sign-in. One per service; a service without one uses its pasted token.</summary>
public interface IRepositoryTokenSource
{
    RepositoryService Service { get; }

    /// <summary>
    /// The token to send, renewed first when it is about to end; null when the user is not signed in this way.
    /// </summary>
    /// <param name="refused">A token the service has just refused: it is renewed once.</param>
    /// <exception cref="Exception">A <c>RepositoryException</c> when the user has to sign in again, or the service can't be reached.</exception>
    Task<string?> GetTokenAsync(string? refused, CancellationToken ct);
}

/// <summary>
/// The device flow of a GitHub App (docs.github.com, "Generating a user access token for a GitHub App"). It needs no secret of
/// the app. A code and a token go only to github.com and api.github.com, over HTTPS, and no redirect is followed.
/// </summary>
public sealed class GitHubSignIn : IRepositorySignIn, IRepositoryTokenSource, IDisposable
{
    private const string DeviceGrant = "urn:ietf:params:oauth:grant-type:device_code";
    private const string Again = "Your GitHub sign-in has ended. Sign in again on an Account card.";
    private const int MaxAnswer = 256 * 1024;

    private static readonly Uri CodeRequest = new("https://github.com/login/device/code");
    private static readonly Uri TokenRequest = new("https://github.com/login/oauth/access_token");
    private static readonly Uri UserRequest = new("https://api.github.com/user");
    private static readonly TimeSpan CallTime = TimeSpan.FromSeconds(30);

    /// <summary>A token that ends within this time is renewed first, so it does not end on the way.</summary>
    private static readonly TimeSpan Early = TimeSpan.FromMinutes(5);

    /// <summary>Held while the sign-in is read or saved, so never taken on the window's thread.</summary>
    private readonly Lock _gate = new();
    private readonly Lock _signInGate = new();
    private readonly RepositorySignInStore _store;
    private readonly ISettingsService _settings;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<GitHubSignIn> _logger;
    private readonly HttpClient _http;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Lazy<Task> _loading;
    private RepositorySession? _session;
    private Task<string>? _renewing;
    private CancellationTokenSource? _signingIn;
    private volatile RepositorySignInState _state;
    private bool _isLoaded;

    /// <param name="delay">Waits between two questions; tests replace it.</param>
    public GitHubSignIn(
        RepositorySignInStore store, ISettingsService settings, IDateTimeProvider clock, ILogger<GitHubSignIn> logger,
        HttpMessageHandler? handler = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _store = store;
        _settings = settings;
        _clock = clock;
        _logger = logger;
        _http = new HttpClient(handler ?? RepositoryApi.NewHandler()) { Timeout = Timeout.InfiniteTimeSpan };
        _delay = delay ?? Task.Delay;
        _loading = new Lazy<Task>(() => Task.Run(Load));
        _state = Resting(null);
        _settings.SettingsChanged += OnSettingsChanged;
    }

    public event Action? Changed;

    public RepositoryService Service => RepositoryService.GitHub;

    public RepositorySignInState State => _state;

    public string CodeAddress => "https://github.com/login/device";

    public string RevokeAddress => "https://github.com/settings/apps/authorizations";

    public string ChooseRepositoriesAddress => GitHubAppRegistration.AppNameOf(_settings.Current) is { } name
        ? $"https://github.com/apps/{name}/installations/new"
        : "https://github.com/settings/installations";

    public void Dispose()
    {
        _settings.SettingsChanged -= OnSettingsChanged;
        Cancel();
        _http.Dispose();
    }

    public Task LoadAsync() => _loading.Value;

    public async Task SignInAsync()
    {
        await LoadAsync().ConfigureAwait(false);
        if (GitHubAppRegistration.ClientIdOf(_settings.Current) is not { } clientId)
        {
            Rest(string.Empty);
            return;
        }

        using var cancel = new CancellationTokenSource();
        lock (_signInGate)
        {
            if (_signingIn is not null)
            {
                return; // another card has started it, and shows the same code
            }

            _signingIn = cancel;
        }

        string problem = string.Empty;
        try
        {
            Show(new RepositorySignInState(RepositorySignInStatus.Starting, _state.Account));
            problem = await SignInAsync(clientId, cancel.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
        catch (RepositoryException ex)
        {
            problem = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("The GitHub sign-in could not be saved ({Reason}).", ex.GetType().Name);
            problem = "The sign-in could not be saved on this PC. Try again.";
        }
        finally
        {
            lock (_signInGate)
            {
                _signingIn = null;
            }

            Rest(problem);
        }
    }

    public void Cancel()
    {
        lock (_signInGate)
        {
            _signingIn?.Cancel();
        }
    }

    public async Task SignOutAsync()
    {
        await LoadAsync().ConfigureAwait(false);
        Cancel();
        await Task.Run(() =>
        {
            lock (_gate)
            {
                _store.Save(Service, null);
                _session = null;
            }
        }).ConfigureAwait(false);
        Rest(string.Empty);
    }

    public async Task<string?> GetTokenAsync(string? refused, CancellationToken ct)
    {
        await LoadAsync().WaitAsync(ct).ConfigureAwait(false);
        Task<string> renewing;
        lock (_gate)
        {
            if (_session is not { } session)
            {
                return null;
            }

            if (session.AccessToken is not { } token)
            {
                throw new RepositoryException(RepositoryProblem.TokenRefused, Again);
            }

            bool isRefused = refused is not null && refused == token;
            if (!isRefused && !(session.AccessEnds - Early <= _clock.UtcNow))
            {
                return token;
            }

            // One at a time for the whole app: a refresh token works once. It does not end with the card that asked.
            renewing = _renewing ??= Task.Run(() => RenewAsync(session), CancellationToken.None);
        }

        return await renewing.WaitAsync(ct).ConfigureAwait(false);
    }

    private async Task<string> RenewAsync(RepositorySession session)
    {
        try
        {
            if (session.RefreshToken is not { } refresh || session.RefreshEnds <= _clock.UtcNow)
            {
                throw End(session);
            }

            JsonElement answer = await AskAsync(
                HttpMethod.Post, TokenRequest, [new("client_id", session.ClientId), new("grant_type", "refresh_token"), new("refresh_token", refresh)], null, CancellationToken.None).ConfigureAwait(false);
            if (SessionOf(answer, session.ClientId, session.Account) is not { } renewed)
            {
                _logger.LogInformation("GitHub did not renew the sign-in; the user has to sign in again.");
                throw End(session);
            }

            try
            {
                // Saved before it is used: GitHub has already ended the old pair.
                return Replace(session, renewed) ? renewed.AccessToken! : throw new RepositoryException(RepositoryProblem.TokenRefused, "The GitHub account was changed meanwhile. Try again.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("The renewed GitHub sign-in could not be saved ({Reason}).", ex.GetType().Name);
                throw End(session);
            }
        }
        finally
        {
            lock (_gate)
            {
                _renewing = null;
            }
        }
    }

    /// <summary>Keeps only the name, so that nothing tries this sign-in again.</summary>
    private RepositoryException End(RepositorySession session)
    {
        var ended = new RepositorySession { ClientId = session.ClientId, Account = session.Account };
        try
        {
            Replace(session, ended);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lock (_gate)
            {
                _session = ReferenceEquals(_session, session) ? ended : _session;
            }
        }

        Rest(string.Empty);
        return new RepositoryException(RepositoryProblem.TokenRefused, Again);
    }

    /// <summary>Saves <paramref name="next"/> when <paramref name="expected"/> is still the sign-in: the user may have signed out or changed the account.</summary>
    private bool Replace(RepositorySession expected, RepositorySession next)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_session, expected))
            {
                return false;
            }

            _store.Save(Service, next);
            _session = next;
            return true;
        }
    }

    /// <returns>What went wrong, or nothing.</returns>
    private async Task<string> SignInAsync(string clientId, CancellationToken ct)
    {
        JsonElement start = await AskAsync(HttpMethod.Post, CodeRequest, [new("client_id", clientId)], null, ct).ConfigureAwait(false);
        string device = start.At("device_code").Raw();
        string code = start.Line("user_code");
        if (device.Length is 0 or > 500 || code.Length is 0 or > 20 || !code.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            return start.Line("error") switch
            {
                "device_flow_disabled" => "The GitHub App does not allow this way to sign in yet: turn on “Enable Device Flow” in its settings on GitHub.",
                "incorrect_client_credentials" or "Not Found" => "GitHub does not know the client ID of the app. Check it in Settings › Integrations.",
                _ => "GitHub gave no code. Check the client ID in Settings › Integrations, or try again later."
            };
        }

        DateTimeOffset ends = _clock.UtcNow + TimeSpan.FromSeconds(Seconds(start, "expires_in", 900, 60, 3600));
        int interval = Seconds(start, "interval", 5, 5, 60);
        Show(new RepositorySignInState(RepositorySignInStatus.Waiting, _state.Account, code));
        while (true)
        {
            await _delay(TimeSpan.FromSeconds(interval), ct).ConfigureAwait(false);
            if (_clock.UtcNow >= ends)
            {
                return "The code has expired. Sign in again to get a new one.";
            }

            JsonElement answer;
            try
            {
                answer = await AskAsync(HttpMethod.Post, TokenRequest, [new("client_id", clientId), new("device_code", device), new("grant_type", DeviceGrant)], null, ct).ConfigureAwait(false);
            }
            catch (RepositoryException ex) when (ex.Problem is RepositoryProblem.Offline or RepositoryProblem.RateLimit)
            {
                interval = Math.Min(interval + 5, 60); // the user may still be typing the code: go on, but slower
                continue;
            }

            switch (answer.Line("error"))
            {
                case "authorization_pending":
                    continue;
                case "slow_down":
                    interval = Math.Max(interval + 5, Seconds(answer, "interval", 0, 0, 300));
                    continue;
                case "expired_token":
                    return "The code has expired. Sign in again to get a new one.";
                case "access_denied":
                    return "The sign-in was cancelled on GitHub.";
                case { Length: > 0 }:
                    return "GitHub refused the sign-in. Try again with a new code.";
            }

            if (SessionOf(answer, clientId, string.Empty) is not { } session)
            {
                return "GitHub sent an answer that Maswadda can't read. Try again later.";
            }

            session = session with { Account = await NameOfAsync(session.AccessToken!, ct).ConfigureAwait(false) };
            await Task.Run(
                () =>
                {
                    lock (_gate)
                    {
                        ct.ThrowIfCancellationRequested();
                        _store.Save(Service, session);
                        _session = session;
                    }
                },
                ct).ConfigureAwait(false);
            return string.Empty;
        }
    }

    /// <summary>The name of the account, for the card. The sign-in works without it.</summary>
    private async Task<string> NameOfAsync(string token, CancellationToken ct)
    {
        try
        {
            return (await AskAsync(HttpMethod.Get, UserRequest, null, token, ct).ConfigureAwait(false)).Line("login");
        }
        catch (RepositoryException)
        {
            return string.Empty;
        }
    }

    private RepositorySession? SessionOf(JsonElement answer, string clientId, string account)
    {
        string access = answer.At("access_token").Raw();
        string refresh = answer.At("refresh_token").Raw();
        if (!RepositoryTokenStore.IsToken(access) || (refresh.Length > 0 && !RepositoryTokenStore.IsToken(refresh)))
        {
            return null;
        }

        return new RepositorySession
        {
            ClientId = clientId,
            Account = account,
            AccessToken = access,
            AccessEnds = EndOf("expires_in"),
            RefreshToken = refresh.Length > 0 ? refresh : null,
            RefreshEnds = EndOf("refresh_token_expires_in")
        };

        DateTimeOffset? EndOf(string name) => Seconds(answer, name, 0, 0, 366 * 86_400) is > 0 and var seconds ? _clock.UtcNow.AddSeconds(seconds) : null;
    }

    private static int Seconds(JsonElement json, string name, int without, int min, int max) =>
        int.TryParse(json.At(name).Raw(), out int seconds) ? Math.Clamp(seconds, min, max) : without;

    /// <summary>GitHub answers this with status 200 also when it says no; the reason is in "error".</summary>
    private async Task<JsonElement> AskAsync(HttpMethod method, Uri address, KeyValuePair<string, string>[]? form, string? token, CancellationToken ct)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
        time.CancelAfter(CallTime);
        try
        {
            using var request = new HttpRequestMessage(method, address) { Content = form is null ? null : new FormUrlEncodedContent(form) };
            request.Headers.UserAgent.ParseAdd("Maswadda");
            request.Headers.Accept.ParseAdd("application/json");
            if (token is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, time.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new RepositoryException(RepositoryProblem.RateLimit, "GitHub allows no more requests for now. Try again in a few minutes.");
            }

            if ((int)response.StatusCode >= 500)
            {
                throw new RepositoryException(RepositoryProblem.Offline, $"GitHub has a problem now (error {(int)response.StatusCode}). Try again later.");
            }

            if ((int)response.StatusCode is >= 300 and < 400)
            {
                throw new RepositoryException(RepositoryProblem.Failed, "GitHub sent Maswadda to another address, which it does not follow.");
            }

            using MemoryStream body = await RepositoryApi.ReadAsync(response, "GitHub", MaxAnswer, time.Token).ConfigureAwait(false);
            using JsonDocument json = await JsonDocument.ParseAsync(body, cancellationToken: time.Token).ConfigureAwait(false);
            return json.RootElement.Clone();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RepositoryException(RepositoryProblem.Offline, "GitHub did not answer in time. Try again.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new RepositoryException(RepositoryProblem.Offline, "GitHub could not be reached. Check your internet connection and try again.");
        }
        catch (JsonException)
        {
            throw new RepositoryException(RepositoryProblem.Failed, "GitHub sent an answer that Maswadda can't read. Try again later.");
        }
    }

    private void Load()
    {
        lock (_gate)
        {
            _session = _store.Load(Service);
            _isLoaded = true;
        }

        Rest(string.Empty);
    }

    /// <summary>Shows the state while nothing is asked.</summary>
    private void Rest(string message)
    {
        lock (_signInGate)
        {
            if (_signingIn is not null)
            {
                return;
            }

            _state = Resting(Volatile.Read(ref _session)) with { Message = message };
        }

        Changed?.Invoke();
    }

    private RepositorySignInState Resting(RepositorySession? session) => session switch
    {
        { AccessToken: null } => new(RepositorySignInStatus.SignInAgain, session.Account),
        not null => new(RepositorySignInStatus.SignedIn, session.Account),
        _ => new(GitHubAppRegistration.ClientIdOf(_settings.Current) is null ? RepositorySignInStatus.NotSetUp : RepositorySignInStatus.SignedOut)
    };

    private void Show(RepositorySignInState state)
    {
        _state = state;
        Changed?.Invoke();
    }

    /// <summary>The client ID may have been typed.</summary>
    private void OnSettingsChanged(AppSettings settings)
    {
        if (_isLoaded && _state.Status is RepositorySignInStatus.NotSetUp or RepositorySignInStatus.SignedOut)
        {
            Rest(string.Empty);
        }
    }
}
