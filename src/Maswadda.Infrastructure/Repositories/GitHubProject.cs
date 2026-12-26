using System.Globalization;
using System.Text.Json;
using Maswadda.Application.Repositories;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>
/// The issues of a GitHub repository by milestone. GitHub's own Projects need an organization permission that Maswadda's app
/// does not ask for, and those of a person have no permission for apps at all, so they are left out.
/// </summary>
public sealed class GitHubProject(RepositoryApi api) : IProjectPort
{
    private const int PageSize = 30;
    private const int MaxParts = 3;
    private const string Issues = "Issues: Read-only";
    private const string Milestone = "m:";

    private static readonly ProjectColumn NoMilestone = new(ProjectColumn.OpenId, "No milestone");
    private static readonly ProjectColumn Closed = new(ProjectColumn.ClosedId, "Closed");

    private readonly GitHubRepository _issues = new(api);

    public RepositoryService Service => RepositoryService.GitHub;

    public bool CanListMine => true;

    public Task<RepositoryResult<IReadOnlyList<ProjectAddress>>> GetMineAsync(RepositorySite site, CancellationToken ct = default) => RepositoryApi.ResultOfAsync<IReadOnlyList<ProjectAddress>>(async () => !await api.HasTokenAsync(Service, ct).ConfigureAwait(false)
        ? throw new RepositoryException(RepositoryProblem.NeedsToken, "Sign in on an Account card first.")
        :
        [
            .. (await api.GetAsync(Service, $"user/repos?sort=pushed&per_page={PageSize}", "Metadata: Read-only", ct).ConfigureAwait(false)).Json.Each()
                .Select(r => ProjectAddress.Parse($"https://github.com/{r.Line("full_name")}")).OfType<ProjectAddress>()
        ]);

    public Task<RepositoryResult<ProjectBoard>> GetBoardAsync(ProjectAddress project, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            JsonElement milestones = (await api.GetAsync(Service, $"{GitHubRepository.Root(project.Repository)}/milestones?state=open&sort=due_on&direction=asc&per_page=100", Issues, ct).ConfigureAwait(false)).Json;
            return new ProjectBoard("Issues by milestone", "milestone", [.. milestones.Each().Select(ColumnOf), NoMilestone, Closed]);
        });
    }

    public Task<RepositoryResult<RepositoryPage>> GetPageAsync(ProjectAddress project, ProjectBoard board, ProjectQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(query);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            int page = int.TryParse(query.Start, NumberStyles.None, CultureInfo.InvariantCulture, out int start) ? start : 1;
            string me = query.Mine ? await _issues.UserAsync(ct).ConfigureAwait(false) : string.Empty;
            string words = Quoted(query.Search);
            string path = words.Length > 0 ? $"search/issues?q={Uri.EscapeDataString(Question(project.Repository, query.Column, me, words))}&sort=created" : ListPath(project.Repository, query.Column, me);
            for (int part = 1; ; part++, page++)
            {
                RepositoryAnswer answer = await api.GetAsync(Service, $"{path}&per_page={PageSize}&page={page}", Issues, ct).ConfigureAwait(false);
                RepositoryItem[] rows =
                [
                    .. (words.Length > 0 ? answer.Json.Each("items") : answer.Json.Each()).Where(i => i.At("pull_request").ValueKind != JsonValueKind.Object).Select(i => Row(project.Repository, i))
                ];
                if (rows.Length > 0 || !answer.HasNextLink || part == MaxParts)
                {
                    return new RepositoryPage(rows, answer.HasNextLink ? (page + 1).ToString(CultureInfo.InvariantCulture) : null);
                }
            }
        });
    }

    public async Task<RepositoryResult<ProjectDetails>> GetDetailsAsync(ProjectAddress project, ProjectBoard board, string id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(board);
        RepositoryResult<RepositoryDetails> read = await _issues.GetDetailsAsync(project.Repository, RepositoryTab.Issues, id, ct).ConfigureAwait(false);
        if (read.Value is not { } details)
        {
            return new(null, read.Problem, read.Message);
        }

        ProjectColumn column = details.IsOpen ? details.Milestone ?? NoMilestone : Closed;
        return new(new ProjectDetails(
            details, Row(details.Item, column, details.Assigned), column, details.IsOpen ? [.. board.Columns.Where(c => c.Id != column.Id)] : [new(ProjectColumn.OpenId, "Open again")]));
    }

    internal static ProjectColumn ColumnOf(JsonElement milestone) => new(Milestone + milestone.Line("number"), milestone.Line("title"));

    /// <summary>The number of a milestone; null for another column.</summary>
    internal static int? MilestoneOf(ProjectColumn? column) =>
        column?.Id.StartsWith(Milestone, StringComparison.Ordinal) == true && int.TryParse(column.Id[Milestone.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : null;

    private static string ListPath(RepositoryAddress repository, ProjectColumn? column, string me)
    {
        string milestone = MilestoneOf(column) is { } number ? $"&milestone={number}" : column?.Id == ProjectColumn.OpenId ? "&milestone=none" : string.Empty;
        return $"{GitHubRepository.Root(repository)}/issues?state={StateOf(column)}{milestone}{(me.Length > 0 ? $"&assignee={Uri.EscapeDataString(me)}" : string.Empty)}";
    }

    /// <summary>The words stand in quotes, so that nothing in them is taken for another part of the question.</summary>
    private static string Question(RepositoryAddress repository, ProjectColumn? column, string me, string words) => string.Join(' ', new[]
    {
        words, $"in:title is:issue repo:{repository.Owner}/{repository.Name} state:{StateOf(column)}",
        MilestoneOf(column) is not null ? $"milestone:{Quoted(column!.Name)}" : column?.Id == ProjectColumn.OpenId ? "no:milestone" : string.Empty,
        me.Length > 0 ? $"assignee:{me}" : string.Empty
    }.Where(p => p.Length > 0));

    private static string StateOf(ProjectColumn? column) => column?.Id == ProjectColumn.ClosedId ? "closed" : "open";

    private static string Quoted(string words) => words.Replace("\"", " ", StringComparison.Ordinal).Replace("\\", " ", StringComparison.Ordinal).Trim() is { Length: > 0 } clean ? $"\"{clean}\"" : string.Empty;

    private static RepositoryItem Row(RepositoryAddress repository, JsonElement json) => Row(
        GitHubRepository.Issue(repository, json),
        json.Line("state") != "open" ? Closed : json.At("milestone") is { ValueKind: JsonValueKind.Object } milestone ? ColumnOf(milestone) : NoMilestone, GitHubRepository.AssignedIn(json));

    private static RepositoryItem Row(RepositoryItem item, ProjectColumn column, string assigned) =>
        item with { State = column.Name, Tone = column == Closed ? RepositoryTone.Good : column == NoMilestone ? RepositoryTone.Neutral : RepositoryTone.Active, Author = assigned, Created = null, Labels = [] };
}
