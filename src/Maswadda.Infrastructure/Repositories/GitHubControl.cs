using System.Text.Json;
using Maswadda.Application.Repositories;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>The changes on GitHub, each one request. Only <see cref="RepositoryControl"/> calls this.</summary>
public sealed class GitHubControl(RepositoryApi api) : IRepositoryControlPort
{
    private const string Issues = "Issues: Read and write";
    private const string PullRequests = "Pull requests: Read and write";
    private const string Actions = "Actions: Read and write";
    private const string Contents = "Contents: Read and write";

    public RepositoryService Service => RepositoryService.GitHub;

    public Task<RepositoryResult<string>> GetAccountAsync(RepositoryAddress repository, CancellationToken ct = default) => RepositoryApi.ResultOfAsync(async () =>
    {
        if (!await api.HasTokenAsync(Service, ct).ConfigureAwait(false))
        {
            throw new RepositoryException(RepositoryProblem.NeedsToken, "Sign in to GitHub on an Account card first.");
        }

        string name = (await api.GetAsync(Service, "user", "Metadata: Read-only", ct).ConfigureAwait(false)).Json.Line("login");
        return name.Length > 0 ? name : throw new RepositoryException(RepositoryProblem.Failed, "GitHub did not say which account this is. Try again.");
    });

    public Task<RepositoryResult<RepositoryActionState>> CheckAsync(RepositoryAddress repository, RepositoryAction action, string account, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(action);
        string root = GitHubRepository.Root(repository);
        return RepositoryApi.ResultOfAsync(() => action.Kind switch
        {
            RepositoryActionKind.Comment => CheckCommentAsync(root, action, account, ct),
            RepositoryActionKind.CloseIssue or RepositoryActionKind.ReopenIssue => CheckIssueAsync(root, action, ct),
            RepositoryActionKind.MoveItem or RepositoryActionKind.AssignToMe => CheckPlaceAsync(root, action, account, ct),
            RepositoryActionKind.Approve or RepositoryActionKind.Merge => CheckPullAsync(root, action, account, ct),
            RepositoryActionKind.RerunBuild or RepositoryActionKind.RerunFailedJobs or RepositoryActionKind.CancelBuild => CheckBuildAsync(root, action, ct),
            RepositoryActionKind.CreateIssue => CheckNewIssueAsync(root, action, account, ct),
            RepositoryActionKind.CreatePullRequest => CheckNewPullAsync(root, repository, action, ct),
            RepositoryActionKind.CreateBranch => CheckNewBranchAsync(root, action, ct),
            _ => CheckNewReleaseAsync(root, action, ct)
        });
    }

    public Task<RepositoryResult<RepositoryDone>> DoAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(action);
        string root = GitHubRepository.Root(repository);
        string id = Uri.EscapeDataString(action.Id);
        string web = repository.WebAddress;
        return RepositoryApi.ResultOfAsync(async () =>
        {
            switch (action.Kind)
            {
                case RepositoryActionKind.CreateIssue:
                {
                    int? milestone = GitHubProject.MilestoneOf(action.To);
                    var issue = new Dictionary<string, object> { ["title"] = action.Title.Trim(), ["body"] = action.Text };
                    if (milestone is { } place)
                    {
                        issue["milestone"] = place;
                    }

                    RepositoryAnswer made = await PostAsync($"{root}/issues", issue, Issues).ConfigureAwait(false);
                    string number = Number(made);
                    return new RepositoryDone($"Issue {Named(number)} was created{(IsIn(made, milestone) ? string.Empty : ", but without the milestone: your account may not set it")}.", number.Length > 0 ? $"{web}/issues/{number}" : $"{web}/issues");
                }

                case RepositoryActionKind.Comment:
                    await PostAsync($"{root}/issues/{id}/comments", new { body = action.Text }, action.OnPullRequest ? PullRequests : Issues).ConfigureAwait(false);
                    return new RepositoryDone("Your comment was sent.", $"{web}/{(action.OnPullRequest ? "pull" : "issues")}/{id}");
                case RepositoryActionKind.CloseIssue:
                    await api.ChangeAsync(Service, HttpMethod.Patch, $"{root}/issues/{id}", new { state = "closed" }, Issues, ct).ConfigureAwait(false);
                    return new RepositoryDone($"Issue #{action.Id} is closed.", $"{web}/issues/{id}");
                case RepositoryActionKind.ReopenIssue:
                    await api.ChangeAsync(Service, HttpMethod.Patch, $"{root}/issues/{id}", new { state = "open" }, Issues, ct).ConfigureAwait(false);
                    return new RepositoryDone($"Issue #{action.Id} is open again.", $"{web}/issues/{id}");
                case RepositoryActionKind.MoveItem:
                {
                    // GitHub answers "done" and leaves the milestone out when the account has no right to set it.
                    int? milestone = GitHubProject.MilestoneOf(action.To);
                    RepositoryAnswer moved = await api.ChangeAsync(Service, HttpMethod.Patch, $"{root}/issues/{id}", new { milestone }, Issues, ct).ConfigureAwait(false);
                    return IsIn(moved, milestone)
                        ? new RepositoryDone($"Issue #{action.Id} is now in “{action.To!.Name}”.", $"{web}/issues/{id}")
                        : throw new RepositoryException(RepositoryProblem.NoAccess, "GitHub left the milestone as it was. Your account needs the right to write in this repository.");
                }

                case RepositoryActionKind.AssignToMe:
                {
                    string me = (await api.GetAsync(Service, "user", "Metadata: Read-only", ct).ConfigureAwait(false)).Json.Line("login");
                    RepositoryAnswer assigned = await PostAsync($"{root}/issues/{id}/assignees", new { assignees = new[] { me } }, Issues).ConfigureAwait(false);
                    return IsAssigned(assigned.Json, me)
                        ? new RepositoryDone($"Issue #{action.Id} is assigned to {me}.", $"{web}/issues/{id}")
                        : throw new RepositoryException(RepositoryProblem.NoAccess, "GitHub did not assign it. Your account needs the right to write in this repository.");
                }

                case RepositoryActionKind.CreatePullRequest:
                {
                    string number = Number(await PostAsync(
                        $"{root}/pulls", new { title = action.Title.Trim(), body = action.Text, head = action.Branch, @base = action.Target }, PullRequests).ConfigureAwait(false));
                    return new RepositoryDone($"Pull request {Named(number)} was created.", number.Length > 0 ? $"{web}/pull/{number}" : $"{web}/pulls");
                }

                case RepositoryActionKind.Approve:
                    await PostAsync($"{root}/pulls/{id}/reviews", new { commit_id = action.Commit, @event = "APPROVE", body = action.Text }, PullRequests).ConfigureAwait(false);
                    return new RepositoryDone($"Pull request #{action.Id} is approved.", $"{web}/pull/{id}");
                case RepositoryActionKind.Merge:
                {
                    // GitHub merges only while this is still the newest commit.
                    string method = action.Method switch { RepositoryMergeMethod.Squash => "squash", RepositoryMergeMethod.Rebase => "rebase", _ => "merge" };
                    RepositoryAnswer merged = await api.ChangeAsync(
                        Service, HttpMethod.Put, $"{root}/pulls/{id}/merge", new { sha = action.Commit, merge_method = method }, Contents, ct).ConfigureAwait(false);
                    return merged.Json.At("merged").ValueKind == JsonValueKind.False
                        ? throw new RepositoryException(RepositoryProblem.Conflict, "GitHub did not merge it. Read it again.")
                        : new RepositoryDone($"Pull request #{action.Id} is merged.", $"{web}/pull/{id}");
                }

                case RepositoryActionKind.RerunBuild:
                    await PostAsync($"{root}/actions/runs/{id}/rerun", new { }, Actions).ConfigureAwait(false);
                    return new RepositoryDone("The build runs again.", $"{web}/actions/runs/{id}");
                case RepositoryActionKind.RerunFailedJobs:
                    await PostAsync($"{root}/actions/runs/{id}/rerun-failed-jobs", new { }, Actions).ConfigureAwait(false);
                    return new RepositoryDone("The failed jobs run again.", $"{web}/actions/runs/{id}");
                case RepositoryActionKind.CancelBuild:
                    await PostAsync($"{root}/actions/runs/{id}/cancel", new { }, Actions).ConfigureAwait(false);
                    return new RepositoryDone("GitHub stops the build.", $"{web}/actions/runs/{id}");
                case RepositoryActionKind.CreateBranch:
                {
                    string start = (await api.GetAsync(Service, $"{root}/git/ref/heads/{GitHubRepository.Segments(action.Target)}", Contents, ct).ConfigureAwait(false)).Json.Line("object", "sha");
                    await PostAsync($"{root}/git/refs", new { @ref = $"refs/heads/{action.Branch}", sha = start }, Contents).ConfigureAwait(false);
                    return new RepositoryDone($"Branch {action.Branch} was created.", $"{web}/tree/{GitHubRepository.Segments(action.Branch)}");
                }

                default:
                    await PostAsync(
                        $"{root}/releases", new { tag_name = action.Branch, target_commitish = action.Target, name = action.Title.Trim(), body = action.Text, draft = true }, Contents).ConfigureAwait(false);
                    return new RepositoryDone($"The draft {action.Branch} was created. Publish it on GitHub when it is ready.", $"{web}/releases");
            }
        });

        Task<RepositoryAnswer> PostAsync(string path, object body, string right) => api.ChangeAsync(Service, HttpMethod.Post, path, body, right, ct);
    }

    private async Task<RepositoryActionState> CheckCommentAsync(string root, RepositoryAction action, string account, CancellationToken ct)
    {
        JsonElement issue = await ReadAsync($"{root}/issues/{Uri.EscapeDataString(action.Id)}", action.OnPullRequest ? PullRequests : Issues, ct).ConfigureAwait(false);
        int count = int.TryParse(issue.Line("comments"), out int comments) ? comments : 0;
        JsonElement last = await ReadAsync(
            $"{root}/issues/{Uri.EscapeDataString(action.Id)}/comments?per_page=100&page={Math.Max(1, (count + 99) / 100)}", action.OnPullRequest ? PullRequests : Issues, ct).ConfigureAwait(false);
        return new RepositoryActionState(Subject(issue), false, string.Empty, Same(last.Each(), account, action.Text));
    }

    private async Task<RepositoryActionState> CheckIssueAsync(string root, RepositoryAction action, CancellationToken ct)
    {
        JsonElement issue = await ReadAsync($"{root}/issues/{Uri.EscapeDataString(action.Id)}", Issues, ct).ConfigureAwait(false);
        bool isOpen = issue.Line("state") == "open";
        return issue.At("pull_request").ValueKind == JsonValueKind.Object
            ? new RepositoryActionState(Subject(issue), false, $"#{action.Id} is a pull request, not an issue.", [])
            : new RepositoryActionState($"Issue {Subject(issue)}", isOpen == (action.Kind == RepositoryActionKind.ReopenIssue), string.Empty, []);
    }

    /// <summary>The milestone or the people of an issue, before one of them changes.</summary>
    private async Task<RepositoryActionState> CheckPlaceAsync(string root, RepositoryAction action, string account, CancellationToken ct)
    {
        JsonElement issue = await ReadAsync($"{root}/issues/{Uri.EscapeDataString(action.Id)}", Issues, ct).ConfigureAwait(false);
        string subject = $"issue {Subject(issue)}";
        if (issue.At("pull_request").ValueKind == JsonValueKind.Object)
        {
            return new RepositoryActionState(subject, false, $"#{action.Id} is a pull request, not an issue.", []);
        }

        if (action.Kind == RepositoryActionKind.AssignToMe)
        {
            string assigned = GitHubRepository.AssignedIn(issue);
            return new RepositoryActionState($"{subject}\nAssigned to: {(assigned.Length > 0 ? $"{assigned}, and " : "nobody → ")}{account}", IsAssigned(issue, account), string.Empty, []);
        }

        int? wanted = GitHubProject.MilestoneOf(action.To);
        if (wanted is null && action.To!.Id != ProjectColumn.OpenId)
        {
            return new RepositoryActionState(subject, false, "This is not a milestone.", []);
        }

        // The name in the question comes from GitHub now, not from the card.
        string to = wanted is { } number ? (await ReadAsync($"{root}/milestones/{number}", Issues, ct).ConfigureAwait(false)).Line("title") : "none";
        string from = issue.Line("milestone", "title") is { Length: > 0 } title ? title : "none";
        bool isThere = issue.Line("milestone", "number") == (wanted?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
        return new RepositoryActionState($"{subject}\nMilestone: {from} → {to}", isThere, string.Empty, []);
    }

    private static bool IsIn(RepositoryAnswer issue, int? milestone) => issue.Json.Line("milestone", "number") == (milestone?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);

    private static bool IsAssigned(JsonElement issue, string account) => issue.Each("assignees").Any(a => string.Equals(a.Line("login"), account, StringComparison.OrdinalIgnoreCase));

    private async Task<RepositoryActionState> CheckPullAsync(string root, RepositoryAction action, string account, CancellationToken ct)
    {
        JsonElement pull = await ReadAsync($"{root}/pulls/{Uri.EscapeDataString(action.Id)}", PullRequests, ct).ConfigureAwait(false);
        string subject = $"Pull request {Subject(pull)}";
        bool isMerge = action.Kind == RepositoryActionKind.Merge;
        if (isMerge && pull.IsTrue("merged"))
        {
            return new RepositoryActionState(subject, true, string.Empty, []);
        }

        string refusal = pull.Line("state") != "open" ? "This pull request is closed."
            : !string.Equals(pull.Line("head", "sha"), action.Commit, StringComparison.OrdinalIgnoreCase) ? "There are newer commits than the one you read. Read the pull request again first."
            : isMerge && pull.IsTrue("draft") ? "This pull request is still a draft."
            : isMerge && pull.At("mergeable").ValueKind == JsonValueKind.False ? "This pull request has conflicts with its target branch."
            : !isMerge && string.Equals(pull.Line("user", "login"), account, StringComparison.OrdinalIgnoreCase) ? "GitHub does not let you approve your own pull request."
            : string.Empty;
        if (isMerge || refusal.Length > 0)
        {
            return new RepositoryActionState(subject, false, refusal, []);
        }

        JsonElement reviews = await ReadAsync($"{root}/pulls/{Uri.EscapeDataString(action.Id)}/reviews?per_page=100", PullRequests, ct).ConfigureAwait(false);
        JsonElement mine = reviews.Each().LastOrDefault(r => IsBy(r, account) && r.Line("state") is "APPROVED" or "CHANGES_REQUESTED" or "DISMISSED");
        return new RepositoryActionState(subject, mine.Line("state") == "APPROVED" && mine.Line("commit_id") == action.Commit, string.Empty, []);
    }

    private async Task<RepositoryActionState> CheckBuildAsync(string root, RepositoryAction action, CancellationToken ct)
    {
        JsonElement run = await ReadAsync($"{root}/actions/runs/{Uri.EscapeDataString(action.Id)}", Actions, ct).ConfigureAwait(false);
        string subject = $"build #{run.Line("run_number")} {run.Line("display_title")}, branch {run.Line("head_branch")}";
        bool hasEnded = run.Line("status") == "completed";
        return action.Kind == RepositoryActionKind.CancelBuild
            ? new RepositoryActionState(subject, hasEnded, string.Empty, [])
            : new RepositoryActionState(subject, false, hasEnded ? string.Empty : "This build is still running.", [run.Line("run_attempt")]);
    }

    private async Task<RepositoryActionState> CheckNewIssueAsync(string root, RepositoryAction action, string account, CancellationToken ct)
    {
        JsonElement issues = await ReadAsync($"{root}/issues?state=all&creator={Uri.EscapeDataString(account)}&sort=created&direction=desc&per_page=30", Issues, ct).ConfigureAwait(false);
        return new RepositoryActionState(
            string.Empty, false, string.Empty, Same(issues.Each().Where(i => i.At("title").Raw() == action.Title.Trim()), account, action.Text));
    }

    private async Task<RepositoryActionState> CheckNewPullAsync(string root, RepositoryAddress repository, RepositoryAction action, CancellationToken ct)
    {
        JsonElement pulls = await ReadAsync(
            $"{root}/pulls?state=open&head={Uri.EscapeDataString($"{repository.Owner}:{action.Branch}")}&base={Uri.EscapeDataString(action.Target)}&per_page=5", PullRequests, ct).ConfigureAwait(false);
        string[] numbers = [.. pulls.Each().Select(p => p.Line("number"))];
        return new RepositoryActionState(string.Empty, false, numbers.Length > 0 ? $"There is already an open pull request for these branches: #{numbers[0]}." : string.Empty, numbers);
    }

    private async Task<RepositoryActionState> CheckNewBranchAsync(string root, RepositoryAction action, CancellationToken ct)
    {
        // This list also has the names that only start like it.
        JsonElement refs = await ReadAsync($"{root}/git/matching-refs/heads/{GitHubRepository.Segments(action.Branch)}", Contents, ct).ConfigureAwait(false);
        bool isThere = refs.Each().Any(r => r.At("ref").Raw() == $"refs/heads/{action.Branch}");
        return new RepositoryActionState(string.Empty, false, isThere ? $"There is already a branch {action.Branch}." : string.Empty, isThere ? [action.Branch] : []);
    }

    private async Task<RepositoryActionState> CheckNewReleaseAsync(string root, RepositoryAction action, CancellationToken ct)
    {
        JsonElement releases = await ReadAsync($"{root}/releases?per_page=30", Contents, ct).ConfigureAwait(false);
        string[] same = [.. releases.Each().Where(r => r.At("tag_name").Raw() == action.Branch).Select(r => r.Line("id"))];
        return new RepositoryActionState(string.Empty, false, same.Length > 0 ? $"There is already a release or draft for the tag {action.Branch}." : string.Empty, same);
    }

    private async Task<JsonElement> ReadAsync(string path, string right, CancellationToken ct) =>
        (await api.GetAsync(Service, path, right, ct).ConfigureAwait(false)).Json;

    /// <summary>The ids of the entries of this account with exactly this text.</summary>
    private static string[] Same(IEnumerable<JsonElement> entries, string account, string text) =>
        [.. entries.Where(e => IsBy(e, account) && Plain(e.At("body").Raw()) == Plain(text)).Select(e => e.Line("id"))];

    private static bool IsBy(JsonElement entry, string account) => string.Equals(entry.Line("user", "login"), account, StringComparison.OrdinalIgnoreCase);

    private static string Plain(string text) => text.ReplaceLineEndings("\n").Trim();

    private static string Subject(JsonElement json) => $"#{json.Line("number")} {json.Line("title")}";

    private static string Number(RepositoryAnswer answer) => answer.Json.Line("number") is { Length: > 0 and <= 20 } number && number.All(char.IsAsciiDigit) ? number : string.Empty;

    private static string Named(string number) => number.Length > 0 ? $"#{number}" : "(its number is unknown)";
}
