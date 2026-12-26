using System.Globalization;
using System.Text;
using System.Text.Json;
using Maswadda.Application.Repositories;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>GitLab's REST API (docs.gitlab.com/api/rest, version 4), reading only. Changes are in <see cref="GitLabControl"/>.</summary>
public sealed class GitLabRepository(RepositoryApi api) : IRepositoryPort
{
    internal const string Read = "read_api";
    private const int PageSize = 30;

    public RepositoryService Service => RepositoryService.GitLab;

    public bool CanShowMine(RepositoryTab tab) => tab <= RepositoryTab.Builds;

    public bool HasTab(RepositoryTab tab) => true;

    public Task<RepositoryResult<RepositoryPage>> GetPageAsync(RepositoryAddress repository, RepositoryQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(query);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            int page = int.TryParse(query.Start, NumberStyles.None, CultureInfo.InvariantCulture, out int start) ? start : 1;
            string part = $"per_page={PageSize}&page={page}";
            string state = query.Filter switch { RepositoryFilter.Open => "opened", RepositoryFilter.Closed => "closed", _ => "all" };
            string me = query.Mine && CanShowMine(query.Tab) ? await UserAsync(repository, ct).ConfigureAwait(false) : string.Empty;
            (string path, Func<JsonElement, RepositoryItem> read) = query.Tab switch
            {
                RepositoryTab.PullRequests => ($"merge_requests?state={state}&{part}{(me.Length > 0 ? "&scope=created_by_me" : string.Empty)}", (Func<JsonElement, RepositoryItem>)(m => Request(repository, m))),
                RepositoryTab.Builds => ($"pipelines?{part}{query.Filter switch { RepositoryFilter.Open => "&scope=running", RepositoryFilter.Closed => "&scope=finished", _ => string.Empty }}{(me.Length > 0 ? $"&username={Uri.EscapeDataString(me)}" : string.Empty)}", p => Pipeline(repository, p)),
                RepositoryTab.Branches => ($"repository/branches?{part}", b => Branch(repository, b.Line("name"), b.IsTrue("protected"))),
                RepositoryTab.Releases => ($"releases?{part}", r => Release(repository, r)),
                _ => ($"issues?state={state}&{part}{(me.Length > 0 ? "&scope=assigned_to_me" : string.Empty)}", i => Issue(repository, i))
            };
            RepositoryAnswer answer = await api.GetAsync(repository.Site, $"{Root(repository)}/{path}", Read, ct).ConfigureAwait(false);

            // A branch or tag is asked for by its name, so one that is no name is left out.
            IEnumerable<RepositoryItem> items = answer.Json.Each().Select(read).Where(i => query.Tab <= RepositoryTab.Builds || RepositoryAction.IsRefName(i.Id));
            return new RepositoryPage([.. items], answer.HasNextLink ? (page + 1).ToString(CultureInfo.InvariantCulture) : null);
        });
    }

    public Task<RepositoryResult<RepositoryPage>> GetReviewRequestsAsync(RepositoryAddress repository, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            string me = await UserAsync(repository, ct).ConfigureAwait(false);
            RepositoryAnswer answer = await api.GetAsync(
                repository.Site, $"{Root(repository)}/merge_requests?state=opened&reviewer_username={Uri.EscapeDataString(me)}&per_page=100", Read, ct).ConfigureAwait(false);
            return new RepositoryPage([.. answer.Json.Each().Select(m => Request(repository, m))], answer.HasNextLink ? "2" : null);
        });
    }

    public Task<RepositoryResult<RepositoryDetails>> GetDetailsAsync(RepositoryAddress repository, RepositoryTab tab, string id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return RepositoryApi.ResultOfAsync(() => tab switch
        {
            RepositoryTab.PullRequests => RequestDetailsAsync(repository, id, ct),
            RepositoryTab.Builds => PipelineDetailsAsync(repository, id, ct),
            RepositoryTab.Branches => BranchDetailsAsync(repository, id, ct),
            RepositoryTab.Releases => ReleaseDetailsAsync(repository, id, ct),
            _ => IssueDetailsAsync(repository, id, ct)
        });
    }

    public Task<RepositoryResult<RepositoryOverview>> GetOverviewAsync(RepositoryAddress repository, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        string root = Root(repository);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            JsonElement json = await ReadAsync(repository, root, ct).ConfigureAwait(false);
            string branch = json.Line("default_branch");
            int? requests = null;
            RepositoryCheck? pipeline = null;
            await Task.WhenAll(
                RepositoryJson.TryAsync(async () =>
                {
                    // One row to a page: the number of the last page is the number of rows. GitLab leaves it out above 10,000.
                    RepositoryAnswer answer = await api.GetAsync(repository.Site, $"{root}/merge_requests?state=opened&per_page=1", Read, ct).ConfigureAwait(false);
                    requests = !answer.Json.Each().Any() ? 0 : answer.LastPage ?? (answer.HasNextLink ? null : 1);
                }),
                RepositoryJson.TryAsync(async () => pipeline = (await ReadAsync(repository, $"{root}/pipelines?ref={Uri.EscapeDataString(branch)}&per_page=1", ct).ConfigureAwait(false))
                    .Each().Select(p => Check("Pipeline", p.Line("status"))).FirstOrDefault())).ConfigureAwait(false);
            int? issues = int.TryParse(json.Line("open_issues_count"), NumberStyles.None, CultureInfo.InvariantCulture, out int open) ? open : null;
            return new RepositoryOverview(branch, pipeline, issues, requests, Methods(json.Line("squash_option")));
        });
    }

    public Task<RepositoryResult<RepositoryText>> CompareAsync(RepositoryAddress repository, string target, string branch, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return RepositoryApi.ResultOfAsync(() => CompareNowAsync(repository, target, branch, ct));
    }

    public Task<RepositoryResult<RepositoryText>> GetFailedLogAsync(RepositoryAddress repository, string buildId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        string root = Root(repository);
        string id = Uri.EscapeDataString(buildId);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            // The newest job is first, so the last one failed first. A job that may fail did not stop the pipeline.
            JsonElement[] failed = [.. (await ReadAsync(repository, $"{root}/pipelines/{id}/jobs?per_page=100", ct).ConfigureAwait(false)).Each().Where(j => j.Line("status") == "failed").Reverse()];
            JsonElement job = failed.Where(j => !j.IsTrue("allow_failure")).Concat(failed).FirstOrDefault();
            if (job.ValueKind != JsonValueKind.Object)
            {
                throw new RepositoryException(RepositoryProblem.NotFound, "No job of this pipeline has failed. Its file may have a mistake: open it in the browser.");
            }

            (string text, bool isCut) = await api.GetLogEndAsync(repository.Site, $"{root}/jobs/{Uri.EscapeDataString(job.Line("id"))}/trace", Read, null, null, ct).ConfigureAwait(false);
            return new RepositoryText("Log of the failed job", $"{job.Line("stage")} › {job.Line("name")}", text, isCut, $"{repository.WebAddress}/-/pipelines/{id}");
        });
    }

    /// <summary>The project by its path; GitLab takes the slashes of its groups only escaped.</summary>
    internal static string Root(RepositoryAddress repository) => $"projects/{Uri.EscapeDataString($"{repository.Owner}/{repository.Name}")}";

    /// <summary>Whether a pipeline with this state does nothing more by itself.</summary>
    internal static bool HasEnded(string status) => status is "success" or "failed" or "canceled" or "skipped";

    private async Task<RepositoryDetails> IssueDetailsAsync(RepositoryAddress repository, string id, CancellationToken ct)
    {
        JsonElement json = await ReadAsync(repository, $"{Root(repository)}/issues/{Uri.EscapeDataString(id)}", ct).ConfigureAwait(false);
        return Details(Issue(repository, json), json, [], [], string.Empty, json.Line("state") == "opened");
    }

    private async Task<RepositoryDetails> RequestDetailsAsync(RepositoryAddress repository, string id, CancellationToken ct)
    {
        JsonElement json = await ReadAsync(repository, $"{Root(repository)}/merge_requests/{Uri.EscapeDataString(id)}", ct).ConfigureAwait(false);
        bool isOpen = json.Line("state") == "opened";
        var facts = new List<string> { $"{json.Line("source_branch")} → {json.Line("target_branch")}" };
        if (isOpen && json.IsTrue("has_conflicts"))
        {
            facts.Add("Has conflicts with the target branch");
        }
        else if (isOpen && json.Line("detailed_merge_status") is { Length: > 0 } status and not ("mergeable" or "unchecked" or "checking" or "preparing"))
        {
            facts.Add($"Can't be merged now: {RepositoryJson.Words(status).ToLowerInvariant()}");
        }

        var checks = new List<RepositoryCheck>();
        string note = string.Empty;
        JsonElement pipeline = json.At("head_pipeline");
        if (pipeline.Line("id") is { Length: > 0 } pipelineId)
        {
            // The pipeline of a fork belongs to the fork.
            string project = pipeline.Line("project_id") is { Length: > 0 } number && number.All(char.IsAsciiDigit) ? $"projects/{number}" : Root(repository);
            note = await RepositoryJson.TryAsync(async () => checks.AddRange(await JobsAsync(repository, project, pipelineId, ct).ConfigureAwait(false))).ConfigureAwait(false);
            if (checks.Count == 0)
            {
                checks.Add(Check("Pipeline", pipeline.Line("status")));
            }
        }

        return Details(Request(repository, json), json, facts, checks, note, isOpen) with { Commit = json.Line("sha") };
    }

    private async Task<RepositoryDetails> PipelineDetailsAsync(RepositoryAddress repository, string id, CancellationToken ct)
    {
        JsonElement json = await ReadAsync(repository, $"{Root(repository)}/pipelines/{Uri.EscapeDataString(id)}", ct).ConfigureAwait(false);
        string status = json.Line("status");
        var facts = new List<string> { $"Branch or tag {json.Line("ref")}, started by {RepositoryJson.Words(json.Line("source")).ToLowerInvariant()}" };
        if (json.Line("yaml_errors") is { Length: > 0 } mistake)
        {
            facts.Add(mistake);
        }

        List<RepositoryCheck> checks = [];
        string note = await RepositoryJson.TryAsync(async () => checks.AddRange(await JobsAsync(repository, Root(repository), id, ct).ConfigureAwait(false))).ConfigureAwait(false);
        return Details(Pipeline(repository, json), json, facts, checks, note, !HasEnded(status)) with { HasFailed = status == "failed", WasStopped = status == "canceled" };
    }

    private async Task<RepositoryDetails> BranchDetailsAsync(RepositoryAddress repository, string branch, CancellationToken ct)
    {
        string main = (await ReadAsync(repository, Root(repository), ct).ConfigureAwait(false)).Line("default_branch");
        RepositoryText compared = await CompareNowAsync(repository, main, branch, ct).ConfigureAwait(false);
        return new RepositoryDetails(Branch(repository, branch, isProtected: false), compared.Text, compared.IsCut, [compared.Heading, compared.Title], [], string.Empty);
    }

    private async Task<RepositoryDetails> ReleaseDetailsAsync(RepositoryAddress repository, string tag, CancellationToken ct)
    {
        JsonElement json = await ReadAsync(repository, $"{Root(repository)}/releases/{Uri.EscapeDataString(tag)}", ct).ConfigureAwait(false);
        return Details(Release(repository, json), json, [$"Tag {json.Line("tag_name")}"], [], string.Empty, isOpen: false);
    }

    private async Task<RepositoryText> CompareNowAsync(RepositoryAddress repository, string target, string branch, CancellationToken ct)
    {
        if (!RepositoryAction.IsRefName(target) || !RepositoryAction.IsRefName(branch))
        {
            throw new RepositoryException(RepositoryProblem.NotFound, "This is not a name for a branch.");
        }

        JsonElement json = await ReadAsync(repository, $"{Root(repository)}/repository/compare?from={Uri.EscapeDataString(target)}&to={Uri.EscapeDataString(branch)}", ct).ConfigureAwait(false);
        (string text, bool isCut) = RepositoryJson.Text(Differences(json));
        int commits = json.Each("commits").Count();
        return new RepositoryText(
            $"{branch} compared with {target}", commits == 1 ? "1 commit ahead" : $"{commits} commits ahead", text, isCut || json.IsTrue("compare_timeout"),
            $"{repository.WebAddress}/-/compare/{GitHubRepository.Segments(target)}...{GitHubRepository.Segments(branch)}");
    }

    private async Task<IEnumerable<RepositoryCheck>> JobsAsync(RepositoryAddress repository, string project, string pipeline, CancellationToken ct) =>
        (await ReadAsync(repository, $"{project}/pipelines/{Uri.EscapeDataString(pipeline)}/jobs?per_page=100", ct).ConfigureAwait(false)).Each().Reverse()
        .Select(j => Check($"{j.Line("stage")} › {j.Line("name")}", j.Line("status")));

    internal async Task<string> UserAsync(RepositoryAddress repository, CancellationToken ct)
    {
        if (!await api.HasTokenAsync(repository.Site, ct).ConfigureAwait(false))
        {
            throw new RepositoryException(RepositoryProblem.NeedsToken, $"{repository.ServiceName} knows what is yours only when you sign in on an Account card, or set a token in Settings › Integrations.");
        }

        return (await ReadAsync(repository, "user", ct).ConfigureAwait(false)).Line("username");
    }

    private async Task<JsonElement> ReadAsync(RepositoryAddress repository, string path, CancellationToken ct) =>
        (await api.GetAsync(repository.Site, path, Read, ct).ConfigureAwait(false)).Json;

    private static RepositoryDetails Details(
        RepositoryItem item, JsonElement json, IReadOnlyList<string> facts, IReadOnlyList<RepositoryCheck> checks, string note, bool isOpen)
    {
        string assigned = AssignedIn(json);
        (string text, bool isCut) = RepositoryJson.Text(json.At("description").Raw());
        return new RepositoryDetails(item, text, isCut, assigned.Length > 0 ? [.. facts, $"Assigned to {assigned}"] : facts, checks, note, isOpen, Assigned: assigned);
    }

    private static string Differences(JsonElement json)
    {
        var text = new StringBuilder();
        foreach (JsonElement commit in json.Each("commits"))
        {
            text.Append(commit.Line("short_id")).Append("  ").AppendLine(commit.Line("title"));
        }

        foreach (JsonElement file in json.Each("diffs"))
        {
            string change = file.IsTrue("new_file") ? "added" : file.IsTrue("deleted_file") ? "removed" : file.IsTrue("renamed_file") ? "renamed" : "modified";
            text.AppendLine().AppendLine($"{file.Line("new_path")}  ({change})");
            if (text.Length <= RepositoryJson.MaxText)
            {
                text.AppendLine(file.At("diff").Raw());
            }
        }

        return text.ToString();
    }

    /// <summary>GitLab lets a person choose only whether to squash; the rest is set in the project. The project's own choice is first.</summary>
    private static IReadOnlyList<RepositoryMergeMethod> Methods(string squash) => squash switch
    {
        "never" => [RepositoryMergeMethod.Merge],
        "always" => [RepositoryMergeMethod.Squash],
        "default_on" => [RepositoryMergeMethod.Squash, RepositoryMergeMethod.Merge],
        _ => [RepositoryMergeMethod.Merge, RepositoryMergeMethod.Squash]
    };

    internal static string AssignedIn(JsonElement json) => string.Join(", ", json.Each("assignees").Select(a => a.Line("username")).Where(a => a.Length > 0));

    internal static RepositoryItem Issue(RepositoryAddress repository, JsonElement json)
    {
        string number = json.Line("iid");
        (string state, RepositoryTone tone) = json.Line("state") == "opened" ? ("Open", RepositoryTone.Good) : ("Closed", RepositoryTone.Active);
        return new RepositoryItem(
            number, $"#{number}", "Issue", json.Line("title"), state, tone, json.Line("author", "username"), json.Date("created_at"), Labels(json), $"{repository.WebAddress}/-/issues/{Uri.EscapeDataString(number)}");
    }

    private static RepositoryItem Request(RepositoryAddress repository, JsonElement json)
    {
        string number = json.Line("iid");
        (string state, RepositoryTone tone) = json.Line("state") switch
        {
            "merged" => ("Merged", RepositoryTone.Active),
            "locked" => ("Merging", RepositoryTone.Active),
            "opened" => json.IsTrue("draft") ? ("Draft", RepositoryTone.Neutral) : ("Open", RepositoryTone.Good),
            _ => ("Closed", RepositoryTone.Bad)
        };
        return new RepositoryItem(
            number, $"!{number}", "Merge request", json.Line("title"), state, tone, json.Line("author", "username"), json.Date("created_at"), Labels(json), $"{repository.WebAddress}/-/merge_requests/{Uri.EscapeDataString(number)}");
    }

    private static RepositoryItem Pipeline(RepositoryAddress repository, JsonElement json)
    {
        string id = json.Line("id");
        RepositoryCheck check = Check(string.Empty, json.Line("status"));
        string title = json.Line("name");
        return new RepositoryItem(
            id, $"#{id}", "Pipeline", title.Length > 0 ? title : $"Pipeline of {json.Line("ref")}", check.State, check.Tone, json.Line("user", "username"), json.Date("created_at"),
            [.. new[] { json.Line("ref"), RepositoryJson.Words(json.Line("source")) }.Where(l => l.Length > 0)], $"{repository.WebAddress}/-/pipelines/{Uri.EscapeDataString(id)}");
    }

    private static RepositoryItem Branch(RepositoryAddress repository, string name, bool isProtected) =>
        new(name, string.Empty, "Branch", name, isProtected ? "Protected" : string.Empty, RepositoryTone.Neutral, string.Empty, null, [], $"{repository.WebAddress}/-/tree/{GitHubRepository.Segments(name)}");

    private static RepositoryItem Release(RepositoryAddress repository, JsonElement json)
    {
        string tag = json.Line("tag_name");
        (string state, RepositoryTone tone) = json.IsTrue("upcoming_release") ? ("Upcoming", RepositoryTone.Warning) : ("Published", RepositoryTone.Good);
        return new RepositoryItem(
            tag, tag, "Release", json.Line("name") is { Length: > 0 } name ? name : tag, state, tone, json.Line("author", "username"), json.Date("released_at"), [],
            RepositoryAction.IsRefName(tag) ? $"{repository.WebAddress}/-/releases/{Uri.EscapeDataString(tag)}" : $"{repository.WebAddress}/-/releases");
    }

    private static RepositoryCheck Check(string name, string status) => new(name, RepositoryJson.Words(status), status switch
    {
        "success" => RepositoryTone.Good,
        "failed" => RepositoryTone.Bad,
        "running" => RepositoryTone.Active,
        "canceled" or "skipped" => RepositoryTone.Neutral,
        _ => RepositoryTone.Warning
    });

    private static IReadOnlyList<string> Labels(JsonElement json) => [.. json.Each("labels").Select(l => l.Line()).Where(l => l.Length > 0)];
}
