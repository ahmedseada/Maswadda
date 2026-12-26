namespace Maswadda.Application.Repositories;

public enum RepositoryTab
{
    /// <summary>GitHub issues, or the work items of the Azure DevOps project.</summary>
    Issues = 0,
    PullRequests = 1,

    /// <summary>GitHub Actions runs, or Azure Pipelines builds.</summary>
    Builds = 2,

    /// <summary>GitHub only.</summary>
    Branches = 3,

    /// <summary>GitHub only.</summary>
    Releases = 4
}

/// <summary>Which rows to show. For builds, Open means running and Closed means finished.</summary>
public enum RepositoryFilter
{
    Open = 0,
    Closed = 1,
    All = 2
}

/// <summary>The color of a state. The state's own word always stands beside it.</summary>
public enum RepositoryTone
{
    Neutral = 0,
    Active = 1,
    Good = 2,
    Warning = 3,
    Bad = 4
}

/// <param name="Start">Where the next part starts, as the last page gave it; null for the first part.</param>
public sealed record RepositoryQuery(RepositoryTab Tab, RepositoryFilter Filter, bool Mine = false, string? Start = null);

/// <summary>One row. Held in memory only.</summary>
/// <param name="Id">What the service asks for to open it.</param>
/// <param name="Number">What people call it, for example "#12".</param>
/// <param name="Kind">For example "Issue", "Bug" or "Pull request".</param>
/// <param name="WebAddress">Its page, made from the repository's names and never taken from an answer.</param>
public sealed record RepositoryItem(
    string Id, string Number, string Kind, string Title, string State, RepositoryTone Tone, string Author, DateTimeOffset? Created, IReadOnlyList<string> Labels, string WebAddress);

public sealed record RepositoryPage(IReadOnlyList<RepositoryItem> Items, string? Next);

/// <summary>One check, build or job, with the word for its state.</summary>
public sealed record RepositoryCheck(string Name, string State, RepositoryTone Tone);

/// <summary>An open row as plain text. Held in memory only.</summary>
/// <param name="Facts">Short lines such as the branches or who it is assigned to.</param>
/// <param name="ChecksNote">Why some checks are missing; empty when all were read.</param>
/// <param name="IsOpen">An open issue or pull request, or a build that still runs.</param>
/// <param name="Commit">The newest commit of a pull request when it was read; empty for the rest.</param>
/// <param name="HasFailed">A build that ended with a failure.</param>
public sealed record RepositoryDetails(
    RepositoryItem Item, string Text, bool IsCut, IReadOnlyList<string> Facts, IReadOnlyList<RepositoryCheck> Checks, string ChecksNote,
    bool IsOpen = false, string Commit = "", bool HasFailed = false);

/// <summary>What the top of the card shows. What could not be read is null.</summary>
/// <param name="Branch">The main branch.</param>
/// <param name="LastBuild">The newest build of that branch.</param>
/// <param name="MergeMethods">How the repository lets pull requests be merged.</param>
public sealed record RepositoryOverview(
    string Branch, RepositoryCheck? LastBuild, int? OpenIssues, int? OpenPullRequests, IReadOnlyList<RepositoryMergeMethod> MergeMethods);

/// <summary>A longer text that is read on its own: a log or a comparison.</summary>
public sealed record RepositoryText(string Heading, string Title, string Text, bool IsCut, string WebAddress);

public enum RepositoryProblem
{
    None = 0,

    /// <summary>Nothing can be read without a token.</summary>
    NeedsToken = 1,

    /// <summary>The token is wrong, expired or removed.</summary>
    TokenRefused = 2,

    /// <summary>The token or its user has no right to read this.</summary>
    NoAccess = 3,
    NotFound = 4,
    RateLimit = 5,
    Offline = 6,
    Failed = 7,

    /// <summary>It can't be done as the repository is now: newer commits, a protected branch, a conflict, or already done otherwise.</summary>
    Conflict = 8,

    /// <summary>A change was sent and no answer came: it may have happened.</summary>
    Unsure = 9,

    /// <summary>Maswadda did not send it: changes are off, or the same one is running.</summary>
    NotAllowed = 10
}

/// <summary>What a service answered. <see cref="Value"/> is set only without a problem.</summary>
public sealed record RepositoryResult<T>(T? Value, RepositoryProblem Problem = RepositoryProblem.None, string Message = "");

/// <summary>Issues, pull requests and builds of a repository, read only: nothing here can create, change, comment, merge or start anything.</summary>
public interface IRepositoryPort
{
    RepositoryService Service { get; }

    /// <summary>Whether the service can tell which rows of <paramref name="tab"/> belong to the token's user.</summary>
    bool CanShowMine(RepositoryTab tab);

    Task<RepositoryResult<RepositoryPage>> GetPageAsync(RepositoryAddress repository, RepositoryQuery query, CancellationToken ct = default);

    Task<RepositoryResult<RepositoryDetails>> GetDetailsAsync(RepositoryAddress repository, RepositoryTab tab, string id, CancellationToken ct = default);

    /// <summary>Whether the service has this list.</summary>
    bool HasTab(RepositoryTab tab) => tab <= RepositoryTab.Builds;

    /// <summary>The top of the card; null when the service has none.</summary>
    Task<RepositoryResult<RepositoryOverview>> GetOverviewAsync(RepositoryAddress repository, CancellationToken ct = default) =>
        Task.FromResult(new RepositoryResult<RepositoryOverview>(null));

    /// <summary>What <paramref name="branch"/> has that <paramref name="target"/> does not, as text.</summary>
    Task<RepositoryResult<RepositoryText>> CompareAsync(RepositoryAddress repository, string target, string branch, CancellationToken ct = default) =>
        Task.FromResult(new RepositoryResult<RepositoryText>(null));

    /// <summary>The log of the first step of a build that failed: its end, as text.</summary>
    Task<RepositoryResult<RepositoryText>> GetFailedLogAsync(RepositoryAddress repository, string buildId, CancellationToken ct = default) =>
        Task.FromResult(new RepositoryResult<RepositoryText>(null));
}

/// <summary>Keeps one personal access token per service, encrypted (DPAPI, current Windows user) inside the app settings.</summary>
public interface IRepositoryTokenStore
{
    /// <summary>The token, or null when there is none or this Windows user can't read it.</summary>
    string? GetToken(RepositoryService service);

    /// <summary>Encrypts and saves the token; null removes it. False when the text can't be a token.</summary>
    Task<bool> SaveTokenAsync(RepositoryService service, string? token, CancellationToken ct = default);
}
