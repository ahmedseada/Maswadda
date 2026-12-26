using System.Globalization;
using System.Text.Json;
using Maswadda.Application.Repositories;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>GitHub's REST API (docs.github.com/rest, version 2026-03-10), reading only. Changes are in <see cref="GitHubControl"/>.</summary>
public sealed partial class GitHubRepository(RepositoryApi api) : IRepositoryPort
{
    private const int PageSize = 30;

    /// <summary>GitHub lists issues and pull requests together, so a part can have none of the kind that is asked for.</summary>
    private const int MaxParts = 3;

    private const string Issues = "Issues: Read-only";
    private const string PullRequests = "Pull requests: Read-only";
    private const string Actions = "Actions: Read-only";
    private const string Statuses = "Commit statuses: Read-only";
    private const string Contents = "Contents: Read-only";

    public RepositoryService Service => RepositoryService.GitHub;

    public bool CanShowMine(RepositoryTab tab) => true;

    public Task<RepositoryResult<RepositoryPage>> GetPageAsync(RepositoryAddress repository, RepositoryQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(query);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            int page = int.TryParse(query.Start, NumberStyles.None, CultureInfo.InvariantCulture, out int start) ? start : 1;
            string me = query.Mine ? Uri.EscapeDataString(await UserAsync(ct).ConfigureAwait(false)) : string.Empty;
            string state = query.Filter switch { RepositoryFilter.Open => "open", RepositoryFilter.Closed => "closed", _ => "all" };
            string root = Root(repository);
            switch (query.Tab)
            {
                case RepositoryTab.Builds:
                {
                    string status = query.Filter switch { RepositoryFilter.Open => "&status=in_progress", RepositoryFilter.Closed => "&status=completed", _ => string.Empty };
                    RepositoryAnswer runs = await api.GetAsync(Service, $"{root}/actions/runs?per_page={PageSize}&page={page}{status}{(query.Mine ? $"&actor={me}" : string.Empty)}", Actions, ct).ConfigureAwait(false);
                    return Page([.. runs.Json.Each("workflow_runs").Select(r => Run(repository, r))], runs, page);
                }

                case RepositoryTab.Branches:
                {
                    RepositoryAnswer branches = await api.GetAsync(Service, $"{root}/branches?per_page={PageSize}&page={page}", Contents, ct).ConfigureAwait(false);
                    return Page([.. branches.Json.Each().Select(b => Branch(repository, b)).Where(b => RepositoryAction.IsRefName(b.Id))], branches, page);
                }

                case RepositoryTab.Releases:
                {
                    RepositoryAnswer releases = await api.GetAsync(Service, $"{root}/releases?per_page={PageSize}&page={page}", Contents, ct).ConfigureAwait(false);
                    return Page([.. releases.Json.Each().Select(r => Release(repository, r))], releases, page);
                }

                case RepositoryTab.PullRequests when !query.Mine:
                {
                    RepositoryAnswer pulls = await api.GetAsync(Service, $"{root}/pulls?state={state}&per_page={PageSize}&page={page}", PullRequests, ct).ConfigureAwait(false);
                    return Page([.. pulls.Json.Each().Select(p => Pull(repository, p))], pulls, page);
                }

                default:
                {
                    // The list of pull requests has no filter for the author; the list of issues has one, and holds both.
                    bool wantsPulls = query.Tab == RepositoryTab.PullRequests;
                    string mine = !query.Mine ? string.Empty : wantsPulls ? $"&creator={me}" : $"&assignee={me}";
                    for (int part = 1; ; part++, page++)
                    {
                        RepositoryAnswer issues = await api.GetAsync(Service, $"{root}/issues?state={state}&per_page={PageSize}&page={page}{mine}", Issues, ct).ConfigureAwait(false);
                        RepositoryItem[] found =
                        [
                            .. issues.Json.Each().Where(i => i.At("pull_request").ValueKind == JsonValueKind.Object == wantsPulls)
                                .Select(i => wantsPulls ? Pull(repository, i) : Issue(repository, i))
                        ];
                        if (found.Length > 0 || !issues.HasNextLink || part == MaxParts)
                        {
                            return Page(found, issues, page);
                        }
                    }
                }
            }
        });
    }

    public Task<RepositoryResult<RepositoryDetails>> GetDetailsAsync(RepositoryAddress repository, RepositoryTab tab, string id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        string root = Root(repository);
        string number = Uri.EscapeDataString(id);
        if (tab == RepositoryTab.Branches)
        {
            return CompareWithMainAsync(repository, id, ct);
        }

        return RepositoryApi.ResultOfAsync(async () =>
        {
            var checks = new List<RepositoryCheck>();
            string note = string.Empty;
            JsonElement json;
            RepositoryItem item;
            var facts = new List<string>();
            string head = string.Empty;
            bool hasFailed = false;
            switch (tab)
            {
                case RepositoryTab.PullRequests:
                    json = (await api.GetAsync(Service, $"{root}/pulls/{number}", PullRequests, ct).ConfigureAwait(false)).Json;
                    item = Pull(repository, json);
                    facts.Add($"{json.Line("head", "ref")} → {json.Line("base", "ref")}");
                    if (json.Line("state") == "open" && json.At("mergeable").ValueKind == JsonValueKind.False)
                    {
                        facts.Add("Has conflicts with the target branch");
                    }

                    head = json.Line("head", "sha");
                    string commit = Uri.EscapeDataString(head);
                    string runs = await RepositoryJson.TryAsync(async () => checks.AddRange(
                        (await api.GetAsync(Service, $"{root}/actions/runs?head_sha={commit}&per_page=50", Actions, ct).ConfigureAwait(false)).Json
                        .Each("workflow_runs").Select(r => Check(r.Line("name"), r)))).ConfigureAwait(false);
                    string statuses = await RepositoryJson.TryAsync(async () => checks.AddRange(
                        (await api.GetAsync(Service, $"{root}/commits/{commit}/status?per_page=50", Statuses, ct).ConfigureAwait(false)).Json
                        .Each("statuses").Select(s => new RepositoryCheck(s.Line("context"), RepositoryJson.Words(s.Line("state")), ToneOf(s.Line("state")))))).ConfigureAwait(false);
                    note = runs.Length > 0 ? runs : statuses;
                    break;
                case RepositoryTab.Builds:
                    json = (await api.GetAsync(Service, $"{root}/actions/runs/{number}", Actions, ct).ConfigureAwait(false)).Json;
                    item = Run(repository, json);
                    hasFailed = item.Tone == RepositoryTone.Bad;
                    facts.Add($"{json.Line("name")}, branch {json.Line("head_branch")}, started by {RepositoryJson.Words(json.Line("event"))}");
                    note = await RepositoryJson.TryAsync(async () => checks.AddRange(
                        (await api.GetAsync(Service, $"{root}/actions/runs/{number}/jobs?per_page=100", Actions, ct).ConfigureAwait(false)).Json
                        .Each("jobs").Select(j => Check(j.Line("name"), j)))).ConfigureAwait(false);
                    break;
                case RepositoryTab.Releases:
                    json = (await api.GetAsync(Service, $"{root}/releases/{number}", Contents, ct).ConfigureAwait(false)).Json;
                    item = Release(repository, json);
                    facts.Add($"Tag {json.Line("tag_name")}");
                    break;
                default:
                    json = (await api.GetAsync(Service, $"{root}/issues/{number}", Issues, ct).ConfigureAwait(false)).Json;
                    item = Issue(repository, json);
                    break;
            }

            string assigned = AssignedIn(json);
            if (assigned.Length > 0)
            {
                facts.Add($"Assigned to {assigned}");
            }

            (string text, bool isCut) = RepositoryJson.Text(json.At("body").Raw());
            bool isOpen = tab == RepositoryTab.Builds ? json.Line("status") != "completed" : json.Line("state") == "open";
            return new RepositoryDetails(item, text, isCut, facts, checks, note, isOpen, head, hasFailed, Assigned: assigned,
                Milestone: json.At("milestone") is { ValueKind: JsonValueKind.Object } milestone ? GitHubProject.ColumnOf(milestone) : null);
        });
    }

    /// <summary>Asked of the user by name; a request to one of the user's teams is not in it.</summary>
    public Task<RepositoryResult<RepositoryPage>> GetReviewRequestsAsync(RepositoryAddress repository, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            string me = await UserAsync(ct).ConfigureAwait(false);
            RepositoryAnswer pulls = await api.GetAsync(Service, $"{Root(repository)}/pulls?state=open&per_page=100", PullRequests, ct).ConfigureAwait(false);
            return Page([.. pulls.Json.Each().Where(p => p.Each("requested_reviewers").Any(r => string.Equals(r.Line("login"), me, StringComparison.OrdinalIgnoreCase))).Select(p => Pull(repository, p))], pulls, 1);
        });
    }

    internal async Task<string> UserAsync(CancellationToken ct)
    {
        if (!await api.HasTokenAsync(Service, ct).ConfigureAwait(false))
        {
            throw new RepositoryException(RepositoryProblem.NeedsToken, "GitHub knows what is yours only when you sign in on an Account card, or set a token in Settings › Integrations.");
        }

        return (await api.GetAsync(Service, "user", "Metadata: Read-only", ct).ConfigureAwait(false)).Json.Line("login");
    }

    internal static string Root(RepositoryAddress repository) => $"repos/{Uri.EscapeDataString(repository.Owner)}/{Uri.EscapeDataString(repository.Name)}";

    private static RepositoryPage Page(IReadOnlyList<RepositoryItem> items, RepositoryAnswer answer, int page) =>
        new(items, answer.HasNextLink ? (page + 1).ToString(CultureInfo.InvariantCulture) : null);

    internal static string AssignedIn(JsonElement json) => string.Join(", ", json.Each("assignees").Select(a => a.Line("login")).Where(a => a.Length > 0));

    internal static RepositoryItem Issue(RepositoryAddress repository, JsonElement json)
    {
        string number = json.Line("number");
        (string state, RepositoryTone tone) = json.Line("state") == "open" ? ("Open", RepositoryTone.Good)
            : json.Line("state_reason") is "not_planned" or "duplicate" ? (RepositoryJson.Words(json.Line("state_reason")), RepositoryTone.Neutral)
            : ("Closed", RepositoryTone.Active);
        return new RepositoryItem(number, $"#{number}", "Issue", json.Line("title"), state, tone, json.Line("user", "login"), json.Date("created_at"), Labels(json), $"{repository.WebAddress}/issues/{Uri.EscapeDataString(number)}");
    }

    /// <summary>A pull request from the list of pull requests, from its own address, or from the list of issues.</summary>
    private static RepositoryItem Pull(RepositoryAddress repository, JsonElement json)
    {
        string number = json.Line("number");
        bool isMerged = json.Line("merged_at").Length > 0 || json.Line("pull_request", "merged_at").Length > 0;
        (string state, RepositoryTone tone) = isMerged ? ("Merged", RepositoryTone.Active)
            : json.Line("state") != "open" ? ("Closed", RepositoryTone.Bad)
            : json.IsTrue("draft") ? ("Draft", RepositoryTone.Neutral)
            : ("Open", RepositoryTone.Good);
        return new RepositoryItem(number, $"#{number}", "Pull request", json.Line("title"), state, tone, json.Line("user", "login"), json.Date("created_at"), Labels(json), $"{repository.WebAddress}/pull/{Uri.EscapeDataString(number)}");
    }

    private static RepositoryItem Run(RepositoryAddress repository, JsonElement json)
    {
        string id = json.Line("id");
        RepositoryCheck check = Check(string.Empty, json);
        string title = json.Line("display_title");
        return new RepositoryItem(
            id, $"#{json.Line("run_number")}", "Build", title.Length > 0 ? title : json.Line("name"), check.State, check.Tone, json.Line("actor", "login"), json.Date("created_at"),
            [.. new[] { json.Line("name"), json.Line("head_branch") }.Where(l => l.Length > 0)], $"{repository.WebAddress}/actions/runs/{Uri.EscapeDataString(id)}");
    }

    /// <summary>A run or job: its result when it has ended, else how far it is.</summary>
    private static RepositoryCheck Check(string name, JsonElement json)
    {
        string state = json.Line("conclusion") is { Length: > 0 } result ? result : json.Line("status");
        return new RepositoryCheck(name, RepositoryJson.Words(state), ToneOf(state));
    }

    private static RepositoryTone ToneOf(string state) => state switch
    {
        "success" => RepositoryTone.Good,
        "failure" or "timed_out" or "startup_failure" or "error" => RepositoryTone.Bad,
        "in_progress" => RepositoryTone.Active,
        "action_required" or "waiting" or "pending" or "queued" or "requested" => RepositoryTone.Warning,
        _ => RepositoryTone.Neutral
    };

    private static IReadOnlyList<string> Labels(JsonElement json) =>
        [.. json.Each("labels").Select(l => l.ValueKind == JsonValueKind.String ? l.Line() : l.Line("name")).Where(l => l.Length > 0)];
}
