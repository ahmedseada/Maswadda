using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows.Input;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;

namespace Maswadda.App.StagedWriting;

/// <summary>Services the staged-changes window uses (one bundle so the view model stays testable).</summary>
public sealed record StagedWriterServices(
    IIsolatedWorkspace Workspaces,
    IStagedCodeModel Model,
    ClaudeCodeReviewLauncher Launcher,
    TerminalSessionService Terminals,
    IDialogService Dialogs,
    INotificationCenter Notifications,
    IClipboardPort Clipboard,
    IShellLauncherPort Shell,
    IStagedWriterBoardBridge Board);

/// <summary>
/// The staged writer, step by step, every step started by the user: 1 task and target → staging copy; 2 plan (model
/// proposal, edit, approve); 3 write file by file with live diffs (approve / edit / regenerate / reject); 4 Claude Code
/// review in a terminal tab (prompt typed, not sent) while the staging copy is watched and re-diffed; 5 check against the
/// real folder and apply (with merge and conflict handling) or discard, then clean up and keep a record card.
/// </summary>
public sealed class StagedChangesViewModel : ObservableObject, IDisposable
{
    private readonly StagedWriterServices _services;
    private readonly StagedWritingSession _session;
    private readonly Action<Action> _post;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly List<ICommand> _commands = [];
    private readonly Dictionary<string, StagedFileViewModel> _fileIndex = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<StagedFileDiff> _lastDiffs = [];
    private IReadOnlyList<ApplyOutcome> _lastOutcomes = [];
    private CancellationTokenSource? _operationCts;
    private StagingFolderWatcher? _watcher;
    private TerminalSession? _claudeSession;
    private ReviewBundleResult? _bundle;
    private bool _refreshQueued;
    private string? _diffSignature;
    private bool _disposed;

    private string _targetFolder = string.Empty;
    private FolderChoice? _selectedFolderChoice;
    private string _taskTitle = string.Empty;
    private string _taskPrompt = string.Empty;
    private string _acceptanceCriteriaText = string.Empty;
    private IReadOnlyList<CodeTaskContextItem> _context = [];
    private Guid? _boardId;
    private Guid? _sourceItemId;
    private string _stagingSummary = "No staging copy yet.";
    private bool _isStaged;
    private string? _modelUnavailableReason;
    private CoderModelOption? _selectedModel;
    private bool _isPlanApproved;
    private string _planProblems = string.Empty;
    private StagedFileViewModel? _selectedFile;
    private IReadOnlyList<DiffLineViewModel> _diffLines = [];
    private bool _changesOnly = true;
    private bool _isEditing;
    private string _editText = string.Empty;
    private string _liveOutput = string.Empty;
    private bool _isShowingLiveOutput;
    private bool _isBusy;
    private string _busyText = string.Empty;
    private double _progressValue;
    private bool _isProgressIndeterminate = true;
    private string _statusMessage = "Pick a folder, describe the task, then create the staging copy. Your folder is not changed until you apply.";
    private string _bundleSummary = string.Empty;
    private string _bundleWarnings = string.Empty;
    private string _claudeStatus = string.Empty;
    private bool _claudeMissing;
    private bool _isWatching;
    private string _applySummary = string.Empty;
    private bool _hasApplyChecks;
    private bool _hasApplied;
    private bool _recordSaved;
    private int _leftoverCount;

    public StagedChangesViewModel(StagedWriterServices services, Action<Action>? post = null, Func<DateTimeOffset>? clock = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _session = new StagedWritingSession(services.Workspaces, services.Model, clock);
        _post = post ?? (action => System.Windows.Application.Current?.Dispatcher.BeginInvoke(action));

        CreateStagingCommand = Track(new AsyncRelayCommand(CreateStagingAsync, () => !IsBusy && !IsStaged && !string.IsNullOrWhiteSpace(TargetFolder), ReportError));
        OpenStagingFolderCommand = Track(new RelayCommand(() => _services.Shell.OpenInDefaultApp(_session.Workspace!.WorkFolder), () => IsStaged, ReportError));
        OpenStagingTerminalCommand = Track(new RelayCommand(OpenStagingTerminal, () => IsStaged, ReportError));
        RefreshModelsCommand = Track(new AsyncRelayCommand(RefreshModelsAsync, () => !IsBusy, ReportError));
        ProposePlanCommand = Track(new AsyncRelayCommand(ProposePlanAsync, () => !IsBusy && IsStaged && !IsPlanApproved && SelectedModel is { CanRun: true }, ReportError));
        AddPlanRowCommand = Track(new RelayCommand(AddPlanRow, () => IsStaged && !IsPlanApproved, ReportError));
        RemovePlanRowCommand = Track(new RelayCommand<PlanRowViewModel>(row => { if (row is not null) { PlanRows.Remove(row); RefreshCommands(); } }, _ => !IsPlanApproved, ReportError));
        ApprovePlanCommand = Track(new AsyncRelayCommand(ApprovePlanAsync, () => !IsBusy && IsStaged && !IsPlanApproved && PlanRows.Count > 0, ReportError));
        EditPlanCommand = Track(new RelayCommand(() => { IsPlanApproved = false; RefreshCommands(); }, () => !IsBusy && IsPlanApproved && !HasApplied, ReportError));
        WriteAllCommand = Track(new AsyncRelayCommand(WriteAllAsync, () => !IsBusy && IsPlanApproved && Files.Any(f => f.Status == StagedFileStatus.Planned), ReportError));
        WriteSelectedCommand = Track(new AsyncRelayCommand(() => WriteOneAsync(SelectedFile, null), () => !IsBusy && IsPlanApproved && SelectedFile is { Status: StagedFileStatus.Planned or StagedFileStatus.Failed }, ReportError));
        RegenerateCommand = Track(new AsyncRelayCommand(RegenerateAsync, () => !IsBusy && IsPlanApproved && SelectedFile is not null && IsInPlan(SelectedFile) && SelectedFile.Status is not StagedFileStatus.Planned, ReportError));
        ApproveFileCommand = Track(new AsyncRelayCommand(ApproveSelectedAsync, () => !IsBusy && SelectedFile is { HasChanges: true } && SelectedFile.Status != StagedFileStatus.Approved, ReportError));
        RejectFileCommand = Track(new AsyncRelayCommand(RejectSelectedAsync, () => !IsBusy && SelectedFile is { HasChanges: true }, ReportError));
        StartEditCommand = Track(new AsyncRelayCommand(StartEditAsync, () => !IsBusy && IsStaged && SelectedFile is not null && !IsEditing && SelectedFile.Diff?.IsBinary != true, ReportError));
        SaveEditCommand = Track(new AsyncRelayCommand(SaveEditAsync, () => !IsBusy && IsEditing, ReportError));
        CancelEditCommand = Track(new RelayCommand(() => { IsEditing = false; RefreshCommands(); }, () => IsEditing, ReportError));
        CancelCommand = Track(new RelayCommand(() => _operationCts?.Cancel(), () => IsBusy && _operationCts is not null, ReportError));
        RefreshDiffCommand = Track(new AsyncRelayCommand(() => RefreshDiffsAsync(CancellationToken.None), () => IsStaged && !IsBusy, ReportError));
        BuildBundleCommand = Track(new AsyncRelayCommand(BuildBundleAsync, () => !IsBusy && IsStaged, ReportError));
        SendToClaudeCommand = Track(new AsyncRelayCommand(SendToClaudeAsync, () => !IsBusy && IsStaged, ReportError));
        CopyPromptCommand = Track(new AsyncRelayCommand(CopyPromptAsync, () => !IsBusy && IsStaged, ReportError));
        TypePromptAgainCommand = Track(new RelayCommand(TypePromptAgain, () => _claudeSession is not null && _services.Terminals.Sessions.Contains(_claudeSession), ReportError));
        ToggleWatchCommand = Track(new RelayCommand(() => SetWatching(!IsWatching), () => IsStaged, ReportError));
        CheckApplyCommand = Track(new AsyncRelayCommand(CheckApplyAsync, () => !IsBusy && IsStaged && Files.Any(f => f.IsApplySelected && f.HasChanges), ReportError));
        ApplyCommand = Track(new AsyncRelayCommand(ApplyAsync, () => !IsBusy && IsStaged && HasApplyChecks, ReportError));
        DiscardCommand = Track(new AsyncRelayCommand(DiscardAsync, () => !IsBusy && IsStaged, ReportError));
        SaveRecordCommand = Track(new AsyncRelayCommand(SaveRecordAsync, () => !IsBusy && (HasApplied || _lastDiffs.Count > 0) && !RecordSaved, ReportError));
        CleanUpLeftoversCommand = Track(new AsyncRelayCommand(CleanUpLeftoversAsync, () => !IsBusy && LeftoverCount > 0, ReportError));

        foreach (FolderChoice choice in services.Board.GetFolderShortcuts())
        {
            FolderChoices.Add(choice);
        }

        UpdateLeftoverCount();
    }

    // ------------------------------------------------------------------ state

    public ObservableCollection<FolderChoice> FolderChoices { get; } = [];

    public ObservableCollection<CoderModelOption> Models { get; } = [];

    public ObservableCollection<PlanRowViewModel> PlanRows { get; } = [];

    public ObservableCollection<StagedFileViewModel> Files { get; } = [];

    public string TargetFolder
    {
        get => _targetFolder;
        set
        {
            if (SetProperty(ref _targetFolder, value ?? string.Empty))
            {
                RefreshCommands();
            }
        }
    }

    public FolderChoice? SelectedFolderChoice
    {
        get => _selectedFolderChoice;
        set
        {
            if (SetProperty(ref _selectedFolderChoice, value) && value is not null && !IsStaged)
            {
                TargetFolder = value.Path;
            }
        }
    }

    public bool HasFolderChoices => FolderChoices.Count > 0;

    public string TaskTitle
    {
        get => _taskTitle;
        set => SetProperty(ref _taskTitle, value ?? string.Empty);
    }

    public string TaskPrompt
    {
        get => _taskPrompt;
        set => SetProperty(ref _taskPrompt, value ?? string.Empty);
    }

    /// <summary>One acceptance criterion per line.</summary>
    public string AcceptanceCriteriaText
    {
        get => _acceptanceCriteriaText;
        set => SetProperty(ref _acceptanceCriteriaText, value ?? string.Empty);
    }

    /// <summary>"2 context cards (1 Secret card left out)".</summary>
    public string ContextSummary
    {
        get
        {
            int secrets = _context.Count(c => c.IsSecret);
            int shared = _context.Count - secrets;
            if (_context.Count == 0)
            {
                return string.Empty;
            }

            string text = $"{shared} context card{(shared == 1 ? "" : "s")} included";
            return secrets > 0 ? text + $" ({secrets} Secret card{(secrets == 1 ? "" : "s")} left out)" : text;
        }
    }

    public string StagingSummary
    {
        get => _stagingSummary;
        private set => SetProperty(ref _stagingSummary, value);
    }

    public bool IsStaged
    {
        get => _isStaged;
        private set
        {
            if (SetProperty(ref _isStaged, value))
            {
                OnPropertyChanged(nameof(CanEditTarget));
            }
        }
    }

    public bool CanEditTarget => !IsStaged;

    public string? ModelUnavailableReason
    {
        get => _modelUnavailableReason;
        private set
        {
            if (SetProperty(ref _modelUnavailableReason, value))
            {
                OnPropertyChanged(nameof(HasModelUnavailableReason));
            }
        }
    }

    public bool HasModelUnavailableReason => !string.IsNullOrWhiteSpace(ModelUnavailableReason);

    public CoderModelOption? SelectedModel
    {
        get => _selectedModel;
        set
        {
            if (SetProperty(ref _selectedModel, value))
            {
                OnPropertyChanged(nameof(ModelNote));
                RefreshCommands();
            }
        }
    }

    /// <summary>Fit and quality note for the selected model (shown under the picker).</summary>
    public string ModelNote => SelectedModel is null
        ? (Models.Count > 0 ? "Pick a model. Larger tiers are opt-in and need more memory." : string.Empty)
        : SelectedModel.FitNote + Environment.NewLine + SelectedModel.QualityNote;

    public bool IsPlanApproved
    {
        get => _isPlanApproved;
        private set
        {
            if (SetProperty(ref _isPlanApproved, value))
            {
                OnPropertyChanged(nameof(IsPlanEditable));
            }
        }
    }

    public bool IsPlanEditable => IsStaged && !IsPlanApproved;

    public string PlanProblems
    {
        get => _planProblems;
        private set => SetProperty(ref _planProblems, value);
    }

    public StagedFileViewModel? SelectedFile
    {
        get => _selectedFile;
        set
        {
            if (SetProperty(ref _selectedFile, value))
            {
                IsEditing = false;
                IsShowingLiveOutput = false;
                RebuildDiffLines();
                OnPropertyChanged(nameof(SelectedFileTitle));
                RefreshCommands();
            }
        }
    }

    public string SelectedFileTitle => SelectedFile is null
        ? "Select a file to see its diff"
        : $"{SelectedFile.RelativePath}  ({SelectedFile.ActionLabel}, {SelectedFile.StatusLabel}{(string.IsNullOrEmpty(SelectedFile.Stats) ? "" : ", " + SelectedFile.Stats)})";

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

    public bool IsEditing
    {
        get => _isEditing;
        private set
        {
            if (SetProperty(ref _isEditing, value))
            {
                OnPropertyChanged(nameof(IsShowingDiff));
            }
        }
    }

    public string EditText
    {
        get => _editText;
        set => SetProperty(ref _editText, value ?? string.Empty);
    }

    /// <summary>The model's reply while it streams.</summary>
    public string LiveOutput
    {
        get => _liveOutput;
        private set => SetProperty(ref _liveOutput, value);
    }

    public bool IsShowingLiveOutput
    {
        get => _isShowingLiveOutput;
        private set
        {
            if (SetProperty(ref _isShowingLiveOutput, value))
            {
                OnPropertyChanged(nameof(IsShowingDiff));
            }
        }
    }

    public bool IsShowingDiff => !IsEditing && !IsShowingLiveOutput;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RefreshCommands();
            }
        }
    }

    public string BusyText
    {
        get => _busyText;
        private set => SetProperty(ref _busyText, value);
    }

    public double ProgressValue
    {
        get => _progressValue;
        private set => SetProperty(ref _progressValue, value);
    }

    public bool IsProgressIndeterminate
    {
        get => _isProgressIndeterminate;
        private set => SetProperty(ref _isProgressIndeterminate, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string BundleSummary
    {
        get => _bundleSummary;
        private set => SetProperty(ref _bundleSummary, value);
    }

    public string BundleWarnings
    {
        get => _bundleWarnings;
        private set
        {
            if (SetProperty(ref _bundleWarnings, value))
            {
                OnPropertyChanged(nameof(HasBundleWarnings));
            }
        }
    }

    public bool HasBundleWarnings => !string.IsNullOrWhiteSpace(BundleWarnings);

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

    public bool IsWatching
    {
        get => _isWatching;
        private set
        {
            if (SetProperty(ref _isWatching, value))
            {
                OnPropertyChanged(nameof(WatchButtonLabel));
            }
        }
    }

    public string WatchButtonLabel => IsWatching ? "Stop watching" : "Watch staging copy";

    public string ApplySummary
    {
        get => _applySummary;
        private set => SetProperty(ref _applySummary, value);
    }

    public bool HasApplyChecks
    {
        get => _hasApplyChecks;
        private set
        {
            if (SetProperty(ref _hasApplyChecks, value))
            {
                RefreshCommands();
            }
        }
    }

    public bool HasApplied
    {
        get => _hasApplied;
        private set => SetProperty(ref _hasApplied, value);
    }

    public bool RecordSaved
    {
        get => _recordSaved;
        private set => SetProperty(ref _recordSaved, value);
    }

    public int LeftoverCount
    {
        get => _leftoverCount;
        private set
        {
            if (SetProperty(ref _leftoverCount, value))
            {
                OnPropertyChanged(nameof(LeftoverSummary));
                OnPropertyChanged(nameof(HasLeftovers));
            }
        }
    }

    public bool HasLeftovers => LeftoverCount > 0;

    public string LeftoverSummary => LeftoverCount == 1
        ? "1 staging copy from an earlier session is still on disk."
        : $"{LeftoverCount} staging copies from earlier sessions are still on disk.";

    public StagedWritingSession Session => _session;

    /// <summary>The bundle prompt (single line) typed into Claude Code.</summary>
    public string ReviewPrompt => _bundle?.Prompt ?? ClaudeReviewPrompt.Build();

    /// <summary>Raised when a terminal tab was opened (the host brings the main window and terminal forward).</summary>
    public event EventHandler<TerminalSession>? TerminalTabOpened;

    // ------------------------------------------------------------------ commands

    public ICommand CreateStagingCommand { get; }
    public ICommand OpenStagingFolderCommand { get; }
    public ICommand OpenStagingTerminalCommand { get; }
    public ICommand RefreshModelsCommand { get; }
    public ICommand ProposePlanCommand { get; }
    public ICommand AddPlanRowCommand { get; }
    public ICommand RemovePlanRowCommand { get; }
    public ICommand ApprovePlanCommand { get; }
    public ICommand EditPlanCommand { get; }
    public ICommand WriteAllCommand { get; }
    public ICommand WriteSelectedCommand { get; }
    public ICommand RegenerateCommand { get; }
    public ICommand ApproveFileCommand { get; }
    public ICommand RejectFileCommand { get; }
    public ICommand StartEditCommand { get; }
    public ICommand SaveEditCommand { get; }
    public ICommand CancelEditCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand RefreshDiffCommand { get; }
    public ICommand BuildBundleCommand { get; }
    public ICommand SendToClaudeCommand { get; }
    public ICommand CopyPromptCommand { get; }
    public ICommand TypePromptAgainCommand { get; }
    public ICommand ToggleWatchCommand { get; }
    public ICommand CheckApplyCommand { get; }
    public ICommand ApplyCommand { get; }
    public ICommand DiscardCommand { get; }
    public ICommand SaveRecordCommand { get; }
    public ICommand CleanUpLeftoversCommand { get; }

    // ------------------------------------------------------------------ setup

    /// <summary>Fills the task from a packet (a card, or J's task packet) and an optional target folder.</summary>
    public void LoadTask(CodeTaskPacket packet, string? targetFolder)
    {
        ArgumentNullException.ThrowIfNull(packet);
        TaskTitle = packet.Title;
        TaskPrompt = packet.Prompt;
        AcceptanceCriteriaText = string.Join(Environment.NewLine, packet.AcceptanceCriteria);
        _context = packet.Context;
        _boardId = packet.BoardId;
        _sourceItemId = packet.SourceItemId;
        OnPropertyChanged(nameof(ContextSummary));
        if (!string.IsNullOrWhiteSpace(targetFolder) && !IsStaged)
        {
            TargetFolder = targetFolder;
            SelectedFolderChoice = FolderChoices.FirstOrDefault(f => string.Equals(f.Path, targetFolder, StringComparison.OrdinalIgnoreCase));
        }
    }

    public CodeTaskPacket BuildPacket() => new(
        TaskTitle.Trim(),
        TaskPrompt.Trim(),
        AcceptanceCriteriaText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.TrimStart('-', '*', '•', ' ').Replace("[ ]", string.Empty, StringComparison.Ordinal).Trim())
            .Where(line => line.Length > 0)
            .ToList(),
        _context,
        _boardId,
        _sourceItemId);

    // ------------------------------------------------------------------ step 1: staging

    private async Task CreateStagingAsync()
    {
        string folder = TargetFolder.Trim().Trim('"');
        if (!Directory.Exists(folder))
        {
            StatusMessage = $"Folder not found: {folder}";
            return;
        }

        if (string.IsNullOrWhiteSpace(TaskPrompt))
        {
            StatusMessage = "Describe the task first: the model and Claude Code both work from it.";
            return;
        }

        _session.Packet = BuildPacket();
        await RunBusyAsync("Creating the staging copy…", async (ct, progress) =>
        {
            IsolatedWorkspaceInfo info = await _session.StageAsync(folder, new Progress<string>(text => BusyText = text), ct);
            IsStaged = true;
            StagingSummary = $"Staging copy: {info.WorkFolder}\n({info.Description}; your folder {info.SourceFolder} is untouched until you apply)";
            StatusMessage = "Staging copy ready. Next: propose a plan with the local model, or add the files yourself.";
        });

        if (IsStaged)
        {
            await RefreshModelsAsync();
        }
    }

    private void OpenStagingTerminal()
    {
        TerminalSession? session = _services.Terminals.CreateSession(null, _session.Workspace!.WorkFolder);
        if (session is not null)
        {
            TerminalTabOpened?.Invoke(this, session);
        }
    }

    // ------------------------------------------------------------------ step 2: plan

    public async Task RefreshModelsAsync()
    {
        CoderModelCatalog catalog = await _services.Model.ListModelsAsync();
        string? previous = SelectedModel?.Id;
        Models.Clear();
        foreach (CoderModelOption option in catalog.Models)
        {
            Models.Add(option);
        }

        ModelUnavailableReason = catalog.UnavailableReason;
        SelectedModel = Models.FirstOrDefault(m => m.Id == previous) ?? catalog.Default;
        OnPropertyChanged(nameof(ModelNote));
        RefreshCommands();
    }

    private async Task ProposePlanAsync()
    {
        CoderModelOption model = SelectedModel!;
        _session.Packet = BuildPacket();
        LiveOutput = string.Empty;
        IsShowingLiveOutput = true;
        await RunBusyAsync($"{model.DisplayName} is proposing a plan…", async (ct, _) =>
        {
            AiResult<IReadOnlyList<PlannedFileChange>> result = await _session.ProposePlanAsync(model, new Progress<string>(text => LiveOutput = text), ct);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = result.Message ?? "No plan.";
                return;
            }

            PlanRows.Clear();
            foreach (PlannedFileChange step in result.Value)
            {
                PlanRows.Add(new PlanRowViewModel(step));
            }

            StatusMessage = $"Proposed {result.Value.Count} file change(s). Edit the plan, then approve it.";
        });
        IsShowingLiveOutput = false;
        RefreshCommands();
    }

    private void AddPlanRow()
    {
        PlanRows.Add(new PlanRowViewModel(new PlannedFileChange("path/to/file.cs", PlannedChangeAction.Modify, string.Empty)));
        RefreshCommands();
    }

    private async Task ApprovePlanAsync()
    {
        _session.Packet = BuildPacket();
        IReadOnlyList<PlannedFileChange> fixedSteps = _session.FixActions(PlanRows
            .Select(r => r.ToStep())
            .Where(s => s.RelativePath.Length > 0)
            .Select(s => StagedPlanParser.NormalizePath(s.RelativePath) is { } path ? s with { RelativePath = path } : s)
            .ToList());
        IReadOnlyList<string> problems = _session.ApprovePlan(fixedSteps);
        PlanProblems = string.Join(Environment.NewLine, problems);
        PlanRows.Clear();
        foreach (PlannedFileChange step in _session.Plan)
        {
            PlanRows.Add(new PlanRowViewModel(step));
        }

        if (_session.Plan.Count == 0)
        {
            StatusMessage = "The plan has no usable file. Fix the paths and approve again.";
            return;
        }

        IsPlanApproved = true;
        await RefreshDiffsAsync(CancellationToken.None);
        SelectedFile ??= Files.FirstOrDefault();
        StatusMessage = problems.Count == 0
            ? "Plan approved. Write the files one by one (or all), and review each diff."
            : "Plan approved with problems (see below). Write the files one by one (or all), and review each diff.";
    }

    // ------------------------------------------------------------------ step 3: write

    private async Task WriteAllAsync()
    {
        List<StagedFileViewModel> pending = Files.Where(f => f.Status == StagedFileStatus.Planned).ToList();
        if (SelectedModel is not { CanRun: true } && pending.Any(f => f.ActionLabel != "delete"))
        {
            StatusMessage = ModelUnavailableReason ?? "Pick a model this PC can run, or select a file and use Edit to write it yourself.";
            return;
        }

        await RunBusyAsync("Writing files…", async (ct, _) =>
        {
            for (int i = 0; i < pending.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                StagedFileViewModel file = pending[i];
                SelectedFile = file;
                BusyText = $"Writing {i + 1} of {pending.Count}: {file.RelativePath}";
                IsProgressIndeterminate = false;
                ProgressValue = 100.0 * i / pending.Count;
                await WriteCoreAsync(file, null, ct);
            }

            ProgressValue = 100;
            StatusMessage = "All planned files are written. Review each diff: approve, edit, regenerate or reject.";
        });
    }

    private async Task WriteOneAsync(StagedFileViewModel? file, string? extraInstruction)
    {
        if (file is null)
        {
            return;
        }

        await RunBusyAsync($"Writing {file.RelativePath}…", (ct, _) => WriteCoreAsync(file, extraInstruction, ct));
    }

    private async Task WriteCoreAsync(StagedFileViewModel file, string? extraInstruction, CancellationToken ct)
    {
        StagedFileEntry? entry = _session.Files.FirstOrDefault(f => f.RelativePath.Equals(file.RelativePath, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            return;
        }

        if (entry.Action != PlannedChangeAction.Delete && SelectedModel is not { CanRun: true })
        {
            StatusMessage = ModelUnavailableReason ?? "Pick a model this PC can run, or use Edit to write the file yourself.";
            return;
        }

        LiveOutput = string.Empty;
        IsShowingLiveOutput = entry.Action != PlannedChangeAction.Delete;
        file.Update(entry, file.Diff);
        try
        {
            AiResult<string> result = await _session.WriteFileAsync(file.RelativePath, SelectedModel, extraInstruction, new Progress<string>(text => LiveOutput = text), ct);
            if (!result.IsSuccess)
            {
                StatusMessage = $"{file.RelativePath}: {result.Message}";
            }
        }
        finally
        {
            IsShowingLiveOutput = false;
            await RefreshDiffsAsync(CancellationToken.None);
        }
    }

    private async Task RegenerateAsync()
    {
        StagedFileViewModel? file = SelectedFile;
        if (file is null)
        {
            return;
        }

        string? instruction = await _services.Dialogs.PromptAsync(
            "Regenerate " + file.FileName,
            "Optional: tell the model what to do differently (leave empty to just try again). The current staged version is replaced.",
            placeholder: "e.g. keep the public API unchanged",
            confirmLabel: "Regenerate");
        if (instruction is null)
        {
            return; // cancelled
        }

        await WriteOneAsync(file, instruction);
    }

    private async Task ApproveSelectedAsync()
    {
        if (SelectedFile is null)
        {
            return;
        }

        _session.Approve(SelectedFile.RelativePath);
        await RefreshDiffsAsync(CancellationToken.None);
        SelectNextToReview();
    }

    private async Task RejectSelectedAsync()
    {
        StagedFileViewModel? file = SelectedFile;
        if (file is null)
        {
            return;
        }

        bool confirmed = await _services.Dialogs.ConfirmAsync(
            "Reject " + file.FileName,
            $"Put the original {file.RelativePath} back into the staging copy (a new file is removed)? Your real folder is not touched.",
            confirmLabel: "Reject",
            cancelLabel: "Keep");
        if (!confirmed)
        {
            return;
        }

        await _session.RejectAsync(file.RelativePath);
        await RefreshDiffsAsync(CancellationToken.None);
    }

    private async Task StartEditAsync()
    {
        if (SelectedFile is null)
        {
            return;
        }

        EditText = await _session.ReadStagedTextAsync(SelectedFile.RelativePath) ?? string.Empty;
        IsEditing = true;
        RefreshCommands();
    }

    private async Task SaveEditAsync()
    {
        if (SelectedFile is null)
        {
            return;
        }

        await _session.SaveEditAsync(SelectedFile.RelativePath, EditText);
        IsEditing = false;
        await RefreshDiffsAsync(CancellationToken.None);
        StatusMessage = $"Saved your edit of {SelectedFile?.RelativePath} in the staging copy.";
    }

    private void SelectNextToReview() =>
        SelectedFile = Files.FirstOrDefault(f => f.Status is StagedFileStatus.Written) ?? SelectedFile;

    // ------------------------------------------------------------------ diffs

    /// <summary>Re-reads the staging copy and refreshes every file's diff (coalesces overlapping calls).</summary>
    public async Task RefreshDiffsAsync(CancellationToken ct)
    {
        if (!IsStaged || _session.Workspace is null)
        {
            return;
        }

        if (!await _refreshGate.WaitAsync(0, ct))
        {
            _refreshQueued = true;
            return;
        }

        try
        {
            do
            {
                _refreshQueued = false;
                IReadOnlyList<StagedFileDiff> diffs = await _session.ComputeDiffsAsync(ct);
                ApplyDiffs(diffs);
            }
            while (_refreshQueued && !ct.IsCancellationRequested);
        }
        catch (IsolatedWorkspaceException ex)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private void ApplyDiffs(IReadOnlyList<StagedFileDiff> diffs)
    {
        string signature = string.Join("\u0001", diffs.Select(d => $"{d.RelativePath}|{d.Kind}|{d.Added}|{d.Removed}|{d.UnifiedDiff}|{d.ChangedSinceReview}"));
        bool contentChanged = !string.Equals(signature, _diffSignature, StringComparison.Ordinal);
        _diffSignature = signature;
        _lastDiffs = diffs;
        var byPath = diffs.ToDictionary(d => d.RelativePath, StringComparer.OrdinalIgnoreCase);
        var wanted = new List<string>();
        foreach (StagedFileEntry entry in _session.Files)
        {
            wanted.Add(entry.RelativePath);
        }

        foreach (StagedFileDiff diff in diffs.Where(d => !wanted.Contains(d.RelativePath, StringComparer.OrdinalIgnoreCase)))
        {
            wanted.Add(diff.RelativePath);
        }

        foreach (StagedFileViewModel stale in Files.Where(f => !wanted.Contains(f.RelativePath, StringComparer.OrdinalIgnoreCase)).ToList())
        {
            Files.Remove(stale);
            _fileIndex.Remove(stale.RelativePath);
        }

        foreach (string path in wanted)
        {
            if (!_fileIndex.TryGetValue(path, out StagedFileViewModel? vm))
            {
                vm = new StagedFileViewModel(path);
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(StagedFileViewModel.IsApplySelected))
                    {
                        RefreshCommands();
                    }
                };
                _fileIndex[path] = vm;
                Files.Add(vm);
            }

            StagedFileEntry? entry = _session.Files.FirstOrDefault(f => f.RelativePath.Equals(path, StringComparison.OrdinalIgnoreCase));
            vm.Update(entry, byPath.GetValueOrDefault(path));
        }

        if (HasApplyChecks && contentChanged)
        {
            // Content moved on since the check: the user must check again before applying.
            HasApplyChecks = false;
            foreach (StagedFileViewModel file in Files)
            {
                file.SetApplyCheck(null);
            }

            ApplySummary = "The staging copy changed since the last check: check against your folder again before applying.";
        }

        OnPropertyChanged(nameof(SelectedFileTitle));
        RebuildDiffLines();
        RefreshCommands();
    }

    private void RebuildDiffLines() =>
        DiffLines = DiffLineBuilder.Build(SelectedFile?.Diff, ChangesOnly);

    private bool IsInPlan(StagedFileViewModel file) =>
        _session.Plan.Any(p => p.RelativePath.Equals(file.RelativePath, StringComparison.OrdinalIgnoreCase));

    // ------------------------------------------------------------------ step 4: Claude Code review

    private async Task BuildBundleAsync()
    {
        await RunBusyAsync("Writing the review bundle…", async (ct, _) =>
        {
            _session.Packet = BuildPacket();
            _bundle = await _session.WriteReviewBundleAsync(testResults: null, ct);
            // WAVE2-MERGE: L's validation runner — pass its test summary as testResults when the user ran tests.
            BundleSummary = $"{ReviewBundleBuilder.BundleRelativePath} written in the staging copy: task, criteria, plan and the full diff of {_bundle.FileCount} file(s).";
            BundleWarnings = string.Join(Environment.NewLine, _bundle.Warnings);
            OnPropertyChanged(nameof(ReviewPrompt));
            await RefreshDiffsAsync(ct);
        });
    }

    private async Task SendToClaudeAsync()
    {
        if (_services.Launcher.Locate() is null)
        {
            ClaudeMissing = true;
            ClaudeStatus = ClaudeCodeReviewLauncher.NotInstalledMessage;
            return;
        }

        ClaudeMissing = false;
        await BuildBundleAsync();
        if (_bundle is null)
        {
            return;
        }

        await _session.MarkReviewStartedAsync();
        SetWatching(true);
        await RunBusyAsync("Starting Claude Code…", async (ct, _) =>
        {
            var status = new Progress<string>(text =>
            {
                ClaudeStatus = text;
                BusyText = text;
            });
            Task<ClaudeLaunchResult> launch = _services.Launcher.LaunchAsync(_session.Workspace!.WorkFolder, _bundle.Prompt, status, ct);
            // Show the tab as soon as it exists (the launcher creates it first).
            TerminalSession? opened = _services.Terminals.ActiveSession;
            if (opened is not null)
            {
                TerminalTabOpened?.Invoke(this, opened);
            }

            ClaudeLaunchResult result = await launch;
            _claudeSession = result.Session ?? _claudeSession;
            ClaudeStatus = result.Message;
            ClaudeMissing = result.Outcome == ClaudeLaunchOutcome.NotInstalled;
            StatusMessage = result.Outcome == ClaudeLaunchOutcome.PromptTyped
                ? "Claude Code has the prompt typed in. Press Enter in the terminal to start; changes it makes are marked \"CC\" in the diffs."
                : result.Message;
            if (_claudeSession is not null)
            {
                TerminalTabOpened?.Invoke(this, _claudeSession);
            }
        });
        RefreshCommands();
    }

    private async Task CopyPromptAsync()
    {
        if (_bundle is null)
        {
            await BuildBundleAsync();
        }

        if (_bundle is null)
        {
            return;
        }

        if (!_session.ReviewStarted)
        {
            await _session.MarkReviewStartedAsync();
        }

        _services.Clipboard.SetText(_bundle.Prompt);
        ClaudeStatus = $"Prompt copied. Open a terminal in {_session.Workspace!.WorkFolder}, run claude there and paste it (it reads {ReviewBundleBuilder.BundleRelativePath}).";
    }

    private void TypePromptAgain()
    {
        if (_claudeSession is null || !_services.Terminals.Sessions.Contains(_claudeSession))
        {
            return;
        }

        ClaudeCodeReviewLauncher.TypePrompt(_claudeSession, ReviewPrompt);
        ClaudeStatus = "Prompt typed into the Claude Code tab (not sent). Press Enter there to start.";
        TerminalTabOpened?.Invoke(this, _claudeSession);
    }

    public void SetWatching(bool watch)
    {
        if (watch == IsWatching)
        {
            return;
        }

        if (watch && _session.Workspace is not null)
        {
            _watcher = new StagingFolderWatcher(_session.Workspace.WorkFolder);
            _watcher.Changed += OnStagingChanged;
            _watcher.Start();
            IsWatching = true;
        }
        else
        {
            if (_watcher is not null)
            {
                _watcher.Changed -= OnStagingChanged;
                _watcher.Dispose();
                _watcher = null;
            }

            IsWatching = false;
        }
    }

    private void OnStagingChanged(object? sender, IReadOnlyCollection<string> paths) =>
        _post(() => _ = RefreshFromWatcherAsync());

    private async Task RefreshFromWatcherAsync()
    {
        if (_disposed)
        {
            return;
        }

        await RefreshDiffsAsync(CancellationToken.None);
        int changed = Files.Count(f => f.ChangedByReview);
        if (changed > 0)
        {
            StatusMessage = $"Claude Code changed {changed} file(s) in the staging copy (marked CC). Review the diffs, then check against your folder and apply.";
        }
    }

    // ------------------------------------------------------------------ step 5: apply / discard

    private async Task CheckApplyAsync()
    {
        await RunBusyAsync("Comparing with your folder…", async (ct, _) =>
        {
            await RefreshDiffsAsync(ct);
            List<StagedFileViewModel> selected = Files.Where(f => f.IsApplySelected && f.HasChanges).ToList();
            IReadOnlyList<ApplyCheck> checks = await _session.CheckApplyAsync(selected.Select(f => f.RelativePath), ct);
            foreach (StagedFileViewModel file in Files)
            {
                file.SetApplyCheck(checks.FirstOrDefault(c => c.RelativePath.Equals(file.RelativePath, StringComparison.OrdinalIgnoreCase)));
            }

            HasApplyChecks = checks.Any(c => c.NeedsWrite);
            ApplySummary = Summarize(checks);
        });
    }

    private static string Summarize(IReadOnlyList<ApplyCheck> checks)
    {
        if (checks.Count == 0)
        {
            return "Nothing selected to apply.";
        }

        var parts = new List<string>();
        void Add(ApplyState state, string label)
        {
            int count = checks.Count(c => c.State == state);
            if (count > 0)
            {
                parts.Add($"{count} {label}");
            }
        }

        Add(ApplyState.Clean, "ready to apply");
        Add(ApplyState.MergedCleanly, "merge with changes made in your folder since staging");
        Add(ApplyState.Conflict, "conflict (choose per file: skip, conflict markers or overwrite)");
        Add(ApplyState.AlreadyApplied, "already in your folder");
        Add(ApplyState.NothingToApply, "with nothing to apply");
        return string.Join(" · ", parts) + ".";
    }

    private async Task ApplyAsync()
    {
        List<StagedFileViewModel> toApply = Files.Where(f => f.IsApplySelected && f.ApplyCheck is { NeedsWrite: true }).ToList();
        List<ApplyDecision> decisions = toApply
            .Select(f => new ApplyDecision(f.ApplyCheck!, f.SelectedApplyChoice?.Choice ?? ApplyChoice.Skip))
            .ToList();
        List<ApplyDecision> writes = decisions.Where(d => d.Choice != ApplyChoice.Skip).ToList();
        if (writes.Count == 0)
        {
            ApplySummary = "Nothing to write: every selected file is skipped or already applied.";
            return;
        }

        var message = new StringBuilder();
        message.Append("Write ").Append(writes.Count).Append(" file(s) to ").Append(_session.Workspace!.SourceRoot).AppendLine("?");
        message.AppendLine();
        foreach (ApplyDecision decision in writes)
        {
            message.Append("• ").Append(decision.Check.RelativePath).Append(": ").Append(decision.Choice switch
            {
                ApplyChoice.OverwriteWithStaged => "OVERWRITE (your newer edits in this file are lost)",
                ApplyChoice.WriteWithConflictMarkers => "write with conflict markers to resolve",
                _ when decision.Check.State == ApplyState.MergedCleanly => "merge with your changes",
                _ when decision.Check.Kind == StagedChangeKind.Deleted => "delete",
                _ when decision.Check.Kind == StagedChangeKind.Added => "create",
                _ => "replace with the staged version"
            });
            if (decision.Check.CredentialReason is not null)
            {
                message.Append("  ⚠ looks like credentials");
            }

            message.AppendLine();
        }

        bool overwrite = writes.Any(d => d.Choice == ApplyChoice.OverwriteWithStaged);
        bool confirmed = await _services.Dialogs.ConfirmAsync(
            "Apply staged changes",
            message.ToString().TrimEnd(),
            confirmLabel: "Apply",
            cancelLabel: "Cancel",
            tone: overwrite ? DialogTone.Danger : DialogTone.Warning);
        if (!confirmed)
        {
            return;
        }

        await RunBusyAsync("Applying to your folder…", async (ct, _) =>
        {
            _lastOutcomes = await _session.ApplyAsync(decisions, ct);
            int applied = _lastOutcomes.Count(o => o.Applied);
            HasApplied = applied > 0 || HasApplied;
            HasApplyChecks = false;
            ApplySummary = string.Join(Environment.NewLine, _lastOutcomes.Select(o => $"{(o.Applied ? "✓" : "–")} {o.RelativePath}: {o.Message}"));
            StatusMessage = $"Applied {applied} file(s) to your folder. Save a record card, then clean up the staging copy.";
            _services.Notifications.Publish("Staged changes applied", $"{applied} file(s) written to {_session.Workspace!.SourceRoot}.", ToastSeverity.Success);
            foreach (StagedFileViewModel file in Files)
            {
                file.SetApplyCheck(null);
            }
        });
    }

    private async Task SaveRecordAsync()
    {
        string summary = HasApplied
            ? $"Applied {_lastOutcomes.Count(o => o.Applied)} of {_lastDiffs.Count} changed file(s)"
            : $"Not applied ({_lastDiffs.Count} changed file(s) in staging)";
        string markdown = _session.BuildRecordMarkdown(_lastDiffs, _lastOutcomes, summary);
        string title = "Staged change: " + (string.IsNullOrWhiteSpace(TaskTitle) ? "code task" : TaskTitle.Trim());
        bool added = await _services.Board.AddRecordCardAsync(title, markdown);
        RecordSaved = added;
        StatusMessage = added ? "Record card added to the pad." : "Open a pad to save the record card.";
        RefreshCommands();
    }

    private async Task DiscardAsync()
    {
        bool applied = HasApplied;
        bool confirmed = await _services.Dialogs.ConfirmAsync(
            applied ? "Clean up the staging copy" : "Discard staged changes",
            applied
                ? "Remove the staging copy (and its temporary branch)? The changes you applied stay in your folder."
                : "Remove the staging copy and every staged change (and its temporary branch)? Your folder is not changed.",
            confirmLabel: applied ? "Clean up" : "Discard",
            cancelLabel: "Keep",
            tone: applied ? DialogTone.Warning : DialogTone.Danger);
        if (!confirmed || !await CloseStagingTabsAsync(_session.Workspace!.RootFolder))
        {
            return;
        }

        await RunBusyAsync("Removing the staging copy…", async (ct, _) =>
        {
            SetWatching(false);
            await _session.DiscardAsync(ct);
            IsStaged = false;
            StagingSummary = applied ? "Staging copy removed." : "Staging copy discarded.";
            StatusMessage = applied ? "Done. The staging copy is removed." : "Discarded. Your folder was not changed.";
            HasApplyChecks = false;
            _claudeSession = null;
        });
        UpdateLeftoverCount();
        RefreshCommands();
    }

    /// <summary>Terminal tabs whose folder is inside the staging copy must close before it can be removed (their shells hold it open).</summary>
    private async Task<bool> CloseStagingTabsAsync(string rootFolder)
    {
        string root = Path.GetFullPath(rootFolder).TrimEnd('\\') + "\\";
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

    private void UpdateLeftoverCount()
    {
        string? current = _session.Workspace?.Id;
        LeftoverCount = _services.Workspaces.ListExisting().Count(w => w.Id != current);
    }

    private async Task CleanUpLeftoversAsync()
    {
        string? current = _session.Workspace?.Id;
        List<IsolatedWorkspaceInfo> leftovers = _services.Workspaces.ListExisting().Where(w => w.Id != current).ToList();
        bool confirmed = await _services.Dialogs.ConfirmAsync(
            "Clean up old staging copies",
            "Remove these staging copies (and their temporary branches)? Changes that were never applied are lost; your folders are not touched.\n\n"
                + string.Join("\n", leftovers.Select(l => $"• {l.SourceFolder} ({l.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm}, {l.Description})")),
            confirmLabel: "Remove",
            cancelLabel: "Keep",
            tone: DialogTone.Danger);
        if (!confirmed)
        {
            return;
        }

        foreach (IsolatedWorkspaceInfo leftover in leftovers)
        {
            if (!await CloseStagingTabsAsync(leftover.RootFolder))
            {
                return;
            }
        }

        await RunBusyAsync("Removing old staging copies…", async (ct, _) =>
        {
            var failures = new List<string>();
            foreach (IsolatedWorkspaceInfo leftover in leftovers)
            {
                try
                {
                    await _services.Workspaces.RemoveAsync(leftover, ct);
                }
                catch (IsolatedWorkspaceException ex)
                {
                    failures.Add(ex.Message);
                }
            }

            StatusMessage = failures.Count == 0 ? "Old staging copies removed." : string.Join(Environment.NewLine, failures);
        });
        UpdateLeftoverCount();
    }

    /// <summary>Asked when the window closes with a staging copy still on disk.</summary>
    public async Task<bool> ConfirmCloseAsync()
    {
        if (IsBusy)
        {
            bool stop = await _services.Dialogs.ConfirmAsync("Work in progress", "Cancel the running step and close?", "Cancel and close", "Stay");
            if (!stop)
            {
                return false;
            }

            _operationCts?.Cancel();
        }

        if (!IsStaged)
        {
            return true;
        }

        bool remove = await _services.Dialogs.ConfirmAsync(
            "Close the staged writer",
            HasApplied
                ? "Remove the staging copy now? (Keep leaves it on disk; it is listed for clean-up next time.)"
                : "Remove the staging copy and its unapplied changes now? (Keep leaves it on disk; it is listed for clean-up next time.)",
            confirmLabel: "Remove",
            cancelLabel: "Keep",
            tone: DialogTone.Warning);
        if (remove && await CloseStagingTabsAsync(_session.Workspace!.RootFolder))
        {
            try
            {
                SetWatching(false);
                await _session.DiscardAsync();
                IsStaged = false;
            }
            catch (IsolatedWorkspaceException ex)
            {
                _services.Notifications.Publish("Staged writer", ex.Message, ToastSeverity.Warning);
            }
        }

        return true;
    }

    // ------------------------------------------------------------------ plumbing

    private async Task RunBusyAsync(string text, Func<CancellationToken, IProgress<string>, Task> work)
    {
        using var cts = new CancellationTokenSource();
        _operationCts = cts;
        BusyText = text;
        IsProgressIndeterminate = true;
        ProgressValue = 0;
        IsBusy = true;
        try
        {
            await work(cts.Token, new Progress<string>(t => BusyText = t));
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Cancelled.";
        }
        catch (IsolatedWorkspaceException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            _operationCts = null;
            IsBusy = false;
            BusyText = string.Empty;
        }
    }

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
        _services.Notifications.ReportCrash("Staged writer", ex);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _operationCts?.Cancel();
        SetWatching(false);
        _refreshGate.Dispose();
    }
}
