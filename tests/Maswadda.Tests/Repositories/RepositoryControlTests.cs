using System.Net;
using System.Net.Http;
using System.Text;
using Maswadda.Application.Repositories;
using Xunit;

namespace Maswadda.Tests.Repositories;

/// <summary>Every change on GitHub through the one service that checks and asks, against a GitHub in memory.</summary>
public sealed class RepositoryControlTests : IAsyncLifetime
{
    private const string Head = "abc1234567890abc1234567890abc1234567890a";
    private const string Root = "/repos/octo/tools";
    private readonly GitHubKit _kit = new();
    private readonly RepositoryControlSwitch _on = new();
    private readonly List<RepositoryPlan> _asked = [];
    private Func<bool> _answer = () => true;

    private FakeGitHub Web => _kit.Web;

    public async Task InitializeAsync()
    {
        await _kit.SignInAsync();
        _on.TurnOn(GitHubKit.Tools);
        Web.Get($"{Root}/issues/7", """{"number":7,"title":"Crash at start","state":"open","comments":0}""");
        Web.Get($"{Root}/issues/7/comments", "[]");
        Web.Get($"{Root}/pulls/4", Pull());
        Web.Get($"{Root}/pulls/4/reviews", "[]");
        Web.Get($"{Root}/actions/runs/55", Run("completed", 1));
    }

    public Task DisposeAsync()
    {
        _kit.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task WithoutTheSwitch_NothingIsAskedOrSent_AndItIsForOneRepositoryOnly()
    {
        int before = Web.Requests.Count;
        Assert.Equal(RepositoryProblem.NotAllowed, (await RunAsync(new(RepositoryActionKind.CloseIssue) { Id = "7" }, new RepositoryControlSwitch())).Problem);
        _on.TurnOn(RepositoryAddress.Parse("https://github.com/octo/other")!);
        Assert.Equal(RepositoryProblem.NotAllowed, (await RunAsync(new(RepositoryActionKind.CloseIssue) { Id = "7" })).Problem);
        _on.TurnOff();
        Assert.Equal(RepositoryProblem.NotAllowed, (await RunAsync(new(RepositoryActionKind.CloseIssue) { Id = "7" })).Problem);
        Assert.Equal((before, 0), (Web.Requests.Count, _asked.Count));
        Assert.False(_kit.Control.CanControl(RepositoryService.AzureDevOps));
    }

    [Fact]
    public async Task EachChange_SaysExactlyWhat_AndSendsOneRequest()
    {
        Web.Get($"{Root}/issues?state=all", "[]");
        Web.Get($"{Root}/pulls?state=open", "[]");
        Web.Get($"{Root}/git/matching-refs/heads/feature/new", """[{"ref":"refs/heads/feature/new-one"}]""");
        Web.Get($"{Root}/git/ref/heads/main", $$$"""{"object":{"sha":"{{{Head}}}"}}""");
        Web.Get($"{Root}/releases", "[]");
        (RepositoryAction Action, HttpMethod Method, string Path, string Body, string Says)[] all =
        [
            (new(RepositoryActionKind.CreateIssue) { Title = "New", Text = "Body" }, HttpMethod.Post, "/issues", """{"title":"New","body":"Body"}""", "New issue: New"),
            (new(RepositoryActionKind.Comment) { Id = "7", Text = "Thanks" }, HttpMethod.Post, "/issues/7/comments", """{"body":"Thanks"}""", "Comment on #7 Crash at start:\n\nThanks"),
            (new(RepositoryActionKind.CloseIssue) { Id = "7" }, HttpMethod.Patch, "/issues/7", """{"state":"closed"}""", "Close Issue #7 Crash at start"),
            (new(RepositoryActionKind.CreatePullRequest) { Title = "Add", Text = "T", Branch = "feature/new", Target = "main" }, HttpMethod.Post, "/pulls", """{"title":"Add","body":"T","head":"feature/new","base":"main"}""", "feature/new → main"),
            (new(RepositoryActionKind.Approve) { Id = "4", Commit = Head }, HttpMethod.Post, "/pulls/4/reviews", $$"""{"commit_id":"{{Head}}","event":"APPROVE","body":""}""", "Commit abc1234"),
            (new(RepositoryActionKind.Merge) { Id = "4", Commit = Head, Method = RepositoryMergeMethod.Squash }, HttpMethod.Put, "/pulls/4/merge", $$"""{"sha":"{{Head}}","merge_method":"squash"}""", "Merge Pull request #4 Add it\nCommit abc1234, squashed"),
            (new(RepositoryActionKind.RerunBuild) { Id = "55" }, HttpMethod.Post, "/actions/runs/55/rerun", "{}", "every job of build #12 Fix it, branch main"),
            (new(RepositoryActionKind.RerunFailedJobs) { Id = "55" }, HttpMethod.Post, "/actions/runs/55/rerun-failed-jobs", "{}", "the failed jobs"),
            (new(RepositoryActionKind.CreateBranch) { Branch = "feature/new", Target = "main" }, HttpMethod.Post, "/git/refs", $$"""{"ref":"refs/heads/feature/new","sha":"{{Head}}"}""", "New branch feature/new, starting at main"),
            (new(RepositoryActionKind.CreateDraftRelease) { Title = "One", Text = "N", Branch = "v1.0.0", Target = "main" }, HttpMethod.Post, "/releases", """{"tag_name":"v1.0.0","target_commitish":"main","name":"One","body":"N","draft":true}""", "Draft release One")
        ];
        foreach ((RepositoryAction action, HttpMethod method, string path, string body, string says) in all)
        {
            Web.On(method, Root + path, _ => FakeGitHub.Json("""{"number":9}""", HttpStatusCode.Created));
            int before = Web.Snapshot().Count(r => r.Method != HttpMethod.Get);
            _asked.Clear();
            RepositoryResult<RepositoryDone> result = await RunAsync(action);
            Assert.True(result.Value is { WasDoneBefore: false }, $"{action.Kind}: {result.Message}");
            Assert.StartsWith("https://github.com/octo/tools/", result.Value!.WebAddress, StringComparison.Ordinal);
            (HttpMethod sentBy, Uri address, string? token, string sent) = Assert.Single(Web.Snapshot().Where(r => r.Method != HttpMethod.Get).Skip(before));
            Assert.Equal((method, Root + path, GitHubKit.Access, body), (sentBy, address.AbsolutePath, token, sent));
            RepositoryPlan plan = Assert.Single(_asked);
            Assert.Contains(says, plan.Message, StringComparison.Ordinal);
            Assert.EndsWith("\n\nRepository: octo/tools on GitHub\nAccount: sara", plan.Message, StringComparison.Ordinal);
        }

        Web.Get($"{Root}/issues/7", """{"number":7,"title":"Crash at start","state":"closed"}""");
        Web.On(HttpMethod.Patch, $"{Root}/issues/7", _ => FakeGitHub.Json("{}"));
        Assert.NotNull((await RunAsync(new(RepositoryActionKind.ReopenIssue) { Id = "7" })).Value);
        Web.Get($"{Root}/actions/runs/55", Run("in_progress", 1));
        Web.Post($"{Root}/actions/runs/55/cancel", "{}", HttpStatusCode.Accepted);
        Assert.NotNull((await RunAsync(new(RepositoryActionKind.CancelBuild) { Id = "55" })).Value);
        Assert.Equal(12, Web.Snapshot().Count(r => r.Method != HttpMethod.Get && r.Address.Host == "api.github.com"));
    }

    [Fact]
    public async Task No_OrASwitchOrAccountThatChangesWhileItIsAsked_SendsNothing()
    {
        var merge = new RepositoryAction(RepositoryActionKind.Merge) { Id = "4", Commit = Head };
        _answer = () => false;
        Assert.Equal(new RepositoryResult<RepositoryDone>(null), await RunAsync(merge));

        _answer = () =>
        {
            Web.Get("/user", """{"login":"someone-else"}""");
            return true;
        };
        Assert.Contains("now someone-else, not sara", (await RunAsync(merge)).Message, StringComparison.Ordinal);

        Web.Get("/user", """{"login":"sara"}""");
        _answer = () =>
        {
            Web.Get($"{Root}/pulls/4", Pull(sha: "fff1234567890"));
            return true;
        };
        Assert.Contains("newer commits", (await RunAsync(merge)).Message, StringComparison.Ordinal);

        Web.Get($"{Root}/pulls/4", Pull());
        _answer = () =>
        {
            _on.TurnOff();
            return true;
        };
        Assert.Equal(RepositoryProblem.NotAllowed, (await RunAsync(merge)).Problem);
        AssertNothingSent();
    }

    [Theory]
    [InlineData("fff1234567890", "open", "null", "false", "newer commits")]
    [InlineData(Head, "closed", "null", "false", "closed")]
    [InlineData(Head, "open", "false", "false", "conflicts")]
    [InlineData(Head, "open", "true", "true", "draft")]
    public async Task AMergeThatCannotBe_IsRefusedBeforeTheQuestion(string sha, string state, string mergeable, string draft, string words)
    {
        Web.Get($"{Root}/pulls/4", Pull(sha, state, mergeable, draft));
        RepositoryResult<RepositoryDone> result = await RunAsync(new(RepositoryActionKind.Merge) { Id = "4", Commit = Head });
        Assert.Equal(RepositoryProblem.Conflict, result.Problem);
        Assert.Contains(words, result.Message, StringComparison.Ordinal);
        Assert.Empty(_asked);
        AssertNothingSent();
    }

    [Theory]
    [InlineData(409, "Head branch was modified. Review and try the merge again.", RepositoryProblem.Conflict, "changed on GitHub")]
    [InlineData(405, "At least 1 approving review is required.", RepositoryProblem.Conflict, "protected")]
    [InlineData(403, "Resource not accessible by integration", RepositoryProblem.NoAccess, "\"Contents: Read and write\"")]
    [InlineData(404, "Not Found", RepositoryProblem.NotFound, "Choose repositories")]
    [InlineData(307, "Moved", RepositoryProblem.Conflict, "has moved")]
    public async Task WhatGitHubRefuses_IsSaidClearly(int status, string message, RepositoryProblem problem, string words)
    {
        Web.On(HttpMethod.Put, $"{Root}/pulls/4/merge", _ =>
        {
            HttpResponseMessage answer = FakeGitHub.Json($$"""{"message":"{{message}}"}""", (HttpStatusCode)status);
            answer.Headers.Location = status == 307 ? new Uri("https://api.github.com/repositories/1/pulls/4/merge") : null;
            return answer;
        });
        RepositoryResult<RepositoryDone> result = await RunAsync(new(RepositoryActionKind.Merge) { Id = "4", Commit = Head });
        Assert.Equal(problem, result.Problem);
        Assert.Contains(words, result.Message, StringComparison.Ordinal);
        Assert.Equal(1, Web.Count(HttpMethod.Put, "/merge"));
        if (status is 405 or 409)
        {
            Assert.Contains(message, result.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TheRateLimitAndNoNetwork_AreSaid_AndCountAsNotDone()
    {
        Web.On(HttpMethod.Patch, $"{Root}/issues/7", _ => FakeGitHub.Json("{}", HttpStatusCode.Forbidden, ("Retry-After", "60")));
        RepositoryResult<RepositoryDone> limited = await RunAsync(new(RepositoryActionKind.CloseIssue) { Id = "7" });
        Assert.Equal(RepositoryProblem.RateLimit, limited.Problem);
        _answer = () => Web.IsOffline = true;
        Assert.Equal(RepositoryProblem.Offline, (await RunAsync(new(RepositoryActionKind.CloseIssue) { Id = "7" })).Problem);
    }

    [Fact]
    public async Task ALostAnswer_IsUnsure_AndTheNextTryLooksFirst()
    {
        // The comment arrives, its answer does not.
        string comments = """[{"id":1,"user":{"login":"sara"},"body":"Again"},{"id":2,"user":{"login":"sam"},"body":"Again"}]""";
        Web.On(HttpMethod.Get, $"{Root}/issues/7/comments", _ => FakeGitHub.Json(comments));
        Web.On(HttpMethod.Post, $"{Root}/issues/7/comments", _ =>
        {
            comments = comments[..^1] + """,{"id":3,"user":{"login":"sara"},"body":"Again"}]""";
            return FakeGitHub.Json("{}", HttpStatusCode.Created);
        });
        Web.LoseAnswerOf = HttpMethod.Post;
        var comment = new RepositoryAction(RepositoryActionKind.Comment) { Id = "7", Text = "Again" };
        RepositoryResult<RepositoryDone> first = await RunAsync(comment);
        Assert.Equal(RepositoryProblem.Unsure, first.Problem);
        Assert.Contains("may have happened or not", first.Message, StringComparison.Ordinal);

        _asked.Clear();
        RepositoryResult<RepositoryDone> second = await RunAsync(comment);
        Assert.True(second.Value is { WasDoneBefore: true }, second.Message);
        Assert.Empty(_asked);
        Assert.Equal(1, Web.Count(HttpMethod.Post, "/comments"));

        // Wanted once more on purpose, it is sent.
        Assert.False((await RunAsync(comment)).Value!.WasDoneBefore);
        Assert.Equal(2, Web.Count(HttpMethod.Post, "/comments"));
    }

    [Fact]
    public async Task AMergeWithALostAnswer_IsNotDoneTwice_AndAServerErrorIsUnsureToo()
    {
        bool isMerged = false;
        Web.On(HttpMethod.Get, $"{Root}/pulls/4", _ => FakeGitHub.Json(isMerged ? """{"number":4,"title":"Add it","state":"closed","merged":true}""" : Pull()));
        Web.On(HttpMethod.Put, $"{Root}/pulls/4/merge", _ =>
        {
            isMerged = true;
            return FakeGitHub.Json("bad gateway", HttpStatusCode.BadGateway);
        });
        var merge = new RepositoryAction(RepositoryActionKind.Merge) { Id = "4", Commit = Head };
        Assert.Equal(RepositoryProblem.Unsure, (await RunAsync(merge)).Problem);
        Assert.True((await RunAsync(merge)).Value!.WasDoneBefore);
        Assert.Equal(1, Web.Count(HttpMethod.Put, "/merge"));

        // A build that was started again without an answer: its attempt says so.
        int attempt = 1;
        Web.On(HttpMethod.Get, $"{Root}/actions/runs/55", _ => FakeGitHub.Json(Run(attempt == 1 ? "completed" : "queued", attempt)));
        Web.On(HttpMethod.Post, $"{Root}/actions/runs/55/rerun", _ =>
        {
            attempt++;
            return FakeGitHub.Json("{}", HttpStatusCode.Created);
        });
        Web.LoseAnswerOf = HttpMethod.Post;
        Assert.Equal(RepositoryProblem.Unsure, (await RunAsync(new(RepositoryActionKind.RerunBuild) { Id = "55" })).Problem);
        Assert.True((await RunAsync(new(RepositoryActionKind.RerunBuild) { Id = "55" })).Value!.WasDoneBefore);
        Assert.Equal(1, Web.Count(HttpMethod.Post, "/rerun"));
    }

    [Fact]
    public async Task ADoubleClick_IsOneChange_AndWhatIsAlreadySoIsNotSent()
    {
        Web.On(HttpMethod.Patch, $"{Root}/issues/7", _ => FakeGitHub.Json("{}"));
        var asked = new TaskCompletionSource<bool>();
        var close = new RepositoryAction(RepositoryActionKind.CloseIssue) { Id = "7" };
        Task<RepositoryResult<RepositoryDone>> first = _kit.Control.RunAsync(_on, GitHubKit.Tools, close, (_, _) => asked.Task);
        await TestDoubles.Eventually.TrueAsync(() => Web.Count(HttpMethod.Get, "/issues/7") > 0);
        Assert.Contains("being done already", (await RunAsync(close with { })).Message, StringComparison.Ordinal);
        asked.SetResult(true);
        Assert.NotNull((await first).Value);
        Assert.Equal(1, Web.Count(HttpMethod.Patch, "/issues/7"));

        Web.Get($"{Root}/issues/7", """{"number":7,"title":"Crash","state":"closed"}""");
        Assert.True((await RunAsync(close)).Value!.WasDoneBefore);
        Web.Get($"{Root}/pulls/4/reviews", $$"""[{"user":{"login":"Sara"},"state":"APPROVED","commit_id":"{{Head}}"}]""");
        Assert.True((await RunAsync(new(RepositoryActionKind.Approve) { Id = "4", Commit = Head })).Value!.WasDoneBefore);
        Web.Get($"{Root}/pulls/4", Pull(author: "SARA"));
        Assert.Contains("your own pull request", (await RunAsync(new(RepositoryActionKind.Approve) { Id = "4", Commit = Head })).Message, StringComparison.Ordinal);
        Web.Get($"{Root}/git/matching-refs/heads/new", """[{"ref":"refs/heads/new"}]""");
        Assert.Contains("already a branch new", (await RunAsync(new(RepositoryActionKind.CreateBranch) { Branch = "new", Target = "main" })).Message, StringComparison.Ordinal);
        Assert.Equal(1, Web.Snapshot().Count(r => r.Method != HttpMethod.Get && r.Address.Host == "api.github.com"));
    }

    [Theory]
    [InlineData("a b")]
    [InlineData("../user")]
    [InlineData("a..b")]
    [InlineData("-x")]
    [InlineData("a.lock")]
    [InlineData("a?ref=b")]
    [InlineData("a@{1}")]
    [InlineData("/a")]
    [InlineData("")]
    public async Task ANameThatIsNoBranch_IsRefusedHere(string name)
    {
        int before = Web.Requests.Count;
        Assert.Equal(RepositoryProblem.NotAllowed, (await RunAsync(new(RepositoryActionKind.CreateBranch) { Branch = name, Target = "main" })).Problem);
        Assert.Equal(RepositoryProblem.NotAllowed, (await RunAsync(new(RepositoryActionKind.CloseIssue) { Id = "7/../../x" })).Problem);
        Assert.Equal(RepositoryProblem.NotFound, (await _kit.Port.CompareAsync(GitHubKit.Tools, "main", name)).Problem);
        Assert.Equal(before, Web.Requests.Count);
    }

    [Fact]
    public async Task TheFailedStepsLog_IsReadWithoutTheToken_OnlyFromKnownServers_AndCutToItsEnd()
    {
        const string Stored = "https://productionresults.blob.core.windows.net/logs/1?sig=made-up-signature";
        Web.Get($"{Root}/actions/runs/55/jobs", """
            {"jobs":[{"id":1,"name":"lint","conclusion":"success"},
              {"id":2,"name":"build","conclusion":"failure","steps":[{"name":"Restore","conclusion":"success"},
                {"name":"Test","conclusion":"failure","started_at":"2026-12-01T10:00:10Z","completed_at":"2026-12-01T10:00:20Z"}]}]}
            """);
        Redirect(Stored);
        string big = string.Concat(Enumerable.Range(0, 5000).Select(i => $"2026-12-01T10:00:12.5Z line {i}\n"));
        Web.Get("https://productionresults.blob.core.windows.net/", "placeholder");
        Web.On(HttpMethod.Get, "https://productionresults.blob.core.windows.net/", _ => new HttpResponseMessage
        {
            Content = new StringContent($"\uFEFF2026-12-01T10:00:01.1Z restoring\n{big}2026-12-01T10:00:20.9Z \u001b[31mFailed\u001b[0m \u202eTests\n2026-12-01T10:00:30Z cleaning\n", Encoding.UTF8, "text/plain")
        });

        RepositoryText log = (await _kit.Port.GetFailedLogAsync(GitHubKit.Tools, "55")).Value!;
        Assert.Equal(("build › Test", true), (log.Title, log.IsCut));
        Assert.EndsWith("line 4999\nFailed Tests", log.Text, StringComparison.Ordinal);
        Assert.InRange(log.Text.Length, 15_000, 20_000);
        Assert.Null(Web.Snapshot()[^1].Token);

        foreach (string elsewhere in (string[])["https://example.com/log", "http://productionresults.blob.core.windows.net/log", "https://blob.core.windows.net.example.com/log", "https://x@a.blob.core.windows.net/log"])
        {
            Redirect(elsewhere);
            int before = Web.Requests.Count;
            RepositoryResult<RepositoryText> refused = await _kit.Port.GetFailedLogAsync(GitHubKit.Tools, "55");
            Assert.Contains("does not know", refused.Message, StringComparison.Ordinal);
            Assert.Equal(before + 2, Web.Requests.Count);
        }

        Redirect(Stored);
        Web.On(HttpMethod.Get, "https://productionresults.blob.core.windows.net/", _ => throw new HttpRequestException($"Failed: {Stored}"));
        Assert.DoesNotContain("signature", (await _kit.Port.GetFailedLogAsync(GitHubKit.Tools, "55")).Message, StringComparison.Ordinal);

        void Redirect(string to) => Web.On(HttpMethod.Get, $"{Root}/actions/jobs/2/logs", _ =>
        {
            HttpResponseMessage answer = FakeGitHub.Json(string.Empty, HttpStatusCode.Found);
            answer.Headers.Location = new Uri(to);
            return answer;
        });
    }

    [Fact]
    public async Task TheTopLine_BranchesReleasesAndComparisons()
    {
        Web.Get(Root, """{"default_branch":"main","open_issues_count":7,"allow_merge_commit":false,"allow_squash_merge":true,"allow_rebase_merge":false}""");
        Web.On(HttpMethod.Get, $"{Root}/pulls?state=open&per_page=1", _ => FakeGitHub.Json("[{}]", HttpStatusCode.OK,
            ("Link", "<https://api.github.com/repositories/1/pulls?state=open&per_page=1&page=2>; rel=\"next\", <https://api.github.com/repositories/1/pulls?state=open&per_page=1&page=3>; rel=\"last\"")));
        Web.Get($"{Root}/actions/runs?branch=main", """{"workflow_runs":[{"name":"CI","status":"completed","conclusion":"success"}]}""");
        RepositoryOverview top = (await _kit.Port.GetOverviewAsync(GitHubKit.Tools)).Value!;
        Assert.Equal(("main", 4, 3, "Success"), (top.Branch, top.OpenIssues, top.OpenPullRequests, top.LastBuild!.State));
        Assert.Equal([RepositoryMergeMethod.Squash], top.MergeMethods);

        Web.Get($"{Root}/branches", """[{"name":"feature/a","protected":true},{"name":"../../evil"}]""");
        RepositoryItem branch = Assert.Single((await _kit.Port.GetPageAsync(GitHubKit.Tools, new(RepositoryTab.Branches, default))).Value!.Items);
        Assert.Equal(("feature/a", "Protected", "https://github.com/octo/tools/tree/feature/a"), (branch.Id, branch.State, branch.WebAddress));

        Web.Get($"{Root}/compare/main...feature%2Fa", """
            {"ahead_by":2,"behind_by":1,"commits":[{"sha":"1234567890","commit":{"message":"Fix it\n\nmore"}}],
             "files":[{"filename":"a.cs","status":"modified","additions":1,"deletions":0,"patch":"@@ -1 +1 @@\n+new"}]}
            """);
        RepositoryDetails compared = (await _kit.Port.GetDetailsAsync(GitHubKit.Tools, RepositoryTab.Branches, "feature/a")).Value!;
        Assert.Contains("1234567  Fix it", compared.Text, StringComparison.Ordinal);
        Assert.Contains("a.cs  (modified, +1 -0)", compared.Text, StringComparison.Ordinal);
        Assert.Equal(["feature/a compared with main", "2 commits ahead, 1 behind"], compared.Facts);

        Web.Get($"{Root}/releases", """[{"id":5,"tag_name":"v1","name":"","draft":true},{"id":6,"tag_name":"v0","name":"Zero","draft":false}]""");
        IReadOnlyList<RepositoryItem> releases = (await _kit.Port.GetPageAsync(GitHubKit.Tools, new(RepositoryTab.Releases, default))).Value!.Items;
        Assert.Equal([("v1", "Draft", "https://github.com/octo/tools/releases"), ("Zero", "Published", "https://github.com/octo/tools/releases/tag/v0")], releases.Select(r => (r.Title, r.State, r.WebAddress)));
        Assert.All(Web.Snapshot().Where(r => r.Address.Host == "api.github.com"), r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    private Task<RepositoryResult<RepositoryDone>> RunAsync(RepositoryAction action, RepositoryControlSwitch? control = null) =>
        _kit.Control.RunAsync(control ?? _on, GitHubKit.Tools, action, (plan, _) =>
        {
            _asked.Add(plan);
            return Task.FromResult(_answer());
        });

    private void AssertNothingSent() => Assert.DoesNotContain(Web.Snapshot(), r => r.Method != HttpMethod.Get && r.Address.Host == "api.github.com");

    private static string Pull(string sha = Head, string state = "open", string mergeable = "null", string draft = "false", string author = "sam") =>
        $$$"""{"number":4,"title":"Add it","state":"{{{state}}}","draft":{{{draft}}},"merged":false,"mergeable":{{{mergeable}}},"user":{"login":"{{{author}}}"},"head":{"ref":"feature","sha":"{{{sha}}}"},"base":{"ref":"main"}}""";

    private static string Run(string status, int attempt) =>
        $$"""{"id":55,"run_number":12,"run_attempt":{{attempt}},"name":"CI","display_title":"Fix it","status":"{{status}}","conclusion":null,"head_branch":"main"}""";
}
