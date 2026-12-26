namespace Maswadda.Application.Repositories;

/// <summary>Everything Maswadda can change in a repository. Deleting, force push, publishing, settings, secrets and members are left out on purpose.</summary>
public enum RepositoryActionKind
{
    CreateIssue = 0,
    Comment = 1,
    CloseIssue = 2,
    ReopenIssue = 3,
    CreatePullRequest = 4,
    Approve = 5,
    Merge = 6,
    RerunBuild = 7,
    RerunFailedJobs = 8,
    CancelBuild = 9,
    CreateBranch = 10,

    /// <summary>A draft, which only people with write access see. Publishing stays with the service.</summary>
    CreateDraftRelease = 11,

    /// <summary>A release that everyone sees at once, for a service without drafts.</summary>
    CreateRelease = 12,

    /// <summary>Puts an issue or work item into another column of its board.</summary>
    MoveItem = 13,
    AssignToMe = 14
}

public enum RepositoryMergeMethod
{
    Merge = 0,
    Squash = 1,

    /// <summary>The commits are put on top of the target, without a merge commit.</summary>
    Rebase = 2,

    /// <summary>The commits are put on top of the target and joined by a merge commit. Only Azure DevOps has this.</summary>
    RebaseMerge = 3
}

/// <summary>One change, as the user asked for it.</summary>
public sealed record RepositoryAction(RepositoryActionKind Kind)
{
    public const int MaxTitle = 256;
    public const int MaxText = 60_000;

    /// <summary>The issue, pull request or build; empty for something new.</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>The comment belongs to a pull request.</summary>
    public bool OnPullRequest { get; init; }

    public string Title { get; init; } = string.Empty;

    public string Text { get; init; } = string.Empty;

    /// <summary>The new branch, the branch of a new pull request, or the tag of a release.</summary>
    public string Branch { get; init; } = string.Empty;

    /// <summary>Where a new branch or release starts, or where a new pull request goes.</summary>
    public string Target { get; init; } = string.Empty;

    /// <summary>The commit the user saw: an approval or a merge is for this one only.</summary>
    public string Commit { get; init; } = string.Empty;

    public RepositoryMergeMethod Method { get; init; }

    /// <summary>The column that an item leaves; null when it is in none.</summary>
    public ProjectColumn? From { get; init; }

    /// <summary>The column that an item goes to, or that a new one starts in.</summary>
    public ProjectColumn? To { get; init; }

    /// <summary>The Azure DevOps sprint of a new work item.</summary>
    public string Sprint { get; init; } = string.Empty;

    /// <summary>What is wrong with it, or null.</summary>
    public string? Problem() => Problem(RepositoryWords.For(RepositoryService.GitHub));

    /// <summary>What is wrong with it in the words of its service, or null.</summary>
    public string? Problem(RepositoryWords words) => Kind switch
    {
        _ when Title.Length > MaxTitle => $"The title is longer than {MaxTitle} characters.",
        _ when Text.Length > MaxText => $"The text is longer than {MaxText:N0} characters.",
        RepositoryActionKind.CreateIssue => string.IsNullOrWhiteSpace(Title) ? "Type a title." : null,
        RepositoryActionKind.CreatePullRequest => string.IsNullOrWhiteSpace(Title) ? "Type a title."
            : BranchProblem(Branch) ?? BranchProblem(Target) ?? (Branch == Target ? "Choose two different branches." : null),
        RepositoryActionKind.CreateBranch => BranchProblem(Branch) ?? BranchProblem(Target),
        RepositoryActionKind.CreateDraftRelease or RepositoryActionKind.CreateRelease => IsRefName(Branch) ? BranchProblem(Target) : "Type a tag, for example v1.2.0.",
        _ when !IsNumber(Id) => $"Open the {words.Issue}, {words.Request} or {words.Build} first.",
        RepositoryActionKind.Comment => string.IsNullOrWhiteSpace(Text) ? "Type a comment." : null,
        RepositoryActionKind.MoveItem => To is null || To == From ? "Choose where to move it." : null,
        RepositoryActionKind.Approve or RepositoryActionKind.Merge => IsCommit(Commit) ? null : $"Read the {words.Request} again first.",
        _ => null
    };

    /// <summary>git's rules for the name of a branch or tag. Such a name can't change the rest of an address either.</summary>
    public static bool IsRefName(string? name) =>
        name is { Length: > 0 and <= 200 }
        && !name.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '~' or '^' or ':' or '?' or '*' or '[' or '\\' || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)
        && !name.Contains("..", StringComparison.Ordinal) && !name.Contains("@{", StringComparison.Ordinal) && name != "@" && name[0] != '-' && name[^1] != '.'
        && name.Split('/').All(part => part.Length > 0 && part[0] != '.' && !part.EndsWith(".lock", StringComparison.Ordinal));

    private static string? BranchProblem(string name) => IsRefName(name) ? null : name.Length == 0 ? "Type the name of a branch." : "This is not a name for a branch.";

    private static bool IsNumber(string id) => id.Length is > 0 and <= 20 && id.All(char.IsAsciiDigit);

    private static bool IsCommit(string commit) => commit.Length is >= 7 and <= 64 && commit.All(char.IsAsciiHexDigit);
}

/// <summary>What the service says about a change before it is made. Reading it changes nothing.</summary>
/// <param name="Subject">What it is about, for example "#4 Add it"; text from outside.</param>
/// <param name="IsDone">The repository is already as the change would make it.</param>
/// <param name="Refusal">Why it can't be done now; empty when it can.</param>
/// <param name="Results">
/// The ids of what this same change has made so far: equal comments, issues or drafts of this account. When no answer came,
/// a new id here says that the change did happen.
/// </param>
public sealed record RepositoryActionState(string Subject, bool IsDone, string Refusal, IReadOnlyList<string> Results);

/// <param name="Message">What happened, in words for the user.</param>
/// <param name="WebAddress">The page of what was made or changed, made from checked names.</param>
/// <param name="WasDoneBefore">Nothing was sent: it was already so.</param>
public sealed record RepositoryDone(string Message, string WebAddress, bool WasDoneBefore = false);

/// <summary>
/// The changes of one service. Only <see cref="RepositoryControl"/> calls it, which checks and asks first. It is apart from
/// <see cref="IRepositoryPort"/>, which only reads.
/// </summary>
public interface IRepositoryControlPort
{
    RepositoryService Service { get; }

    /// <summary>Whether the service has such a change at all.</summary>
    bool Can(RepositoryActionKind kind) => kind != RepositoryActionKind.CreateRelease;

    /// <summary>The account the change would be made with at the repository's server, asked now.</summary>
    Task<RepositoryResult<string>> GetAccountAsync(RepositoryAddress repository, CancellationToken ct = default);

    /// <summary>Reads how things are, right before a change.</summary>
    Task<RepositoryResult<RepositoryActionState>> CheckAsync(RepositoryAddress repository, RepositoryAction action, string account, CancellationToken ct = default);

    /// <summary>Makes the change, once. <see cref="RepositoryProblem.Unsure"/> when it was sent and no answer came.</summary>
    Task<RepositoryResult<RepositoryDone>> DoAsync(RepositoryAddress repository, RepositoryAction action, CancellationToken ct = default);
}
