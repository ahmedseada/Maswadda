using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Maswadda.Application.Mcp.Import;
using Maswadda.Application.Repositories;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>
/// The REST API of Azure DevOps Services (learn.microsoft.com/rest/api/azure/devops, version 7.1). Work items belong to the
/// project, not to one repository. The old name.visualstudio.com organizations are read at dev.azure.com too.
/// </summary>
public sealed partial class AzureDevOpsRepository(RepositoryApi api) : IRepositoryPort
{
    private const int PageSize = 30;
    internal const string Version = "api-version=7.1";
    internal const string WorkItems = "Work Items (Read)";
    internal const string Code = "Code (Read)";
    internal const string Build = "Build (Read)";

    // A team names its states itself; only their category says what is open. They change rarely, and the answer is large.
    private readonly ConcurrentDictionary<string, Dictionary<string, string>> _categories = new(StringComparer.OrdinalIgnoreCase);

    public RepositoryService Service => RepositoryService.AzureDevOps;

    /// <summary>The list of builds takes a person's name and not an id, and a name can belong to two.</summary>
    public bool CanShowMine(RepositoryTab tab) => tab is RepositoryTab.Issues or RepositoryTab.PullRequests;

    /// <summary>Azure DevOps has no releases of a repository.</summary>
    public bool HasTab(RepositoryTab tab) => tab <= RepositoryTab.Branches;

    public Task<RepositoryResult<RepositoryPage>> GetPageAsync(RepositoryAddress repository, RepositoryQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(query);
        return RepositoryApi.ResultOfAsync(() => query.Tab switch
        {
            RepositoryTab.PullRequests => PullsAsync(repository, query, ct),
            RepositoryTab.Builds => BuildsAsync(repository, query, ct),
            RepositoryTab.Branches => BranchesAsync(repository, query, ct),
            _ => WorkItemsAsync(repository, query, ct)
        });
    }

    public Task<RepositoryResult<RepositoryPage>> GetReviewRequestsAsync(RepositoryAddress repository, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            string me = (await WhoAsync(api, repository, ct).ConfigureAwait(false)).Id;
            RepositoryAnswer answer = await PullPageAsync(repository, $"active&searchCriteria.reviewerId={Uri.EscapeDataString(me)}", 0, ct).ConfigureAwait(false);
            RepositoryItem[] pulls = [.. answer.Json.Each("value").Select(p => Pull(repository, p))];
            return new RepositoryPage(pulls, pulls.Length == PageSize ? Next(PageSize) : null);
        });
    }

    public Task<RepositoryResult<RepositoryDetails>> GetDetailsAsync(RepositoryAddress repository, RepositoryTab tab, string id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        string number = Uri.EscapeDataString(id);
        return RepositoryApi.ResultOfAsync(() => tab switch
        {
            RepositoryTab.PullRequests => PullAsync(repository, number, ct),
            RepositoryTab.Builds => BuildAsync(repository, number, ct),
            RepositoryTab.Branches => BranchAsync(repository, id, ct),
            _ => WorkItemAsync(repository, number, ct)
        });
    }

    private async Task<RepositoryPage> WorkItemsAsync(RepositoryAddress repository, RepositoryQuery query, CancellationToken ct)
    {
        Dictionary<string, string> categories = await CategoriesAsync(repository, ct).ConfigureAwait(false);
        string where = "[System.TeamProject] = @project";
        string[] closed = [.. categories.Where(c => IsClosed(c.Value)).Select(c => $"'{c.Key.Replace("'", "''", StringComparison.Ordinal)}'")];
        if (query.Filter != RepositoryFilter.All && closed.Length > 0)
        {
            where += $" AND [System.State] {(query.Filter == RepositoryFilter.Open ? "NOT IN" : "IN")} ({string.Join(", ", closed)})";
        }

        if (query.Mine)
        {
            where += " AND [System.AssignedTo] = @Me";
        }

        return await QueryAsync(repository, where, query.Start, w => WorkItem(repository, w, categories), ct).ConfigureAwait(false);
    }

    /// <summary>One part of the work items that match, the newest first.</summary>
    internal async Task<RepositoryPage> QueryAsync(RepositoryAddress repository, string where, string? start, Func<JsonElement, RepositoryItem> read, CancellationToken ct)
    {
        int skip = Skip(start);

        // The query gives ids only and has no "skip", so each part asks for the ids up to its end.
        RepositoryAnswer ids = await api.QueryWorkItemsAsync(
            Root(repository), $"SELECT [System.Id] FROM WorkItems WHERE {where} ORDER BY [System.CreatedDate] DESC, [System.Id] DESC", skip + PageSize + 1, WorkItems, ct).ConfigureAwait(false);
        string[] all = [.. ids.Json.Each("workItems").Select(w => w.Line("id"))];
        string[] wanted = [.. all.Skip(skip).Take(PageSize)];
        if (wanted.Length == 0)
        {
            return new RepositoryPage([], null);
        }

        RepositoryAnswer answer = await api.GetAsync(
            Service,
            $"{Root(repository)}/_apis/wit/workitems?ids={string.Join(',', wanted)}&fields=System.Id,System.WorkItemType,System.Title,System.State,System.CreatedBy,System.CreatedDate,System.AssignedTo,System.Tags&errorPolicy=omit&{Version}",
            WorkItems, ct).ConfigureAwait(false);
        return new RepositoryPage(
            [.. answer.Json.Each("value").Where(w => w.ValueKind == JsonValueKind.Object).Select(read).OrderBy(w => Array.IndexOf(wanted, w.Id))],
            all.Length > skip + PageSize ? Next(skip + PageSize) : null);
    }

    internal async Task<RepositoryDetails> WorkItemAsync(RepositoryAddress repository, string id, CancellationToken ct)
    {
        Dictionary<string, string> categories = await CategoriesAsync(repository, ct).ConfigureAwait(false);
        JsonElement json = (await api.GetAsync(Service, $"{Root(repository)}/_apis/wit/workitems/{id}?{Version}", WorkItems, ct).ConfigureAwait(false)).Json;
        JsonElement fields = json.At("fields");
        List<string> facts = [];
        string assigned = AssignedIn(json);
        if (assigned.Length > 0)
        {
            facts.Add($"Assigned to {assigned}");
        }

        if (fields.Line("System.IterationPath") is { Length: > 0 } iteration)
        {
            facts.Add($"Iteration {iteration}");
        }

        // A bug keeps its text in another field than the other types do.
        string[] parts =
        [
            .. new[] { "System.Description", "Microsoft.VSTS.TCM.ReproSteps", "Microsoft.VSTS.Common.AcceptanceCriteria" }
                .Select(f => ImportParsers.HtmlToText(fields.At(f).Raw())).Where(t => t.Length > 0)
        ];
        (string text, bool isCut) = RepositoryJson.Text(string.Join("\n\n", parts));
        return new RepositoryDetails(WorkItem(repository, json, categories), text, isCut, facts, [], string.Empty, IsOpen: !IsClosed(categories.GetValueOrDefault(fields.Line("System.State"))), Assigned: assigned);
    }

    private async Task<RepositoryPage> PullsAsync(RepositoryAddress repository, RepositoryQuery query, CancellationToken ct)
    {
        int skip = Skip(query.Start);
        string mine = query.Mine ? $"&searchCriteria.creatorId={Uri.EscapeDataString((await WhoAsync(api, repository, ct).ConfigureAwait(false)).Id)}" : string.Empty;
        if (query.Filter == RepositoryFilter.Closed)
        {
            // Completed and abandoned are two states, and the service filters by one: all are read, and the open ones left out.
            RepositoryAnswer mixed = await PullPageAsync(repository, $"all{mine}", skip, ct).ConfigureAwait(false);
            JsonElement[] both = [.. mixed.Json.Each("value")];
            return new RepositoryPage(
                [.. both.Where(p => p.Line("status") != "active").Select(p => Pull(repository, p))],
                both.Length == PageSize ? Next(skip + PageSize) : null);
        }

        RepositoryAnswer answer = await PullPageAsync(repository, (query.Filter == RepositoryFilter.Open ? "active" : "all") + mine, skip, ct).ConfigureAwait(false);
        RepositoryItem[] pulls = [.. answer.Json.Each("value").Select(p => Pull(repository, p))];
        return new RepositoryPage(pulls, pulls.Length == PageSize ? Next(skip + PageSize) : null);
    }

    private Task<RepositoryAnswer> PullPageAsync(RepositoryAddress repository, string status, int skip, CancellationToken ct) =>
        api.GetAsync(Service, $"{RepositoryRoot(repository)}/pullrequests?searchCriteria.status={status}&$top={PageSize}&$skip={skip}&{Version}", Code, ct);

    private async Task<RepositoryDetails> PullAsync(RepositoryAddress repository, string id, CancellationToken ct)
    {
        JsonElement json = (await api.GetAsync(Service, $"{RepositoryRoot(repository)}/pullrequests/{id}?{Version}", Code, ct).ConfigureAwait(false)).Json;
        List<string> facts = [$"{Branch(json.Line("sourceRefName"))} → {Branch(json.Line("targetRefName"))}"];
        if (json.Line("mergeStatus") == "conflicts")
        {
            facts.Add("Has conflicts with the target branch");
        }

        List<RepositoryCheck> checks = [];
        string builds = await RepositoryJson.TryAsync(async () => checks.AddRange(
            (await api.GetAsync(
                Service,
                $"{Root(repository)}/_apis/build/builds?branchName=refs/pull/{id}/merge&repositoryId={Uri.EscapeDataString(json.Line("repository", "id"))}&repositoryType=TfsGit&maxBuildsPerDefinition=1&queryOrder=queueTimeDescending&$top=20&{Version}",
                Build, ct).ConfigureAwait(false)).Json.Each("value").Select(b => Check(b.Line("definition", "name"), b.Line("status"), b.Line("result"))))).ConfigureAwait(false);
        string statuses = await RepositoryJson.TryAsync(async () => checks.AddRange(
            (await api.GetAsync(Service, $"{RepositoryRoot(repository)}/pullRequests/{id}/statuses?{Version}", Code, ct).ConfigureAwait(false)).Json
            .Each("value").GroupBy(s => $"{s.Line("context", "genre")}/{s.Line("context", "name")}".TrimStart('/'))
            .Select(g => (Name: g.Key, State: g.MaxBy(s => s.Date("creationDate")).Line("state")))
            .Select(s => new RepositoryCheck(s.Name, RepositoryJson.Words(s.State), ToneOf(s.State))))).ConfigureAwait(false);
        (string text, bool isCut) = RepositoryJson.Text(json.At("description").Raw());
        return new RepositoryDetails(Pull(repository, json), text, isCut, facts, checks, builds.Length > 0 ? builds : statuses, IsOpen: json.Line("status") == "active", Commit: json.Line("lastMergeSourceCommit", "commitId"));
    }

    private async Task<RepositoryPage> BuildsAsync(RepositoryAddress repository, RepositoryQuery query, CancellationToken ct)
    {
        // The list of builds takes the repository's id, not its name.
        string id = (await api.GetAsync(Service, $"{RepositoryRoot(repository)}?{Version}", Code, ct).ConfigureAwait(false)).Json.Line("id");
        string status = query.Filter switch { RepositoryFilter.Open => "&statusFilter=inProgress", RepositoryFilter.Closed => "&statusFilter=completed", _ => string.Empty };
        string from = query.Start is { } start ? $"&continuationToken={Uri.EscapeDataString(start)}" : string.Empty;
        RepositoryAnswer answer = await api.GetAsync(
            Service, $"{Root(repository)}/_apis/build/builds?repositoryId={Uri.EscapeDataString(id)}&repositoryType=TfsGit&queryOrder=queueTimeDescending&$top={PageSize}{status}{from}&{Version}", Build, ct).ConfigureAwait(false);
        return new RepositoryPage([.. answer.Json.Each("value").Select(b => BuildItem(repository, b))], answer.ContinuationToken is { Length: > 0 } next && next != query.Start ? next : null);
    }

    private async Task<RepositoryDetails> BuildAsync(RepositoryAddress repository, string id, CancellationToken ct)
    {
        JsonElement json = (await api.GetAsync(Service, $"{Root(repository)}/_apis/build/builds/{id}?{Version}", Build, ct).ConfigureAwait(false)).Json;
        List<RepositoryCheck> jobs = [];
        string note = await RepositoryJson.TryAsync(async () => jobs.AddRange(
            (await api.GetAsync(Service, $"{Root(repository)}/_apis/build/builds/{id}/timeline?{Version}", Build, ct).ConfigureAwait(false)).Json
            .Each("records").Where(r => r.Line("type") == "Job").OrderBy(r => r.Date("startTime") ?? DateTimeOffset.MaxValue)
            .Select(r => Check(r.Line("name"), r.Line("state"), r.Line("result"))))).ConfigureAwait(false);
        List<string> facts = [$"{json.Line("definition", "name")}, branch {Branch(json.Line("sourceBranch"))}, started by {StarterOf(json.Line("reason"))}"];
        return new RepositoryDetails(
            BuildItem(repository, json), string.Empty, false, facts, jobs, note, IsOpen: json.Line("status") != "completed", HasFailed: json.Line("result") is "failed" or "partiallySucceeded", WasStopped: json.Line("result") == "canceled");
    }

    internal async Task<Dictionary<string, string>> CategoriesAsync(RepositoryAddress repository, CancellationToken ct)
    {
        string root = Root(repository);
        if (!_categories.TryGetValue(root, out Dictionary<string, string>? categories))
        {
            categories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonElement state in (await api.GetAsync(Service, $"{root}/_apis/wit/workitemtypes?{Version}", WorkItems, ct).ConfigureAwait(false)).Json.Each("value").SelectMany(t => t.Each("states")))
            {
                categories.TryAdd(state.Line("name"), state.Line("category"));
            }

            _categories[root] = categories;
        }

        return categories;
    }

    private static string StarterOf(string reason) => reason switch
    {
        "individualCI" or "batchedCI" => "a push",
        "pullRequest" => "a pull request",
        "manual" => "a person",
        "schedule" => "a schedule",
        _ => RepositoryJson.Words(reason).ToLowerInvariant()
    };

    internal static string Root(RepositoryAddress repository) => $"{Uri.EscapeDataString(repository.Owner)}/{Uri.EscapeDataString(repository.Project)}";

    internal static string RepositoryRoot(RepositoryAddress repository) => $"{Root(repository)}/_apis/git/repositories/{Uri.EscapeDataString(repository.Name)}";

    private static int Skip(string? start) => int.TryParse(start, NumberStyles.None, CultureInfo.InvariantCulture, out int skip) ? skip : 0;

    private static string Next(int skip) => skip.ToString(CultureInfo.InvariantCulture);

    internal static string AssignedIn(JsonElement json) => Person(json.At("fields", "System.AssignedTo"));

    internal static RepositoryItem WorkItem(RepositoryAddress repository, JsonElement json, Dictionary<string, string> categories)
    {
        JsonElement fields = json.At("fields");
        string id = json.Line("id");
        string state = fields.Line("System.State");
        RepositoryTone tone = categories.GetValueOrDefault(state) switch
        {
            "InProgress" or "Resolved" => RepositoryTone.Active,
            "Completed" => RepositoryTone.Good,
            _ => RepositoryTone.Neutral
        };
        return new RepositoryItem(
            id, $"#{id}", fields.Line("System.WorkItemType"), fields.Line("System.Title"), state, tone, Person(fields.At("System.CreatedBy")), fields.Date("System.CreatedDate"),
            fields.Line("System.Tags").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), $"{repository.ProjectAddress}/_workitems/edit/{Uri.EscapeDataString(id)}");
    }

    private static RepositoryItem Pull(RepositoryAddress repository, JsonElement json)
    {
        string id = json.Line("pullRequestId");
        (string state, RepositoryTone tone) = json.Line("status") switch
        {
            "active" when json.IsTrue("isDraft") => ("Draft", RepositoryTone.Neutral),
            "active" => ("Active", RepositoryTone.Good),
            "completed" => ("Completed", RepositoryTone.Active),
            "abandoned" => ("Abandoned", RepositoryTone.Bad),
            var other => (RepositoryJson.Words(other), RepositoryTone.Neutral)
        };
        return new RepositoryItem(
            id, $"!{id}", "Pull request", json.Line("title"), state, tone, json.Line("createdBy", "displayName"), json.Date("creationDate"),
            [.. json.Each("labels").Select(l => l.Line("name")).Where(l => l.Length > 0)], $"{repository.WebAddress}/pullrequest/{Uri.EscapeDataString(id)}");
    }

    private static RepositoryItem BuildItem(RepositoryAddress repository, JsonElement json)
    {
        string id = json.Line("id");
        RepositoryCheck check = Check(json.Line("definition", "name"), json.Line("status"), json.Line("result"));
        return new RepositoryItem(
            id, json.Line("buildNumber"), "Build", check.Name, check.State, check.Tone, json.Line("requestedFor", "displayName"), json.Date("queueTime"),
            [.. new[] { Branch(json.Line("sourceBranch")) }.Where(l => l.Length > 0)], $"{repository.ProjectAddress}/_build/results?buildId={Uri.EscapeDataString(id)}");
    }

    private static RepositoryCheck Check(string name, string status, string result)
    {
        string state = status == "completed" && result.Length > 0 ? result : status;
        return new RepositoryCheck(name, RepositoryJson.Words(state), ToneOf(state));
    }

    private static RepositoryTone ToneOf(string state) => state switch
    {
        "succeeded" => RepositoryTone.Good,
        "failed" or "error" => RepositoryTone.Bad,
        "inProgress" => RepositoryTone.Active,
        "partiallySucceeded" or "succeededWithIssues" or "pending" or "notStarted" or "postponed" => RepositoryTone.Warning,
        _ => RepositoryTone.Neutral
    };

    /// <summary>A person is an object in new answers and "Name &lt;mail&gt;" in old ones.</summary>
    private static string Person(JsonElement json) => json.ValueKind == JsonValueKind.Object ? json.Line("displayName") : json.Line().Split('<')[0].Trim();

    internal static string Branch(string name) => name.StartsWith(Heads, StringComparison.Ordinal) ? name[Heads.Length..] : name;
}
