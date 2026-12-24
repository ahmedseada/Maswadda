using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ProjectFolders;
using Maswadda.App.ViewModels;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Ports;
using Maswadda.Application.Validation;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;
using Maswadda.Application.Models;

namespace Maswadda.App.Checker;

/// <summary>Which inputs the packet is built from (the pasted text is always included).</summary>
public enum CheckerSourceMode
{
    TextOnly = 0,
    TextAndSelection = 1,
    TextAndPad = 2
}

/// <summary>A linked repo folder row.</summary>
public sealed class LinkedFolderItem
{
    public LinkedFolderItem(string path, bool fromFolderCard, bool fromPad = false)
    {
        Path = path;
        FromFolderCard = fromFolderCard;
        FromPad = fromPad;
    }

    public string Path { get; }

    public bool FromFolderCard { get; }

    /// <summary>The project folder linked to the pad (Pad ▾).</summary>
    public bool FromPad { get; }

    public bool IsRemovable => !FromFolderCard && !FromPad;

    public string Origin => FromPad ? "This pad's folder" : FromFolderCard ? "Folder card" : "Added here";

    /// <summary>Shown by the themed ComboBox, whose selection box ignores DisplayMemberPath.</summary>
    public override string ToString() => Path;
}

/// <summary>A tier choice with its hardware note.</summary>
/// <summary>One executor the Checker offers for the packet (agent P's code writer, agent Q's test writer …).</summary>
public sealed record CheckerExecutorEntry(string Id, string DisplayName, string Description, ICommand OpenCommand);

public sealed record CheckerTierOption(AiModelTier Tier, string Label, string Tooltip)
{
    /// <summary>Shown by the themed ComboBox, whose selection box ignores DisplayMemberPath.</summary>
    public override string ToString() => Label;
}

/// <summary>
/// The Checker panel: paste an error, a task or code (or use cards), build the task packet, then Explain / Diagnose /
/// Validate it with a local model (or rules), place the result as a linked card, copy a Claude Code prompt, or have the
/// tiny coder propose one snippet (previewed as a diff; Apply / Copy / Discard). It never changes code, and every action
/// runs only when the user starts it, with visible progress and Cancel.
/// </summary>
/// <remarks>
/// Entry points: the toolbar toggle, "Check…" on cards (<see cref="ContributeCardActions"/>) and the command palette
/// (<see cref="CommandEntries"/>).
/// WAVE2-MERGE, still to wire:
/// - AI workbench (agent E2's panel): a "Task checker" button executing <see cref="DrawerViewModelBase.OpenDrawerCommand"/>.
/// - Agent P's staged multi-file writer: list <see cref="CodeTaskExecutorRegistry.AvailableFor"/> here and drive a
///   <see cref="CodeTaskExecutionSession"/> (plan → approve → step → diff → approve → apply) from <see cref="CurrentPacket"/>.
/// </remarks>
public sealed class CheckerViewModel : DrawerViewModelBase, ICardActionProvider, IDisposable
{
    public const string CheckActionId = "checker.check";

    public static readonly IReadOnlyList<string> SnippetLanguageOptions =
        ["auto", "csharp", "python", "javascript", "typescript", "java", "rust", "json", "yaml"];

    private readonly BoardViewModel _board;
    private readonly CodeTaskPacketBuilder _builder;
    private readonly CodeTaskChecker _checker;
    private readonly CodeTaskGoalDrafter _drafter;
    private readonly SnippetWriter _writer;
    private readonly IClipboardPort _clipboard;
    private readonly INotificationCenter _notifications;
    private readonly ILogger<CheckerViewModel> _logger;
    private readonly IValidationRunner? _validationRunner;
    private readonly StagedWriting.StagedWriterOpener? _stagedWriter;
    private readonly CodeTaskExecutorRegistry? _executors;
    private readonly List<INotifyCanExecute> _commands = [];

    private CancellationTokenSource? _cts;
    private string _inputText = string.Empty;
    private CheckerSourceMode _sourceMode = CheckerSourceMode.TextOnly;
    private int _selectedCardCount;
    private int _padCardCount;
    private string? _targetRepoFolder;
    private string? _defaultTarget;
    private CodeTaskPacket? _packet;
    private bool _inputDirty = true;
    private string _goalText = string.Empty;
    private string _criteriaText = string.Empty;
    private string _constraintsText = string.Empty;
    private bool _goalEdited;
    private bool _criteriaEdited;
    private bool _constraintsEdited;
    private bool _settingFields;
    private bool _placingCards;
    private CheckerTierOption _selectedTier;
    private AiModelReadiness? _readiness;
    private AiModelReadiness? _writeReadiness;
    private bool _isBusy;
    private string _busyText = string.Empty;
    private CheckerResult? _result;
    private string _claudePrompt = string.Empty;
    private string _selectedSnippetLanguage = "auto";
    private SnippetProposal? _proposal;
    private string _proposalBuildText = string.Empty;
    private string _statusText = "Paste an error, a task or code, choose the inputs, then pick a mode.";

    public CheckerViewModel(
        BoardViewModel board,
        CodeTaskPacketBuilder builder,
        CodeTaskChecker checker,
        CodeTaskGoalDrafter drafter,
        SnippetWriter writer,
        IClipboardPort clipboard,
        INotificationCenter notifications,
        ILogger<CheckerViewModel> logger,
        IValidationRunner? validationRunner = null,
        StagedWriting.StagedWriterOpener? stagedWriter = null,
        CodeTaskExecutorRegistry? executors = null)
        : base(ex => notifications.ReportCrash("Checker", ex))
    {
        _board = board ?? throw new ArgumentNullException(nameof(board));
        _builder = builder ?? throw new ArgumentNullException(nameof(builder));
        _checker = checker ?? throw new ArgumentNullException(nameof(checker));
        _drafter = drafter ?? throw new ArgumentNullException(nameof(drafter));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _validationRunner = validationRunner;

        TierOptions =
        [
            new CheckerTierOption(AiModelTier.Tiny, "Tiny (default)", "About 1B parameters or less (e.g. Qwen2.5-Coder-0.5B, Qwen3-0.6B). Runs on any CPU; needs about 2–3 GB of free RAM."),
            new CheckerTierOption(AiModelTier.Standard, "Standard", "About 1.5B–4B parameters (e.g. Qwen3-1.7B). Better for multi-file validation; needs about 6–12 GB of free RAM or a GPU.")
        ];
        _selectedTier = TierOptions[0];

        BuildPacketCommand = Track(new AsyncRelayCommand(BuildPacketAsync, () => !IsBusy, ReportFault));
        DraftGoalCommand = Track(new AsyncRelayCommand((_, ct) => DraftGoalAsync(ct), _ => !IsBusy && HasAnyInput, ReportFault));
        ExplainCommand = Track(new AsyncRelayCommand((_, ct) => RunModeAsync(CheckerMode.Explain, ct), _ => !IsBusy && HasAnyInput, ReportFault));
        DiagnoseCommand = Track(new AsyncRelayCommand((_, ct) => RunModeAsync(CheckerMode.Diagnose, ct), _ => !IsBusy && HasAnyInput, ReportFault));
        ValidateCommand = Track(new AsyncRelayCommand((_, ct) => RunModeAsync(CheckerMode.Validate, ct), _ => !IsBusy && HasAnyInput, ReportFault));
        CancelCommand = Track(new RelayCommand(Cancel, () => IsBusy, ReportFault));
        AddResultCardCommand = Track(new AsyncRelayCommand(AddResultCardAsync, () => !IsBusy && HasResult && _board.HasActiveBoard, ReportFault));
        CopyResultCommand = Track(new RelayCommand(CopyResult, () => HasResult, ReportFault));
        CopyClaudePromptCommand = Track(new AsyncRelayCommand(CopyClaudePromptAsync, () => !IsBusy && HasAnyInput, ReportFault));
        _stagedWriter = stagedWriter;
        _executors = executors;
        WriteCodeCommand = Track(new AsyncRelayCommand(() => OpenExecutorAsync(Maswadda.Application.StagedWriting.StagedWriterExecutor.ExecutorId), () => !IsBusy && HasAnyInput && _stagedWriter is not null && WriteCodeExecutor is not null, ReportFault));
        foreach (ICodeTaskExecutor executor in _executors?.All ?? [])
        {
            string id = executor.Id;
            ExecutorEntries.Add(new CheckerExecutorEntry(id, executor.DisplayName, executor.Description,
                Track(new AsyncRelayCommand(() => OpenExecutorAsync(id), () => !IsBusy && HasAnyInput && _stagedWriter is not null, ReportFault))));
        }

        WriteSnippetCommand = Track(new AsyncRelayCommand((_, ct) => WriteSnippetAsync(ct), _ => !IsBusy && HasAnyInput && CanWriteCode, ReportFault));
        ApplyProposalCommand = Track(new AsyncRelayCommand(ApplyProposalAsync, () => !IsBusy && HasProposal && _board.HasActiveBoard, ReportFault));
        CopyProposalCommand = Track(new RelayCommand(CopyProposal, () => HasProposal, ReportFault));
        DiscardProposalCommand = Track(new RelayCommand(DiscardProposal, () => HasProposal, ReportFault));
        BuildProposalInSandboxCommand = Track(new AsyncRelayCommand((_, ct) => BuildProposalInSandboxAsync(ct), _ => !IsBusy && HasProposal && CanBuildInSandbox, ReportFault));
        RemoveFolderCommand = Track(new RelayCommand<LinkedFolderItem>(RemoveFolder, f => f?.IsRemovable == true, ReportFault));
        RefreshReadinessCommand = Track(new AsyncRelayCommand(RefreshReadinessAsync, () => !IsBusy, ReportFault));
        OpenForSelectionCommand = new AsyncRelayCommand(OpenForSelectionAsync, onError: ReportFault);

        _board.PropertyChanged += OnBoardPropertyChanged;
        _board.Items.CollectionChanged += OnBoardItemsChanged;
        _board.CardActionProviders.Add(this);
    }

    public IReadOnlyList<CheckerTierOption> TierOptions { get; }

    public IReadOnlyList<string> SnippetLanguages => SnippetLanguageOptions;

    public ObservableCollection<LinkedFolderItem> LinkedFolders { get; } = [];

    public ObservableCollection<DiffLine> ProposalDiff { get; } = [];

    /// <summary>The registered executors (each opens its own staged window with this packet; every step there is the user's).</summary>
    public ObservableCollection<CheckerExecutorEntry> ExecutorEntries { get; } = [];

    public bool HasExecutors => ExecutorEntries.Count > 0;

    public ICommand BuildPacketCommand { get; }
    public ICommand DraftGoalCommand { get; }
    public ICommand ExplainCommand { get; }
    public ICommand DiagnoseCommand { get; }
    public ICommand ValidateCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand AddResultCardCommand { get; }
    public ICommand CopyResultCommand { get; }
    public ICommand CopyClaudePromptCommand { get; }

    /// <summary>Opens agent P's staged writer (the first real <see cref="ICodeTaskExecutor"/>) with this packet.</summary>
    public ICommand WriteCodeCommand { get; }

    private ICodeTaskExecutor? WriteCodeExecutor => _executors?.Find(Maswadda.Application.StagedWriting.StagedWriterExecutor.ExecutorId);
    public ICommand WriteSnippetCommand { get; }
    public ICommand ApplyProposalCommand { get; }
    public ICommand CopyProposalCommand { get; }
    public ICommand DiscardProposalCommand { get; }
    public ICommand BuildProposalInSandboxCommand { get; }
    public ICommand RemoveFolderCommand { get; }
    public ICommand RefreshReadinessCommand { get; }

    /// <summary>Opens the panel on the selected cards and builds their packet.</summary>
    public ICommand OpenForSelectionCommand { get; }

    // ---------- Input ----------

    public string InputText
    {
        get => _inputText;
        set
        {
            if (SetProperty(ref _inputText, value ?? string.Empty))
            {
                MarkInputDirty();
            }
        }
    }

    public CheckerSourceMode SourceMode
    {
        get => _sourceMode;
        set
        {
            if (SetProperty(ref _sourceMode, value))
            {
                OnPropertyChanged(nameof(IsTextOnly));
                OnPropertyChanged(nameof(IsTextAndSelection));
                OnPropertyChanged(nameof(IsTextAndPad));
                MarkInputDirty();
            }
        }
    }

    public bool IsTextOnly
    {
        get => SourceMode == CheckerSourceMode.TextOnly;
        set
        {
            if (value)
            {
                SourceMode = CheckerSourceMode.TextOnly;
            }
        }
    }

    public bool IsTextAndSelection
    {
        get => SourceMode == CheckerSourceMode.TextAndSelection;
        set
        {
            if (value)
            {
                SourceMode = CheckerSourceMode.TextAndSelection;
            }
        }
    }

    public bool IsTextAndPad
    {
        get => SourceMode == CheckerSourceMode.TextAndPad;
        set
        {
            if (value)
            {
                SourceMode = CheckerSourceMode.TextAndPad;
            }
        }
    }

    public string SelectionLabel => $"Text + selected cards ({_selectedCardCount})";

    public string PadLabel => $"Text + all cards on the pad ({_padCardCount})";

    public string? TargetRepoFolder
    {
        get => _targetRepoFolder;
        set
        {
            if (SetProperty(ref _targetRepoFolder, value) && _packet is not null)
            {
                _packet = _packet with { TargetRepoFolder = value };
                RefreshPacketPreview();
            }
        }
    }

    public bool HasLinkedFolders => LinkedFolders.Count > 0;

    // ---------- Packet ----------

    public CodeTaskPacket? Packet => _packet;

    public bool HasPacket => _packet is not null;

    public string PacketPreview { get; private set; } = "No packet yet: press \"Build packet\" or pick a mode.";

    public string GoalText
    {
        get => _goalText;
        set
        {
            if (SetProperty(ref _goalText, value ?? string.Empty) && !_settingFields)
            {
                _goalEdited = _goalText.Trim().Length > 0;
            }
        }
    }

    public string CriteriaText
    {
        get => _criteriaText;
        set
        {
            if (SetProperty(ref _criteriaText, value ?? string.Empty) && !_settingFields)
            {
                _criteriaEdited = _criteriaText.Trim().Length > 0;
            }
        }
    }

    public string ConstraintsText
    {
        get => _constraintsText;
        set
        {
            if (SetProperty(ref _constraintsText, value ?? string.Empty) && !_settingFields)
            {
                _constraintsEdited = true;
            }
        }
    }

    public string GoalSourceLabel => _packet is null ? string.Empty : $"({CodeTaskMarkdown.SourceLabel(_packet.GoalSource)})";

    public string CriteriaSourceLabel => _packet is null ? string.Empty : $"({CodeTaskMarkdown.SourceLabel(_packet.CriteriaSource)})";

    // ---------- Tier and readiness ----------

    public CheckerTierOption SelectedTier
    {
        get => _selectedTier;
        set
        {
            if (value is not null && SetProperty(ref _selectedTier, value))
            {
                _ = RefreshReadinessAsync();
            }
        }
    }

    public string ReadinessText => _readiness?.StatusLine ?? "Checking which local model can run…";

    public bool CanRunModel => _readiness?.CanRun == true;

    public bool CannotRunModel => _readiness is not null && !_readiness.CanRun;

    public string WriteReadinessText => _writeReadiness?.StatusLine ?? "Checking the coder model…";

    public bool CanWriteCode => _writeReadiness?.CanRun == true;

    /// <summary>Tooltip for the model-backed buttons: what will run, or why it can't and what happens instead.</summary>
    public string ModeTooltipSuffix => CanRunModel
        ? $"Runs {_readiness!.ModelName} locally ({AiModelReadiness.TierLabel(_selectedTier.Tier)})."
        : $"Needs a model: {_readiness?.StatusLine ?? "checking which one can run…"}";

    public string ExplainTooltip => "Explain what the code does, step by step, with inputs, outputs and side effects. Never changes code. " + ModeTooltipSuffix;

    public string DiagnoseTooltip => "Find the likely cause of the error with file:line evidence and suggested fixes. Never changes code. " + ModeTooltipSuffix;

    public string ValidateTooltip => "Check the code against the task and each acceptance criterion: ✔ satisfied / ✖ not / ⚠ unsure, with line references. " + ModeTooltipSuffix;

    public string WriteSnippetTooltip => CanWriteCode
        ? $"Ask {_writeReadiness!.ModelName} for ONE function/snippet that does the task or fixes the code. You get a preview and diff first; nothing is written until you press Apply."
        : $"Can't write code: {WriteReadinessText}";

    public string DraftGoalTooltip => "Draft the goal and acceptance criteria with the tiny model (through the AI text assistant). Only missing or drafted fields are replaced.";

    // ---------- Running ----------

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

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public bool HasAnyInput =>
        InputText.Trim().Length > 0
        || (SourceMode == CheckerSourceMode.TextAndSelection && _selectedCardCount > 0)
        || (SourceMode == CheckerSourceMode.TextAndPad && _padCardCount > 0)
        || _packet is not null;

    // ---------- Result ----------

    public CheckerResult? Result => _result;

    public bool HasResult => _result is not null;

    public string ResultTitle => _result is null ? string.Empty : CodeTaskMarkdown.RenderResultTitle(_result);

    public string ResultText => _result is null ? string.Empty : CodeTaskMarkdown.RenderResultMarkdown(_result, _packet);

    public string? ConfidenceNote => _result?.ConfidenceNote;

    public bool HasConfidenceNote => !string.IsNullOrWhiteSpace(_result?.ConfidenceNote);

    public string? TierHint { get; private set; }

    public bool HasTierHint => !string.IsNullOrWhiteSpace(TierHint);

    // ---------- Output A ----------

    public string ClaudePrompt
    {
        get => _claudePrompt;
        private set
        {
            if (SetProperty(ref _claudePrompt, value))
            {
                OnPropertyChanged(nameof(HasClaudePrompt));
            }
        }
    }

    public bool HasClaudePrompt => ClaudePrompt.Length > 0;

    // ---------- Output B ----------

    public string SelectedSnippetLanguage
    {
        get => _selectedSnippetLanguage;
        set => SetProperty(ref _selectedSnippetLanguage, string.IsNullOrWhiteSpace(value) ? "auto" : value);
    }

    public SnippetProposal? Proposal => _proposal;

    public bool HasProposal => _proposal is not null;

    public string ProposalCode => _proposal?.Code ?? string.Empty;

    public string ProposalHeader => _proposal is null
        ? string.Empty
        : _proposal.IsFix
            ? $"{_proposal.Title} · {_proposal.Language} · +{_proposal.DiffStats.Added} / −{_proposal.DiffStats.Removed} lines vs {_proposal.OriginalLabel}"
            : $"{_proposal.Title} · {_proposal.Language} · new snippet ({_proposal.DiffStats.Added} lines)";

    public string ProposalSyntax => _proposal?.Syntax.Summary ?? string.Empty;

    public bool ProposalSyntaxValid => _proposal?.Syntax.IsValid == true;

    /// <summary>True when agent L's sandboxed validation runner is available (the button is hidden otherwise).</summary>
    public bool CanBuildInSandbox => _validationRunner is not null;

    public string ProposalBuildText
    {
        get => _proposalBuildText;
        private set
        {
            if (SetProperty(ref _proposalBuildText, value))
            {
                OnPropertyChanged(nameof(HasProposalBuild));
            }
        }
    }

    public bool HasProposalBuild => ProposalBuildText.Length > 0;

    public string ProposalModelNote => _proposal is null ? string.Empty : $"Proposed by {_proposal.ModelName} ({AiModelReadiness.TierLabel(_proposal.Tier)}). Review it: tiny models make mistakes.";

    // ---------- Public helpers ----------

    /// <summary>Adds a folder chosen in the folder picker as a linked (read-only) repo folder.</summary>
    public void AddLinkedFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || LinkedFolders.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        LinkedFolders.Add(new LinkedFolderItem(path, fromFolderCard: false));
        TargetRepoFolder ??= path;
        OnPropertyChanged(nameof(HasLinkedFolders));
        MarkInputDirty();
        StatusText = $"Linked {path} (read-only).";
    }

    /// <summary>The packet with the user's edits to goal, criteria, constraints and target repo applied.</summary>
    public CodeTaskPacket? CurrentPacket()
    {
        if (_packet is null)
        {
            return null;
        }

        CodeTaskPacket p = _packet;
        string goal = GoalText.Trim();
        if (!string.Equals(goal, p.Goal, StringComparison.Ordinal))
        {
            p = p with { Goal = goal, GoalSource = goal.Length == 0 ? PacketFieldSource.Missing : PacketFieldSource.EditedByUser };
        }

        IReadOnlyList<string> criteria = Lines(CriteriaText);
        if (!criteria.SequenceEqual(p.AcceptanceCriteria, StringComparer.Ordinal))
        {
            p = p with { AcceptanceCriteria = criteria, CriteriaSource = criteria.Count == 0 ? PacketFieldSource.Missing : PacketFieldSource.EditedByUser };
        }

        IReadOnlyList<string> constraints = Lines(ConstraintsText);
        if (!constraints.SequenceEqual(p.Constraints, StringComparer.Ordinal))
        {
            p = p with { Constraints = constraints };
        }

        if (!string.Equals(p.TargetRepoFolder, TargetRepoFolder, StringComparison.OrdinalIgnoreCase))
        {
            p = p with { TargetRepoFolder = TargetRepoFolder };
        }

        return p;
    }

    public void Dispose()
    {
        _board.PropertyChanged -= OnBoardPropertyChanged;
        _board.Items.CollectionChanged -= OnBoardItemsChanged;
        _board.CardActionProviders.Remove(this);
        _cts?.Cancel();
        _cts?.Dispose();
    }

    protected override void OnOpened()
    {
        RefreshBoardInputs();
        _ = RefreshReadinessAsync();
    }

    /// <summary>Escape: stops a running check first, then closes the panel. False when the panel is not open.</summary>
    public bool CloseOnEscape()
    {
        if (!IsOpen)
        {
            return false;
        }

        if (IsBusy)
        {
            CancelCommand.Execute(null);
        }
        else
        {
            Close();
        }

        return true;
    }

    // ---------- Actions ----------

    /// <summary>"Check…" on cards the checker can read. On a card of a selection it takes the whole selection.</summary>
    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(actions);
        IReadOnlyList<CanvasItemViewModel> cards = element.IsSelected ? _board.GetSelectedItems() : [element];
        if (!CheckerCardSources.ToSources(cards).Any(s => s.Kind == CodeTaskSourceKind.File || !string.IsNullOrWhiteSpace(s.Text)))
        {
            return;
        }

        actions.Add(
            CheckActionId,
            "Check…",
            new AsyncRelayCommand(() => CheckCardAsync(element), onError: ReportFault),
            ActionGroups.Code,
            88,
            ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            toolTip: "Open the Checker with this card, or all selected cards, to explain, diagnose or validate it");
    }

    /// <summary>The Checker's command palette entry (added through MainViewModel.CommandEntryProviders).</summary>
    public IEnumerable<QuickOpenEntry> CommandEntries() =>
    [
        new QuickOpenEntry(QuickOpenKind.Command, "CMD", "Open the Checker", "Explain, diagnose or validate code, errors and tasks", null, Open)
        {
            Group = QuickOpenViewModel.CommandsGroup
        }
    ];

    private async Task CheckCardAsync(CanvasItemViewModel card)
    {
        if (!card.IsSelected)
        {
            _board.SelectItem(card, additive: false);
        }

        await OpenForSelectionAsync();
    }

    private async Task OpenForSelectionAsync()
    {
        IsOpen = true;
        if (IsBusy)
        {
            _notifications.Publish("Checker", "A check is already running. Cancel it or wait, then choose Check… again.", ToastSeverity.Warning, NotificationCategory.Feature);
            return;
        }

        RefreshBoardInputs();
        if (_selectedCardCount > 0)
        {
            SourceMode = CheckerSourceMode.TextAndSelection;
            await BuildPacketAsync();
        }
    }

    private async Task BuildPacketAsync()
    {
        await RunBusyAsync("Building the task packet (reading linked files)…", async _ =>
        {
            await EnsurePacketAsync(force: true);
            StatusText = _packet is { IsEmpty: true }
                ? "The packet is empty: paste an error, a task or code, or choose cards."
                : $"Packet ready: {_packet!.Errors.Count} error(s), {_packet.CodeSourceCount} code source(s), {_packet.AcceptanceCriteria.Count} criteria.";
        });
    }

    private async Task DraftGoalAsync(CancellationToken commandToken)
    {
        await RunBusyAsync("Drafting the goal and criteria with the tiny model…", async ct =>
        {
            await EnsurePacketAsync(force: false);
            CodeTaskPacket packet = CurrentPacket()!;
            GoalDraftOutcome outcome = await Task.Run(() => _drafter.DraftWithModelAsync(packet, ct), ct);
            SetPacket(outcome.Packet, keepEdits: true);
            StatusText = outcome.Message;
        }, commandToken);
    }

    private async Task RunModeAsync(CheckerMode mode, CancellationToken commandToken)
    {
        string label = CheckerText.ModeLabel(mode);
        await RunBusyAsync($"{label}: {(CanRunModel ? $"running {_readiness!.ModelName} locally" : "checking which model can run")}…", async ct =>
        {
            await EnsurePacketAsync(force: false);
            CodeTaskPacket packet = CurrentPacket()!;
            if (packet.IsEmpty)
            {
                StatusText = "Nothing to check: paste an error, a task or code, or choose cards.";
                return;
            }

            AiModelTier tier = _selectedTier.Tier;
            AiModelTier suggested = _checker.SuggestTier(packet, mode);
            TierHint = suggested != tier && mode == CheckerMode.Validate
                ? "This packet spans several files: the Standard tier can run here and is recommended for multi-file validation."
                : null;
            OnPropertyChanged(nameof(TierHint));
            OnPropertyChanged(nameof(HasTierHint));

            AiResult<CheckerResult> result = await Task.Run(() => _checker.RunAsync(packet, mode, tier, ct), ct);
            SetResult(result.Value);
            StatusText = result.Value is { } answer
                ? $"{label} finished · {answer.EngineNote}"
                : $"{label} needs a model. {result.Message}";
        }, commandToken);
    }

    private async Task AddResultCardAsync()
    {
        if (_result is null || !_board.HasActiveBoard)
        {
            return;
        }

        CodeTaskPacket? packet = CurrentPacket();
        List<CanvasItemViewModel> sources = SourceCards(packet);
        Point at = PlacementRightOf(sources);
        CanvasItemViewModel? card;
        _placingCards = true;
        try
        {
            // Not selected: placing a result must not change the selection the packet was built from.
            card = await _board.CreateTextNoteWithContentAsync(
                at.X, at.Y, CodeTaskMarkdown.RenderResultTitle(_result), CodeTaskMarkdown.RenderResultMarkdown(_result, packet), select: false);
            if (card is null)
            {
                return;
            }

            foreach (CanvasItemViewModel source in sources)
            {
                await _board.AddConnectionAsync(source, card, CheckerText.ModeLabel(_result.Mode), ConnectionStyle.Dashed);
            }
        }
        finally
        {
            _placingCards = false;
            RefreshBoardInputs();
        }

        StatusText = sources.Count > 0
            ? $"Result card added and linked to {sources.Count} source card(s)."
            : "Result card added to the pad.";
    }

    private void CopyResult()
    {
        if (_result is null)
        {
            return;
        }

        _clipboard.SetText(CodeTaskMarkdown.RenderResultMarkdown(_result, CurrentPacket()));
        StatusText = "Result copied as Markdown.";
    }

    private async Task CopyClaudePromptAsync()
    {
        await RunBusyAsync("Preparing the Claude Code prompt…", async _ =>
        {
            await EnsurePacketAsync(force: false);
            CodeTaskPacket packet = CurrentPacket()!;
            // WAVE2-MERGE: route through B1's "Copy with format" Markdown formatter when it lands.
            ClaudePrompt = ClaudeCodePromptRenderer.Render(packet, _result);
            _clipboard.SetText(ClaudePrompt);
            StatusText = $"Claude Code prompt copied ({ClaudePrompt.Length:N0} characters). Paste it into Claude Code.";
            _notifications.Publish("Claude Code prompt copied", "Paste it into Claude Code.", ToastSeverity.Success, NotificationCategory.Feature);
        });
    }

    /// <summary>
    /// Opens an executor ("Write code for this task…", "Write &amp; run tests for this task…") with the packet, the last
    /// findings and the tier (the Checker's for the code writer; the executor's own default otherwise, e.g. Large for
    /// tests). It only opens a window; every step there is the user's.
    /// </summary>
    private async Task OpenExecutorAsync(string executorId)
    {
        ICodeTaskExecutor? executor = _executors?.Find(executorId);
        if (executor is null || _stagedWriter is null)
        {
            return;
        }

        await RunBusyAsync($"Preparing the task for \"{executor.DisplayName.TrimEnd('…')}\"…", async _ =>
        {
            await EnsurePacketAsync(force: false);
            CodeTaskPacket packet = CurrentPacket()!;
            CodeTaskExecutorAvailability availability = executor.GetAvailability(packet);
            if (!availability.IsAvailable)
            {
                StatusText = availability.Reason + (availability.Fix is null ? string.Empty : " " + availability.Fix);
                return;
            }

            AiModelTier? tier = executorId == Maswadda.Application.StagedWriting.StagedWriterExecutor.ExecutorId ? _selectedTier.Tier : null;
            _stagedWriter.TryOpen(new StagedWriting.StagedWriterRequest(packet, _result, tier, executorId));
            StatusText = $"Opened \"{executor.DisplayName.TrimEnd('…')}\" for this task: propose a plan there.";
        });
    }

    private async Task WriteSnippetAsync(CancellationToken commandToken)
    {
        await RunBusyAsync($"Writing a snippet with {_writeReadiness?.ModelName ?? "the coder model"}…", async ct =>
        {
            await EnsurePacketAsync(force: false);
            CodeTaskPacket packet = CurrentPacket()!;
            SnippetWriteOutcome outcome = await Task.Run(() => _writer.WriteAsync(packet, _result, _selectedTier.Tier, SelectedSnippetLanguage, ct), ct);
            SetProposal(outcome.Proposal);
            StatusText = outcome.Message;
        }, commandToken);
    }

    private async Task ApplyProposalAsync()
    {
        if (_proposal is null || !_board.HasActiveBoard)
        {
            return;
        }

        SnippetProposal proposal = _proposal;
        List<CanvasItemViewModel> sources = proposal.OriginalCardId is Guid id
            ? _board.Items.Where(i => i.Id == id).ToList()
            : SourceCards(CurrentPacket());
        Point at = PlacementRightOf(sources);
        CanvasItemViewModel? card;
        _placingCards = true;
        try
        {
            card = await _board.CreateElementAtAsync(
                CanvasItemType.Code,
                at.X,
                at.Y,
                title: proposal.Title,
                textContent: proposal.Code,
                codeLanguage: proposal.Language,
                fontFamily: "Consolas",
                enterEditMode: false);
            if (card is null)
            {
                return;
            }

            foreach (CanvasItemViewModel source in sources)
            {
                await _board.AddConnectionAsync(source, card, proposal.IsFix ? "Fix" : "Snippet", ConnectionStyle.Dashed);
            }
        }
        finally
        {
            _placingCards = false;
            RefreshBoardInputs();
        }

        SetProposal(null);
        StatusText = "Applied as a new Code card (the original is unchanged).";
    }

    private async Task BuildProposalInSandboxAsync(CancellationToken commandToken)
    {
        if (_proposal is null || _validationRunner is null)
        {
            return;
        }

        SnippetProposal proposal = _proposal;
        await RunBusyAsync($"Building the {proposal.Language} snippet in an isolated sandbox…", async ct =>
        {
            var progress = new Progress<ValidationProgress>(p =>
            {
                string? text = p.Stage ?? p.Line;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    BusyText = text.Length > 140 ? text[..140] + "…" : text;
                }
            });

            ValidationResult result = await _validationRunner.RunAsync(CodeTaskValidation.ForSnippet(proposal), progress, ct);
            string first = result.Failures.FirstOrDefault() is { } failure ? $" · first: {failure.Message}" : string.Empty;
            ProposalBuildText = ValidationReportFormatter.Headline(result) + first;
            StatusText = $"Sandbox build finished: {ValidationReportFormatter.Headline(result)}";
        }, commandToken);
    }

    private void CopyProposal()
    {
        if (_proposal is null)
        {
            return;
        }

        _clipboard.SetText(_proposal.Code);
        StatusText = "Snippet copied.";
    }

    private void DiscardProposal()
    {
        SetProposal(null);
        StatusText = "Snippet discarded.";
    }

    private void RemoveFolder(LinkedFolderItem? folder)
    {
        if (folder is null || !folder.IsRemovable)
        {
            return;
        }

        LinkedFolders.Remove(folder);
        if (string.Equals(TargetRepoFolder, folder.Path, StringComparison.OrdinalIgnoreCase))
        {
            TargetRepoFolder = LinkedFolders.FirstOrDefault()?.Path;
        }

        OnPropertyChanged(nameof(HasLinkedFolders));
        MarkInputDirty();
    }

    private void Cancel()
    {
        _cts?.Cancel();
        BusyText = "Cancelling…";
    }

    private async Task RefreshReadinessAsync()
    {
        AiModelTier tier = _selectedTier.Tier;
        (AiModelReadiness analyze, AiModelReadiness write) = await Task.Run(() =>
            (_checker.CheckReadiness(tier, CodeModelPurpose.Analyze), _checker.CheckReadiness(tier, CodeModelPurpose.WriteCode)));
        _readiness = analyze;
        _writeReadiness = write;
        OnPropertyChanged(nameof(ReadinessText));
        OnPropertyChanged(nameof(CanRunModel));
        OnPropertyChanged(nameof(CannotRunModel));
        OnPropertyChanged(nameof(WriteReadinessText));
        OnPropertyChanged(nameof(CanWriteCode));
        OnPropertyChanged(nameof(ModeTooltipSuffix));
        OnPropertyChanged(nameof(ExplainTooltip));
        OnPropertyChanged(nameof(DiagnoseTooltip));
        OnPropertyChanged(nameof(ValidateTooltip));
        OnPropertyChanged(nameof(WriteSnippetTooltip));
        RefreshCommands();
    }

    // ---------- Plumbing ----------

    private async Task RunBusyAsync(string text, Func<CancellationToken, Task> work, CancellationToken commandToken = default)
    {
        if (IsBusy)
        {
            return;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(commandToken);
        _cts = cts;
        BusyText = text;
        IsBusy = true;
        try
        {
            await work(cts.Token);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Cancelled.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Checker action failed.");
            StatusText = $"Failed: {ex.Message}";
            _notifications.Publish("Checker", ex.Message, ToastSeverity.Error, NotificationCategory.Feature);
        }
        finally
        {
            _cts = null;
            IsBusy = false;
            BusyText = string.Empty;
        }
    }

    private async Task EnsurePacketAsync(bool force)
    {
        if (!force && _packet is not null && !_inputDirty)
        {
            return;
        }

        RefreshBoardInputs();
        var sources = new List<CodeTaskSource>();
        if (InputText.Trim().Length > 0)
        {
            sources.Add(new CodeTaskSource(CodeTaskSourceKind.Text, InputText, "Pasted text"));
        }

        CodeTaskOrigin origin = CodeTaskOrigin.PastedText;
        if (SourceMode == CheckerSourceMode.TextAndSelection)
        {
            sources.AddRange(CheckerCardSources.ToSources(_board.GetSelectedItems()));
            origin = CodeTaskOrigin.SelectedCards;
        }
        else if (SourceMode == CheckerSourceMode.TextAndPad)
        {
            sources.AddRange(CheckerCardSources.ToSources(_board.Items).Take(CheckerCardSources.MaxPadCards));
            origin = CodeTaskOrigin.WholePad;
        }

        var request = new CodeTaskBuildRequest(
            sources,
            LinkedFolders.Select(f => f.Path).ToList(),
            origin,
            _board.ActiveBoard?.Title,
            TargetRepoFolder);
        CodeTaskPacket built = await Task.Run(() => _builder.Build(request));
        _inputDirty = false;
        SetPacket(built, keepEdits: true);
    }

    private void SetPacket(CodeTaskPacket packet, bool keepEdits)
    {
        CodeTaskPacket merged = packet;
        if (keepEdits)
        {
            if (_goalEdited)
            {
                merged = merged with { Goal = GoalText.Trim(), GoalSource = PacketFieldSource.EditedByUser };
            }

            if (_criteriaEdited)
            {
                merged = merged with { AcceptanceCriteria = Lines(CriteriaText), CriteriaSource = PacketFieldSource.EditedByUser };
            }

            if (_constraintsEdited)
            {
                merged = merged with { Constraints = Lines(ConstraintsText) };
            }
        }

        _packet = merged;
        _settingFields = true;
        try
        {
            GoalText = merged.Goal;
            CriteriaText = string.Join(Environment.NewLine, merged.AcceptanceCriteria);
            ConstraintsText = string.Join(Environment.NewLine, merged.Constraints);
        }
        finally
        {
            _settingFields = false;
        }

        if (merged.TargetRepoFolder is not null && !string.Equals(_targetRepoFolder, merged.TargetRepoFolder, StringComparison.OrdinalIgnoreCase))
        {
            _targetRepoFolder = merged.TargetRepoFolder;
            OnPropertyChanged(nameof(TargetRepoFolder));
        }

        OnPropertyChanged(nameof(Packet));
        OnPropertyChanged(nameof(HasPacket));
        OnPropertyChanged(nameof(GoalSourceLabel));
        OnPropertyChanged(nameof(CriteriaSourceLabel));
        RefreshPacketPreview();
        RefreshCommands();
    }

    private void RefreshPacketPreview()
    {
        PacketPreview = _packet is null ? "No packet yet." : CodeTaskMarkdown.RenderPacketPreview(_packet);
        OnPropertyChanged(nameof(PacketPreview));
    }

    private void SetResult(CheckerResult? result)
    {
        _result = result;
        OnPropertyChanged(nameof(Result));
        OnPropertyChanged(nameof(HasResult));
        OnPropertyChanged(nameof(ResultTitle));
        OnPropertyChanged(nameof(ResultText));
        OnPropertyChanged(nameof(ConfidenceNote));
        OnPropertyChanged(nameof(HasConfidenceNote));
        RefreshCommands();
    }

    private void SetProposal(SnippetProposal? proposal)
    {
        _proposal = proposal;
        ProposalBuildText = string.Empty;
        ProposalDiff.Clear();
        if (proposal is not null)
        {
            foreach (DiffLine line in proposal.Diff)
            {
                ProposalDiff.Add(line);
            }
        }

        OnPropertyChanged(nameof(Proposal));
        OnPropertyChanged(nameof(HasProposal));
        OnPropertyChanged(nameof(ProposalCode));
        OnPropertyChanged(nameof(ProposalHeader));
        OnPropertyChanged(nameof(ProposalSyntax));
        OnPropertyChanged(nameof(ProposalSyntaxValid));
        OnPropertyChanged(nameof(ProposalModelNote));
        RefreshCommands();
    }

    private void MarkInputDirty()
    {
        _inputDirty = true;
        RefreshCommands();
    }

    private void RefreshBoardInputs()
    {
        int selected = _board.GetSelectedItems().Count;
        int pad = _board.Items.Count;
        if (selected != _selectedCardCount || pad != _padCardCount)
        {
            _selectedCardCount = selected;
            _padCardCount = pad;
            OnPropertyChanged(nameof(SelectionLabel));
            OnPropertyChanged(nameof(PadLabel));
        }

        // The pad's project folder and its Folder shortcut cards are the linked repo folders; folders added here are kept.
        IReadOnlyList<string> cardFolders = CheckerCardSources.FolderShortcutPaths(_board.Items);
        string? padFolder = ProjectFolderOrder.PadFolder(_board) is { } linked && !cardFolders.Contains(linked, StringComparer.OrdinalIgnoreCase) ? linked : null;
        bool changed = false;
        foreach (LinkedFolderItem stale in LinkedFolders.Where(f =>
            (f.FromFolderCard && !cardFolders.Contains(f.Path, StringComparer.OrdinalIgnoreCase))
            || (f.FromPad && !string.Equals(f.Path, padFolder, StringComparison.OrdinalIgnoreCase))).ToList())
        {
            LinkedFolders.Remove(stale);
            changed = true;
        }

        if (padFolder is not null && !LinkedFolders.Any(l => string.Equals(l.Path, padFolder, StringComparison.OrdinalIgnoreCase)))
        {
            LinkedFolders.Insert(0, new LinkedFolderItem(padFolder, fromFolderCard: false, fromPad: true));
            changed = true;
        }

        foreach (string folder in cardFolders.Where(f => !LinkedFolders.Any(l => string.Equals(l.Path, f, StringComparison.OrdinalIgnoreCase))))
        {
            LinkedFolders.Insert(LinkedFolders.Count(l => !l.IsRemovable), new LinkedFolderItem(folder, fromFolderCard: true));
            changed = true;
        }

        if (changed)
        {
            OnPropertyChanged(nameof(HasLinkedFolders));
            _inputDirty = true;
        }

        // The target follows the shared order until the user picks another one.
        IEnumerable<CanvasItemViewModel> sources = SourceMode == CheckerSourceMode.TextAndSelection ? _board.GetSelectedItems() : [];
        string? byOrder = ProjectFolderOrder.For(_board, sources).FirstOrDefault() ?? LinkedFolders.FirstOrDefault()?.Path;
        bool untouched = TargetRepoFolder is null
            || string.Equals(TargetRepoFolder, _defaultTarget, StringComparison.OrdinalIgnoreCase)
            || !LinkedFolders.Any(f => string.Equals(f.Path, TargetRepoFolder, StringComparison.OrdinalIgnoreCase));
        _defaultTarget = byOrder;
        if (untouched && !string.Equals(TargetRepoFolder, byOrder, StringComparison.OrdinalIgnoreCase))
        {
            TargetRepoFolder = byOrder;
            _inputDirty = true;
        }

        RefreshCommands();
    }

    private List<CanvasItemViewModel> SourceCards(CodeTaskPacket? packet) =>
        packet is null ? [] : _board.Items.Where(i => packet.SourceCardIds.Contains(i.Id)).Take(12).ToList();

    private Point PlacementRightOf(IReadOnlyList<CanvasItemViewModel> sources)
    {
        if (sources.Count == 0)
        {
            return _board.GetViewportCenterWorld();
        }

        double right = sources.Max(s => s.X + s.Width);
        double top = sources.Min(s => s.Y);
        return new Point(right + 60, top);
    }

    private void OnBoardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!IsOpen || _placingCards)
        {
            return;
        }

        if (e.PropertyName is nameof(BoardViewModel.HasSelection) or nameof(BoardViewModel.ActiveBoard) or nameof(BoardViewModel.ProjectFolder))
        {
            RefreshBoardInputs();
            if (SourceMode != CheckerSourceMode.TextOnly)
            {
                _inputDirty = true;
            }
        }
    }

    private void OnBoardItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (IsOpen && !_placingCards)
        {
            RefreshBoardInputs();
        }
    }

    private T Track<T>(T command) where T : INotifyCanExecute
    {
        _commands.Add(command);
        return command;
    }

    private void RefreshCommands()
    {
        foreach (INotifyCanExecute command in _commands)
        {
            command.NotifyCanExecuteChanged();
        }
    }

    private void ReportFault(Exception ex)
    {
        _logger.LogError(ex, "Checker command failed.");
        _notifications.ReportCrash("Checker", ex);
    }

    private static IReadOnlyList<string> Lines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
            .Select(l => l.Trim().TrimStart('-', '*', '•').Trim())
            .Where(l => l.Length > 0)
            .ToList();
}
