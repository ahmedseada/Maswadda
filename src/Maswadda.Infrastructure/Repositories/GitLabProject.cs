using System.Globalization;
using System.Text.Json;
using Maswadda.Application.Repositories;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>
/// An issue board of a GitLab project (docs.gitlab.com/api/boards). A list of a board is a label. The lists by person,
/// milestone or iteration that paid editions add, and a board's own filter, are not shown.
/// </summary>
public sealed class GitLabProject(RepositoryApi api) : IProjectPort
{
    private const int PageSize = 30;
    private const int MaxParts = 3;
    private const string Label = "l:";

    private static readonly ProjectColumn Open = new(ProjectColumn.OpenId, "Open");
    private static readonly ProjectColumn Closed = new(ProjectColumn.ClosedId, "Closed");

    private readonly GitLabRepository _issues = new(api);

    public RepositoryService Service => RepositoryService.GitLab;

    public bool CanListMine => true;

    public Task<RepositoryResult<IReadOnlyList<ProjectAddress>>> GetMineAsync(RepositorySite site, CancellationToken ct = default) => RepositoryApi.ResultOfAsync<IReadOnlyList<ProjectAddress>>(async () => !await api.HasTokenAsync(site, ct).ConfigureAwait(false)
        ? throw new RepositoryException(RepositoryProblem.NeedsToken, "Sign in on an Account card first.")
        :
        [
            .. (await api.GetAsync(site, $"projects?membership=true&archived=false&simple=true&order_by=last_activity_at&per_page={PageSize}", GitLabRepository.Read, ct).ConfigureAwait(false)).Json.Each()
                .Select(p => ProjectAddress.Parse($"https://{site.Server}/{p.Line("path_with_namespace")}", site.Server)).OfType<ProjectAddress>()
        ]);

    public Task<RepositoryResult<ProjectBoard>> GetBoardAsync(ProjectAddress project, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            string path = $"{GitLabRepository.Root(project.Repository)}/boards{(project.Board.Length > 0 ? $"/{project.Board}" : "?per_page=1")}";
            JsonElement answer = (await api.GetAsync(project.Repository.Site, path, GitLabRepository.Read, ct).ConfigureAwait(false)).Json;

            // GitLab makes a project's first board only when somebody opens its page.
            JsonElement board = project.Board.Length > 0 ? answer : answer.Each().FirstOrDefault();
            IEnumerable<ProjectColumn> lists = board.Each("lists").Where(l => l.Line("label", "name").Length > 0)
                .OrderBy(l => int.TryParse(l.Line("position"), NumberStyles.None, CultureInfo.InvariantCulture, out int position) ? position : int.MaxValue)
                .Select(l => new ProjectColumn(Label + l.Line("label", "name"), l.Line("label", "name")));
            return new ProjectBoard(board.Line("name") is { Length: > 0 } name ? $"Board {name}" : "Issues", "list", [Open, .. lists, Closed]);
        });
    }

    public Task<RepositoryResult<RepositoryPage>> GetPageAsync(ProjectAddress project, ProjectBoard board, ProjectQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(query);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            RepositoryAddress repository = project.Repository;
            int page = int.TryParse(query.Start, NumberStyles.None, CultureInfo.InvariantCulture, out int start) ? start : 1;
            if (query.Mine)
            {
                await _issues.UserAsync(repository, ct).ConfigureAwait(false); // says so when nobody is signed in
            }

            string[] lists = [.. board.Columns.Select(LabelOf).OfType<string>()];
            bool isRest = query.Column?.Id == ProjectColumn.OpenId;
            string path = $"{GitLabRepository.Root(repository)}/issues?state={(query.Column?.Id == ProjectColumn.ClosedId ? "closed" : "opened")}"
                + (LabelOf(query.Column) is { } label ? $"&labels={Uri.EscapeDataString(label)}" : string.Empty)
                + (isRest && lists.Length > 0 ? $"&not[labels]={Uri.EscapeDataString(string.Join(',', lists))}" : string.Empty)
                + (query.Search.Length > 0 ? $"&search={Uri.EscapeDataString(query.Search)}&in=title" : string.Empty) + (query.Mine ? "&scope=assigned_to_me" : string.Empty);
            for (int part = 1; ; part++, page++)
            {
                RepositoryAnswer answer = await api.GetAsync(repository.Site, $"{path}&per_page={PageSize}&page={page}", GitLabRepository.Read, ct).ConfigureAwait(false);
                RepositoryItem[] rows =
                [
                    .. answer.Json.Each().Select(i => (Item: GitLabRepository.Issue(repository, i), Assigned: GitLabRepository.AssignedIn(i), IsOpen: i.Line("state") == "opened"))
                        .Select(i => (i.Item, i.Assigned, Column: ColumnOf(board, i.Item, i.IsOpen))).Where(i => !isRest || i.Column == Open).Select(i => Row(i.Item, i.Column, i.Assigned))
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

        ProjectColumn column = ColumnOf(board, details.Item, details.IsOpen);
        return new(new ProjectDetails(
            details, Row(details.Item, column, details.Assigned), column, details.IsOpen ? [.. board.Columns.Where(c => c != column)] : [new(ProjectColumn.OpenId, "Open again")]));
    }

    /// <summary>The label of a list; null for another column.</summary>
    internal static string? LabelOf(ProjectColumn? column) => column?.Id.StartsWith(Label, StringComparison.Ordinal) == true ? column.Id[Label.Length..] : null;

    /// <summary>An issue with the labels of two lists is in both on GitLab's page; here it is in the first.</summary>
    private static ProjectColumn ColumnOf(ProjectBoard board, RepositoryItem item, bool isOpen) =>
        !isOpen ? Closed : board.Columns.FirstOrDefault(c => LabelOf(c) is { } label && item.Labels.Contains(label)) ?? Open;

    private static RepositoryItem Row(RepositoryItem item, ProjectColumn column, string assigned) =>
        item with { State = column.Name, Tone = column == Closed ? RepositoryTone.Good : column == Open ? RepositoryTone.Neutral : RepositoryTone.Active, Author = assigned, Created = null, Labels = [] };
}
