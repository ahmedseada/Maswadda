using System.Text.Json;
using System.Text.RegularExpressions;
using Maswadda.Application.Repositories;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>The changes on GitLab, each one request. Only <see cref="RepositoryControl"/> calls this.</summary>
public sealed partial class GitLabControl(RepositoryApi api) : IRepositoryControlPort
{
    private const string Write = "api";

    public RepositoryService Service => RepositoryService.GitLab;

    /// <summary>GitLab has no draft releases, and runs again only the jobs that failed or were stopped.</summary>
    public bool Can(RepositoryActionKind kind) => kind is not (RepositoryActionKind.CreateDraftRelease or RepositoryActionKind.RerunBuild);

    public Task<RepositoryResult<string>> GetAccountAsync(RepositoryAddress repository, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            if (!await api.HasTokenAsync(repository.Site, ct).ConfigureAwait(false))
            {
                throw new RepositoryException(RepositoryProblem.NeedsToken, $"Sign in to {repository.ServiceName} on an Account card first, or set a token in Settings › Integrations.");
            }

            string name = (await ReadAsync(repository, "user", ct).ConfigureAwait(false)).Line("username");
            return name.Length > 0 ? name : throw new RepositoryException(RepositoryProblem.Failed, $"{repository.ServiceName} did not say which account this is. Try again.");
        });
    }

    public Task<RepositoryResult<RepositoryActionState>> CheckAsync(RepositoryAddress repository, RepositoryAction action, string account, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(action);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            // In these texts GitLab runs a line such as "/merge" as a command, which the question would not say.
            if (action.Kind is RepositoryActionKind.CreateIssue or RepositoryActionKind.CreatePullRequest or RepositoryActionKind.Comment && QuickAction().Match(action.Text) is { Success: true } command)
            {
                return new RepositoryActionState(string.Empty, false, $"GitLab would run the line “{command.Groups[1].Value}” as a command. Put a word before it, or do it on GitLab's page.", []);
            }

            return await (action.Kind switch
            {
                RepositoryActionKind.Comment => CheckCommentAsync(repository, action, account, ct),
                RepositoryActionKind.CloseIssue or RepositoryActionKind.ReopenIssue => CheckIssueAsync(repository, action, ct),
                RepositoryActionKind.MoveItem => CheckMoveAsync(repository, action, ct),
                RepositoryActionKind.AssignToMe => CheckAssignAsync(repository, action, account, ct),
                RepositoryActionKind.Approve or RepositoryActionKind.Merge => CheckRequestAsync(repository, action, ct),
                RepositoryActionKind.RerunFailedJobs or RepositoryActionKind.CancelBuild => CheckPipelineAsync(repository, action, ct),
                RepositoryActionKind.CreateIssue => CheckNewIssueAsync(repository, action, account, ct),
                RepositoryActionKind.CreatePullRequest => CheckNewRequestAsync(repository, action, ct),
                RepositoryActionKind.CreateBranch => CheckNewBranchAsync(repository, action, ct),
                RepositoryActionKind.CreateRelease => CheckNewReleaseAsync(repository, action, ct),
                _ => throw NoSuchChange()
            }).ConfigureAwait(false);
        });
    }

    public Task<RepositoryResult<RepositoryDone>> DoAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(action);
        string id = Uri.EscapeDataString(action.Id);
        string web = $"{repository.WebAddress}/-";
        return RepositoryApi.ResultOfAsync(async () =>
        {
            switch (action.Kind)
            {
                case RepositoryActionKind.CreateIssue:
                {
                    var issue = new Dictionary<string, string> { ["title"] = action.Title.Trim(), ["description"] = action.Text };
                    if (GitLabProject.LabelOf(action.To) is { } label)
                    {
                        issue["labels"] = label;
                    }

                    string number = Number(await SendAsync(HttpMethod.Post, "issues", issue).ConfigureAwait(false));
                    return new RepositoryDone($"Issue {(number.Length > 0 ? $"#{number}" : "(its number is unknown)")} was created.", number.Length > 0 ? $"{web}/issues/{number}" : $"{web}/issues");
                }

                case RepositoryActionKind.Comment:
                {
                    string kind = action.OnPullRequest ? "merge_requests" : "issues";
                    await SendAsync(HttpMethod.Post, $"{kind}/{id}/notes", new { body = action.Text }).ConfigureAwait(false);
                    return new RepositoryDone("Your comment was sent.", $"{web}/{kind}/{id}");
                }

                case RepositoryActionKind.CloseIssue:
                    await SendAsync(HttpMethod.Put, $"issues/{id}", new { state_event = "close" }).ConfigureAwait(false);
                    return new RepositoryDone($"Issue #{action.Id} is closed.", $"{web}/issues/{id}");
                case RepositoryActionKind.ReopenIssue:
                    await SendAsync(HttpMethod.Put, $"issues/{id}", new { state_event = "reopen" }).ConfigureAwait(false);
                    return new RepositoryDone($"Issue #{action.Id} is open again.", $"{web}/issues/{id}");
                case RepositoryActionKind.MoveItem:
                    await SendAsync(HttpMethod.Put, $"issues/{id}", new { add_labels = GitLabProject.LabelOf(action.To) ?? string.Empty, remove_labels = GitLabProject.LabelOf(action.From) ?? string.Empty }).ConfigureAwait(false);
                    return new RepositoryDone($"Issue #{action.Id} is now in “{action.To!.Name}”.", $"{web}/issues/{id}");
                case RepositoryActionKind.AssignToMe:
                {
                    JsonElement me = await ReadAsync(repository, "user", ct).ConfigureAwait(false);
                    await SendAsync(HttpMethod.Put, $"issues/{id}", new { assignee_ids = new[] { long.Parse(me.Line("id"), System.Globalization.CultureInfo.InvariantCulture) } }).ConfigureAwait(false);
                    return new RepositoryDone($"Issue #{action.Id} is assigned to {me.Line("username")}.", $"{web}/issues/{id}");
                }

                case RepositoryActionKind.CreatePullRequest:
                {
                    string number = Number(await SendAsync(
                        HttpMethod.Post, "merge_requests", new { title = action.Title.Trim(), description = action.Text, source_branch = action.Branch, target_branch = action.Target }).ConfigureAwait(false));
                    return new RepositoryDone($"Merge request {(number.Length > 0 ? $"!{number}" : "(its number is unknown)")} was created.", number.Length > 0 ? $"{web}/merge_requests/{number}" : $"{web}/merge_requests");
                }

                case RepositoryActionKind.Approve:
                    await SendAsync(HttpMethod.Post, $"merge_requests/{id}/approve", new { sha = action.Commit }).ConfigureAwait(false);
                    return new RepositoryDone($"Merge request !{action.Id} is approved.", $"{web}/merge_requests/{id}");
                case RepositoryActionKind.Merge:
                {
                    // GitLab merges only while this is still the newest commit. Deleting the branch is left to its page.
                    RepositoryAnswer merged = await SendAsync(
                        HttpMethod.Put, $"merge_requests/{id}/merge", new { sha = action.Commit, squash = action.Method == RepositoryMergeMethod.Squash, should_remove_source_branch = false }).ConfigureAwait(false);
                    return merged.Json.Line("state") is "merged" or ""
                        ? new RepositoryDone($"Merge request !{action.Id} is merged.", $"{web}/merge_requests/{id}")
                        : new RepositoryDone($"GitLab took the merge of !{action.Id} and is still working on it. Read it again in a moment.", $"{web}/merge_requests/{id}");
                }

                case RepositoryActionKind.RerunFailedJobs:
                    await SendAsync(HttpMethod.Post, $"pipelines/{id}/retry", new { }).ConfigureAwait(false);
                    return new RepositoryDone("The jobs that failed or were stopped run again.", $"{web}/pipelines/{id}");
                case RepositoryActionKind.CancelBuild:
                    await SendAsync(HttpMethod.Post, $"pipelines/{id}/cancel", new { }).ConfigureAwait(false);
                    return new RepositoryDone("GitLab stops the pipeline.", $"{web}/pipelines/{id}");
                case RepositoryActionKind.CreateBranch:
                    await SendAsync(HttpMethod.Post, "repository/branches", new { branch = action.Branch, @ref = action.Target }).ConfigureAwait(false);
                    return new RepositoryDone($"Branch {action.Branch} was created.", $"{web}/tree/{GitHubRepository.Segments(action.Branch)}");
                case RepositoryActionKind.CreateRelease:
                    await SendAsync(HttpMethod.Post, "releases", new { tag_name = action.Branch, @ref = action.Target, name = action.Title.Trim() is { Length: > 0 } title ? title : action.Branch, description = action.Text }).ConfigureAwait(false);
                    return new RepositoryDone($"The release {action.Branch} is public now.", $"{web}/releases/{Uri.EscapeDataString(action.Branch)}");
                default:
                    throw NoSuchChange();
            }
        });

        Task<RepositoryAnswer> SendAsync(HttpMethod method, string path, object body) => api.ChangeAsync(repository.Site, method, $"{GitLabRepository.Root(repository)}/{path}", body, Write, ct);
    }

    private async Task<RepositoryActionState> CheckCommentAsync(RepositoryAddress repository, RepositoryAction action, string account, CancellationToken ct)
    {
        string path = $"{GitLabRepository.Root(repository)}/{(action.OnPullRequest ? "merge_requests" : "issues")}/{Uri.EscapeDataString(action.Id)}";
        JsonElement subject = await ReadAsync(repository, path, ct).ConfigureAwait(false);
        JsonElement newest = await ReadAsync(repository, $"{path}/notes?sort=desc&order_by=created_at&per_page=100", ct).ConfigureAwait(false);
        return new RepositoryActionState(
            Subject(subject, action.OnPullRequest ? '!' : '#'), false, string.Empty, Same(newest.Each().Where(n => !n.IsTrue("system")), account, action.Text, "body"));
    }

    private async Task<RepositoryActionState> CheckIssueAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct)
    {
        JsonElement issue = await ReadAsync(repository, $"{GitLabRepository.Root(repository)}/issues/{Uri.EscapeDataString(action.Id)}", ct).ConfigureAwait(false);
        return new RepositoryActionState($"Issue {Subject(issue, '#')}", issue.Line("state") == "opened" == (action.Kind == RepositoryActionKind.ReopenIssue), string.Empty, []);
    }

    /// <summary>A list is a label, so a move takes one label off and puts another on.</summary>
    private async Task<RepositoryActionState> CheckMoveAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct)
    {
        JsonElement issue = await ReadAsync(repository, $"{GitLabRepository.Root(repository)}/issues/{Uri.EscapeDataString(action.Id)}", ct).ConfigureAwait(false);
        string subject = $"issue {Subject(issue, '#')}";
        (string? from, string? to) = (GitLabProject.LabelOf(action.From), GitLabProject.LabelOf(action.To));
        if ((to is null && action.To!.Id != ProjectColumn.OpenId) || from?.Contains(',', StringComparison.Ordinal) == true || to?.Contains(',', StringComparison.Ordinal) == true)
        {
            return new RepositoryActionState(subject, false, "This is not a list of the board.", []);
        }

        if (to is not null)
        {
            // GitLab would make a label that is gone again.
            if (!await ExistsAsync(repository, $"{GitLabRepository.Root(repository)}/labels/{Uri.EscapeDataString(to)}", ct).ConfigureAwait(false))
            {
                return new RepositoryActionState(subject, false, $"There is no label “{to}” any more. Read the board again.", []);
            }
        }

        string[] labels = [.. issue.Each("labels").Select(l => l.Line())];
        bool isDone = (to is null || labels.Contains(to)) && (from is null || !labels.Contains(from));
        string change = string.Join(", ", new[] { from is null ? string.Empty : $"without the label {from}", to is null ? string.Empty : $"with the label {to}" }.Where(p => p.Length > 0));
        return new RepositoryActionState($"{subject}\n{action.From?.Name ?? "No list"} → {action.To!.Name}{(change.Length > 0 ? $" ({change})" : string.Empty)}", isDone, string.Empty, []);
    }

    /// <summary>GitLab's free edition has one person for an issue, so the user takes the place of who is there.</summary>
    private async Task<RepositoryActionState> CheckAssignAsync(RepositoryAddress repository, RepositoryAction action, string account, CancellationToken ct)
    {
        JsonElement issue = await ReadAsync(repository, $"{GitLabRepository.Root(repository)}/issues/{Uri.EscapeDataString(action.Id)}", ct).ConfigureAwait(false);
        string assigned = GitLabRepository.AssignedIn(issue);
        return new RepositoryActionState(
            $"issue {Subject(issue, '#')}\nAssigned to: {(assigned.Length > 0 ? assigned : "nobody")} → {account}",
            issue.Each("assignees").Any(a => string.Equals(a.Line("username"), account, StringComparison.OrdinalIgnoreCase)), string.Empty, []);
    }

    private async Task<RepositoryActionState> CheckRequestAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct)
    {
        string path = $"{GitLabRepository.Root(repository)}/merge_requests/{Uri.EscapeDataString(action.Id)}";
        JsonElement request = await ReadAsync(repository, path, ct).ConfigureAwait(false);
        string subject = $"Merge request {Subject(request, '!')}\nInto {request.Line("target_branch")}";
        bool isMerge = action.Kind == RepositoryActionKind.Merge;
        if (isMerge && request.Line("state") == "merged")
        {
            return new RepositoryActionState(subject, true, string.Empty, []);
        }

        string refusal = request.Line("state") != "opened" ? "This merge request is closed, or is being merged."
            : !string.Equals(request.Line("sha"), action.Commit, StringComparison.OrdinalIgnoreCase) ? "There are newer commits than the one you read. Read the merge request again first."
            : isMerge && request.IsTrue("draft") ? "This merge request is still a draft."
            : isMerge && request.IsTrue("has_conflicts") ? "This merge request has conflicts with its target branch."
            : !isMerge && action.Text.Length > 0 ? "GitLab takes no text with an approval. Send a comment instead."
            : string.Empty;
        if (isMerge || refusal.Length > 0)
        {
            return new RepositoryActionState(subject, false, refusal, []);
        }

        JsonElement approvals = await ReadAsync(repository, $"{path}/approvals", ct).ConfigureAwait(false);
        bool isApproved = approvals.IsTrue("user_has_approved");
        return new RepositoryActionState(
            subject, isApproved, !isApproved && approvals.At("user_can_approve").ValueKind == JsonValueKind.False ? "GitLab does not let you approve this merge request. It may be your own, or need another role." : string.Empty, []);
    }

    private async Task<RepositoryActionState> CheckPipelineAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct)
    {
        string path = $"{GitLabRepository.Root(repository)}/pipelines/{Uri.EscapeDataString(action.Id)}";
        JsonElement pipeline = await ReadAsync(repository, path, ct).ConfigureAwait(false);
        string status = pipeline.Line("status");
        string subject = $"pipeline #{pipeline.Line("id")}, branch or tag {pipeline.Line("ref")}";
        bool hasEnded = GitLabRepository.HasEnded(status);
        if (action.Kind == RepositoryActionKind.CancelBuild)
        {
            return new RepositoryActionState(subject, hasEnded, string.Empty, []);
        }

        // A pipeline has no number for its attempts, but a job that runs again is a new job.
        JsonElement jobs = await ReadAsync(repository, $"{path}/jobs?per_page=100", ct).ConfigureAwait(false);
        return new RepositoryActionState(
            subject, false, !hasEnded ? "This pipeline is still running." : status is "failed" or "canceled" ? string.Empty : "No job of this pipeline failed or was stopped.", [.. jobs.Each().Select(j => j.Line("id"))]);
    }

    private async Task<RepositoryActionState> CheckNewIssueAsync(RepositoryAddress repository, RepositoryAction action, string account, CancellationToken ct)
    {
        JsonElement issues = await ReadAsync(repository, $"{GitLabRepository.Root(repository)}/issues?scope=created_by_me&state=all&order_by=created_at&sort=desc&per_page=30", ct).ConfigureAwait(false);
        return new RepositoryActionState(
            string.Empty, false, string.Empty, Same(issues.Each().Where(i => i.At("title").Raw() == action.Title.Trim()), account, action.Text, "description"));
    }

    private async Task<RepositoryActionState> CheckNewRequestAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct)
    {
        JsonElement requests = await ReadAsync(
            repository, $"{GitLabRepository.Root(repository)}/merge_requests?state=opened&source_branch={Uri.EscapeDataString(action.Branch)}&target_branch={Uri.EscapeDataString(action.Target)}&per_page=5", ct).ConfigureAwait(false);
        string[] numbers = [.. requests.Each().Select(r => r.Line("iid"))];
        return new RepositoryActionState(string.Empty, false, numbers.Length > 0 ? $"There is already an open merge request for these branches: !{numbers[0]}." : string.Empty, numbers);
    }

    private async Task<RepositoryActionState> CheckNewBranchAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct)
    {
        bool isThere = await ExistsAsync(repository, $"{GitLabRepository.Root(repository)}/repository/branches/{Uri.EscapeDataString(action.Branch)}", ct).ConfigureAwait(false);
        return new RepositoryActionState(string.Empty, false, isThere ? $"There is already a branch {action.Branch}." : string.Empty, isThere ? [action.Branch] : []);
    }

    private async Task<RepositoryActionState> CheckNewReleaseAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct)
    {
        string tag = Uri.EscapeDataString(action.Branch);
        bool isThere = await ExistsAsync(repository, $"{GitLabRepository.Root(repository)}/releases/{tag}", ct).ConfigureAwait(false);
        bool hasTag = await ExistsAsync(repository, $"{GitLabRepository.Root(repository)}/repository/tags/{tag}", ct).ConfigureAwait(false);
        return new RepositoryActionState(
            hasTag ? $"Tag {action.Branch}, which is already there: the release is of its commit, not of {action.Target}" : $"New tag {action.Branch}, made from {action.Target}", false,
            isThere ? $"There is already a release for the tag {action.Branch}." : string.Empty, isThere ? [action.Branch] : []);
    }

    /// <summary>A project that can't be read also says "not found"; the change itself then says so.</summary>
    private async Task<bool> ExistsAsync(RepositoryAddress repository, string path, CancellationToken ct)
    {
        try
        {
            await ReadAsync(repository, path, ct).ConfigureAwait(false);
            return true;
        }
        catch (RepositoryException ex) when (ex.Problem == RepositoryProblem.NotFound)
        {
            return false;
        }
    }

    private async Task<JsonElement> ReadAsync(RepositoryAddress repository, string path, CancellationToken ct) =>
        (await api.GetAsync(repository.Site, path, GitLabRepository.Read, ct).ConfigureAwait(false)).Json;

    /// <summary>The ids of the entries of this account with exactly this text.</summary>
    private static string[] Same(IEnumerable<JsonElement> entries, string account, string text, string field) =>
    [
        .. entries.Where(e => string.Equals(e.Line("author", "username"), account, StringComparison.OrdinalIgnoreCase) && Plain(e.At(field).Raw()) == Plain(text)).Select(e => e.Line("id"))
    ];

    private static string Plain(string text) => text.ReplaceLineEndings("\n").Trim();

    private static string Subject(JsonElement json, char sign) => $"{sign}{json.Line("iid")} {json.Line("title")}";

    private static string Number(RepositoryAnswer answer) => answer.Json.Line("iid") is { Length: > 0 and <= 20 } number && number.All(char.IsAsciiDigit) ? number : string.Empty;

    private static RepositoryException NoSuchChange() => new(RepositoryProblem.NotAllowed, "GitLab has no such change.");

    /// <summary>A line that starts like a command of GitLab. A path such as "/usr/bin" is none.</summary>
    [GeneratedRegex(@"^[ \t]*(/[A-Za-z_]+)(?=\s|$)", RegexOptions.Multiline)]
    private static partial Regex QuickAction();
}
