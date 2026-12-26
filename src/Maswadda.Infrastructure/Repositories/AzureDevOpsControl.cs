using System.Globalization;
using System.Net;
using System.Text.Json;
using Maswadda.Application.Mcp.Import;
using Maswadda.Application.Repositories;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>
/// The changes on Azure DevOps, each one request (REST 7.1). Only <see cref="RepositoryControl"/> calls this. No branch policy
/// is ever passed by.
/// </summary>
public sealed class AzureDevOpsControl(RepositoryApi api) : IRepositoryControlPort
{
    private const string Version = AzureDevOpsRepository.Version;
    private const string Comments = "api-version=7.1-preview.4";
    private const string WriteWork = "Work Items (Read & write)";
    private const string WriteCode = "Code (Read & write)";
    private const string RunBuild = "Build (Read & execute)";
    private const string NoCommit = "0000000000000000000000000000000000000000";
    private const int Approved = 10;

    public RepositoryService Service => RepositoryService.AzureDevOps;

    /// <summary>Azure DevOps has no releases of a repository.</summary>
    public bool Can(RepositoryActionKind kind) => kind is not (RepositoryActionKind.CreateDraftRelease or RepositoryActionKind.CreateRelease);

    public Task<RepositoryResult<string>> GetAccountAsync(RepositoryAddress repository, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return RepositoryApi.ResultOfAsync(async () => (await AzureDevOpsRepository.WhoAsync(api, repository, ct).ConfigureAwait(false)).Name);
    }

    public Task<RepositoryResult<RepositoryActionState>> CheckAsync(RepositoryAddress repository, RepositoryAction action, string account, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(action);
        return RepositoryApi.ResultOfAsync(() => action.Kind switch
        {
            RepositoryActionKind.CreateIssue => CheckNewWorkItemAsync(repository, action, ct),
            RepositoryActionKind.Comment => action.OnPullRequest ? CheckRequestCommentAsync(repository, action, ct) : CheckWorkCommentAsync(repository, action, ct),
            RepositoryActionKind.CloseIssue or RepositoryActionKind.ReopenIssue => CheckWorkItemAsync(repository, action, ct),
            RepositoryActionKind.MoveItem or RepositoryActionKind.AssignToMe => CheckPlaceAsync(repository, action, account, ct),
            RepositoryActionKind.CreatePullRequest => CheckNewRequestAsync(repository, action, ct),
            RepositoryActionKind.Approve or RepositoryActionKind.Merge => CheckRequestAsync(repository, action, ct),
            RepositoryActionKind.RerunBuild or RepositoryActionKind.RerunFailedJobs or RepositoryActionKind.CancelBuild => CheckBuildAsync(repository, action, ct),
            RepositoryActionKind.CreateBranch => CheckNewBranchAsync(repository, action, ct),
            _ => throw NoSuchChange()
        });
    }

    public Task<RepositoryResult<RepositoryDone>> DoAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(action);
        string id = Uri.EscapeDataString(action.Id);
        string root = AzureDevOpsRepository.Root(repository);
        string code = AzureDevOpsRepository.RepositoryRoot(repository);
        string workPage = $"{repository.ProjectAddress}/_workitems/edit/{id}";
        string requestPage = $"{repository.WebAddress}/pullrequest/{id}";
        return RepositoryApi.ResultOfAsync(async () =>
        {
            switch (action.Kind)
            {
                case RepositoryActionKind.CreateIssue:
                {
                    string type = await DefaultTypeAsync(repository, ct).ConfigureAwait(false);
                    List<object> steps = [new { op = "add", path = "/fields/System.Title", value = action.Title.Trim() }];
                    if (action.Text.Length > 0)
                    {
                        steps.Add(new { op = "add", path = "/fields/System.Description", value = Html(action.Text) });
                    }

                    if (action.Sprint.Length > 0)
                    {
                        steps.Add(new { op = "add", path = "/fields/System.IterationPath", value = action.Sprint });
                    }

                    string number = Number((await api.ChangeWorkItemAsync(HttpMethod.Post, $"{root}/_apis/wit/workitems/${Uri.EscapeDataString(type)}?{Version}", steps, WriteWork, ct).ConfigureAwait(false)).Json.Line("id"));
                    return new RepositoryDone(
                        $"{type} {(number.Length > 0 ? $"#{number}" : "(its number is unknown)")} was created.", number.Length > 0 ? $"{repository.ProjectAddress}/_workitems/edit/{number}" : $"{repository.ProjectAddress}/_workitems");
                }

                case RepositoryActionKind.Comment when action.OnPullRequest:
                    await SendAsync(HttpMethod.Post, $"{code}/pullRequests/{id}/threads?{Version}", new { comments = new[] { new { parentCommentId = 0, content = action.Text, commentType = 1 } }, status = 1 }, WriteCode).ConfigureAwait(false);
                    return new RepositoryDone("Your comment was sent.", requestPage);
                case RepositoryActionKind.Comment:
                    await SendAsync(HttpMethod.Post, $"{root}/_apis/wit/workItems/{id}/comments?{Comments}", new { text = Html(action.Text) }, WriteWork).ConfigureAwait(false);
                    return new RepositoryDone("Your comment was sent.", workPage);
                case RepositoryActionKind.CloseIssue or RepositoryActionKind.ReopenIssue:
                {
                    (JsonElement item, string state) = await NextStateAsync(repository, action, ct).ConfigureAwait(false);
                    if (state.Length == 0)
                    {
                        throw new RepositoryException(RepositoryProblem.Conflict, "It changed on Azure DevOps meanwhile. Read it again.");
                    }

                    // The first step makes the whole change fail when somebody has changed the work item since it was read.
                    object[] steps =
                    [
                        new { op = "test", path = "/rev", value = int.Parse(item.Line("rev"), CultureInfo.InvariantCulture) },
                        new { op = "add", path = "/fields/System.State", value = state }
                    ];
                    await api.ChangeWorkItemAsync(HttpMethod.Patch, $"{root}/_apis/wit/workitems/{id}?{Version}", steps, WriteWork, ct).ConfigureAwait(false);
                    return new RepositoryDone($"Work item #{action.Id} is now “{state}”.", workPage);
                }

                case RepositoryActionKind.MoveItem or RepositoryActionKind.AssignToMe:
                {
                    JsonElement item = await ReadAsync($"{root}/_apis/wit/workitems/{id}?{Version}", AzureDevOpsRepository.WorkItems, ct).ConfigureAwait(false);
                    (string field, string value) = action.Kind == RepositoryActionKind.MoveItem
                        ? ("System.State", AzureDevOpsProject.StateOf(action.To) ?? throw NoSuchChange())
                        : ("System.AssignedTo", (await AzureDevOpsRepository.WhoAsync(api, repository, ct).ConfigureAwait(false)).Name);
                    object[] steps =
                    [
                        new { op = "test", path = "/rev", value = int.Parse(item.Line("rev"), CultureInfo.InvariantCulture) },
                        new { op = "add", path = $"/fields/{field}", value }
                    ];
                    await api.ChangeWorkItemAsync(HttpMethod.Patch, $"{root}/_apis/wit/workitems/{id}?{Version}", steps, WriteWork, ct).ConfigureAwait(false);
                    return new RepositoryDone(action.Kind == RepositoryActionKind.MoveItem ? $"Work item #{action.Id} is now “{value}”." : $"Work item #{action.Id} is assigned to {value}.", workPage);
                }

                case RepositoryActionKind.CreatePullRequest:
                {
                    string number = Number((await SendAsync(
                        HttpMethod.Post, $"{code}/pullrequests?{Version}",
                        new { sourceRefName = $"refs/heads/{action.Branch}", targetRefName = $"refs/heads/{action.Target}", title = action.Title.Trim(), description = action.Text }, WriteCode).ConfigureAwait(false)).Json.Line("pullRequestId"));
                    return new RepositoryDone(
                        $"Pull request {(number.Length > 0 ? $"!{number}" : "(its number is unknown)")} was created.", number.Length > 0 ? $"{repository.WebAddress}/pullrequest/{number}" : $"{repository.WebAddress}/pullrequests");
                }

                case RepositoryActionKind.Approve:
                {
                    string me = (await AzureDevOpsRepository.WhoAsync(api, repository, ct).ConfigureAwait(false)).Id;
                    await SendAsync(HttpMethod.Put, $"{code}/pullRequests/{id}/reviewers/{me}?{Version}", new { id = me, vote = Approved }, WriteCode).ConfigureAwait(false);

                    // A vote can't name a commit, so one that came in the last moment is said afterwards.
                    string head = action.Commit;
                    await RepositoryJson.TryAsync(async () => head = Head(await ReadAsync($"{code}/pullrequests/{id}?{Version}", AzureDevOpsRepository.Code, ct).ConfigureAwait(false))).ConfigureAwait(false);
                    return new RepositoryDone(
                        IsSame(head, action.Commit) ? $"Pull request !{action.Id} is approved." : $"Pull request !{action.Id} is approved, but newer commits came at the same moment. Read it again.", requestPage);
                }

                case RepositoryActionKind.Merge:
                {
                    // Azure DevOps completes it only while this is still the newest commit. Deleting the branch is left to its page.
                    RepositoryAnswer completed = await SendAsync(
                        HttpMethod.Patch, $"{code}/pullrequests/{id}?{Version}",
                        new { status = "completed", lastMergeSourceCommit = new { commitId = action.Commit }, completionOptions = new { mergeStrategy = StrategyOf(action.Method), deleteSourceBranch = false } }, WriteCode).ConfigureAwait(false);
                    return completed.Json.Line("status") == "completed"
                        ? new RepositoryDone($"Pull request !{action.Id} is completed.", requestPage)
                        : new RepositoryDone($"Azure DevOps took the completion of !{action.Id} and is still working on it. Read it again in a moment.", requestPage);
                }

                case RepositoryActionKind.RerunBuild:
                {
                    JsonElement old = await ReadAsync($"{root}/_apis/build/builds/{id}?{Version}", AzureDevOpsRepository.Build, ct).ConfigureAwait(false);
                    var body = new Dictionary<string, object>
                    {
                        ["definition"] = new { id = int.Parse(old.Line("definition", "id"), CultureInfo.InvariantCulture) }, ["sourceBranch"] = old.At("sourceBranch").Raw(), ["sourceVersion"] = old.Line("sourceVersion")
                    };
                    if (old.At("templateParameters") is { ValueKind: JsonValueKind.Object } parameters)
                    {
                        body["templateParameters"] = parameters;
                    }

                    JsonElement made = (await SendAsync(HttpMethod.Post, $"{root}/_apis/build/builds?{Version}", body, RunBuild).ConfigureAwait(false)).Json;
                    string number = Number(made.Line("id"));
                    return new RepositoryDone($"The pipeline runs again{(made.Line("buildNumber") is { Length: > 0 } name ? $" as {name}" : string.Empty)}.", BuildPage(number.Length > 0 ? number : id));
                }

                case RepositoryActionKind.RerunFailedJobs:
                {
                    JsonElement[] stages = [.. (await StagesAsync(repository, id, ct).ConfigureAwait(false)).Where(IsStopped)];
                    if (stages.Length != 1)
                    {
                        throw new RepositoryException(RepositoryProblem.Conflict, "It changed on Azure DevOps meanwhile. Read it again.");
                    }

                    await SendAsync(HttpMethod.Patch, $"{root}/_apis/build/builds/{id}/stages/{Uri.EscapeDataString(stages[0].Line("identifier"))}?{Version}", new { state = "retry", forceRetryAllJobs = false }, RunBuild).ConfigureAwait(false);
                    return new RepositoryDone("The jobs that failed or were stopped run again.", BuildPage(id));
                }

                case RepositoryActionKind.CancelBuild:
                    await SendAsync(HttpMethod.Patch, $"{root}/_apis/build/builds/{id}?{Version}", new { status = "cancelling" }, RunBuild).ConfigureAwait(false);
                    return new RepositoryDone("Azure DevOps stops the build.", BuildPage(id));
                case RepositoryActionKind.CreateBranch:
                {
                    string commit = await AzureDevOpsRepository.CommitOfAsync(api, repository, action.Target, ct).ConfigureAwait(false);
                    if (commit.Length == 0)
                    {
                        throw new RepositoryException(RepositoryProblem.Conflict, $"There is no branch {action.Target}.");
                    }

                    // The answer is 200 also when the branch was not made; the reason is inside.
                    JsonElement made = (await SendAsync(HttpMethod.Post, $"{code}/refs?{Version}", new[] { new { name = $"refs/heads/{action.Branch}", oldObjectId = NoCommit, newObjectId = commit } }, WriteCode).ConfigureAwait(false))
                        .Json.Each("value").FirstOrDefault();
                    if (!made.IsTrue("success"))
                    {
                        string why = made.Line("customMessage") is { Length: > 0 } message ? message : RepositoryJson.Words(made.Line("updateStatus"));
                        throw new RepositoryException(RepositoryProblem.Conflict, $"Azure DevOps did not create the branch.{(why.Length > 0 ? $" It says: “{why}”" : string.Empty)}");
                    }

                    return new RepositoryDone($"Branch {action.Branch} was created.", AzureDevOpsRepository.BranchAddress(repository, action.Branch));
                }

                default:
                    throw NoSuchChange();
            }
        });

        Task<RepositoryAnswer> SendAsync(HttpMethod method, string path, object body, string right) => api.ChangeAsync(RepositoryService.AzureDevOps, method, path, body, right, ct);

        string BuildPage(string build) => $"{repository.ProjectAddress}/_build/results?buildId={build}";
    }

    private async Task<RepositoryActionState> CheckNewWorkItemAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct)
    {
        string type = await DefaultTypeAsync(repository, ct).ConfigureAwait(false);
        string title = action.Title.Trim().Replace("'", "''", StringComparison.Ordinal);
        RepositoryAnswer same = await api.QueryWorkItemsAsync(
            AzureDevOpsRepository.Root(repository),
            $"SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project AND [System.CreatedBy] = @Me AND [System.Title] = '{title}' ORDER BY [System.Id] DESC", 30, AzureDevOpsRepository.WorkItems, ct).ConfigureAwait(false);
        return new RepositoryActionState($"Type: {type}", false, string.Empty, [.. same.Json.Each("workItems").Select(w => w.Line("id"))]);
    }

    private async Task<RepositoryActionState> CheckWorkCommentAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct)
    {
        string path = $"{AzureDevOpsRepository.Root(repository)}/_apis/wit/workItems/{Uri.EscapeDataString(action.Id)}";
        JsonElement item = await ReadAsync($"{path}?{Version}", AzureDevOpsRepository.WorkItems, ct).ConfigureAwait(false);
        string me = (await AzureDevOpsRepository.WhoAsync(api, repository, ct).ConfigureAwait(false)).Id;
        JsonElement newest = await ReadAsync($"{path}/comments?$top=100&order=desc&{Comments}", AzureDevOpsRepository.WorkItems, ct).ConfigureAwait(false);
        return new RepositoryActionState(
            Subject(item), false, string.Empty,
            [.. newest.Each("comments").Where(c => IsSame(c.Line("createdBy", "id"), me) && Plain(ImportParsers.HtmlToText(c.At("text").Raw())) == Plain(action.Text)).Select(c => c.Line("id"))]);
    }

    private async Task<RepositoryActionState> CheckWorkItemAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct)
    {
        (JsonElement item, string next) = await NextStateAsync(repository, action, ct).ConfigureAwait(false);
        string now = item.Line("fields", "System.State");
        bool isDone = next == now;
        return new RepositoryActionState(
            isDone || next.Length == 0 ? Subject(item) : $"{Subject(item)}\nState: {now} → {next}", isDone,
            next.Length > 0 ? string.Empty : $"In this project there is no step from “{now}” to {(action.Kind == RepositoryActionKind.CloseIssue ? "a finished" : "an open")} state. Move it in the browser.", []);
    }

    /// <summary>The state or the person of a work item, before one of them changes.</summary>
    private async Task<RepositoryActionState> CheckPlaceAsync(RepositoryAddress repository, RepositoryAction action, string account, CancellationToken ct)
    {
        JsonElement item = await ReadAsync($"{AzureDevOpsRepository.Root(repository)}/_apis/wit/workitems/{Uri.EscapeDataString(action.Id)}?{Version}", AzureDevOpsRepository.WorkItems, ct).ConfigureAwait(false);
        if (action.Kind == RepositoryActionKind.AssignToMe)
        {
            string assigned = AzureDevOpsRepository.AssignedIn(item);
            return new RepositoryActionState(
                $"{Subject(item)}\nAssigned to: {(assigned.Length > 0 ? assigned : "nobody")} → {account}", IsSame(item.Line("fields", "System.AssignedTo", "uniqueName"), account), string.Empty, []);
        }

        string now = item.Line("fields", "System.State");
        string to = AzureDevOpsProject.StateOf(action.To) ?? string.Empty;
        string kind = item.Line("fields", "System.WorkItemType");
        JsonElement type = await AzureDevOpsProject.TypeAsync(api, repository, kind, ct).ConfigureAwait(false);
        string refusal = now == to || AzureDevOpsProject.NextStates(type, now).Contains(to) ? string.Empty : $"A {kind} can't go from “{now}” to “{to}” in this project.";
        return new RepositoryActionState($"{Subject(item)}\nState: {now} → {to}", now == to, refusal, []);
    }

    private async Task<RepositoryActionState> CheckRequestCommentAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct)
    {
        string root = AzureDevOpsRepository.RepositoryRoot(repository);
        string id = Uri.EscapeDataString(action.Id);
        JsonElement request = await ReadAsync($"{root}/pullrequests/{id}?{Version}", AzureDevOpsRepository.Code, ct).ConfigureAwait(false);
        string me = (await AzureDevOpsRepository.WhoAsync(api, repository, ct).ConfigureAwait(false)).Id;
        JsonElement threads = await ReadAsync($"{root}/pullRequests/{id}/threads?{Version}", AzureDevOpsRepository.Code, ct).ConfigureAwait(false);
        return new RepositoryActionState(
            RequestSubject(request), false, string.Empty,
            [
                .. threads.Each("value").SelectMany(t => t.Each("comments").Where(c => IsSame(c.Line("author", "id"), me) && !c.IsTrue("isDeleted") && Plain(c.At("content").Raw()) == Plain(action.Text))
                    .Select(c => $"{t.Line("id")}/{c.Line("id")}"))
            ]);
    }

    private async Task<RepositoryActionState> CheckRequestAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct)
    {
        JsonElement request = await ReadAsync($"{AzureDevOpsRepository.RepositoryRoot(repository)}/pullrequests/{Uri.EscapeDataString(action.Id)}?{Version}", AzureDevOpsRepository.Code, ct).ConfigureAwait(false);
        string subject = $"pull request {RequestSubject(request)}\nInto {AzureDevOpsRepository.Branch(request.Line("targetRefName"))}";
        bool isMerge = action.Kind == RepositoryActionKind.Merge;
        if (isMerge && request.Line("status") == "completed")
        {
            return new RepositoryActionState(subject, true, string.Empty, []);
        }

        string refusal = request.Line("status") != "active" ? "This pull request is not active any more."
            : !IsSame(Head(request), action.Commit) ? "There are newer commits than the one you read. Read the pull request again first."
            : isMerge && request.IsTrue("isDraft") ? "This pull request is still a draft."
            : isMerge && request.Line("mergeStatus") == "conflicts" ? "This pull request has conflicts with its target branch."
            : !isMerge && action.Text.Length > 0 ? "Azure DevOps takes no text with an approval. Send a comment instead."
            : string.Empty;
        if (isMerge || refusal.Length > 0)
        {
            return new RepositoryActionState(subject, false, refusal, []);
        }

        string me = (await AzureDevOpsRepository.WhoAsync(api, repository, ct).ConfigureAwait(false)).Id;
        return new RepositoryActionState(subject, request.Each("reviewers").Any(r => IsSame(r.Line("id"), me) && r.Line("vote") == "10"), string.Empty, []);
    }

    private async Task<RepositoryActionState> CheckNewRequestAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct)
    {
        JsonElement requests = await ReadAsync(
            $"{AzureDevOpsRepository.RepositoryRoot(repository)}/pullrequests?searchCriteria.status=active&searchCriteria.sourceRefName={Uri.EscapeDataString($"refs/heads/{action.Branch}")}&searchCriteria.targetRefName={Uri.EscapeDataString($"refs/heads/{action.Target}")}&$top=5&{Version}",
            AzureDevOpsRepository.Code, ct).ConfigureAwait(false);
        string[] numbers = [.. requests.Each("value").Select(r => r.Line("pullRequestId"))];
        return new RepositoryActionState(string.Empty, false, numbers.Length > 0 ? $"There is already an active pull request for these branches: !{numbers[0]}." : string.Empty, numbers);
    }

    private async Task<RepositoryActionState> CheckBuildAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct)
    {
        string root = AzureDevOpsRepository.Root(repository);
        string id = Uri.EscapeDataString(action.Id);
        JsonElement build = await ReadAsync($"{root}/_apis/build/builds/{id}?{Version}", AzureDevOpsRepository.Build, ct).ConfigureAwait(false);
        string branch = build.At("sourceBranch").Raw();
        string subject = $"{build.Line("definition", "name")} {build.Line("buildNumber")}, branch {AzureDevOpsRepository.Branch(build.Line("sourceBranch"))}";
        string status = build.Line("status");
        if (action.Kind == RepositoryActionKind.CancelBuild)
        {
            return new RepositoryActionState(subject, status is "completed" or "cancelling", string.Empty, []);
        }

        string running = status == "completed" ? string.Empty : "This build is still running.";
        if (action.Kind == RepositoryActionKind.RerunFailedJobs)
        {
            JsonElement[] stages = [.. await StagesAsync(repository, id, ct).ConfigureAwait(false)];
            JsonElement[] stopped = [.. stages.Where(IsStopped)];
            return new RepositoryActionState(
                stopped.Length == 1 ? $"{subject}, stage {stopped[0].Line("name")}" : subject, false,
                running.Length > 0 ? running : stopped.Length switch
                {
                    0 => "No stage of this build failed or was stopped, or the pipeline has no stages. Run the whole build again instead.",
                    1 => string.Empty,
                    _ => "Several stages failed. Run the whole build again, or choose a stage in the browser."
                },
                [.. stages.Select(s => $"{s.Line("identifier")}/{s.Line("attempt")}")]);
        }

        // It is a new build of the same commit, so a new one of this pipeline and branch says that it was started.
        JsonElement builds = await ReadAsync(
            $"{root}/_apis/build/builds?definitions={Uri.EscapeDataString(build.Line("definition", "id"))}&branchName={Uri.EscapeDataString(branch)}&queryOrder=queueTimeDescending&$top=20&{Version}", AzureDevOpsRepository.Build, ct).ConfigureAwait(false);
        string commit = build.Line("sourceVersion");
        string typed = build.Line("reason") == "manual" && build.Line("parameters").Length > 2 ? "\nVariables that were typed for that run are not used again" : string.Empty;
        return new RepositoryActionState(
            subject + $", commit {(commit.Length > 7 ? commit[..7] : commit)}{typed}", false, running,
            [.. builds.Each("value").Where(b => b.Line("sourceVersion") == commit).Select(b => b.Line("id"))]);
    }

    private async Task<RepositoryActionState> CheckNewBranchAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct)
    {
        bool isThere = (await AzureDevOpsRepository.CommitOfAsync(api, repository, action.Branch, ct).ConfigureAwait(false)).Length > 0;
        bool hasStart = isThere || (await AzureDevOpsRepository.CommitOfAsync(api, repository, action.Target, ct).ConfigureAwait(false)).Length > 0;
        return new RepositoryActionState(
            string.Empty, false, isThere ? $"There is already a branch {action.Branch}." : hasStart ? string.Empty : $"There is no branch {action.Target}.", isThere ? [action.Branch] : []);
    }

    /// <summary>
    /// The state that closes or reopens a work item. A project names its states itself, so it is the first one of the right
    /// category that the type can go to from where it is. The present state when that is so already; empty when there is none.
    /// </summary>
    private async Task<(JsonElement Item, string State)> NextStateAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct)
    {
        string root = $"{AzureDevOpsRepository.Root(repository)}/_apis/wit";
        JsonElement item = await ReadAsync($"{root}/workitems/{Uri.EscapeDataString(action.Id)}?{Version}", AzureDevOpsRepository.WorkItems, ct).ConfigureAwait(false);
        string now = item.Line("fields", "System.State");
        JsonElement type = await ReadAsync($"{root}/workitemtypes/{Uri.EscapeDataString(item.Line("fields", "System.WorkItemType"))}?{Version}", AzureDevOpsRepository.WorkItems, ct).ConfigureAwait(false);
        (string Name, string Category)[] states = [.. type.Each("states").Select(s => (s.Line("name"), s.Line("category")))];
        bool isClose = action.Kind == RepositoryActionKind.CloseIssue;
        if (AzureDevOpsRepository.IsClosed(states.FirstOrDefault(s => s.Name == now).Category) == isClose)
        {
            return (item, now);
        }

        HashSet<string> reachable = [.. type.At("transitions").Each(now).Select(t => t.Line("to"))];
        string[] categories = isClose ? ["Completed"] : ["Proposed", "InProgress", "Resolved"];
        return (item, categories.SelectMany(c => states.Where(s => s.Category == c)).Select(s => s.Name).FirstOrDefault(reachable.Contains) ?? string.Empty);
    }

    /// <summary>What the project uses for a requirement: a user story, a product backlog item, an issue or a requirement.</summary>
    private async Task<string> DefaultTypeAsync(RepositoryAddress repository, CancellationToken ct) =>
        (await ReadAsync($"{AzureDevOpsRepository.Root(repository)}/_apis/wit/workitemtypecategories/Microsoft.RequirementCategory?{Version}", AzureDevOpsRepository.WorkItems, ct).ConfigureAwait(false))
        .Line("defaultWorkItemType", "name") is { Length: > 0 } type ? type : throw new RepositoryException(RepositoryProblem.Failed, "Azure DevOps did not say which work items this project has. Try again.");

    private async Task<IEnumerable<JsonElement>> StagesAsync(RepositoryAddress repository, string build, CancellationToken ct) =>
        (await ReadAsync($"{AzureDevOpsRepository.Root(repository)}/_apis/build/builds/{build}/timeline?{Version}", AzureDevOpsRepository.Build, ct).ConfigureAwait(false))
        .Each("records").Where(r => r.Line("type") == "Stage" && r.Line("identifier").Length > 0);

    private Task<JsonElement> ReadAsync(string path, string right, CancellationToken ct) => AzureDevOpsRepository.ReadAsync(api, path, right, ct);

    private static bool IsStopped(JsonElement stage) => stage.Line("result") is "failed" or "canceled";

    private static string StrategyOf(RepositoryMergeMethod method) => method switch
    {
        RepositoryMergeMethod.Squash => "squash",
        RepositoryMergeMethod.Rebase => "rebase",
        RepositoryMergeMethod.RebaseMerge => "rebaseMerge",
        _ => "noFastForward"
    };

    private static string Head(JsonElement request) => request.Line("lastMergeSourceCommit", "commitId");

    private static string RequestSubject(JsonElement request) => $"!{request.Line("pullRequestId")} {request.Line("title")}";

    private static string Subject(JsonElement item) => $"{item.Line("fields", "System.WorkItemType")} #{item.Line("id")} {item.Line("fields", "System.Title")}";

    private static bool IsSame(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    /// <summary>The text fields of a work item are HTML: what the user typed must stay text.</summary>
    private static string Html(string text) => WebUtility.HtmlEncode(text).ReplaceLineEndings("<br>");

    private static string Plain(string text) => text.ReplaceLineEndings("\n").Trim();

    private static string Number(string number) => number.Length is > 0 and <= 20 && number.All(char.IsAsciiDigit) ? number : string.Empty;

    private static RepositoryException NoSuchChange() => new(RepositoryProblem.NotAllowed, "Azure DevOps has no such change.");
}
