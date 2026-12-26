using System.Net;
using System.Net.Http;
using System.Text;
using Maswadda.Application.Models;
using Maswadda.Application.Repositories;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Repositories;
using Maswadda.Infrastructure.Security;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging;

namespace Maswadda.Tests.Repositories;

/// <summary>GitHub in memory: no request leaves the test. The newest rule that fits wins; without one the answer is 404.</summary>
internal sealed class FakeGitHub : HttpMessageHandler
{
    private readonly Lock _gate = new();
    private readonly List<(HttpMethod Method, string Start, Func<string, HttpResponseMessage> Answer)> _rules = [];

    public List<(HttpMethod Method, Uri Address, string? Token, string Body)> Requests { get; } = [];

    /// <summary>Awaited before every answer.</summary>
    public Func<CancellationToken, Task>? Wait { get; set; }

    /// <summary>The server does what the next request with this method asks, and its answer is lost.</summary>
    public HttpMethod? LoseAnswerOf { get; set; }

    public bool IsOffline { get; set; }

    public int Count(HttpMethod method, string part) => Snapshot().Count(r => r.Method == method && r.Address.AbsoluteUri.Contains(part, StringComparison.Ordinal));

    public (HttpMethod Method, Uri Address, string? Token, string Body)[] Snapshot()
    {
        lock (_gate)
        {
            return [.. Requests];
        }
    }

    public void On(HttpMethod method, string start, Func<string, HttpResponseMessage> answer)
    {
        lock (_gate)
        {
            _rules.Insert(0, (method, start, answer));
        }
    }

    public void Get(string start, string json, HttpStatusCode status = HttpStatusCode.OK) => On(HttpMethod.Get, start, _ => Json(json, status));

    public void Post(string start, string json, HttpStatusCode status = HttpStatusCode.OK) => On(HttpMethod.Post, start, _ => Json(json, status));

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK, params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        foreach ((string name, string value) in headers)
        {
            response.Headers.Add(name, value);
        }

        return response;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        Uri address = request.RequestUri!;
        Func<string, HttpResponseMessage>? answer;
        bool isLost;
        lock (_gate)
        {
            Requests.Add((request.Method, address, request.Headers.Authorization?.Parameter, body));
            string path = address.Host == "api.github.com" ? address.PathAndQuery : address.AbsoluteUri;
            answer = _rules.FirstOrDefault(r => r.Method == request.Method && path.StartsWith(r.Start, StringComparison.Ordinal)).Answer;
            isLost = LoseAnswerOf == request.Method;
            LoseAnswerOf = isLost ? null : LoseAnswerOf;
        }

        if (Wait is { } wait)
        {
            await wait(cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (IsOffline)
        {
            throw new HttpRequestException(HttpRequestError.NameResolutionError, "No such host is known.");
        }

        HttpResponseMessage response = answer?.Invoke(body) ?? Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound);
        return isLost ? throw new HttpRequestException(HttpRequestError.ResponseEnded, "The answer was lost.") : response;
    }
}

/// <summary>The sign-in, both ports and the control service over a <see cref="FakeGitHub"/>, with a data folder of their own.</summary>
internal sealed class GitHubKit : IDisposable
{
    public const string ClientId = "Iv23liMadeUpForTests";
    public const string Access = "ghu_made-up-access-1";
    public const string Refresh = "ghr_made-up-refresh-1";
    public const string Access2 = "ghu_made-up-access-2";
    public const string Refresh2 = "ghr_made-up-refresh-2";
    public const string CodePage = "https://github.com/login/device/code";
    public const string TokenPage = "https://github.com/login/oauth/access_token";

    public static readonly string[] Secrets = [Access, Refresh, Access2, Refresh2, "made-up-device"];
    public static readonly RepositoryAddress Tools = RepositoryAddress.Parse("https://github.com/octo/tools")!;

    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaGitHub_").FullName;

    public GitHubKit(string? clientId = ClientId)
    {
        Settings = new InMemorySettingsService(AppSettings.Default with { GitHubAppClientId = clientId, GitHubAppName = "maswadda-test" });
        Store = new RepositorySignInStore(new MaswaddaStorageOptions { DataDirectory = _folder }, new DpapiSecretProtector(), Log.For<RepositorySignInStore>());
        Tokens = new RepositoryTokenStore(Settings, new DpapiSecretProtector());
        SignIn = NewSignIn();
        Api = new RepositoryApi(Tokens, Clock, Web, [SignIn]);
        Port = new GitHubRepository(Api);
        Changes = new GitHubControl(Api);
        Control = new RepositoryControl([Changes]);
        Web.Get("/user", """{"login":"sara"}""");
    }

    public FakeGitHub Web { get; } = new();

    public FakeDateTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero));

    public InMemorySettingsService Settings { get; }

    public RecordedLog Log { get; } = new();

    public RepositorySignInStore Store { get; }

    public RepositoryTokenStore Tokens { get; }

    public GitHubSignIn SignIn { get; }

    public RepositoryApi Api { get; }

    public GitHubRepository Port { get; }

    public GitHubControl Changes { get; }

    public RepositoryControl Control { get; }

    /// <summary>How long the sign-in waited between its questions. The clock moves with it.</summary>
    public List<int> Waits { get; } = [];

    /// <summary>Runs in each wait.</summary>
    public Func<CancellationToken, Task>? WhileWaiting { get; set; }

    public string FileText => File.Exists(Path.Combine(_folder, "repository-sign-ins.json")) ? File.ReadAllText(Path.Combine(_folder, "repository-sign-ins.json")) : string.Empty;

    /// <summary>Another start of the app: the same file, nothing in memory.</summary>
    public GitHubSignIn NewSignIn() => new(Store, Settings, Clock, Log.For<GitHubSignIn>(), Web, async (time, ct) =>
    {
        Waits.Add((int)time.TotalSeconds);
        Clock.UtcNow += time;
        if (WhileWaiting is { } work)
        {
            await work(ct);
        }

        ct.ThrowIfCancellationRequested();
        await Task.Yield();
    });

    public void OfferCode() => Web.Post(CodePage, """{"device_code":"made-up-device","user_code":"WDJB-MJHT","verification_uri":"https://example.com/not-here","expires_in":900,"interval":5}""");

    /// <summary>The answers of the token page, one after another; the last one stays.</summary>
    public void Answer(params string[] answers)
    {
        int next = 0;
        Web.On(HttpMethod.Post, TokenPage, _ => FakeGitHub.Json(answers[Math.Min(next++, answers.Length - 1)]));
    }

    public static string Pair(string access = Access, string refresh = Refresh) =>
        $$"""{"access_token":"{{access}}","expires_in":28800,"refresh_token":"{{refresh}}","refresh_token_expires_in":15897600,"scope":"","token_type":"bearer"}""";

    public async Task SignInAsync()
    {
        OfferCode();
        Answer(Pair());
        await SignIn.SignInAsync();
    }

    public void Dispose()
    {
        SignIn.Dispose();
        Api.Dispose();
        Directory.Delete(_folder, recursive: true);
    }
}

/// <summary>Keeps what is logged, also the details of an exception.</summary>
internal sealed class RecordedLog
{
    private readonly List<string> _lines = [];

    public string Text
    {
        get
        {
            lock (_lines)
            {
                return string.Join('\n', _lines);
            }
        }
    }

    public ILogger<T> For<T>() => new Logger<T>(this);

    private sealed class Logger<T>(RecordedLog log) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (log._lines)
            {
                log._lines.Add($"{formatter(state, exception)} {exception}");
            }
        }
    }
}
