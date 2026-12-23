using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Maswadda.Application.Arena;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services.Extras;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.ViewModels;

/// <summary>A model offered in the arena: tick it to include it; disabled ones explain why in their tooltip.</summary>
public sealed class ArenaCandidateRow : ObservableObject
{
    private bool _isChecked;
    private bool _isBound;

    public ArenaCandidateRow(ArenaCandidate candidate, bool isChecked, bool isBound)
    {
        Candidate = candidate;
        _isChecked = candidate.IsEnabled && isChecked;
        _isBound = isBound;
    }

    public event EventHandler? CheckedChanged;

    public ArenaCandidate Candidate { get; }
    public string Id => Candidate.Model.Id;
    public string Name => Candidate.Model.Name;
    public bool IsEnabled => Candidate.IsEnabled;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value && IsEnabled))
            {
                CheckedChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public bool IsBound
    {
        get => _isBound;
        set
        {
            if (SetProperty(ref _isBound, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(Tooltip));
            }
        }
    }

    public string Detail
    {
        get
        {
            ArenaModelInfo m = Candidate.Model;
            var parts = new List<string>();
            if (m.ParameterCount is { } p && p > 0)
            {
                parts.Add(ModelFitRules.FormatCount(p));
            }

            if (m.WeightBytes > 0)
            {
                parts.Add(ModelFitRules.FormatBytes(m.WeightBytes) + (m.IsGguf ? " GGUF" : string.Empty));
            }

            if (m.EstimatedBytes > 0)
            {
                parts.Add($"needs ~{ModelFitRules.FormatBytes(m.EstimatedBytes)}");
            }

            parts.Add(Candidate.RequiredTier.ToString());
            return string.Join(" · ", parts);
        }
    }

    public string StatusText => IsEnabled ? (IsBound ? "In use" : "Can run") : Candidate.Model.FitVerdict == ModelFitVerdict.TooBig ? "Too big" : "Above tier";

    public string Tooltip => IsEnabled
        ? $"{Candidate.Model.Name}: {Candidate.Model.FitReason}{(IsBound ? " This is the model in use for its features now." : string.Empty)}"
        : Candidate.DisabledReason ?? "Can't run here.";
}

/// <summary>One input of the run, listed before running.</summary>
public sealed class ArenaInputRow
{
    public ArenaInputRow(ArenaInput input) => Input = input;

    public ArenaInput Input { get; }
    public string Title => Input.Title;
    public string Preview => Shorten(Input.Text, 140);
    public string ReferenceText => Input.HasReference ? $"Reference: {Input.ReferenceTitle ?? "linked card"}" : "No reference (vote only)";
    public bool HasReference => Input.HasReference;

    internal static string Shorten(string? text, int max)
    {
        string flat = (text ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
        return flat.Length <= max ? flat : flat[..max].TrimEnd() + "…";
    }
}

/// <summary>One model's output for one input in the side-by-side view.</summary>
public sealed class ArenaResultCell
{
    public required string ModelName { get; init; }
    public required string Output { get; init; }
    public required string MetricsText { get; init; }
    public required string PerformanceText { get; init; }
    public bool HasError { get; init; }
    public bool IsBest { get; init; }
}

/// <summary>One input with every model's output side by side.</summary>
public sealed class ArenaResultInputRow
{
    public required string Title { get; init; }
    public required string InputText { get; init; }
    public string? Reference { get; init; }
    public bool HasReference => !string.IsNullOrWhiteSpace(Reference);
    public required IReadOnlyList<ArenaResultCell> Cells { get; init; }
    public int Columns => Math.Max(1, Cells.Count);
}

/// <summary>A model's totals for the current run, with its "Use this model" button.</summary>
public sealed class ArenaModelSummaryRow : ObservableObject
{
    private bool _isBound;

    public required string ModelId { get; init; }
    public required string ModelName { get; init; }
    public required string Device { get; init; }
    public required string MetricsText { get; init; }
    public required string PerformanceText { get; init; }
    public required string VotesText { get; init; }
    public bool IsBest { get; init; }

    public bool IsBound
    {
        get => _isBound;
        set
        {
            if (SetProperty(ref _isBound, value))
            {
                OnPropertyChanged(nameof(UseLabel));
            }
        }
    }

    public string UseLabel => IsBound ? "✓ In use" : "Use this model";
}

/// <summary>A leaderboard row as shown.</summary>
public sealed class ArenaLeaderboardRowViewModel : ObservableObject
{
    private bool _isBound;

    public required ArenaLeaderboardRow Row { get; init; }
    public required string MetricsText { get; init; }
    public required string TrendText { get; init; }
    public required string HistoryText { get; init; }
    public int Rank => Row.Rank;
    public string ModelId => Row.ModelId;
    public string ModelName => Row.ModelName;
    public string RunsText => $"{Row.Runs} run{(Row.Runs == 1 ? "" : "s")}, {Row.Answers} answers{(Row.Failures > 0 ? $", {Row.Failures} failed" : string.Empty)}";
    public string WinRateText => Row.WinRate is { } r ? $"{r.ToString("P0", CultureInfo.InvariantCulture)} ({Row.Wins}-{Row.Losses}-{Row.Ties})" : "no votes";
    public string SpeedText => (Row.MeanLatencyMs is { } ms ? ArenaMarkdownExporter.FormatMs(ms) : "—")
                               + (Row.MeanTokensPerSecond is { } tps ? $" · {tps.ToString("0.0", CultureInfo.InvariantCulture)} tok/s" : string.Empty)
                               + (Row.PeakMemoryBytes is { } peak ? $" · peak {ModelFitRules.FormatBytes(peak)}" : string.Empty);
    public string LastRunText => Row.LastRun.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public bool IsBound
    {
        get => _isBound;
        set
        {
            if (SetProperty(ref _isBound, value))
            {
                OnPropertyChanged(nameof(UseLabel));
            }
        }
    }

    public string UseLabel => IsBound ? "✓ In use" : "Use this model";
}

/// <summary>
/// The local model arena window (L4.10): pick a task, the models (gated by tier and the can-run check) and inputs from the
/// board's cards; run them with identical settings; compare outputs side by side, vote blind, read the automatic scores
/// and the per-task leaderboard; export Markdown; and make the winner the model in use.
/// </summary>
public sealed class ModelArenaViewModel : ObservableObject
{
    private readonly ModelArenaService _arena;
    private readonly ArenaModelBinding _binding;
    private readonly ISettingsService _settings;
    private readonly BoardViewModel _board;
    private readonly INotificationCenter _notifications;
    private readonly IClipboardPort _clipboard;
    private readonly IDateTimeProvider _clock;
    private readonly IUiDeliveryBus _deliveryBus;
    private readonly ILogger<ModelArenaViewModel> _logger;
    private readonly Action? _openSettings;

    private ArenaTaskInfo _selectedTask = ArenaTaskCatalog.All[0];
    private AiModelTier _selectedTier;
    private string _selectedPreset = ModelArenaService.ChatPresets[0].Name;
    private string _instruction = ModelArenaService.ChatPresets[0].Instruction;
    private int _maxTokens = 256;
    private double _temperature;
    private int _fimHeldOutLines = 1;
    private bool _allowParallel;
    private string _parallelHint = string.Empty;
    private string _scheduleSummary = string.Empty;
    private string _candidatesStatus = "Open the arena to list your local models.";
    private string _inputsStatus = "No inputs yet.";
    private string _inputNotes = string.Empty;
    private bool _isRunning;
    private double _progressPercent;
    private string _progressText = string.Empty;
    private int _selectedTabIndex;
    private ArenaRunRecord? _currentRun;
    private ArenaBlindVoteSession? _session;
    private ArenaTaskInfo _leaderboardTask = ArenaTaskCatalog.All[0];
    private string _leaderboardStatus = string.Empty;
    private IReadOnlyList<ArenaRunRecord> _storedRuns = [];
    private CancellationTokenSource? _runCts;
    private bool _useWholeBoard;
    private int _refreshVersion;

    public ModelArenaViewModel(
        ModelArenaService arena,
        ArenaModelBinding binding,
        ISettingsService settings,
        BoardViewModel board,
        INotificationCenter notifications,
        IClipboardPort clipboard,
        IDateTimeProvider clock,
        IUiDeliveryBus deliveryBus,
        ILogger<ModelArenaViewModel> logger,
        Action? openSettings = null)
    {
        _arena = arena ?? throw new ArgumentNullException(nameof(arena));
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _board = board ?? throw new ArgumentNullException(nameof(board));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _deliveryBus = deliveryBus ?? throw new ArgumentNullException(nameof(deliveryBus));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _openSettings = openSettings;
        _selectedTier = settings.Current.ModelTier;

        RunCommand = new AsyncRelayCommand(RunAsync, CanRun, ReportFault);
        CancelCommand = new RelayCommand(() => _runCts?.Cancel(), () => IsRunning, ReportFault);
        UseSelectionCommand = new RelayCommand(() => { _useWholeBoard = false; RebuildInputs(); }, onError: ReportFault);
        UseWholeBoardCommand = new RelayCommand(() => { _useWholeBoard = true; RebuildInputs(); }, onError: ReportFault);
        RemoveInputCommand = new RelayCommand<ArenaInputRow>(RemoveInput, onError: ReportFault);
        RefreshModelsCommand = new AsyncRelayCommand(RefreshCandidatesAsync, onError: ReportFault);
        VoteLeftCommand = new AsyncRelayCommand(() => VoteAsync(ArenaVoteChoice.Left), () => CanVote, ReportFault);
        VoteRightCommand = new AsyncRelayCommand(() => VoteAsync(ArenaVoteChoice.Right), () => CanVote, ReportFault);
        VoteTieCommand = new AsyncRelayCommand(() => VoteAsync(ArenaVoteChoice.Tie), () => CanVote, ReportFault);
        VoteBothBadCommand = new AsyncRelayCommand(() => VoteAsync(ArenaVoteChoice.BothBad), () => CanVote, ReportFault);
        NextMatchupCommand = new RelayCommand(NextMatchup, () => _session is { } s && s.Matchups.Count > 1 && !s.IsComplete, ReportFault);
        UseModelCommand = new AsyncRelayCommand<string>(UseModelAsync, id => !string.IsNullOrWhiteSpace(id), ReportFault);
        CopyMarkdownCommand = new RelayCommand(CopyMarkdown, () => CurrentRun is not null, ReportFault);
        DropMarkdownCardCommand = new AsyncRelayCommand(DropMarkdownCardAsync, () => CurrentRun is not null && _board.HasActiveBoard, ReportFault);
        CopyLeaderboardCommand = new RelayCommand(CopyLeaderboard, () => LeaderboardRows.Count > 0, ReportFault);
        OpenSettingsCommand = new RelayCommand(() => _openSettings?.Invoke(), () => _openSettings is not null, ReportFault);

        _settings.SettingsChanged += OnSettingsChanged;
    }

    public IReadOnlyList<ArenaTaskInfo> Tasks => ArenaTaskCatalog.All;
    public IReadOnlyList<AiModelTier> Tiers { get; } = Enum.GetValues<AiModelTier>();
    public IReadOnlyList<string> PresetNames { get; } = [.. ModelArenaService.ChatPresets.Select(p => p.Name)];

    public ObservableCollection<ArenaCandidateRow> Candidates { get; } = [];
    public ObservableCollection<ArenaInputRow> Inputs { get; } = [];
    public ObservableCollection<ArenaResultInputRow> ResultInputs { get; } = [];
    public ObservableCollection<ArenaModelSummaryRow> RunSummary { get; } = [];
    public ObservableCollection<ArenaLeaderboardRowViewModel> LeaderboardRows { get; } = [];

    public ICommand RunCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand UseSelectionCommand { get; }
    public ICommand UseWholeBoardCommand { get; }
    public ICommand RemoveInputCommand { get; }
    public ICommand RefreshModelsCommand { get; }
    public ICommand VoteLeftCommand { get; }
    public ICommand VoteRightCommand { get; }
    public ICommand VoteTieCommand { get; }
    public ICommand VoteBothBadCommand { get; }
    public ICommand NextMatchupCommand { get; }
    public ICommand UseModelCommand { get; }
    public ICommand CopyMarkdownCommand { get; }
    public ICommand DropMarkdownCardCommand { get; }
    public ICommand CopyLeaderboardCommand { get; }
    public ICommand OpenSettingsCommand { get; }

    public bool IsAiDisabled => !_settings.Current.EnableAiFeatures;

    public ArenaTaskInfo SelectedTask
    {
        get => _selectedTask;
        set
        {
            if (value is null || !SetProperty(ref _selectedTask, value))
            {
                return;
            }

            OnPropertyChanged(nameof(IsChatTask));
            OnPropertyChanged(nameof(IsFimTask));
            OnPropertyChanged(nameof(TaskHint));
            OnPropertyChanged(nameof(MetricsHint));
            LeaderboardTask = value;
            RebuildInputs();
            _ = RefreshCandidatesAsync();
        }
    }

    public string TaskHint => SelectedTask.CardHint;

    public string MetricsHint => SelectedTask.Metrics.Count == 0
        ? "Scored by your blind votes (and word F1 against a linked reference card)."
        : "Scored by " + string.Join(", ", SelectedTask.Metrics.Select(m => $"{m.Label} {m.Arrow}")) + " against each input's reference.";

    public bool IsChatTask => SelectedTask.Kind == ArenaTaskKind.Chat;
    public bool IsFimTask => SelectedTask.Kind == ArenaTaskKind.FillInMiddle;

    public AiModelTier SelectedTier
    {
        get => _selectedTier;
        set
        {
            if (!SetProperty(ref _selectedTier, value))
            {
                return;
            }

            if (_settings.Current.ModelTier != value)
            {
                _ = SaveTierAsync(value);
            }

            RegateCandidates();
        }
    }

    public string SelectedPreset
    {
        get => _selectedPreset;
        set
        {
            if (value is null || !SetProperty(ref _selectedPreset, value))
            {
                return;
            }

            string preset = ModelArenaService.ChatPresets.FirstOrDefault(p => p.Name == value).Instruction ?? string.Empty;
            if (!string.IsNullOrEmpty(preset))
            {
                Instruction = preset;
            }
        }
    }

    public string Instruction
    {
        get => _instruction;
        set => SetProperty(ref _instruction, value ?? string.Empty);
    }

    public int MaxTokens
    {
        get => _maxTokens;
        set => SetProperty(ref _maxTokens, Math.Clamp(value, 8, 4096));
    }

    public double Temperature
    {
        get => _temperature;
        set => SetProperty(ref _temperature, Math.Clamp(Math.Round(value, 2), 0, 2));
    }

    public int FimHeldOutLines
    {
        get => _fimHeldOutLines;
        set
        {
            if (SetProperty(ref _fimHeldOutLines, Math.Clamp(value, 1, 10)))
            {
                RebuildInputs();
            }
        }
    }

    public bool AllowParallel
    {
        get => _allowParallel;
        set
        {
            if (SetProperty(ref _allowParallel, value))
            {
                UpdateSchedule();
            }
        }
    }

    public string ParallelHint
    {
        get => _parallelHint;
        private set => SetProperty(ref _parallelHint, value);
    }

    public string ScheduleSummary
    {
        get => _scheduleSummary;
        private set => SetProperty(ref _scheduleSummary, value);
    }

    public string CandidatesStatus
    {
        get => _candidatesStatus;
        private set => SetProperty(ref _candidatesStatus, value);
    }

    public string InputsStatus
    {
        get => _inputsStatus;
        private set => SetProperty(ref _inputsStatus, value);
    }

    public string InputNotes
    {
        get => _inputNotes;
        private set => SetProperty(ref _inputNotes, value);
    }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                NotifyCommands(RunCommand, CancelCommand);
            }
        }
    }

    public double ProgressPercent
    {
        get => _progressPercent;
        private set => SetProperty(ref _progressPercent, value);
    }

    public string ProgressText
    {
        get => _progressText;
        private set => SetProperty(ref _progressText, value);
    }

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set => SetProperty(ref _selectedTabIndex, value);
    }

    public string RunDisabledReason
    {
        get
        {
            if (IsAiDisabled)
            {
                return "Turn on AI features in Settings → AI & Models first.";
            }

            if (IsRunning)
            {
                return "A run is in progress.";
            }

            int picked = Candidates.Count(c => c.IsChecked);
            if (picked < 2)
            {
                return Candidates.Count(c => c.IsEnabled) < 2
                    ? "At least two models that can run here are needed (see the model list)."
                    : "Tick at least two models to compare.";
            }

            return Inputs.Count == 0 ? "Choose cards for the inputs first." : $"Run {picked} models on {Inputs.Count} input{(Inputs.Count == 1 ? "" : "s")} with identical settings.";
        }
    }

    public ArenaRunRecord? CurrentRun
    {
        get => _currentRun;
        private set
        {
            if (SetProperty(ref _currentRun, value))
            {
                OnPropertyChanged(nameof(HasResults));
                OnPropertyChanged(nameof(ResultsTitle));
                NotifyCommands(CopyMarkdownCommand, DropMarkdownCardCommand);
            }
        }
    }

    public bool HasResults => CurrentRun is not null;

    public string ResultsTitle => CurrentRun is { } run
        ? $"{ArenaTaskCatalog.Get(run.Task).DisplayName} · {run.Models.Count} models × {run.Inputs.Count} inputs · {run.ScheduleSummary}{(run.WasCancelled ? " (cancelled part-way)" : string.Empty)}"
        : "Run the arena to see outputs side by side.";

    // ---- blind vote ----

    public bool HasMatchup => _session?.Current is not null;
    public bool CanVote => _session?.Current is { IsRevealed: false };
    public bool IsRevealed => _session?.Current is { IsRevealed: true };
    public string BlindProgressText => _session is null
        ? "Run the arena first; then vote here without seeing which model wrote which answer."
        : _session.Matchups.Count == 0
            ? "Nothing to vote on: a vote needs two models that both answered the same input."
            : $"Matchup {_session.CurrentIndex + 1} of {_session.Matchups.Count} · {_session.VotedCount} voted{(_session.IsComplete ? " · all done" : string.Empty)}";
    public string BlindInputTitle => _session?.Current?.Input.Title ?? string.Empty;
    public string BlindInputText => ArenaInputRow.Shorten(_session?.Current?.Input.Text, 600);
    public string? BlindReference => _session?.Current?.Input.Reference;
    public string BlindLeftText => _session?.Current?.Left.Text ?? string.Empty;
    public string BlindRightText => _session?.Current?.Right.Text ?? string.Empty;
    public string BlindLeftName => _session?.Current is { IsRevealed: true } m ? $"A · {_session.Run.ModelName(m.Left.ModelId)}" : "Model A";
    public string BlindRightName => _session?.Current is { IsRevealed: true } m ? $"B · {_session.Run.ModelName(m.Right.ModelId)}" : "Model B";
    public string BlindVerdictText => _session?.Current?.Vote is { } vote
        ? vote.Choice switch
        {
            ArenaVoteChoice.Left => $"You preferred {_session.Run.ModelName(vote.LeftModelId)}.",
            ArenaVoteChoice.Right => $"You preferred {_session.Run.ModelName(vote.RightModelId)}.",
            ArenaVoteChoice.Tie => "You called it a tie.",
            _ => "You marked both as bad."
        }
        : string.Empty;

    public string BlindTallyText
    {
        get
        {
            if (_session is null || _session.Votes.Count == 0)
            {
                return string.Empty;
            }

            return string.Join("   ", _session.Run.Models.Select(m =>
            {
                (int w, int l, int t) = ArenaBlindVoteSession.Tally(_session.Votes, m.Id);
                return $"{m.Name}: {w}-{l}-{t}";
            }));
        }
    }

    // ---- leaderboard ----

    public ArenaTaskInfo LeaderboardTask
    {
        get => _leaderboardTask;
        set
        {
            if (value is not null && SetProperty(ref _leaderboardTask, value))
            {
                RebuildLeaderboard();
            }
        }
    }

    public string LeaderboardStatus
    {
        get => _leaderboardStatus;
        private set => SetProperty(ref _leaderboardStatus, value);
    }

    /// <summary>Called when the window opens (or is brought back): lists models, reads the selection, loads the history.</summary>
    public async Task OnOpenedAsync(ArenaTaskKind? task = null)
    {
        try
        {
            OnPropertyChanged(nameof(IsAiDisabled));
            _useWholeBoard = false;
            if (task is { } kind && kind != SelectedTask.Kind)
            {
                SelectedTask = ArenaTaskCatalog.Get(kind);
            }
            else
            {
                RebuildInputs();
                await RefreshCandidatesAsync();
            }

            await LoadHistoryAsync();
        }
        catch (Exception ex)
        {
            ReportFault(ex);
        }
    }

    /// <summary>Lists the installed models for the task and gates them by the tier and the can-run check.</summary>
    public async Task RefreshCandidatesAsync()
    {
        int version = Interlocked.Increment(ref _refreshVersion);
        ArenaTaskKind task = SelectedTask.Kind;
        CandidatesStatus = "Looking for local models…";
        AiResult<IReadOnlyList<ArenaCandidate>> result;
        try
        {
            result = await _arena.GetCandidatesAsync(task, SelectedTier);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Listing arena models failed.");
            result = AiResult<IReadOnlyList<ArenaCandidate>>.Fail($"Local models could not be listed: {ex.Message}");
        }

        if (version != Volatile.Read(ref _refreshVersion))
        {
            return;
        }

        HashSet<string> previouslyChecked = [.. Candidates.Where(c => c.IsChecked).Select(c => c.Id)];
        foreach (ArenaCandidateRow row in Candidates)
        {
            row.CheckedChanged -= OnCandidateCheckedChanged;
        }

        Candidates.Clear();
        if (!result.IsSuccess)
        {
            CandidatesStatus = result.Message ?? "Local models could not be listed.";
            AfterCandidatesChanged();
            return;
        }

        IReadOnlyList<ArenaCandidate> candidates = result.Value!;
        // A new task (or the first listing) ticks the first two runnable models; a refresh keeps the user's ticks.
        bool firstListing = !candidates.Any(c => previouslyChecked.Contains(c.Model.Id));
        int autoChecked = 0;
        foreach (ArenaCandidate candidate in candidates)
        {
            bool check = firstListing ? candidate.IsEnabled && autoChecked < 2 : previouslyChecked.Contains(candidate.Model.Id);
            if (check && candidate.IsEnabled)
            {
                autoChecked++;
            }

            var row = new ArenaCandidateRow(candidate, check, _binding.IsBound(task, candidate.Model.Id));
            row.CheckedChanged += OnCandidateCheckedChanged;
            Candidates.Add(row);
        }

        int enabled = candidates.Count(c => c.IsEnabled);
        CandidatesStatus = candidates.Count switch
        {
            0 => $"No {SelectedTask.SlotLabel.ToLowerInvariant()} is installed. Download one in Settings → AI & Models (for example {SuggestedDownload(task)}).",
            1 => $"Only one {SelectedTask.SlotLabel.ToLowerInvariant()} is installed; install a second to compare (for example {SuggestedDownload(task)}).",
            _ when enabled < 2 => $"{enabled} of {candidates.Count} models can run at the {SelectedTier} tier on this machine. Hover a disabled model for why and how to enable it.",
            _ => $"{enabled} of {candidates.Count} models can run at the {SelectedTier} tier on this machine."
        };
        AfterCandidatesChanged();
    }

    private static string SuggestedDownload(ArenaTaskKind task) => task switch
    {
        ArenaTaskKind.Transcription => "whisper-tiny, about 150 MB, or whisper-base, about 290 MB",
        ArenaTaskKind.FillInMiddle => "Qwen2.5-Coder-0.5B, about 1 GB",
        ArenaTaskKind.Ocr => "a small vision-language model such as SmolVLM-256M, about 500 MB",
        _ => "Qwen3-0.6B, about 1.5 GB"
    };

    private void RegateCandidates()
    {
        // The tier changed: evaluate the same models again.
        _ = RefreshCandidatesAsync();
    }

    private void OnCandidateCheckedChanged(object? sender, EventArgs e) => AfterCandidatesChanged();

    private void AfterCandidatesChanged()
    {
        UpdateSchedule();
        OnPropertyChanged(nameof(RunDisabledReason));
        NotifyCommands(RunCommand);
    }

    private void UpdateSchedule()
    {
        List<ArenaCandidate> picked = [.. Candidates.Where(c => c.IsChecked).Select(c => c.Candidate)];
        if (picked.Count < 2)
        {
            ParallelHint = "Models run one after another by default so only one is in memory at a time.";
            ScheduleSummary = string.Empty;
            return;
        }

        List<ArenaScheduleItem> items = [.. picked.Select(c => new ArenaScheduleItem(c.Model.Id, c.Model.EstimatedBytes))];
        long budget = picked.Where(c => c.Model.BudgetBytes > 0).Select(c => c.Model.BudgetBytes).DefaultIfEmpty(0).Min();
        (bool can, string reason) = ArenaScheduler.CanRunTogether(items, budget);
        ParallelHint = can
            ? $"These models fit in memory together ({reason}), so they can run side by side."
            : $"Runs stay sequential: {reason}";
        ScheduleSummary = ModelArenaService.PlanSchedule(picked, AllowParallel).Summary;
    }

    private void RebuildInputs()
    {
        IReadOnlyList<CanvasItemViewModel> selected = _board.GetSelectedItems();
        bool whole = _useWholeBoard || selected.Count == 0;
        IReadOnlyList<CanvasItemViewModel> chosen = whole ? [.. _board.Items] : selected;
        List<ArenaCard> board = [.. _board.Items.Select(ToCard)];
        List<ArenaLink> links = [.. _board.Connections.Select(c => new ArenaLink(c.Model.SourceItemId, c.Model.TargetItemId, c.Model.Label))];
        ArenaInputSet set = ArenaInputBuilder.Build(SelectedTask.Kind, [.. chosen.Select(ToCard)], board, links, BuildSettings());

        Inputs.Clear();
        foreach (ArenaInput input in set.Inputs)
        {
            Inputs.Add(new ArenaInputRow(input));
        }

        string source = !_board.HasActiveBoard
            ? "no pad is open"
            : whole
                ? $"the whole pad \"{_board.BoardTitle}\" ({_board.Items.Count} cards)"
                : $"{selected.Count} selected card{(selected.Count == 1 ? "" : "s")}";
        int withReference = set.Inputs.Count(i => i.HasReference);
        InputsStatus = set.Inputs.Count == 0
            ? $"No inputs from {source}. {SelectedTask.CardHint}"
            : $"{set.Inputs.Count} input{(set.Inputs.Count == 1 ? "" : "s")} from {source}; {withReference} with a reference.";
        InputNotes = string.Join("\n", set.Notes.Take(8)) + (set.Notes.Count > 8 ? $"\n… and {set.Notes.Count - 8} more" : string.Empty);
        AfterCandidatesChanged();
    }

    // Card text through the element base: its own plain text, and nothing for elements that opt out of AI (Secret).
    private static ArenaCard ToCard(CanvasItemViewModel item) =>
        new(item.Id, item.ItemType, item.Title, item.AiContextText is null ? null : item.ToPlainText(), item.ResolvedFilePath, item.Model.CodeLanguage);

    private void RemoveInput(ArenaInputRow? row)
    {
        if (row is not null && Inputs.Remove(row))
        {
            InputsStatus = $"{Inputs.Count} input{(Inputs.Count == 1 ? "" : "s")}; {Inputs.Count(i => i.HasReference)} with a reference.";
            AfterCandidatesChanged();
        }
    }

    private ArenaRunSettings BuildSettings() => new(
        MaxTokens,
        (float)Temperature,
        IsChatTask ? Instruction : null,
        AllowParallel,
        FimHeldOutLines);

    private bool CanRun() =>
        !IsAiDisabled && !IsRunning && Inputs.Count > 0 && Candidates.Count(c => c.IsChecked) >= 2;

    private async Task RunAsync()
    {
        List<ArenaCandidate> picked = [.. Candidates.Where(c => c.IsChecked).Select(c => c.Candidate)];
        List<ArenaInput> inputs = [.. Inputs.Select(i => i.Input)];
        _runCts?.Dispose();
        _runCts = new CancellationTokenSource();
        IsRunning = true;
        ProgressPercent = 0;
        ProgressText = "Starting…";
        OnPropertyChanged(nameof(RunDisabledReason));

        var progress = new Progress<ArenaProgress>(p =>
        {
            ProgressPercent = p.Percent;
            ProgressText = $"{p.Done} of {p.Total} · {p.Message}";
        });

        try
        {
            var request = new ArenaRunRequest(SelectedTask.Kind, picked, inputs, BuildSettings(), _board.ActiveBoard?.Id, _board.ActiveBoard?.Title);
            ArenaRunRecord run = await _arena.RunAsync(request, progress, _runCts.Token);
            ShowRun(run);
            SelectedTabIndex = 0;
            ProgressText = run.WasCancelled
                ? $"Cancelled after {run.Outputs.Count} of {picked.Count * inputs.Count} outputs."
                : $"Done: {run.Outputs.Count(o => o.Succeeded)} of {run.Outputs.Count} outputs succeeded.";
            await LoadHistoryAsync();
            _notifications.Publish("Model arena", ProgressText, run.Outputs.Any(o => o.Succeeded) ? ToastSeverity.Success : ToastSeverity.Warning, NotificationCategory.Feature);
        }
        catch (InvalidOperationException ex)
        {
            ProgressText = ex.Message;
            _notifications.Publish("Model arena", ex.Message, ToastSeverity.Warning, NotificationCategory.Feature);
        }
        finally
        {
            IsRunning = false;
            OnPropertyChanged(nameof(RunDisabledReason));
        }
    }

    private void ShowRun(ArenaRunRecord run)
    {
        CurrentRun = run;
        ArenaTaskInfo task = ArenaTaskCatalog.Get(run.Task);
        List<string> metricNames = ArenaMarkdownExporter.MetricNames(run);
        string? primary = metricNames.FirstOrDefault();
        bool lowerBetter = primary is not null && (ArenaTaskCatalog.FindMetric(primary)?.LowerIsBetter ?? false);

        ResultInputs.Clear();
        foreach (ArenaInput input in run.Inputs)
        {
            List<ArenaOutput?> outputs = [.. run.Models.Select(m => run.OutputFor(m.Id, input.Id))];
            double? best = primary is null
                ? null
                : outputs.Where(o => o is not null && o.Metrics.ContainsKey(primary)).Select(o => (double?)o!.Metrics[primary].Value)
                    .DefaultIfEmpty(null).Aggregate((double?)null, (acc, v) => v is null ? acc : acc is null ? v : lowerBetter ? Math.Min(acc.Value, v.Value) : Math.Max(acc.Value, v.Value));

            List<ArenaResultCell> cells = [];
            foreach ((ArenaRunModel model, ArenaOutput? output) in run.Models.Zip(outputs))
            {
                cells.Add(new ArenaResultCell
                {
                    ModelName = model.Name,
                    Output = output is null ? "(not run)" : output.Succeeded ? (string.IsNullOrWhiteSpace(output.Text) ? "(empty output)" : output.Text) : output.Error ?? "Failed.",
                    HasError = output is { Succeeded: false },
                    MetricsText = output is null ? string.Empty : FormatMetrics(output.Metrics, metricNames),
                    PerformanceText = output is { Succeeded: true } ? FormatPerformance(output) : string.Empty,
                    IsBest = best is not null && output is not null && primary is not null && output.Metrics.TryGetValue(primary, out MetricScore s)
                             && Math.Abs(s.Value - best.Value) < 1e-9 && outputs.Count(o => o is not null && o.Metrics.ContainsKey(primary)) > 1
                });
            }

            ResultInputs.Add(new ArenaResultInputRow
            {
                Title = input.Title,
                InputText = ArenaInputRow.Shorten(input.Text, 400),
                Reference = input.Reference,
                Cells = cells
            });
        }

        RebuildRunSummary();
        _session = new ArenaBlindVoteSession(run);
        RaiseBlindChanged();
    }

    private void RebuildRunSummary()
    {
        RunSummary.Clear();
        if (CurrentRun is not { } run)
        {
            return;
        }

        IReadOnlyList<ArenaLeaderboardRow> ranked = ArenaLeaderboard.Build([run with { Votes = _session?.Votes ?? run.Votes }], run.Task);
        foreach (ArenaLeaderboardRow row in ranked)
        {
            List<ArenaOutput> ok = [.. run.Outputs.Where(o => o.Succeeded && string.Equals(o.ModelId, row.ModelId, StringComparison.OrdinalIgnoreCase))];
            RunSummary.Add(new ArenaModelSummaryRow
            {
                ModelId = row.ModelId,
                ModelName = $"#{row.Rank} {row.ModelName}",
                Device = ok.FirstOrDefault()?.Device ?? "—",
                MetricsText = row.Metrics.Count == 0 ? "no reference to score against" : FormatMetrics(row.Metrics),
                PerformanceText = (row.MeanLatencyMs is { } ms ? $"{ArenaMarkdownExporter.FormatMs(ms)} per answer" : "no answers")
                                  + (row.MeanTokensPerSecond is { } tps ? $" · {tps.ToString("0.0", CultureInfo.InvariantCulture)} tok/s" : string.Empty)
                                  + (row.PeakMemoryBytes is { } peak ? $" · peak {ModelFitRules.FormatBytes(peak)}" : string.Empty)
                                  + (row.Failures > 0 ? $" · {row.Failures} failed" : string.Empty),
                VotesText = row.WinRate is null ? "no votes yet" : $"votes {row.Wins}-{row.Losses}-{row.Ties}",
                IsBest = row.Rank == 1 && ranked.Count > 1,
                IsBound = _binding.IsBound(run.Task, row.ModelId)
            });
        }
    }

    private static string FormatMetrics(IReadOnlyDictionary<string, MetricScore> metrics, IReadOnlyList<string> order) =>
        string.Join("  ", order.Where(metrics.ContainsKey).Select(n => $"{ArenaMarkdownExporter.MetricHeader(n)} {ArenaMarkdownExporter.Format(metrics[n].Value)}"));

    private static string FormatMetrics(IReadOnlyDictionary<string, double> metrics) =>
        string.Join("  ", metrics.Select(kv => $"{ArenaMarkdownExporter.MetricHeader(kv.Key)} {ArenaMarkdownExporter.Format(kv.Value)}"));

    private static string FormatPerformance(ArenaOutput output)
    {
        var parts = new List<string> { ArenaMarkdownExporter.FormatMs(output.LatencyMs) };
        if (output.LoadMs >= 1)
        {
            parts.Add($"load {ArenaMarkdownExporter.FormatMs(output.LoadMs)}");
        }

        if (output.TokensPerSecond is { } tps && tps > 0)
        {
            parts.Add($"{tps.ToString("0.0", CultureInfo.InvariantCulture)} tok/s");
        }

        if (output.PeakMemoryBytes is { } peak)
        {
            parts.Add($"peak {ModelFitRules.FormatBytes(peak)}");
        }

        parts.Add(output.Device);
        return string.Join(" · ", parts);
    }

    private async Task VoteAsync(ArenaVoteChoice choice)
    {
        if (_session is null || !_session.Vote(choice, _clock.UtcNow))
        {
            return;
        }

        ArenaRunRecord updated = _session.ToRecord();
        CurrentRun = updated;
        RaiseBlindChanged();
        RebuildRunSummary();
        try
        {
            await _arena.SaveAsync(updated);
            await LoadHistoryAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _notifications.Publish("Model arena", $"Your vote was counted but could not be saved: {ex.Message}", ToastSeverity.Warning, NotificationCategory.Feature);
        }
    }

    private void NextMatchup()
    {
        if (_session?.MoveNext() == true)
        {
            RaiseBlindChanged();
        }
    }

    private void RaiseBlindChanged()
    {
        foreach (string name in new[]
                 {
                     nameof(HasMatchup), nameof(CanVote), nameof(IsRevealed), nameof(BlindProgressText), nameof(BlindInputTitle),
                     nameof(BlindInputText), nameof(BlindReference), nameof(BlindLeftText), nameof(BlindRightText), nameof(BlindLeftName),
                     nameof(BlindRightName), nameof(BlindVerdictText), nameof(BlindTallyText)
                 })
        {
            OnPropertyChanged(name);
        }

        NotifyCommands(VoteLeftCommand, VoteRightCommand, VoteTieCommand, VoteBothBadCommand, NextMatchupCommand);
    }

    private async Task LoadHistoryAsync()
    {
        try
        {
            _storedRuns = await _arena.LoadRunsAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Arena history could not be read.");
            _storedRuns = [];
        }

        RebuildLeaderboard();
    }

    private void RebuildLeaderboard()
    {
        LeaderboardRows.Clear();
        ArenaTaskKind task = LeaderboardTask.Kind;
        IReadOnlyList<ArenaLeaderboardRow> rows = ArenaLeaderboard.Build(_storedRuns, task);
        string? primary = ArenaLeaderboard.PrimaryMetricName(task, _storedRuns.Where(r => r.Task == task));
        bool lowerBetter = primary is not null && (ArenaTaskCatalog.FindMetric(primary)?.LowerIsBetter ?? false);
        foreach (ArenaLeaderboardRow row in rows)
        {
            int trend = row.Trend(lowerBetter);
            LeaderboardRows.Add(new ArenaLeaderboardRowViewModel
            {
                Row = row,
                MetricsText = row.Metrics.Count == 0 ? "—" : FormatMetrics(row.Metrics),
                TrendText = trend > 0 ? "▲ improving" : trend < 0 ? "▼ worse than last run" : row.History.Count > 1 ? "= steady" : "first run",
                HistoryText = string.Join("  ", row.History.TakeLast(6).Select(h =>
                    $"{h.At.ToLocalTime().ToString("MM-dd", CultureInfo.InvariantCulture)}: {(h.PrimaryMetric is { } v ? ArenaMarkdownExporter.Format(v) : $"{h.Wins}-{h.Losses}-{h.Ties}")}")),
                IsBound = _binding.IsBound(task, row.ModelId)
            });
        }

        int runs = _storedRuns.Count(r => r.Task == task);
        LeaderboardStatus = runs == 0
            ? $"No {LeaderboardTask.DisplayName} runs yet. Results are kept here after every run."
            : $"{rows.Count} models over {runs} run{(runs == 1 ? "" : "s")}, ranked by {(primary is null ? "blind-vote win rate" : ArenaMarkdownExporter.MetricHeader(primary))}.";
        NotifyCommands(CopyLeaderboardCommand);
    }

    private async Task UseModelAsync(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return;
        }

        ArenaTaskKind task = SelectedTabIndex == 2 ? LeaderboardTask.Kind : CurrentRun?.Task ?? SelectedTask.Kind;
        string name = CurrentRun?.Models.FirstOrDefault(m => string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase))?.Name
                      ?? LeaderboardRows.FirstOrDefault(r => string.Equals(r.ModelId, modelId, StringComparison.OrdinalIgnoreCase))?.ModelName
                      ?? Path.GetFileName(modelId.TrimEnd('\\', '/'));
        string message = await _binding.UseAsync(task, modelId, name);
        _notifications.Publish("Model in use", message, ToastSeverity.Success, NotificationCategory.Feature);
        RefreshBoundFlags();
    }

    private void RefreshBoundFlags()
    {
        foreach (ArenaModelSummaryRow row in RunSummary)
        {
            row.IsBound = CurrentRun is { } run && _binding.IsBound(run.Task, row.ModelId);
        }

        foreach (ArenaLeaderboardRowViewModel row in LeaderboardRows)
        {
            row.IsBound = _binding.IsBound(LeaderboardTask.Kind, row.ModelId);
        }

        foreach (ArenaCandidateRow row in Candidates)
        {
            row.IsBound = _binding.IsBound(SelectedTask.Kind, row.Id);
        }
    }

    private void CopyMarkdown()
    {
        if (CurrentRun is not { } run)
        {
            return;
        }

        _clipboard.SetText(ArenaMarkdownExporter.ToMarkdown(run));
        _notifications.Publish("Copied", "Arena results copied as a Markdown table.", ToastSeverity.Success, NotificationCategory.Feature);
    }

    private async Task DropMarkdownCardAsync()
    {
        if (CurrentRun is not { } run)
        {
            return;
        }

        Point center = _board.GetViewportCenterWorld();
        string title = $"Model arena: {ArenaTaskCatalog.Get(run.Task).DisplayName}";
        await _board.CreateTextNoteWithContentAsync(center.X - 200, center.Y - 120, title, ArenaMarkdownExporter.ToMarkdown(run));
        _notifications.Publish("Card added", $"\"{title}\" was added to the pad.", ToastSeverity.Success, NotificationCategory.Feature);
    }

    private void CopyLeaderboard()
    {
        _clipboard.SetText(ArenaMarkdownExporter.LeaderboardToMarkdown(LeaderboardTask.Kind, [.. LeaderboardRows.Select(r => r.Row)]));
        _notifications.Publish("Copied", "Leaderboard copied as a Markdown table.", ToastSeverity.Success, NotificationCategory.Feature);
    }

    private async Task SaveTierAsync(AiModelTier tier)
    {
        try
        {
            await _settings.SaveAsync(_settings.Current with { ModelTier = tier });
            _notifications.Publish("Model tier", $"AI features may now use models up to the {tier} tier.", ToastSeverity.Info, NotificationCategory.Feature);
        }
        catch (Exception ex)
        {
            ReportFault(ex);
        }
    }

    private void OnSettingsChanged(AppSettings updated)
    {
        _ = _deliveryBus.RunOnUiAsync(() =>
        {
            OnPropertyChanged(nameof(IsAiDisabled));
            OnPropertyChanged(nameof(RunDisabledReason));
            NotifyCommands(RunCommand);
            if (updated.ModelTier != _selectedTier)
            {
                _selectedTier = updated.ModelTier;
                OnPropertyChanged(nameof(SelectedTier));
                RegateCandidates();
            }

            RefreshBoundFlags();
        });
    }

    private void ReportFault(Exception ex)
    {
        _logger.LogError(ex, "Model arena action failed.");
        _notifications.ReportCrash("Model arena", ex);
    }
}
