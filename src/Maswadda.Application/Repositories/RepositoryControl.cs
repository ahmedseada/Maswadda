using System.Collections.Concurrent;

namespace Maswadda.Application.Repositories;

/// <summary>
/// Whether one card may change one repository. Only the user turns it on. It lives in memory with its card and is never
/// stored, so a copied, pasted, imported or restored card starts with it off.
/// </summary>
public sealed class RepositoryControlSwitch
{
    private volatile string? _address;

    public void TurnOn(RepositoryAddress repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        _address = repository.WebAddress;
    }

    public void TurnOff() => _address = null;

    public bool IsOnFor(RepositoryAddress? repository) => repository is not null && _address == repository.WebAddress;
}

/// <summary>The question before a change: exactly what, where and as whom.</summary>
public sealed record RepositoryPlan(string Title, string What, string Repository, string Account, string ConfirmLabel)
{
    public string Message => $"{What}\n\nRepository: {Repository}\nAccount: {Account}";
}

/// <summary>
/// The one way to change a repository, for cards and for whatever starts a change later. It checks the switch, the account
/// and how things are now, asks the user, looks again, and sends the change once. After a time-out it looks whether the
/// change happened before it sends it again.
/// </summary>
public sealed class RepositoryControl(IEnumerable<IRepositoryControlPort> ports)
{
    private const int MaxShownText = 400;

    private readonly IRepositoryControlPort[] _ports = [.. ports];
    private readonly ConcurrentDictionary<(string, RepositoryAction), bool> _running = new();

    /// <summary>Changes that were sent without a known end, with what the same change had made before.</summary>
    private readonly ConcurrentDictionary<(string, RepositoryAction), IReadOnlyList<string>> _unsure = new();

    public bool CanControl(RepositoryService service) => PortOf(service) is not null;

    public bool Can(RepositoryService service, RepositoryActionKind kind) => PortOf(service)?.Can(kind) == true;

    /// <param name="ask">Shows the plan and says whether the user agreed. Called on any thread, once per change.</param>
    /// <returns>No value and no problem when the user said no.</returns>
    public async Task<RepositoryResult<RepositoryDone>> RunAsync(
        RepositoryControlSwitch control, RepositoryAddress repository, RepositoryAction action, Func<RepositoryPlan, CancellationToken, Task<bool>> ask, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(ask);
        if (!control.IsOnFor(repository))
        {
            return Refused($"Changes to {repository.Label} are off on this card. Turn them on in its right-click menu.");
        }

        if (PortOf(repository.Service) is not { } port)
        {
            return Refused($"Maswadda can't change anything on {repository.ServiceName} yet.");
        }

        if (!port.Can(action.Kind))
        {
            return Refused($"{repository.ServiceName} has no such change.");
        }

        if (action.Problem(repository.Words) is { } problem)
        {
            return Refused(problem);
        }

        (string, RepositoryAction) key = (repository.WebAddress, action);
        if (!_running.TryAdd(key, true))
        {
            return Refused("This is being done already.");
        }

        try
        {
            RepositoryResult<string> account = await port.GetAccountAsync(repository, ct).ConfigureAwait(false);
            if (account.Value is not { } name)
            {
                return new(null, account.Problem, account.Message);
            }

            (RepositoryActionState? state, RepositoryResult<RepositoryDone>? end) = await LookAsync(port, repository, action, key, name, ct).ConfigureAwait(false);
            if (end is not null)
            {
                return end;
            }

            if (!await ask(PlanOf(repository, action, state!.Subject, name), ct).ConfigureAwait(false))
            {
                return new(null);
            }

            // The question can be open for long: everything it said must still be true.
            ct.ThrowIfCancellationRequested();
            if (!control.IsOnFor(repository))
            {
                return Refused("Changes were turned off. Nothing was sent.");
            }

            RepositoryResult<string> now = await port.GetAccountAsync(repository, ct).ConfigureAwait(false);
            if (now.Value != name)
            {
                return now.Value is null ? new(null, now.Problem, now.Message) : Refused($"The account is now {now.Value}, not {name}. Nothing was sent.");
            }

            string asked = state.Subject;
            (state, end) = await LookAsync(port, repository, action, key, name, ct).ConfigureAwait(false);
            if (end is not null)
            {
                return end;
            }

            if (state!.Subject != asked)
            {
                return Refused("It changed while the question was open. Nothing was sent. Try again.");
            }

            ct.ThrowIfCancellationRequested();
            if (!control.IsOnFor(repository))
            {
                return Refused("Changes were turned off. Nothing was sent.");
            }

            // From here it is not cancelled: a change that is half sent leaves nobody knowing whether it happened.
            _unsure[key] = state.Results;
            RepositoryResult<RepositoryDone> done = await port.DoAsync(repository, action, CancellationToken.None).ConfigureAwait(false);
            if (done.Problem != RepositoryProblem.Unsure)
            {
                _unsure.TryRemove(key, out _);
            }

            return done;
        }
        finally
        {
            _running.TryRemove(key, out _);
        }
    }

    private async Task<(RepositoryActionState? State, RepositoryResult<RepositoryDone>? End)> LookAsync(
        IRepositoryControlPort port, RepositoryAddress repository, RepositoryAction action, (string, RepositoryAction) key, string account, CancellationToken ct)
    {
        RepositoryResult<RepositoryActionState> look = await port.CheckAsync(repository, action, account, ct).ConfigureAwait(false);
        if (look.Value is not { } state)
        {
            return (null, new(null, look.Problem, look.Message));
        }

        if (_unsure.TryGetValue(key, out IReadOnlyList<string>? before) && state.Results.Except(before).Any())
        {
            _unsure.TryRemove(key, out _);
            return (state, new(new RepositoryDone("It had worked the first time, so nothing was sent again.", repository.WebAddress, WasDoneBefore: true)));
        }

        if (state.IsDone)
        {
            _unsure.TryRemove(key, out _);
            return (state, new(new RepositoryDone($"{state.Subject}: this is already so. Nothing was sent.", repository.WebAddress, WasDoneBefore: true)));
        }

        return state.Refusal.Length > 0 ? (state, new(null, RepositoryProblem.Conflict, state.Refusal)) : (state, null);
    }

    private static RepositoryPlan PlanOf(RepositoryAddress repository, RepositoryAction action, string subject, string account)
    {
        string text = action.Text.Trim();
        string shown = text.Length <= MaxShownText ? text : $"{text[..(char.IsHighSurrogate(text[MaxShownText - 1]) ? MaxShownText - 1 : MaxShownText)]}… ({text.Length:N0} characters)";
        string words = shown.Length > 0 ? $"\n\n{shown}" : string.Empty;
        string commit = action.Commit.Length > 7 ? action.Commit[..7] : action.Commit;
        (string issue, string request, string build) = (repository.Words.Issue, repository.Words.Request, repository.Words.Build);
        string merge = repository.Service == RepositoryService.AzureDevOps ? "Complete" : "Merge";
        (string title, string what, string confirm) = action.Kind switch
        {
            RepositoryActionKind.CreateIssue => ($"Create this {issue}?", $"New {issue}: {action.Title.Trim()}{(subject.Length > 0 ? $"\n{subject}" : string.Empty)}{(action.Sprint.Length > 0 ? $"\nSprint: {action.Sprint}" : string.Empty)}{(action.To is { } column ? $"\nIn: {column.Name}" : string.Empty)}{words}", $"Create {issue}"),
            RepositoryActionKind.Comment => ("Send this comment?", $"Comment on {subject}:{words}", "Send comment"),
            RepositoryActionKind.CloseIssue => ($"Close this {issue}?", $"Close {subject}", $"Close {issue}"),
            RepositoryActionKind.ReopenIssue => ($"Open this {issue} again?", $"Open again: {subject}", $"Reopen {issue}"),
            RepositoryActionKind.MoveItem => ($"Move this {issue}?", $"Move {subject}", $"Move {issue}"),
            RepositoryActionKind.AssignToMe => ($"Assign this {issue} to you?", $"Assign {subject}", "Assign to me"),
            RepositoryActionKind.CreatePullRequest => ($"Create this {request}?", $"New {request}: {action.Title.Trim()}\n{action.Branch} → {action.Target}{words}", $"Create {request}"),
            RepositoryActionKind.Approve => ($"Approve this {request}?", $"Approve {subject}\nCommit {commit}{words}", "Approve"),
            RepositoryActionKind.Merge => ($"{merge} this {request}?", $"{merge} {subject}\nCommit {commit}, {MethodName(repository.Service, action.Method)}", merge),
            RepositoryActionKind.RerunBuild => ($"Run this {build} again?", $"Run every job of {subject} again", "Run again"),
            RepositoryActionKind.RerunFailedJobs => ("Run the failed jobs again?", $"Run the failed jobs of {subject} again, and what depends on them", "Run failed jobs"),
            RepositoryActionKind.CancelBuild => ($"Stop this {build}?", $"Stop {subject}", $"Stop {build}"),
            RepositoryActionKind.CreateBranch => ("Create this branch?", $"New branch {action.Branch}, starting at {action.Target}", "Create branch"),
            RepositoryActionKind.CreateRelease => ("Create this release now?",
                $"Release {(action.Title.Trim() is { Length: > 0 } name ? name : action.Branch)}\n{subject}\n\nThis is not a draft: {repository.ServiceName} has none. Everyone who can see the project sees the release at once.{words}", "Create release"),
            _ => ("Create this draft release?", $"Draft release {(action.Title.Trim() is { Length: > 0 } named ? named : action.Branch)}\nTag {action.Branch}, made from {action.Target} when somebody publishes it{words}", "Create draft")
        };
        return new RepositoryPlan(title, what, $"{repository.Label} on {repository.ServiceName}", account, confirm);
    }

    /// <summary>GitLab's projects set how a merge is made; a person chooses only whether to squash.</summary>
    private static string MethodName(RepositoryService service, RepositoryMergeMethod method) => method switch
    {
        RepositoryMergeMethod.Merge when service == RepositoryService.GitLab => "not squashed, in the way that the project is set to merge",
        RepositoryMergeMethod.Squash => "squashed to one commit",
        RepositoryMergeMethod.Rebase => "its commits rebased on the target",
        RepositoryMergeMethod.RebaseMerge => "its commits rebased on the target, with a merge commit",
        _ => "with a merge commit"
    };

    private IRepositoryControlPort? PortOf(RepositoryService service) => _ports.FirstOrDefault(p => p.Service == service);

    private static RepositoryResult<RepositoryDone> Refused(string message) => new(null, RepositoryProblem.NotAllowed, message);
}
