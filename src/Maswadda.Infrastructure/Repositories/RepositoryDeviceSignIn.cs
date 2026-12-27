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
    /// The token to send to <paramref name="site"/>, renewed first when it is about to end; null when the user is not signed
    /// in there in this way.
    /// </summary>
    /// <param name="refused">A token the service has just refused: it is renewed once.</param>
    /// <exception cref="Exception">A <c>RepositoryException</c> when the user has to sign in again, or the service can't be reached.</exception>
    Task<string?> GetTokenAsync(RepositorySite site, string? refused, CancellationToken ct);
}

/// <summary>The addresses of one site for signing in, all on its own hosts.</summary>
/// <param name="Code">Gives a code.</param>
/// <param name="Token">Gives a token for the code, and a new one for an old one.</param>
/// <param name="User">Says whose token it is, in the field <paramref name="UserName"/>; null when the answer with the token says it.</param>
/// <param name="CodePage">Where the user types the code.</param>
/// <param name="RevokePage">Where the user takes Maswadda's right away.</param>
/// <param name="Scope">What is asked for; null when the app's registration says it.</param>
/// <param name="Revoke">Ends a token without a secret; null when the service can't.</param>
/// <param name="Tenant">The part of the service that signs in; a sign-in keeps it and is renewed there.</param>
public sealed record DeviceAddresses(
    Uri Code, Uri Token, Uri? User, string UserName, string CodePage, string RevokePage, string? Scope = null, Uri? Revoke = null, string Tenant = "");

/// <summary>
/// The device flow (RFC 8628), the same for every service. It needs no secret of the app. A code and a token go only to the
/// site they belong to, over HTTPS, and no redirect is followed. A service adds its addresses and its words.
/// </summary>
public abstract class RepositoryDeviceSignIn : IRepositorySignIn, IRepositoryTokenSource, IDisposable
{
    private const string DeviceGrant = "urn:ietf:params:oauth:grant-type:device_code";
    private const int MaxAnswer = 256 * 1024;
    private const int MaxDeviceCode = 4_000;

    /// <summary>Microsoft's tokens are much longer than the pasted ones.</summary>
    private const int MaxToken = 16_000;

    private static readonly TimeSpan CallTime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RevokeTime = TimeSpan.FromSeconds(10);

    /// <summary>A token that ends within this time is renewed first, so it does not end on the way.</summary>
    private static readonly TimeSpan Early = TimeSpan.FromMinutes(5);

    /// <summary>Held while the sign-in is read or saved, so never taken on the window's thread.</summary>
    private readonly Lock _gate = new();
    private readonly Lock _signInGate = new();
    private readonly RepositorySignInStore _store;
    private readonly ISettingsService _settings;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger _logger;
    private readonly RepositoryWeb _http;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private volatile Lazy<Task> _loading;
    private RepositorySession? _session;
    private (RepositorySession Of, Task<string> Task)? _renewing;
    private RepositorySite? _loadedSite;
    private CancellationTokenSource? _signingIn;
    private volatile RepositorySignInState _state;
    private bool _isLoaded;

    /// <param name="delay">Waits between two questions; tests replace it.</param>
    protected RepositoryDeviceSignIn(
        RepositorySignInStore store, ISettingsService settings, IDateTimeProvider clock, ILogger logger, HttpMessageHandler? handler, Func<TimeSpan, CancellationToken, Task>? delay)
    {
        _store = store;
        _settings = settings;
        _clock = clock;
        _logger = logger;
        _http = new RepositoryWeb(handler, settings);
        _delay = delay ?? Task.Delay;
        _loading = new Lazy<Task>(() => Task.Run(Load));
        _state = new RepositorySignInState(RepositorySignInStatus.SignedOut);
        _settings.SettingsChanged += OnSettingsChanged;
    }

    public event Action? Changed;

    public abstract RepositoryService Service { get; }

    public RepositorySite? Site => SiteIn(_settings.Current);

    public RepositorySignInState State => _state;

    public string CodeAddress => Site is { } site ? AddressesOf(site).CodePage : string.Empty;

    public string RevokeAddress => Site is { } site ? AddressesOf(site).RevokePage : string.Empty;

    public virtual string? ChooseRepositoriesAddress => null;

    protected AppSettings Settings => _settings.Current;

    /// <summary>Where the user signs in.</summary>
    protected virtual string CardName => "an Account card";

    /// <summary>Said when the server has no such way to sign in; null when every server has it.</summary>
    protected virtual string? NoDeviceFlow => null;

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        _settings.SettingsChanged -= OnSettingsChanged;
        Cancel();
        _http.Dispose();
    }

    public Task LoadAsync() => _loading.Value;

    public async Task SignInAsync()
    {
        await LoadAsync().ConfigureAwait(false);
        if (Site is not { } site || ClientIdIn(_settings.Current, site) is not { } clientId)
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
            problem = await SignInAsync(site, clientId, cancel.Token).ConfigureAwait(false);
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
            _logger.LogWarning("The {Service} sign-in could not be saved ({Reason}).", Service, ex.GetType().Name);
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

    public async Task<bool> SignOutAsync()
    {
        await LoadAsync().ConfigureAwait(false);
        Cancel();
        RepositorySession? session = null;
        await Task.Run(() =>
        {
            lock (_gate)
            {
                session = _session;
                if (_loadedSite is { } site)
                {
                    _store.Save(site, null);
                }

                _session = null;
            }
        }).ConfigureAwait(false);
        Rest(string.Empty);
        return session is not null && await RevokeAsync(session).ConfigureAwait(false);
    }

    protected abstract RepositorySite? SiteIn(AppSettings settings);

    protected abstract string? ClientIdIn(AppSettings settings, RepositorySite site);

    protected abstract DeviceAddresses AddressesOf(RepositorySite site);

    /// <summary>Why the service gave no code, from its short word for the error.</summary>
    protected abstract string NoCode(RepositorySite site, string error);

    /// <summary>The service's word for what went wrong, for <see cref="NoCode"/> and <see cref="Refusal"/>.</summary>
    protected virtual string ErrorOf(JsonElement answer) => answer.Line("error");

    /// <summary>Why the service gave no token after the user typed the code; null when its word says nothing more.</summary>
    protected virtual string? Refusal(RepositorySite site, string error) => null;

    /// <summary>The name of the account, when the answer with the token has it.</summary>
    protected virtual string AccountIn(JsonElement answer) => string.Empty;

    /// <summary>Where a sign-in is renewed, and with what besides its token.</summary>
    protected virtual (Uri Address, KeyValuePair<string, string>[] More) RenewalOf(RepositorySession session) => (AddressesOf(SiteOf(session)).Token, []);

    public async Task<string?> GetTokenAsync(RepositorySite site, string? refused, CancellationToken ct)
    {
        if (site.Service != Service)
        {
            return null;
        }

        await LoadAsync().WaitAsync(ct).ConfigureAwait(false);
        Task<string> renewing;
        lock (_gate)
        {
            if (_session is not { } session || SiteOf(session) != site)
            {
                return null;
            }

            if (session.AccessToken is not { } token)
            {
                throw new RepositoryException(RepositoryProblem.TokenRefused, Again(session));
            }

            bool isRefused = refused is not null && refused == token;
            if (!isRefused && !(session.AccessEnds - Early <= _clock.UtcNow))
            {
                return token;
            }

            // One at a time for the whole app: a refresh token works once. It does not end with the card that asked.
            if (_renewing is not { } running || !ReferenceEquals(running.Of, session))
            {
                running = (session, Task.Run(() => RenewAsync(session), CancellationToken.None));
                _renewing = running;
            }

            renewing = running.Task;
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

            (Uri address, KeyValuePair<string, string>[] more) = RenewalOf(session);
            JsonElement answer = await AskAsync(
                HttpMethod.Post, SiteOf(session), address, [new("client_id", session.ClientId), new("grant_type", "refresh_token"), new("refresh_token", refresh), .. more], null, CancellationToken.None).ConfigureAwait(false);
            if (SessionOf(answer, session) is not { } renewed)
            {
                _logger.LogInformation("{Service} did not renew the sign-in; the user has to sign in again.", Service);
                throw End(session);
            }

            try
            {
                // Saved before it is used: the service has already ended the old pair.
                if (Replace(session, renewed))
                {
                    return renewed.AccessToken!;
                }

                await RevokeAsync(renewed).ConfigureAwait(false); // the user has signed out of what was just renewed
                throw new RepositoryException(RepositoryProblem.TokenRefused, $"The {SiteOf(session).Name} account was changed meanwhile. Try again.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("The renewed {Service} sign-in could not be saved ({Reason}).", Service, ex.GetType().Name);
                throw End(session);
            }
        }
        finally
        {
            lock (_gate)
            {
                _renewing = _renewing is { } running && ReferenceEquals(running.Of, session) ? null : _renewing;
            }
        }
    }

    /// <summary>Keeps only the name, so that nothing tries this sign-in again.</summary>
    private RepositoryException End(RepositorySession session)
    {
        var ended = new RepositorySession { Server = session.Server, ClientId = session.ClientId, Tenant = session.Tenant, Account = session.Account };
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
        return new RepositoryException(RepositoryProblem.TokenRefused, Again(session));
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

            _store.Save(SiteOf(expected), next);
            _session = next;
            return true;
        }
    }

    /// <summary>Ends the sign-in at the service too, where that works without a secret. Ending one token of a pair ends both.</summary>
    private async Task<bool> RevokeAsync(RepositorySession session)
    {
        RepositorySite site = SiteOf(session);
        if (AddressesOf(site).Revoke is not { } address || (session.RefreshToken ?? session.AccessToken) is not { } token)
        {
            return false;
        }

        using var time = new CancellationTokenSource(RevokeTime);
        try
        {
            JsonElement answer = await AskAsync(HttpMethod.Post, site, address, [new("client_id", session.ClientId), new("token", token)], null, time.Token).ConfigureAwait(false);
            return answer.ValueKind == JsonValueKind.Object && answer.Line("error").Length == 0;
        }
        catch (Exception ex) when (ex is RepositoryException or OperationCanceledException)
        {
            return false; // the user is told to do it on the service's page
        }
    }

    private RepositorySite SiteOf(RepositorySession session) => new(Service, session.Server);

    private string Again(RepositorySession session) => $"Your {SiteOf(session).Name} sign-in has ended. Sign in again on {CardName}.";

    /// <returns>What went wrong, or nothing.</returns>
    private async Task<string> SignInAsync(RepositorySite site, string clientId, CancellationToken ct)
    {
        (string name, DeviceAddresses at) = (site.Name, AddressesOf(site));
        JsonElement start;
        try
        {
            start = await AskAsync(HttpMethod.Post, site, at.Code, at.Scope is { } scope ? [new("client_id", clientId), new("scope", scope)] : [new("client_id", clientId)], null, ct).ConfigureAwait(false);
        }
        catch (RepositoryException ex) when (ex.Problem == RepositoryProblem.NotFound && NoDeviceFlow is not null)
        {
            return NoDeviceFlow;
        }

        string device = start.At("device_code").Raw();
        string code = start.Line("user_code");
        if (device.Length is 0 or > MaxDeviceCode || code.Length is 0 or > 20 || !code.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            return NoCode(site, ErrorOf(start));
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
                answer = await AskAsync(HttpMethod.Post, site, at.Token, [new("client_id", clientId), new("device_code", device), new("grant_type", DeviceGrant)], null, ct).ConfigureAwait(false);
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
                case { Length: > 0 } error:
                    return Refusal(site, ErrorOf(answer))
                        ?? (error is "access_denied" or "authorization_declined" ? $"The sign-in was cancelled on {name}." : $"{name} refused the sign-in. Try again with a new code.");
            }

            if (SessionOf(answer, new RepositorySession { Server = site.Server, ClientId = clientId, Tenant = at.Tenant }) is not { } session)
            {
                return $"{name} sent an answer that Maswadda can't read. Try again later.";
            }

            session = session with { Account = at.User is { } user ? await NameOfAsync(site, user, at.UserName, session.AccessToken!, ct).ConfigureAwait(false) : AccountIn(answer) };
            await Task.Run(
                () =>
                {
                    lock (_gate)
                    {
                        ct.ThrowIfCancellationRequested();
                        _store.Save(site, session);
                        _session = session;
                    }
                },
                ct).ConfigureAwait(false);
            return string.Empty;
        }
    }

    /// <summary>The name of the account, for the card. The sign-in works without it.</summary>
    private async Task<string> NameOfAsync(RepositorySite site, Uri user, string field, string token, CancellationToken ct)
    {
        try
        {
            return (await AskAsync(HttpMethod.Get, site, user, null, token, ct).ConfigureAwait(false)).Line(field);
        }
        catch (RepositoryException)
        {
            return string.Empty;
        }
    }

    private RepositorySession? SessionOf(JsonElement answer, RepositorySession before)
    {
        string access = answer.At("access_token").Raw();
        string refresh = answer.At("refresh_token").Raw();
        if (!RepositoryTokenStore.IsToken(access, MaxToken) || (refresh.Length > 0 && !RepositoryTokenStore.IsToken(refresh, MaxToken)))
        {
            return null;
        }

        return before with
        {
            AccessToken = access,
            AccessEnds = EndOf("expires_in"),
            RefreshToken = refresh.Length > 0 ? refresh : null,
            RefreshEnds = EndOf("refresh_token_expires_in")
        };

        DateTimeOffset? EndOf(string name) => Seconds(answer, name, 0, 0, 366 * 86_400) is > 0 and var seconds ? _clock.UtcNow.AddSeconds(seconds) : null;
    }

    private static int Seconds(JsonElement json, string name, int without, int min, int max) =>
        int.TryParse(json.At(name).Raw(), out int seconds) ? Math.Clamp(seconds, min, max) : without;

    /// <summary>GitHub says no with status 200, GitLab with 400 or 401; the reason is always in "error".</summary>
    private async Task<JsonElement> AskAsync(HttpMethod method, RepositorySite site, Uri address, KeyValuePair<string, string>[]? form, string? token, CancellationToken ct)
    {
        string name = site.Name;
        int status = 0;
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
        time.CancelAfter(CallTime);
        try
        {
            using HttpRequestMessage request = RepositoryWeb.NewRequest(method, address);
            request.Content = form is null ? null : new FormUrlEncodedContent(form);
            request.Headers.Accept.ParseAdd("application/json");
            if (token is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using HttpResponseMessage response = await _http.SendAsync(request, time.Token).ConfigureAwait(false);
            status = (int)response.StatusCode;
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new RepositoryException(RepositoryProblem.RateLimit, $"{name} allows no more requests for now. Try again in a few minutes.");
            }

            if (status >= 500)
            {
                throw new RepositoryException(RepositoryProblem.Offline, $"{name} has a problem now (error {status}). Try again later.");
            }

            if (status is >= 300 and < 400)
            {
                throw new RepositoryException(RepositoryProblem.NotFound, $"{name} sent Maswadda to another address, which it does not follow.");
            }

            using MemoryStream body = await RepositoryApi.ReadAsync(response, name, MaxAnswer, time.Token).ConfigureAwait(false);
            using JsonDocument json = await JsonDocument.ParseAsync(body, cancellationToken: time.Token).ConfigureAwait(false);
            return json.RootElement.Clone();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RepositoryException(RepositoryProblem.Offline, $"{name} did not answer in time. Try again.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw RepositoryApi.Unreachable(name, ex);
        }
        catch (JsonException)
        {
            throw new RepositoryException(status >= 400 ? RepositoryProblem.NotFound : RepositoryProblem.Failed, $"{name} sent an answer that Maswadda can't read. Try again later.");
        }
    }

    private void Load()
    {
        lock (_gate)
        {
            _loadedSite = Site;
            _session = _loadedSite is { } site ? _store.Load(site) : null;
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
        _ => new(Site is not { } site || ClientIdIn(_settings.Current, site) is null ? RepositorySignInStatus.NotSetUp : RepositorySignInStatus.SignedOut)
    };

    private void Show(RepositorySignInState state)
    {
        _state = state;
        Changed?.Invoke();
    }

    /// <summary>The client ID or another server may have been typed. A sign-in stays with its own server.</summary>
    private void OnSettingsChanged(AppSettings settings)
    {
        if (_isLoaded && Site != _loadedSite)
        {
            Cancel();
            _loading = new Lazy<Task>(() => Task.Run(Load));
            _ = LoadAsync();
            return;
        }

        if (_isLoaded && _state.Status is RepositorySignInStatus.NotSetUp or RepositorySignInStatus.SignedOut)
        {
            Rest(string.Empty);
        }
    }
}
