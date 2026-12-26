namespace Maswadda.Application.Repositories;

/// <summary>
/// The work of one project: the current sprint of an Azure DevOps team, a board of a GitLab project, or the issues of a
/// GitHub repository by milestone. Only names are kept from an address, as in <see cref="RepositoryAddress"/>.
/// </summary>
/// <param name="Repository">The project. For Azure DevOps its name stands for the repository too, because work belongs to no repository.</param>
/// <param name="Board">The Azure DevOps team or the number of the GitLab board; empty for the project's own first one, and for GitHub.</param>
public sealed record ProjectAddress(RepositoryAddress Repository, string Board = "")
{
    private static readonly string[] TeamPages = ["taskboard", "backlog", "capacity", "analytics"];

    public string Label => Board.Length > 0 && Repository.Service == RepositoryService.AzureDevOps ? $"{Repository.Label} · {Board}" : Repository.Label;

    /// <summary>The page of the work, made from the names only.</summary>
    public string WebAddress => Repository.Service switch
    {
        RepositoryService.GitHub => $"{Repository.WebAddress}/milestones",
        RepositoryService.GitLab => $"{Repository.WebAddress}/-/boards{(Board.Length > 0 ? $"/{Board}" : string.Empty)}",
        _ => $"{Repository.ProjectAddress}/_sprints{(Board.Length > 0 ? $"/taskboard/{Uri.EscapeDataString(Board)}" : string.Empty)}"
    };

    /// <summary>Reads the address of a project, board, sprint or repository; null when it is not on one of the services.</summary>
    /// <param name="ownServer">The GitLab server that the user has set.</param>
    public static ProjectAddress? Parse(string? text, string? ownServer = null)
    {
        if (RepositoryAddress.ParseProject(text, ownServer) is not var (project, pages))
        {
            return null;
        }

        string board = project.Service switch
        {
            RepositoryService.GitLab when pages is ["boards", var number, ..] && number.Length <= 20 && number.All(char.IsAsciiDigit) => number,
            RepositoryService.AzureDevOps when pages is ["_sprints", var page, var team, ..] && TeamPages.Contains(page, StringComparer.OrdinalIgnoreCase) => team,
            RepositoryService.AzureDevOps when pages is ["_boards", "board", "t", var team, ..] => team,
            RepositoryService.AzureDevOps when pages is ["_backlogs", "backlog", var team, ..] => team,
            _ => string.Empty
        };
        return board.Length == 0 || RepositoryAddress.IsName(board) ? new(project, board) : null;
    }

    /// <summary>Reads the address that a card has stored, as <see cref="RepositoryAddress.ParseStored"/> does.</summary>
    public static ProjectAddress? ParseStored(string? text) =>
        Parse(text) ?? (Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) && GitLabServers.HostOf(uri.GetLeftPart(UriPartial.Authority)) is { } server
            && Parse(text, server) is { } own && own.WebAddress == text ? own : null);
}

/// <summary>One column: a state in Azure DevOps, a list of a GitLab board, or a milestone on GitHub.</summary>
/// <param name="Id">What the service needs to find it; it is stored on the card as the chosen filter.</param>
public sealed record ProjectColumn(string Id, string Name)
{
    /// <summary>Issues that are in no list yet, or have no milestone.</summary>
    public const string OpenId = "open";

    /// <summary>Closed issues. Moving there closes one, and moving out opens it again.</summary>
    public const string ClosedId = "closed";
}

/// <summary>What is shown: its name, its columns, and what the service calls them.</summary>
/// <param name="Title">For example "Sprint 12 · 14/12/2026 – 27/12/2026".</param>
/// <param name="ColumnWord">"state", "list" or "milestone".</param>
/// <param name="Sprint">The Azure DevOps iteration that new work goes into; empty when there is none.</param>
public sealed record ProjectBoard(string Title, string ColumnWord, IReadOnlyList<ProjectColumn> Columns, string Sprint = "");

/// <param name="Column">Only this column; null for all that is open, or for the whole sprint.</param>
/// <param name="Search">Words in the title; empty for all.</param>
/// <param name="Start">Where the next part starts, as the last page gave it; null for the first part.</param>
public sealed record ProjectQuery(ProjectColumn? Column, bool Mine = false, string Search = "", string? Start = null);

/// <summary>An open row.</summary>
/// <param name="Row">The row as the list shows it now.</param>
/// <param name="Column">Where it is; null when it is in no column of this board.</param>
/// <param name="Moves">Where it can go from there.</param>
public sealed record ProjectDetails(RepositoryDetails Details, RepositoryItem Row, ProjectColumn? Column, IReadOnlyList<ProjectColumn> Moves);

/// <summary>
/// The work of a project, read only. A row is a <see cref="RepositoryItem"/> whose state is its column and whose author is who
/// it is assigned to. Changes go through <see cref="RepositoryControl"/>.
/// </summary>
public interface IProjectPort
{
    RepositoryService Service { get; }

    /// <summary>Whether <see cref="GetMineAsync"/> can list projects.</summary>
    bool CanListMine { get; }

    /// <summary>The projects of the signed-in user that were used last.</summary>
    Task<RepositoryResult<IReadOnlyList<ProjectAddress>>> GetMineAsync(RepositorySite site, CancellationToken ct = default);

    Task<RepositoryResult<ProjectBoard>> GetBoardAsync(ProjectAddress project, CancellationToken ct = default);

    Task<RepositoryResult<RepositoryPage>> GetPageAsync(ProjectAddress project, ProjectBoard board, ProjectQuery query, CancellationToken ct = default);

    Task<RepositoryResult<ProjectDetails>> GetDetailsAsync(ProjectAddress project, ProjectBoard board, string id, CancellationToken ct = default);
}
