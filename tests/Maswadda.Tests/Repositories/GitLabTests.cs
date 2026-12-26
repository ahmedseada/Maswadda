using System.Net;
using System.Net.Http;
using System.Text;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Repositories;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Repositories;
using Maswadda.Infrastructure.Security;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Repositories;

/// <summary>gitlab.com and an own server in memory, with both sign-ins, a data folder of their own, and no network.</summary>
internal sealed class GitLabKit : IDisposable
{
    public const string ClientId = "made-up-application-id";
    public const string OwnHost = "git.example.com";
    public const string Access = "made-up-gitlab-access-1";
    public const string Refresh = "made-up-gitlab-refresh-1";
    public const string Access2 = "made-up-gitlab-access-2";
    public const string Refresh2 = "made-up-gitlab-refresh-2";
    public const string Head = "abc1234567890abc1234567890abc1234567890a";

    public static readonly string[] Secrets = [Access, Refresh, Access2, Refresh2, "made-up-device"];
    public static readonly RepositoryAddress Tools = RepositoryAddress.Parse("https://gitlab.com/octo/web/tools")!;
    public static readonly RepositoryAddress Own = RepositoryAddress.Parse("https://git.example.com/octo/web/tools", OwnHost)!;

    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaGitLab_").FullName;

    public GitLabKit()
    {
        Settings = new InMemorySettingsService(AppSettings.Default with { GitLabClientId = ClientId, GitLabServer = $"https://{OwnHost}/", GitLabServerClientId = "own-application-id" });
        Store = new RepositorySignInStore(new MaswaddaStorageOptions { DataDirectory = _folder }, new DpapiSecretProtector(), Log.For<RepositorySignInStore>());
        Tokens = new RepositoryTokenStore(Settings, new DpapiSecretProtector());
        SignIn = NewSignIn(ofOwnServer: false);
        OwnSignIn = NewSignIn(ofOwnServer: true);
        Api = new RepositoryApi(Tokens, Clock, Web, [SignIn, OwnSignIn], Settings);
        Port = new GitLabRepository(Api);
        Control = new RepositoryControl([new GitLabControl(Api)]);
        Web.Get("https://gitlab.com/api/v4/user", """{"username":"sara"}""");
        Web.Get($"https://{OwnHost}/api/v4/user", """{"username":"sara.own"}""");
    }

    public FakeGitHub Web { get; } = new();

    public FakeDateTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero));

    public InMemorySettingsService Settings { get; }

    public RecordedLog Log { get; } = new();

    public RepositorySignInStore Store { get; }

    public RepositoryTokenStore Tokens { get; }

    public GitLabSignIn SignIn { get; }

    public GitLabSignIn OwnSignIn { get; }

    public RepositoryApi Api { get; }

    public GitLabRepository Port { get; }

    public RepositoryControl Control { get; }

    public Func<CancellationToken, Task>? WhileWaiting { get; set; }

    public string FilePath => Path.Combine(_folder, "repository-sign-ins.json");

    public static string Root(string host = "gitlab.com") => $"https://{host}/api/v4/projects/octo%2Fweb%2Ftools";

    public static string Pair(string access = Access, string refresh = Refresh) =>
        $$"""{"access_token":"{{access}}","token_type":"Bearer","expires_in":7200,"refresh_token":"{{refresh}}","scope":"api","created_at":1}""";

    public GitLabSignIn NewSignIn(bool ofOwnServer) => new(ofOwnServer, Store, Settings, Clock, Log.For<GitLabSignIn>(), Web, async (time, ct) =>
    {
        Clock.UtcNow += time;
        if (WhileWaiting is { } work)
        {
            await work(ct);
        }

        ct.ThrowIfCancellationRequested();
        await Task.Yield();
    });

    public void OfferCode(string host = "gitlab.com") => Web.Post(
        $"https://{host}/oauth/authorize_device", """{"device_code":"made-up-device","user_code":"0A44L90H","verification_uri":"https://example.com/not-here","expires_in":300,"interval":5}""");

    public async Task SignInAsync(string host = "gitlab.com", string access = Access, string refresh = Refresh)
    {
        OfferCode(host);
        Web.Post($"https://{host}/oauth/token", Pair(access, refresh));
        await (host == OwnHost ? OwnSignIn : SignIn).SignInAsync();
    }

    public void Dispose()
    {
        SignIn.Dispose();
        OwnSignIn.Dispose();
        Api.Dispose();
        Directory.Delete(_folder, recursive: true);
    }
}

/// <summary>GitLab: addresses, sign-in, reading and which server a token goes to.</summary>
public sealed class GitLabTests : IDisposable
{
    private static readonly RepositoryQuery Issues = new(RepositoryTab.Issues, RepositoryFilter.Open);
    private readonly GitLabKit _kit = new();

    public void Dispose() => _kit.Dispose();

    [Theory]
    [InlineData("https://gitlab.com/octo/tools", "https://gitlab.com/octo/tools")]
    [InlineData("gitlab.com/octo/web/deep/tools.git", "https://gitlab.com/octo/web/deep/tools")]
    [InlineData("https://gitlab.com/octo/web/tools/-/merge_requests/4?x=1#note_1", "https://gitlab.com/octo/web/tools")]
    [InlineData("https://oauth2:hidden-token@gitlab.com/octo/tools.git", "https://gitlab.com/octo/tools")]
    [InlineData("git@gitlab.com:octo/web/tools.git", "https://gitlab.com/octo/web/tools")]
    [InlineData("ssh://git@git.example.com:2222/octo/tools.git", "https://git.example.com/octo/tools")]
    [InlineData("https://git.example.com/octo/web/tools/-/issues/1", "https://git.example.com/octo/web/tools")]
    [InlineData("https://gitlab.com/octo", null)]
    [InlineData("https://gitlab.com/octo/..%2F..%2Fuser", null)]
    [InlineData("https://gitlab.com/octo%2Fweb/tools", null)]
    [InlineData("https://gitlab.com.example.com/octo/tools", null)]
    [InlineData("https://gitlab.com@example.com/octo/tools", null)]
    [InlineData("https://other.example.com/octo/tools", null)]
    public void Addresses_HaveAllTheirGroups_AndOnlyTheTypedServerCounts(string text, string? expected) =>
        Assert.Equal(expected, RepositoryAddress.Parse(text, GitLabKit.OwnHost)?.WebAddress);

    [Theory]
    [InlineData("git.example.com", "git.example.com")]
    [InlineData(" https://Git.Example.com/ ", "git.example.com")]
    [InlineData("gitlab", "gitlab")]
    [InlineData("http://git.example.com", null)]
    [InlineData("git.example.com:8443", null)]
    [InlineData("git.example.com/gitlab", null)]
    [InlineData("user@git.example.com", null)]
    [InlineData("gitlab.com", null)]
    [InlineData("api.github.com", null)]
    [InlineData("two words", null)]
    [InlineData("", null)]
    public void AServer_IsAHostNameWithHttpsOnly(string typed, string? expected) => Assert.Equal(expected, GitLabServers.HostOf(typed));

    [Fact]
    public async Task TheWholeFlow_SignsInWithoutASecret_AndEachServerHasItsOwn()
    {
        await _kit.SignInAsync();
        await _kit.SignInAsync(GitLabKit.OwnHost, GitLabKit.Access2, GitLabKit.Refresh2);
        Assert.Equal(new RepositorySignInState(RepositorySignInStatus.SignedIn, "sara"), _kit.SignIn.State);
        Assert.Equal(new RepositorySignInState(RepositorySignInStatus.SignedIn, "sara.own"), _kit.OwnSignIn.State);
        Assert.Equal(("https://gitlab.com/oauth/device", "https://git.example.com/oauth/device"), (_kit.SignIn.CodeAddress, _kit.OwnSignIn.CodeAddress));
        Assert.Equal($"client_id={GitLabKit.ClientId}&scope=api", _kit.Web.Snapshot()[0].Body);
        Assert.Equal("client_id=own-application-id&scope=api", _kit.Web.Snapshot().First(r => r.Address.Host == GitLabKit.OwnHost).Body);
        Assert.DoesNotContain(_kit.Web.Snapshot(), r => r.Body.Contains("secret", StringComparison.Ordinal));

        _kit.Web.Get($"{GitLabKit.Root()}/issues", "[]");
        _kit.Web.Get($"{GitLabKit.Root(GitLabKit.OwnHost)}/issues", "[]");
        Assert.Equal(RepositoryProblem.None, (await _kit.Port.GetPageAsync(GitLabKit.Tools, Issues)).Problem);
        Assert.Equal(RepositoryProblem.None, (await _kit.Port.GetPageAsync(GitLabKit.Own, Issues)).Problem);
        Assert.All(_kit.Web.Snapshot().Where(r => r.Token is not null), r => Assert.Equal(r.Address.Host == "gitlab.com" ? GitLabKit.Access : GitLabKit.Access2, r.Token));

        using GitLabSignIn again = _kit.NewSignIn(ofOwnServer: true);
        await again.LoadAsync();
        Assert.Equal("sara.own", again.State.Account);
        string all = await File.ReadAllTextAsync(_kit.FilePath) + _kit.Log.Text + _kit.Settings.Current + _kit.SignIn.State + _kit.Store.Load(RepositoryService.GitLab);
        Assert.All(GitLabKit.Secrets, s => Assert.DoesNotContain(s, all, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{"error":"invalid_client","error_description":"words from outside"}""", HttpStatusCode.Unauthorized, "“Confidential” is off")]
    [InlineData("""{"error":"invalid_scope"}""", HttpStatusCode.BadRequest, "lacks the scope")]
    [InlineData("<html>", HttpStatusCode.NotFound, "needs GitLab 17.9 or later")]
    [InlineData("", HttpStatusCode.Found, "needs GitLab 17.9 or later")]
    [InlineData("{}", HttpStatusCode.OK, "gave no code")]
    public async Task NoCode_SaysWhy(string answer, HttpStatusCode status, string words)
    {
        _kit.Web.Post("https://git.example.com/oauth/authorize_device", answer, status);
        await _kit.OwnSignIn.SignInAsync();
        Assert.Contains(words, _kit.OwnSignIn.State.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("outside", _kit.OwnSignIn.State.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(_kit.FilePath));
    }

    [Fact]
    public async Task ARotatedToken_IsRenewedOnce_AndSignOutEndsItOnTheServerToo()
    {
        await _kit.SignInAsync();
        _kit.Web.Get($"{GitLabKit.Root()}/issues", "[]");
        _kit.Clock.UtcNow += TimeSpan.FromHours(2);
        _kit.Web.Post("https://gitlab.com/oauth/token", GitLabKit.Pair(GitLabKit.Access2, GitLabKit.Refresh2));
        _kit.Web.Wait = ct => Task.Delay(20, ct);
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => _kit.Port.GetPageAsync(GitLabKit.Tools, Issues))));
        _kit.Web.Wait = null;
        Assert.Equal($"client_id={GitLabKit.ClientId}&grant_type=refresh_token&refresh_token={GitLabKit.Refresh}", Assert.Single(_kit.Web.Snapshot(), r => r.Body.Contains("refresh_token=", StringComparison.Ordinal)).Body);
        Assert.All(_kit.Web.Snapshot()[^6..], r => Assert.Equal(GitLabKit.Access2, r.Token));

        _kit.Web.Post("https://gitlab.com/oauth/revoke", "{}");
        Assert.True(await _kit.SignIn.SignOutAsync());
        Assert.Equal($"client_id={GitLabKit.ClientId}&token={GitLabKit.Refresh2}", _kit.Web.Snapshot()[^1].Body);
        Assert.Null(_kit.Store.Load(RepositoryService.GitLab));

        // When the server says no, it is still gone from this PC, and the caller opens the page.
        await _kit.SignInAsync();
        _kit.Web.Post("https://gitlab.com/oauth/revoke", """{"error":"unauthorized_client"}""", HttpStatusCode.Forbidden);
        Assert.False(await _kit.SignIn.SignOutAsync());
        Assert.Null(_kit.Store.Load(RepositoryService.GitLab));
    }

    [Fact]
    public async Task SigningOutWhileItIsRenewed_EndsTheNewPairToo()
    {
        await _kit.SignInAsync();
        _kit.Clock.UtcNow += TimeSpan.FromHours(3);
        _kit.Web.Post("https://gitlab.com/oauth/token", GitLabKit.Pair(GitLabKit.Access2, GitLabKit.Refresh2));
        _kit.Web.Post("https://gitlab.com/oauth/revoke", "{}");
        var answer = new TaskCompletionSource();
        _kit.Web.Wait = ct => answer.Task.WaitAsync(ct);
        Task<RepositoryResult<RepositoryPage>> reading = Task.Run(() => _kit.Port.GetPageAsync(GitLabKit.Tools, Issues));
        await Eventually.TrueAsync(() => _kit.Web.Snapshot()[^1].Body.Contains("refresh_token", StringComparison.Ordinal));
        Task<bool> signOut = _kit.SignIn.SignOutAsync();
        await Eventually.TrueAsync(() => _kit.Web.Count(HttpMethod.Post, "/revoke") == 1);
        answer.SetResult();
        await signOut;
        Assert.Equal(RepositoryProblem.TokenRefused, (await reading).Problem);
        Assert.Contains(_kit.Web.Snapshot(), r => r.Body.EndsWith($"token={GitLabKit.Refresh2}", StringComparison.Ordinal));
        Assert.Null(_kit.Store.Load(RepositoryService.GitLab));
    }

    [Fact]
    public async Task AnotherServerInSettings_NeverGetsTheTokensOfTheOldOne()
    {
        await _kit.Tokens.SaveTokenAsync(GitLabKit.Own.Site, "pasted-own-token");
        await _kit.Tokens.SaveTokenAsync(RepositoryService.GitLab, "pasted-home-token");
        await _kit.SignInAsync(GitLabKit.OwnHost);
        RepositoryAddress other = RepositoryAddress.Parse("https://other.example.com/octo/web/tools", "other.example.com")!;
        _kit.Web.Get($"{GitLabKit.Root("other.example.com")}/issues", "[]");
        await _kit.Settings.SaveAsync(_kit.Settings.Current with { GitLabServer = "other.example.com" });

        Assert.Equal(RepositoryProblem.None, (await _kit.Port.GetPageAsync(other, Issues)).Problem);
        Assert.Null(_kit.Web.Snapshot()[^1].Token);
        Assert.Null(_kit.Tokens.GetToken(other.Site));
        await Eventually.TrueAsync(() => _kit.OwnSignIn.State.Status == RepositorySignInStatus.SignedOut);

        // The old server is unknown now: nothing is sent to it, with or without a token.
        int before = _kit.Web.Requests.Count;
        RepositoryResult<RepositoryPage> old = await _kit.Port.GetPageAsync(GitLabKit.Own, Issues);
        Assert.Contains("is not your GitLab server", old.Message, StringComparison.Ordinal);
        Assert.Equal(before, _kit.Web.Requests.Count);

        // Back again, its sign-in is there.
        await _kit.Settings.SaveAsync(_kit.Settings.Current with { GitLabServer = GitLabKit.OwnHost });
        await Eventually.TrueAsync(() => _kit.OwnSignIn.State.Status == RepositorySignInStatus.SignedIn);

        // A saved entry that somebody moves to another server's name is not used for it.
        string file = await File.ReadAllTextAsync(_kit.FilePath);
        await File.WriteAllTextAsync(_kit.FilePath, file.Replace(GitLabKit.OwnHost, "gitlab.com", StringComparison.Ordinal));
        Assert.Null(_kit.Store.Load(RepositoryService.GitLab));
    }

    [Fact]
    public async Task ACardFromSomebodyElse_ShowsItsServer_ButAsksNothing()
    {
        const string Address = "https://evil.example.com/octo/tools";
        RepositoryElementCore core = RepositoryElementCore.Load($$"""{"address":"{{Address}}"}""");
        Assert.Equal("GitLab (evil.example.com)", core.Repository?.ServiceName);
        Assert.Equal(Address, core.ToPlainText());
        Assert.Null(RepositoryElementCore.Load("""{"address":"https://user:pass@evil.example.com/octo/tools"}""").Repository);
        Assert.Null(RepositoryElementCore.Load("""{"address":"http://evil.example.com/octo/tools"}""").Repository);

        await _kit.SignInAsync();
        int before = _kit.Web.Requests.Count;
        var on = new RepositoryControlSwitch();
        on.TurnOn(core.Repository!);
        Assert.Equal(RepositoryProblem.NoAccess, (await _kit.Port.GetPageAsync(core.Repository!, Issues)).Problem);
        Assert.Equal(RepositoryProblem.NoAccess, (await _kit.Port.GetFailedLogAsync(core.Repository!, "1")).Problem);
        Assert.Equal(RepositoryProblem.NoAccess, (await _kit.Control.RunAsync(on, core.Repository!, new(RepositoryActionKind.CloseIssue) { Id = "1" }, (_, _) => Task.FromResult(true))).Problem);
        Assert.Equal(before, _kit.Web.Requests.Count);
        Assert.Equal(GitLabKit.OwnHost, GitLabServers.OwnServerOf(_kit.Settings.Current));
    }

    [Fact]
    public async Task ARedirect_IsFollowedOnTheSameServerOnly_AndACertificateThatIsNotTrustedIsSaid()
    {
        await _kit.SignInAsync();
        Redirect("https://gitlab.com/api/v4/projects/9/issues");
        _kit.Web.Get("https://gitlab.com/api/v4/projects/9/issues", "[]");
        Assert.Equal(RepositoryProblem.None, (await _kit.Port.GetPageAsync(GitLabKit.Tools, Issues)).Problem);
        foreach (string elsewhere in (string[])["https://git.example.com/api/v4/projects/9/issues", "https://api.github.com/", "http://gitlab.com/api/v4/projects/9/issues"])
        {
            Redirect(elsewhere);
            int before = _kit.Web.Requests.Count;
            Assert.NotEqual(RepositoryProblem.None, (await _kit.Port.GetPageAsync(GitLabKit.Tools, Issues)).Problem);
            Assert.Equal(before + 1, _kit.Web.Requests.Count);
        }

        _kit.Web.On(HttpMethod.Get, $"{GitLabKit.Root(GitLabKit.OwnHost)}/issues", _ => throw new HttpRequestException(HttpRequestError.SecureConnectionError, "The SSL connection could not be established."));
        _kit.Web.On(HttpMethod.Post, "https://git.example.com/oauth/authorize_device", _ => throw new HttpRequestException(HttpRequestError.SecureConnectionError, "The SSL connection could not be established."));
        Assert.Contains("does not trust its certificate", (await _kit.Port.GetPageAsync(GitLabKit.Own, Issues)).Message, StringComparison.Ordinal);
        await _kit.OwnSignIn.SignInAsync();
        Assert.Contains("does not trust its certificate", _kit.OwnSignIn.State.Message, StringComparison.Ordinal);

        void Redirect(string to) => _kit.Web.On(HttpMethod.Get, $"{GitLabKit.Root()}/issues", _ =>
        {
            HttpResponseMessage answer = FakeGitHub.Json("{}", HttpStatusCode.MovedPermanently);
            answer.Headers.Location = new Uri(to);
            return answer;
        });
    }

    [Fact]
    public async Task Lists_UseGitLabsWords_AndHostileTextStaysText()
    {
        await _kit.SignInAsync();
        _kit.Web.On(HttpMethod.Get, $"{GitLabKit.Root()}/issues?state=opened&per_page=30&page=1&scope=assigned_to_me", _ => FakeGitHub.Json(
            """[{"iid":7,"title":"<b>Crash\u202e</b>\u0007 at start","state":"opened","author":{"username":"sam"},"created_at":"2026-12-01T10:00:00Z","labels":["bug"],"web_url":"https://example.com/not-here"}]""",
            HttpStatusCode.OK, ("Link", "<https://gitlab.com/api/v4/projects/1/issues?page=2&per_page=30>; rel=\"next\"")));
        RepositoryPage page = (await _kit.Port.GetPageAsync(GitLabKit.Tools, Issues with { Mine = true })).Value!;
        RepositoryItem issue = Assert.Single(page.Items);
        Assert.Equal(("7", "<b>Crash</b> at start", "Open", "sam", "https://gitlab.com/octo/web/tools/-/issues/7", "2"), (issue.Id, issue.Title, issue.State, issue.Author, issue.WebAddress, page.Next));

        _kit.Web.Get($"{GitLabKit.Root()}/merge_requests?state=all", """[{"iid":4,"title":"A","state":"merged"},{"iid":5,"title":"B","state":"opened","draft":true},{"iid":6,"title":"C","state":"closed"}]""");
        Assert.Equal([("!4", "Merged"), ("!5", "Draft"), ("!6", "Closed")], await ItemsAsync(RepositoryTab.PullRequests));
        _kit.Web.Get($"{GitLabKit.Root()}/pipelines?per_page=30&page=1", """[{"id":55,"status":"failed","ref":"main","source":"push"},{"id":56,"status":"waiting_for_resource","ref":"main"}]""");
        Assert.Equal([("#55", "Failed"), ("#56", "Waiting for resource")], await ItemsAsync(RepositoryTab.Builds));
        _kit.Web.Get($"{GitLabKit.Root()}/repository/branches", """[{"name":"feature/a","protected":true},{"name":"../../evil"}]""");
        Assert.Equal([("", "Protected")], await ItemsAsync(RepositoryTab.Branches));
        _kit.Web.Get($"{GitLabKit.Root()}/releases", """[{"tag_name":"v2","name":"Two","upcoming_release":true},{"tag_name":"v1","name":""}]""");
        Assert.Equal([("v2", "Upcoming"), ("v1", "Published")], await ItemsAsync(RepositoryTab.Releases));

        async Task<IEnumerable<(string, string)>> ItemsAsync(RepositoryTab tab) =>
            (await _kit.Port.GetPageAsync(GitLabKit.Tools, new(tab, RepositoryFilter.All))).Value!.Items.Select(i => (i.Number, i.State));
    }

    [Fact]
    public async Task DetailsTheTopLineAndComparisons()
    {
        _kit.Web.Get($"{GitLabKit.Root()}/merge_requests/4", $$$"""
            {"iid":4,"title":"Add it","state":"opened","sha":"{{{GitLabKit.Head}}}","source_branch":"feature","target_branch":"main","description":"Why\r\nnot","detailed_merge_status":"not_approved",
             "assignees":[{"username":"sara"}],"head_pipeline":{"id":55,"project_id":12,"status":"running"}}
            """);
        _kit.Web.Get("https://gitlab.com/api/v4/projects/12/pipelines/55/jobs", """[{"id":2,"name":"unit","stage":"test","status":"running"},{"id":1,"name":"app","stage":"build","status":"success"}]""");
        RepositoryDetails request = (await _kit.Port.GetDetailsAsync(GitLabKit.Tools, RepositoryTab.PullRequests, "4")).Value!;
        Assert.Equal(["feature → main", "Can't be merged now: not approved", "Assigned to sara"], request.Facts);
        Assert.Equal((true, GitLabKit.Head, "Why\nnot"), (request.IsOpen, request.Commit, request.Text));
        Assert.Equal(["build › app", "test › unit"], request.Checks.Select(c => c.Name));

        _kit.Web.Get(GitLabKit.Root(), """{"default_branch":"main","open_issues_count":4,"squash_option":"default_on"}""");
        _kit.Web.On(HttpMethod.Get, $"{GitLabKit.Root()}/merge_requests?state=opened&per_page=1", _ => FakeGitHub.Json("[{}]", HttpStatusCode.OK,
            ("Link", "<https://gitlab.com/api/v4/projects/1/merge_requests?id=1&page=2&per_page=1>; rel=\"next\", <https://gitlab.com/api/v4/projects/1/merge_requests?id=1&page=3&per_page=1>; rel=\"last\"")));
        _kit.Web.Get($"{GitLabKit.Root()}/pipelines?ref=main", """[{"id":55,"status":"success"}]""");
        RepositoryOverview top = (await _kit.Port.GetOverviewAsync(GitLabKit.Tools)).Value!;
        Assert.Equal(("main", 4, 3, "Success"), (top.Branch, top.OpenIssues, top.OpenPullRequests, top.LastBuild!.State));
        Assert.Equal([RepositoryMergeMethod.Squash, RepositoryMergeMethod.Merge], top.MergeMethods);

        _kit.Web.Get($"{GitLabKit.Root()}/repository/compare?from=main&to=feature%2Fa", """
            {"commits":[{"short_id":"1234567","title":"Fix it"}],"diffs":[{"new_path":"a.cs","new_file":true,"diff":"@@ -0,0 +1 @@\n+new"}],"compare_timeout":true}
            """);
        RepositoryDetails compared = (await _kit.Port.GetDetailsAsync(GitLabKit.Tools, RepositoryTab.Branches, "feature/a")).Value!;
        Assert.Equal(["feature/a compared with main", "1 commit ahead"], compared.Facts);
        Assert.Contains("1234567  Fix it", compared.Text, StringComparison.Ordinal);
        Assert.Contains("a.cs  (added)", compared.Text, StringComparison.Ordinal);
        Assert.True(compared.IsCut);
        Assert.Equal(RepositoryProblem.NeedsToken, (await _kit.Port.GetPageAsync(GitLabKit.Tools, Issues with { Mine = true })).Problem);
        Assert.All(_kit.Web.Snapshot(), r => Assert.Equal((HttpMethod.Get, null), (r.Method, r.Token)));
    }

    [Fact]
    public async Task TheFailedJobsLog_IsCleaned_AndAStorageServerGetsNoToken()
    {
        await _kit.SignInAsync();
        _kit.Web.Get($"{GitLabKit.Root()}/pipelines/55/jobs", """
            [{"id":3,"name":"later","stage":"test","status":"failed"},{"id":2,"name":"unit","stage":"test","status":"failed"},{"id":1,"name":"lint","stage":"test","status":"failed","allow_failure":true}]
            """);
        string trace = $"{GitLabKit.Root()}/jobs/2/trace";
        const string Log = "2026-12-24T10:00:12.123456Z 00O section_start:1560896352:step_script\r\u001b[0K\u001b[36;1mRunning\u001b[0;m\n2026-12-24T10:00:13.123456Z 01E \u001b[31mFailed\u001b[0m <script>\u202e\n";
        _kit.Web.On(HttpMethod.Get, trace, _ => new HttpResponseMessage { Content = new StringContent(Log, Encoding.UTF8, "text/plain") });
        RepositoryText log = (await _kit.Port.GetFailedLogAsync(GitLabKit.Tools, "55")).Value!;
        Assert.Equal(("test › unit", "Running\nFailed <script>"), (log.Title, log.Text.Trim()));

        Redirect("https://logs.blob.core.windows.net/1?sig=made-up-signature");
        _kit.Web.On(HttpMethod.Get, "https://logs.blob.core.windows.net/", _ => new HttpResponseMessage { Content = new StringContent(Log) });
        Assert.NotNull((await _kit.Port.GetFailedLogAsync(GitLabKit.Tools, "55")).Value);
        Assert.Equal(("logs.blob.core.windows.net", null), (_kit.Web.Snapshot()[^1].Address.Host, _kit.Web.Snapshot()[^1].Token));

        Redirect("https://storage.example.com/1?sig=made-up-signature");
        int before = _kit.Web.Requests.Count;
        RepositoryResult<RepositoryText> refused = await _kit.Port.GetFailedLogAsync(GitLabKit.Tools, "55");
        Assert.Contains("does not know", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("signature", refused.Message, StringComparison.Ordinal);
        Assert.Equal(before + 2, _kit.Web.Requests.Count);

        void Redirect(string to) => _kit.Web.On(HttpMethod.Get, trace, _ =>
        {
            HttpResponseMessage answer = FakeGitHub.Json(string.Empty, HttpStatusCode.Found);
            answer.Headers.Location = new Uri(to);
            return answer;
        });
    }
}
