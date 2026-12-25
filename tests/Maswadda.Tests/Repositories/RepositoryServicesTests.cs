using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Maswadda.Application.Repositories;
using Maswadda.Infrastructure.Repositories;
using Maswadda.Infrastructure.Security;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Repositories;

/// <summary>GitHub and Azure DevOps with a fake network and made-up answers in the documented shape.</summary>
public sealed class RepositoryServicesTests : IDisposable
{
    private const string GitHubToken = "made-up-github-token";
    private const string AzureToken = "made-up-azure-token";
    private static readonly RepositoryAddress GitHub = RepositoryAddress.Parse("https://github.com/octo/tools")!;
    private static readonly RepositoryAddress Azure = RepositoryAddress.Parse("https://dev.azure.com/fabrikam/My%20Project/_git/web")!;
    private readonly FakeWeb _web = new();
    private readonly FakeTokens _tokens = new();
    private readonly RepositoryApi _api;
    private readonly GitHubRepository _gitHub;
    private readonly AzureDevOpsRepository _azure;

    public RepositoryServicesTests()
    {
        _api = new RepositoryApi(_tokens, new FakeDateTimeProvider(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero)), _web);
        _gitHub = new GitHubRepository(_api);
        _azure = new AzureDevOpsRepository(_api);
    }

    public void Dispose() => _api.Dispose();

    [Theory]
    [InlineData("https://github.com/octo/tools", "https://github.com/octo/tools")]
    [InlineData("github.com/octo/tools.git", "https://github.com/octo/tools")]
    [InlineData("https://github.com/octo/tools/pull/3?x=1#y", "https://github.com/octo/tools")]
    [InlineData("https://someone:hidden-token@github.com/octo/tools.git", "https://github.com/octo/tools")]
    [InlineData("git@github.com:octo/tools.git", "https://github.com/octo/tools")]
    [InlineData("ssh://git@ssh.github.com:443/octo/tools.git", "https://github.com/octo/tools")]
    [InlineData("https://hidden-token@dev.azure.com/fabrikam/My%20Project/_git/web", "https://dev.azure.com/fabrikam/My%20Project/_git/web")]
    [InlineData("https://dev.azure.com/fabrikam/_git/web", "https://dev.azure.com/fabrikam/web/_git/web")]
    [InlineData("https://fabrikam.visualstudio.com/DefaultCollection/Shop/_git/web", "https://dev.azure.com/fabrikam/Shop/_git/web")]
    [InlineData("git@ssh.dev.azure.com:v3/fabrikam/My%20Project/web", "https://dev.azure.com/fabrikam/My%20Project/_git/web")]
    [InlineData("fabrikam@vs-ssh.visualstudio.com:v3/fabrikam/Shop/web", "https://dev.azure.com/fabrikam/Shop/_git/web")]
    [InlineData("https://github.com.example.com/octo/tools", null)]
    [InlineData("https://github.com@example.com/octo/tools", null)]
    [InlineData("https://github.com/octo", null)]
    [InlineData("https://github.com/octo/..%2F..%2Fuser", null)]
    [InlineData("https://dev.azure.com/fabrikam/Shop", null)]
    [InlineData("file:///C:/work/tools", null)]
    [InlineData("C:\\work\\tools", null)]
    [InlineData("", null)]
    public void Addresses_AreRead_WithoutWhatIsSecretInThem(string text, string? expected) =>
        Assert.Equal(expected, RepositoryAddress.Parse(text)?.WebAddress);

    [Fact]
    public async Task GitHub_Issues_LeaveOutPullRequests_AndGoOnToTheNextPart()
    {
        const string Pull = """{"number":9,"title":"A pull request","state":"open","user":{"login":"sam"},"pull_request":{"merged_at":null}}""";
        _web.On("/repos/octo/tools/issues?state=open&per_page=30&page=1", $"[{Pull}]", next: true);
        _web.On("/repos/octo/tools/issues?state=open&per_page=30&page=2", $$"""
            [{{Pull}}, {"number":7,"title":"Crash\u202e at start","state":"open","user":{"login":"sara"},"created_at":"2026-12-01T10:00:00Z","labels":[{"name":"bug"},"help"],"html_url":"https://example.com/not-here"},
             {"number":6,"title":"Old","state":"closed","state_reason":"not_planned","user":null,"labels":[]}]
            """, next: true);

        RepositoryPage page = Value(await _gitHub.GetPageAsync(GitHub, new RepositoryQuery(RepositoryTab.Issues, RepositoryFilter.Open)));

        Assert.Equal("3", page.Next);
        Assert.Equal(["#7", "#6"], page.Items.Select(i => i.Number));
        RepositoryItem issue = page.Items[0];
        Assert.Equal(("Crash at start", "Open", RepositoryTone.Good, "sara"), (issue.Title, issue.State, issue.Tone, issue.Author));
        Assert.Equal(["bug", "help"], issue.Labels);
        Assert.Equal("https://github.com/octo/tools/issues/7", issue.WebAddress);
        Assert.Equal("Not planned", page.Items[1].State);
        Assert.All(_web.Requests, r => Assert.Null(r.Authorization));
    }

    [Fact]
    public async Task GitHub_Mine_AsksWhoTheTokenIs()
    {
        var mine = new RepositoryQuery(RepositoryTab.PullRequests, RepositoryFilter.All, Mine: true);
        Assert.Equal(RepositoryProblem.NeedsToken, (await _gitHub.GetPageAsync(GitHub, mine)).Problem);
        Assert.Empty(_web.Requests);

        _tokens.GitHub = GitHubToken;
        _web.On("/user", """{"login":"sara"}""");
        _web.On("/repos/octo/tools/issues?state=all&per_page=30&page=1&creator=sara", """
            [{"number":3,"title":"An issue","state":"open"},{"number":4,"title":"Mine","state":"closed","user":{"login":"sara"},"pull_request":{"merged_at":"2026-12-02T10:00:00Z"}}]
            """);
        RepositoryItem pull = Assert.Single(Value(await _gitHub.GetPageAsync(GitHub, mine)).Items);
        Assert.Equal(("#4", "Merged"), (pull.Number, pull.State));

        _web.On("/repos/octo/tools/actions/runs?per_page=30&page=1&status=in_progress&actor=sara", """
            {"total_count":1,"workflow_runs":[{"id":555,"run_number":12,"name":"CI","display_title":"Fix it","status":"in_progress","conclusion":null,"head_branch":"main","actor":{"login":"sara"}}]}
            """);
        RepositoryItem run = Assert.Single(Value(await _gitHub.GetPageAsync(GitHub, new RepositoryQuery(RepositoryTab.Builds, RepositoryFilter.Open, Mine: true))).Items);
        Assert.Equal(("555", "#12", "In progress", "https://github.com/octo/tools/actions/runs/555"), (run.Id, run.Number, run.State, run.WebAddress));
    }

    [Fact]
    public async Task GitHub_PullRequest_ShowsItsChecks_AndSaysWhichAreMissing()
    {
        _tokens.GitHub = GitHubToken;
        _web.On("/repos/octo/tools/pulls/4", """
            {"number":4,"title":"Add it","state":"open","draft":false,"mergeable":false,"user":{"login":"sam"},"assignees":[{"login":"sara"}],
             "head":{"ref":"feature","sha":"abc123"},"base":{"ref":"main"},"body":"First line\r\nSecond line"}
            """);
        _web.On("/repos/octo/tools/actions/runs?head_sha=abc123&per_page=50", """{"workflow_runs":[{"name":"CI","status":"completed","conclusion":"failure"}]}""");
        _web.On("/repos/octo/tools/commits/abc123/status?per_page=50", """{"message":"Resource not accessible by personal access token"}""", HttpStatusCode.Forbidden);

        RepositoryDetails details = Value(await _gitHub.GetDetailsAsync(GitHub, RepositoryTab.PullRequests, "4"));

        Assert.Equal("First line\nSecond line", details.Text);
        Assert.Equal(["feature → main", "Has conflicts with the target branch", "Assigned to sara"], details.Facts);
        Assert.Equal([new RepositoryCheck("CI", "Failure", RepositoryTone.Bad)], details.Checks);
        Assert.Contains("Commit statuses: Read-only", details.ChecksNote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Azure_WorkItems_UseTheStatesOfTheProject_AndGoOnInParts()
    {
        _tokens.Azure = AzureToken;
        OnWorkItemTypes();
        _web.On("/fabrikam/My%20Project/_apis/wit/wiql?$top=31&api-version=7.1", $$"""{"workItems":[{{string.Join(',', Enumerable.Range(1, 31).Select(i => $$"""{"id":{{100 - i}}}"""))}}]}""");
        _web.On("/fabrikam/My%20Project/_apis/wit/workitems?ids=99,98,", """
            {"count":2,"value":[{"id":98,"fields":{"System.WorkItemType":"Task","System.Title":"Second","System.State":"Doing","System.CreatedBy":"Sam <sam@example.com>"}},
              {"id":99,"fields":{"System.WorkItemType":"Bug","System.Title":"First","System.State":"New","System.Tags":"ui; urgent","System.CreatedBy":{"displayName":"Sara"},"System.CreatedDate":"2026-12-01T10:00:00Z"}}]}
            """);

        RepositoryPage page = Value(await _azure.GetPageAsync(Azure, new RepositoryQuery(RepositoryTab.Issues, RepositoryFilter.Open, Mine: true)));

        Assert.Equal("30", page.Next);
        Assert.Equal(["First", "Second"], page.Items.Select(i => i.Title));
        Assert.Equal(("Bug", "New", "Sara"), (page.Items[0].Kind, page.Items[0].State, page.Items[0].Author));
        Assert.Equal(["ui", "urgent"], page.Items[0].Labels);
        Assert.Equal((RepositoryTone.Active, "Sam"), (page.Items[1].Tone, page.Items[1].Author));
        Assert.Equal("https://dev.azure.com/fabrikam/My%20Project/_workitems/edit/99", page.Items[0].WebAddress);
        string body = Assert.Single(_web.Requests, r => r.Method == HttpMethod.Post).Body;
        using var sent = System.Text.Json.JsonDocument.Parse(body);
        Assert.Equal(
            "SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project AND [System.State] NOT IN ('Done', 'Won''t do') AND [System.AssignedTo] = @Me ORDER BY [System.CreatedDate] DESC, [System.Id] DESC",
            sent.RootElement.GetProperty("query").GetString());

        _web.On("/fabrikam/My%20Project/_apis/wit/workitems/99?", """{"id":99,"fields":{"System.WorkItemType":"Bug","System.Title":"First","System.State":"New","Microsoft.VSTS.TCM.ReproSteps":"<div>Open it<br>It &amp; I crash</div><img src=\"https://example.com/x\">"}}""");
        Assert.Equal("Open it\nIt & I crash", Value(await _azure.GetDetailsAsync(Azure, RepositoryTab.Issues, "99")).Text);
    }

    [Fact]
    public async Task Azure_PullRequests_AndBuilds()
    {
        const string Pull = """{"pullRequestId":5,"title":"Add it","status":"active","isDraft":true,"createdBy":{"displayName":"Sam"},"repository":{"id":"r-1"},"sourceRefName":"refs/heads/feature","targetRefName":"refs/heads/main","description":"Why"}""";
        _tokens.Azure = AzureToken;
        _web.On("/fabrikam/My%20Project/_apis/git/repositories/web/pullrequests?searchCriteria.status=active&$top=30&$skip=0&", $$"""{"count":1,"value":[{{Pull}}]}""");
        RepositoryPage pulls = Value(await _azure.GetPageAsync(Azure, new RepositoryQuery(RepositoryTab.PullRequests, RepositoryFilter.Open)));
        Assert.Null(pulls.Next);
        Assert.Equal(("!5", "Draft", "https://dev.azure.com/fabrikam/My%20Project/_git/web/pullrequest/5"), (pulls.Items[0].Number, pulls.Items[0].State, pulls.Items[0].WebAddress));

        _web.On("/fabrikam/My%20Project/_apis/git/repositories/web/pullrequests/5?", Pull);
        _web.On("/fabrikam/My%20Project/_apis/build/builds?branchName=refs/pull/5/merge&repositoryId=r-1&", """{"value":[{"id":8,"status":"completed","result":"succeeded","definition":{"name":"CI"}}]}""");
        _web.On("/fabrikam/My%20Project/_apis/git/repositories/web/pullRequests/5/statuses?", """
            {"value":[{"state":"pending","creationDate":"2026-12-01T10:00:00Z","context":{"name":"scan","genre":"security"}},{"state":"failed","creationDate":"2026-12-01T11:00:00Z","context":{"name":"scan","genre":"security"}}]}
            """);
        RepositoryDetails details = Value(await _azure.GetDetailsAsync(Azure, RepositoryTab.PullRequests, "5"));
        Assert.Equal(["feature → main"], details.Facts);
        Assert.Equal([new RepositoryCheck("CI", "Succeeded", RepositoryTone.Good), new RepositoryCheck("security/scan", "Failed", RepositoryTone.Bad)], details.Checks);

        _web.On("/fabrikam/My%20Project/_apis/git/repositories/web?", """{"id":"r-1"}""");
        _web.On("/fabrikam/My%20Project/_apis/build/builds?repositoryId=r-1&repositoryType=TfsGit&queryOrder=queueTimeDescending&$top=30&api", """
            {"value":[{"id":8,"buildNumber":"20261201.1","status":"completed","result":"partiallySucceeded","definition":{"name":"CI"},"sourceBranch":"refs/heads/main","requestedFor":{"displayName":"Sara"}}]}
            """, continuation: "more+1");
        _web.On("/fabrikam/My%20Project/_apis/build/builds?repositoryId=r-1&repositoryType=TfsGit&queryOrder=queueTimeDescending&$top=30&continuationToken=more%2B1&", """{"value":[]}""");
        RepositoryPage builds = Value(await _azure.GetPageAsync(Azure, new RepositoryQuery(RepositoryTab.Builds, RepositoryFilter.All)));
        Assert.Equal(("20261201.1", "CI", "Partially succeeded", RepositoryTone.Warning), (builds.Items[0].Number, builds.Items[0].Title, builds.Items[0].State, builds.Items[0].Tone));
        Assert.Equal("more+1", builds.Next);
        Assert.Null(Value(await _azure.GetPageAsync(Azure, new RepositoryQuery(RepositoryTab.Builds, RepositoryFilter.All, Start: builds.Next))).Next);
        Assert.All(_web.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    [Fact]
    public async Task ATokenGoesOnlyToItsOwnService_AndNeverThroughARedirectToAnotherHost()
    {
        (_tokens.GitHub, _tokens.Azure) = (GitHubToken, AzureToken);
        var pulls = new RepositoryQuery(RepositoryTab.PullRequests, RepositoryFilter.All);
        _web.On("/repos/octo/tools/pulls?", string.Empty, HttpStatusCode.MovedPermanently, location: "https://api.github.com/repositories/1/pulls?page=1");
        _web.On("/repositories/1/pulls?page=1", "[]");
        Assert.Empty(Value(await _gitHub.GetPageAsync(GitHub, pulls)).Items);

        _web.On("/repositories/1/pulls?page=1", string.Empty, HttpStatusCode.Found, location: "https://example.com/pulls");
        Assert.NotEqual(RepositoryProblem.None, (await _gitHub.GetPageAsync(GitHub, pulls)).Problem);
        _web.On("/repositories/1/pulls?page=1", string.Empty, HttpStatusCode.Found, location: "http://api.github.com/pulls");
        Assert.NotEqual(RepositoryProblem.None, (await _gitHub.GetPageAsync(GitHub, pulls)).Problem);
        _web.On("/fabrikam/", string.Empty, HttpStatusCode.Found, location: "https://spsprodcus1.vssps.visualstudio.com/_signin");
        Assert.Equal(RepositoryProblem.TokenRefused, (await _azure.GetPageAsync(Azure, pulls)).Problem);

        string basic = Convert.ToBase64String(Encoding.ASCII.GetBytes($":{AzureToken}"));
        Assert.All(_web.Requests, r =>
        {
            Assert.Equal("https", r.Address.Scheme);
            Assert.Equal("Maswadda", r.UserAgent);
            Assert.Equal(r.Address.Host == "api.github.com" ? $"Bearer {GitHubToken}" : $"Basic {basic}", r.Authorization?.ToString());
            Assert.Contains(r.Address.Host, (string[])["api.github.com", "dev.azure.com"]);
        });
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, true, RepositoryProblem.TokenRefused, "did not accept the token")]
    [InlineData(HttpStatusCode.NonAuthoritativeInformation, false, RepositoryProblem.NeedsToken, "without a token")]
    [InlineData(HttpStatusCode.Forbidden, true, RepositoryProblem.NoAccess, "Code (Read)")]
    [InlineData(HttpStatusCode.NotFound, true, RepositoryProblem.NotFound, "did not find")]
    [InlineData(HttpStatusCode.ServiceUnavailable, true, RepositoryProblem.Failed, "503")]
    public async Task Errors_AreSaidInPlainWords(HttpStatusCode status, bool hasToken, RepositoryProblem problem, string words)
    {
        _tokens.Azure = hasToken ? AzureToken : null;
        _web.On("/", "<html>secret page</html>", status);
        RepositoryResult<RepositoryPage> result = await _azure.GetPageAsync(Azure, new RepositoryQuery(RepositoryTab.PullRequests, RepositoryFilter.All));
        Assert.Equal((problem, null), (result.Problem, result.Value));
        Assert.Contains(words, result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(AzureToken, result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheRateLimit_SaysWhenItEnds_AndOfflineAndBadAnswersAreSaid_AndACallCanBeCancelled()
    {
        var query = new RepositoryQuery(RepositoryTab.Issues, RepositoryFilter.Open);
        DateTimeOffset end = new(2026, 12, 25, 8, 40, 0, TimeSpan.Zero);
        _web.On("/", "{}", HttpStatusCode.Forbidden, headers: [("x-ratelimit-remaining", "0"), ("x-ratelimit-reset", $"{end.ToUnixTimeSeconds()}")]);
        RepositoryResult<RepositoryPage> limited = await _gitHub.GetPageAsync(GitHub, query);
        Assert.Equal(RepositoryProblem.RateLimit, limited.Problem);
        Assert.Contains($"{end.ToLocalTime():T}", limited.Message, StringComparison.Ordinal);

        _web.On("/", "{}", HttpStatusCode.TooManyRequests, headers: [("Retry-After", "2400")]);
        Assert.Equal(limited.Message.Replace("GitHub", "Azure DevOps", StringComparison.Ordinal), (await _azure.GetPageAsync(Azure, query)).Message);

        _web.On("/", "not json");
        Assert.Equal(RepositoryProblem.Failed, (await _gitHub.GetPageAsync(GitHub, query)).Problem);
        _web.IsOffline = true;
        Assert.Equal(RepositoryProblem.Offline, (await _gitHub.GetPageAsync(GitHub, query)).Problem);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _gitHub.GetPageAsync(GitHub, query, new CancellationToken(true)));
    }

    [Fact]
    public async Task Tokens_AreStoredEncrypted_AndCanBeRemoved()
    {
        var settings = new InMemorySettingsService();
        var store = new RepositoryTokenStore(settings, new DpapiSecretProtector());
        Assert.True(await store.SaveTokenAsync(RepositoryService.GitHub, $" {GitHubToken}\n"));
        Assert.False(await store.SaveTokenAsync(RepositoryService.AzureDevOps, "two words\r\nX-Header: 1"));
        Assert.DoesNotContain(GitHubToken, settings.Current.ToString(), StringComparison.Ordinal);
        Assert.Equal((GitHubToken, null), (store.GetToken(RepositoryService.GitHub), store.GetToken(RepositoryService.AzureDevOps)));

        await settings.SaveAsync(settings.Current with { AzureDevOpsTokenProtected = "AAEC" });
        Assert.Null(store.GetToken(RepositoryService.AzureDevOps));
        await store.SaveTokenAsync(RepositoryService.GitHub, null);
        Assert.Null(settings.Current.GitHubTokenProtected);
    }

    private static T Value<T>(RepositoryResult<T> result)
    {
        Assert.Equal((RepositoryProblem.None, string.Empty), (result.Problem, result.Message));
        return result.Value!;
    }

    private void OnWorkItemTypes() => _web.On("/fabrikam/My%20Project/_apis/wit/workitemtypes?api-version=7.1", """
        {"value":[{"name":"Bug","states":[{"name":"New","category":"Proposed"},{"name":"Done","category":"Completed"}]},
          {"name":"Task","states":[{"name":"Doing","category":"InProgress"},{"name":"Done","category":"Completed"},{"name":"Won't do","category":"Removed"}]}]}
        """);

    private sealed class FakeTokens : IRepositoryTokenStore
    {
        public string? GitHub { get; set; }

        public string? Azure { get; set; }

        public string? GetToken(RepositoryService service) => service == RepositoryService.GitHub ? GitHub : Azure;

        public Task<bool> SaveTokenAsync(RepositoryService service, string? token, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed record Sent(HttpMethod Method, Uri Address, AuthenticationHeaderValue? Authorization, string UserAgent, string Body);

    /// <summary>Answers by the start of the address; the newest rule wins. What has no rule is 404.</summary>
    private sealed class FakeWeb : HttpMessageHandler
    {
        private readonly List<(string Start, Func<HttpResponseMessage> Answer)> _rules = [];

        public List<Sent> Requests { get; } = [];

        public bool IsOffline { get; set; }

        public void On(
            string start, string body, HttpStatusCode status = HttpStatusCode.OK, bool next = false, string? continuation = null, string? location = null, (string Name, string Value)[]? headers = null) =>
            _rules.Insert(0, (start, () =>
            {
                var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, body.StartsWith('<') ? "text/html" : "application/json") };
                foreach ((string name, string value) in headers ?? [])
                {
                    response.Headers.Add(name, value);
                }

                if (next)
                {
                    response.Headers.Add("Link", "<https://api.github.com/repositories/1/issues?page=9>; rel=\"next\", <https://api.github.com/repositories/1/issues?page=20>; rel=\"last\"");
                }

                if (continuation is not null)
                {
                    response.Headers.Add("x-ms-continuationtoken", continuation);
                }

                response.Headers.Location = location is null ? null : new Uri(location);
                return response;
            }));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Uri address = request.RequestUri!;
            Requests.Add(new Sent(request.Method, address, request.Headers.Authorization, request.Headers.UserAgent.ToString(), request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken)));
            if (IsOffline)
            {
                throw new HttpRequestException("No such host is known.");
            }

            return _rules.FirstOrDefault(r => address.PathAndQuery.StartsWith(r.Start, StringComparison.Ordinal)).Answer?.Invoke() ?? new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }
}
