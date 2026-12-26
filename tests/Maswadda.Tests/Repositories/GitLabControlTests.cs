using System.Net;
using System.Net.Http;
using Maswadda.Application.Repositories;
using Xunit;

namespace Maswadda.Tests.Repositories;

/// <summary>Every change on GitLab through the one service that checks and asks, against a GitLab in memory.</summary>
public sealed class GitLabControlTests : IAsyncLifetime
{
    private static readonly string Root = GitLabKit.Root();
    private readonly GitLabKit _kit = new();
    private readonly RepositoryControlSwitch _on = new();
    private readonly List<RepositoryPlan> _asked = [];

    private FakeGitHub Web => _kit.Web;

    public async Task InitializeAsync()
    {
        await _kit.SignInAsync();
        _on.TurnOn(GitLabKit.Tools);
        Web.Get($"{Root}/issues/7", Issue("opened"));
        Web.Get($"{Root}/issues/7/notes", "[]");
        Web.Get($"{Root}/issues?scope=created_by_me", "[]");
        Web.Get($"{Root}/merge_requests/4", Request());
        Web.Get($"{Root}/merge_requests/4/notes", "[]");
        Web.Get($"{Root}/merge_requests/4/approvals", """{"user_has_approved":false,"user_can_approve":true}""");
        Web.Get($"{Root}/merge_requests?state=opened", "[]");
        Web.Get($"{Root}/pipelines/55", Pipeline("failed"));
        Web.Get($"{Root}/pipelines/55/jobs", """[{"id":1,"status":"failed"}]""");
    }

    public Task DisposeAsync()
    {
        _kit.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task EachChange_SaysExactlyWhat_AndSendsOneRequest()
    {
        const string Head = GitLabKit.Head;
        (RepositoryAction Action, HttpMethod Method, string Path, string Body, string Says)[] all =
        [
            (new(RepositoryActionKind.CreateIssue) { Title = "New", Text = "Body" }, HttpMethod.Post, "/issues", """{"title":"New","description":"Body"}""", "New issue: New"),
            (new(RepositoryActionKind.Comment) { Id = "7", Text = "See /usr/bin" }, HttpMethod.Post, "/issues/7/notes", """{"body":"See /usr/bin"}""", "Comment on #7 Crash:\n\nSee /usr/bin"),
            (new(RepositoryActionKind.Comment) { Id = "4", Text = "Good", OnPullRequest = true }, HttpMethod.Post, "/merge_requests/4/notes", """{"body":"Good"}""", "Comment on !4 Add it"),
            (new(RepositoryActionKind.CloseIssue) { Id = "7" }, HttpMethod.Put, "/issues/7", """{"state_event":"close"}""", "Close Issue #7 Crash"),
            (new(RepositoryActionKind.CreatePullRequest) { Title = "Add", Text = "T", Branch = "feature/new", Target = "main" }, HttpMethod.Post, "/merge_requests", """{"title":"Add","description":"T","source_branch":"feature/new","target_branch":"main"}""", "New merge request: Add\nfeature/new → main"),
            (new(RepositoryActionKind.Approve) { Id = "4", Commit = Head }, HttpMethod.Post, "/merge_requests/4/approve", $$"""{"sha":"{{Head}}"}""", "Commit abc1234"),
            (new(RepositoryActionKind.Merge) { Id = "4", Commit = Head, Method = RepositoryMergeMethod.Squash }, HttpMethod.Put, "/merge_requests/4/merge", $$"""{"sha":"{{Head}}","squash":true,"should_remove_source_branch":false}""", "Merge Merge request !4 Add it\nInto main\nCommit abc1234, squashed"),
            (new(RepositoryActionKind.RerunFailedJobs) { Id = "55" }, HttpMethod.Post, "/pipelines/55/retry", "{}", "the failed jobs of pipeline #55"),
            (new(RepositoryActionKind.CreateBranch) { Branch = "feature/new", Target = "main" }, HttpMethod.Post, "/repository/branches", """{"branch":"feature/new","ref":"main"}""", "New branch feature/new, starting at main"),
            (new(RepositoryActionKind.CreateRelease) { Title = "One", Text = "N", Branch = "v1.0.0", Target = "main" }, HttpMethod.Post, "/releases", """{"tag_name":"v1.0.0","ref":"main","name":"One","description":"N"}""", "New tag v1.0.0, made from main\n\nThis is not a draft: GitLab has none. Everyone who can see the project sees the release at once.")
        ];
        foreach ((RepositoryAction action, HttpMethod method, string path, string body, string says) in all)
        {
            Web.On(method, Root + path, _ => FakeGitHub.Json("""{"iid":9}""", HttpStatusCode.Created));
            int before = Changes().Length;
            _asked.Clear();
            RepositoryResult<RepositoryDone> result = await RunAsync(action);
            Assert.True(result.Value is { WasDoneBefore: false }, $"{action.Kind}: {result.Message}");
            Assert.StartsWith("https://gitlab.com/octo/web/tools/-/", result.Value!.WebAddress, StringComparison.Ordinal);
            (HttpMethod sentBy, Uri address, string? token, string sent) = Assert.Single(Changes().Skip(before));
            Assert.Equal((method, Root + path, GitLabKit.Access, body), (sentBy, address.AbsoluteUri, token, sent));
            RepositoryPlan plan = Assert.Single(_asked);
            Assert.Contains(says, plan.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("pull request", plan.Title + plan.Message + plan.ConfirmLabel, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith("\n\nRepository: octo/web/tools on GitLab\nAccount: sara", plan.Message, StringComparison.Ordinal);
        }

        Web.Get($"{Root}/issues/7", Issue("closed"));
        Web.On(HttpMethod.Put, $"{Root}/issues/7", _ => FakeGitHub.Json("{}"));
        Assert.NotNull((await RunAsync(new(RepositoryActionKind.ReopenIssue) { Id = "7" })).Value);
        Web.Get($"{Root}/pipelines/55", Pipeline("running"));
        Web.Post($"{Root}/pipelines/55/cancel", "{}");
        Assert.NotNull((await RunAsync(new(RepositoryActionKind.CancelBuild) { Id = "55" })).Value);
        Assert.Equal(12, Changes().Length);
    }

    [Fact]
    public async Task OffByDefault_AndWhatGitLabDoesNotHaveIsRefused()
    {
        var close = new RepositoryAction(RepositoryActionKind.CloseIssue) { Id = "7" };
        Assert.Equal(RepositoryProblem.NotAllowed, (await _kit.Control.RunAsync(new RepositoryControlSwitch(), GitLabKit.Tools, close, AskAsync)).Problem);

        // The same path on another server is another project.
        Assert.Equal(RepositoryProblem.NotAllowed, (await _kit.Control.RunAsync(_on, GitLabKit.Own, close, AskAsync)).Problem);
        Assert.Contains("no such change", (await RunAsync(new(RepositoryActionKind.CreateDraftRelease) { Branch = "v1", Target = "main" })).Message, StringComparison.Ordinal);
        Assert.Contains("no such change", (await RunAsync(new(RepositoryActionKind.RerunBuild) { Id = "55" })).Message, StringComparison.Ordinal);
        Assert.Empty(Changes());
        Assert.Empty(_asked);
    }

    [Theory]
    [InlineData("/merge")]
    [InlineData("Thanks\r\n  /close\r\nbye")]
    [InlineData("x\n/assign @sam")]
    public async Task ALineThatGitLabWouldRunAsACommand_IsNotSent(string text)
    {
        foreach (RepositoryAction action in (RepositoryAction[])[new(RepositoryActionKind.Comment) { Id = "7", Text = text }, new(RepositoryActionKind.CreateIssue) { Title = "T", Text = text }])
        {
            Assert.Contains("as a command", (await RunAsync(action)).Message, StringComparison.Ordinal);
        }

        Assert.Empty(_asked);
        Assert.Empty(Changes());
    }

    [Theory]
    [InlineData("fff1234567890", "opened", "false", "false", "newer commits")]
    [InlineData(GitLabKit.Head, "closed", "false", "false", "closed")]
    [InlineData(GitLabKit.Head, "opened", "true", "false", "conflicts")]
    [InlineData(GitLabKit.Head, "opened", "false", "true", "draft")]
    public async Task AMergeThatCannotBe_IsRefusedBeforeTheQuestion(string sha, string state, string conflicts, string draft, string words)
    {
        Web.Get($"{Root}/merge_requests/4", Request(sha, state, conflicts, draft));
        RepositoryResult<RepositoryDone> result = await RunAsync(new(RepositoryActionKind.Merge) { Id = "4", Commit = GitLabKit.Head });
        Assert.Equal(RepositoryProblem.Conflict, result.Problem);
        Assert.Contains(words, result.Message, StringComparison.Ordinal);
        Assert.Empty(_asked);
        Assert.Empty(Changes());
    }

    [Theory]
    [InlineData(409, """{"message":"SHA does not match HEAD of source branch: abc"}""", RepositoryProblem.Conflict, "SHA does not match")]
    [InlineData(405, """{"message":"405 Method Not Allowed"}""", RepositoryProblem.Conflict, "does not allow this now")]
    [InlineData(401, """{"message":"401 Unauthorized"}""", RepositoryProblem.NoAccess, "did not let your account")]
    [InlineData(403, """{"error":"insufficient_scope"}""", RepositoryProblem.NoAccess, "scope \"api\"")]
    [InlineData(400, """{"message":{"title":["can't be blank"]}}""", RepositoryProblem.Conflict, "Title can't be blank")]
    [InlineData(422, """{"message":["Another open merge request already exists"]}""", RepositoryProblem.Conflict, "already exists")]
    public async Task WhatGitLabRefuses_IsSaidClearly(int status, string answer, RepositoryProblem problem, string words)
    {
        Web.Post("https://gitlab.com/oauth/token", GitLabKit.Pair(GitLabKit.Access2, GitLabKit.Refresh2));
        Web.On(HttpMethod.Put, $"{Root}/merge_requests/4/merge", _ => FakeGitHub.Json(answer, (HttpStatusCode)status));
        RepositoryResult<RepositoryDone> result = await RunAsync(new(RepositoryActionKind.Merge) { Id = "4", Commit = GitLabKit.Head });
        Assert.Equal(problem, result.Problem);
        Assert.Contains(words, result.Message, StringComparison.Ordinal);
        Assert.All(GitLabKit.Secrets, s => Assert.DoesNotContain(s, result.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ALostAnswer_IsNeverSentAgainByItself_AndTheNextTryLooksFirst()
    {
        // A pipeline has no attempt number: the new job tells.
        Web.On(HttpMethod.Post, $"{Root}/pipelines/55/retry", _ =>
        {
            Web.Get($"{Root}/pipelines/55", Pipeline("running"));
            Web.Get($"{Root}/pipelines/55/jobs", """[{"id":2,"status":"running"}]""");
            return FakeGitHub.Json("{}");
        });
        await LostAsync(new(RepositoryActionKind.RerunFailedJobs) { Id = "55" });

        Web.Get($"{Root}/releases/v1", """{"message":"404 Not Found"}""", HttpStatusCode.NotFound);
        Web.On(HttpMethod.Post, $"{Root}/releases", _ =>
        {
            Web.Get($"{Root}/releases/v1", """{"tag_name":"v1"}""");
            return FakeGitHub.Json("{}");
        });
        await LostAsync(new(RepositoryActionKind.CreateRelease) { Branch = "v1", Target = "main" });

        Web.On(HttpMethod.Post, $"{Root}/issues/7/notes", _ =>
        {
            Web.Get($"{Root}/issues/7/notes", """[{"id":3,"author":{"username":"sara"},"body":"Again"}]""");
            return FakeGitHub.Json("{}");
        });
        await LostAsync(new(RepositoryActionKind.Comment) { Id = "7", Text = "Again" });

        async Task LostAsync(RepositoryAction action)
        {
            Web.LoseAnswerOf = HttpMethod.Post;
            int before = Changes().Length;
            Assert.Equal(RepositoryProblem.Unsure, (await RunAsync(action)).Problem);
            RepositoryResult<RepositoryDone> second = await RunAsync(action);
            Assert.True(second.Value is { WasDoneBefore: true }, second.Message);
            Assert.Equal(before + 1, Changes().Length);
        }
    }

    [Fact]
    public async Task WhatIsAlreadySo_IsNotSent_AndAnExistingTagIsSaid()
    {
        Web.Get($"{Root}/merge_requests/4/approvals", """{"user_has_approved":true,"user_can_approve":false}""");
        Assert.True((await RunAsync(new(RepositoryActionKind.Approve) { Id = "4", Commit = GitLabKit.Head })).Value!.WasDoneBefore);
        Web.Get($"{Root}/merge_requests/4/approvals", """{"user_has_approved":false,"user_can_approve":false}""");
        Assert.Contains("does not let you approve", (await RunAsync(new(RepositoryActionKind.Approve) { Id = "4", Commit = GitLabKit.Head })).Message, StringComparison.Ordinal);
        Web.Get($"{Root}/merge_requests/4", Request(state: "merged"));
        Assert.True((await RunAsync(new(RepositoryActionKind.Merge) { Id = "4", Commit = GitLabKit.Head })).Value!.WasDoneBefore);
        Web.Get($"{Root}/repository/branches/new", """{"name":"new"}""");
        Assert.Contains("already a branch new", (await RunAsync(new(RepositoryActionKind.CreateBranch) { Branch = "new", Target = "main" })).Message, StringComparison.Ordinal);
        Assert.Empty(Changes());

        Web.Get($"{Root}/repository/tags/v3", """{"name":"v3"}""");
        Web.Post($"{Root}/releases", "{}", HttpStatusCode.Created);
        _asked.Clear();
        await RunAsync(new(RepositoryActionKind.CreateRelease) { Branch = "v3", Target = "main" });
        Assert.Contains("Tag v3, which is already there: the release is of its commit, not of main", Assert.Single(_asked).Message, StringComparison.Ordinal);
    }

    private (HttpMethod Method, Uri Address, string? Token, string Body)[] Changes() =>
        [.. Web.Snapshot().Where(r => r.Method != HttpMethod.Get && r.Address.AbsolutePath.StartsWith("/api/", StringComparison.Ordinal))];

    private Task<RepositoryResult<RepositoryDone>> RunAsync(RepositoryAction action) => _kit.Control.RunAsync(_on, GitLabKit.Tools, action, AskAsync);

    private Task<bool> AskAsync(RepositoryPlan plan, CancellationToken ct)
    {
        _asked.Add(plan);
        return Task.FromResult(true);
    }

    private static string Issue(string state) => $$"""{"iid":7,"title":"Crash","state":"{{state}}"}""";

    private static string Request(string sha = GitLabKit.Head, string state = "opened", string conflicts = "false", string draft = "false") =>
        $$"""{"iid":4,"title":"Add it","state":"{{state}}","draft":{{draft}},"has_conflicts":{{conflicts}},"sha":"{{sha}}","source_branch":"feature","target_branch":"main"}""";

    private static string Pipeline(string status) => $$"""{"id":55,"status":"{{status}}","ref":"main"}""";
}
