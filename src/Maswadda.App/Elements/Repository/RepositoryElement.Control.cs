using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ProjectFolders;
using Maswadda.App.ViewModels;
using Maswadda.Application.Git;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;

namespace Maswadda.App.Elements;

/// <summary>
/// What the Repository card can change, and the longer texts it reads. Changes are off until the user turns them on for this
/// card and repository; every one goes through <see cref="RepositoryControl"/>, which asks first.
/// </summary>
public sealed partial class RepositoryElementViewModel
{
    private CancellationTokenSource? _overviewCall;
    private RepositoryOverview? _overview;
    private RepositoryText? _reading;

    /// <summary>Opens the form for a new issue, pull request, branch or release, by the tab.</summary>
    public ICommand NewCommand { get; private set; } = null!;

    public ICommand CompareCommand { get; private set; } = null!;

    public ICommand CloseIssueCommand { get; private set; } = null!;

    public ICommand ReopenIssueCommand { get; private set; } = null!;

    public ICommand ApproveCommand { get; private set; } = null!;

    public ICommand RerunCommand { get; private set; } = null!;

    public ICommand RerunFailedCommand { get; private set; } = null!;

    public ICommand CancelBuildCommand { get; private set; } = null!;

    public ICommand ReadLogCommand { get; private set; } = null!;

    public ICommand CloseReadingCommand { get; private set; } = null!;

    public ICommand OpenLinkedFolderCommand { get; private set; } = null!;

    /// <summary>Opens a folder in Explorer; tests replace it.</summary>
    public Action<string>? OpenFolder { get; set; }

    public RepositoryOverview? Overview
    {
        get => _overview;
        private set
        {
            _overview = value;
            Notify(nameof(Overview), nameof(HasOverview), nameof(OverviewText), nameof(LastBuildText), nameof(MergeChoices));
        }
    }

    public bool HasOverview => Overview is not null;

    /// <summary>For example "main · 4 issues · 2 pull requests"; the last build stands beside it.</summary>
    public string OverviewText => Overview is not { } top ? string.Empty : string.Join(" · ", new[]
    {
        top.Branch,
        top.OpenIssues is { } issues ? Count(issues, Words.Issue) : string.Empty,
        top.OpenPullRequests is { } pulls ? Count(pulls, Words.Request) : string.Empty
    }.Where(p => p.Length > 0));

    /// <summary>A log or a comparison, shown over the open row.</summary>
    public RepositoryText? Reading
    {
        get => _reading;
        private set
        {
            _reading = value;
            Notify(nameof(Reading), nameof(HasReading));
        }
    }

    public bool HasReading => Reading is not null;

    /// <summary>Branches and releases have no states to choose from.</summary>
    public bool HasFilters => ElementCore.Data.Tab <= RepositoryTab.Builds;

    public bool IsBranches => ElementCore.Data.Tab == RepositoryTab.Branches;

    public bool CanCreate => IsControlOn && IsShown && !HasForm && ElementCore.Data.Tab != RepositoryTab.Builds;

    public string NewLabel => ElementCore.Data.Tab switch
    {
        RepositoryTab.PullRequests => $"+ New {Words.Request}",
        RepositoryTab.Branches => "+ New branch",
        RepositoryTab.Releases => HasDrafts ? "+ New draft release" : "+ New release",
        _ => $"+ New {Words.Issue}"
    };

    public override bool CanComment => base.CanComment && ElementCore.Data.Tab is RepositoryTab.Issues or RepositoryTab.PullRequests;

    public bool CanCloseIssue => IsControlOn && IsOpenOf(RepositoryTab.Issues) && Open!.Details.IsOpen;

    public bool CanReopenIssue => IsControlOn && IsOpenOf(RepositoryTab.Issues) && !Open!.Details.IsOpen;

    public bool CanReview => IsControlOn && IsOpenOf(RepositoryTab.PullRequests) && Open!.Details is { IsOpen: true, Commit.Length: > 0 };

    public bool CanRerun => CanRunAgain(RepositoryActionKind.RerunBuild);

    public bool CanRerunFailed => CanRunAgain(RepositoryActionKind.RerunFailedJobs) && (Open!.Details.HasFailed || Open.Details.WasStopped);

    public string CloseIssueLabel => $"Close {Words.Issue}…";

    public string ReopenIssueLabel => $"Reopen {Words.Issue}…";

    public string MergeLabel => IsAzure ? "Complete ▾" : "Merge ▾";

    public string MergeToolTip => $"{(IsAzure ? "Completes the pull request with" : "Merges")} the commit that you see here, and nothing newer";

    public string RerunFailedLabel => IsGitLab ? "Retry…" : IsAzure ? "Rerun failed jobs…" : "Run failed jobs…";

    public string StopLabel => IsGitLab ? "Cancel pipeline…" : IsAzure ? "Cancel…" : "Stop…";

    public string LogLabel => IsGitLab ? "Log of the failed job" : "Log of the failed step";

    public string LastBuildText => Overview?.LastBuild is { } last ? $"Last {Words.Build}{(IsGitLab ? string.Empty : $": {last.Name}")}" : string.Empty;

    public bool CanCancelBuild => IsControlOn && IsOpenOf(RepositoryTab.Builds) && Open!.Details.IsOpen;

    /// <summary>Reading a log changes nothing, so it needs no permission on the card.</summary>
    public bool CanReadLog => IsOpenOf(RepositoryTab.Builds) && Open!.Details.HasFailed;

    /// <summary>The ways to merge that the repository allows.</summary>
    public IReadOnlyList<ActionDescriptor> MergeChoices =>
    [
        .. (Overview?.MergeMethods ?? [RepositoryMergeMethod.Merge, RepositoryMergeMethod.Squash, RepositoryMergeMethod.Rebase]).Select(method => new ActionDescriptor(
            $"repository.merge.{method}",
            method switch
            {
                RepositoryMergeMethod.Squash => IsAzure ? "Squash Commit…" : "Squash and Merge…",
                RepositoryMergeMethod.Rebase => IsAzure ? "Rebase and Fast-Forward…" : "Rebase and Merge…",
                RepositoryMergeMethod.RebaseMerge => "Semi-Linear Merge…",
                _ => IsAzure ? "Merge (No Fast Forward)…" : "Merge…"
            },
            ChangeCommand(() => OpenAction(RepositoryActionKind.Merge) with { Method = method })))
    ];

    private bool IsGitLab => Repository?.Service == RepositoryService.GitLab;

    private bool IsAzure => Repository?.Service == RepositoryService.AzureDevOps;

    private bool HasDrafts => Repository is not { } repository || Changes?.Can(repository.Service, RepositoryActionKind.CreateRelease) != true;

    private string Count(int count, string word) => count == 1 ? $"1 {word}" : $"{count.ToString("N0", Culture)} {word}s";

    private bool CanRunAgain(RepositoryActionKind kind) =>
        IsControlOn && IsOpenOf(RepositoryTab.Builds) && !Open!.Details.IsOpen && Changes!.Can(Repository!.Service, kind);

    private bool IsOpenOf(RepositoryTab tab) => Open is not null && ElementCore.Data.Tab == tab;

    private void SetUpControl()
    {
        NewCommand = new RelayCommand(NewForm, onError: OnError);
        CompareCommand = new RelayCommand(
            () => Form = new RepositoryForm(null, "Compare two branches", "Compare") { Branch = IsOpenOf(RepositoryTab.Branches) ? Open!.Row.Item.Id : string.Empty, Target = Overview?.Branch ?? string.Empty }, onError: OnError);
        CloseIssueCommand = ChangeCommand(() => OpenAction(RepositoryActionKind.CloseIssue));
        ReopenIssueCommand = ChangeCommand(() => OpenAction(RepositoryActionKind.ReopenIssue));
        ApproveCommand = ChangeCommand(() => OpenAction(RepositoryActionKind.Approve));
        RerunCommand = ChangeCommand(() => OpenAction(RepositoryActionKind.RerunBuild));
        RerunFailedCommand = ChangeCommand(() => OpenAction(RepositoryActionKind.RerunFailedJobs));
        CancelBuildCommand = ChangeCommand(() => OpenAction(RepositoryActionKind.CancelBuild));
        ReadLogCommand = new AsyncRelayCommand(ReadLogAsync, onError: OnError);
        CloseReadingCommand = new RelayCommand(() => Reading = null, onError: OnError);
        OpenLinkedFolderCommand = new AsyncRelayCommand(OpenLinkedFolderAsync, onError: OnError);
    }

    private void AddControlActions(ActionList actions)
    {
        AddControlAction(actions, RepositoryLabel);
        actions.Add(new ActionDescriptor("repository.folder", "Open Its Folder on This PC", OpenLinkedFolderCommand)
        {
            Group = ActionGroups.Element, Order = 2, Placement = ActionPlacement.ContextMenu, ToolTip = "The pad's project folder, or a connected Folder card, that came from this repository"
        });
    }

    protected override void OnOpenChanged() => Reading = null;

    protected override void CheckControl()
    {
        if (!Control.IsOnFor(Repository))
        {
            _overviewCall?.Cancel();
            if (Overview is not null)
            {
                Overview = null;
            }
        }

        base.CheckControl();
    }

    protected override void StopControl()
    {
        base.StopControl();
        _overviewCall?.Cancel();
        Overview = null;
    }

    protected override void NotifyControl()
    {
        base.NotifyControl();
        Notify(
            nameof(CanCreate), nameof(NewLabel), nameof(CanCloseIssue), nameof(CanReopenIssue), nameof(CanReview),
            nameof(CanRerun), nameof(CanRerunFailed), nameof(CanCancelBuild), nameof(CanReadLog), nameof(IsBranches), nameof(HasFilters),
            nameof(RerunFailedLabel), nameof(StopLabel), nameof(LogLabel), nameof(CloseIssueLabel), nameof(ReopenIssueLabel), nameof(MergeLabel), nameof(MergeToolTip), nameof(MergeChoices));
    }

    private void NewForm()
    {
        if (!IsControlOn)
        {
            return;
        }

        string main = Overview?.Branch ?? string.Empty;
        Form = ElementCore.Data.Tab switch
        {
            RepositoryTab.PullRequests => new RepositoryForm(RepositoryActionKind.CreatePullRequest, $"New {Words.Request}", "Create…") { Target = main },
            RepositoryTab.Branches => new RepositoryForm(RepositoryActionKind.CreateBranch, "New branch", "Create…") { Target = IsOpenOf(RepositoryTab.Branches) ? Open!.Row.Item.Id : main },
            RepositoryTab.Releases when !HasDrafts => new RepositoryForm(RepositoryActionKind.CreateRelease, "New release", "Create…") { Target = main },
            RepositoryTab.Releases => new RepositoryForm(RepositoryActionKind.CreateDraftRelease, "New draft release", "Create draft…") { Target = main },
            RepositoryTab.Issues => new RepositoryForm(RepositoryActionKind.CreateIssue, $"New {Words.Issue}", "Create…"),
            _ => null
        };
    }

    protected override async Task SubmitFormAsync()
    {
        if (Form is not { } form || Repository is not { } repository)
        {
            return;
        }

        if (form.Kind is not { } kind)
        {
            if (Port is { } port && await CallAsync(ct => port.CompareAsync(repository, form.Target.Trim(), form.Branch.Trim(), ct)) is { Value: { } text })
            {
                Form = null;
                Reading = text;
            }

            return;
        }

        string id = kind == RepositoryActionKind.Comment ? Open?.Row.Item.Id ?? string.Empty : string.Empty;
        if (await ChangeAsync(form.ToAction(kind, id, IsOpenOf(RepositoryTab.PullRequests))) && Form == form)
        {
            Form = null;
        }
    }

    private RepositoryAction OpenAction(RepositoryActionKind kind) => new(kind) { Id = Open?.Row.Item.Id ?? string.Empty, Commit = Open?.Details.Commit ?? string.Empty };

    protected override async Task ReadAgainAsync(RepositoryAddress repository, RepositoryAction action)
    {
        if (action.Id.Length == 0)
        {
            await LoadAsync(null);
            return;
        }

        RepositoryTab tab = ElementCore.Data.Tab;
        if (Open?.Row.Item.Id != action.Id || Port is not { } port
            || await CallAsync(ct => port.GetDetailsAsync(repository, tab, action.Id, ct)) is not { Value: { } details } || Open?.Row.Item.Id != action.Id)
        {
            return;
        }

        Open = new RepositoryDetailsViewModel(details, Culture);
        for (int i = 0; i < Items.Count; i++)
        {
            if (Items[i].Item.Id == action.Id)
            {
                Items[i] = new RepositoryRowViewModel(details.Item, Culture) { IsSelected = true };
            }
        }
    }

    private async Task ReadLogAsync()
    {
        if (CanReadLog && Repository is { } repository && Port is { } port && Open is { } open
            && await CallAsync(ct => port.GetFailedLogAsync(repository, open.Row.Item.Id, ct)) is { Value: { } log } && Open == open)
        {
            Reading = log;
        }
    }

    /// <summary>The top line is extra: without it the card works as before, so a problem is not shown.</summary>
    private async Task LoadOverviewAsync(RepositoryAddress repository, IRepositoryPort port)
    {
        _overviewCall?.Cancel();
        using var call = new CancellationTokenSource();
        _overviewCall = call;
        try
        {
            RepositoryResult<RepositoryOverview> result = await Task.Run(() => port.GetOverviewAsync(repository, call.Token), call.Token);
            if (_overviewCall == call && !IsDisposed && Repository == repository && result.Value is { } overview)
            {
                Overview = overview;
            }
        }
        catch (OperationCanceledException) when (call.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            OnError(ex);
        }
        finally
        {
            if (_overviewCall == call)
            {
                _overviewCall = null;
            }
        }
    }

    /// <summary>The first folder of the pad or of a connected card whose origin is this repository.</summary>
    private async Task OpenLinkedFolderAsync()
    {
        if (Repository is not { } repository || Host?.CreateActionContext().Board is not { } board)
        {
            return;
        }

        foreach (string folder in ProjectFolderOrder.For(board, [this]))
        {
            GitResult<string> origin = await ReadOrigin(folder);
            if (IsDisposed)
            {
                return;
            }

            if (string.Equals(RepositoryAddress.Parse(origin.Value, OwnGitLab)?.WebAddress, repository.WebAddress, StringComparison.OrdinalIgnoreCase))
            {
                if (OpenFolder is { } open)
                {
                    open(folder);
                }
                else if (GetAppService<IShellLauncherPort>() is { } shell)
                {
                    await Task.Run(() => shell.OpenInDefaultAppAsync(folder));
                }

                return;
            }
        }

        Tell($"No folder of {repository.Label} is linked. Link its folder to this pad, or connect a Folder card to this card.");
    }
}
