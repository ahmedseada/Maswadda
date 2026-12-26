using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows.Input;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;
using Maswadda.Application.Workspaces;
using Maswadda.Application.Models;

namespace Maswadda.App.StagedWriting;

/// <summary>Services the staged-changes window uses (one bundle so the view model stays testable).</summary>
/// <param name="Executor">Any staged executor: agent P's code writer, agent Q's test writer.</param>
/// <param name="DraftWorkspaces">Makes the draft folder for a task without a project folder (null: the user must choose one).</param>
/// <param name="PanelFactory">Adds the executor's own section to the window (e.g. the test writer's plan editor and verdict).</param>
public sealed record StagedWriterServices(
    IStagedCodeTaskExecutor Executor,
    ICodeCheckModelPort? Model,
    ClaudeCodeReviewLauncher Launcher,
    TerminalSessionService Terminals,
    IDialogService Dialogs,
    INotificationCenter Notifications,
    IClipboardPort Clipboard,
    IShellLauncherPort Shell,
    IStagedWriterBoardBridge Board,
    IStagedExecutorPanelFactory? PanelFactory = null,
    IIsolatedWorkspaceFactory? DraftWorkspaces = null);

/// <summary>An executor's own section in the staged-changes window (its view model; the view is a DataTemplate for its type).</summary>
public interface IStagedExecutorPanel : System.ComponentModel.INotifyPropertyChanged
{
    /// <summary>One line under the window title, replacing the code writer's.</summary>
    string Intro { get; }

    /// <summary>The readiness text (model, placement); null for the window's own line.</summary>
    string? DescribeReadiness(AiModelReadiness? readiness);

    /// <summary>Called on the UI thread after every session change (and when a new session starts).</summary>
    void OnExecutionChanged(CodeTaskExecutionSession? session);

    /// <summary>Title prefix of the record card, e.g. "Tests" (null: "Staged change").</summary>
    string? RecordTitlePrefix => null;

    /// <summary>Markdown appended to the record card (e.g. the test verdict and iteration log); null for none.</summary>
    string? RecordAppendix => null;
}

/// <summary>Creates an executor's panel for a window; registered per executor id.</summary>
public interface IStagedExecutorPanelFactory
{
    string ExecutorId { get; }

    IStagedExecutorPanel Create(StagedChangesViewModel host);
}

/// <summary>One plan step as shown in the window.</summary>
public sealed record StepRow(int Number, string Title, string Kind, string Description, string Files, string State)
{
    public string Header => $"{Number}. {Title}";
}

/// <summary>
/// The staged-changes window: it drives agent J's <see cref="CodeTaskExecutionSession"/> with the
/// <see cref="StagedWriterExecutor"/> (plan → approve → one step at a time → approve / redo / skip → apply) and shows the
/// staging copy's per-file diffs, the Claude Code review step and Apply. It is also the session's
/// <see cref="ICodeTaskExecutionHost"/> (terminal tab, confirmations) and <see cref="IClaudeCodeReviewHost"/> (Claude Code
/// tab with the prompt typed in; a non-blocking "Collect changes" when the user is done). Nothing runs unless the user
/// clicks; long steps show progress and Cancel.
/// </summary>
public sealed class StagedChangesViewModel : ObservableObject, IDisposable, ICodeTaskExecutionHost, IClaudeCodeReviewHost
{
    private readonly StagedWriterServices _services;
    private readonly Action<Action> _post;
    private readonly Func<Func<Task>, Task> _runOnUi;
    private readonly List<ICommand> _commands = [];
    private readonly Dictionary<string, StagedFileViewModel> _fileIndex = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private CodeTaskPacket _packet = new();
    private CheckerResult? _findings;
    private CodeTaskExecutionSession? _execution;
    private TaskCompletionSource<bool>? _reviewWait;
    private StagingFolderWatcher? _watcher;
    private TerminalSession? _claudeSession;
    private IReadOnlyList<StagedFileDiff> _lastDiffs = [];
    private readonly Dictionary<string, string> _keptResults = new(StringComparer.OrdinalIgnoreCase);
    private SnippetDraftFolder? _draft;
    private string? _draftProblem;
    private int _draftRequest;
    private bool _isDraftTask;
    private bool _refreshQueued;
    private bool _disposed;

    private string _goal = string.Empty;
    private string _criteriaText = string.Empty;
    private string _targetFolder = string.Empty;
    private FolderChoice? _selectedFolderChoice;
    private AiModelTier _tier;
    private string _readinessText = string.Empty;
    private string _planSummary = string.Empty;
    private string _planRisks = string.Empty;
    private string _currentStepText = string.Empty;
    private string _pendingSummary = string.Empty;
    private string _testSummary = string.Empty;
    private bool _isAwaitingReview;
    private string _claudeStatus = string.Empty;
    private bool _claudeMissing;
    private string _applySummary = string.Empty;
    private bool _recordSaved;
    private string _statusMessage = "Check the task and the target folder, then propose a plan. Your folder is not changed until you apply.";
    private string _busyText = string.Empty;
    private AnswerPreview? _live;
    private AnswerPreview? _writing;
    private StagedFileViewModel? _selectedFile;
    private IReadOnlyList<DiffLineViewModel> _diffLines = [];
    private bool _changesOnly = true;
    private string _previewText = string.Empty;
    private bool _isShowingPreview;

    public StagedChangesViewModel(StagedWriterServices services, Action<Action>? post = null, Func<Func<Task>, Task>? runOnUi = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _post = post ?? (action => System.Windows.Application.Current?.Dispatcher.BeginInvoke(action));
        _runOnUi = runOnUi ?? (work => System.Windows.Application.Current is { } app
            ? app.Dispatcher.InvokeAsync(work).Task.Unwrap()
            : work());

        Panel = services.PanelFactory is { } panelFactory && string.Equals(panelFactory.ExecutorId, services.Executor.Id, StringComparison.OrdinalIgnoreCase)
            ? panelFactory.Create(this)
            : null;
        ProposePlanCommand = Track(new AsyncRelayCommand(ProposePlanAsync, () => !IsBusy && CanStartPlanning, ReportError));
        RevisePlanCommand = Track(new AsyncRelayCommand(RevisePlanAsync, () => !IsBusy && State == CodeTaskSessionState.AwaitingPlanApproval, ReportError));
        ApprovePlanCommand = Track(new RelayCommand(() => Do(s => s.ApprovePlan()), () => !IsBusy && State == CodeTaskSessionState.AwaitingPlanApproval, ReportError));
        RunStepCommand = Track(new AsyncRelayCommand(() => _execution!.RunNextStepAsync(), () => !IsBusy && State == CodeTaskSessionState.ReadyForStep, ReportError));
        ApproveStepCommand = Track(new RelayCommand(() => Do(s => s.ApproveStep()), () => !IsBusy && State == CodeTaskSessionState.AwaitingStepApproval && _execution?.PendingResult is { Succeeded: true }, ReportError));
        RedoStepCommand = Track(new AsyncRelayCommand(RedoStepAsync, () => !IsBusy && State == CodeTaskSessionState.AwaitingStepApproval, ReportError));
        SkipStepCommand = Track(new RelayCommand(() => Do(s => s.SkipStep()), () => !IsBusy && State is CodeTaskSessionState.ReadyForStep or CodeTaskSessionState.AwaitingStepApproval, ReportError));
        CollectReviewCommand = Track(new RelayCommand(() => FinishReview(true), () => IsAwaitingReview, ReportError));
        SkipReviewCommand = Track(new RelayCommand(() => FinishReview(false), () => IsAwaitingReview, ReportError));
        TypePromptAgainCommand = Track(new RelayCommand(TypePromptAgain, () => _claudeSession is not null && _services.Terminals.Sessions.Contains(_claudeSession) && ReviewPrompt is not null, ReportError));
        CopyPromptCommand = Track(new RelayCommand(CopyPrompt, () => ReviewPrompt is not null, ReportError));
        ApplyCommand = Track(new AsyncRelayCommand(ApplyAsync, () => !IsBusy && !IsDraftTask && State == CodeTaskSessionState.ReadyToApply, ReportError));
        CancelCommand = Track(new RelayCommand(CancelRunning, () => IsBusy, ReportError));
        RefreshDiffCommand = Track(new AsyncRelayCommand(RefreshDiffsAsync, () => Staging is not null && (!IsBusy || IsAwaitingReview), ReportError));
        OpenStagingFolderCommand = Track(new RelayCommand(() => _services.Shell.OpenInDefaultApp(Staging!.Workspace!.RootPath), () => Staging?.Workspace is not null, ReportError));
        OpenStagingTerminalCommand = Track(new RelayCommand(() => OpenTerminalTab(Staging!.Workspace!.RootPath, null), () => Staging?.Workspace is not null, ReportError));
        PreviewTaskCommand = Track(new RelayCommand(TogglePreview, onError: ReportError));
        SaveRecordCommand = Track(new AsyncRelayCommand(SaveRecordAsync, () => !IsBusy && Staging is not null && !RecordSaved, ReportError));
        CopyResultsCommand = Track(new RelayCommand(CopyResults, () => CanKeepResults, ReportError));
        SaveResultCardsCommand = Track(new AsyncRelayCommand(SaveResultCardsAsync, () => CanKeepResults, ReportError));
        DiscardCommand = Track(new AsyncRelayCommand(DiscardAsync, () => !IsBusy && (Staging?.Workspace is not null || _execution is not null), ReportError));

        LoadFolderChoices();
        RefreshReadiness();
    }

    // ------------------------------------------------------------------ bindable state

    /// <summary>The executor's own section (null for the code writer).</summary>
    public IStagedExecutorPanel? Panel { get; }

    /// <summary>The executor this window drives.</summary>
    public string ExecutorId => _services.Executor.Id;

    /// <summary>Window and header title, e.g. "Write code for this task" or "Write &amp; run tests for this task".</summary>
    public string WindowTitle => _services.Executor.DisplayName.TrimEnd('…', '.', ' ');

    public string WindowIntro => Panel?.Intro
        ?? "Plan → approve → one step at a time in an isolated staging copy (approve, redo or skip each) → Claude Code reviews it in a terminal tab → build and test → Apply writes only what you approved.";

    public ObservableCollection<FolderChoice> FolderChoices { get; } = [];

    public ObservableCollection<StepRow> Steps { get; } = [];

    public ObservableCollection<StagedFileViewModel> Files { get; } = [];

    public string Goal
    {
        get => _goal;
        set => SetProperty(ref _goal, value ?? string.Empty);
    }

    /// <summary>One acceptance criterion per line.</summary>
    public string CriteriaText
    {
        get => _criteriaText;
        set => SetProperty(ref _criteriaText, value ?? string.Empty);
    }

    public string TargetFolder
    {
        get => _targetFolder;
        set
        {
            if (SetProperty(ref _targetFolder, value ?? string.Empty))
            {
                if (_selectedFolderChoice is { } choice && !(ReferenceEquals(choice, FolderChoice.Draft) ? IsUsingDraft : string.Equals(choice.Path, _targetFolder, StringComparison.OrdinalIgnoreCase)))
                {
                    _selectedFolderChoice = null; // so the same entry can be chosen again
                    OnPropertyChanged(nameof(SelectedFolderChoice));
                }

                OnPropertyChanged(nameof(AvailabilityText));
                OnPropertyChanged(nameof(IsUsingDraft));
                OnPropertyChanged(nameof(TargetFolderToolTip));
                RefreshCommands();
            }
        }
    }

    /// <summary>The folder in the box is the draft folder the app made.</summary>
    public bool IsUsingDraft => _draft?.IsAt(TargetFolder) == true;

    public string TargetFolderToolTip => IsUsingDraft
        ? "A temporary folder made by Maswadda. Type or choose another folder to use that one instead."
        : "Your own folder. It is only read until you apply.";

    /// <summary>The running (or finished) task works on the draft folder, so its results are copied or saved as cards.</summary>
    public bool IsDraftTask
    {
        get => _isDraftTask;
        private set
        {
            if (SetProperty(ref _isDraftTask, value))
            {
                OnPropertyChanged(nameof(CanApplyToFolder));
                OnPropertyChanged(nameof(ResultStepTitle));
            }
        }
    }

    public bool CanApplyToFolder => !IsDraftTask;

    public string ResultStepTitle => IsDraftTask ? "4 · Keep the results" : "4 · Apply to your folder";

    public FolderChoice? SelectedFolderChoice
    {
        get => _selectedFolderChoice;
        set
        {
            if (SetProperty(ref _selectedFolderChoice, value) && value is not null && CanEditTask)
            {
                if (ReferenceEquals(value, FolderChoice.Draft))
                {
                    EnsureDraft();
                }
                else
                {
                    _draftRequest++; // a draft that is still being made is not wanted
                    TargetFolder = value.Path;
                }
            }
        }
    }

    public bool HasFolderChoices => FolderChoices.Count > 0;

    /// <summary>The packet's other contents (errors, code, files) in one line.</summary>
    public string ContextSummary =>
        $"From the task packet: {_packet.Errors.Count} error(s), {_packet.Snippets.Count} snippet(s), {_packet.Files.Count(f => f.IsResolved)} file excerpt(s), {_packet.Constraints.Count} constraint(s)."
        + (_findings is null ? string.Empty : " Checker findings are included.");

    /// <summary>Why the writer can or cannot run for the current task (the executor's availability).</summary>
    public string AvailabilityText
    {
        get
        {
            CodeTaskExecutorAvailability availability = _services.Executor.GetAvailability(BuildPacket());
            if (IsUsingDraft && availability.IsAvailable)
            {
                return $"Draft folder: Maswadda made this temporary project with only this {_draft!.LanguageName} code. It is deleted when you close this window or exit; copy the results or save them as Code cards before that."
                    + (_draft.Note is null ? string.Empty : " " + _draft.Note);
            }

            if (_draftProblem is not null && TargetFolder.Trim().Length == 0)
            {
                return _draftProblem;
            }

            return availability.IsAvailable ? availability.Reason : availability.Reason + (availability.Fix is null ? string.Empty : " " + availability.Fix);
        }
    }

    /// <summary>Which model writes the code and how Idrak would load it, or why none can.</summary>
    public string ReadinessText
    {
        get => _readinessText;
        private set => SetProperty(ref _readinessText, value);
    }

    /// <summary>The task fields lock once planning starts (a new plan starts over).</summary>
    public bool CanEditTask => _execution is null || _execution.IsFinished;

    public CodeTaskSessionState State => _execution?.State ?? CodeTaskSessionState.NotStarted;

    public string StateLabel => State switch
    {
        CodeTaskSessionState.NotStarted => "Not started",
        CodeTaskSessionState.Planning => "Planning…",
        CodeTaskSessionState.AwaitingPlanApproval => "Plan ready: approve or revise it",
        CodeTaskSessionState.ReadyForStep => "Ready for the next step",
        CodeTaskSessionState.RunningStep => IsAwaitingReview ? "Claude Code review in progress" : "Running a step…",
        CodeTaskSessionState.AwaitingStepApproval => "Step done: approve, redo or skip it",
        CodeTaskSessionState.ReadyToApply => IsDraftTask ? "All steps done: copy or save the results" : "All steps done: apply when ready",
        CodeTaskSessionState.Applying => "Applying…",
        CodeTaskSessionState.Completed => "Applied",
        CodeTaskSessionState.Cancelled => "Cancelled",
        _ => "Failed"
    };

    public bool IsBusy => _execution?.IsBusy == true;

    /// <summary>Busy and not just waiting for the user to finish the Claude Code review.</summary>
    public bool IsWorking => IsBusy && !IsAwaitingReview;

    /// <summary>What the model writes now; null when it writes nothing.</summary>
    public AnswerPreview? Live
    {
        get => _live;
        private set => SetProperty(ref _live, value);
    }

    public string BusyText
    {
        get => _busyText;
        private set => SetProperty(ref _busyText, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string PlanSummary
    {
        get => _planSummary;
        private set => SetProperty(ref _planSummary, value);
    }

    public string PlanRisks
    {
        get => _planRisks;
        private set => SetProperty(ref _planRisks, value);
    }

    public string CurrentStepText
    {
        get => _currentStepText;
        private set => SetProperty(ref _currentStepText, value);
    }

    public string PendingSummary
    {
        get => _pendingSummary;
        private set => SetProperty(ref _pendingSummary, value);
    }

    public string TestSummary
    {
        get => _testSummary;
        private set => SetProperty(ref _testSummary, value);
    }

    public bool IsAwaitingReview
    {
        get => _isAwaitingReview;
        private set
        {
            if (SetProperty(ref _isAwaitingReview, value))
            {
                OnPropertyChanged(nameof(IsWorking));
                OnPropertyChanged(nameof(StateLabel));
                RefreshCommands();
            }
        }
    }

    public string ClaudeStatus
    {
        get => _claudeStatus;
        private set => SetProperty(ref _claudeStatus, value);
    }

    public bool ClaudeMissing
    {
        get => _claudeMissing;
        private set => SetProperty(ref _claudeMissing, value);
    }

    public string ApplySummary
    {
        get => _applySummary;
        private set => SetProperty(ref _applySummary, value);
    }

    public bool RecordSaved
    {
        get => _recordSaved;
        private set => SetProperty(ref _recordSaved, value);
    }

    public string StagingSummary => Staging?.Workspace is { } ws
        ? IsDraftTask
            ? $"Staging copy: {ws.RootPath}\n(a temporary copy of the draft folder)"
            : $"Staging copy: {ws.RootPath}\n({Staging.WorkspaceDescription}; your folder {ws.SourceFolder} is untouched until you apply)"
        : "The staging copy is made when the first step runs.";

    public StagedFileViewModel? SelectedFile
    {
        get => _selectedFile;
        set
        {
            if (SetProperty(ref _selectedFile, value))
            {
                IsShowingPreview = false;
                RebuildDiffLines();
                OnPropertyChanged(nameof(SelectedFileTitle));
            }
        }
    }

    public string SelectedFileTitle => IsShowingPreview
        ? "Task packet (what the model and Claude Code are given)"
        : SelectedFile is null
            ? "Select a file to see its diff"
            : $"{SelectedFile.RelativePath}  ({SelectedFile.ActionLabel}{(string.IsNullOrEmpty(SelectedFile.Stats) ? "" : ", " + SelectedFile.Stats)})";

    public IReadOnlyList<DiffLineViewModel> DiffLines
    {
        get => _diffLines;
        private set
        {
            if (SetProperty(ref _diffLines, value))
            {
                OnPropertyChanged(nameof(HasNoDiff));
            }
        }
    }

    public bool HasNoDiff => DiffLines.Count == 0;

    public bool ChangesOnly
    {
        get => _changesOnly;
        set
        {
            if (SetProperty(ref _changesOnly, value))
            {
                RebuildDiffLines();
            }
        }
    }

    public string PreviewText
    {
        get => _previewText;
        private set => SetProperty(ref _previewText, value);
    }

    public bool IsShowingPreview
    {
        get => _isShowingPreview;
        private set
        {
            if (SetProperty(ref _isShowingPreview, value))
            {
                OnPropertyChanged(nameof(IsShowingDiff));
                OnPropertyChanged(nameof(SelectedFileTitle));
            }
        }
    }

    public bool IsShowingDiff => !IsShowingPreview;

    /// <summary>The staging session behind the current request (null before the first step).</summary>
    public StagedWritingSession? Staging => _execution is null ? null : _services.Executor.SessionFor(_execution.Request);

    public string? ReviewPrompt => _execution is null ? null : _services.Executor.ReviewPromptFor(_execution.Request);

    public CodeTaskExecutionSession? Execution => _execution;

    /// <summary>Raised when a terminal tab was opened (the host brings the main window and terminal forward).</summary>
    public event EventHandler<TerminalSession>? TerminalTabOpened;

    private bool CanStartPlanning => (_execution is null || _execution.IsFinished) && _services.Executor.GetAvailability(BuildPacket()).IsAvailable;

    // ------------------------------------------------------------------ commands

    public ICommand ProposePlanCommand { get; }
    public ICommand RevisePlanCommand { get; }
    public ICommand ApprovePlanCommand { get; }
    public ICommand RunStepCommand { get; }
    public ICommand ApproveStepCommand { get; }
    public ICommand RedoStepCommand { get; }
    public ICommand SkipStepCommand { get; }
    public ICommand CollectReviewCommand { get; }
    public ICommand SkipReviewCommand { get; }
    public ICommand TypePromptAgainCommand { get; }
    public ICommand CopyPromptCommand { get; }
    public ICommand ApplyCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand RefreshDiffCommand { get; }
    public ICommand OpenStagingFolderCommand { get; }
    public ICommand OpenStagingTerminalCommand { get; }
    public ICommand PreviewTaskCommand { get; }
    public ICommand SaveRecordCommand { get; }
    public ICommand DiscardCommand { get; }
    public ICommand CopyResultsCommand { get; }
    public ICommand SaveResultCardsCommand { get; }

    // ------------------------------------------------------------------ task

    /// <summary>Loads a task: agent J's packet (from the Checker or a card), its findings and tier.</summary>
    public void LoadRequest(StagedWriterRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _packet = request.Packet;
        _findings = request.Findings;
        Goal = request.Packet.Goal;
        CriteriaText = string.Join(Environment.NewLine, request.Packet.AcceptanceCriteria);
        _tier = request.Tier ?? AiModelTier.Tiny;
        ReleaseDraft(); // the window is reused for another task: its earlier draft has other code
        _draftProblem = null;
        LoadFolderChoices(); // the reused window may now serve another pad
        if (_services.DraftWorkspaces is not null && request.Packet.Snippets.Count > 0)
        {
            FolderChoices.Add(FolderChoice.Draft);
        }

        string? target = request.Packet.TargetRepoFolder ?? request.Packet.LinkedFolders.FirstOrDefault() ?? FolderChoices.FirstOrDefault(f => !ReferenceEquals(f, FolderChoice.Draft))?.Path;
        TargetFolder = target ?? string.Empty;
        SelectedFolderChoice = string.IsNullOrWhiteSpace(target) ? null : FolderChoices.FirstOrDefault(f => string.Equals(f.Path, target, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrWhiteSpace(target))
        {
            EnsureDraft();
        }

        OnPropertyChanged(nameof(ContextSummary));
        if (IsShowingPreview)
        {
            PreviewText = CodeTaskMarkdown.RenderPacketPreview(BuildPacket());
        }
    }

    private void LoadFolderChoices()
    {
        FolderChoices.Clear();
        foreach (FolderChoice choice in _services.Board.GetFolderShortcuts())
        {
            FolderChoices.Add(choice);
        }
    }

    /// <summary>Completes when the draft folder asked for last is made and shown, or could not be made.</summary>
    public Task DraftReady { get; private set; } = Task.CompletedTask;

    private void EnsureDraft() => DraftReady = EnsureDraftAsync();

    /// <summary>Puts the draft folder in the folder box, making it first when there is none.</summary>
    private async Task EnsureDraftAsync()
    {
        int request = ++_draftRequest;
        if (_draft is null && _services.DraftWorkspaces is { } workspaces)
        {
            bool forTests = _services.Executor.Kind == CodeTaskExecutorKind.TestWriter;
            IReadOnlyList<CodeSnippet> snippets = _packet.Snippets;
            _draftProblem = "Making a draft folder for this code…";
            TargetFolder = string.Empty;
            OnPropertyChanged(nameof(AvailabilityText));
            SnippetDraftFolder? draft = null;
            string? problem;
            try
            {
                (draft, problem) = await Task.Run(() => SnippetDraftFolder.CreateAsync(workspaces, snippets, forTests));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problem = $"The draft folder could not be made ({ex.Message}). Choose a project folder.";
            }

            if (request != _draftRequest || TargetFolder.Trim().Length > 0)
            {
                DeleteDraft(draft); // the window was closed, or serves another task, or another folder was chosen
                return;
            }

            (_draft, _draftProblem) = (draft, problem);
        }

        TargetFolder = _draft?.Path ?? string.Empty;
        _selectedFolderChoice = _draft is null ? null : FolderChoices.FirstOrDefault(f => ReferenceEquals(f, FolderChoice.Draft));
        OnPropertyChanged(nameof(SelectedFolderChoice));
        OnPropertyChanged(nameof(IsUsingDraft));
        OnPropertyChanged(nameof(AvailabilityText));
        OnPropertyChanged(nameof(TargetFolderToolTip));
        RefreshCommands();
    }

    /// <summary>Deletes the draft folder in the background. Only the app's own workspace is deleted, never the folder in the box.</summary>
    private void ReleaseDraft()
    {
        _draftRequest++;
        DeleteDraft(_draft);
        _draft = null;
    }

    private void DeleteDraft(SnippetDraftFolder? draft)
    {
        if (draft is not null)
        {
            DraftCleanup = Task.WhenAll(DraftCleanup, Task.Run(async () => await draft.DisposeAsync()));
        }
    }

    /// <summary>Completes when every released draft folder is deleted (or left for the next start's cleanup).</summary>
    public Task DraftCleanup { get; private set; } = Task.CompletedTask;

    /// <summary>The packet with the window's edits (goal, criteria, target folder) applied.</summary>
    public CodeTaskPacket BuildPacket()
    {
        CodeTaskPacket p = _packet;
        string goal = Goal.Trim();
        if (!string.Equals(goal, p.Goal, StringComparison.Ordinal))
        {
            p = p with { Goal = goal, GoalSource = goal.Length == 0 ? PacketFieldSource.Missing : PacketFieldSource.EditedByUser };
        }

        List<string> criteria = CriteriaText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.TrimStart('-', '*', '•', ' ').Replace("[ ]", string.Empty, StringComparison.Ordinal).Trim())
            .Where(line => line.Length > 0)
            .ToList();
        if (!criteria.SequenceEqual(p.AcceptanceCriteria, StringComparer.Ordinal))
        {
            p = p with { AcceptanceCriteria = criteria, CriteriaSource = criteria.Count == 0 ? PacketFieldSource.Missing : PacketFieldSource.EditedByUser };
        }

        string target = TargetFolder.Trim().Trim('"');
        if (target.Length > 0 && !string.Equals(target, p.TargetRepoFolder, StringComparison.OrdinalIgnoreCase))
        {
            p = p with
            {
                TargetRepoFolder = target,
                LinkedFolders = p.LinkedFolders.Contains(target, StringComparer.OrdinalIgnoreCase) ? p.LinkedFolders : [.. p.LinkedFolders, target]
            };
        }

        return p;
    }

    private void RefreshReadiness()
    {
        AiModelReadiness? readiness = _services.Model?.CheckReadiness(_tier, CodeModelPurpose.WriteCode);
        ReadinessText = Panel?.DescribeReadiness(readiness)
            ?? readiness?.StatusLine
            ?? "No local AI is set up: plan from the task's files and let Claude Code write the change in the review step.";
    }

    /// <summary>Runs a panel action on the session (e.g. the test writer's "Fix failing tests"), reporting errors like the window's own commands.</summary>
    public async Task RunPanelActionAsync(Func<CodeTaskExecutionSession, Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_execution is null)
        {
            return;
        }

        try
        {
            await action(_execution);
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    private void TogglePreview()
    {
        PreviewText = CodeTaskMarkdown.RenderPacketPreview(BuildPacket());
        IsShowingPreview = !IsShowingPreview;
    }

    // ------------------------------------------------------------------ plan and steps

    private async Task ProposePlanAsync()
    {
        if (_execution is not null)
        {
            await _services.Executor.DiscardAsync(_execution.Request); // a new plan starts over in a fresh staging copy
            Detach(_execution);
        }

        CodeTaskPacket packet = BuildPacket();
        IsDraftTask = IsUsingDraft;
        _lastDiffs = [];
        _keptResults.Clear();
        if (!IsDraftTask)
        {
            ReleaseDraft(); // the user chose another folder
        }

        var request = new CodeTaskExecutionRequest(packet, _findings, ClaudeCodePromptRenderer.Render(packet, _findings), _tier);
        _execution = new CodeTaskExecutionSession(_services.Executor, request, this);
        _execution.Changed += OnExecutionChanged;
        _execution.ProgressReported += OnExecutionProgress;
        RecordSaved = false;
        ApplySummary = string.Empty;
        OnExecutionChanged(_execution);
        Panel?.OnExecutionChanged(_execution);
        await _execution.PlanAsync();
    }

    private async Task RevisePlanAsync()
    {
        string? feedback = await _services.Dialogs.PromptAsync(
            "Revise the plan",
            "What should change? One edit per line works without a model: \"add path\", \"edit path\", \"delete path\", \"drop path\" (append \": reason\" if you like). Anything else is passed to the model.",
            placeholder: "add src/Feature.cs: new service",
            confirmLabel: "Revise");
        if (!string.IsNullOrWhiteSpace(feedback))
        {
            await _execution!.PlanAsync(feedback);
        }
    }

    private async Task RedoStepAsync()
    {
        string? feedback = await _services.Dialogs.PromptAsync(
            "Redo this step",
            "What should be different this time? (For the Claude Code review this is added to its prompt.)",
            confirmLabel: "Redo");
        if (feedback is not null)
        {
            await _execution!.RedoStepAsync(feedback);
        }
    }

    private void Do(Action<CodeTaskExecutionSession> action)
    {
        if (_execution is not null)
        {
            action(_execution);
        }
    }

    private async Task ApplyAsync()
    {
        CodeTaskExecutionSession execution = _execution!;
        List<string> files = execution.ApprovedResults.SelectMany(r => r.Changes).Select(c => c.RelativePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string folder = execution.Request.TargetRepoFolder ?? string.Empty;
        bool confirmed = await _services.Dialogs.ConfirmAsync(
            "Apply the approved changes",
            files.Count == 0
                ? "No approved step changed a file. Finish anyway?"
                : $"Write {files.Count} approved file(s) to {folder}?\n\n" + string.Join("\n", files.Select(f => "• " + f))
                  + "\n\nFiles you changed since staging are merged; clashes and files that look like credentials are asked about first.",
            confirmLabel: "Apply",
            cancelLabel: "Not yet",
            tone: DialogTone.Warning);
        if (!confirmed)
        {
            return;
        }

        await execution.ApplyAsync();
        IReadOnlyList<ApplyOutcome> outcomes = _services.Executor.OutcomesFor(execution.Request);
        ApplySummary = (execution.ApplyResult?.Summary ?? execution.LastError ?? string.Empty)
            + (outcomes.Count == 0 ? string.Empty : Environment.NewLine + string.Join(Environment.NewLine, outcomes.Select(o => $"{(o.Applied ? "✓" : "–")} {o.RelativePath}: {o.Message}")));
        if (execution.State == CodeTaskSessionState.Completed)
        {
            _services.Notifications.Publish("Staged changes applied", execution.ApplyResult!.Summary, ToastSeverity.Success);
            StatusMessage = "Applied. Save a record card, then clean up the staging copy.";
        }
    }

    private void CancelRunning()
    {
        _reviewWait?.TrySetCanceled();
        _execution?.Cancel();
        StatusMessage = "Cancelled. The staging copy is kept until you discard it or propose a new plan.";
    }

    // Called by the executor on any thread, one report after another.
    private void OnExecutionProgress(CodeTaskProgress progress)
    {
        if (progress.Text is null && progress.Reasoning is null)
        {
            _writing = null;
            _post(() =>
            {
                BusyText = progress.Message;
                Live = null;
            });
            return;
        }

        if (_writing is not { } writing)
        {
            _writing = writing = new AnswerPreview(progress.Message, Shown, _ => { });
            _post(() => Live = writing);
        }

        if (progress.Reasoning is { } reasoning)
        {
            writing.ReportReasoning(reasoning);
        }

        if (progress.Text is { } text)
        {
            writing.Report(text);
        }

        Task Shown(Action show) => _runOnUi(() =>
        {
            show();
            return Task.CompletedTask;
        });
    }

    private void OnExecutionChanged(CodeTaskExecutionSession session) =>
        _post(() =>
        {
            if (!ReferenceEquals(session, _execution))
            {
                return;
            }

            SyncFromExecution();
            if (!session.IsBusy)
            {
                _ = RefreshDiffsAsync();
            }
        });

    private void SyncFromExecution()
    {
        CodeTaskExecutionSession? s = _execution;
        Steps.Clear();
        if (s?.Plan is { } plan)
        {
            for (int i = 0; i < plan.Steps.Count; i++)
            {
                CodeTaskPlanStep step = plan.Steps[i];
                string state = s.ApprovedResults.Any(r => r.StepId == step.Id) ? "approved"
                    : s.SkippedStepIds.Contains(step.Id) ? "skipped"
                    : i == s.StepIndex && s.State == CodeTaskSessionState.RunningStep ? "running"
                    : i == s.StepIndex && s.State == CodeTaskSessionState.AwaitingStepApproval ? "waiting for you"
                    : i == s.StepIndex && s.State == CodeTaskSessionState.ReadyForStep ? "next"
                    : "pending";
                Steps.Add(new StepRow(i + 1, step.Title, step.Kind.ToString(), step.Description, string.Join(", ", step.TargetFiles), state));
            }

            PlanSummary = plan.Summary;
            PlanRisks = string.Join(Environment.NewLine, plan.Risks.Select(r => "• " + r));
        }
        else
        {
            PlanSummary = string.Empty;
            PlanRisks = string.Empty;
        }

        CurrentStepText = s?.CurrentStep is { } current ? $"Step {s.StepIndex + 1} of {s.Plan!.Steps.Count}: {current.Title}" : string.Empty;
        CodeTaskStepResult? pending = s?.PendingResult;
        PendingSummary = pending is null
            ? string.Empty
            : (pending.Succeeded ? "✔ " : "✖ ") + pending.Summary + (string.IsNullOrWhiteSpace(pending.Log) ? string.Empty : Environment.NewLine + pending.Log);
        CodeTaskStepResult? lastValidation = pending?.Validation is not null ? pending : s?.ApprovedResults.LastOrDefault(r => r.Validation is not null);
        TestSummary = lastValidation?.Summary ?? string.Empty;

        if (s is not null)
        {
            StatusMessage = s.State switch
            {
                CodeTaskSessionState.AwaitingPlanApproval => "Check the plan. Approve it, or revise it (add/drop files, or tell the model what to change).",
                CodeTaskSessionState.ReadyForStep => $"Next: {s.CurrentStep?.Title}. Run it, or skip it.",
                CodeTaskSessionState.AwaitingStepApproval => "Check the result and the diffs. Approve it, redo it with an instruction, or skip it (its changes are rolled back).",
                CodeTaskSessionState.ReadyToApply when IsDraftTask => "All steps are done. Copy the results or save them as Code cards; the draft folder is deleted when you close this window.",
                CodeTaskSessionState.ReadyToApply => "All steps are done. Apply writes only the approved changes to your folder.",
                CodeTaskSessionState.Failed => "Failed: " + s.LastError,
                _ => StatusMessage
            };
        }

        if (s?.IsBusy != true)
        {
            BusyText = string.Empty;
            Live = null;
        }

        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(StateLabel));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsWorking));
        OnPropertyChanged(nameof(CanEditTask));
        OnPropertyChanged(nameof(StagingSummary));
        RefreshCommands();
        Panel?.OnExecutionChanged(s);
    }

    private void Detach(CodeTaskExecutionSession session)
    {
        session.Changed -= OnExecutionChanged;
        session.ProgressReported -= OnExecutionProgress;
    }

    // ------------------------------------------------------------------ ICodeTaskExecutionHost / IClaudeCodeReviewHost (called by the executor on any thread)

    public Task OpenTerminalAsync(string workingDirectory, string? commandLine, CancellationToken ct = default) =>
        _runOnUi(() =>
        {
            OpenTerminalTab(workingDirectory, commandLine);
            return Task.CompletedTask;
        });

    public async Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default)
    {
        bool answer = false;
        await _runOnUi(async () => answer = await _services.Dialogs.ConfirmAsync(title, message, "Yes", "No", DialogTone.Warning));
        return answer;
    }

    public async Task<string> StartClaudeReviewAsync(string workingDirectory, string prompt, CancellationToken ct = default)
    {
        string status = string.Empty;
        await _runOnUi(async () =>
        {
            SetWatching(true);
            ClaudeMissing = false;
            var progress = new Progress<string>(text => ClaudeStatus = text);
            Task<ClaudeLaunchResult> launch = _services.Launcher.LaunchAsync(workingDirectory, prompt, progress, ct);
            if (_services.Terminals.ActiveSession is { } opened && _services.Terminals.Sessions.Contains(opened))
            {
                TerminalTabOpened?.Invoke(this, opened);
            }

            ClaudeLaunchResult result = await launch;
            _claudeSession = result.Session ?? _claudeSession;
            ClaudeMissing = result.Outcome == ClaudeLaunchOutcome.NotInstalled;
            ClaudeStatus = result.Outcome == ClaudeLaunchOutcome.NotInstalled
                ? result.Message + " You can still run it yourself in the staging copy, then collect the changes here."
                : result.Message;
            if (_claudeSession is not null)
            {
                TerminalTabOpened?.Invoke(this, _claudeSession);
            }

            status = ClaudeStatus;
            RefreshCommands();
        });
        return status;
    }

    public async Task<bool> WaitForReviewFinishedAsync(CancellationToken ct = default)
    {
        var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _runOnUi(() =>
        {
            _reviewWait = wait;
            IsAwaitingReview = true;
            StatusMessage = "Claude Code works in the terminal tab (press Enter there to send the prompt). The diffs refresh as it edits (CC marks). Click \"Collect Claude Code's changes\" when it has finished.";
            _ = RefreshDiffsAsync();
            return Task.CompletedTask;
        });
        using CancellationTokenRegistration registration = ct.Register(() => wait.TrySetCanceled(ct));
        try
        {
            return await wait.Task.ConfigureAwait(false);
        }
        finally
        {
            await _runOnUi(() =>
            {
                IsAwaitingReview = false;
                _reviewWait = null;
                return Task.CompletedTask;
            });
        }
    }

    private void FinishReview(bool collect)
    {
        SetWatching(false);
        _reviewWait?.TrySetResult(collect);
    }

    private void OpenTerminalTab(string workingDirectory, string? commandLine)
    {
        TerminalSession? session = _services.Terminals.CreateSession(_services.Launcher.PickProfile(), workingDirectory);
        if (session is null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(commandLine))
        {
            _ = TypeWhenReadyAsync(session, ClaudeReviewPrompt.ToSingleLine(commandLine));
        }

        TerminalTabOpened?.Invoke(this, session);
    }

    /// <summary>Types a command line for the user to run (never Enter) once the shell has drawn its prompt.</summary>
    private static async Task TypeWhenReadyAsync(TerminalSession session, string line)
    {
        for (int i = 0; i < 40 && string.IsNullOrWhiteSpace(session.Buffer.GetScreenText()); i++)
        {
            await Task.Delay(150);
        }

        await Task.Delay(400);
        session.Write(line);
    }

    private void TypePromptAgain()
    {
        if (_claudeSession is not null && ReviewPrompt is { } prompt && _services.Terminals.Sessions.Contains(_claudeSession))
        {
            ClaudeCodeReviewLauncher.TypePrompt(_claudeSession, prompt);
            ClaudeStatus = "Prompt typed into the Claude Code tab (not sent). Press Enter there to start.";
            TerminalTabOpened?.Invoke(this, _claudeSession);
        }
    }

    private void CopyPrompt()
    {
        if (ReviewPrompt is not { } prompt)
        {
            return;
        }

        _services.Clipboard.SetText(prompt);
        ClaudeStatus = $"Prompt copied. Open a terminal in {Staging?.Workspace?.RootPath}, run claude there and paste it (it reads {ReviewBundleBuilder.BundleRelativePath}).";
    }

    // ------------------------------------------------------------------ diffs and watching

    public async Task RefreshDiffsAsync()
    {
        StagedWritingSession? staging = Staging;
        if (staging?.Workspace is null || (IsBusy && !IsAwaitingReview))
        {
            return;
        }

        if (!await _refreshGate.WaitAsync(0))
        {
            // The refresh that runs starts over; who asked for this one waits until the list is up to date.
            _refreshQueued = true;
            await _refreshGate.WaitAsync();
            if (!_refreshQueued)
            {
                _refreshGate.Release();
                return;
            }
        }

        try
        {
            do
            {
                _refreshQueued = false;
                IReadOnlyList<StagedFileDiff> diffs = await staging.ComputeDiffsAsync();
                ApplyDiffs(staging, diffs);
            }
            while (_refreshQueued);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private void ApplyDiffs(StagedWritingSession staging, IReadOnlyList<StagedFileDiff> diffs)
    {
        _lastDiffs = diffs;
        HashSet<string> pending = _execution?.PendingResult?.Changes.Select(c => c.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        var byPath = diffs.ToDictionary(d => d.RelativePath, StringComparer.OrdinalIgnoreCase);
        foreach (StagedFileViewModel stale in Files.Where(f => !byPath.ContainsKey(f.RelativePath)).ToList())
        {
            Files.Remove(stale);
            _fileIndex.Remove(stale.RelativePath);
        }

        foreach (StagedFileDiff diff in diffs)
        {
            if (!_fileIndex.TryGetValue(diff.RelativePath, out StagedFileViewModel? vm))
            {
                vm = new StagedFileViewModel(diff.RelativePath);
                _fileIndex[diff.RelativePath] = vm;
                Files.Add(vm);
            }

            StagedFileEntry? entry = staging.Files.FirstOrDefault(f => f.RelativePath.Equals(diff.RelativePath, StringComparison.OrdinalIgnoreCase));
            vm.Update(entry, diff, pending.Contains(diff.RelativePath));
        }

        SelectedFile ??= Files.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedFileTitle));
        RebuildDiffLines();
        RefreshCommands();
    }

    private void RebuildDiffLines() =>
        DiffLines = DiffLineBuilder.Build(SelectedFile?.Diff, ChangesOnly);

    public void SetWatching(bool watch)
    {
        if (watch && _watcher is null && Staging?.Workspace is { } ws)
        {
            _watcher = new StagingFolderWatcher(ws.RootPath);
            _watcher.Changed += OnStagingChanged;
            _watcher.Start();
        }
        else if (!watch && _watcher is not null)
        {
            _watcher.Changed -= OnStagingChanged;
            _watcher.Dispose();
            _watcher = null;
        }
    }

    private void OnStagingChanged(object? sender, IReadOnlyCollection<string> paths) =>
        _post(() => _ = RefreshDiffsAsync());

    // ------------------------------------------------------------------ record, discard, close

    /// <summary>The written text files, without the generated test project file.</summary>
    private IReadOnlyList<(string Path, string Text)> Results =>
        _lastDiffs.Where(d => d is { IsBinary: false, StagedText: not null, Kind: not StagedChangeKind.Deleted } && !d.RelativePath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Select(d => (d.RelativePath, d.StagedText!))
            .ToList();

    private IReadOnlyList<string> UnsavedResults =>
        Results.Where(r => !_keptResults.TryGetValue(r.Path, out string? kept) || !string.Equals(kept, r.Text, StringComparison.Ordinal)).Select(r => r.Path).ToList();

    private bool CanKeepResults => IsDraftTask && !IsWorking && Results.Count > 0;

    private void CopyResults()
    {
        IReadOnlyList<(string Path, string Text)> results = Results;
        _services.Clipboard.SetText(results.Count == 1
            ? results[0].Text
            : string.Join("\n\n", results.Select(r => $"{r.Path}\n\n{CodeTaskMarkdown.Fence(r.Text, CodeLanguageDetector.FromExtension(r.Path))}")));
        MarkKept(results);
        StatusMessage = $"Copied {string.Join(", ", results.Select(r => r.Path))}. The draft folder is kept until you close this window.";
    }

    private async Task SaveResultCardsAsync()
    {
        string label = _services.Executor.Kind == CodeTaskExecutorKind.TestWriter ? "Tests" : "Code";
        var saved = new List<(string Path, string Text)>();
        bool linked = true;
        foreach ((string path, string text) in Results)
        {
            ResultCardOutcome outcome = await _services.Board.AddCodeCardAsync(_draft?.SourceCardId, Path.GetFileName(path), text, CodeLanguageDetector.FromExtension(path), label, saved.Count);
            if (outcome == ResultCardOutcome.NotAdded)
            {
                break;
            }

            linked &= outcome == ResultCardOutcome.AddedAndLinked;
            saved.Add((path, text));
        }

        MarkKept(saved);
        StatusMessage = saved.Count == 0
            ? "Open a pad to save the results as Code cards."
            : $"Added {saved.Count} Code card(s) to the pad{(linked ? ", linked to the original card" : "; the original card is not on this pad, so they are not linked")}.";
    }

    private void MarkKept(IEnumerable<(string Path, string Text)> results)
    {
        foreach ((string path, string text) in results)
        {
            _keptResults[path] = text;
        }
    }

    private async Task SaveRecordAsync()
    {
        StagedWritingSession staging = Staging!;
        IReadOnlyList<ApplyOutcome> outcomes = _services.Executor.OutcomesFor(_execution!.Request);
        string summary = State == CodeTaskSessionState.Completed
            ? $"Applied {outcomes.Count(o => o.Applied)} file(s)"
            : $"Not applied ({StateLabel})";
        string markdown = staging.BuildRecordMarkdown(_lastDiffs, outcomes, summary);
        if (Panel?.RecordAppendix is { Length: > 0 } appendix)
        {
            markdown = markdown.TrimEnd() + "\n\n" + appendix.Replace("\r\n", "\n", StringComparison.Ordinal).Trim() + "\n";
        }

        string title = (Panel?.RecordTitlePrefix ?? "Staged change") + ": " + (string.IsNullOrWhiteSpace(Goal) ? "code task" : Goal.Trim().Split('\n')[0]);
        RecordSaved = await _services.Board.AddRecordCardAsync(title, markdown);
        StatusMessage = RecordSaved ? "Record card added to the pad." : "Open a pad to save the record card.";
        RefreshCommands();
    }

    private async Task DiscardAsync()
    {
        bool applied = State == CodeTaskSessionState.Completed;
        bool confirmed = await _services.Dialogs.ConfirmAsync(
            applied ? "Clean up the staging copy" : "Discard the staged work",
            applied
                ? "Remove the staging copy (and its temporary branch)? The changes you applied stay in your folder."
                : "Stop this task and remove the staging copy with every unapplied change (and its temporary branch)? Your folder is not changed.",
            confirmLabel: applied ? "Clean up" : "Discard",
            cancelLabel: "Keep",
            tone: applied ? DialogTone.Warning : DialogTone.Danger);
        if (confirmed)
        {
            await RemoveStagingAsync();
        }
    }

    private async Task<bool> RemoveStagingAsync()
    {
        CodeTaskExecutionSession? execution = _execution;
        if (execution is null)
        {
            return true;
        }

        if (Staging?.Workspace is { } ws && !await CloseStagingTabsAsync(ws))
        {
            return false;
        }

        SetWatching(false);
        _reviewWait?.TrySetCanceled();
        execution.Cancel();
        try
        {
            await _services.Executor.DiscardAsync(execution.Request);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _services.Notifications.Publish("Staged writer", ex.Message, ToastSeverity.Warning);
        }

        Detach(execution);
        _execution = null;
        IsDraftTask = false;
        _lastDiffs = [];
        _keptResults.Clear();
        Files.Clear();
        _fileIndex.Clear();
        SelectedFile = null;
        _claudeSession = null;
        StatusMessage = execution.State == CodeTaskSessionState.Completed ? "Done. The staging copy is removed." : "Discarded. Your folder was not changed.";
        SyncFromExecution();
        return true;
    }

    /// <summary>Terminal tabs inside the staging copy must close before it can be removed (their shells hold it open).</summary>
    private async Task<bool> CloseStagingTabsAsync(IIsolatedWorkspace workspace)
    {
        string root = (Path.GetDirectoryName(workspace.TempDirectory.TrimEnd('\\', '/')) ?? workspace.RootPath).TrimEnd('\\') + "\\";
        List<TerminalSession> tabs = _services.Terminals.Sessions
            .Where(s => (s.WorkingDirectory + "\\").StartsWith(root, StringComparison.OrdinalIgnoreCase)
                || (s.StartDirectory + "\\").StartsWith(root, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (tabs.Count == 0)
        {
            return true;
        }

        bool close = await _services.Dialogs.ConfirmAsync(
            "Close terminal tabs",
            $"{tabs.Count} terminal tab(s) (such as the Claude Code session) are open in the staging copy. Close them so it can be removed?",
            confirmLabel: "Close tabs",
            cancelLabel: "Cancel");
        if (!close)
        {
            return false;
        }

        foreach (TerminalSession tab in tabs)
        {
            _services.Terminals.Close(tab);
        }

        await Task.Delay(300); // let the shells exit and release the folder
        return true;
    }

    /// <summary>Asked when the window closes: closing removes the staging copy (unapplied work is lost).</summary>
    public async Task<bool> ConfirmCloseAsync()
    {
        if (_execution is null || (Staging?.Workspace is null && !IsBusy))
        {
            return true;
        }

        if (IsDraftTask)
        {
            return await ConfirmCloseDraftAsync();
        }

        bool applied = State == CodeTaskSessionState.Completed;
        bool remove = await _services.Dialogs.ConfirmAsync(
            "Close the staged writer",
            applied
                ? "Closing removes the staging copy (and its temporary branch). The changes you applied stay in your folder."
                : "Closing stops this task and removes the staging copy with its UNAPPLIED changes (and its temporary branch). Your folder is not changed.",
            confirmLabel: "Remove and close",
            cancelLabel: "Stay",
            tone: applied ? DialogTone.Warning : DialogTone.Danger);
        return remove && await RemoveStagingAsync();
    }

    /// <summary>Closing deletes the draft: asks when a step is running or a result was not copied or saved, else just closes.</summary>
    private async Task<bool> ConfirmCloseDraftAsync()
    {
        await RefreshDiffsAsync();
        IReadOnlyList<string> unsaved = UnsavedResults;
        if (IsBusy || unsaved.Count > 0)
        {
            string message = "Closing deletes the draft folder and everything written in it."
                + (IsBusy ? " It also stops the running step." : string.Empty)
                + (unsaved.Count == 0 ? string.Empty : $"\n\nNOT copied or saved as a card yet:\n" + string.Join("\n", unsaved.Select(p => "• " + p)));
            bool remove = await _services.Dialogs.ConfirmAsync("Close the staged writer", message, confirmLabel: "Delete and close", cancelLabel: "Stay", tone: DialogTone.Danger);
            if (!remove)
            {
                return false;
            }
        }

        return await RemoveStagingAsync();
    }

    // ------------------------------------------------------------------ plumbing

    private T Track<T>(T command) where T : ICommand
    {
        _commands.Add(command);
        return command;
    }

    private void RefreshCommands()
    {
        OnPropertyChanged(nameof(HasFolderChoices));
        NotifyCommands([.. _commands]);
    }

    private void ReportError(Exception ex)
    {
        StatusMessage = ex.Message;
        if (ex is not InvalidOperationException)
        {
            _services.Notifications.ReportCrash("Staged writer", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _reviewWait?.TrySetCanceled();
        _execution?.Cancel();
        SetWatching(false);
        ReleaseDraft();
        _refreshGate.Dispose();
    }
}
