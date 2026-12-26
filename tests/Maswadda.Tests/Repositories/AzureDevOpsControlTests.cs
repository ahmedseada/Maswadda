using System.Net;
using System.Net.Http;
using Maswadda.Application.Repositories;
using Xunit;

namespace Maswadda.Tests.Repositories;

/// <summary>Every change on Azure DevOps through the one service that checks and asks, against one in memory.</summary>
public sealed class AzureDevOpsControlTests : IAsyncLifetime
{
    private const string Root = AzureDevOpsKit.Root;
    private const string Git = AzureDevOpsKit.Git;
    private const string Head = AzureDevOpsKit.Head;
    private const string BugType = """
        {"name":"Bug","states":[{"name":"New","category":"Proposed"},{"name":"Doing","category":"InProgress"},{"name":"Shipped","category":"Completed"},{"name":"Done","category":"Completed"},{"name":"Cut","category":"Removed"}],
         "transitions":{"New":[{"to":"New"},{"to":"Doing"},{"to":"Done"},{"to":"Cut"}],"Done":[{"to":"Doing"}],"Cut":[]}}
        """;

    private readonly AzureDevOpsKit _kit = new();
    private readonly RepositoryControlSwitch _on = new();
    private readonly List<RepositoryPlan> _asked = [];
    private Action? _whileAsked;

    private FakeGitHub Web => _kit.Web;

    public async Task InitializeAsync()
    {
        await _kit.SignInAsync();
        _on.TurnOn(AzureDevOpsKit.Web1);
        Web.Get($"{Root}/_apis/wit/workitems/7?", Item("New"));
        Web.Get($"{Root}/_apis/wit/workItems/7?", Item("New"));
        Web.Get($"{Root}/_apis/wit/workItems/7/comments?", """{"comments":[]}""");
        Web.Get($"{Root}/_apis/wit/workitemtypes/Bug?", BugType);
        Web.Get($"{Root}/_apis/wit/workitemtypecategories/Microsoft.RequirementCategory?", """{"defaultWorkItemType":{"name":"User Story"}}""");
        Web.Post($"{Root}/_apis/wit/wiql?", """{"workItems":[]}""");
        Web.Get($"{Git}/pullrequests/5?", Request());
        Web.Get($"{Git}/pullRequests/5/threads?", """{"value":[]}""");
        Web.Get($"{Git}/pullrequests?searchCriteria.status=active", """{"value":[]}""");
        Web.Get($"{Git}/refs?filter=heads%2Fmain&", $$"""{"value":[{"name":"refs/heads/main","objectId":"{{Head}}"},{"name":"refs/heads/main2","objectId":"0"}]}""");
        Web.Get($"{Git}/refs?filter=heads%2Fnew&", """{"value":[]}""");
        Web.Get($"{Root}/_apis/build/builds/8?", Build("completed", "failed"));
        Web.Get($"{Root}/_apis/build/builds?definitions=3&", """{"value":[]}""");
        Web.Get($"{Root}/_apis/build/builds/8/timeline?", """{"records":[{"type":"Stage","name":"Tests","identifier":"T","attempt":1,"result":"failed"},{"type":"Stage","name":"Build","identifier":"B","attempt":1,"result":"succeeded"}]}""");
    }

    public Task DisposeAsync()
    {
        _kit.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task EachChange_SaysExactlyWhat_AndSendsOneRequest()
    {
        (RepositoryAction Action, HttpMethod Method, string Path, string Body, string Says)[] all =
        [
            (new(RepositoryActionKind.CreateIssue) { Title = "It's new", Text = "a <b>\nc" }, HttpMethod.Post, $"{Root}/_apis/wit/workitems/$User%20Story?",
                """[{"op":"add","path":"/fields/System.Title","value":"It\u0027s new"},{"op":"add","path":"/fields/System.Description","value":"a \u0026lt;b\u0026gt;\u003Cbr\u003Ec"}]""", "New work item: It's new\nType: User Story\n\na <b>"),
            (new(RepositoryActionKind.Comment) { Id = "7", Text = "Me too" }, HttpMethod.Post, $"{Root}/_apis/wit/workItems/7/comments?", """{"text":"Me too"}""", "Comment on Bug #7 Crash:\n\nMe too"),
            (new(RepositoryActionKind.CloseIssue) { Id = "7" }, HttpMethod.Patch, $"{Root}/_apis/wit/workitems/7?", """[{"op":"test","path":"/rev","value":4},{"op":"add","path":"/fields/System.State","value":"Done"}]""", "Close Bug #7 Crash\nState: New → Done"),
            (new(RepositoryActionKind.Comment) { Id = "5", Text = "Good", OnPullRequest = true }, HttpMethod.Post, $"{Git}/pullRequests/5/threads?", """{"comments":[{"parentCommentId":0,"content":"Good","commentType":1}],"status":1}""", "Comment on !5 Add it"),
            (new(RepositoryActionKind.CreatePullRequest) { Title = "Add", Text = "T", Branch = "new", Target = "main" }, HttpMethod.Post, $"{Git}/pullrequests?", """{"sourceRefName":"refs/heads/new","targetRefName":"refs/heads/main","title":"Add","description":"T"}""", "New pull request: Add\nnew → main"),
            (new(RepositoryActionKind.Approve) { Id = "5", Commit = Head }, HttpMethod.Put, $"{Git}/pullRequests/5/reviewers/{AzureDevOpsKit.Me}?", $$"""{"id":"{{AzureDevOpsKit.Me}}","vote":10}""", "Commit abc1234"),
            (new(RepositoryActionKind.Merge) { Id = "5", Commit = Head, Method = RepositoryMergeMethod.RebaseMerge }, HttpMethod.Patch, $"{Git}/pullrequests/5?",
                $$$"""{"status":"completed","lastMergeSourceCommit":{"commitId":"{{{Head}}}"},"completionOptions":{"mergeStrategy":"rebaseMerge","deleteSourceBranch":false}}""", "Complete pull request !5 Add it\nInto main\nCommit abc1234, its commits rebased on the target, with a merge commit"),
            (new(RepositoryActionKind.RerunBuild) { Id = "8" }, HttpMethod.Post, $"{Root}/_apis/build/builds?api", $$$"""{"definition":{"id":3},"sourceBranch":"refs/heads/main","sourceVersion":"{{{Head}}}","templateParameters":{"os":"win"}}""", "CI 20261201.1, branch main, commit abc1234"),
            (new(RepositoryActionKind.RerunFailedJobs) { Id = "8" }, HttpMethod.Patch, $"{Root}/_apis/build/builds/8/stages/T?", """{"state":"retry","forceRetryAllJobs":false}""", "branch main, stage Tests"),
            (new(RepositoryActionKind.CreateBranch) { Branch = "new", Target = "main" }, HttpMethod.Post, $"{Git}/refs?", $$"""[{"name":"refs/heads/new","oldObjectId":"0000000000000000000000000000000000000000","newObjectId":"{{Head}}"}]""", "New branch new, starting at main")
        ];
        foreach ((RepositoryAction action, HttpMethod method, string path, string body, string says) in all)
        {
            Web.On(method, path, _ => FakeGitHub.Json("""{"id":9,"pullRequestId":9,"status":"completed","value":[{"success":true}]}"""));
            int before = Changes().Length;
            _asked.Clear();
            RepositoryResult<RepositoryDone> result = await RunAsync(action);
            Assert.True(result.Value is { WasDoneBefore: false }, $"{action.Kind}: {result.Message}");
            Assert.StartsWith("https://dev.azure.com/fabrikam/My%20Project/", result.Value!.WebAddress, StringComparison.Ordinal);
            (HttpMethod sentBy, Uri address, string? token, string sent) = Assert.Single(Changes().Skip(before));
            Assert.StartsWith(path, address.AbsoluteUri, StringComparison.Ordinal);
            Assert.Equal((method, AzureDevOpsKit.Access, body), (sentBy, token, sent));
            RepositoryPlan plan = Assert.Single(_asked);
            Assert.Contains(says, plan.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(" issue", plan.Title + plan.Message + plan.ConfirmLabel, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith("\n\nRepository: fabrikam/My Project/web on Azure DevOps\nAccount: sara@fabrikam.com", plan.Message, StringComparison.Ordinal);
        }

        Web.Get($"{Root}/_apis/wit/workitems/7?", Item("Done"));
        Assert.Contains("“Doing”", (await RunAsync(new(RepositoryActionKind.ReopenIssue) { Id = "7" })).Value!.Message, StringComparison.Ordinal);
        Web.Get($"{Root}/_apis/build/builds/8?", Build("inProgress", string.Empty));
        Web.On(HttpMethod.Patch, $"{Root}/_apis/build/builds/8?", _ => FakeGitHub.Json("{}"));
        Assert.NotNull((await RunAsync(new(RepositoryActionKind.CancelBuild) { Id = "8" })).Value);
        Assert.Equal("""{"status":"cancelling"}""", Changes()[^1].Body);
        Assert.Equal(12, Changes().Length);
    }

    [Fact]
    public async Task OffByDefault_AndReleasesAreRefused()
    {
        var close = new RepositoryAction(RepositoryActionKind.CloseIssue) { Id = "7" };
        Assert.Equal(RepositoryProblem.NotAllowed, (await _kit.Control.RunAsync(new RepositoryControlSwitch(), AzureDevOpsKit.Web1, close, AskAsync)).Problem);
        foreach (RepositoryActionKind kind in (RepositoryActionKind[])[RepositoryActionKind.CreateDraftRelease, RepositoryActionKind.CreateRelease])
        {
            Assert.Contains("no such change", (await RunAsync(new(kind) { Branch = "v1", Target = "main" })).Message, StringComparison.Ordinal);
        }

        Assert.Empty(_asked);
        Assert.Empty(Changes());
    }

    [Fact]
    public async Task WhatCanNotBeDoneNow_IsSaidBeforeTheQuestion()
    {
        await RefusedAsync(new(RepositoryActionKind.Merge) { Id = "5", Commit = new string('b', 40) }, "newer commits");
        Web.Get($"{Git}/pullrequests/5?", Request(more: ""","isDraft":true"""));
        await RefusedAsync(new(RepositoryActionKind.Merge) { Id = "5", Commit = Head }, "draft");
        Web.Get($"{Git}/pullrequests/5?", Request(more: ""","mergeStatus":"conflicts" """));
        await RefusedAsync(new(RepositoryActionKind.Merge) { Id = "5", Commit = Head }, "conflicts");
        Web.Get($"{Git}/pullrequests/5?", Request("abandoned"));
        await RefusedAsync(new(RepositoryActionKind.Approve) { Id = "5", Commit = Head }, "not active");
        Web.Get($"{Root}/_apis/wit/workitems/7?", Item("Cut"));
        await RefusedAsync(new(RepositoryActionKind.ReopenIssue) { Id = "7" }, "no step from “Cut”");
        Web.Get($"{Git}/refs?filter=heads%2Fmain3&", """{"value":[]}""");
        await RefusedAsync(new(RepositoryActionKind.CreateBranch) { Branch = "new", Target = "main3" }, "no branch main3");
        Web.Get($"{Root}/_apis/build/builds/8/timeline?", """{"records":[{"type":"Job","result":"failed"}]}""");
        await RefusedAsync(new(RepositoryActionKind.RerunFailedJobs) { Id = "8" }, "has no stages");
        Web.Get($"{Root}/_apis/build/builds/8?", Build("inProgress", string.Empty));
        await RefusedAsync(new(RepositoryActionKind.RerunBuild) { Id = "8" }, "still running");

        Web.Get($"{Git}/pullrequests/5?", Request(more: $$""","reviewers":[{"id":"{{AzureDevOpsKit.Me}}","vote":10}]"""));
        Assert.True((await RunAsync(new(RepositoryActionKind.Approve) { Id = "5", Commit = Head })).Value!.WasDoneBefore);
        Web.Get($"{Git}/pullrequests/5?", Request("completed"));
        Assert.True((await RunAsync(new(RepositoryActionKind.Merge) { Id = "5", Commit = Head })).Value!.WasDoneBefore);
        Assert.Empty(Changes());
    }

    [Fact]
    public async Task WhatChangesWhileTheQuestionIsOpen_IsNotSent()
    {
        _whileAsked = () => Web.Get($"{Root}/_apis/wit/workitems/7?", Item("Doing"));
        Web.Get($"{Root}/_apis/wit/workitemtypes/Bug?", BugType.Replace("\"Done\":[", "\"Doing\":[{\"to\":\"Shipped\"}],\"Done\":[", StringComparison.Ordinal));
        Assert.Contains("changed while the question was open", (await RunAsync(new(RepositoryActionKind.CloseIssue) { Id = "7" })).Message, StringComparison.Ordinal);
        _whileAsked = () => Web.Get($"{Git}/pullrequests/5?", Request().Replace(Head, new string('c', 40), StringComparison.Ordinal));
        Assert.Contains("newer commits", (await RunAsync(new(RepositoryActionKind.Merge) { Id = "5", Commit = Head })).Message, StringComparison.Ordinal);
        Assert.Empty(Changes());
    }

    [Fact]
    public async Task TheServicesNo_IsShown_AlsoWhenItSaysOkOrShowsItsSignInPage()
    {
        Web.On(HttpMethod.Patch, $"{Git}/pullrequests/5?", _ => FakeGitHub.Json("""{"message":"TF401179: a policy needs a review"}""", HttpStatusCode.Forbidden));
        Assert.Equal(RepositoryProblem.NoAccess, (await RunAsync(new(RepositoryActionKind.Merge) { Id = "5", Commit = Head })).Problem);
        Web.On(HttpMethod.Patch, $"{Git}/pullrequests/5?", _ => FakeGitHub.Json("""{"message":"It has moved on"}""", HttpStatusCode.Conflict));
        Assert.Contains("It has moved on", (await RunAsync(new(RepositoryActionKind.Merge) { Id = "5", Commit = Head })).Message, StringComparison.Ordinal);
        Web.On(HttpMethod.Patch, $"{Root}/_apis/wit/workitems/7?", _ => FakeGitHub.Json("""{"message":"Changed by somebody"}""", HttpStatusCode.PreconditionFailed));
        Assert.Equal(RepositoryProblem.Conflict, (await RunAsync(new(RepositoryActionKind.CloseIssue) { Id = "7" })).Problem);
        Web.Post($"{Git}/refs?", """{"value":[{"success":false,"updateStatus":"createBranchPermissionRequired"}]}""");
        Assert.Contains("“Create branch permission required”", (await RunAsync(new(RepositoryActionKind.CreateBranch) { Branch = "new", Target = "main" })).Message, StringComparison.Ordinal);

        // 203 with a page means "sign in", although it is a number of success.
        Web.On(HttpMethod.Post, $"{Root}/_apis/wit/workItems/7/comments?", _ => new HttpResponseMessage(HttpStatusCode.NonAuthoritativeInformation) { Content = new StringContent("<html>") });
        Assert.Equal(RepositoryProblem.TokenRefused, (await RunAsync(new(RepositoryActionKind.Comment) { Id = "7", Text = "x" })).Problem);
    }

    [Fact]
    public async Task ALostAnswer_DoesNotDoItTwice()
    {
        var comment = new RepositoryAction(RepositoryActionKind.Comment) { Id = "7", Text = "a < b\nMe too" };
        Web.Post($"{Root}/_apis/wit/workItems/7/comments?", "{}");
        _whileAsked = () => Web.LoseAnswerOf = HttpMethod.Post;
        Assert.Equal(RepositoryProblem.Unsure, (await RunAsync(comment)).Problem);
        _whileAsked = null;
        Web.Get($"{Root}/_apis/wit/workItems/7/comments?", $$$"""{"comments":[{"id":50,"text":"a &lt; b<br>Me too","createdBy":{"id":"{{{AzureDevOpsKit.Me}}}"}}]}""");
        Assert.True((await RunAsync(comment)).Value!.WasDoneBefore);
        Assert.Single(Changes());
    }

    private static string Item(string state) => $$$"""{"id":7,"rev":4,"fields":{"System.WorkItemType":"Bug","System.Title":"Crash","System.State":"{{{state}}}"}}""";

    private static string Request(string status = "active", string more = "") =>
        $$"""{"pullRequestId":5,"title":"Add it","status":"{{status}}","targetRefName":"refs/heads/main","lastMergeSourceCommit":{"commitId":"{{Head}}"}{{more}}}""";

    private static string Build(string status, string result) =>
        $$$"""{"id":8,"buildNumber":"20261201.1","status":"{{{status}}}","result":"{{{result}}}","definition":{"id":3,"name":"CI"},"sourceBranch":"refs/heads/main","sourceVersion":"{{{Head}}}","templateParameters":{"os":"win"}}""";

    private async Task RefusedAsync(RepositoryAction action, string words)
    {
        _asked.Clear();
        RepositoryResult<RepositoryDone> result = await RunAsync(action);
        Assert.Contains(words, result.Message, StringComparison.Ordinal);
        Assert.Empty(_asked);
    }

    private (HttpMethod Method, Uri Address, string? Token, string Body)[] Changes() =>
        [.. Web.Snapshot().Where(r => r.Method != HttpMethod.Get && r.Address.Host == "dev.azure.com" && !r.Address.AbsolutePath.EndsWith("/wiql", StringComparison.Ordinal))];

    private Task<RepositoryResult<RepositoryDone>> RunAsync(RepositoryAction action) => _kit.Control.RunAsync(_on, AzureDevOpsKit.Web1, action, AskAsync);

    private Task<bool> AskAsync(RepositoryPlan plan, CancellationToken ct)
    {
        _asked.Add(plan);
        _whileAsked?.Invoke();
        return Task.FromResult(true);
    }
}
