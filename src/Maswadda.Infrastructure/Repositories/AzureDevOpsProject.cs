using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Maswadda.Application.Repositories;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>
/// The current sprint of an Azure DevOps team (REST 7.1, "work" and "wit"), by state. A project without a current sprint shows
/// all its open work items.
/// </summary>
public sealed class AzureDevOpsProject(RepositoryApi api) : IProjectPort
{
    private const int PageSize = 30;
    private const string State = "s:";
    private const string Version = AzureDevOpsRepository.Version;
    private const string Right = AzureDevOpsRepository.WorkItems;

    private static readonly string[] Categories = ["Proposed", "InProgress", "Resolved", "Completed"];

    // What a team plans in sprints. The other types, such as test plans, bring states that no sprint has.
    private static readonly string[] Planned = ["Microsoft.RequirementCategory", "Microsoft.TaskCategory", "Microsoft.BugCategory"];

    private readonly AzureDevOpsRepository _items = new(api);
    private readonly ConcurrentDictionary<string, ProjectColumn[]> _columns = new(StringComparer.OrdinalIgnoreCase);

    public RepositoryService Service => RepositoryService.AzureDevOps;

    /// <summary>Listing projects needs a right that Maswadda does not ask for.</summary>
    public bool CanListMine => false;

    public Task<RepositoryResult<IReadOnlyList<ProjectAddress>>> GetMineAsync(RepositorySite site, CancellationToken ct = default) =>
        Task.FromResult(new RepositoryResult<IReadOnlyList<ProjectAddress>>([]));

    public Task<RepositoryResult<ProjectBoard>> GetBoardAsync(ProjectAddress project, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            // Without a team the service takes the project's default one.
            string root = AzureDevOpsRepository.Root(project.Repository);
            string team = project.Board.Length > 0 ? $"{root}/{Uri.EscapeDataString(project.Board)}" : root;
            JsonElement sprint = (await ReadAsync($"{team}/_apis/work/teamsettings/iterations?$timeframe=current&{Version}", ct).ConfigureAwait(false)).Each("value").FirstOrDefault();
            string path = sprint.At("path").Raw();
            return new ProjectBoard(path.Length > 0 ? TitleOf(sprint) : "No current sprint: all open work items", "state", await ColumnsAsync(project.Repository, ct).ConfigureAwait(false), path);
        });
    }

    public Task<RepositoryResult<RepositoryPage>> GetPageAsync(ProjectAddress project, ProjectBoard board, ProjectQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(query);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            Dictionary<string, string> categories = await _items.CategoriesAsync(project.Repository, ct).ConfigureAwait(false);
            string where = "[System.TeamProject] = @project";
            if (board.Sprint.Length > 0)
            {
                where += $" AND [System.IterationPath] = {Text(board.Sprint)}";
            }

            if (StateOf(query.Column) is { } state)
            {
                where += $" AND [System.State] = {Text(state)}";
            }
            else if (categories.Where(c => c.Value == "Removed" || (board.Sprint.Length == 0 && AzureDevOpsRepository.IsClosed(c.Value))).Select(c => Text(c.Key)).ToArray() is { Length: > 0 } hidden)
            {
                where += $" AND [System.State] NOT IN ({string.Join(", ", hidden)})";
            }

            where += query.Mine ? " AND [System.AssignedTo] = @Me" : string.Empty;
            where += query.Search.Length > 0 ? $" AND [System.Title] CONTAINS {Text(query.Search)}" : string.Empty;
            return await _items.QueryAsync(project.Repository, where, query.Start, w => Row(AzureDevOpsRepository.WorkItem(project.Repository, w, categories), AzureDevOpsRepository.AssignedIn(w)), ct).ConfigureAwait(false);
        });
    }

    public Task<RepositoryResult<ProjectDetails>> GetDetailsAsync(ProjectAddress project, ProjectBoard board, string id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(board);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            RepositoryDetails details = await _items.WorkItemAsync(project.Repository, Uri.EscapeDataString(id), ct).ConfigureAwait(false);
            JsonElement type = await TypeAsync(api, project.Repository, details.Item.Kind, ct).ConfigureAwait(false);
            string now = details.Item.State;
            return new ProjectDetails(details, Row(details.Item, details.Assigned), ColumnOf(now), [.. NextStates(type, now).Select(ColumnOf)]);
        });
    }

    internal static ProjectColumn ColumnOf(string state) => new(State + state, state);

    /// <summary>The state of a column; null for another one.</summary>
    internal static string? StateOf(ProjectColumn? column) => column?.Id.StartsWith(State, StringComparison.Ordinal) == true ? column.Id[State.Length..] : null;

    internal static Task<JsonElement> TypeAsync(RepositoryApi api, RepositoryAddress repository, string type, CancellationToken ct) =>
        AzureDevOpsRepository.ReadAsync(api, $"{AzureDevOpsRepository.Root(repository)}/_apis/wit/workitemtypes/{Uri.EscapeDataString(type)}?{Version}", Right, ct);

    /// <summary>The states that the type lets an item go to from <paramref name="now"/>, in the order of the type. Removing is left to Azure's page.</summary>
    internal static IEnumerable<string> NextStates(JsonElement type, string now)
    {
        HashSet<string> reachable = [.. type.At("transitions").Each(now).Select(t => t.Line("to"))];
        return type.Each("states").Where(s => s.Line("category") != "Removed").Select(s => s.Line("name")).Where(s => s != now && reachable.Contains(s));
    }

    private async Task<ProjectColumn[]> ColumnsAsync(RepositoryAddress repository, CancellationToken ct)
    {
        string root = AzureDevOpsRepository.Root(repository);
        if (_columns.TryGetValue(root, out ProjectColumn[]? known))
        {
            return known;
        }

        Task<JsonElement> types = ReadAsync($"{root}/_apis/wit/workitemtypes?{Version}", ct);
        JsonElement groups = await ReadAsync($"{root}/_apis/wit/workitemtypecategories?{Version}", ct).ConfigureAwait(false);
        HashSet<string> planned = [.. groups.Each("value").Where(g => Planned.Contains(g.Line("referenceName"))).SelectMany(g => g.Each("workItemTypes")).Select(t => t.Line("name"))];
        ProjectColumn[] columns =
        [
            .. (await types.ConfigureAwait(false)).Each("value").Where(t => planned.Contains(t.Line("name"))).SelectMany(t => t.Each("states"))
                .Where(s => Categories.Contains(s.Line("category"))).DistinctBy(s => s.Line("name")).OrderBy(s => Array.IndexOf(Categories, s.Line("category"))).Select(s => ColumnOf(s.Line("name")))
        ];
        return _columns[root] = columns;
    }

    private Task<JsonElement> ReadAsync(string path, CancellationToken ct) => AzureDevOpsRepository.ReadAsync(api, path, Right, ct);

    private static string TitleOf(JsonElement sprint)
    {
        string dates = string.Join(" – ", new[] { sprint.Date("attributes", "startDate"), sprint.Date("attributes", "finishDate") }.OfType<DateTimeOffset>().Select(d => d.UtcDateTime.ToString("d", CultureInfo.CurrentCulture)));
        return dates.Length > 0 ? $"{sprint.Line("name")} · {dates}" : sprint.Line("name");
    }

    /// <summary>A text in the query language, where a quote is doubled.</summary>
    private static string Text(string value) => $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";

    private static RepositoryItem Row(RepositoryItem item, string assigned) => item with { Author = assigned, Created = null, Labels = [] };
}
